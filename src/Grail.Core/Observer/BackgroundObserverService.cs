using Grail.Core.Policy;
using Grail.Core.Security;

namespace Grail.Core.Observer;

/// <summary>
/// Read-only background observer (JARVIS mode): checks PC health and security at startup and periodically,
/// emits rare high-signal alerts with anti-spam cooldown/worsening rules, and NEVER performs autonomous actions.
/// Respects both in-process KillSwitch and cross-process SharedKillSwitchState.
/// </summary>
public sealed class BackgroundObserverService : IAsyncDisposable
{
    public delegate Task<bool> AgentLinkAlertSender(
        string title,
        string summary,
        string severity,
        string triggerSource,
        CancellationToken cancellationToken);

    public delegate Task<(bool WindowsNotified, bool AgentLinkNotified)> PerceptionBusRouter(
        string title,
        string summary,
        ObserverSeverity severity,
        string triggerSource,
        bool allowWindows,
        bool allowAgentLink,
        CancellationToken cancellationToken);

    private readonly ObserverStore _store;
    private readonly IObserverProbe _probe;
    private readonly KillSwitch _killSwitch;
    private readonly SharedKillSwitchState? _sharedKillSwitch;
    private readonly IObserverNotifier? _windowsNotifier;
    private readonly AgentLinkAlertSender? _agentLinkSender;
    private readonly PerceptionBusRouter? _perceptionBusRouter;
    private readonly IObserverAuditSink? _auditSink;
    private readonly TimeProvider _timeProvider;
    private readonly Lock _scheduleLock = new();
    private readonly SemaphoreSlim _runGate = new(1, 1);

    private CancellationTokenSource? _loopCts;
    private Task? _loopTask;
    private int _runningIntervalMinutes;
    private bool _disposed;

    public ObserverRunResult? LastResult { get; private set; }

    public event EventHandler<ObserverRunResult>? CheckCompleted;

    public BackgroundObserverService(
        ObserverStore store,
        IObserverProbe probe,
        KillSwitch killSwitch,
        SharedKillSwitchState? sharedKillSwitch = null,
        IObserverNotifier? windowsNotifier = null,
        AgentLinkAlertSender? agentLinkSender = null,
        IObserverAuditSink? auditSink = null,
        TimeProvider? timeProvider = null,
        PerceptionBusRouter? perceptionBusRouter = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _probe = probe ?? throw new ArgumentNullException(nameof(probe));
        _killSwitch = killSwitch ?? throw new ArgumentNullException(nameof(killSwitch));
        _sharedKillSwitch = sharedKillSwitch;
        _windowsNotifier = windowsNotifier;
        _agentLinkSender = agentLinkSender;
        _perceptionBusRouter = perceptionBusRouter;
        _auditSink = auditSink;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public bool IsRunning
    {
        get
        {
            lock (_scheduleLock)
            {
                return _loopTask is not null && !_loopTask.IsCompleted;
            }
        }
    }

    public ObserverSettings GetSettings() => _store.LoadSettings();

    public ObserverState GetState() => _store.LoadState();

    public ObserverSettings UpdateSettings(ObserverSettings settings, string triggerSource = "ui")
    {
        ObserverSettings saved = _store.SaveSettings(settings);
        _auditSink?.RecordObserverAudit(
            triggerSource: NormalizeTrigger(triggerSource),
            outcome: ObserverRunOutcome.Ok,
            findingsCount: 0,
            notifiedCount: 0,
            suppressedCount: 0,
            windowsNotified: false,
            agentLinkNotified: false,
            summary: $"ConfigUpdated Enabled={saved.Enabled} IntervalMin={saved.IntervalMinutes}");
        RefreshSchedule();
        return saved;
    }

    public void Start(bool runInitialCheck = true, TimeSpan? initialDelay = null)
    {
        RefreshSchedule();

        ObserverSettings settings = _store.LoadSettings();
        if (runInitialCheck && settings.Enabled && settings.RunOnStartup && !IsKillSwitchActive())
        {
            TimeSpan delay = initialDelay ?? TimeSpan.Zero;
            CancellationToken loopToken;
            lock (_scheduleLock)
            {
                if (_disposed || _loopCts is null)
                {
                    return;
                }

                loopToken = _loopCts.Token;
            }

            _ = Task.Run(async () =>
            {
                try
                {
                    if (delay > TimeSpan.Zero)
                    {
                        await Task.Delay(delay, _timeProvider, loopToken).ConfigureAwait(false);
                    }

                    await RunCheckOnceAsync("startup", forceIfDisabled: false, loopToken).ConfigureAwait(false);
                }
                catch
                {
                    // Background startup check must never crash the desktop host.
                }
            }, CancellationToken.None);
        }
    }

    public void RefreshSchedule()
    {
        ObserverSettings settings = _store.LoadSettings();
        if (!settings.Enabled)
        {
            Stop();
            return;
        }

        int intervalMinutes = settings.IntervalMinutes;
        lock (_scheduleLock)
        {
            if (_disposed)
            {
                return;
            }

            if (_loopTask is not null && !_loopTask.IsCompleted && _runningIntervalMinutes == intervalMinutes)
            {
                return;
            }

            CancelLoopLocked();
            _loopCts = new CancellationTokenSource();
            _runningIntervalMinutes = intervalMinutes;
            CancellationToken token = _loopCts.Token;
            _loopTask = Task.Run(() => RunLoopAsync(intervalMinutes, token), CancellationToken.None);
        }
    }

    public void Stop()
    {
        lock (_scheduleLock)
        {
            CancelLoopLocked();
        }
    }

    public async Task<ObserverRunResult> RunCheckOnceAsync(
        string triggerSource = "manual",
        bool forceIfDisabled = false,
        CancellationToken cancellationToken = default)
    {
        string trigger = NormalizeTrigger(triggerSource);
        DateTimeOffset nowUtc = _timeProvider.GetUtcNow();

        await _runGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            nowUtc = _timeProvider.GetUtcNow();
            ObserverSettings settings = _store.LoadSettings();

            if (!settings.Enabled && !forceIfDisabled)
            {
                var skipped = new ObserverRunResult(
                    ObserverRunOutcome.SkippedDisabled,
                    nowUtc,
                    trigger,
                    0,
                    0,
                    0,
                    false,
                    false,
                    "Osservatore disattivato.");
                LastResult = skipped;
                return skipped;
            }

            if (IsKillSwitchActive())
            {
                return CompleteAndAudit(new ObserverRunResult(
                    ObserverRunOutcome.BlockedByKillSwitch,
                    nowUtc,
                    trigger,
                    0,
                    0,
                    0,
                    false,
                    false,
                    "Controllo saltato: stop di emergenza attivo.",
                    "KillSwitchActive"));
            }

            ObserverProbeSnapshot snapshot;
            try
            {
                using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _killSwitch.Token);
                TimeSpan lookback = TimeSpan.FromMinutes(Math.Clamp(settings.IntervalMinutes, 15, 60));
                snapshot = await _probe.CollectAsync(lookback, linkedCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (IsKillSwitchActive())
            {
                return CompleteAndAudit(new ObserverRunResult(
                    ObserverRunOutcome.BlockedByKillSwitch,
                    _timeProvider.GetUtcNow(),
                    trigger,
                    0,
                    0,
                    0,
                    false,
                    false,
                    "Controllo interrotto: stop di emergenza attivo.",
                    "KillSwitchActive"));
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                string safeErr = SecretRedactor.Redact(ex.Message, null);
                return CompleteAndAudit(new ObserverRunResult(
                    ObserverRunOutcome.Failed,
                    _timeProvider.GetUtcNow(),
                    trigger,
                    0,
                    0,
                    0,
                    false,
                    false,
                    $"Controllo non riuscito: {safeErr}",
                    "ProbeFailed"));
            }

            if (IsKillSwitchActive())
            {
                return CompleteAndAudit(new ObserverRunResult(
                    ObserverRunOutcome.BlockedByKillSwitch,
                    _timeProvider.GetUtcNow(),
                    trigger,
                    0,
                    0,
                    0,
                    false,
                    false,
                    "Controllo interrotto prima dell'invio avvisi: stop di emergenza attivo.",
                    "KillSwitchActive"));
            }

            ObserverState previousState = _store.LoadState();
            ObserverEvaluationResult eval = ObserverEvaluator.Evaluate(snapshot, settings, previousState, nowUtc);

            bool windowsNotified = false;
            bool agentLinkNotified = false;

            if (eval.AlertsToNotify.Count > 0 && !IsKillSwitchActive())
            {
                if (_perceptionBusRouter is not null)
                {
                    try
                    {
                        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _killSwitch.Token);
                        (windowsNotified, agentLinkNotified) = await _perceptionBusRouter(
                            eval.RedactedNotificationTitle,
                            eval.RedactedNotificationSummary,
                            eval.HighestNotifiedSeverity ?? ObserverSeverity.Warning,
                            trigger,
                            settings.NotifyWindows,
                            settings.NotifyAgentLink,
                            linkedCts.Token).ConfigureAwait(false);
                    }
                    catch
                    {
                        // Bus routing failure must never crash observer.
                    }
                }
                else
                {
                    bool isError = eval.HighestNotifiedSeverity == ObserverSeverity.Error;

                    if (settings.NotifyWindows && _windowsNotifier is not null)
                    {
                        try
                        {
                            _windowsNotifier.ShowNotification(
                                eval.RedactedNotificationTitle,
                                eval.RedactedNotificationSummary,
                                isError);
                            windowsNotified = true;
                        }
                        catch
                        {
                            // Local notification failure must not block AgentLink or crash observer.
                        }
                    }

                    if (settings.NotifyAgentLink && _agentLinkSender is not null && !IsKillSwitchActive())
                    {
                        try
                        {
                            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _killSwitch.Token);
                            string severityStr = isError ? "error" : "warning";
                            agentLinkNotified = await _agentLinkSender(
                                eval.RedactedNotificationTitle,
                                eval.RedactedNotificationSummary,
                                severityStr,
                                $"observer_{trigger}",
                                linkedCts.Token).ConfigureAwait(false);
                        }
                        catch
                        {
                            // AgentLink failure is already handled/audited by AgentLinkBridgeService.
                        }
                    }
                }
            }

            ObserverRunOutcome outcome = eval.AlertsToNotify.Count > 0
                ? ObserverRunOutcome.AlertsRaised
                : (eval.SuppressedCount > 0
                    ? ObserverRunOutcome.AlertsSuppressed
                    : (eval.IsBaselineInitializedNow ? ObserverRunOutcome.BaselineInitialized : ObserverRunOutcome.Ok));

            string message = outcome switch
            {
                ObserverRunOutcome.AlertsRaised => eval.RedactedNotificationSummary,
                ObserverRunOutcome.AlertsSuppressed => $"Nessun nuovo avviso ({eval.SuppressedCount} già segnalati di recente).",
                ObserverRunOutcome.BaselineInitialized => "Stato iniziale del PC registrato. Nessun avviso urgente.",
                _ => "Tutto regolare: nessun problema rilevato."
            };

            string issueKeys = eval.AllFindings.Count == 0
                ? outcome.ToString()
                : string.Join(",", eval.AllFindings.Select(f => f.IssueKey));

            ObserverState persistedState = eval.NextState with
            {
                LastCheckUtc = nowUtc,
                LastOutcome = outcome.ToString(),
                LastSummary = message
            };
            _store.SaveState(persistedState);

            return CompleteAndAudit(new ObserverRunResult(
                Outcome: outcome,
                CompletedUtc: nowUtc,
                TriggerSource: trigger,
                FindingsCount: eval.AllFindings.Count,
                NotifiedCount: eval.AlertsToNotify.Count,
                SuppressedCount: eval.SuppressedCount,
                WindowsNotified: windowsNotified,
                AgentLinkNotified: agentLinkNotified,
                Message: message,
                IssueKeysSummary: issueKeys));
        }
        finally
        {
            _runGate.Release();
        }
    }

    private bool IsKillSwitchActive() =>
        _killSwitch.IsEngaged || (_sharedKillSwitch?.IsEngaged() == true);

    private ObserverRunResult CompleteAndAudit(ObserverRunResult result)
    {
        LastResult = result;
        _auditSink?.RecordObserverAudit(
            triggerSource: result.TriggerSource,
            outcome: result.Outcome,
            findingsCount: result.FindingsCount,
            notifiedCount: result.NotifiedCount,
            suppressedCount: result.SuppressedCount,
            windowsNotified: result.WindowsNotified,
            agentLinkNotified: result.AgentLinkNotified,
            summary: result.IssueKeysSummary ?? result.Outcome.ToString());
        CheckCompleted?.Invoke(this, result);
        return result;
    }

    private async Task RunLoopAsync(int intervalMinutes, CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(intervalMinutes), _timeProvider);
        try
        {
            while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
            {
                try
                {
                    await RunCheckOnceAsync("hourly", forceIfDisabled: false, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    break;
                }
                catch
                {
                    // Periodic observer errors must never crash the desktop host.
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown or reschedule.
        }
    }

    private void CancelLoopLocked()
    {
        if (_loopCts is not null)
        {
            try
            {
                _loopCts.Cancel();
            }
            catch
            {
                // Ignore cancellation race.
            }

            _loopCts.Dispose();
            _loopCts = null;
        }

        _runningIntervalMinutes = 0;
    }

    private static string NormalizeTrigger(string? trigger)
    {
        string trimmed = (trigger ?? "manual").Trim().ToLowerInvariant();
        return string.IsNullOrEmpty(trimmed) ? "manual" : (trimmed.Length > 32 ? trimmed[..32] : trimmed);
    }

    public async ValueTask DisposeAsync()
    {
        Task? pendingLoop;
        lock (_scheduleLock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            CancelLoopLocked();
            pendingLoop = _loopTask;
        }

        if (pendingLoop is not null)
        {
            try
            {
                await pendingLoop.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
            }
            catch
            {
                // Ignore shutdown timeout.
            }
        }

        _runGate.Dispose();
    }
}

