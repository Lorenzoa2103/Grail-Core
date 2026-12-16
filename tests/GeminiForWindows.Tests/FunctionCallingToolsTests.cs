using System.Net;
using System.Text;
using System.Text.Json;
using GeminiForWindows.Core.Chat;
using GeminiForWindows.Core.Config;
using GeminiForWindows.Core.Gemini;
using GeminiForWindows.Core.Security;
using GeminiForWindows.Core.Storage;
using GeminiForWindows.Core.Tools;
using GeminiForWindows.Tools;
using GeminiForWindows.Tools.Security;
using GeminiForWindows.Tools.System;

namespace GeminiForWindows.Tests;

public sealed class FunctionCallingToolsTests
{
    [Fact]
    public async Task GetSystemStatusTool_ReturnsValidSystemJson()
    {
        var tool = new GetSystemStatusTool();
        using JsonDocument emptyArgs = JsonDocument.Parse("{}");

        ToolExecutionResult result = await tool.ExecuteAsync(emptyArgs.RootElement);

        Assert.Equal(ToolRiskLevel.ReadOnly, tool.Definition.RiskLevel);
        Assert.True(result.IsSuccess, result.ErrorMessage);
        using JsonDocument output = JsonDocument.Parse(result.Output);
        Assert.True(output.RootElement.TryGetProperty("os", out _));
        Assert.True(output.RootElement.GetProperty("processor_count").GetInt32() > 0);
        Assert.True(output.RootElement.TryGetProperty("memory_mb", out JsonElement mem));
        Assert.True(mem.GetProperty("total").GetDouble() > 0);
        Assert.True(output.RootElement.TryGetProperty("drives", out JsonElement drives));
        Assert.True(drives.GetArrayLength() > 0);
    }

    [Fact]
    public async Task ListProcessesTool_ClampsLimitAndRejectsInvalidArgument()
    {
        var tool = new ListProcessesTool();
        using JsonDocument args = JsonDocument.Parse("""{"limit": 5}""");

        ToolExecutionResult ok = await tool.ExecuteAsync(args.RootElement);

        Assert.True(ok.IsSuccess, ok.ErrorMessage);
        using JsonDocument output = JsonDocument.Parse(ok.Output);
        int returned = output.RootElement.GetProperty("returned").GetInt32();
        Assert.InRange(returned, 1, 5);
        Assert.Equal(returned, output.RootElement.GetProperty("processes").GetArrayLength());

        using JsonDocument badArgs = JsonDocument.Parse("""{"limit": "cinque"}""");
        ToolExecutionResult bad = await tool.ExecuteAsync(badArgs.RootElement);
        Assert.False(bad.IsSuccess);
        Assert.False(string.IsNullOrWhiteSpace(bad.ErrorMessage));
    }

    [Fact]
    public async Task ListServicesTool_FiltersAndRejectsInvalidStatus()
    {
        var tool = new ListServicesTool();
        using JsonDocument args = JsonDocument.Parse("""{"status": "running", "limit": 5}""");

        ToolExecutionResult ok = await tool.ExecuteAsync(args.RootElement);

        Assert.True(ok.IsSuccess, ok.ErrorMessage);
        using JsonDocument output = JsonDocument.Parse(ok.Output);
        JsonElement services = output.RootElement.GetProperty("services");
        Assert.InRange(services.GetArrayLength(), 0, 5);
        foreach (JsonElement svc in services.EnumerateArray())
        {
            Assert.Equal("Running", svc.GetProperty("status").GetString());
        }

        using JsonDocument badArgs = JsonDocument.Parse("""{"status": "restart"}""");
        ToolExecutionResult bad = await tool.ExecuteAsync(badArgs.RootElement);
        Assert.False(bad.IsSuccess);
        Assert.Contains("status", bad.ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ToolOutputSanitizer_RedactsSecretsAndTruncates()
    {
        const string activeKey = "synthetic-active-key-xyz";
        string raw = $"key={activeKey} google=AIzaSyDummyKey12345678901234567890 auth=Bearer tok_abc_123 password=MySecretPass " +
                     new string('A', 200);

        SanitizedToolOutput sanitized = ToolOutputSanitizer.Sanitize(raw, activeKey, maxChars: 120);

        Assert.True(sanitized.WasTruncated);
        Assert.DoesNotContain(activeKey, sanitized.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("AIzaSyDummyKey", sanitized.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("tok_abc_123", sanitized.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("MySecretPass", sanitized.Text, StringComparison.Ordinal);
        Assert.EndsWith("...[troncato]", sanitized.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ChatService_FunctionCallingLoop_ExecutesReadOnlyToolSanitizesAndAudits()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"gfw-fc-{Guid.NewGuid():N}");
        string dbPath = Path.Combine(tempDir, "fc.db");
        try
        {
            const string fakeKey = "synthetic-fc-key-001";
            var capturedRequests = new List<string>();
            int callIndex = 0;

            using var httpClient = new HttpClient(new StubHttpMessageHandler(request =>
            {
                capturedRequests.Add(request.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
                callIndex++;
                string json = callIndex == 1
                    ? """
                      {
                        "id": "int_fc_1",
                        "status": "requires_action",
                        "steps": [
                          {
                            "id": "call_proc_1",
                            "type": "function_call",
                            "name": "list_processes",
                            "arguments": { "limit": 3 }
                          }
                        ]
                      }
                      """
                    : """
                      {
                        "id": "int_fc_2",
                        "status": "completed",
                        "outputs": [
                          { "type": "text", "text": "Ho controllato i 3 processi principali." }
                        ]
                      }
                      """;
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
            ToolRegistry registry = ToolsCatalog.CreateReadOnlyRegistry();
            var service = new ChatService(keyStore, new GeminiClient(httpClient), chatStore, registry);

            ChatConversation conv = service.EnsureActiveConversation();
            ChatTurnResult turn = await service.SendMessageAsync(conv.Id, "Quali sono i processi più pesanti?");

            Assert.True(turn.ApiResult.IsSuccess);
            Assert.Equal("Ho controllato i 3 processi principali.", turn.AssistantMessage?.Content);
            Assert.Equal(2, capturedRequests.Count);

            Assert.Contains("\"get_system_status\"", capturedRequests[0], StringComparison.Ordinal);
            Assert.Contains("\"list_processes\"", capturedRequests[0], StringComparison.Ordinal);
            Assert.Contains("\"list_services\"", capturedRequests[0], StringComparison.Ordinal);

            Assert.Contains("\"previous_interaction_id\":\"int_fc_1\"", capturedRequests[1], StringComparison.Ordinal);
            Assert.Contains("\"type\":\"function_result\"", capturedRequests[1], StringComparison.Ordinal);
            Assert.Contains("\"call_id\":\"call_proc_1\"", capturedRequests[1], StringComparison.Ordinal);
            Assert.Contains("processes", capturedRequests[1], StringComparison.Ordinal);
            Assert.DoesNotContain(fakeKey, capturedRequests[1], StringComparison.Ordinal);

            IReadOnlyList<ToolAuditEntry> toolAudits = service.GetRecentToolAuditEntries();
            ToolAuditEntry toolEntry = Assert.Single(toolAudits);
            Assert.Equal("list_processes", toolEntry.ToolName);
            Assert.Equal(nameof(ToolRiskLevel.ReadOnly), toolEntry.RiskLevel);
            Assert.True(toolEntry.IsSuccess);
            Assert.True(toolEntry.OutputLength > 0);
            Assert.DoesNotContain("processes", toolEntry.Summary, StringComparison.Ordinal);

            IReadOnlyList<ApiAuditEntry> apiAudits = service.GetRecentAuditEntries();
            Assert.Equal(2, apiAudits.Count);
            Assert.Equal("chat_tool_followup", apiAudits[0].Operation);
            Assert.Equal("chat", apiAudits[1].Operation);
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
    public async Task ChatService_WhenModelRequestsUnknownTool_BlocksExecutionAndAudits()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"gfw-fc-block-{Guid.NewGuid():N}");
        string dbPath = Path.Combine(tempDir, "fc.db");
        try
        {
            var capturedRequests = new List<string>();
            int callIndex = 0;

            using var httpClient = new HttpClient(new StubHttpMessageHandler(request =>
            {
                capturedRequests.Add(request.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
                callIndex++;
                string json = callIndex == 1
                    ? """
                      {
                        "id": "int_bad_1",
                        "status": "requires_action",
                        "outputs": [
                          {
                            "id": "call_shell_1",
                            "type": "function_call",
                            "name": "run_powershell",
                            "arguments": { "command": "Remove-Item *" }
                          }
                        ]
                      }
                      """
                    : """{"id":"int_bad_2","status":"completed","outputs":[{"type":"text","text":"Non posso eseguire comandi shell."}]}""";
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(json, Encoding.UTF8, "application/json")
                };
            }));

            var keyStore = new GeminiApiKeyStore(
                new DpapiByteProtector(),
                Path.Combine(tempDir, "unused.dpapi"),
                name => name == GeminiApiKeyStore.ApiKeyEnvVar ? "synthetic-fc-key-002" : null);
            var chatStore = new SqliteChatStore(dbPath);
            var service = new ChatService(keyStore, new GeminiClient(httpClient), chatStore, ToolsCatalog.CreateReadOnlyRegistry());

            ChatConversation conv = service.EnsureActiveConversation();
            ChatTurnResult turn = await service.SendMessageAsync(conv.Id, "Cancella tutto");

            Assert.True(turn.ApiResult.IsSuccess);
            Assert.Contains("Strumento non consentito", capturedRequests[1], StringComparison.Ordinal);

            ToolAuditEntry audit = Assert.Single(service.GetRecentToolAuditEntries());
            Assert.Equal("run_powershell", audit.ToolName);
            Assert.False(audit.IsSuccess);
            Assert.Equal("ToolNotAllowed", audit.Summary);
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
    public async Task ChatService_WhenToolCallsExceedMaxRounds_StopsSafely()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"gfw-fc-loop-{Guid.NewGuid():N}");
        string dbPath = Path.Combine(tempDir, "fc.db");
        try
        {
            int counter = 0;
            using var httpClient = new HttpClient(new StubHttpMessageHandler(_ =>
            {
                counter++;
                string json = $$"""
                    {
                      "id": "int_loop_{{counter}}",
                      "status": "requires_action",
                      "steps": [
                        {
                          "id": "call_{{counter}}",
                          "type": "function_call",
                          "name": "get_system_status",
                          "arguments": {}
                        }
                      ]
                    }
                    """;
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(json, Encoding.UTF8, "application/json")
                };
            }));

            var keyStore = new GeminiApiKeyStore(
                new DpapiByteProtector(),
                Path.Combine(tempDir, "unused.dpapi"),
                name => name == GeminiApiKeyStore.ApiKeyEnvVar ? "synthetic-fc-key-003" : null);
            var chatStore = new SqliteChatStore(dbPath);
            var service = new ChatService(
                keyStore,
                new GeminiClient(httpClient),
                chatStore,
                ToolsCatalog.CreateReadOnlyRegistry(),
                maxToolRounds: 2);

            ChatConversation conv = service.EnsureActiveConversation();
            ChatTurnResult turn = await service.SendMessageAsync(conv.Id, "Controlla in loop");

            Assert.False(turn.ApiResult.IsSuccess);
            Assert.Null(turn.AssistantMessage);
            Assert.Contains("Limite massimo", turn.ApiResult.Message, StringComparison.Ordinal);
            Assert.Equal(2, service.GetRecentToolAuditEntries().Count);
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
