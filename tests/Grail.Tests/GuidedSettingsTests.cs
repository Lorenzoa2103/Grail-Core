using System.Text.Json;
using Grail.Core.Antigravity;
using Grail.Core.Config;
using Grail.Core.Policy;
using Grail.Core.Storage;
using Grail.Core.Sync;
using Grail.Core.Tools;
using Grail.Tools.Actions;
using Grail.Tools.Security;

namespace Grail.Tests;

public sealed class GuidedSettingsTests
{
    [Fact]
    public void TryDetectAgyExecutable_FindsValidAgyExe_AndIgnoresShells()
    {
        string expectedExe = Path.GetFullPath(@"C:\Tools\Antigravity\bin\agy.exe");
        string fakeShell = Path.GetFullPath(@"C:\Windows\System32\powershell.exe");

        string? detected = GuidedSetupHelper.TryDetectAgyExecutable(
            extraCandidatePaths: [fakeShell, expectedExe],
            fileExists: p => string.Equals(p, fakeShell, StringComparison.OrdinalIgnoreCase) ||
                             string.Equals(p, expectedExe, StringComparison.OrdinalIgnoreCase),
            envReader: _ => null);

        Assert.Equal(expectedExe, detected);

        string? none = GuidedSetupHelper.TryDetectAgyExecutable(
            extraCandidatePaths: [fakeShell],
            fileExists: _ => true,
            envReader: _ => null);
        Assert.Null(none);
    }

    [Fact]
    public void CreateWorkspaceDirectory_CreatesSafeFolder_AndRejectsTraversal()
    {
        using var temp = new TempDir();

        string created = GuidedSetupHelper.CreateWorkspaceDirectory(temp.Path, "MioProgettoGrail");
        Assert.True(Directory.Exists(created));
        Assert.Equal(Path.Combine(temp.Path, "MioProgettoGrail"), created);

        Assert.Throws<ArgumentException>(() => GuidedSetupHelper.CreateWorkspaceDirectory(temp.Path, "../escape"));
        Assert.Throws<ArgumentException>(() => GuidedSetupHelper.CreateWorkspaceDirectory(temp.Path, @"sub\nested"));
        Assert.Throws<ArgumentException>(() => GuidedSetupHelper.CreateWorkspaceDirectory(temp.Path, "   "));
    }

    [Fact]
    public void GenerateSecureApiKey_ProducesUniqueHighEntropyKeys()
    {
        string k1 = GuidedSetupHelper.GenerateSecureApiKey();
        string k2 = GuidedSetupHelper.GenerateSecureApiKey();

        Assert.StartsWith("grail_al_", k1, StringComparison.Ordinal);
        Assert.StartsWith("grail_al_", k2, StringComparison.Ordinal);
        Assert.True(k1.Length >= 40);
        Assert.NotEqual(k1, k2);
    }

    [Fact]
    public void BuildExplainErrorPrompt_RedactsSecretsBeforeSendingToChat()
    {
        const string fakeGemini = "AIzaSyFAKEKEY1234567890ABCDEFGHIJKLMN";
        const string fakeCustom = "grail_al_SUPER_SECRET_TEST_VALUE_999";

        string prompt = GuidedSetupHelper.BuildExplainErrorPrompt(
            "Report GitHub",
            $"HTTP 401 with key={fakeGemini} and token={fakeCustom}",
            activeSecrets: [fakeCustom]);

        Assert.Contains("Report GitHub", prompt);
        Assert.DoesNotContain(fakeGemini, prompt, StringComparison.Ordinal);
        Assert.DoesNotContain(fakeCustom, prompt, StringComparison.Ordinal);
    }

    [Fact]
    public void FeatureDiagnostics_DistinguishDisabledNotConfiguredMisconfiguredAndActive()
    {
        using var temp = new TempDir();
        var syncConfig = new ReportSyncConfigStore(new DpapiByteProtector(), temp.Path);
        var syncService = new EncryptedReportSyncService(
            syncConfig,
            new OfflineSyncQueueStore(Path.Combine(temp.Path, "q")),
            new DummySyncTransport());

        // Disabled by default
        FeatureStatusReport disabled = GuidedSetupHelper.EvaluateGitHubSyncStatus(syncService);
        Assert.Equal(FeatureHealthState.Disabled, disabled.State);

        // Enabled without any config -> NotConfigured
        syncService.UpdateSettings(new ReportSyncSettings(true, "", "", "main"));
        FeatureStatusReport notCfg = GuidedSetupHelper.EvaluateGitHubSyncStatus(syncService);
        Assert.Equal(FeatureHealthState.NotConfigured, notCfg.State);

        // Enabled with owner/repo only (missing token & passphrase) -> Misconfigured
        syncService.UpdateSettings(new ReportSyncSettings(true, "user", "repo", "main"));
        FeatureStatusReport miscfg = GuidedSetupHelper.EvaluateGitHubSyncStatus(syncService);
        Assert.Equal(FeatureHealthState.Misconfigured, miscfg.State);
        Assert.Contains("token", miscfg.DetailedReason, StringComparison.OrdinalIgnoreCase);

        // Complete -> Active
        syncService.SaveGitHubToken("github_pat_FAKE_DIAG_TOKEN_123456");
        syncService.SetRecoveryPassphrase("diag-passphrase-2026!", EncryptedReportFormat.MinKdfIterations);
        FeatureStatusReport active = GuidedSetupHelper.EvaluateGitHubSyncStatus(syncService);
        Assert.Equal(FeatureHealthState.Active, active.State);
    }

    [Fact]
    public async Task RunAntigravityCliTool_FromChatWithoutWorkspace_UsesFirstAllowedWorkspace_WithPolicyConfirmation()
    {
        using var temp = new TempDir();
        string fakeExe = Path.Combine(temp.Path, "agy.exe");
        await File.WriteAllTextAsync(fakeExe, "stub");
        string wsDir = GuidedSetupHelper.CreateWorkspaceDirectory(temp.Path, "ChatCodeWorkspace");

        var configStore = new AntigravityCliConfigStore(Path.Combine(temp.Path, "agy_config.json"));
        var runner = new StubAgyRunner();
        var confirmation = new RecordingConfirmationHandler(approve: true);
        var policyEngine = new PolicyEngine(new KillSwitch(), confirmation);
        var store = new SqliteChatStore(Path.Combine(temp.Path, "audit.db"));
        var agyService = new AntigravityCliService(configStore, runner, policyEngine, store);
        agyService.SaveSettings(new AntigravityCliSettings(
            Enabled: true,
            ExecutablePath: fakeExe,
            AllowedWorkspaces: [wsDir],
            DefaultTimeoutSeconds: 30));
        var tool = new RunAntigravityCliTool(agyService);

        using JsonDocument argsDoc = JsonDocument.Parse("""{"prompt": "Scrivi una funzione somma in C#", "mode": "code"}""");

        PolicyEvaluation eval = await policyEngine.EvaluateAsync(tool.Definition.Name, tool, argsDoc.RootElement);
        Assert.True(eval.IsPermitted);
        Assert.Equal(1, confirmation.Calls);

        ToolExecutionResult exec = await tool.ExecuteAsync(argsDoc.RootElement);
        Assert.True(exec.IsSuccess);
        Assert.Equal(wsDir, runner.LastWorkingDirectory);
        Assert.Contains("OK_FROM_AGY", exec.Output);
    }

    private sealed class StubAgyRunner : IAntigravityProcessRunner
    {
        public string? LastWorkingDirectory { get; private set; }

        public Task<AntigravityProcessRunResult> RunAsync(
            AntigravityProcessSpec spec,
            CancellationToken cancellationToken = default)
        {
            LastWorkingDirectory = spec.WorkingDirectory;
            return Task.FromResult(new AntigravityProcessRunResult(
                ExitCode: 0,
                StandardOutput: "OK_FROM_AGY",
                StandardError: string.Empty,
                TimedOut: false,
                Cancelled: false,
                DurationMs: 12));
        }
    }

    private sealed class RecordingConfirmationHandler(bool approve) : IActionConfirmationHandler
    {
        public int Calls { get; private set; }

        public Task<bool> ConfirmAsync(ToolConfirmationRequest request, CancellationToken cancellationToken = default)
        {
            Calls++;
            return Task.FromResult(approve);
        }
    }

    private sealed class DummySyncTransport : IReportSyncTransport
    {
        public Task<RemoteFileReadResult> GetFileAsync(SyncRemoteTarget target, string remotePath, CancellationToken cancellationToken = default) =>
            Task.FromResult(new RemoteFileReadResult(true, false, null, null, 404, "NotFound"));

        public Task<RemoteFileWriteResult> PutFileAsync(SyncRemoteTarget target, string remotePath, byte[] contentBytes, string commitMessage, CancellationToken cancellationToken = default) =>
            Task.FromResult(new RemoteFileWriteResult(true, "sha", 201, 1, "None"));
    }

    private sealed class TempDir : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(),
            "grail-guided-tests-" + Guid.NewGuid().ToString("N"));

        public TempDir() => Directory.CreateDirectory(Path);

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(Path))
                {
                    Directory.Delete(Path, recursive: true);
                }
            }
            catch
            {
                // Ignore cleanup lock in temp.
            }
        }
    }
}

