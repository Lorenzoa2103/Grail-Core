using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Grail.Core.Brain;
using Grail.Core.Chat;
using Grail.Core.Config;
using Grail.Core.Gemini;
using Grail.Core.Groq;
using Grail.Core.Storage;
using Grail.Core.Tools;
using Grail.Tools.Security;

namespace Grail.Tests;

public sealed class ChatLightCascadeTests : IDisposable
{
    private const string FakeGroqKey = "gsk_TEST_28B_GROQ_KEY_1234567890abcdef";
    private const string FakeGeminiKey = "AIzaSyFAKE_28B_GEMINI_KEY_1234567890";

    private readonly string _tempDir;

    public ChatLightCascadeTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "grail-28b-" + Guid.NewGuid().ToString("N"));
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

    [Theory]
    [InlineData("Ciao Grail!")]
    [InlineData("Qual è la capitale della Francia?")]
    [InlineData("Quanto fa 17 * 23?")]
    [InlineData("Cos'è la CPU?")]
    [InlineData("Spiegami come funziona un processo")]
    [InlineData("Che cos'è un file PDF?")]
    [InlineData("Prima domanda della giornata")]
    public void IntentRouter_GeneralQuestions_ClassifyAsLightweightWithNoTools(string prompt)
    {
        ChatIntentClassification result = ChatIntentRouter.Classify(prompt);
        Assert.Equal(ChatIntent.GeneralQuestion, result.Intent);
        Assert.Equal(ChatToolCategory.None, result.Categories);
    }

    [Theory]
    [InlineData("quello di prima")]
    [InlineData("continua")]
    [InlineData("E ora?")]
    [InlineData("riassumi")]
    [InlineData("spiegami meglio")]
    [InlineData("come dicevi nella risposta precedente")]
    public void IntentRouter_ConversationReferences_ClassifyCorrectly(string prompt)
    {
        ChatIntentClassification result = ChatIntentRouter.Classify(prompt);
        Assert.Equal(ChatIntent.ConversationReference, result.Intent);
        Assert.True(result.HasConversationReference);
    }

    [Theory]
    [InlineData("Controlla la CPU e la RAM", ChatToolCategory.SystemStatus)]
    [InlineData("aprimmi la cartella Documenti e dimmi cosa contiene", ChatToolCategory.Files)]
    [InlineData("metti il PC in standby", ChatToolCategory.Power)]
    [InlineData("blocca lo schermo", ChatToolCategory.Power)]
    [InlineData("chiedi ad agy di fixare il bug nel repo", ChatToolCategory.CodeAndAgy)]
    [InlineData("Cambia tema in scuro", ChatToolCategory.Settings)]
    [InlineData("Apri calcolatrice", ChatToolCategory.AppsAndStartup)]
    [InlineData("Fai uno snapshot del PC", ChatToolCategory.Snapshot)]
    [InlineData("Fai uno screenshot", ChatToolCategory.UiAutomation)]
    [InlineData("Termina processo PID 1234", ChatToolCategory.ProcessesAndServices)]
    public void IntentRouter_PcActions_SelectOnlyMatchingCategory(string prompt, ChatToolCategory expected)
    {
        ChatIntentClassification result = ChatIntentRouter.Classify(prompt);
        Assert.Equal(ChatIntent.PcAction, result.Intent);
        Assert.True((result.Categories & expected) != 0, $"Expected {expected} for '{prompt}', got {result.Categories}");
    }

    [Fact]
    public async Task ChatService_GeneralQuestion_SendsOnlySystemAndUserWithNoHistoryOrTools_AndAuditsMetadataOnly()
    {
        const string secretUserText = "SEGRETO_UTENTE_28B_DOMANDA_UNICA";
        const string secretReplyText = "SEGRETO_RISPOSTA_28B_UNICA";
        string? capturedBody = null;

        using var groqHttp = new HttpClient(new AsyncStubHandler((req, _) =>
        {
            capturedBody = req.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
            return Task.FromResult(GroqOk(secretReplyText));
        }));
        using var geminiHttp = new HttpClient(new AsyncStubHandler((_, _) => throw new InvalidOperationException("Gemini should not be called.")));

        var store = new SqliteChatStore(Path.Combine(_tempDir, "general.db"));
        ChatService service = CreateService(store, groqHttp, geminiHttp, CreateSampleToolRegistry(), groqEmergencyMode: true);
        ChatConversation conv = service.EnsureActiveConversation();

        // Seed 6 prior messages that must NOT be sent for a general question.
        for (int i = 0; i < 6; i++)
        {
            store.AddMessage(conv.Id, i % 2 == 0 ? "user" : "model", $"STORICO_VECCHIO_{i}");
        }

        ChatTurnResult turn = await service.SendMessageAsync(conv.Id, $"Spiegami {secretUserText}");
        Assert.True(turn.ApiResult.IsSuccess);
        Assert.NotNull(capturedBody);

        using JsonDocument doc = JsonDocument.Parse(capturedBody!);
        Assert.False(doc.RootElement.TryGetProperty("tools", out _), "General question must not include tools.");
        JsonElement messages = doc.RootElement.GetProperty("messages");
        Assert.Equal(2, messages.GetArrayLength());
        Assert.Equal("system", messages[0].GetProperty("role").GetString());
        Assert.Equal("user", messages[1].GetProperty("role").GetString());
        Assert.DoesNotContain("STORICO_VECCHIO_", capturedBody!, StringComparison.Ordinal);

        // Routing audit must contain metadata only, never message text or reply or keys.
        IReadOnlyList<ChatRoutingAuditEntry> routingAudits = service.GetRecentChatRoutingAuditEntries();
        Assert.Single(routingAudits);
        ChatRoutingAuditEntry audit = routingAudits[0];
        Assert.Equal(nameof(ChatIntent.GeneralQuestion), audit.Intent);
        Assert.True(audit.EstimatedTokens > 0);
        Assert.Equal(0, audit.ToolsCount);
        Assert.Equal(0, audit.HistoryCount);
        Assert.False(audit.WasEscalated);
        Assert.False(audit.HadFallback);
        Assert.Contains("Groq", audit.ModelUsed, StringComparison.Ordinal);
        Assert.DoesNotContain(secretUserText, audit.Summary, StringComparison.Ordinal);
        Assert.DoesNotContain(secretReplyText, audit.Summary, StringComparison.Ordinal);
        Assert.DoesNotContain(FakeGroqKey, audit.Summary, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ChatService_PcAction_SendsOnlyRelevantCompactedTools_AndConversationRefRespectsHistoryCap()
    {
        var capturedBodies = new List<string>();
        using var groqHttp = new HttpClient(new AsyncStubHandler((req, _) =>
        {
            capturedBodies.Add(req.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
            return Task.FromResult(GroqOk("Fatto."));
        }));
        using var geminiHttp = new HttpClient(new AsyncStubHandler((_, _) => throw new InvalidOperationException("Gemini should not be called.")));

        var store = new SqliteChatStore(Path.Combine(_tempDir, "action.db"));
        var options = new ChatRoutingOptions(ConversationRefMaxMessages: 3, ConversationRefTokenCap: 500);
        ChatService service = CreateService(store, groqHttp, geminiHttp, CreateSampleToolRegistry(), routingOptions: options, groqEmergencyMode: true);
        ChatConversation conv = service.EnsureActiveConversation();

        for (int i = 1; i <= 8; i++)
        {
            store.AddMessage(conv.Id, i % 2 == 1 ? "user" : "model", $"MSG_{i}");
        }

        // 1) Power action -> only suspend_pc, no history, description compacted.
        await service.SendMessageAsync(conv.Id, "metti il PC in standby");
        using (JsonDocument doc = JsonDocument.Parse(capturedBodies[0]))
        {
            JsonElement tools = doc.RootElement.GetProperty("tools");
            Assert.Equal(1, tools.GetArrayLength());
            JsonElement fn = tools[0].GetProperty("function");
            Assert.Equal("suspend_pc", fn.GetProperty("name").GetString());
            Assert.True(fn.GetProperty("description").GetString()!.Length <= 120);
            Assert.Equal(2, doc.RootElement.GetProperty("messages").GetArrayLength());
        }

        // 2) Conversation reference -> last 3 prior messages (no tools).
        await service.SendMessageAsync(conv.Id, "continua");
        using (JsonDocument doc = JsonDocument.Parse(capturedBodies[1]))
        {
            Assert.False(doc.RootElement.TryGetProperty("tools", out _));
            JsonElement messages = doc.RootElement.GetProperty("messages");
            // system + 3 history + current user = 5
            Assert.Equal(5, messages.GetArrayLength());
            string raw = capturedBodies[1];
            Assert.DoesNotContain("MSG_1", raw, StringComparison.Ordinal);
            Assert.DoesNotContain("MSG_5", raw, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task ChatService_WhenLightweightReplyRequestsTools_RetriesStrictlyOnceInFullMode()
    {
        var toolCounts = new List<int>();
        using var groqHttp = new HttpClient(new AsyncStubHandler((req, _) =>
        {
            string body = req.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
            using JsonDocument doc = JsonDocument.Parse(body);
            int count = doc.RootElement.TryGetProperty("tools", out JsonElement t) ? t.GetArrayLength() : 0;
            toolCounts.Add(count);
            // Both calls return [NEED_TOOLS] on the second scenario; here test 1st -> [NEED_TOOLS], 2nd -> real reply.
            return Task.FromResult(toolCounts.Count == 1 ? GroqOk(ChatIntentRouter.NeedToolsMarker) : GroqOk("Completato con tool."));
        }));
        using var geminiHttp = new HttpClient(new AsyncStubHandler((_, _) => throw new InvalidOperationException("Gemini should not be called.")));

        var store = new SqliteChatStore(Path.Combine(_tempDir, "escalate.db"));
        ChatService service = CreateService(store, groqHttp, geminiHttp, CreateSampleToolRegistry(), groqEmergencyMode: true);
        ChatConversation conv = service.EnsureActiveConversation();

        ChatTurnResult turn = await service.SendMessageAsync(conv.Id, "Fai una verifica veloce per favore");
        Assert.True(turn.ApiResult.IsSuccess);
        Assert.Equal("Completato con tool.", turn.AssistantMessage?.Content);
        Assert.Equal([0, 6], toolCounts);
        Assert.True(service.GetRecentChatRoutingAuditEntries()[0].WasEscalated);

        // Even if the model keeps returning [NEED_TOOLS], it must stop after 1 retry (2 calls max).
        int loopCalls = 0;
        using var loopGroq = new HttpClient(new AsyncStubHandler((_, _) =>
        {
            loopCalls++;
            return Task.FromResult(GroqOk(ChatIntentRouter.NeedToolsMarker));
        }));
        ChatService loopService = CreateService(store, loopGroq, geminiHttp, CreateSampleToolRegistry(), groqEmergencyMode: true);
        await loopService.SendMessageAsync(conv.Id, "Altra richiesta ambigua");
        Assert.Equal(2, loopCalls);
    }

    [Fact]
    public void TokenBudget_TrimsHistoryAndExcessToolsBeforeSending()
    {
        var prior = new List<ChatMessage>();
        for (int i = 0; i < 6; i++)
        {
            prior.Add(new ChatMessage(i, "c", i % 2 == 0 ? "user" : "model", new string('A', 400), null, DateTimeOffset.UtcNow));
        }

        ChatIntentClassification classification = ChatIntentRouter.Classify("chiudi quel processo di prima");
        ToolRegistry registry = CreateSampleToolRegistry();

        PreparedChatPayload payload = ChatIntentRouter.PreparePayload(
            classification,
            "chiudi quel processo di prima",
            prior,
            registry.Definitions,
            maxInputTokens: 120,
            isEscalated: true,
            emergencyQuotaMode: true);

        Assert.True(payload.ToolsDropped > 0 || payload.HistoryMessagesDropped > 0);
        Assert.True(payload.EstimatedTokens <= 140);
    }

    [Fact]
    public async Task Cascade_FallsBackOn429_500_Timeout_Empty_Malformed_AndPersistsFallbackReason()
    {
        string dbPath = Path.Combine(_tempDir, "cascade.db");
        var store = new SqliteChatStore(dbPath);

        // 1) Gemini 3.8 Flash 429 -> Gemini 3.5 Flash-Lite 429 -> Groq responds (Task 31 cascade)
        using var gemini429 = new HttpClient(new AsyncStubHandler((_, _) =>
        {
            var resp = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            resp.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(5));
            return Task.FromResult(resp);
        }));
        using var groqOk = new HttpClient(new AsyncStubHandler((_, _) => Task.FromResult(GroqOk("OK da Groq"))));

        ChatService svc1 = CreateService(store, groqOk, gemini429);
        ChatConversation conv = svc1.EnsureActiveConversation();
        ChatTurnResult t1 = await svc1.SendMessageAsync(conv.Id, "Ciao");
        Assert.True(t1.ApiResult.IsSuccess);
        Assert.Equal("Groq · openai/gpt-oss-120b", t1.AssistantMessage?.Model);
        Assert.NotNull(t1.AssistantMessage?.FallbackReason);
        Assert.Contains("quota esaurita", t1.AssistantMessage!.FallbackReason!, StringComparison.OrdinalIgnoreCase);

        // Reload from SQLite to confirm fallback_reason persistence across restarts.
        var reloadedStore = new SqliteChatStore(dbPath);
        ChatMessage reloadedMsg = reloadedStore.GetMessages(conv.Id).Last();
        Assert.Equal(t1.AssistantMessage.FallbackReason, reloadedMsg.FallbackReason);

        // 2) Gemini 3.8 empty 200 -> Gemini 3.5 Flash-Lite responds without calling Groq
        using var groq500 = new HttpClient(new AsyncStubHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError))));
        using var geminiEmptyThenOk = new HttpClient(new AsyncStubHandler((req, _) =>
        {
            string body = req.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
            if (body.Contains("gemini-3.8-flash", StringComparison.Ordinal))
            {
                return Task.FromResult(JsonResponse(HttpStatusCode.OK, """{"id":"int_empty","outputs":[]}"""));
            }

            return Task.FromResult(GeminiOk("OK da 3.5"));
        }));
        ChatService svc2 = CreateService(store, groq500, geminiEmptyThenOk);
        ChatTurnResult t2 = await svc2.SendMessageAsync(conv.Id, "Altro saluto");
        Assert.True(t2.ApiResult.IsSuccess);
        Assert.Equal("gemini-3.5-flash-lite", t2.AssistantMessage?.Model);
        Assert.Contains("vuota", t2.AssistantMessage!.FallbackReason!, StringComparison.OrdinalIgnoreCase);

        // 3) Gemini timeout -> Groq responds without hanging
        using var geminiTimeout = new HttpClient(new AsyncStubHandler(async (_, ct) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(10), ct);
            return GeminiOk("Troppo tardi");
        }));
        ChatService svc3 = CreateService(store, groqOk, geminiTimeout, perAttemptTimeout: TimeSpan.FromMilliseconds(80));
        ChatTurnResult t3 = await svc3.SendMessageAsync(conv.Id, "Saluto timeout");
        Assert.True(t3.ApiResult.IsSuccess);
        Assert.Equal("Groq · openai/gpt-oss-120b", t3.AssistantMessage?.Model);
        Assert.Contains("timeout", t3.AssistantMessage!.FallbackReason!, StringComparison.OrdinalIgnoreCase);

        // 4) Gemini malformed JSON -> Groq responds
        using var geminiMalformed = new HttpClient(new AsyncStubHandler((_, _) => Task.FromResult(JsonResponse(HttpStatusCode.OK, "{not-json"))));
        ChatService svc4 = CreateService(store, groqOk, geminiMalformed);
        ChatTurnResult t4 = await svc4.SendMessageAsync(conv.Id, "Saluto malformato");
        Assert.True(t4.ApiResult.IsSuccess);
        Assert.Equal("Groq · openai/gpt-oss-120b", t4.AssistantMessage?.Model);
    }

    [Fact]
    public async Task Cascade_DoesNotFallbackOnInvalidRequest400_AndNeverReExecutesTools()
    {
        var store = new SqliteChatStore(Path.Combine(_tempDir, "nofallback.db"));

        // 1) Groq 400 (non-quota) in Groq mode -> no Gemini call
        int geminiCalls = 0;
        using var groq400 = new HttpClient(new AsyncStubHandler((_, _) =>
            Task.FromResult(JsonResponse(HttpStatusCode.BadRequest, """{"error":{"message":"Invalid parameter xyz"}}"""))));
        using var geminiSpy = new HttpClient(new AsyncStubHandler((_, _) =>
        {
            geminiCalls++;
            return Task.FromResult(GeminiOk("Non dovrebbe arrivare"));
        }));

        ChatService svc1 = CreateService(store, groq400, geminiSpy, groqEmergencyMode: true);
        ChatConversation conv = svc1.EnsureActiveConversation();
        ChatTurnResult r1 = await svc1.SendMessageAsync(conv.Id, "Ciao");
        Assert.False(r1.ApiResult.IsSuccess);
        Assert.Equal(GeminiConnectionErrorKind.InvalidRequest, r1.ApiResult.ErrorKind);
        Assert.Equal(0, geminiCalls);

        // 2) Tool already executed on Groq -> Groq 429 on followup -> NO fallback, tool runs once
        int toolRuns = 0;
        int groqCall = 0;
        var tool = new FakeTool("get_system_status", "Legge stato CPU", ToolRiskLevel.ReadOnly, () =>
        {
            toolRuns++;
            return new ToolExecutionResult(true, "{\"cpu\":10}");
        });
        using var groqToolThen429 = new HttpClient(new AsyncStubHandler((_, _) =>
        {
            groqCall++;
            if (groqCall == 1)
            {
                return Task.FromResult(JsonResponse(HttpStatusCode.OK, """
                    {
                      "id": "c1",
                      "model": "openai/gpt-oss-120b",
                      "choices": [{
                        "message": {
                          "role": "assistant",
                          "content": null,
                          "tool_calls": [{ "id": "tc1", "type": "function", "function": { "name": "get_system_status", "arguments": "{}" } }]
                        }
                      }]
                    }
                    """));
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.TooManyRequests));
        }));

        ChatService svc2 = CreateService(store, groqToolThen429, geminiSpy, new ToolRegistry([tool]), groqEmergencyMode: true);
        ChatTurnResult r2 = await svc2.SendMessageAsync(conv.Id, "Controlla la CPU");
        Assert.False(r2.ApiResult.IsSuccess);
        Assert.Equal(1, toolRuns);
        Assert.Equal(0, geminiCalls);
    }

    [Fact]
    public async Task Cascade_WhenAllModelsFail_ReturnsClearMessageWithCausePerModel()
    {
        var store = new SqliteChatStore(Path.Combine(_tempDir, "allfail.db"));
        using var groq429 = new HttpClient(new AsyncStubHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.TooManyRequests))));
        using var geminiAllDown = new HttpClient(new AsyncStubHandler((req, _) =>
        {
            string body = req.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
            if (body.Contains("gemini-3.8-flash", StringComparison.Ordinal))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
            }

            throw new HttpRequestException("Connection reset");
        }));

        ChatService service = CreateService(store, groq429, geminiAllDown);
        ChatConversation conv = service.EnsureActiveConversation();
        ChatTurnResult turn = await service.SendMessageAsync(conv.Id, "Ciao");

        Assert.False(turn.ApiResult.IsSuccess);
        Assert.Contains("Groq", turn.ApiResult.Message, StringComparison.Ordinal);
        Assert.Contains("quota esaurita", turn.ApiResult.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("gemini-3.8-flash", turn.ApiResult.Message, StringComparison.Ordinal);
        Assert.Contains("503", turn.ApiResult.Message, StringComparison.Ordinal);
        Assert.Contains("gemini-3.5-flash-lite", turn.ApiResult.Message, StringComparison.Ordinal);
        Assert.Contains("rete", turn.ApiResult.Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(FakeGroqKey, turn.ApiResult.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(FakeGeminiKey, turn.ApiResult.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ChatSectionView_IncludesDiscreteFallbackReasonBinding()
    {
        string repoRoot = FindRepoRoot();
        string chatXaml = File.ReadAllText(Path.Combine(repoRoot, "src", "Grail.App", "Views", "ChatSectionView.xaml"));
        Assert.Contains("FallbackReasonText", chatXaml, StringComparison.Ordinal);
        Assert.Contains("FallbackReasonVisibility", chatXaml, StringComparison.Ordinal);
    }

    private ChatService CreateService(
        SqliteChatStore store,
        HttpClient groqHttp,
        HttpClient geminiHttp,
        ToolRegistry? registry = null,
        ChatRoutingOptions? routingOptions = null,
        TimeSpan? perAttemptTimeout = null,
        bool groqEmergencyMode = false)
    {
        var protector = new DpapiByteProtector();
        var groqStore = new GroqApiKeyStore(
            protector,
            Path.Combine(_tempDir, Guid.NewGuid().ToString("N") + "_groq.dpapi"),
            n => n == GroqApiKeyStore.ApiKeyEnvVar ? FakeGroqKey : null);
        var geminiStore = new GeminiApiKeyStore(
            protector,
            Path.Combine(_tempDir, Guid.NewGuid().ToString("N") + "_gem.dpapi"),
            n => n == GeminiApiKeyStore.ApiKeyEnvVar ? FakeGeminiKey : null);

        BrainConfigStore? brainStore = null;
        if (groqEmergencyMode)
        {
            brainStore = new BrainConfigStore(protector, Path.Combine(_tempDir, Guid.NewGuid().ToString("N") + "_brain"), _ => null);
            brainStore.SaveSettings(new BrainSettings(ActiveProviderMode: AiProviderMode.Groq, EmergencyQuotaMode: true));
        }

        return new ChatService(
            geminiStore,
            new GeminiClient(geminiHttp),
            store,
            registry,
            groqKeyStore: groqStore,
            groqClient: new GroqClient(groqHttp),
            routingOptions: routingOptions,
            perAttemptTimeout: perAttemptTimeout,
            brainConfigStore: brainStore);
    }

    private static ToolRegistry CreateSampleToolRegistry()
    {
        string verboseDesc = new('x', 220);
        return new ToolRegistry([
            new FakeTool("get_system_status", "Stato CPU e RAM. " + verboseDesc, ToolRiskLevel.ReadOnly, () => new ToolExecutionResult(true, "{}")),
            new FakeTool("list_processes", "Lista processi. " + verboseDesc, ToolRiskLevel.ReadOnly, () => new ToolExecutionResult(true, "{}")),
            new FakeTool("kill_process", "Termina processo. " + verboseDesc, ToolRiskLevel.DestructiveOrAdmin, () => new ToolExecutionResult(true, "{}")),
            new FakeTool("list_directory", "Elenca cartella. " + verboseDesc, ToolRiskLevel.ReadOnly, () => new ToolExecutionResult(true, "{}")),
            new FakeTool("suspend_pc", "Sospende o blocca il PC. " + verboseDesc, ToolRiskLevel.ReversibleWrite, () => new ToolExecutionResult(true, "{}")),
            new FakeTool("run_antigravity_cli", "Esegue AGY CLI. " + verboseDesc, ToolRiskLevel.DestructiveOrAdmin, () => new ToolExecutionResult(true, "{}"))
        ]);
    }

    private static HttpResponseMessage GroqOk(string reply) =>
        JsonResponse(HttpStatusCode.OK, $$"""
            {
              "id": "cmpl_ok",
              "model": "openai/gpt-oss-120b",
              "choices": [{ "message": { "role": "assistant", "content": {{JsonSerializer.Serialize(reply)}} } }]
            }
            """);

    private static HttpResponseMessage GeminiOk(string reply) =>
        JsonResponse(HttpStatusCode.OK, $$"""
            {"id":"int_ok","outputs":[{"type":"text","text":{{JsonSerializer.Serialize(reply)}}}]}
            """);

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

    private sealed class AsyncStubHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            handler(request, cancellationToken);
    }

    private sealed class FakeTool(string name, string description, ToolRiskLevel riskLevel, Func<ToolExecutionResult> execute) : IAgentTool
    {
        public ToolDefinition Definition { get; } = new(name, description, riskLevel, JsonDocument.Parse("{\"type\":\"object\"}").RootElement.Clone());
        public Task<ToolExecutionResult> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken = default) =>
            Task.FromResult(execute());
    }
}

