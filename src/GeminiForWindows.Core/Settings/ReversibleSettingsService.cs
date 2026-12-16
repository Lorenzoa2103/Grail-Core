using System.Text.Json;
using GeminiForWindows.Core.Policy;
using GeminiForWindows.Core.Storage;
using GeminiForWindows.Core.Tools;

namespace GeminiForWindows.Core.Settings;

/// <summary>
/// Applies and undoes settings from <see cref="ReversibleSettingsCatalog"/> only:
/// - kill switch checked before and after confirmation (in-process + optional cross-process),
/// - local confirmation via PolicyEngine for every change and every undo (ReversibleWrite),
/// - previous value journaled in SQLite BEFORE the registry is written,
/// - explicit undo restores the exact previous value (or deletes the value if it did not exist),
/// - undo refuses to clobber a value changed outside the agent after the change (conflict),
/// - metadata-only audit (no values, no paths).
/// </summary>
public sealed class ReversibleSettingsService
{
    public const string SetToolName = "set_windows_setting";
    public const string UndoToolName = "undo_windows_setting";

    private readonly IHkcuDwordBackend _backend;
    private readonly PolicyEngine _policyEngine;
    private readonly SqliteChatStore _store;
    private readonly SharedKillSwitchState? _sharedKillSwitch;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public ReversibleSettingsService(
        IHkcuDwordBackend backend,
        PolicyEngine policyEngine,
        SqliteChatStore store,
        SharedKillSwitchState? sharedKillSwitch = null)
    {
        _backend = backend ?? throw new ArgumentNullException(nameof(backend));
        _policyEngine = policyEngine ?? throw new ArgumentNullException(nameof(policyEngine));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _sharedKillSwitch = sharedKillSwitch;
    }

    public IReadOnlyList<SettingCurrentState> GetCurrentStates() =>
        ReversibleSettingsCatalog.All
            .Select(d =>
            {
                HkcuDwordValue raw = _backend.Read(d.SubKey, d.ValueName);
                string label = raw.State == RegistryDwordState.UnsupportedKind
                    ? "non_standard"
                    : d.LabelFor(d.EffectiveValue(raw));
                return new SettingCurrentState(d, raw, label);
            })
            .ToList();

    public IReadOnlyList<SettingsChangeRecord> GetRecentChanges(int limit = 20) => _store.GetRecentSettingsChanges(limit);

    public IReadOnlyList<SettingsAuditEntry> GetRecentAuditEntries(int limit = 20) => _store.GetRecentSettingsAuditEntries(limit);

    /// <summary>UI / direct callers: asks local confirmation through PolicyEngine.</summary>
    public Task<SettingsOperationResult> ApplyAsync(string settingId, string optionLabel, string triggerSource = "ui", CancellationToken cancellationToken = default) =>
        ApplyCoreAsync(settingId, optionLabel, triggerSource, requireConfirmation: true, cancellationToken);

    /// <summary>Tool path: the ToolRegistry/PolicyEngine pipeline already obtained confirmation (ReversibleWrite).</summary>
    public Task<SettingsOperationResult> ApplyAfterPolicyApprovalAsync(string settingId, string optionLabel, string triggerSource = "agent_tool", CancellationToken cancellationToken = default) =>
        ApplyCoreAsync(settingId, optionLabel, triggerSource, requireConfirmation: false, cancellationToken);

    /// <summary>Undo a change (latest undoable one when <paramref name="changeId"/> is null), with local confirmation.</summary>
    public Task<SettingsOperationResult> UndoAsync(string? changeId, string triggerSource = "ui", CancellationToken cancellationToken = default) =>
        UndoCoreAsync(changeId, triggerSource, requireConfirmation: true, cancellationToken);

    public Task<SettingsOperationResult> UndoAfterPolicyApprovalAsync(string? changeId, string triggerSource = "agent_tool", CancellationToken cancellationToken = default) =>
        UndoCoreAsync(changeId, triggerSource, requireConfirmation: false, cancellationToken);

    private async Task<SettingsOperationResult> ApplyCoreAsync(
        string settingId,
        string optionLabel,
        string trigger,
        bool requireConfirmation,
        CancellationToken cancellationToken)
    {
        const string op = "apply";
        string safeId = SafeId(settingId);

        if (IsKillSwitchEngaged())
        {
            return Record(op, trigger, safeId, null, SettingsOperationOutcome.BlockedKillSwitch, "Modifica bloccata dal kill switch globale.");
        }

        if (!ReversibleSettingsCatalog.TryGet(settingId, out ReversibleSettingDefinition? def) || def is null)
        {
            return Record(op, trigger, safeId, null, SettingsOperationOutcome.BlockedUnknownSetting, "Impostazione non presente nella lista chiusa.");
        }

        ReversibleSettingOption? option = def.FindOption(optionLabel);
        if (option is null)
        {
            return Record(op, trigger, def.Id, null, SettingsOperationOutcome.BlockedInvalidValue,
                $"Valore non consentito per '{def.Id}'. Ammessi: {string.Join(", ", def.Options.Select(o => o.Label))}.");
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            HkcuDwordValue current = _backend.Read(def.SubKey, def.ValueName);
            if (current.State == RegistryDwordState.UnsupportedKind)
            {
                return Record(op, trigger, def.Id, null, SettingsOperationOutcome.BlockedUnsupportedExistingValue,
                    "Valore esistente di tipo non DWORD: modifica rifiutata per garantire un undo esatto.");
            }

            int effective = def.EffectiveValue(current);
            if (effective == option.Value)
            {
                return Record(op, trigger, def.Id, null, SettingsOperationOutcome.NoChange,
                    $"'{def.DisplayName}' è già '{option.Label}'.", isSuccess: true);
            }

            if (requireConfirmation)
            {
                SettingsOperationResult? denied = await ConfirmAsync(
                    SetToolName,
                    $"Modifica impostazione Windows reversibile: {def.DisplayName}.",
                    new { setting = def.Id, from = def.LabelFor(effective), to = option.Label },
                    op, trigger, def.Id, null, cancellationToken).ConfigureAwait(false);
                if (denied is not null)
                {
                    return denied;
                }
            }

            if (IsKillSwitchEngaged())
            {
                return Record(op, trigger, def.Id, null, SettingsOperationOutcome.BlockedKillSwitch, "Modifica bloccata dal kill switch globale.");
            }

            // Journal the previous value BEFORE touching the registry.
            string changeId = Guid.NewGuid().ToString("N");
            bool previousExisted = current.State == RegistryDwordState.Dword;
            _store.InsertSettingsChange(new SettingsChangeRecord(
                changeId,
                def.Id,
                previousExisted,
                previousExisted ? current.Value : null,
                option.Value,
                SettingsChangeStatus.Pending,
                trigger,
                DateTimeOffset.UtcNow,
                UndoneUtc: null));

            try
            {
                _backend.Write(def.SubKey, def.ValueName, option.Value);
                VerifyValue(def, option.Value);
                _store.UpdateSettingsChangeStatus(changeId, SettingsChangeStatus.Applied, undoneUtc: null);
                _backend.NotifySettingChanged(def.BroadcastArea);
                return Record(op, trigger, def.Id, changeId, SettingsOperationOutcome.Applied,
                    $"'{def.DisplayName}' impostato a '{option.Label}'. Undo disponibile (change_id {changeId}).", isSuccess: true);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                TryRestore(def, previousExisted, current.Value);
                _store.UpdateSettingsChangeStatus(changeId, SettingsChangeStatus.Failed, undoneUtc: null);
                return Record(op, trigger, def.Id, changeId, SettingsOperationOutcome.Failed,
                    $"Scrittura fallita ({ex.GetType().Name}); valore precedente ripristinato.");
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<SettingsOperationResult> UndoCoreAsync(
        string? changeId,
        string trigger,
        bool requireConfirmation,
        CancellationToken cancellationToken)
    {
        const string op = "undo";

        if (IsKillSwitchEngaged())
        {
            return Record(op, trigger, "none", SafeId(changeId), SettingsOperationOutcome.BlockedKillSwitch, "Undo bloccato dal kill switch globale.");
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            SettingsChangeRecord? change = string.IsNullOrWhiteSpace(changeId)
                ? _store.GetLatestUndoableSettingsChange()
                : _store.GetSettingsChange(changeId.Trim());

            if (change is null)
            {
                return Record(op, trigger, "none", SafeId(changeId), SettingsOperationOutcome.BlockedChangeNotFound, "Nessuna modifica annullabile trovata.");
            }

            if (change.Status is not (SettingsChangeStatus.Applied or SettingsChangeStatus.Pending))
            {
                return Record(op, trigger, change.SettingId, change.ChangeId, SettingsOperationOutcome.BlockedNotUndoable,
                    $"Modifica in stato '{change.Status}': non annullabile.");
            }

            if (!ReversibleSettingsCatalog.TryGet(change.SettingId, out ReversibleSettingDefinition? def) || def is null)
            {
                return Record(op, trigger, change.SettingId, change.ChangeId, SettingsOperationOutcome.BlockedUnknownSetting, "Impostazione non più nella lista chiusa.");
            }

            HkcuDwordValue current = _backend.Read(def.SubKey, def.ValueName);
            if (change.Status == SettingsChangeStatus.Applied &&
                (current.State != RegistryDwordState.Dword || current.Value != change.NewValue))
            {
                return Record(op, trigger, def.Id, change.ChangeId, SettingsOperationOutcome.BlockedConflict,
                    "Il valore è stato modificato dopo questa modifica: undo rifiutato per non sovrascrivere.");
            }

            string restoreLabel = change.PreviousExisted && change.PreviousValue is int prev
                ? def.LabelFor(prev)
                : $"default ({def.LabelFor(def.DefaultWhenMissing)}, valore assente)";

            if (requireConfirmation)
            {
                SettingsOperationResult? denied = await ConfirmAsync(
                    UndoToolName,
                    $"Annulla modifica impostazione Windows: {def.DisplayName}.",
                    new { change_id = change.ChangeId, setting = def.Id, from = def.LabelFor(def.EffectiveValue(current)), to = restoreLabel },
                    op, trigger, def.Id, change.ChangeId, cancellationToken).ConfigureAwait(false);
                if (denied is not null)
                {
                    return denied;
                }
            }

            if (IsKillSwitchEngaged())
            {
                return Record(op, trigger, def.Id, change.ChangeId, SettingsOperationOutcome.BlockedKillSwitch, "Undo bloccato dal kill switch globale.");
            }

            try
            {
                if (change.PreviousExisted && change.PreviousValue is int previous)
                {
                    _backend.Write(def.SubKey, def.ValueName, previous);
                    VerifyValue(def, previous);
                }
                else
                {
                    _backend.Delete(def.SubKey, def.ValueName);
                    if (_backend.Read(def.SubKey, def.ValueName).State != RegistryDwordState.Missing)
                    {
                        throw new InvalidOperationException("Verifica cancellazione fallita.");
                    }
                }

                _store.UpdateSettingsChangeStatus(change.ChangeId, SettingsChangeStatus.Undone, DateTimeOffset.UtcNow);
                _backend.NotifySettingChanged(def.BroadcastArea);
                return Record(op, trigger, def.Id, change.ChangeId, SettingsOperationOutcome.Undone,
                    $"'{def.DisplayName}' ripristinato a '{restoreLabel}'.", isSuccess: true);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return Record(op, trigger, def.Id, change.ChangeId, SettingsOperationOutcome.Failed,
                    $"Undo fallito ({ex.GetType().Name}); la modifica resta annullabile.");
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<SettingsOperationResult?> ConfirmAsync(
        string toolName,
        string description,
        object preview,
        string op,
        string trigger,
        string settingId,
        string? changeId,
        CancellationToken cancellationToken)
    {
        using JsonDocument previewDoc = JsonDocument.Parse(JsonSerializer.Serialize(preview));
        PolicyEvaluation evaluation = await _policyEngine
            .EvaluateAsync(toolName, new ConfirmationDescriptor(toolName, description), previewDoc.RootElement, null, cancellationToken)
            .ConfigureAwait(false);

        _store.AppendPolicyAuditEntry(
            conversationId: null,
            toolName: toolName,
            riskLevel: ToolRiskLevel.ReversibleWrite,
            decision: evaluation.Decision.ToString(),
            reasonCode: evaluation.ReasonCode);

        if (evaluation.IsPermitted)
        {
            return null;
        }

        SettingsOperationOutcome outcome = evaluation.Decision switch
        {
            PolicyDecision.DeniedKillSwitch => SettingsOperationOutcome.BlockedKillSwitch,
            PolicyDecision.DeniedNoConfirmationHandler => SettingsOperationOutcome.BlockedNoConfirmationHandler,
            _ => SettingsOperationOutcome.BlockedConfirmationDenied
        };
        return Record(op, trigger, settingId, changeId, outcome, evaluation.UserFacingMessage);
    }

    private void VerifyValue(ReversibleSettingDefinition def, int expected)
    {
        HkcuDwordValue readBack = _backend.Read(def.SubKey, def.ValueName);
        if (readBack.State != RegistryDwordState.Dword || readBack.Value != expected)
        {
            throw new InvalidOperationException("Verifica del valore scritto fallita.");
        }
    }

    private void TryRestore(ReversibleSettingDefinition def, bool previousExisted, int previousValue)
    {
        try
        {
            if (previousExisted)
            {
                _backend.Write(def.SubKey, def.ValueName, previousValue);
            }
            else
            {
                _backend.Delete(def.SubKey, def.ValueName);
            }
        }
        catch
        {
            // Journal keeps the previous value (status Failed): nothing else to do here.
        }
    }

    private SettingsOperationResult Record(
        string operation,
        string trigger,
        string settingId,
        string? changeId,
        SettingsOperationOutcome outcome,
        string message,
        bool isSuccess = false)
    {
        _store.AppendSettingsAuditEntry(operation, trigger, settingId, changeId, outcome.ToString(), $"{operation}:{outcome}");
        return new SettingsOperationResult(isSuccess, outcome, settingId, changeId, message);
    }

    private bool IsKillSwitchEngaged() =>
        _policyEngine.KillSwitch.IsEngaged || (_sharedKillSwitch?.IsEngaged() ?? false);

    /// <summary>Audit-safe identifier: catalog ids / hex change ids pass, anything else is replaced.</summary>
    private static string SafeId(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return "none";
        }

        string trimmed = value.Trim();
        return trimmed.Length <= 64 && trimmed.All(c => char.IsAsciiLetterOrDigit(c) || c == '_')
            ? trimmed
            : "invalid";
    }

    private sealed class ConfirmationDescriptor(string name, string description) : IAgentTool
    {
        public ToolDefinition Definition { get; } = new(
            Name: name,
            Description: description,
            RiskLevel: ToolRiskLevel.ReversibleWrite,
            ParametersSchema: JsonDocument.Parse("""{"type":"object"}""").RootElement.Clone());

        public Task<ToolExecutionResult> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Synthetic descriptor only.");
    }
}

