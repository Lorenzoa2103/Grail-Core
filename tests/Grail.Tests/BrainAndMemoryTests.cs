using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using Grail.Core.Brain;
using Grail.Core.Chat;
using Grail.Core.Config;
using Grail.Core.Gemini;
using Grail.Core.Groq;
using Grail.Core.Memory;
using Grail.Core.Policy;
using Grail.Core.Security;
using Grail.Core.Storage;
using Grail.Core.Tools;
using Grail.Tools.Security;

namespace Grail.Tests;

public sealed class BrainAndMemoryTests : IDisposable
{
    private const string FakeGeminiKey = "AIzaSyFAKE_31_GEMINI_KEY_1234567890abcd";
    private const string FakeGroqKey = "gsk_TEST_31_GROQ_KEY_1234567890abcdef";
    private const string FakeOpenRouterKey = "sk-or-v1-FAKE31OPENROUTERKEY1234567890abcd";
    private const string FakeCustomKey = "sk-FAKE31CUSTOMPROVIDERKEY1234567890abcd";

    private readonly string _tempDir;

    public BrainAndMemoryTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "grail-31-32-" + Guid.NewGuid().ToString("N"));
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
        catch
        {
        }
    }

    [Fact]
    public void BrainUrlValidator_AllowsHttpsAndLoopbackHttp_RejectsRemoteHttpAndCredentials()
    {
        Assert.True(BrainUrlValidator.TryNormalizeChatCompletionsEndpoint("http://localhost:11434/v1", out Uri? ollama, out bool isLoopback, out _));
        Assert.True(isLoopback);
        Assert.Equal("http://localhost:11434/v1/chat/completions", ollama!.AbsoluteUri);

        Assert.True(BrainUrlValidator.TryNormalizeChatCompletionsEndpoint("https://api.deepseek.com/v1/", out Uri? ds, out bool dsLoop, out _));
        Assert.False(dsLoop);
        Assert.Equal("https://api.deepseek.com/v1/chat/completions", ds!.AbsoluteUri);

        Assert.True(BrainUrlValidator.TryNormalizeChatCompletionsEndpoint("https://example.com/v1/chat/completions", out Uri? exact, out _, out _));
        Assert.Equal("https://example.com/v1/chat/completions", exact!.AbsoluteUri);

        Assert.False(BrainUrlValidator.TryNormalizeChatCompletionsEndpoint("http://example.com/v1", out _, out _, out string? errHttp));
        Assert.Contains("HTTPS", errHttp!, StringComparison.OrdinalIgnoreCase);

        Assert.False(BrainUrlValidator.TryNormalizeChatCompletionsEndpoint("https://user:pass@example.com/v1", out _, out _, out _));
        Assert.False(BrainUrlValidator.TryNormalizeChatCompletionsEndpoint("file:///C:/temp", out _, out _, out _));
    }

    [Fact]
    public void BrainConfigStore_RoundTripsDpapiKeysAndSettings_AndRedactorScrubsAllKeyFormats()
    {
        var store = new BrainConfigStore(new DpapiByteProtector(), Path.Combine(_tempDir, "brain"), _ => null);
        Assert.Equal(BrainDefaults.DefaultOpenRouterModel, store.ResolveOpenRouterModel());
        Assert.False(store.ResolveOpenRouterApiKey().IsConfigured);
        Assert.False(store.ResolveCustomApiKey().IsConfigured);

        store.SaveOpenRouterApiKey(FakeOpenRouterKey);
        store.SaveCustomApiKey(FakeCustomKey);
        store.SaveSettings(new BrainSettings(
            ActiveProviderMode: AiProviderMode.Custom,
            OpenRouterModel: "meta-llama/llama-3.3-70b-instruct:free",
            CustomProvider: new CustomProviderSettings(true, "DeepSeek", "https://api.deepseek.com/v1", "deepseek-chat")));

        Assert.Equal(FakeOpenRouterKey, store.ResolveOpenRouterApiKey().ApiKey);
        Assert.Equal(FakeCustomKey, store.ResolveCustomApiKey().ApiKey);
        Assert.Equal("meta-llama/llama-3.3-70b-instruct:free", store.ResolveOpenRouterModel());

        // Plaintext keys must never appear in brain_config.json.
        string rawJson = File.ReadAllText(store.ConfigFilePath);
        Assert.DoesNotContain(FakeOpenRouterKey, rawJson, StringComparison.Ordinal);
        Assert.DoesNotContain(FakeCustomKey, rawJson, StringComparison.Ordinal);

        string scrubbed = SecretRedactor.RedactMultiple($"Keys: {FakeGeminiKey} {FakeGroqKey} {FakeOpenRouterKey} {FakeCustomKey}");
        Assert.DoesNotContain(FakeGeminiKey, scrubbed, StringComparison.Ordinal);
        Assert.DoesNotContain(FakeGroqKey, scrubbed, StringComparison.Ordinal);
        Assert.DoesNotContain(FakeOpenRouterKey, scrubbed, StringComparison.Ordinal);
        Assert.DoesNotContain(FakeCustomKey, scrubbed, StringComparison.Ordinal);

        store.ClearOpenRouterApiKey();
        store.ClearCustomApiKey();
        Assert.False(store.ResolveOpenRouterApiKey().IsConfigured);
        Assert.False(store.ResolveCustomApiKey().IsConfigured);
    }

    [Fact]
    public async Task Cascade_GeminiPrimary_FallsBackToGroq_ThenOpenRouterFree_WithFallbackReason()
    {
        var callLog = new List<string>();
        using var geminiHttp = new HttpClient(new StubHandler((req, _) =>
        {
            string body = req.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
            using JsonDocument doc = JsonDocument.Parse(body);
            string model = doc.RootElement.GetProperty("model").GetString() ?? "";
            callLog.Add($"gemini:{model}");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.TooManyRequests));
        }));
        using var groqHttp = new HttpClient(new StubHandler((_, _) =>
        {
            callLog.Add("groq");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        }));
        using var openAiHttp = new HttpClient(new StubHandler((req, _) =>
        {
            callLog.Add($"openai:{req.RequestUri}");
            Assert.Equal("Bearer", req.Headers.Authorization?.Scheme);
            Assert.Equal(FakeOpenRouterKey, req.Headers.Authorization?.Parameter);
            return Task.FromResult(OpenAiOk("openrouter/free", "Ciao da OpenRouter!"));
        }));

        (ChatService svc, SqliteChatStore store, _, _) = CreateFullService(geminiHttp, groqHttp, openAiHttp);
        ChatConversation conv = svc.EnsureActiveConversation();

        ChatTurnResult turn = await svc.SendMessageAsync(conv.Id, "Ciao Grail!");
        Assert.True(turn.ApiResult.IsSuccess);
        Assert.Equal("OpenRouter · openrouter/free", turn.AssistantMessage?.Model);
        Assert.Contains("passaggio automatico", turn.AssistantMessage!.FallbackReason!, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(
            ["gemini:gemini-3.8-flash", "gemini:gemini-3.5-flash-lite", "groq", "openai:https://openrouter.ai/api/v1/chat/completions"],
            callLog);
        Assert.True(store.GetRecentAuditEntries(10).Count >= 4);
    }

    [Fact]
    public async Task CustomProvider_OllamaLocalWithoutKey_WorksAndHotSwitchesWithoutRestart()
    {
        var seenAuth = new List<string?>();
        int geminiCalls = 0;

        using var geminiHttp = new HttpClient(new StubHandler((_, _) =>
        {
            geminiCalls++;
            return Task.FromResult(GeminiOk("Da Gemini"));
        }));
        using var groqHttp = new HttpClient(new StubHandler((_, _) => throw new InvalidOperationException("Groq not expected")));
        using var openAiHttp = new HttpClient(new StubHandler((req, _) =>
        {
            seenAuth.Add(req.Headers.Authorization?.ToString());
            string body = req.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
            using JsonDocument doc = JsonDocument.Parse(body);
            string model = doc.RootElement.GetProperty("model").GetString() ?? "";
            return Task.FromResult(OpenAiOk(model, $"Locale OK ({model})"));
        }));

        (ChatService svc, _, BrainConfigStore brainStore, _) = CreateFullService(geminiHttp, groqHttp, openAiHttp);
        brainStore.SaveSettings(new BrainSettings(
            ActiveProviderMode: AiProviderMode.Gemini,
            CustomProvider: new CustomProviderSettings(true, "Ollama", "http://localhost:11434/v1", "qwen2.5:7b")));

        ChatConversation conv = svc.EnsureActiveConversation();
        ChatTurnResult t1 = await svc.SendMessageAsync(conv.Id, "Test 1");
        Assert.Equal("gemini-3.8-flash", t1.AssistantMessage?.Model);
        Assert.Equal(1, geminiCalls);

        // Hot-switch to Custom (Ollama) with model override — zero restart.
        svc.SetBrainSelection(AiProviderMode.Custom, "llama3.2:3b");
        ChatTurnResult t2 = await svc.SendMessageAsync(conv.Id, "Test 2");
        Assert.True(t2.ApiResult.IsSuccess);
        Assert.Equal("Ollama · llama3.2:3b", t2.AssistantMessage?.Model);
        Assert.Equal("Locale OK (llama3.2:3b)", t2.AssistantMessage?.Content);
        Assert.Single(seenAuth);
        Assert.Null(seenAuth[0]); // No API key required for local loopback Ollama.

        GeminiConnectionResult conn = await svc.TestCustomProviderConnectionAsync();
        Assert.True(conn.IsSuccess);

        // Kill switch blocks custom connection test.
        svc.EngageKillSwitch();
        GeminiConnectionResult blocked = await svc.TestCustomProviderConnectionAsync();
        Assert.False(blocked.IsSuccess);
    }

    [Fact]
    public async Task RichContext_DefaultIncludesHistoryAndAllCompactedTools_EmergencyModeTrims()
    {
        var captured = new List<string>();
        using var geminiHttp = new HttpClient(new StubHandler((req, _) =>
        {
            captured.Add(req.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
            return Task.FromResult(GeminiOk("Risposta ricca."));
        }));
        using var groqHttp = new HttpClient(new StubHandler((_, _) => throw new InvalidOperationException()));
        using var openAiHttp = new HttpClient(new StubHandler((_, _) => throw new InvalidOperationException()));

        var registry = new ToolRegistry([
            new FakeTool("get_system_status", "Stato CPU e RAM. " + new string('x', 200), ToolRiskLevel.ReadOnly, () => new ToolExecutionResult(true, "{}")),
            new FakeTool("list_directory", "Elenca cartella. " + new string('y', 200), ToolRiskLevel.ReadOnly, () => new ToolExecutionResult(true, "{}")),
            new FakeTool("suspend_pc", "Sospende PC.", ToolRiskLevel.ReversibleWrite, () => new ToolExecutionResult(true, "{}"))
        ]);

        (ChatService svc, SqliteChatStore store, _, _) = CreateFullService(geminiHttp, groqHttp, openAiHttp, registry);
        ChatConversation conv = svc.EnsureActiveConversation();
        store.AddMessage(conv.Id, "user", "Ricorda che lavoro sul progetto Aurora.");
        store.AddMessage(conv.Id, "model", "Capito, progetto Aurora.");

        // 1) Normal mode: rich persona, prior history included, all 3 compacted tools sent even on a general question.
        await svc.SendMessageAsync(conv.Id, "Qual è la capitale dell'Italia?");
        Assert.Contains("progetto Aurora", captured[0], StringComparison.Ordinal);
        Assert.Contains("get_system_status", captured[0], StringComparison.Ordinal);
        Assert.Contains("list_directory", captured[0], StringComparison.Ordinal);
        Assert.Contains("suspend_pc", captured[0], StringComparison.Ordinal);

        // 2) Emergency quota mode: general question trimmed (no tools, no prior history).
        svc.SetBrainSelection(AiProviderMode.Auto, emergencyQuotaMode: true);
        await svc.SendMessageAsync(conv.Id, "Qual è la capitale della Spagna?");
        Assert.DoesNotContain("progetto Aurora", captured[1], StringComparison.Ordinal);
        Assert.DoesNotContain("suspend_pc", captured[1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task Memory4Layers_Remember_SecretRefusal_Recall_Habits_Persona_AndProviderPrivacyGate()
    {
        var capturedGemini = new List<string>();
        var capturedOpenRouter = new List<string>();
        int geminiCall = 0;

        using var geminiHttp = new HttpClient(new StubHandler((req, _) =>
        {
            geminiCall++;
            capturedGemini.Add(req.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
            if (geminiCall >= 3)
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.TooManyRequests));
            }

            return Task.FromResult(GeminiOk("Ricevuto."));
        }));
        using var groqHttp = new HttpClient(new StubHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.TooManyRequests))));
        using var openAiHttp = new HttpClient(new StubHandler((req, _) =>
        {
            capturedOpenRouter.Add(req.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
            return Task.FromResult(OpenAiOk("openrouter/free", "Fallback OK."));
        }));

        (ChatService svc, _, _, MemoryService memory) = CreateFullService(geminiHttp, groqHttp, openAiHttp);

        // Layer 4: Persona card (with secret scrubbed).
        memory.SavePersonaCard(new PersonaCard(
            UserName: "Lorenzo",
            RoleOrContext: "Sviluppatore C#",
            CustomNotes: $"Non includere {FakeGroqKey}"));
        PersonaCard savedCard = memory.GetPersonaCard();
        Assert.Equal("Lorenzo", savedCard.UserName);
        Assert.DoesNotContain(FakeGroqKey, savedCard.CustomNotes, StringComparison.Ordinal);

        // Default export opt-in is OFF.
        Assert.Null(memory.GetExportableSummaryIfOptedIn());
        memory.SaveSettings(memory.GetSettings() with { AllowExportToReportsOrAgentLink = true });
        Assert.Contains("Lorenzo", memory.GetExportableSummaryIfOptedIn()!, StringComparison.Ordinal);
        memory.SaveSettings(MemorySettings.Default); // reset (ShareWithOpenRouter = false, Export = false)

        // Layer 2: "ricordati..." saves preference and rejects secret.
        ChatConversation conv = svc.EnsureActiveConversation();
        ChatTurnResult rememberTurn = await svc.SendMessageAsync(conv.Id, "Ricordati che preferisco risposte brevi con elenchi puntati");
        Assert.NotNull(rememberTurn.MemoryNotice);
        Assert.Single(memory.GetAllFacts());
        Assert.Equal(MemoryCategories.Preference, memory.GetAllFacts()[0].Category);

        int geminiBeforeSecret = geminiCall;
        ChatTurnResult secretTurn = await svc.SendMessageAsync(conv.Id, "Ricordati che la mia password è SuperSegreta123");
        Assert.Equal(geminiBeforeSecret, geminiCall); // Never sent to cloud!
        Assert.Single(memory.GetAllFacts()); // Never saved!
        Assert.Contains("sicurezza", secretTurn.AssistantMessage!.Content, StringComparison.OrdinalIgnoreCase);

        // Recall by relevance injects persona + matching fact into Gemini (allowed).
        await svc.SendMessageAsync(conv.Id, "Come preferisco le risposte con elenchi?");
        Assert.Contains("Lorenzo", capturedGemini[^1], StringComparison.Ordinal);
        Assert.Contains("risposte brevi", capturedGemini[^1], StringComparison.Ordinal);

        // Privacy gate: fallback to OpenRouter (ShareWithOpenRouter = false) must NOT contain memory.
        await svc.SendMessageAsync(conv.Id, "Ciao OpenRouter");
        Assert.Single(capturedOpenRouter);
        Assert.DoesNotContain("Persona utente", capturedOpenRouter[0], StringComparison.Ordinal);
        Assert.DoesNotContain("risposte brevi", capturedOpenRouter[0], StringComparison.Ordinal);

        // Layer 3: Habit profile observes turns prudently (counts only) and resets cleanly.
        memory.ObserveTurn("PcAction", "sii breve", ["get_system_status"]);
        memory.ObserveTurn("PcAction", null, ["get_system_status"]);
        HabitProfile habits = memory.GetHabitProfile();
        Assert.True(habits.TotalTurnsObserved >= 4);
        Assert.Equal("conciso", habits.PreferredResponseStyle);
        memory.ResetHabitProfile();
        Assert.Equal(0, memory.GetHabitProfile().TotalTurnsObserved);

        // Layer 2 CRUD: update & delete.
        string factId = memory.GetAllFacts()[0].Id;
        Assert.True(memory.UpdateFactById(factId, "Preferisco sempre esempi C#", MemoryCategories.Preference));
        Assert.Equal("Preferisco sempre esempi C#", memory.GetAllFacts()[0].Content);
        Assert.True(memory.DeleteFact(factId));
        Assert.Empty(memory.GetAllFacts());
    }

    [Fact]
    public void ContextCompactor_PreservesDecisionsAndPreferences_AndScrubsSecrets()
    {
        var messages = new List<ChatMessage>
        {
            new(1, "c1", "user", "Ciao, parliamo dell'architettura.", null, DateTimeOffset.UtcNow),
            new(2, "c1", "user", "Abbiamo deciso di usare SQLite locale per lo storico.", null, DateTimeOffset.UtcNow),
            new(3, "c1", "user", "Preferisco che le risposte siano sempre in italiano.", null, DateTimeOffset.UtcNow),
            new(4, "c1", "user", $"La mia chiave è {FakeOpenRouterKey} non salvarla.", null, DateTimeOffset.UtcNow)
        };

        EpisodicSummary? summary = ContextCompactor.CompactMessages("c1", null, messages);
        Assert.NotNull(summary);
        Assert.Equal(4, summary!.SummarizedMessageCount);
        Assert.Contains("Decisione/Preferenza", summary.SummaryText, StringComparison.Ordinal);
        Assert.Contains("SQLite locale", summary.SummaryText, StringComparison.Ordinal);
        Assert.Contains("italiano", summary.SummaryText, StringComparison.Ordinal);
        Assert.DoesNotContain(FakeOpenRouterKey, summary.SummaryText, StringComparison.Ordinal);
    }

    [Fact]
    public void UiContracts_ContainHotSwitch_OpenRouter_Custom_AndMemoryTab()
    {
        string root = FindRepoRoot();
        string chatXaml = File.ReadAllText(Path.Combine(root, "src", "Grail.App", "Views", "ChatSectionView.xaml"));
        string settingsXaml = File.ReadAllText(Path.Combine(root, "src", "Grail.App", "Views", "GuidedSettingsSectionView.xaml"));
        string mainXaml = File.ReadAllText(Path.Combine(root, "src", "Grail.App", "MainWindow.xaml"));

        Assert.Contains("ProviderModeComboBox", chatXaml, StringComparison.Ordinal);
        Assert.Contains("OpenRouterApiKeyBox", settingsXaml, StringComparison.Ordinal);
        Assert.Contains("CustomBaseUrlBox", settingsXaml, StringComparison.Ordinal);
        Assert.Contains("Ollama locale", settingsXaml, StringComparison.Ordinal);
        Assert.Contains("MemoryTab", settingsXaml, StringComparison.Ordinal);
        Assert.Contains("PersonaNameBox", settingsXaml, StringComparison.Ordinal);
        // Task 69: pallino di stato nella lista Impostazioni, non nel vecchio menu rapido.
        Assert.DoesNotContain("MenuMemoryDot", mainXaml, StringComparison.Ordinal);
    }

    private (ChatService Service, SqliteChatStore ChatStore, BrainConfigStore BrainStore, MemoryService Memory) CreateFullService(
        HttpClient geminiHttp,
        HttpClient groqHttp,
        HttpClient openAiHttp,
        ToolRegistry? registry = null)
    {
        string runDir = Path.Combine(_tempDir, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(runDir);

        var protector = new DpapiByteProtector();
        var geminiStore = new GeminiApiKeyStore(protector, Path.Combine(runDir, "gem.dpapi"), n => n == GeminiApiKeyStore.ApiKeyEnvVar ? FakeGeminiKey : null);
        var groqStore = new GroqApiKeyStore(protector, Path.Combine(runDir, "groq.dpapi"), n => n == GroqApiKeyStore.ApiKeyEnvVar ? FakeGroqKey : null);
        var brainStore = new BrainConfigStore(protector, Path.Combine(runDir, "brain"), n => n == BrainDefaults.OpenRouterApiKeyEnvVar ? FakeOpenRouterKey : null);
        var chatStore = new SqliteChatStore(Path.Combine(runDir, "grail.db"));
        var memory = new MemoryService(new MemoryStore(Path.Combine(runDir, "memory")), chatStore);

        var service = new ChatService(
            geminiStore,
            new GeminiClient(geminiHttp),
            chatStore,
            registry,
            groqKeyStore: groqStore,
            groqClient: new GroqClient(groqHttp),
            brainConfigStore: brainStore,
            openAiClient: new OpenAiCompatibleClient(openAiHttp),
            memoryService: memory);

        return (service, chatStore, brainStore, memory);
    }

    private static HttpResponseMessage GeminiOk(string reply) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(
            JsonSerializer.Serialize(new { id = "int_ok", outputs = new[] { new { type = "text", text = reply } } }),
            Encoding.UTF8, "application/json")
    };

    private static HttpResponseMessage OpenAiOk(string model, string reply) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(
            JsonSerializer.Serialize(new { id = "cmpl_ok", model, choices = new[] { new { message = new { role = "assistant", content = reply } } } }),
            Encoding.UTF8, "application/json")
    };

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (int i = 0; i < 8 && dir is not null; i++)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Grail.slnx"))) return dir.FullName;
            dir = dir.Parent;
        }
        throw new InvalidOperationException("Repo root not found.");
    }

    private sealed class StubHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> fn) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            fn(request, cancellationToken);
    }

    private sealed class FakeTool(string name, string description, ToolRiskLevel riskLevel, Func<ToolExecutionResult> execute) : IAgentTool
    {
        public ToolDefinition Definition { get; } = new(name, description, riskLevel, JsonDocument.Parse("{\"type\":\"object\"}").RootElement.Clone());
        public Task<ToolExecutionResult> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken = default) =>
            Task.FromResult(execute());
    }
}
