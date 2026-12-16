using System.Net;
using System.Net.Http.Headers;
using System.Text;
using GeminiForWindows.Core.Chat;
using GeminiForWindows.Core.Config;
using GeminiForWindows.Core.Gemini;
using GeminiForWindows.Core.Storage;
using GeminiForWindows.Tools.Security;

namespace GeminiForWindows.Tests;

public sealed class ChatSqliteTests
{
    [Fact]
    public void SqliteChatStore_DefaultPath_IsOutsideRepository()
    {
        string expectedDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "GeminiForWindows");

        var store = new SqliteChatStore();

        Assert.StartsWith(expectedDir, store.DatabasePath, StringComparison.OrdinalIgnoreCase);
        Assert.EndsWith("geminiforwindows.db", store.DatabasePath, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void SqliteChatStore_PersistsConversationsMessagesAndInteractionIdAcrossReopen()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"gfw-sqlite-{Guid.NewGuid():N}");
        string dbPath = Path.Combine(tempDir, "chat.db");
        try
        {
            var store1 = new SqliteChatStore(dbPath);
            ChatConversation conv = store1.CreateConversation("Test chat");
            store1.AddMessage(conv.Id, "user", "Ciao Gemini");
            store1.AddMessage(conv.Id, "model", "Ciao Lorenzo!", "gemini-3.5-flash-lite");
            store1.UpdateLastInteractionId(conv.Id, "int_abc_123");

            // Reopen DB with a fresh store instance to simulate app restart.
            var store2 = new SqliteChatStore(dbPath);
            ChatConversation? reloadedConv = store2.GetLatestConversation();
            Assert.NotNull(reloadedConv);
            Assert.Equal(conv.Id, reloadedConv.Id);
            Assert.Equal("int_abc_123", reloadedConv.LastInteractionId);

            IReadOnlyList<ChatMessage> messages = store2.GetMessages(conv.Id);
            Assert.Equal(2, messages.Count);
            Assert.Equal("user", messages[0].Role);
            Assert.Equal("Ciao Gemini", messages[0].Content);
            Assert.Equal("model", messages[1].Role);
            Assert.Equal("Ciao Lorenzo!", messages[1].Content);
            Assert.Equal("gemini-3.5-flash-lite", messages[1].Model);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task ChatService_SendMessage_PersistsTurnsChainsInteractionIdAndAuditsSafely()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"gfw-chat-{Guid.NewGuid():N}");
        string dbPath = Path.Combine(tempDir, "chat.db");
        try
        {
            const string fakeKey = "synthetic-chat-secret-key-999";
            const string sensitivePrompt = "Il mio PIN segreto è 987654";
            const string sensitiveReply = "Ho ricevuto il tuo messaggio riservato";
            var capturedBodies = new List<string>();
            int callIndex = 0;

            using var httpClient = new HttpClient(new StubHttpMessageHandler(request =>
            {
                capturedBodies.Add(request.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
                callIndex++;
                string json = callIndex == 1
                    ? $$"""{"id":"int_turn_1","status":"completed","outputs":[{"type":"text","text":"{{sensitiveReply}}"}]}"""
                    : """{"id":"int_turn_2","status":"completed","outputs":[{"type":"text","text":"Secondo turno OK"}]}""";
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(json, Encoding.UTF8, "application/json")
                };
            }));

            var keyStore = new GeminiApiKeyStore(
                new DpapiByteProtector(),
                Path.Combine(tempDir, "unused.dpapi"),
                name => name == GeminiApiKeyStore.ApiKeyEnvVar ? fakeKey : null);
            var chatStore = new SqliteChatStore(dbPath);
            var service = new ChatService(keyStore, new GeminiClient(httpClient), chatStore);

            ChatConversation conv = service.EnsureActiveConversation();
            ChatTurnResult turn1 = await service.SendMessageAsync(conv.Id, sensitivePrompt);
            ChatTurnResult turn2 = await service.SendMessageAsync(conv.Id, "E ora?");

            Assert.True(turn1.ApiResult.IsSuccess);
            Assert.Equal(sensitiveReply, turn1.AssistantMessage?.Content);
            Assert.True(turn2.ApiResult.IsSuccess);
            Assert.Equal("Secondo turno OK", turn2.AssistantMessage?.Content);

            Assert.Contains("\"store\":true", capturedBodies[0], StringComparison.Ordinal);
            Assert.DoesNotContain("previous_interaction_id", capturedBodies[0], StringComparison.Ordinal);
            Assert.Contains("\"previous_interaction_id\":\"int_turn_1\"", capturedBodies[1], StringComparison.Ordinal);

            IReadOnlyList<ChatMessage> storedMessages = service.GetMessages(conv.Id);
            Assert.Equal(4, storedMessages.Count);

            IReadOnlyList<ApiAuditEntry> audits = service.GetRecentAuditEntries();
            Assert.Equal(2, audits.Count);
            foreach (ApiAuditEntry entry in audits)
            {
                Assert.Equal("chat", entry.Operation);
                Assert.Equal(GeminiApiKeyStore.DefaultFreeTierModel, entry.Model);
                Assert.True(entry.IsSuccess);
                Assert.Equal(200, entry.HttpStatusCode);
                Assert.DoesNotContain(fakeKey, entry.Summary, StringComparison.Ordinal);
                Assert.DoesNotContain(sensitivePrompt, entry.Summary, StringComparison.Ordinal);
                Assert.DoesNotContain(sensitiveReply, entry.Summary, StringComparison.Ordinal);
            }
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task ChatService_When401Or429_ReusesErrorHandlingAndAuditsWithoutLeakingSecrets()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"gfw-err-{Guid.NewGuid():N}");
        string dbPath = Path.Combine(tempDir, "chat.db");
        try
        {
            const string fakeKey = "synthetic-error-key-401-429";
            const string sensitivePrompt = "Dati riservati utente";
            int callIndex = 0;

            using var httpClient = new HttpClient(new StubHttpMessageHandler(_ =>
            {
                callIndex++;
                if (callIndex == 1)
                {
                    return new HttpResponseMessage(HttpStatusCode.Unauthorized)
                    {
                        Content = new StringContent(
                            $"{{\"error\":{{\"message\":\"Bad key {fakeKey}\"}}}}",
                            Encoding.UTF8,
                            "application/json")
                    };
                }

                var rateLimited = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
                rateLimited.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(15));
                return rateLimited;
            }));

            var keyStore = new GeminiApiKeyStore(
                new DpapiByteProtector(),
                Path.Combine(tempDir, "unused.dpapi"),
                name => name == GeminiApiKeyStore.ApiKeyEnvVar ? fakeKey : null);
            var chatStore = new SqliteChatStore(dbPath);
            var service = new ChatService(keyStore, new GeminiClient(httpClient), chatStore);

            ChatConversation conv = service.EnsureActiveConversation();
            ChatTurnResult turn401 = await service.SendMessageAsync(conv.Id, sensitivePrompt);
            ChatTurnResult turn429 = await service.SendMessageAsync(conv.Id, sensitivePrompt);

            Assert.False(turn401.ApiResult.IsSuccess);
            Assert.Null(turn401.AssistantMessage);
            Assert.Equal(GeminiConnectionErrorKind.Unauthorized, turn401.ApiResult.ErrorKind);
            Assert.Equal(401, turn401.ApiResult.HttpStatusCode);
            Assert.DoesNotContain(fakeKey, turn401.ApiResult.Message, StringComparison.Ordinal);

            Assert.False(turn429.ApiResult.IsSuccess);
            Assert.Null(turn429.AssistantMessage);
            Assert.Equal(GeminiConnectionErrorKind.RateLimited, turn429.ApiResult.ErrorKind);
            Assert.Equal(429, turn429.ApiResult.HttpStatusCode);
            Assert.Contains("15s", turn429.ApiResult.Message, StringComparison.Ordinal);

            // Only user messages saved (no bogus assistant rows on failure).
            Assert.Equal(2, service.GetMessages(conv.Id).Count);

            IReadOnlyList<ApiAuditEntry> audits = service.GetRecentAuditEntries();
            Assert.Equal(2, audits.Count);
            Assert.Equal(429, audits[0].HttpStatusCode);
            Assert.Equal(nameof(GeminiConnectionErrorKind.RateLimited), audits[0].ErrorKind);
            Assert.False(audits[0].IsSuccess);
            Assert.Equal(401, audits[1].HttpStatusCode);
            Assert.Equal(nameof(GeminiConnectionErrorKind.Unauthorized), audits[1].ErrorKind);
            Assert.False(audits[1].IsSuccess);

            foreach (ApiAuditEntry entry in audits)
            {
                Assert.DoesNotContain(fakeKey, entry.Summary, StringComparison.Ordinal);
                Assert.DoesNotContain(sensitivePrompt, entry.Summary, StringComparison.Ordinal);
            }
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task ChatService_TestConnection_RecordsConnectionTestAuditEntry()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"gfw-conn-{Guid.NewGuid():N}");
        string dbPath = Path.Combine(tempDir, "chat.db");
        try
        {
            using var httpClient = new HttpClient(new StubHttpMessageHandler(_ =>
                new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        """{"id":"int_ping","status":"completed","outputs":[{"type":"text","text":"OK"}]}""",
                        Encoding.UTF8,
                        "application/json")
                }));

            var keyStore = new GeminiApiKeyStore(
                new DpapiByteProtector(),
                Path.Combine(tempDir, "unused.dpapi"),
                name => name == GeminiApiKeyStore.ApiKeyEnvVar ? "synthetic-ping-key" : null);
            var chatStore = new SqliteChatStore(dbPath);
            var service = new ChatService(keyStore, new GeminiClient(httpClient), chatStore);

            GeminiConnectionResult result = await service.TestConnectionAsync();

            Assert.True(result.IsSuccess);
            IReadOnlyList<ApiAuditEntry> audits = service.GetRecentAuditEntries();
            ApiAuditEntry entry = Assert.Single(audits);
            Assert.Equal("connection_test", entry.Operation);
            Assert.True(entry.IsSuccess);
            Assert.Equal(200, entry.HttpStatusCode);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(handler(request));
    }
}
