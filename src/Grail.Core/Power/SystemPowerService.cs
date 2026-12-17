using System.Text.Json;
using Grail.Core.Policy;

namespace Grail.Core.Power;

/// <summary>
/// Manages closed-list Windows power actions (suspend, lock, hibernate) with:
/// - KillSwitch enforcement (in-process + optional cross-process) before every action,
/// - Pre-sleep snapshot/encrypted-report hook and persistent power_state.json outside the repo,
/// - Resume notification hook (deduplicated against duplicate Windows power-broadcast events),
/// - Metadata-only audit logging via <see cref="IPowerAuditSink"/>.
/// </summary>
public sealed class SystemPowerService
{
    public const string ToolName = "suspend_pc";

    private static readonly TimeSpan ResumeDeduplicationWindow = TimeSpan.FromSeconds(10);
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private readonly ISystemPowerBackend _backend;
    private readonly KillSwitch _killSwitch;
    private readonly IPowerAuditSink? _auditSink;
    private readonly SharedKillSwitchState? _sharedKillSwitch;
    private readonly string _stateFilePath;
    private readonly Func<PowerAction, string, CancellationToken, Task<PreSuspendReportResult>>? _prepareForSleepAsync;
    private readonly Func<PowerStateRecord?, CancellationToken, Task<bool>>? _notifyResumedAsync;
    private readonly TimeProvider _timeProvider;
    private readonly Lock _resumeLock = new();
    private DateTimeOffset _lastResumeHandledUtc = DateTimeOffset.MinValue;

    public SystemPowerService(
        ISystemPowerBackend backend,
        KillSwitch killSwitch,
        IPowerAuditSink? auditSink = null,
        SharedKillSwitchState? sharedKillSwitch = null,
        string? stateFilePath = null,
        Func<PowerAction, string, CancellationToken, Task<PreSuspendReportResult>>? prepareForSleepAsync = null,
        Func<PowerStateRecord?, CancellationToken, Task<bool>>? notifyResumedAsync = null,
        TimeProvider? timeProvider = null)
    {
        _backend = backend ?? throw new ArgumentNullException(nameof(backend));
        _killSwitch = killSwitch ?? throw new ArgumentNullException(nameof(killSwitch));
        _auditSink = auditSink;
        _sharedKillSwitch = sharedKillSwitch;
        _stateFilePath = string.IsNullOrWhiteSpace(stateFilePath) ? GetDefaultStateFilePath() : stateFilePath;
        _prepareForSleepAsync = prepareForSleepAsync;
        _notifyResumedAsync = notifyResumedAsync;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public static bool TryParseAction(string? raw, out PowerAction action)
    {
        string normalized = (raw ?? string.Empty).Trim().ToLowerInvariant();
        switch (normalized)
        {
            case "suspend":
                action = PowerAction.Suspend;
                return true;
            case "lock":
                action = PowerAction.Lock;
                return true;
            case "hibernate":
                action = PowerAction.Hibernate;
                return true;
            default:
                action = default;
                return false;
        }
    }

    public static string ToActionName(PowerAction action) => action switch
    {
        PowerAction.Suspend => "suspend",
        PowerAction.Lock => "lock",
        PowerAction.Hibernate => "hibernate",
        _ => "unknown"
    };

    public static string GetDefaultStateFilePath()
    {
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(localAppData, "Grail", "power_state.json");
    }

    public PowerStateRecord? ReadLastState()
    {
        if (!File.Exists(_stateFilePath))
        {
            return null;
        }

        try
        {
            string json = File.ReadAllText(_stateFilePath);
            return JsonSerializer.Deserialize<PowerStateRecord>(json, JsonOptions);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    public IReadOnlyList<PowerAuditEntry> GetRecentAuditEntries(int limit = 20) =>
        _auditSink?.GetRecentPowerAuditEntries(limit) ?? [];

    public async Task<PowerActionResult> ExecuteAsync(
        PowerAction action,
        string triggerSource = "tool",
        CancellationToken cancellationToken = default)
    {
        string trigger = NormalizeTrigger(triggerSource);
        string actionName = ToActionName(action);

        if (!Enum.IsDefined(action))
        {
            _auditSink?.RecordPowerAudit("invalid", trigger, PowerActionOutcome.InvalidAction, false, false, false, "InvalidAction");
            return new PowerActionResult(false, PowerActionOutcome.InvalidAction, null, "Azione di alimentazione non valida. Usa: suspend, lock o hibernate.");
        }

        if (IsKillSwitchEngaged())
        {
            _auditSink?.RecordPowerAudit(actionName, trigger, PowerActionOutcome.BlockedKillSwitch, false, false, false, "KillSwitchActive");
            return new PowerActionResult(false, PowerActionOutcome.BlockedKillSwitch, action, "Operazione di alimentazione bloccata dal kill switch globale.");
        }

        if (action == PowerAction.Hibernate)
        {
            bool hibernateAllowed;
            try
            {
                hibernateAllowed = _backend.IsHibernateEnabled();
            }
            catch
            {
                hibernateAllowed = false;
            }

            if (!hibernateAllowed)
            {
                _auditSink?.RecordPowerAudit(actionName, trigger, PowerActionOutcome.HibernateDisabled, false, false, false, "HibernateDisabled");
                return new PowerActionResult(
                    false,
                    PowerActionOutcome.HibernateDisabled,
                    action,
                    "L'ibernazione è disabilitata su questo PC Windows. Puoi usare 'suspend' (Sospendi) oppure abilitare l'ibernazione nelle impostazioni di sistema.");
            }
        }

        bool snapshotSaved = false;
        bool reportSynced = false;
        bool backendNotified = false;
        string? warning = null;
        bool wroteSleepState = false;

        if (action is PowerAction.Suspend or PowerAction.Hibernate)
        {
            string? snapshotId = null;
            if (_prepareForSleepAsync is not null)
            {
                try
                {
                    using var prepCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _killSwitch.Token);
                    prepCts.CancelAfter(TimeSpan.FromSeconds(15));
                    PreSuspendReportResult prep = await _prepareForSleepAsync(action, trigger, prepCts.Token).ConfigureAwait(false);
                    snapshotSaved = prep.SnapshotSaved;
                    reportSynced = prep.ReportSynced;
                    backendNotified = prep.BackendNotified;
                    snapshotId = prep.SnapshotId;
                    warning = prep.Note;
                }
                catch (OperationCanceledException) when (IsKillSwitchEngaged())
                {
                    _auditSink?.RecordPowerAudit(actionName, trigger, PowerActionOutcome.BlockedKillSwitch, false, false, false, "KillSwitchDuringPrepare");
                    return new PowerActionResult(false, PowerActionOutcome.BlockedKillSwitch, action, "Operazione di alimentazione bloccata dal kill switch globale prima dell'esecuzione.");
                }
                catch (Exception ex)
                {
                    warning = $"Preparazione stato/report parziale: {ex.Message}";
                }
            }

            if (IsKillSwitchEngaged())
            {
                _auditSink?.RecordPowerAudit(actionName, trigger, PowerActionOutcome.BlockedKillSwitch, snapshotSaved, reportSynced, backendNotified, "KillSwitchBeforeExecute");
                return new PowerActionResult(false, PowerActionOutcome.BlockedKillSwitch, action, "Operazione di alimentazione bloccata dal kill switch globale prima dell'esecuzione.", snapshotSaved, reportSynced, backendNotified);
            }

            string targetState = action == PowerAction.Suspend ? "standby" : "hibernate";
            WriteStateSafe(new PowerStateRecord(targetState, _timeProvider.GetUtcNow(), actionName, trigger, snapshotId));
            wroteSleepState = true;
        }

        PowerBackendResult backendResult;
        try
        {
            backendResult = _backend.Execute(action);
        }
        catch (Exception ex)
        {
            backendResult = new PowerBackendResult(false, false, null, ex.Message);
        }

        if (!backendResult.IsSuccess)
        {
            if (wroteSleepState)
            {
                WriteStateSafe(new PowerStateRecord("online", _timeProvider.GetUtcNow(), "rollback", trigger));
            }

            PowerActionOutcome failOutcome = backendResult.IsHibernateDisabled
                ? PowerActionOutcome.HibernateDisabled
                : PowerActionOutcome.Failed;

            string userMessage = failOutcome == PowerActionOutcome.HibernateDisabled
                ? "L'ibernazione non è supportata o è disabilitata su questo PC Windows."
                : (!string.IsNullOrWhiteSpace(backendResult.ErrorMessage)
                    ? backendResult.ErrorMessage
                    : $"Windows ha rifiutato l'operazione '{actionName}'{(backendResult.Win32ErrorCode is int code ? $" (codice {code})" : string.Empty)}.");

            _auditSink?.RecordPowerAudit(
                actionName,
                trigger,
                failOutcome,
                snapshotSaved,
                reportSynced,
                backendNotified,
                failOutcome == PowerActionOutcome.HibernateDisabled
                    ? "HibernateDisabled"
                    : $"Failed{(backendResult.Win32ErrorCode is int err ? $":Win32={err}" : string.Empty)}");

            return new PowerActionResult(false, failOutcome, action, userMessage, snapshotSaved, reportSynced, backendNotified, warning);
        }

        string okMessage = action switch
        {
            PowerAction.Suspend => "PC messo in sospensione (standby).",
            PowerAction.Lock => "Schermo bloccato.",
            PowerAction.Hibernate => "PC messo in ibernazione.",
            _ => "Operazione completata."
        };

        _auditSink?.RecordPowerAudit(
            actionName,
            trigger,
            PowerActionOutcome.Succeeded,
            snapshotSaved,
            reportSynced,
            backendNotified,
            $"OK Snap={snapshotSaved} Sync={reportSynced} Notify={backendNotified}");

        return new PowerActionResult(true, PowerActionOutcome.Succeeded, action, okMessage, snapshotSaved, reportSynced, backendNotified, warning);
    }

    public async Task<bool> NotifyResumedAsync(string triggerSource = "power_resume", CancellationToken cancellationToken = default)
    {
        DateTimeOffset now = _timeProvider.GetUtcNow();
        lock (_resumeLock)
        {
            if (now - _lastResumeHandledUtc < ResumeDeduplicationWindow)
            {
                return false;
            }

            _lastResumeHandledUtc = now;
        }

        string trigger = NormalizeTrigger(triggerSource);
        PowerStateRecord? previous = ReadLastState();
        WriteStateSafe(new PowerStateRecord("online", now, "resume", trigger, previous?.SnapshotId));

        bool notified = false;
        if (!IsKillSwitchEngaged() && _notifyResumedAsync is not null)
        {
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _killSwitch.Token);
                cts.CancelAfter(TimeSpan.FromSeconds(10));
                notified = await _notifyResumedAsync(previous, cts.Token).ConfigureAwait(false);
            }
            catch
            {
                notified = false;
            }
        }

        string prevLabel = previous?.State ?? "unknown";
        _auditSink?.RecordPowerAudit("resume", trigger, PowerActionOutcome.Succeeded, false, false, notified, $"ResumedFrom={prevLabel} Notify={notified}");
        return notified;
    }

    public Task<bool> NotifyResumedIfWasSleepingAsync(CancellationToken cancellationToken = default)
    {
        PowerStateRecord? previous = ReadLastState();
        if (previous is not null &&
            (string.Equals(previous.State, "standby", StringComparison.OrdinalIgnoreCase) ||
             string.Equals(previous.State, "hibernate", StringComparison.OrdinalIgnoreCase)))
        {
            return NotifyResumedAsync("startup_after_sleep", cancellationToken);
        }

        return Task.FromResult(false);
    }

    private bool IsKillSwitchEngaged() =>
        _killSwitch.IsEngaged || (_sharedKillSwitch?.IsEngaged() == true);

    private void WriteStateSafe(PowerStateRecord record)
    {
        try
        {
            string? dir = Path.GetDirectoryName(_stateFilePath);
            if (!string.IsNullOrWhiteSpace(dir))
            {
                Directory.CreateDirectory(dir);
            }

            string tmp = _stateFilePath + ".tmp." + Guid.NewGuid().ToString("N");
            File.WriteAllText(tmp, JsonSerializer.Serialize(record, JsonOptions));
            File.Move(tmp, _stateFilePath, overwrite: true);
        }
        catch
        {
            // Best-effort state persistence; never crash power flow.
        }
    }

    private static string NormalizeTrigger(string? trigger)
    {
        string trimmed = (trigger ?? string.Empty).Trim();
        return string.IsNullOrEmpty(trimmed) ? "tool" : (trimmed.Length > 40 ? trimmed[..40] : trimmed);
    }
}

