using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Grail.Core.Chat;
using Grail.Core.Config;
using Grail.Core.Gemini;
using Grail.Core.Groq;
using Grail.Core.Policy;
using Grail.Core.Security;
using Grail.Core.Storage;
using Grail.Core.Tools;
using Grail.Tools.Security;

namespace Grail.Tests;

public sealed class GrailChatLadderTests : IDisposable
{
    private readonly string _tempDir;

    public GrailChatLadderTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "grail-chat-ladder-" + Guid.NewGuid().ToString("N"));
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
            // Ignore temp cleanup lock.
        }
    }

    [Fact]
    public void GroqApiKeyStore_RoundTripsDpapiAndModel_AndSecretRedactorScrubsGroqKey()
    {
        const string fakeGroqKey = "gsk_TEST_FAKE_GROQ_KEY_1234567890abcdef";
        string dpapiPath = Path.Combine(_tempDir, "groq_api_key.dpapi");
        var store = new GroqApiKeyStore(new DpapiByteProtector(), dpapiPath, _ => null);

        Assert.False(store.ResolveApiKey().IsConfigured);
        Assert.Equal(GroqApiKeyStore.DefaultModel, store.ResolveModel());

        store.SaveToDpapi(fakeGroqKey);
        store.SaveModel("llama-3.3-70b-versatile");

        ApiKeyResolution resolved = store.ResolveApiKey();
        Assert.True(resolved.IsConfigured);
        Assert.Equal(ApiKeySource.Dpapi, resolved.Source);
        Assert.Equal(fakeGroqKey, resolved.ApiKey);
        Assert.Equal("llama-3.3-70b-versatile", store.ResolveModel());

        // Redaction scrubs gsk_ keys automatically
        string scrubbed = SecretRedactor.Redact($"Auth failed for {fakeGroqKey}", null);
        Assert.DoesNotContain(fakeGroqKey, scrubbed, StringComparison.Ordinal);

        store.ClearDpapi();
        Assert.False(store.ResolveApiKey().IsConfigured);
    }

    [Fact]
    public async Task GrailChatLadder_UsesGroqFirst_AndStoresModelBadgeWithoutCallingGemini()
    {
        const string fakeGroqKey = "gsk_TEST_GROQ_PRIMARY_9876543210abcdef";
        const string fakeGeminiKey = "AIzaSyFAKE_GEMINI_KEY_UNUSED_123456789";
        int groqCalls = 0;
        int geminiCalls = 0;

        using var groqHttp = new HttpClient(new StubHandler(req =>
        {
            groqCalls++;
            Assert.Equal("Bearer", req.Headers.Authorization?.Scheme);
            Assert.Equal(fakeGroqKey, req.Headers.Authorization?.Parameter);
            return JsonResponse(HttpStatusCode.OK, """
                {
                  "id": "chatcmpl-1",
                  "model": "openai/gpt-oss-120b",
                  "choices": [
                    { "message": { "role": "assistant", "content": "Ciao da Groq!" } }
                  ]
                }
                """);
        }));

        using var geminiHttp = new HttpClient(new StubHandler(_ =>
        {
            geminiCalls++;
            return JsonResponse(HttpStatusCode.OK, """{"id":"int_1","outputs":[{"type":"text","text":"Gemini"}]}""");
        }));

        ChatService service = CreateLadderService(fakeGroqKey, fakeGeminiKey, groqHttp, geminiHttp);
        ChatConversation conv = service.EnsureActiveConversation();

        ChatTurnResult turn = await service.SendMessageAsync(conv.Id, "Ciao Grail!");

        Assert.True(turn.ApiResult.IsSuccess);
        Assert.Equal("Ciao da Groq!", turn.AssistantMessage?.Content);
        Assert.Equal("Groq · openai/gpt-oss-120b", turn.AssistantMessage?.Model);
        Assert.Equal(1, groqCalls);
        Assert.Equal(0, geminiCalls);

        IReadOnlyList<ApiAuditEntry> audits = service.GetRecentAuditEntries();
        Assert.Single(audits);
        Assert.Equal("groq/openai/gpt-oss-120b", audits[0].Model);
        Assert.DoesNotContain(fakeGroqKey, audits[0].Summary, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GrailChatLadder_OnGroq429_DescendsToGemini38Flash_ThenGemini35FlashLite()
    {
        const string fakeGroqKey = "gsk_TEST_GROQ_429_1234567890abcdef";
        const string fakeGeminiKey = "AIzaSyFAKE_GEMINI_LADDER_1234567890";
        var geminiModelsRequested = new List<string>();
        bool failGemini38 = false;

        using var groqHttp = new HttpClient(new StubHandler(_ =>
        {
            var resp = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            resp.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(10));
            return resp;
        }));

        using var geminiHttp = new HttpClient(new StubHandler(req =>
        {
            string body = req.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
            using JsonDocument doc = JsonDocument.Parse(body);
            string requestedModel = doc.RootElement.GetProperty("model").GetString() ?? string.Empty;
            geminiModelsRequested.Add(requestedModel);

            if (failGemini38 && requestedModel == GeminiApiKeyStore.DefaultPrimaryChatModel)
            {
                return new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            }

            return JsonResponse(HttpStatusCode.OK, $$"""
                {"id":"int_{{geminiModelsRequested.Count}}","outputs":[{"type":"text","text":"Risposta da {{requestedModel}}"}]}
                """);
        }));

        ChatService service = CreateLadderService(fakeGroqKey, fakeGeminiKey, groqHttp, geminiHttp);
        ChatConversation conv = service.EnsureActiveConversation();

        // Turn 1: Groq 429 -> gemini-3.8-flash succeeds
        ChatTurnResult turn1 = await service.SendMessageAsync(conv.Id, "Prima domanda");
        Assert.True(turn1.ApiResult.IsSuccess);
        Assert.Equal(GeminiApiKeyStore.DefaultPrimaryChatModel, turn1.AssistantMessage?.Model);
        Assert.Contains("Risposta da gemini-3.8-flash", turn1.AssistantMessage?.Content);

        // Turn 2: Groq 429 -> gemini-3.8-flash 429 -> gemini-3.5-flash-lite succeeds
        failGemini38 = true;
        ChatTurnResult turn2 = await service.SendMessageAsync(conv.Id, "Seconda domanda");
        Assert.True(turn2.ApiResult.IsSuccess);
        Assert.Equal(GeminiApiKeyStore.DefaultFreeTierModel, turn2.AssistantMessage?.Model);
        Assert.Contains("Risposta da gemini-3.5-flash-lite", turn2.AssistantMessage?.Content);
        Assert.Equal(
            [GeminiApiKeyStore.DefaultPrimaryChatModel, GeminiApiKeyStore.DefaultPrimaryChatModel, GeminiApiKeyStore.DefaultFreeTierModel],
            geminiModelsRequested);
    }

    [Fact]
    public async Task GrailChatLadder_WhenGroqKeyMissing_StartsDirectlyFromGeminiWithoutErrors()
    {
        const string fakeGeminiKey = "AIzaSyFAKE_GEMINI_ONLY_1234567890";
        int groqCalls = 0;

        using var groqHttp = new HttpClient(new StubHandler(_ =>
        {
            groqCalls++;
            return new HttpResponseMessage(HttpStatusCode.InternalServerError);
        }));

        using var geminiHttp = new HttpClient(new StubHandler(_ =>
            JsonResponse(HttpStatusCode.OK, """{"id":"int_g1","outputs":[{"type":"text","text":"Ciao da Gemini!"}]}""")));

        var groqStore = new GroqApiKeyStore(new DpapiByteProtector(), Path.Combine(_tempDir, "missing_groq.dpapi"), _ => null);
        var geminiStore = new GeminiApiKeyStore(new DpapiByteProtector(), Path.Combine(_tempDir, "unused_gem.dpapi"), n => n == GeminiApiKeyStore.ApiKeyEnvVar ? fakeGeminiKey : null);
        var chatStore = new SqliteChatStore(Path.Combine(_tempDir, "chat_missing_groq.db"));
        var service = new ChatService(geminiStore, new GeminiClient(geminiHttp), chatStore, groqKeyStore: groqStore, groqClient: new GroqClient(groqHttp));

        ChatConversation conv = service.EnsureActiveConversation();
        ChatTurnResult turn = await service.SendMessageAsync(conv.Id, "Ciao senza Groq");

        Assert.True(turn.ApiResult.IsSuccess);
        Assert.Equal(0, groqCalls);
        Assert.Equal(GeminiApiKeyStore.DefaultPrimaryChatModel, turn.AssistantMessage?.Model);

        // Diagnostics clearly explain missing Groq is non-blocking
        FeatureStatusReport groqDiag = GuidedSetupHelper.EvaluateGroqStatus(groqStore);
        Assert.Equal(FeatureHealthState.NotConfigured, groqDiag.State);
        Assert.Contains("Gemini", groqDiag.DetailedReason, StringComparison.OrdinalIgnoreCase);

        FeatureStatusReport chatDiag = GuidedSetupHelper.EvaluateGrailChatStatus(geminiStore, groqStore);
        Assert.Equal(FeatureHealthState.Active, chatDiag.State);
    }

    [Fact]
    public async Task GrailChatLadder_GroqToolCalling_EnforcesRegistryPolicyConfirmationAndKillSwitch()
    {
        const string fakeGroqKey = "gsk_TEST_GROQ_TOOLS_1234567890abcdef";
        int readToolRuns = 0;
        int riskyToolRuns = 0;
        int groqCallIndex = 0;

        var readTool = new FakeTool("get_pc_status", ToolRiskLevel.ReadOnly, () =>
        {
            readToolRuns++;
            return new ToolExecutionResult(true, "{\"cpu\":22}");
        });
        var riskyTool = new FakeTool("kill_process", ToolRiskLevel.DestructiveOrAdmin, () =>
        {
            riskyToolRuns++;
            return new ToolExecutionResult(true, "{\"killed\":true}");
        });

        var registry = new ToolRegistry([readTool, riskyTool]);
        var killSwitch = new KillSwitch();
        var confirmation = new StubConfirmationHandler(approve: false);
        var policyEngine = new PolicyEngine(killSwitch, confirmation);

        using var groqHttp = new HttpClient(new StubHandler(_ =>
        {
            groqCallIndex++;
            if (groqCallIndex == 1)
            {
                return JsonResponse(HttpStatusCode.OK, """
                    {
                      "id": "cmpl_1",
                      "model": "openai/gpt-oss-120b",
                      "choices": [{
                        "message": {
                          "role": "assistant",
                          "content": null,
                          "tool_calls": [
                            { "id": "call_read", "type": "function", "function": { "name": "get_pc_status", "arguments": "{}" } },
                            { "id": "call_risky", "type": "function", "function": { "name": "kill_process", "arguments": "{\"pid\":999}" } }
                          ]
                        }
                      }]
                    }
                    """);
            }

            return JsonResponse(HttpStatusCode.OK, """
                {
                  "id": "cmpl_2",
                  "model": "openai/gpt-oss-120b",
                  "choices": [{ "message": { "role": "assistant", "content": "CPU al 22%. Chiusura processo annullata." } }]
                }
                """);
        }));

        using var geminiHttp = new HttpClient(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError)));
        var groqStore = new GroqApiKeyStore(new DpapiByteProtector(), Path.Combine(_tempDir, "groq_t.dpapi"), n => n == GroqApiKeyStore.ApiKeyEnvVar ? fakeGroqKey : null);
        var geminiStore = new GeminiApiKeyStore(new DpapiByteProtector(), Path.Combine(_tempDir, "gem_t.dpapi"), _ => null);
        var chatStore = new SqliteChatStore(Path.Combine(_tempDir, "chat_tools.db"));
        var service = new ChatService(geminiStore, new GeminiClient(geminiHttp), chatStore, registry, policyEngine: policyEngine, groqKeyStore: groqStore, groqClient: new GroqClient(groqHttp));

        ChatConversation conv = service.EnsureActiveConversation();
        ChatTurnResult turn = await service.SendMessageAsync(conv.Id, "Controlla CPU e chiudi PID 999");

        Assert.True(turn.ApiResult.IsSuccess);
        Assert.Equal(1, readToolRuns);
        Assert.Equal(0, riskyToolRuns);
        Assert.Equal(1, confirmation.Calls);
        Assert.Equal("Groq · openai/gpt-oss-120b", turn.AssistantMessage?.Model);

        // Engage Kill Switch -> blocks immediately with 0 additional HTTP calls
        service.EngageKillSwitch();
        int callsBeforeKill = groqCallIndex;
        ChatTurnResult blocked = await service.SendMessageAsync(conv.Id, "Nuova richiesta bloccata");
        Assert.False(blocked.ApiResult.IsSuccess);
        Assert.Equal(callsBeforeKill, groqCallIndex);
    }

    [Fact]
    public void GrailChatUi_UsesGrailChatName_ModelBadge_AndGroqGuidedSetup()
    {
        string repoRoot = FindRepoRoot();
        string mainXaml = File.ReadAllText(Path.Combine(repoRoot, "src", "Grail.App", "MainWindow.xaml"));
        string chatXaml = File.ReadAllText(Path.Combine(repoRoot, "src", "Grail.App", "Views", "ChatSectionView.xaml"));
        string guidedXaml = File.ReadAllText(Path.Combine(repoRoot, "src", "Grail.App", "Views", "GuidedSettingsSectionView.xaml"));

        Assert.Contains("Text=\"Grail Chat\"", mainXaml, StringComparison.Ordinal);
        Assert.DoesNotContain("Chat Gemini", mainXaml, StringComparison.OrdinalIgnoreCase);

        Assert.Contains("Text=\"Grail Chat\"", chatXaml, StringComparison.Ordinal);
        Assert.DoesNotContain("Chat Gemini", chatXaml, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("ModelBadgeText", chatXaml, StringComparison.Ordinal);
        Assert.Contains("Gemini Live", chatXaml, StringComparison.Ordinal);

        Assert.Contains("Apri Groq Console", guidedXaml, StringComparison.Ordinal);
        Assert.Contains("openai/gpt-oss-120b", guidedXaml, StringComparison.Ordinal);
    }

    private ChatService CreateLadderService(string groqKey, string geminiKey, HttpClient groqHttp, HttpClient geminiHttp)
    {
        var groqStore = new GroqApiKeyStore(
            new DpapiByteProtector(),
            Path.Combine(_tempDir, Guid.NewGuid().ToString("N") + "_groq.dpapi"),
            n => n == GroqApiKeyStore.ApiKeyEnvVar ? groqKey : null);
        var geminiStore = new GeminiApiKeyStore(
            new DpapiByteProtector(),
            Path.Combine(_tempDir, Guid.NewGuid().ToString("N") + "_gem.dpapi"),
            n => n == GeminiApiKeyStore.ApiKeyEnvVar ? geminiKey : null);
        var chatStore = new SqliteChatStore(Path.Combine(_tempDir, Guid.NewGuid().ToString("N") + ".db"));
        return new ChatService(
            geminiStore,
            new GeminiClient(geminiHttp),
            chatStore,
            groqKeyStore: groqStore,
            groqClient: new GroqClient(groqHttp));
    }

    private static HttpResponseMessage JsonResponse(HttpStatusCode code, string json) => new(code)
    {
        Content = new StringContent(json, Encoding.UTF8, "application/json")
    };

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (int i = 0; i < 8 && dir is not null; i++)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Grail.slnx")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new InvalidOperationException("Unable to locate Grail repository root.");
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }

    private sealed class StubConfirmationHandler(bool approve) : IActionConfirmationHandler
    {
        public int Calls { get; private set; }
        public Task<bool> ConfirmAsync(ToolConfirmationRequest request, CancellationToken cancellationToken = default)
        {
            Calls++;
            return Task.FromResult(approve);
        }
    }

    private sealed class FakeTool(string name, ToolRiskLevel riskLevel, Func<ToolExecutionResult> execute) : IAgentTool
    {
        public ToolDefinition Definition { get; } = new(name, "Fake test tool", riskLevel, JsonDocument.Parse("{\"type\":\"object\"}").RootElement.Clone());
        public Task<ToolExecutionResult> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken = default) =>
            Task.FromResult(execute());
    }
}

