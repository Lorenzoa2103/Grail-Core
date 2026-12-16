using System.Text.Json;
using GeminiForWindows.Core.Antigravity;
using GeminiForWindows.Core.Policy;
using GeminiForWindows.Core.Security;
using GeminiForWindows.Core.Storage;
using GeminiForWindows.Core.Tools;
using GeminiForWindows.Tools;

namespace GeminiForWindows.Tests;

public sealed class AntigravityCliTests
{
    [Fact]
    public async Task DefaultConfig_IsDisabled_AndBlocksExecutionWithZeroStarts()
    {
        using var sandbox = new TestSandbox();
        var configStore = new AntigravityCliConfigStore(sandbox.ConfigPath);
        var chatStore = new SqliteChatStore(sandbox.DbPath);
        using var killSwitch = new KillSwitch();
        var policyEngine = new PolicyEngine(killSwitch, new DelegateConfirmationHandler(_ => true));
        var runner = new FakeProcessRunner();

        var service = new AntigravityCliService(configStore, runner, policyEngine, chatStore);
        AntigravityCliSettings defaults = service.LoadSettings();
        Assert.False(defaults.Enabled);
        Assert.Empty(defaults.EffectiveAllowedWorkspaces);

        AntigravityCliResult result = await service.RunTaskAsync(
            new AntigravityCliRequest("Aggiungi un test", sandbox.ProjectDir, TriggerSource: "ui"));

        Assert.False(result.IsSuccess);
        Assert.Equal(AntigravityCliOutcome.BlockedDisabled, result.Outcome);
        Assert.Equal(0, runner.InvocationCount);

        IReadOnlyList<AntigravityCliAuditEntry> audit = service.GetRecentAuditEntries();
        Assert.Single(audit);
        Assert.Equal(nameof(AntigravityCliOutcome.BlockedDisabled), audit[0].Outcome);
    }

    [Fact]
    public void Guard_RejectsShells_RelativePaths_AndWorkspaceEscapes()
    {
        using var sandbox = new TestSandbox();
        var guard = new AntigravityWorkspaceGuard();
        string system32 = Environment.GetFolderPath(Environment.SpecialFolder.System);
        string cmdExe = Path.Combine(system32, "cmd.exe");

        // Reject bare PATH executable name
        Assert.False(guard.TryValidateExecutable("agy.exe", out _, out _));
        // Reject shells even with absolute path
        Assert.False(guard.TryValidateExecutable(cmdExe, out _, out _));
        // Reject arbitrary non-agy executable
        string fakeOther = Path.Combine(sandbox.RootDir, "other.exe");
        File.WriteAllText(fakeOther, "stub");
        Assert.False(guard.TryValidateExecutable(fakeOther, out _, out _));
        // Accept explicit absolute agy.exe
        Assert.True(guard.TryValidateExecutable(sandbox.FakeAgyExe, out string canonicalExe, out _));
        Assert.Equal(Path.GetFullPath(sandbox.FakeAgyExe), canonicalExe);

        var settings = new AntigravityCliSettings(
            Enabled: true,
            ExecutablePath: sandbox.FakeAgyExe,
            AllowedWorkspaces: [sandbox.ProjectDir]);

        // Sibling directory sharing prefix (project vs project2) must be rejected
        string siblingTrap = sandbox.ProjectDir + "2";
        Directory.CreateDirectory(siblingTrap);
        AntigravityValidationResult siblingResult = guard.Validate(
            settings,
            new AntigravityCliRequest("Fix bug", siblingTrap));
        Assert.False(siblingResult.IsValid);
        Assert.Equal(AntigravityCliOutcome.BlockedWorkspaceNotAllowed, siblingResult.FailureOutcome);

        // Traversal in subdirectory must be rejected
        AntigravityValidationResult traversalResult = guard.Validate(
            settings,
            new AntigravityCliRequest("Fix bug", sandbox.ProjectDir, WorkingSubdirectory: "..\\outside"));
        Assert.False(traversalResult.IsValid);
        Assert.Equal(AntigravityCliOutcome.BlockedWorkspaceNotAllowed, traversalResult.FailureOutcome);

        // Rooted subdirectory must be rejected
        AntigravityValidationResult rootedSubdir = guard.Validate(
            settings,
            new AntigravityCliRequest("Fix bug", sandbox.ProjectDir, WorkingSubdirectory: sandbox.RootDir));
        Assert.False(rootedSubdir.IsValid);
        Assert.Equal(AntigravityCliOutcome.BlockedWorkspaceNotAllowed, rootedSubdir.FailureOutcome);

        // Valid workspace + nested subdirectory succeeds with typed ArgumentList (no shell string)
        AntigravityValidationResult ok = guard.Validate(
            settings,
            new AntigravityCliRequest("Refactor parser; & calc.exe", sandbox.ProjectDir, WorkingSubdirectory: "src", Mode: AntigravityTaskMode.Ask));
        Assert.True(ok.IsValid);
        Assert.Equal(Path.GetFullPath(sandbox.ProjectSrcDir), ok.CanonicalWorkingDirectory);
        Assert.Equal(
            ["chat", "--mode", "ask", "--workspace", Path.GetFullPath(sandbox.ProjectSrcDir), "--prompt", "Refactor parser; & calc.exe"],
            ok.Arguments);
    }

    [Fact]
    public async Task LocalConfirmation_IsFailClosed_AndRequiredBeforeEveryLaunch()
    {
        using var sandbox = new TestSandbox();
        var configStore = new AntigravityCliConfigStore(sandbox.ConfigPath);
        configStore.SaveSettings(new AntigravityCliSettings(
            Enabled: true,
            ExecutablePath: sandbox.FakeAgyExe,
            AllowedWorkspaces: [sandbox.ProjectDir]));
        var chatStore = new SqliteChatStore(sandbox.DbPath);
        var runner = new FakeProcessRunner();

        // 1. No confirmation handler -> fail-closed
        using (var ks1 = new KillSwitch())
        {
            var svcNoHandler = new AntigravityCliService(configStore, runner, new PolicyEngine(ks1, null), chatStore);
            AntigravityCliResult res = await svcNoHandler.RunTaskAsync(
                new AntigravityCliRequest("Scrivi test", sandbox.ProjectDir));
            Assert.False(res.IsSuccess);
            Assert.Equal(AntigravityCliOutcome.BlockedNoConfirmationHandler, res.Outcome);
            Assert.Equal(0, runner.InvocationCount);
        }

        // 2. User rejects confirmation -> blocked
        using (var ks2 = new KillSwitch())
        {
            var svcDenied = new AntigravityCliService(
                configStore,
                runner,
                new PolicyEngine(ks2, new DelegateConfirmationHandler(_ => false)),
                chatStore);
            AntigravityCliResult res = await svcDenied.RunTaskAsync(
                new AntigravityCliRequest("Scrivi test", sandbox.ProjectDir));
            Assert.False(res.IsSuccess);
            Assert.Equal(AntigravityCliOutcome.BlockedConfirmationDenied, res.Outcome);
            Assert.Equal(0, runner.InvocationCount);
        }

        // 3. User approves confirmation -> executes with redacted preview
        using (var ks3 = new KillSwitch())
        {
            ToolConfirmationRequest? capturedRequest = null;
            var svcApproved = new AntigravityCliService(
                configStore,
                runner,
                new PolicyEngine(ks3, new DelegateConfirmationHandler(req =>
                {
                    capturedRequest = req;
                    return true;
                })),
                chatStore,
                activeApiKeyProvider: () => "SUPER-SECRET-ACTIVE-KEY-999");

            AntigravityCliResult res = await svcApproved.RunTaskAsync(
                new AntigravityCliRequest("Usa SUPER-SECRET-ACTIVE-KEY-999", sandbox.ProjectDir));
            Assert.True(res.IsSuccess);
            Assert.Equal(AntigravityCliOutcome.Succeeded, res.Outcome);
            Assert.Equal(1, runner.InvocationCount);
            Assert.NotNull(capturedRequest);
            Assert.Equal(ToolRiskLevel.DestructiveOrAdmin, capturedRequest!.RiskLevel);
            Assert.DoesNotContain("SUPER-SECRET-ACTIVE-KEY-999", capturedRequest.ArgumentsPreview, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Output_IsRedactedAndTruncated_AndAuditStoresMetadataOnly()
    {
        using var sandbox = new TestSandbox();
        var configStore = new AntigravityCliConfigStore(sandbox.ConfigPath);
        configStore.SaveSettings(new AntigravityCliSettings(
            Enabled: true,
            ExecutablePath: sandbox.FakeAgyExe,
            AllowedWorkspaces: [sandbox.ProjectDir],
            MaxOutputChars: 256));

        var chatStore = new SqliteChatStore(sandbox.DbPath);
        using var killSwitch = new KillSwitch();
        var policyEngine = new PolicyEngine(killSwitch, new DelegateConfirmationHandler(_ => true));

        const string activeKey = "ACTIVE_SECRET_KEY_1234567890";
        const string fakeGoogleKey = "AIzaSyTestFakeKeyValue1234567890123";
        const string fakeGitHubPat = "github_pat_11AAAAAA0000000000_BBBBBBBBBB";
        const string fakePrompt = "PROMPT_CONFIDENZIALE_MAI_IN_AUDIT";

        string noisyStdout =
            $"key={activeKey} google={fakeGoogleKey} gh={fakeGitHubPat} Bearer tok_1234567890 " +
            "-----BEGIN PRIVATE KEY-----\nMIIEFAKEKEYDATA\n-----END PRIVATE KEY-----\n" +
            new string('A', 400);

        var runner = new FakeProcessRunner(_ => new AntigravityProcessRunResult(
            ExitCode: 0,
            StandardOutput: noisyStdout,
            StandardError: "stderr_marker",
            TimedOut: false,
            Cancelled: false,
            DurationMs: 42));

        var service = new AntigravityCliService(
            configStore,
            runner,
            policyEngine,
            chatStore,
            activeApiKeyProvider: () => activeKey);

        AntigravityCliResult result = await service.RunTaskAsync(
            new AntigravityCliRequest(fakePrompt, sandbox.ProjectDir, TriggerSource: "ui"));

        Assert.True(result.IsSuccess);
        Assert.True(result.WasTruncated);
        Assert.Contains("[troncato]", result.Output, StringComparison.Ordinal);
        Assert.Contains(SecretRedactor.Placeholder, result.Output, StringComparison.Ordinal);
        Assert.DoesNotContain(activeKey, result.Output, StringComparison.Ordinal);
        Assert.DoesNotContain(fakeGoogleKey, result.Output, StringComparison.Ordinal);
        Assert.DoesNotContain(fakeGitHubPat, result.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("MIIEFAKEKEYDATA", result.Output, StringComparison.Ordinal);

        IReadOnlyList<AntigravityCliAuditEntry> audit = service.GetRecentAuditEntries();
        Assert.Single(audit);
        AntigravityCliAuditEntry entry = audit[0];
        Assert.Equal("project", entry.WorkspaceName);
        Assert.Equal("agy.exe", entry.ExecutableName);
        Assert.Equal(nameof(AntigravityCliOutcome.Succeeded), entry.Outcome);
        Assert.Equal(0, entry.ExitCode);
        Assert.True(entry.WasTruncated);
        Assert.Equal("OK", entry.Summary);

        // Ensure neither prompt, stdout, secrets, nor full local path appear in audit fields
        string serializedAudit = JsonSerializer.Serialize(entry);
        Assert.DoesNotContain(fakePrompt, serializedAudit, StringComparison.Ordinal);
        Assert.DoesNotContain(activeKey, serializedAudit, StringComparison.Ordinal);
        Assert.DoesNotContain(fakeGoogleKey, serializedAudit, StringComparison.Ordinal);
        Assert.DoesNotContain(sandbox.ProjectDir, serializedAudit, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ProcessTreeRunner_EnforcesTimeout_AndKillsRealProcess()
    {
        using var sandbox = new TestSandbox();
        string pingExe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "ping.exe");
        var runner = new ProcessTreeAntigravityRunner();

        var spec = new AntigravityProcessSpec(
            ExecutablePath: pingExe,
            WorkingDirectory: sandbox.ProjectDir,
            Arguments: ["-n", "15", "127.0.0.1"],
            Timeout: TimeSpan.FromMilliseconds(350));

        AntigravityProcessRunResult runResult = await runner.RunAsync(spec);

        Assert.True(runResult.TimedOut);
        Assert.False(runResult.Cancelled);
        Assert.Null(runResult.ExitCode);
        Assert.True(runResult.DurationMs < 6000, $"Expected fast timeout termination, got {runResult.DurationMs} ms.");
    }

    [Fact]
    public async Task GlobalKillSwitch_BlocksBeforeStart_AndCancelsRunningProcessImmediately()
    {
        using var sandbox = new TestSandbox();
        string pingExe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "ping.exe");
        var sharedKill = new SharedKillSwitchState(sandbox.SharedKillPath);

        // 1. Pre-engaged kill switch blocks service before confirmation or launch
        using (var ksPre = new KillSwitch())
        {
            ksPre.Engage();
            var configStore = new AntigravityCliConfigStore(sandbox.ConfigPath);
            configStore.SaveSettings(new AntigravityCliSettings(
                Enabled: true,
                ExecutablePath: sandbox.FakeAgyExe,
                AllowedWorkspaces: [sandbox.ProjectDir]));
            var chatStore = new SqliteChatStore(sandbox.DbPath);
            var fakeRunner = new FakeProcessRunner();
            int confirmCalls = 0;

            var svc = new AntigravityCliService(
                configStore,
                fakeRunner,
                new PolicyEngine(ksPre, new DelegateConfirmationHandler(_ => { confirmCalls++; return true; })),
                chatStore,
                sharedKillSwitch: sharedKill);

            AntigravityCliResult blocked = await svc.RunTaskAsync(
                new AntigravityCliRequest("Test", sandbox.ProjectDir));
            Assert.False(blocked.IsSuccess);
            Assert.Equal(AntigravityCliOutcome.BlockedKillSwitch, blocked.Outcome);
            Assert.Equal(0, confirmCalls);
            Assert.Equal(0, fakeRunner.InvocationCount);
        }

        // 2. Engaging in-process KillSwitch while real process is running kills it immediately
        using (var ksLive = new KillSwitch())
        {
            var runner = new ProcessTreeAntigravityRunner(sharedKill);
            var spec = new AntigravityProcessSpec(
                ExecutablePath: pingExe,
                WorkingDirectory: sandbox.ProjectDir,
                Arguments: ["-n", "20", "127.0.0.1"],
                Timeout: TimeSpan.FromSeconds(30));

            Task<AntigravityProcessRunResult> runTask = runner.RunAsync(spec, ksLive.Token);
            await Task.Delay(250);
            ksLive.Engage();

            AntigravityProcessRunResult result = await runTask;
            Assert.True(result.Cancelled);
            Assert.False(result.TimedOut);
            Assert.True(result.DurationMs < 6000, $"Expected fast kill-switch termination, got {result.DurationMs} ms.");
        }

        // 3. Engaging cross-process SharedKillSwitchState also kills running process
        {
            var runner = new ProcessTreeAntigravityRunner(sharedKill);
            var spec = new AntigravityProcessSpec(
                ExecutablePath: pingExe,
                WorkingDirectory: sandbox.ProjectDir,
                Arguments: ["-n", "20", "127.0.0.1"],
                Timeout: TimeSpan.FromSeconds(30));

            Task<AntigravityProcessRunResult> runTask = runner.RunAsync(spec);
            await Task.Delay(250);
            sharedKill.SetEngaged(true);

            AntigravityProcessRunResult result = await runTask;
            Assert.True(result.Cancelled);
            Assert.False(result.TimedOut);
            Assert.True(result.DurationMs < 6000, $"Expected fast shared kill-switch termination, got {result.DurationMs} ms.");
        }
    }

    [Fact]
    public async Task RunAntigravityCliTool_IsDestructiveOrAdmin_AndEnforcesPolicyEngine()
    {
        using var sandbox = new TestSandbox();
        var configStore = new AntigravityCliConfigStore(sandbox.ConfigPath);
        configStore.SaveSettings(new AntigravityCliSettings(
            Enabled: true,
            ExecutablePath: sandbox.FakeAgyExe,
            AllowedWorkspaces: [sandbox.ProjectDir]));
        var chatStore = new SqliteChatStore(sandbox.DbPath);
        var runner = new FakeProcessRunner(_ => new AntigravityProcessRunResult(
            ExitCode: 0,
            StandardOutput: "Diff applicato correttamente.",
            StandardError: string.Empty,
            TimedOut: false,
            Cancelled: false,
            DurationMs: 15));

        using var killSwitch = new KillSwitch();
        bool approve = false;
        var policyEngine = new PolicyEngine(killSwitch, new DelegateConfirmationHandler(_ => approve));
        var service = new AntigravityCliService(configStore, runner, policyEngine, chatStore);

        ToolRegistry registry = ToolsCatalog.CreateDefaultRegistry(antigravityCliService: service);
        Assert.True(registry.TryGetTool(AntigravityCliService.ToolName, out IAgentTool? tool));
        Assert.NotNull(tool);
        Assert.Equal(ToolRiskLevel.DestructiveOrAdmin, tool!.Definition.RiskLevel);

        string argsJson = JsonSerializer.Serialize(new
        {
            prompt = "Aggiungi unit test per parser",
            workspace = sandbox.ProjectDir,
            mode = "code",
            timeout_seconds = 30
        });
        using JsonDocument doc = JsonDocument.Parse(argsJson);

        // Policy denies when user rejects
        PolicyEvaluation denied = await policyEngine.EvaluateAsync(AntigravityCliService.ToolName, tool, doc.RootElement);
        Assert.False(denied.IsPermitted);
        Assert.Equal(PolicyDecision.DeniedByUser, denied.Decision);
        Assert.Equal(0, runner.InvocationCount);

        // Policy approves when user confirms, then tool executes cleanly
        approve = true;
        PolicyEvaluation approved = await policyEngine.EvaluateAsync(AntigravityCliService.ToolName, tool, doc.RootElement);
        Assert.True(approved.IsPermitted);
        Assert.Equal(PolicyDecision.ApprovedByUser, approved.Decision);

        ToolExecutionResult exec = await tool.ExecuteAsync(doc.RootElement);
        Assert.True(exec.IsSuccess);
        Assert.Contains("Diff applicato correttamente.", exec.Output, StringComparison.Ordinal);
        Assert.Equal(1, runner.InvocationCount);
        Assert.Equal("tool", service.GetRecentAuditEntries()[0].TriggerSource);
    }

    private sealed class DelegateConfirmationHandler(Func<ToolConfirmationRequest, bool> callback) : IActionConfirmationHandler
    {
        public Task<bool> ConfirmAsync(ToolConfirmationRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(callback(request));
    }

    private sealed class FakeProcessRunner(Func<AntigravityProcessSpec, AntigravityProcessRunResult>? handler = null) : IAntigravityProcessRunner
    {
        private readonly Func<AntigravityProcessSpec, AntigravityProcessRunResult> _handler =
            handler ?? (_ => new AntigravityProcessRunResult(0, "ok", string.Empty, false, false, 10));

        public int InvocationCount { get; private set; }
        public AntigravityProcessSpec? LastSpec { get; private set; }

        public Task<AntigravityProcessRunResult> RunAsync(
            AntigravityProcessSpec spec,
            CancellationToken cancellationToken = default)
        {
            InvocationCount++;
            LastSpec = spec;
            return Task.FromResult(_handler(spec));
        }
    }

    private sealed class TestSandbox : IDisposable
    {
        public string RootDir { get; }
        public string ProjectDir { get; }
        public string ProjectSrcDir { get; }
        public string FakeAgyExe { get; }
        public string ConfigPath { get; }
        public string DbPath { get; }
        public string SharedKillPath { get; }

        public TestSandbox()
        {
            RootDir = Path.Combine(Path.GetTempPath(), "gfw-agy-tests-" + Guid.NewGuid().ToString("N"));
            ProjectDir = Path.Combine(RootDir, "project");
            ProjectSrcDir = Path.Combine(ProjectDir, "src");
            FakeAgyExe = Path.Combine(RootDir, "bin", "agy.exe");
            ConfigPath = Path.Combine(RootDir, "config", "antigravity_cli_config.json");
            DbPath = Path.Combine(RootDir, "db", "test.db");
            SharedKillPath = Path.Combine(RootDir, "kill_switch.engaged");

            Directory.CreateDirectory(ProjectSrcDir);
            Directory.CreateDirectory(Path.GetDirectoryName(FakeAgyExe)!);
            File.WriteAllText(FakeAgyExe, "stub-binary");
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
                // Best-effort temp cleanup.
            }
        }
    }
}
