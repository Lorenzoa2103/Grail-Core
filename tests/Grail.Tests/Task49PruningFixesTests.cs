using System.Net;
using System.Text;
using System.Text.Json;
using Grail.Core.Autonomy;
using Grail.Core.Brain;
using Grail.Core.Chat;
using Grail.Core.Config;
using Grail.Core.DelegatedWorker;
using Grail.Core.FileNavigation;
using Grail.Core.Gemini;
using Grail.Core.Integrations;
using Grail.Core.Policy;
using Grail.Core.Security;
using Grail.Core.Storage;
using Grail.Core.Tools;
using Grail.Core.UiAutomation;
using Grail.Core.Vision;
using Microsoft.Data.Sqlite;

namespace Grail.Tests;

public sealed class Task49PruningFixesTests : IDisposable
{
    private readonly string _tempDir;

    public Task49PruningFixesTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"grail-task49-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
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
        catch { }
    }

    [Fact]
    public void ScreenContextCommandDetector_CatchesNaturalQuestions_AndRefusals()
    {
        Assert.Equal(ScreenCommandKind.CheckEyesStatus, ScreenContextCommandDetector.Detect("vedi il mio schermo?").Kind);
        Assert.Equal(ScreenCommandKind.CheckEyesStatus, ScreenContextCommandDetector.Detect("Puoi vedere lo schermo?").Kind);
        Assert.Equal(ScreenCommandKind.CheckEyesStatus, ScreenContextCommandDetector.Detect("hai gli occhi attivi?").Kind);
        Assert.Equal(ScreenCommandKind.DescribeCurrentView, ScreenContextCommandDetector.Detect("cosa vedi?").Kind);
        Assert.Equal(ScreenCommandKind.DescribeCurrentView, ScreenContextCommandDetector.Detect("che app ho aperto?").Kind);
        Assert.Equal(ScreenCommandKind.None, ScreenContextCommandDetector.Detect("non vedi l'ora di iniziare?").Kind);

        Assert.True(ScreenContextCommandDetector.LooksLikeScreenAccessDenial("Mi dispiace, non posso vedere il tuo schermo per motivi di privacy."));
        Assert.True(ScreenContextCommandDetector.LooksLikeScreenAccessDenial("Non ho accesso continuo allo schermo."));
        Assert.False(ScreenContextCommandDetector.LooksLikeScreenAccessDenial("Vedo la finestra di Visual Studio Code."));
    }

    [Fact]
    public async Task CopilotEyes_MissingContext_ReturnsHonestDeterministicReply_WithoutCallingModel()
    {
        var db = new SqliteChatStore(Path.Combine(_tempDir, "eyes-missing.db"));
        var keyStore = new GeminiApiKeyStore(new StubProtector(), Path.Combine(_tempDir, "gem.bin"), _ => "AIzaFakeKey1234567890123456789012345");
        var probe = new FakeProbe { Next = null };
        using var ks = new KillSwitch();
        await using var eyes = new CopilotEyesCoordinator(new CopilotEyesConfigStore(Path.Combine(_tempDir, "eyes.json")), probe, ks, currentProcessId: 9999);
        eyes.SetEnabled(true);

        int httpCalls = 0;
        var handler = new FakeHttpHandler(_ =>
        {
            httpCalls++;
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        var gemini = new GeminiClient(new HttpClient(handler));
        var chat = new ChatService(keyStore, gemini, db, policyEngine: new PolicyEngine(ks, new AllowAllConfirm()), copilotEyesCoordinator: eyes);
        ChatConversation conv = db.CreateConversation();

        ChatTurnResult res = await chat.SendMessageAsync(conv.Id, "vedi il mio schermo?");

        Assert.Equal(0, httpCalls);
        Assert.NotNull(res.AssistantMessage);
        Assert.Contains("Occhi co-pilota", res.AssistantMessage!.Content, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("pronti su richiesta", res.AssistantMessage.Content, StringComparison.OrdinalIgnoreCase);
        Assert.False(ScreenContextCommandDetector.LooksLikeScreenAccessDenial(res.AssistantMessage.Content));
    }

    [Fact]
    public async Task CopilotEyes_EmergencyQuotaMode_ExplicitScreenRequest_ReadsOnDemandAndOverridesRefusal()
    {
        var db = new SqliteChatStore(Path.Combine(_tempDir, "eyes-refusal.db"));
        var keyStore = new GeminiApiKeyStore(new StubProtector(), Path.Combine(_tempDir, "gem.bin"), _ => "AIzaFakeKey1234567890123456789012345");
        var brainStore = new BrainConfigStore(new StubProtector(), Path.Combine(_tempDir, "brain"));
        brainStore.SaveSettings(BrainSettings.Default with { ActiveProviderMode = AiProviderMode.Gemini, EmergencyQuotaMode = true });

        var probe = new FakeProbe
        {
            Next = new RawForegroundScreenSample(
                WindowHandle: 42,
                ProcessId: 1234,
                ProcessName: "Code",
                RawTitle: "Grail - Visual Studio Code",
                WindowClassName: "Chrome_WidgetWin_1",
                IsMinimized: false,
                Controls: [new UiControlNode("btn1", "Esplora risorse", "Button", "Button", true, false, false, ["Invoke"], null, 1, 0)],
                FocusedControl: null,
                IdleTimeMs: 0,
                VisibleTextOnDemand: "Program.cs")
        };
        using var ks = new KillSwitch();
        await using var eyes = new CopilotEyesCoordinator(new CopilotEyesConfigStore(Path.Combine(_tempDir, "eyes.json")), probe, ks, currentProcessId: 9999);
        eyes.SetEnabled(true);
        // Nessuna lettura preliminare: deve partire solo dalla domanda esplicita sotto.

        string? capturedBody = null;
        var handler = new FakeHttpHandler(async req =>
        {
            capturedBody = await req.Content!.ReadAsStringAsync();
            string json = JsonSerializer.Serialize(new
            {
                id = "int_1",
                status = "completed",
                outputs = new[]
                {
                    new { type = "text", text = "Mi dispiace, non posso vedere il tuo schermo per motivi di privacy." }
                }
            });
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            };
        });

        var gemini = new GeminiClient(new HttpClient(handler));
        var chat = new ChatService(keyStore, gemini, db, policyEngine: new PolicyEngine(ks, new AllowAllConfirm()),
            brainConfigStore: brainStore, copilotEyesCoordinator: eyes);
        ChatConversation conv = db.CreateConversation();

        ChatTurnResult res = await chat.SendMessageAsync(conv.Id, "cosa vedi?");

        Assert.NotNull(capturedBody);
        Assert.Contains("Visual Studio Code", capturedBody!, StringComparison.OrdinalIgnoreCase);
        Assert.NotNull(res.AssistantMessage);
        Assert.False(ScreenContextCommandDetector.LooksLikeScreenAccessDenial(res.AssistantMessage!.Content));
        Assert.Contains("Visual Studio Code", res.AssistantMessage.Content, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void OllamaAndSentryAndFirstRun_DefaultsAndConfigWork()
    {
        Assert.Equal(OllamaDefaults.SmallModel, OllamaService.RecommendModelForRamGb(8));
        Assert.Equal(OllamaDefaults.MediumModel, OllamaService.RecommendModelForRamGb(16));
        Assert.Equal(OllamaDefaults.LargeModel, OllamaService.RecommendModelForRamGb(32));

        var brainStore = new BrainConfigStore(new StubProtector(), Path.Combine(_tempDir, "brain2"));
        var ollama = new OllamaService(brainStore, fileExists: _ => false, envReader: _ => null);
        BrainSettings configured = ollama.ConfigureInBrain("qwen2.5:7b", activateImmediately: false, includeInCascade: true);
        Assert.True(configured.CustomProvider!.Enabled);
        Assert.Equal(OllamaDefaults.DefaultBaseUrl, configured.CustomProvider.BaseUrl);
        Assert.Equal(FeatureHealthState.Active, GuidedSetupHelper.EvaluateCustomProviderStatus(brainStore).State);

        var sentryStore = new CrashReportingConfigStore(Path.Combine(_tempDir, "sentry.json"), k => k == CrashReportingSettings.DsnEnvVar ? "https://abc@o1.ingest.sentry.io/123" : null);
        Assert.False(sentryStore.Load().Enabled);
        Assert.False(CrashReportingConfigStore.TryValidateDsn("http://insecure@example.com/1", out _));
        Assert.True(CrashReportingConfigStore.TryValidateDsn("https://abc@o1.ingest.sentry.io/123", out _));
        Assert.Equal("https://abc@o1.ingest.sentry.io/123", sentryStore.ResolveEffectiveDsn());

        var frStore = new FirstRunConfigStore(Path.Combine(_tempDir, "onboarding.json"));
        Assert.False(frStore.Load().Completed);
        Assert.False(frStore.Load().AdvancedSettingsVisible);
        frStore.Save(new FirstRunState(true, DateTimeOffset.UtcNow, true));
        Assert.True(frStore.Load().Completed);
        Assert.True(frStore.Load().AdvancedSettingsVisible);
    }

    [Fact]
    public async Task ImplicitAwayQueue_FromChatAndVoice_SchedulesSafeAndBlocksForbidden()
    {
        var store = new AutonomyStore(Path.Combine(_tempDir, "autonomy"));
        var fileCfg = new FileNavigationConfigStore(Path.Combine(_tempDir, "files.json"));
        using var ks = new KillSwitch();
        var svc = new SafeAutonomyService(store, fileCfg, ks);

        ConversationalConfigResult safe = await svc.TryHandleChatMessageAsync("c1", "Hey Grail, tra un'ora controlla lo stato del PC");
        Assert.True(safe.Matched);
        Assert.True(safe.Applied);
        IReadOnlyList<AwayTaskItem> tasks = svc.GetAwayTasks();
        Assert.Single(tasks);
        Assert.Equal(AwayTaskStatus.Pending, tasks[0].Status);
        Assert.NotNull(tasks[0].ScheduledForUtc);

        ConversationalConfigResult blocked = await svc.TryHandleChatMessageAsync("c1", "tra 30 minuti elimina tutti i file");
        Assert.True(blocked.Matched);
        Assert.False(blocked.Applied);
        Assert.Contains(svc.GetAwayTasks(), t => t.Status == AwayTaskStatus.Blocked);
    }

    [Fact]
    public void TokenUsageByProvider_AggregatesAndMigratesLegacySchema()
    {
        string dbPath = Path.Combine(_tempDir, "legacy.db");
        using (var conn = new SqliteConnection($"Data Source={dbPath}"))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE chat_routing_audit_log (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    timestamp_utc TEXT NOT NULL,
                    conversation_id TEXT NULL,
                    intent TEXT NOT NULL,
                    estimated_tokens INTEGER NOT NULL,
                    tools_count INTEGER NOT NULL,
                    history_count INTEGER NOT NULL,
                    was_escalated INTEGER NOT NULL,
                    had_fallback INTEGER NOT NULL,
                    model_used TEXT NOT NULL,
                    is_success INTEGER NOT NULL,
                    summary TEXT NOT NULL
                );
                """;
            cmd.ExecuteNonQuery();
        }

        var store = new SqliteChatStore(dbPath);
        store.AppendChatRoutingAuditEntry("c1", "GeneralQuestion", 100, 0, 0, false, false, "gemini-3.8-flash", true, "OK", outputTokens: 50);
        store.AppendChatRoutingAuditEntry("c1", "GeneralQuestion", 200, 0, 0, false, false, "Groq · openai/gpt-oss-120b", true, "OK", outputTokens: 80);
        store.AppendChatRoutingAuditEntry("c1", "GeneralQuestion", 300, 0, 0, false, false, "Ollama · qwen2.5:7b", true, "OK", outputTokens: 100);
        store.AppendChatRoutingAuditEntry("c1", "GeneralQuestion", 999, 0, 0, false, false, "gemini-3.8-flash", false, "Error", outputTokens: 0);

        IReadOnlyList<ProviderTokenUsageSummary> usage = store.GetTokenUsageByProvider();
        Assert.Equal(3, usage.Count);
        Assert.Equal(400, usage.Single(u => u.Provider == "Ollama (locale)").AllTimeTotalTokens);
        Assert.Equal(280, usage.Single(u => u.Provider == "Groq").AllTimeTotalTokens);
        Assert.Equal(150, usage.Single(u => u.Provider == "Gemini").AllTimeTotalTokens);
    }

    [Fact]
    public async Task DelegatedWorker_SwitchingToZapier_StopsRunningN8nProcess()
    {
        var cfgStore = new DelegatedWorkerConfigStore(Path.Combine(_tempDir, "dw.json"));
        var secStore = new DelegatedWorkerSecretStore(new StubProtector(), Path.Combine(_tempDir, "dw-sec"));
        var runtime = new FakeN8nRuntime { IsManagedProcessRunning = true };
        using var ks = new KillSwitch();
        await using var svc = new DelegatedWorkerService(cfgStore, secStore, runtime, new HttpClient(), new PolicyEngine(ks, new AllowAllConfirm()), ks);

        await svc.SetActiveEngineAsync(DelegatedWorkerEngine.ZapierCloud);
        Assert.Equal(1, runtime.StopCalls);
        Assert.False(runtime.IsManagedProcessRunning);
    }

    private sealed class StubProtector : IByteProtector
    {
        public byte[] Protect(byte[] plainBytes) => [.. plainBytes];
        public byte[] Unprotect(byte[] protectedBytes) => [.. protectedBytes];
    }

    private sealed class AllowAllConfirm : IActionConfirmationHandler
    {
        public Task<bool> ConfirmAsync(ToolConfirmationRequest request, CancellationToken cancellationToken = default) => Task.FromResult(true);
    }

    private sealed class FakeProbe : ICopilotScreenProbe
    {
        public RawForegroundScreenSample? Next { get; set; }
        public RawForegroundScreenSample? ProbeForeground(int maxControls, bool includeVisibleText, long? fallbackWindowHandle = null, CancellationToken cancellationToken = default) => Next;
    }

    private sealed class FakeHttpHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> fn) : HttpMessageHandler
    {
        public FakeHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> syncFn)
            : this(req => Task.FromResult(syncFn(req))) { }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => fn(request);
    }

    private sealed class FakeN8nRuntime : IN8nRuntimeManager
    {
        public bool IsManagedProcessRunning { get; set; }
        public int StopCalls { get; private set; }
        public N8nEnvironmentStatus InspectEnvironment(int port) => new(true, "node", "22.0", null, true, "n8n", "1.0", "local", IsManagedProcessRunning, false, $"http://127.0.0.1:{port}", "OK");
        public Task<bool> CheckHealthAsync(int port, CancellationToken cancellationToken = default) => Task.FromResult(IsManagedProcessRunning);
        public Task<N8nInstallResult> InstallN8nAsync(CancellationToken cancellationToken = default) => Task.FromResult(new N8nInstallResult(true, "OK", "1.0", "n8n", "npm", false));
        public Task<N8nInstallResult> InstallNodeGuidedAsync(CancellationToken cancellationToken = default) => Task.FromResult(new N8nInstallResult(true, "OK", "22.0", "node", "winget", false));
        public Task<N8nProcessResult> StartAsync(int port, string encryptionKey, CancellationToken cancellationToken = default) { IsManagedProcessRunning = true; return Task.FromResult(new N8nProcessResult(true, true, "OK")); }
        public Task<N8nProcessResult> StopAsync(CancellationToken cancellationToken = default) { StopCalls++; IsManagedProcessRunning = false; return Task.FromResult(new N8nProcessResult(true, false, "Stopped")); }
        public bool TryOpenEditorInBrowser(int port, out string message) { message = "OK"; return true; }
        public bool TryOpenExternalUrl(string url, out string message) { message = "OK"; return true; }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
