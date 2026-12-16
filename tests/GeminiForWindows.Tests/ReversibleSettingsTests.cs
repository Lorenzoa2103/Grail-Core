using System.Text.Json;
using GeminiForWindows.Core.Policy;
using GeminiForWindows.Core.Settings;
using GeminiForWindows.Core.Storage;
using GeminiForWindows.Core.Tools;
using GeminiForWindows.Tools;

namespace GeminiForWindows.Tests;

public sealed class ReversibleSettingsTests
{
    [Fact]
    public void Catalog_IsClosedHkcuOnly_WithExplicitAllowedOptions()
    {
        Assert.NotEmpty(ReversibleSettingsCatalog.All);
        Assert.Equal(ReversibleSettingsCatalog.All.Count, ReversibleSettingsCatalog.All.Select(d => d.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count());

        foreach (ReversibleSettingDefinition def in ReversibleSettingsCatalog.All)
        {
            Assert.False(string.IsNullOrWhiteSpace(def.Id));
            Assert.False(string.IsNullOrWhiteSpace(def.SubKey));
            Assert.False(string.IsNullOrWhiteSpace(def.ValueName));
            Assert.DoesNotContain("HKEY_LOCAL_MACHINE", def.SubKey, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("HKLM", def.SubKey, StringComparison.OrdinalIgnoreCase);
            Assert.StartsWith(@"Software\Microsoft\Windows\", def.SubKey, StringComparison.OrdinalIgnoreCase);
            Assert.True(def.Options.Count >= 2);
            Assert.Contains(def.Options, o => o.Value == def.DefaultWhenMissing);
        }
    }

    [Fact]
    public async Task ApplyAndUndo_SavesPreviousValueBeforeWrite_AndRestoresExactPreviousValue()
    {
        using var sandbox = new SettingsTestSandbox();
        var store = new SqliteChatStore(sandbox.DbPath);
        using var killSwitch = new KillSwitch();
        var policyEngine = new PolicyEngine(killSwitch, new DelegateConfirmationHandler(_ => true));
        var backend = new InMemoryHkcuBackend();

        Assert.True(ReversibleSettingsCatalog.TryGet("apps_theme", out ReversibleSettingDefinition? themeDef));
        backend.Seed(themeDef!.SubKey, themeDef.ValueName, HkcuDwordValue.Of(1)); // light

        bool journalExistedBeforeWrite = false;
        backend.OnBeforeWrite = () =>
        {
            IReadOnlyList<SettingsChangeRecord> pending = store.GetRecentSettingsChanges(5);
            journalExistedBeforeWrite = pending.Count == 1
                && pending[0].Status == SettingsChangeStatus.Pending
                && pending[0].PreviousExisted
                && pending[0].PreviousValue == 1
                && pending[0].NewValue == 0;
        };

        var service = new ReversibleSettingsService(backend, policyEngine, store);

        SettingsOperationResult apply = await service.ApplyAsync("apps_theme", "dark", "ui");
        Assert.True(apply.IsSuccess);
        Assert.Equal(SettingsOperationOutcome.Applied, apply.Outcome);
        Assert.False(string.IsNullOrWhiteSpace(apply.ChangeId));
        Assert.True(journalExistedBeforeWrite);
        Assert.Equal(HkcuDwordValue.Of(0), backend.Read(themeDef.SubKey, themeDef.ValueName));
        Assert.Contains("ImmersiveColorSet", backend.Notifications);

        SettingsChangeRecord? change = store.GetSettingsChange(apply.ChangeId!);
        Assert.NotNull(change);
        Assert.Equal(SettingsChangeStatus.Applied, change!.Status);
        Assert.True(change.PreviousExisted);
        Assert.Equal(1, change.PreviousValue);
        Assert.Equal(0, change.NewValue);

        // Explicit undo restores previous value (1 = light)
        SettingsOperationResult undo = await service.UndoAsync(apply.ChangeId, "ui");
        Assert.True(undo.IsSuccess);
        Assert.Equal(SettingsOperationOutcome.Undone, undo.Outcome);
        Assert.Equal(HkcuDwordValue.Of(1), backend.Read(themeDef.SubKey, themeDef.ValueName));

        SettingsChangeRecord? afterUndo = store.GetSettingsChange(apply.ChangeId!);
        Assert.NotNull(afterUndo);
        Assert.Equal(SettingsChangeStatus.Undone, afterUndo!.Status);
        Assert.NotNull(afterUndo.UndoneUtc);

        // Second undo on same change_id is rejected
        SettingsOperationResult secondUndo = await service.UndoAsync(apply.ChangeId, "ui");
        Assert.False(secondUndo.IsSuccess);
        Assert.Equal(SettingsOperationOutcome.BlockedNotUndoable, secondUndo.Outcome);
    }

    [Fact]
    public async Task Undo_DeletesValue_WhenPreviousValueDidNotExist()
    {
        using var sandbox = new SettingsTestSandbox();
        var store = new SqliteChatStore(sandbox.DbPath);
        using var killSwitch = new KillSwitch();
        var policyEngine = new PolicyEngine(killSwitch, new DelegateConfirmationHandler(_ => true));
        var backend = new InMemoryHkcuBackend(); // value initially missing

        Assert.True(ReversibleSettingsCatalog.TryGet("toast_notifications", out ReversibleSettingDefinition? toastDef));
        Assert.Equal(HkcuDwordValue.Missing, backend.Read(toastDef!.SubKey, toastDef.ValueName));

        var service = new ReversibleSettingsService(backend, policyEngine, store);

        SettingsOperationResult apply = await service.ApplyAsync("toast_notifications", "off", "ui");
        Assert.True(apply.IsSuccess);
        Assert.Equal(HkcuDwordValue.Of(0), backend.Read(toastDef.SubKey, toastDef.ValueName));

        // Undo latest (changeId = null) deletes the newly created registry value
        SettingsOperationResult undo = await service.UndoAsync(changeId: null, "ui");
        Assert.True(undo.IsSuccess);
        Assert.Equal(SettingsOperationOutcome.Undone, undo.Outcome);
        Assert.Equal(HkcuDwordValue.Missing, backend.Read(toastDef.SubKey, toastDef.ValueName));
    }

    [Fact]
    public async Task PolicyConfirmation_IsMandatoryFailClosed_ForApplyAndUndo()
    {
        using var sandbox = new SettingsTestSandbox();
        var store = new SqliteChatStore(sandbox.DbPath);
        using var killSwitch = new KillSwitch();
        var backend = new InMemoryHkcuBackend();

        // 1. No confirmation handler -> fail-closed
        var serviceNoHandler = new ReversibleSettingsService(backend, new PolicyEngine(killSwitch, confirmationHandler: null), store);
        SettingsOperationResult blockedNoHandler = await serviceNoHandler.ApplyAsync("apps_theme", "dark", "ui");
        Assert.False(blockedNoHandler.IsSuccess);
        Assert.Equal(SettingsOperationOutcome.BlockedNoConfirmationHandler, blockedNoHandler.Outcome);
        Assert.Equal(0, backend.WriteCount);

        // 2. User rejects confirmation -> blocked
        ToolConfirmationRequest? seenRequest = null;
        var serviceDenied = new ReversibleSettingsService(
            backend,
            new PolicyEngine(killSwitch, new DelegateConfirmationHandler(req =>
            {
                seenRequest = req;
                return false;
            })),
            store);

        SettingsOperationResult deniedApply = await serviceDenied.ApplyAsync("apps_theme", "dark", "ui");
        Assert.False(deniedApply.IsSuccess);
        Assert.Equal(SettingsOperationOutcome.BlockedConfirmationDenied, deniedApply.Outcome);
        Assert.Equal(0, backend.WriteCount);
        Assert.NotNull(seenRequest);
        Assert.Equal(ToolRiskLevel.ReversibleWrite, seenRequest!.RiskLevel);
        Assert.Equal(ReversibleSettingsService.SetToolName, seenRequest.ToolName);

        // 3. Approve apply, then deny undo -> value stays changed and still undoable
        bool allow = true;
        var serviceToggle = new ReversibleSettingsService(
            backend,
            new PolicyEngine(killSwitch, new DelegateConfirmationHandler(_ => allow)),
            store);

        SettingsOperationResult applied = await serviceToggle.ApplyAsync("apps_theme", "dark", "ui");
        Assert.True(applied.IsSuccess);

        allow = false;
        SettingsOperationResult deniedUndo = await serviceToggle.UndoAsync(applied.ChangeId, "ui");
        Assert.False(deniedUndo.IsSuccess);
        Assert.Equal(SettingsOperationOutcome.BlockedConfirmationDenied, deniedUndo.Outcome);
        Assert.Equal(SettingsChangeStatus.Applied, store.GetSettingsChange(applied.ChangeId!)!.Status);
    }

    [Fact]
    public async Task ClosedList_RejectsUnknownSetting_InvalidValue_UnsupportedKind_AndExternalConflict()
    {
        using var sandbox = new SettingsTestSandbox();
        var store = new SqliteChatStore(sandbox.DbPath);
        using var killSwitch = new KillSwitch();
        var policyEngine = new PolicyEngine(killSwitch, new DelegateConfirmationHandler(_ => true));
        var backend = new InMemoryHkcuBackend();
        var service = new ReversibleSettingsService(backend, policyEngine, store);

        // Arbitrary registry key / unknown setting rejected
        SettingsOperationResult unknown = await service.ApplyAsync(@"HKLM\SOFTWARE\Policies\Evil", "0", "agent_tool");
        Assert.False(unknown.IsSuccess);
        Assert.Equal(SettingsOperationOutcome.BlockedUnknownSetting, unknown.Outcome);

        // Invalid value for valid setting rejected
        SettingsOperationResult invalidVal = await service.ApplyAsync("taskbar_alignment", "right", "agent_tool");
        Assert.False(invalidVal.IsSuccess);
        Assert.Equal(SettingsOperationOutcome.BlockedInvalidValue, invalidVal.Outcome);

        // Unsupported existing non-DWORD kind rejected
        Assert.True(ReversibleSettingsCatalog.TryGet("file_extensions", out ReversibleSettingDefinition? extDef));
        backend.Seed(extDef!.SubKey, extDef.ValueName, HkcuDwordValue.Unsupported);
        SettingsOperationResult unsupported = await service.ApplyAsync("file_extensions", "shown", "ui");
        Assert.False(unsupported.IsSuccess);
        Assert.Equal(SettingsOperationOutcome.BlockedUnsupportedExistingValue, unsupported.Outcome);

        // External modification after apply causes undo conflict (refuses to clobber)
        Assert.True(ReversibleSettingsCatalog.TryGet("taskbar_alignment", out ReversibleSettingDefinition? tbDef));
        backend.Seed(tbDef!.SubKey, tbDef.ValueName, HkcuDwordValue.Of(1)); // center
        SettingsOperationResult apply = await service.ApplyAsync("taskbar_alignment", "left", "ui");
        Assert.True(apply.IsSuccess);

        // Simulate user changing it outside the agent
        backend.Seed(tbDef.SubKey, tbDef.ValueName, HkcuDwordValue.Of(1));
        SettingsOperationResult conflict = await service.UndoAsync(apply.ChangeId, "ui");
        Assert.False(conflict.IsSuccess);
        Assert.Equal(SettingsOperationOutcome.BlockedConflict, conflict.Outcome);
        Assert.Equal(HkcuDwordValue.Of(1), backend.Read(tbDef.SubKey, tbDef.ValueName));
    }

    [Fact]
    public async Task KillSwitch_BlocksApplyAndUndo_InProcessAndCrossProcess()
    {
        using var sandbox = new SettingsTestSandbox();
        var store = new SqliteChatStore(sandbox.DbPath);
        using var killSwitch = new KillSwitch();
        var sharedKillSwitch = new SharedKillSwitchState(sandbox.KillSwitchFlagPath);
        var policyEngine = new PolicyEngine(killSwitch, new DelegateConfirmationHandler(_ => true));
        var backend = new InMemoryHkcuBackend();
        var service = new ReversibleSettingsService(backend, policyEngine, store, sharedKillSwitch);

        // In-process kill switch
        killSwitch.Engage();
        SettingsOperationResult blockedInProc = await service.ApplyAsync("apps_theme", "dark", "ui");
        Assert.False(blockedInProc.IsSuccess);
        Assert.Equal(SettingsOperationOutcome.BlockedKillSwitch, blockedInProc.Outcome);
        Assert.Equal(0, backend.WriteCount);

        killSwitch.Reset();
        SettingsOperationResult applied = await service.ApplyAsync("apps_theme", "dark", "ui");
        Assert.True(applied.IsSuccess);

        // Cross-process shared kill switch blocks undo
        sharedKillSwitch.SetEngaged(true);
        SettingsOperationResult blockedCrossProc = await service.UndoAsync(applied.ChangeId, "ui");
        Assert.False(blockedCrossProc.IsSuccess);
        Assert.Equal(SettingsOperationOutcome.BlockedKillSwitch, blockedCrossProc.Outcome);
    }

    [Fact]
    public async Task WriteFailure_RollsBackPreviousValue_AndMarksJournalFailed()
    {
        using var sandbox = new SettingsTestSandbox();
        var store = new SqliteChatStore(sandbox.DbPath);
        using var killSwitch = new KillSwitch();
        var policyEngine = new PolicyEngine(killSwitch, new DelegateConfirmationHandler(_ => true));
        var backend = new InMemoryHkcuBackend { FailVerifyAfterWrite = true };

        Assert.True(ReversibleSettingsCatalog.TryGet("transparency_effects", out ReversibleSettingDefinition? transDef));
        backend.Seed(transDef!.SubKey, transDef.ValueName, HkcuDwordValue.Of(1));

        var service = new ReversibleSettingsService(backend, policyEngine, store);
        SettingsOperationResult result = await service.ApplyAsync("transparency_effects", "off", "ui");

        Assert.False(result.IsSuccess);
        Assert.Equal(SettingsOperationOutcome.Failed, result.Outcome);
        Assert.NotNull(result.ChangeId);
        Assert.Equal(SettingsChangeStatus.Failed, store.GetSettingsChange(result.ChangeId!)!.Status);
        Assert.Equal(HkcuDwordValue.Of(1), backend.Read(transDef.SubKey, transDef.ValueName));
    }

    [Fact]
    public async Task ToolsCatalog_RegistersSettingsTools_WithPolicyEngineAndMetadataOnlyAudit()
    {
        using var sandbox = new SettingsTestSandbox();
        var store = new SqliteChatStore(sandbox.DbPath);
        using var killSwitch = new KillSwitch();
        var confirmedTools = new List<string>();
        var policyEngine = new PolicyEngine(killSwitch, new DelegateConfirmationHandler(req =>
        {
            confirmedTools.Add(req.ToolName);
            return true;
        }));
        var backend = new InMemoryHkcuBackend();
        var service = new ReversibleSettingsService(backend, policyEngine, store);

        ToolRegistry registry = ToolsCatalog.CreateDefaultRegistry(settingsService: service);
        Assert.True(registry.TryGetTool("list_windows_settings", out IAgentTool? listTool));
        Assert.True(registry.TryGetTool("set_windows_setting", out IAgentTool? setTool));
        Assert.True(registry.TryGetTool("undo_windows_setting", out IAgentTool? undoTool));

        Assert.Equal(ToolRiskLevel.ReadOnly, listTool!.Definition.RiskLevel);
        Assert.Equal(ToolRiskLevel.ReversibleWrite, setTool!.Definition.RiskLevel);
        Assert.Equal(ToolRiskLevel.ReversibleWrite, undoTool!.Definition.RiskLevel);

        // Read-only list requires no confirmation
        using JsonDocument emptyArgs = JsonDocument.Parse("{}");
        PolicyEvaluation listEval = await policyEngine.EvaluateAsync(listTool.Definition.Name, listTool, emptyArgs.RootElement);
        Assert.True(listEval.IsPermitted);
        Assert.Empty(confirmedTools);
        ToolExecutionResult listResult = await listTool.ExecuteAsync(emptyArgs.RootElement);
        Assert.True(listResult.IsSuccess);
        Assert.Contains("apps_theme", listResult.Output);

        // Set requires confirmation via PolicyEngine
        using JsonDocument setArgs = JsonDocument.Parse("""{"setting":"apps_theme","value":"dark"}""");
        PolicyEvaluation setEval = await policyEngine.EvaluateAsync(setTool.Definition.Name, setTool, setArgs.RootElement);
        Assert.True(setEval.IsPermitted);
        Assert.Contains("set_windows_setting", confirmedTools);
        ToolExecutionResult setResult = await setTool.ExecuteAsync(setArgs.RootElement);
        Assert.True(setResult.IsSuccess);

        // Undo requires confirmation via PolicyEngine
        PolicyEvaluation undoEval = await policyEngine.EvaluateAsync(undoTool.Definition.Name, undoTool, emptyArgs.RootElement);
        Assert.True(undoEval.IsPermitted);
        Assert.Contains("undo_windows_setting", confirmedTools);
        ToolExecutionResult undoResult = await undoTool.ExecuteAsync(emptyArgs.RootElement);
        Assert.True(undoResult.IsSuccess);

        // Audit is metadata-only: no registry paths, no raw values
        IReadOnlyList<SettingsAuditEntry> audit = service.GetRecentAuditEntries(10);
        Assert.Equal(2, audit.Count);
        foreach (SettingsAuditEntry entry in audit)
        {
            Assert.DoesNotContain(@"Software\", entry.Summary, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Personalize", entry.Summary, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("AppsUseLightTheme", entry.Summary, StringComparison.OrdinalIgnoreCase);
            Assert.Equal("apps_theme", entry.SettingId);
        }
    }

    private sealed class InMemoryHkcuBackend : IHkcuDwordBackend
    {
        private readonly Dictionary<string, HkcuDwordValue> _values = new(StringComparer.OrdinalIgnoreCase);
        private bool _corruptNextReadOnce;

        public int WriteCount { get; private set; }
        public bool FailVerifyAfterWrite { get; set; }
        public Action? OnBeforeWrite { get; set; }
        public List<string> Notifications { get; } = [];

        public void Seed(string subKey, string valueName, HkcuDwordValue value) =>
            _values[Key(subKey, valueName)] = value;

        public HkcuDwordValue Read(string subKey, string valueName)
        {
            if (_corruptNextReadOnce)
            {
                _corruptNextReadOnce = false;
                return HkcuDwordValue.Of(999);
            }

            return _values.TryGetValue(Key(subKey, valueName), out HkcuDwordValue value)
                ? value
                : HkcuDwordValue.Missing;
        }

        public void Write(string subKey, string valueName, int value)
        {
            OnBeforeWrite?.Invoke();
            WriteCount++;
            _values[Key(subKey, valueName)] = HkcuDwordValue.Of(value);
            if (FailVerifyAfterWrite)
            {
                FailVerifyAfterWrite = false;
                _corruptNextReadOnce = true;
            }
        }

        public void Delete(string subKey, string valueName) =>
            _values.Remove(Key(subKey, valueName));

        public void NotifySettingChanged(string? area)
        {
            if (!string.IsNullOrWhiteSpace(area))
            {
                Notifications.Add(area);
            }
        }

        private static string Key(string subKey, string valueName) => $"{subKey}\\{valueName}";
    }

    private sealed class DelegateConfirmationHandler(Func<ToolConfirmationRequest, bool> callback) : IActionConfirmationHandler
    {
        public Task<bool> ConfirmAsync(ToolConfirmationRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(callback(request));
    }

    private sealed class SettingsTestSandbox : IDisposable
    {
        public string RootDir { get; }
        public string DbPath => Path.Combine(RootDir, "test.db");
        public string KillSwitchFlagPath => Path.Combine(RootDir, "kill_switch.engaged");

        public SettingsTestSandbox()
        {
            RootDir = Path.Combine(Path.GetTempPath(), "gfw-settings-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(RootDir);
        }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(RootDir))
                {
                    Directory.Delete(RootDir, recursive: true);
                }
            }
            catch
            {
                // Best-effort cleanup of temp SQLite files.
            }
        }
    }
}
