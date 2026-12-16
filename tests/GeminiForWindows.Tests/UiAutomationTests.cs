using System.Text.Json;
using GeminiForWindows.Core.Policy;
using GeminiForWindows.Core.Security;
using GeminiForWindows.Core.Storage;
using GeminiForWindows.Core.Tools;
using GeminiForWindows.Core.UiAutomation;
using GeminiForWindows.Tools;
using GeminiForWindows.Tools.UiAutomation;

namespace GeminiForWindows.Tests;

public sealed class UiAutomationTests : IDisposable
{
    private readonly string _tempDir;
    private readonly SqliteChatStore _store;
    private readonly string _screenshotsDir;
    private readonly string _sharedKillSwitchPath;

    public UiAutomationTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "gfw-uia-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _store = new SqliteChatStore(Path.Combine(_tempDir, "test.db"));
        _screenshotsDir = Path.Combine(_tempDir, "screenshots");
        _sharedKillSwitchPath = Path.Combine(_tempDir, "kill_switch.engaged");
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch
        {
        }
    }

    [Fact]
    public void ReadOperations_AreFree_RedactSecrets_Truncate_AndMaskPasswordFields()
    {
        string fakeSecret = "AIzaSyTestSecretKey1234567890ABCDEFG";
        var backend = new FakeUiAutomationBackend();
        backend.Windows.Add(new UiWindowInfo(
            WindowHandle: 1001,
            ProcessId: 4242,
            ProcessName: "notepad",
            Title: $"Notes - {fakeSecret} - " + new string('X', 220),
            ClassName: "Notepad",
            IsVisible: true,
            IsMinimized: false,
            Bounds: new UiBoundingBox(10, 20, 800, 600)));

        backend.ControlsByHandle[1001] =
        [
            new UiControlNode("txtUser", "Username Bearer secret_tok_999", "Edit", "RichEditD2DPT", true, false, false, ["Value"], $"token={fakeSecret} " + new string('V', 260), 1, 0),
            new UiControlNode("txtPass", "Password", "Edit", "PasswordBox", true, false, true, ["Value"], "SuperSecretPassword!", 1, 1)
        ];

        using var killSwitch = new KillSwitch();
        var policy = new PolicyEngine(killSwitch, confirmationHandler: null); // Read-only must work without confirmation handler
        var service = new UiAutomationService(
            backend, policy, _store,
            activeApiKeyProvider: () => fakeSecret,
            screenshotsDirectory: _screenshotsDir,
            currentProcessId: 9999);

        UiListWindowsResult listResult = service.ListWindows(maxWindows: 10, triggerSource: "test");
        Assert.True(listResult.IsSuccess);
        Assert.True(listResult.WasTruncated);
        Assert.Single(listResult.Windows);
        Assert.DoesNotContain(fakeSecret, listResult.Windows[0].Title, StringComparison.Ordinal);
        Assert.Contains(SecretRedactor.Placeholder, listResult.Windows[0].Title, StringComparison.Ordinal);

        UiControlTreeResult treeResult = service.GetWindowControls(1001, maxDepth: 3, maxNodes: 10, triggerSource: "test");
        Assert.True(treeResult.IsSuccess);
        Assert.True(treeResult.WasTruncated);
        Assert.Equal(2, treeResult.Controls.Count);
        Assert.DoesNotContain(fakeSecret, treeResult.Controls[0].ValuePreview ?? string.Empty, StringComparison.Ordinal);
        Assert.DoesNotContain("secret_tok_999", treeResult.Controls[0].Name, StringComparison.Ordinal);
        Assert.Equal(UiAutomationService.PasswordPlaceholder, treeResult.Controls[1].ValuePreview);
        Assert.DoesNotContain("SuperSecretPassword!", treeResult.Controls[1].ValuePreview ?? string.Empty, StringComparison.Ordinal);

        IReadOnlyList<UiAutomationAuditEntry> audits = _store.GetRecentUiAutomationAuditEntries(10);
        Assert.Equal(2, audits.Count);
        foreach (UiAutomationAuditEntry audit in audits)
        {
            Assert.DoesNotContain(fakeSecret, audit.Summary, StringComparison.Ordinal);
            Assert.DoesNotContain("SuperSecretPassword!", audit.Summary, StringComparison.Ordinal);
            Assert.False(audit.IsFallback);
        }
    }

    [Fact]
    public async Task MutatingOperations_RejectUnstableSelectors_BeforeConfirmationOrBackend()
    {
        var backend = new FakeUiAutomationBackend();
        backend.AddNotepadWindow(2001, pid: 5000);

        int confirmations = 0;
        using var killSwitch = new KillSwitch();
        var policy = new PolicyEngine(killSwitch, new DelegateConfirmationHandler(_ =>
        {
            confirmations++;
            return true;
        }));
        var service = new UiAutomationService(backend, policy, _store, screenshotsDirectory: _screenshotsDir, currentProcessId: 9999);

        // Empty selector
        UiActionResult r1 = await service.ClickControlAsync(2001, new UiControlSelector());
        Assert.False(r1.IsSuccess);
        Assert.Equal(UiAutomationOutcome.BlockedInvalidSelector, r1.Outcome);

        // Only ControlType without Name or AutomationId
        UiActionResult r2 = await service.ClickControlAsync(2001, new UiControlSelector(ControlType: "Button"));
        Assert.False(r2.IsSuccess);
        Assert.Equal(UiAutomationOutcome.BlockedInvalidSelector, r2.Outcome);

        // Only ClassName (not stable)
        UiActionResult r3 = await service.SetControlTextAsync(2001, new UiControlSelector(ClassName: "Edit"), "hello");
        Assert.False(r3.IsSuccess);
        Assert.Equal(UiAutomationOutcome.BlockedInvalidSelector, r3.Outcome);

        Assert.Equal(0, confirmations);
        Assert.Equal(0, backend.ClickCount);
        Assert.Equal(0, backend.SetTextCount);
    }

    [Fact]
    public async Task MutatingOperations_RequireLocalConfirmationFailClosed_AndAuditMetadataOnly()
    {
        string fakeSecret = "AIzaSyLiveSecretText0987654321ABCDEF";
        var backend = new FakeUiAutomationBackend();
        backend.AddNotepadWindow(2002, pid: 5001);

        using var killSwitch = new KillSwitch();

        // 1. Fail-closed when no confirmation handler is configured
        var noHandlerService = new UiAutomationService(
            backend, new PolicyEngine(killSwitch, confirmationHandler: null), _store,
            screenshotsDirectory: _screenshotsDir, currentProcessId: 9999);
        UiActionResult blockedNoHandler = await noHandlerService.ClickControlAsync(2002, new UiControlSelector(AutomationId: "btnSave"));
        Assert.False(blockedNoHandler.IsSuccess);
        Assert.Equal(UiAutomationOutcome.BlockedNoConfirmationHandler, blockedNoHandler.Outcome);
        Assert.Equal(0, backend.ClickCount);

        // 2. Denied by user
        var denyService = new UiAutomationService(
            backend, new PolicyEngine(killSwitch, new DelegateConfirmationHandler(_ => false)), _store,
            screenshotsDirectory: _screenshotsDir, currentProcessId: 9999);
        UiActionResult denied = await denyService.ClickControlAsync(2002, new UiControlSelector(ControlType: "Button", Name: "Salva"));
        Assert.False(denied.IsSuccess);
        Assert.Equal(UiAutomationOutcome.BlockedConfirmationDenied, denied.Outcome);
        Assert.Equal(0, backend.ClickCount);

        // 3. Approved by user: confirmation preview must redact secrets, and audit must not store typed text
        ToolConfirmationRequest? seenRequest = null;
        var allowService = new UiAutomationService(
            backend,
            new PolicyEngine(killSwitch, new DelegateConfirmationHandler(req =>
            {
                seenRequest = req;
                return true;
            })),
            _store,
            activeApiKeyProvider: () => fakeSecret,
            screenshotsDirectory: _screenshotsDir,
            currentProcessId: 9999);

        UiActionResult setOk = await allowService.SetControlTextAsync(
            2002,
            new UiControlSelector(AutomationId: "editor1"),
            $"Testo con chiave {fakeSecret}");

        Assert.True(setOk.IsSuccess);
        Assert.Equal(UiAutomationOutcome.Succeeded, setOk.Outcome);
        Assert.Equal(1, backend.SetTextCount);
        Assert.NotNull(seenRequest);
        Assert.Equal(ToolRiskLevel.ReversibleWrite, seenRequest!.RiskLevel);
        Assert.DoesNotContain(fakeSecret, seenRequest.ArgumentsPreview, StringComparison.Ordinal);

        IReadOnlyList<UiAutomationAuditEntry> audits = _store.GetRecentUiAutomationAuditEntries(10);
        Assert.Contains(audits, a => a.Operation == "SetControlText" && a.Outcome == "Succeeded" && a.SelectorKind == "automation_id");
        Assert.All(audits, a => Assert.DoesNotContain(fakeSecret, a.Summary, StringComparison.Ordinal));
    }

    [Fact]
    public async Task SelfWindowProtection_BlocksInteractionsOnAgentOwnProcess()
    {
        var backend = new FakeUiAutomationBackend();
        backend.AddNotepadWindow(3001, pid: 7777, processName: "GeminiForWindows.App");

        int confirmations = 0;
        using var killSwitch = new KillSwitch();
        var policy = new PolicyEngine(killSwitch, new DelegateConfirmationHandler(_ =>
        {
            confirmations++;
            return true;
        }));
        var service = new UiAutomationService(backend, policy, _store, screenshotsDirectory: _screenshotsDir, currentProcessId: 7777);

        UiActionResult clickSelf = await service.ClickControlAsync(3001, new UiControlSelector(AutomationId: "btnYes"));
        UiActionResult typeSelf = await service.SetControlTextAsync(3001, new UiControlSelector(AutomationId: "txtBox"), "injected");
        UiActionResult fallbackSelf = await service.ExecuteComputerUseFallbackAsync(
            new UiFallbackActionRequest(3001, UiFallbackActionKind.ClickAt, 10, 10, null, "test reason", ConfirmFallback: true));

        Assert.Equal(UiAutomationOutcome.BlockedSelfWindow, clickSelf.Outcome);
        Assert.Equal(UiAutomationOutcome.BlockedSelfWindow, typeSelf.Outcome);
        Assert.Equal(UiAutomationOutcome.BlockedSelfWindow, fallbackSelf.Outcome);
        Assert.Equal(0, confirmations);
        Assert.Equal(0, backend.ClickCount);
        Assert.Equal(0, backend.SetTextCount);
        Assert.Equal(0, backend.FallbackCount);
    }

    [Fact]
    public async Task ComputerUseFallback_RequiresExplicitAckReasonAndDestructiveConfirmation()
    {
        var backend = new FakeUiAutomationBackend();
        backend.AddNotepadWindow(4001, pid: 5500);

        using var killSwitch = new KillSwitch();
        ToolConfirmationRequest? lastRequest = null;
        var policy = new PolicyEngine(killSwitch, new DelegateConfirmationHandler(req =>
        {
            lastRequest = req;
            return true;
        }));
        var service = new UiAutomationService(backend, policy, _store, screenshotsDirectory: _screenshotsDir, currentProcessId: 9999);

        // Missing explicit confirm_fallback=true -> blocked
        UiScreenshotFallbackResult noAckShot = await service.CaptureScreenshotFallbackAsync(4001, "UIA tree empty", confirmFallback: false);
        Assert.False(noAckShot.IsSuccess);
        Assert.Equal(UiAutomationOutcome.BlockedFallbackNotAcknowledged, noAckShot.Outcome);
        Assert.Equal(0, backend.ScreenshotCount);

        // Missing reason -> blocked
        UiActionResult noReasonAction = await service.ExecuteComputerUseFallbackAsync(
            new UiFallbackActionRequest(4001, UiFallbackActionKind.ClickAt, 50, 50, null, "   ", ConfirmFallback: true));
        Assert.False(noReasonAction.IsSuccess);
        Assert.Equal(UiAutomationOutcome.BlockedFallbackNotAcknowledged, noReasonAction.Outcome);
        Assert.Equal(0, backend.FallbackCount);

        // Approved screenshot fallback -> saves file outside repo, audits metadata only
        UiScreenshotFallbackResult shotOk = await service.CaptureScreenshotFallbackAsync(4001, "Canvas non esposto a UIA", confirmFallback: true);
        Assert.True(shotOk.IsSuccess);
        Assert.NotNull(shotOk.FileName);
        Assert.NotNull(shotOk.Sha256Prefix);
        Assert.True(File.Exists(Path.Combine(_screenshotsDir, shotOk.FileName!)));
        Assert.Equal(ToolRiskLevel.DestructiveOrAdmin, lastRequest!.RiskLevel);

        // Approved coordinate fallback -> executes and audits is_fallback=true
        UiActionResult clickOk = await service.ExecuteComputerUseFallbackAsync(
            new UiFallbackActionRequest(4001, UiFallbackActionKind.ClickAt, 40, 60, null, "Canvas non esposto a UIA", ConfirmFallback: true));
        Assert.True(clickOk.IsSuccess);
        Assert.True(clickOk.IsFallback);
        Assert.Equal(1, backend.FallbackCount);
        Assert.Equal(ToolRiskLevel.DestructiveOrAdmin, lastRequest.RiskLevel);

        IReadOnlyList<UiAutomationAuditEntry> audits = _store.GetRecentUiAutomationAuditEntries(10);
        Assert.Contains(audits, a => a.Operation == "CaptureScreenshotFallback" && a.IsFallback && a.Outcome == "Succeeded");
        Assert.Contains(audits, a => a.Operation == "ComputerUseFallback" && a.IsFallback && a.Outcome == "Succeeded");
    }

    [Fact]
    public async Task KillSwitch_InProcessAndCrossProcess_BlocksAllUiOperations()
    {
        var backend = new FakeUiAutomationBackend();
        backend.AddNotepadWindow(5001, pid: 5600);

        using var killSwitch = new KillSwitch();
        var shared = new SharedKillSwitchState(_sharedKillSwitchPath);
        var policy = new PolicyEngine(killSwitch, new DelegateConfirmationHandler(_ =>
        {
            // Simulate cross-process kill switch engaged during confirmation dialog
            shared.SetEngaged(true);
            return true;
        }));
        var service = new UiAutomationService(backend, policy, _store, sharedKillSwitch: shared, screenshotsDirectory: _screenshotsDir, currentProcessId: 9999);

        // Engaged during confirmation -> blocked before backend executes
        UiActionResult blockedDuringConfirm = await service.ClickControlAsync(5001, new UiControlSelector(AutomationId: "btnOk"));
        Assert.False(blockedDuringConfirm.IsSuccess);
        Assert.Equal(UiAutomationOutcome.BlockedKillSwitch, blockedDuringConfirm.Outcome);
        Assert.Equal(0, backend.ClickCount);

        // Cross-process kill switch also blocks read operations
        UiListWindowsResult blockedRead = service.ListWindows();
        Assert.False(blockedRead.IsSuccess);
        Assert.Equal(UiAutomationOutcome.BlockedKillSwitch, blockedRead.Outcome);

        shared.SetEngaged(false);
        killSwitch.Engage();

        UiScreenshotFallbackResult blockedShot = await service.CaptureScreenshotFallbackAsync(5001, "reason", confirmFallback: true);
        Assert.Equal(UiAutomationOutcome.BlockedKillSwitch, blockedShot.Outcome);
        Assert.Equal(0, backend.ScreenshotCount);
    }

    [Fact]
    public async Task ToolsCatalog_RegistersAllSixUiAutomationTools_WithExpectedRiskLevels()
    {
        var backend = new FakeUiAutomationBackend();
        backend.AddNotepadWindow(6001, pid: 5700);
        backend.ControlsByHandle[6001] =
        [
            new UiControlNode("btnRun", "Esegui", "Button", "Button", true, false, false, ["Invoke"], null, 1, 0)
        ];

        using var killSwitch = new KillSwitch();
        var policyFailClosed = new PolicyEngine(killSwitch, confirmationHandler: null);
        var service = new UiAutomationService(backend, policyFailClosed, _store, screenshotsDirectory: _screenshotsDir, currentProcessId: 9999);

        ToolRegistry registry = ToolsCatalog.CreateDefaultRegistry(uiAutomationService: service);

        Assert.True(registry.TryGetTool(UiAutomationService.ToolListWindows, out IAgentTool? listTool));
        Assert.True(registry.TryGetTool(UiAutomationService.ToolGetWindowControls, out IAgentTool? treeTool));
        Assert.True(registry.TryGetTool(UiAutomationService.ToolClickControl, out IAgentTool? clickTool));
        Assert.True(registry.TryGetTool(UiAutomationService.ToolSetControlText, out IAgentTool? textTool));
        Assert.True(registry.TryGetTool(UiAutomationService.ToolCaptureScreenshotFallback, out IAgentTool? shotTool));
        Assert.True(registry.TryGetTool(UiAutomationService.ToolComputerUseFallback, out IAgentTool? cuTool));

        Assert.Equal(ToolRiskLevel.ReadOnly, listTool!.Definition.RiskLevel);
        Assert.Equal(ToolRiskLevel.ReadOnly, treeTool!.Definition.RiskLevel);
        Assert.Equal(ToolRiskLevel.ReversibleWrite, clickTool!.Definition.RiskLevel);
        Assert.Equal(ToolRiskLevel.ReversibleWrite, textTool!.Definition.RiskLevel);
        Assert.Equal(ToolRiskLevel.DestructiveOrAdmin, shotTool!.Definition.RiskLevel);
        Assert.Equal(ToolRiskLevel.DestructiveOrAdmin, cuTool!.Definition.RiskLevel);

        // Read-only allowed via PolicyEngine without confirmation handler
        using JsonDocument emptyArgs = JsonDocument.Parse("{}");
        PolicyEvaluation readEval = await policyFailClosed.EvaluateAsync(listTool.Definition.Name, listTool, emptyArgs.RootElement);
        Assert.True(readEval.IsPermitted);
        ToolExecutionResult listExec = await listTool.ExecuteAsync(emptyArgs.RootElement);
        Assert.True(listExec.IsSuccess);
        Assert.Contains("untrusted_data_notice", listExec.Output, StringComparison.Ordinal);

        // Mutating & fallback denied fail-closed via PolicyEngine without confirmation handler
        using JsonDocument clickArgs = JsonDocument.Parse("""{"window_handle": 6001, "automation_id": "btnRun"}""");
        PolicyEvaluation clickEval = await policyFailClosed.EvaluateAsync(clickTool.Definition.Name, clickTool, clickArgs.RootElement);
        Assert.False(clickEval.IsPermitted);
        Assert.Equal(PolicyDecision.DeniedNoConfirmationHandler, clickEval.Decision);

        using JsonDocument cuArgs = JsonDocument.Parse("""{"window_handle": 6001, "action": "click_at", "x": 10, "y": 10, "reason": "no uia", "confirm_fallback": true}""");
        PolicyEvaluation cuEval = await policyFailClosed.EvaluateAsync(cuTool.Definition.Name, cuTool, cuArgs.RootElement);
        Assert.False(cuEval.IsPermitted);
        Assert.Equal(PolicyDecision.DeniedNoConfirmationHandler, cuEval.Decision);
    }

    [Fact]
    public void WindowsUiAutomationBackend_ReadOnlyListWindows_DoesNotThrow()
    {
        var liveBackend = new WindowsUiAutomationBackend();
        IReadOnlyList<UiWindowInfo> windows = liveBackend.ListWindows(titleFilter: null, processFilter: null, maxWindows: 5);
        Assert.NotNull(windows);
        Assert.True(windows.Count <= 5);
    }

    private sealed class DelegateConfirmationHandler(Func<ToolConfirmationRequest, bool> callback) : IActionConfirmationHandler
    {
        public Task<bool> ConfirmAsync(ToolConfirmationRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(callback(request));
    }

    private sealed class FakeUiAutomationBackend : IUiAutomationBackend
    {
        public List<UiWindowInfo> Windows { get; } = [];
        public Dictionary<long, List<UiControlNode>> ControlsByHandle { get; } = [];
        public int ClickCount { get; private set; }
        public int SetTextCount { get; private set; }
        public int ScreenshotCount { get; private set; }
        public int FallbackCount { get; private set; }

        public void AddNotepadWindow(long handle, int pid, string processName = "notepad")
        {
            Windows.Add(new UiWindowInfo(
                WindowHandle: handle,
                ProcessId: pid,
                ProcessName: processName,
                Title: "Senza nome - Blocco note",
                ClassName: "Notepad",
                IsVisible: true,
                IsMinimized: false,
                Bounds: new UiBoundingBox(0, 0, 800, 600)));
        }

        public IReadOnlyList<UiWindowInfo> ListWindows(string? titleFilter, string? processFilter, int maxWindows) =>
            Windows.Take(maxWindows).ToList();

        public UiWindowInfo? GetWindowInfo(long windowHandle) =>
            Windows.FirstOrDefault(w => w.WindowHandle == windowHandle);

        public UiBackendTreeSnapshot InspectWindowTree(long windowHandle, int maxDepth, int maxNodes)
        {
            UiWindowInfo? win = GetWindowInfo(windowHandle);
            if (win is null)
            {
                return new UiBackendTreeSnapshot(null, [], false);
            }

            List<UiControlNode> controls = ControlsByHandle.TryGetValue(windowHandle, out List<UiControlNode>? list)
                ? list
                : [];
            return new UiBackendTreeSnapshot(win, controls.Take(maxNodes).ToList(), controls.Count > maxNodes);
        }

        public UiBackendActionResult ClickControl(long windowHandle, UiControlSelector selector)
        {
            ClickCount++;
            return new UiBackendActionResult(true, UiAutomationOutcome.Succeeded, selector.ControlType ?? "Button", "OK");
        }

        public UiBackendActionResult SetControlText(long windowHandle, UiControlSelector selector, string text)
        {
            SetTextCount++;
            return new UiBackendActionResult(true, UiAutomationOutcome.Succeeded, selector.ControlType ?? "Edit", "OK");
        }

        public UiBackendScreenshotData CaptureScreenshot(long? windowHandle, int maxWidth, int maxHeight)
        {
            ScreenshotCount++;
            // Minimal valid PNG signature bytes for unit test
            byte[] pngStub = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00, 0x00, 0x0D];
            return new UiBackendScreenshotData(true, UiAutomationOutcome.Succeeded, pngStub, 640, 480, "notepad", "OK");
        }

        public UiBackendActionResult ExecuteFallbackAction(long windowHandle, UiFallbackActionKind action, int? x, int? y, string? text)
        {
            FallbackCount++;
            return new UiBackendActionResult(true, UiAutomationOutcome.Succeeded, "FallbackCoordinates", "OK");
        }
    }
}
