using System.Text.Json;
using Grail.Core.AgentLink;
using Grail.Core.Antigravity;
using Grail.Core.Chat;
using Grail.Core.Policy;
using Grail.Core.Storage;
using Grail.Core.Tools;
using Grail.Tools;

namespace Grail.Tests;

/// <summary>
/// Task 70 — ponte Antigravity per Muse coordinatore, con doppio finto agy
/// (eventi stream-json finti, nessun segreto reale, nessuna app grafica).
/// </summary>
public sealed class Task70AntigravityBridgeTests
{
    [Fact]
    public void Parser_ReadsInitStepResult_AndConversationId()
    {
        AntigravityParsedEvent init = AntigravityStreamJsonParser.ParseLine(
            """{"type":"init","conversation_id":"conv-123","model":"fake"}""");
        Assert.Equal("init", init.Type);
        Assert.Equal("conv-123", init.ConversationId);

        AntigravityParsedEvent step = AntigravityStreamJsonParser.ParseLine(
            """{"type":"step_update","conversation_id":"conv-123","step":{"text":"Sto leggendo il file"}}""");
        Assert.Equal("step_update", step.Type);
        Assert.Equal("Sto leggendo il file", step.Text);

        AntigravityParsedEvent result = AntigravityStreamJsonParser.ParseLine(
            """{"type":"result","conversation_id":"conv-123","result":"Fatto: diff pronto"}""");
        Assert.Equal("result", result.Type);
        Assert.Equal("Fatto: diff pronto", result.Text);
        Assert.False(result.IsError);

        AntigravityParsedEvent plain = AntigravityStreamJsonParser.ParseLine("riga non json");
        Assert.Equal("output", plain.Type);
        Assert.Equal("riga non json", plain.Text);

        Assert.Equal(
            AntigravityBridgeErrorKind.NotAuthenticated,
            AntigravityStreamJsonParser.ClassifyErrorText("Error: not authenticated, please log in"));
        Assert.Equal(
            AntigravityBridgeErrorKind.QuotaExhausted,
            AntigravityStreamJsonParser.ClassifyErrorText("429 quota exceeded"));
    }

    [Fact]
    public void Guard_BridgeArguments_StreamJsonContinueConversationAndTimeout()
    {
        using var sandbox = new Sandbox();
        var guard = new AntigravityWorkspaceGuard();
        var settings = new AntigravityCliSettings(
            Enabled: true,
            ExecutablePath: sandbox.FakeAgyExe,
            AllowedWorkspaces: [sandbox.ProjectDir]);

        AntigravityValidationResult ok = guard.ValidateBridge(
            settings,
            new AntigravityCliRequest("Fix bug", sandbox.ProjectDir, Mode: AntigravityTaskMode.Code),
            conversationId: "conv-123",
            continueLatest: false,
            timeoutSeconds: 300);
        Assert.True(ok.IsValid);
        Assert.Equal(
            ["-p", "Fix bug", "--output-format", "stream-json", "--add-dir",
             Path.GetFullPath(sandbox.ProjectDir), "--mode", "accept-edits",
             "--print-timeout", "300s", "--conversation", "conv-123"],
            ok.Arguments);

        AntigravityValidationResult cont = guard.ValidateBridge(
            settings,
            new AntigravityCliRequest("Continua", sandbox.ProjectDir, Mode: AntigravityTaskMode.Ask),
            conversationId: null,
            continueLatest: true,
            timeoutSeconds: 60);
        Assert.True(cont.IsValid);
        Assert.Contains("--continue", cont.Arguments);
        Assert.Contains("plan", cont.Arguments);

        AntigravityValidationResult badId = guard.ValidateBridge(
            settings,
            new AntigravityCliRequest("Fix", sandbox.ProjectDir),
            conversationId: "--evil-flag",
            continueLatest: false,
            timeoutSeconds: 60);
        Assert.False(badId.IsValid);
    }

    [Fact]
    public async Task Bridge_PromptStreamsEvents_KeepsConversation_AndContinues()
    {
        using var sandbox = new Sandbox();
        var runner = new FakeAgyRunner(spec =>
        {
            // Eventi NDJSON spezzati a metà riga: il ponte deve ricucirli.
            spec.OnOutput?.Invoke(new AntigravityProcessOutputChunk(false,
                "{\"type\":\"init\",\"conversation_id\":\"conv-9\"}\n{\"type\":\"step_upd"));
            spec.OnOutput?.Invoke(new AntigravityProcessOutputChunk(false,
                "ate\",\"conversation_id\":\"conv-9\",\"step\":{\"text\":\"Lavoro in corso\"}}\n" +
                "{\"type\":\"result\",\"conversation_id\":\"conv-9\",\"result\":\"Diff pronto\"}\n"));
            return new AntigravityProcessRunResult(0, string.Empty, string.Empty, false, false, 25);
        });
        AntigravityBridgeService bridge = sandbox.CreateBridge(runner);

        AntigravityBridgeStartResult start = bridge.StartPrompt(
            new AntigravityBridgePromptRequest("Sistema il parser", sandbox.ProjectDir));
        Assert.True(start.IsSuccess, start.Message);

        AntigravityBridgeStatus done = await bridge.WaitForIdleAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(AntigravityBridgeState.Completed, done.State);
        Assert.Equal("conv-9", done.ConversationId);
        Assert.Equal(AntigravityAuthState.Authenticated, done.AuthState);
        Assert.True(done.Installed);

        AntigravityBridgeEventsPage page = bridge.GetEvents(sinceSeq: 0, maxEvents: 50);
        Assert.Contains(page.Events, e => e.Type == "init" && e.ConversationId == "conv-9");
        Assert.Contains(page.Events, e => e.Type == "step_update" && e.Text.Contains("Lavoro in corso"));
        Assert.Contains(page.Events, e => e.Type == "result" && e.Text.Contains("Diff pronto"));

        // Continuazione senza id esplicito: riusa conversation_id noto.
        AntigravityBridgeStartResult cont = bridge.ContinuePrompt(
            new AntigravityBridgePromptRequest("Ora aggiungi i test", sandbox.ProjectDir));
        Assert.True(cont.IsSuccess, cont.Message);
        await bridge.WaitForIdleAsync(TimeSpan.FromSeconds(5));
        Assert.NotNull(runner.LastSpec);
        Assert.Contains("--conversation", runner.LastSpec!.Arguments);
        Assert.Contains("conv-9", runner.LastSpec.Arguments);
        Assert.Equal(2, runner.InvocationCount);
        Assert.Equal("muse", bridge.GetRecentAuditEntries()[0].TriggerSource);
    }

    [Fact]
    public async Task Bridge_StopKillsSession_AndBusyIsDeclared()
    {
        using var sandbox = new Sandbox();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var runner = new FakeAgyRunner(async (_, ct) =>
        {
            started.TrySetResult();
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(30), ct);
                return new AntigravityProcessRunResult(0, string.Empty, string.Empty, false, false, 30000);
            }
            catch (OperationCanceledException)
            {
                return new AntigravityProcessRunResult(null, string.Empty, string.Empty, false, true, 120);
            }
        });
        AntigravityBridgeService bridge = sandbox.CreateBridge(runner);

        Assert.True(bridge.StartPrompt(
            new AntigravityBridgePromptRequest("Lavoro lungo", sandbox.ProjectDir)).IsSuccess);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.True(bridge.IsRunning);

        AntigravityBridgeStartResult busy = bridge.StartPrompt(
            new AntigravityBridgePromptRequest("Altro prompt", sandbox.ProjectDir));
        Assert.False(busy.IsSuccess);
        Assert.Equal(AntigravityBridgeErrorKind.SessionBusy, busy.ErrorKind);

        Assert.True(bridge.Stop());
        AntigravityBridgeStatus stopped = await bridge.WaitForIdleAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(AntigravityBridgeState.Stopped, stopped.State);
        Assert.False(bridge.Stop());
    }

    [Fact]
    public async Task Bridge_HonestErrors_DisabledNotInstalledAuthQuota()
    {
        using var sandbox = new Sandbox();
        var runner = new FakeAgyRunner(_ =>
            new AntigravityProcessRunResult(1, string.Empty, "Error: not authenticated, please log in", false, false, 10));

        // Disattivato
        AntigravityBridgeService disabled = sandbox.CreateBridge(runner, enabled: false);
        AntigravityBridgeStartResult off = disabled.StartPrompt(
            new AntigravityBridgePromptRequest("Fix", sandbox.ProjectDir));
        Assert.False(off.IsSuccess);
        Assert.Equal(AntigravityBridgeErrorKind.Disabled, off.ErrorKind);
        Assert.Equal(0, runner.InvocationCount);

        // agy assente
        AntigravityBridgeService missing = sandbox.CreateBridge(
            runner, executablePath: Path.Combine(sandbox.RootDir, "bin", "agy-missing.exe"));
        AntigravityBridgeStartResult notInstalled = missing.StartPrompt(
            new AntigravityBridgePromptRequest("Fix", sandbox.ProjectDir));
        Assert.False(notInstalled.IsSuccess);
        Assert.Equal(AntigravityBridgeErrorKind.NotInstalled, notInstalled.ErrorKind);
        Assert.False(missing.GetStatus().Installed);

        // Non autenticata
        AntigravityBridgeService bridge = sandbox.CreateBridge(runner);
        Assert.True(bridge.StartPrompt(
            new AntigravityBridgePromptRequest("Fix", sandbox.ProjectDir)).IsSuccess);
        AntigravityBridgeStatus auth = await bridge.WaitForIdleAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(AntigravityBridgeState.Failed, auth.State);
        Assert.Equal(AntigravityBridgeErrorKind.NotAuthenticated, auth.LastErrorKind);
        Assert.Equal(AntigravityAuthState.NotAuthenticated, auth.AuthState);

        // Quota
        var quotaRunner = new FakeAgyRunner(_ =>
            new AntigravityProcessRunResult(1, string.Empty, "429 quota exceeded", false, false, 10));
        AntigravityBridgeService quotaBridge = sandbox.CreateBridge(quotaRunner);
        Assert.True(quotaBridge.StartPrompt(
            new AntigravityBridgePromptRequest("Fix", sandbox.ProjectDir)).IsSuccess);
        AntigravityBridgeStatus quota = await quotaBridge.WaitForIdleAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(AntigravityBridgeErrorKind.QuotaExhausted, quota.LastErrorKind);
        Assert.Equal(AntigravityAuthState.QuotaExhausted, quota.AuthState);
    }

    [Fact]
    public async Task RemoteExecutor_BridgeCommands_PromptEventsStatusStop_WithPolicy()
    {
        using var sandbox = new Sandbox();
        var runner = new FakeAgyRunner(spec =>
        {
            spec.OnOutput?.Invoke(new AntigravityProcessOutputChunk(false,
                "{\"type\":\"init\",\"conversation_id\":\"conv-r\"}\n" +
                "{\"type\":\"result\",\"conversation_id\":\"conv-r\",\"result\":\"Fatto da remoto\"}\n"));
            return new AntigravityProcessRunResult(0, string.Empty, string.Empty, false, false, 20);
        });
        int confirmCalls = 0;
        var policy = new PolicyEngine(new KillSwitch(), new DelegateHandler(_ =>
        {
            confirmCalls++;
            return true;
        }));
        AntigravityBridgeService bridge = sandbox.CreateBridge(runner, policy);
        var executor = new RemoteCommandExecutor(
            new ToolRegistry([]), policy, sandbox.Store, antigravityBridge: bridge);
        byte[] signingKey = RemoteCommandSigner.DeriveSigningKey("test-bridge-key-not-a-secret");
        DateTimeOffset now = DateTimeOffset.UtcNow;

        // Prompt con attesa blocco eventi
        (RemoteCommandResultPayload promptRes, _) = await executor.ExecuteAsync(
            Signed(signingKey, "b1", AntigravityBridgeService.PromptCommandName,
                JsonSerializer.Serialize(new
                {
                    prompt = "Sistema il parser",
                    workspace = sandbox.ProjectDir,
                    mode = "code",
                    wait_seconds = 5
                }), now),
            "primary-pc", signingKey);
        Assert.Equal("completed", promptRes.Status);
        Assert.Contains("conv-r", promptRes.DashboardDetail);
        Assert.Contains("Fatto da remoto", promptRes.DashboardDetail);
        Assert.Equal(1, confirmCalls); // stessa policy esistente per prompt DestructiveOrAdmin

        // Eventi a blocchi
        (RemoteCommandResultPayload eventsRes, _) = await executor.ExecuteAsync(
            Signed(signingKey, "b2", AntigravityBridgeService.EventsCommandName,
                """{"since_seq":0,"max_events":2}""", now),
            "primary-pc", signingKey);
        Assert.Equal("completed", eventsRes.Status);
        Assert.Contains("next_seq", eventsRes.DashboardDetail);

        // Stato (sola lettura, nessuna conferma)
        (RemoteCommandResultPayload statusRes, _) = await executor.ExecuteAsync(
            Signed(signingKey, "b3", AntigravityBridgeService.StatusCommandName, "{}", now),
            "primary-pc", signingKey);
        Assert.Equal("completed", statusRes.Status);
        Assert.Contains("Authenticated", statusRes.DashboardDetail);
        Assert.Equal(1, confirmCalls);

        // Stop senza sessione: dichiarato, immediato
        (RemoteCommandResultPayload stopRes, _) = await executor.ExecuteAsync(
            Signed(signingKey, "b4", AntigravityBridgeService.StopCommandName, "{}", now),
            "primary-pc", signingKey);
        Assert.Equal("completed", stopRes.Status);
        Assert.Contains("Nessuna sessione", stopRes.WhatsAppSummary);
        Assert.Equal(1, confirmCalls);
    }

    [Fact]
    public void Chat_NoLongerInvokesAgy_RegistryRouterAndSlash()
    {
        ToolRegistry registry = ToolsCatalog.CreateDefaultRegistry();
        Assert.False(registry.TryGetTool("run_antigravity_cli", out _));
        Assert.DoesNotContain(registry.Definitions, d =>
            d.Name.Contains("antigravity", StringComparison.OrdinalIgnoreCase));

        ChatIntentClassification code = ChatIntentRouter.Classify("chiedi ad agy di fixare il bug nel repo");
        Assert.Equal(ChatToolCategory.None, code.Categories & ChatToolCategory.CodeAndAgy);
        Assert.Equal(ChatToolCategory.None, ChatIntentRouter.GetToolCategory("run_antigravity_cli"));

        SlashCommandItem agy = SlashCommandCatalog.BuildCatalog()
            .Single(c => c.Command == "/agy");
        Assert.False(agy.AcceptsArguments);
        Assert.Equal(SlashCommandKind.Navigation, agy.Kind);
    }

    private static RemoteCommandEnvelope Signed(
        byte[] signingKey, string id, string toolName, string argsJson, DateTimeOffset now)
    {
        string nonce = Guid.NewGuid().ToString("N");
        string hash = RemoteCommandSigner.ComputeArgumentsSha256(argsJson);
        DateTimeOffset expires = now.AddMinutes(2);
        string signature = RemoteCommandSigner.ComputeSignature(
            signingKey, id, "primary-pc", toolName, hash, nonce, now, expires, whatsAppConfirmed: false);
        return new RemoteCommandEnvelope(
            Id: id,
            DeviceId: "primary-pc",
            ToolName: toolName,
            ArgumentsJson: argsJson,
            ArgumentsSha256: hash,
            Nonce: nonce,
            Signature: signature,
            WhatsAppConfirmed: false,
            WhatsAppConfirmationRef: null,
            IssuedUtc: now,
            ExpiresUtc: expires);
    }

    private sealed class DelegateHandler(Func<ToolConfirmationRequest, bool> callback) : IActionConfirmationHandler
    {
        public Task<bool> ConfirmAsync(ToolConfirmationRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(callback(request));
    }

    private sealed class FakeAgyRunner : IAntigravityProcessRunner
    {
        private readonly Func<AntigravityProcessSpec, CancellationToken, Task<AntigravityProcessRunResult>> _handler;

        public FakeAgyRunner(Func<AntigravityProcessSpec, AntigravityProcessRunResult> handler) =>
            _handler = (spec, _) => Task.FromResult(handler(spec));

        public FakeAgyRunner(Func<AntigravityProcessSpec, CancellationToken, Task<AntigravityProcessRunResult>> handler) =>
            _handler = handler;

        public int InvocationCount { get; private set; }
        public AntigravityProcessSpec? LastSpec { get; private set; }

        public Task<AntigravityProcessRunResult> RunAsync(
            AntigravityProcessSpec spec,
            CancellationToken cancellationToken = default)
        {
            InvocationCount++;
            LastSpec = spec;
            return _handler(spec, cancellationToken);
        }
    }

    private sealed class Sandbox : IDisposable
    {
        public string RootDir { get; }
        public string ProjectDir { get; }
        public string FakeAgyExe { get; }
        public SqliteChatStore Store { get; }
        private readonly string _configPath;

        public Sandbox()
        {
            RootDir = Path.Combine(Path.GetTempPath(), "grail-t70-tests-" + Guid.NewGuid().ToString("N"));
            ProjectDir = Path.Combine(RootDir, "project");
            FakeAgyExe = Path.Combine(RootDir, "bin", "agy.exe");
            _configPath = Path.Combine(RootDir, "config", "antigravity_cli_config.json");
            Directory.CreateDirectory(ProjectDir);
            Directory.CreateDirectory(Path.GetDirectoryName(FakeAgyExe)!);
            File.WriteAllText(FakeAgyExe, "stub-binary");
            Store = new SqliteChatStore(Path.Combine(RootDir, "db", "test.db"));
        }

        public AntigravityBridgeService CreateBridge(
            IAntigravityProcessRunner runner,
            PolicyEngine? policy = null,
            bool enabled = true,
            string? executablePath = null)
        {
            var configStore = new AntigravityCliConfigStore(_configPath);
            configStore.SaveSettings(new AntigravityCliSettings(
                Enabled: enabled,
                ExecutablePath: executablePath ?? FakeAgyExe,
                AllowedWorkspaces: [ProjectDir],
                DefaultTimeoutSeconds: 120));
            policy ??= new PolicyEngine(new KillSwitch(), new DelegateHandler(_ => true));
            return new AntigravityBridgeService(configStore, runner, policy, Store);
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
