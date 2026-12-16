using System.Net;
using System.Text;
using System.Text.Json;
using GeminiForWindows.Core.Chat;
using GeminiForWindows.Core.Config;
using GeminiForWindows.Core.Gemini;
using GeminiForWindows.Core.Policy;
using GeminiForWindows.Core.Storage;
using GeminiForWindows.Core.Tools;
using GeminiForWindows.Tools.Security;

namespace GeminiForWindows.Tests;

public sealed class PolicyEngineTests
{
    [Fact]
    public async Task PolicyEngine_ReadOnlyTool_IsAllowedWithoutConfirmation()
    {
        using var killSwitch = new KillSwitch();
        var engine = new PolicyEngine(killSwitch, confirmationHandler: null);
        var spyTool = new SpyRiskyTool("read_probe", ToolRiskLevel.ReadOnly);
        using JsonDocument args = JsonDocument.Parse("{}");

        PolicyEvaluation eval = await engine.EvaluateAsync("read_probe", spyTool, args.RootElement);

        Assert.True(eval.IsPermitted);
        Assert.Equal(PolicyDecision.Allowed, eval.Decision);
        Assert.Equal(ToolRiskLevel.ReadOnly, eval.RiskLevel);
    }

    [Theory]
    [InlineData(ToolRiskLevel.ReversibleWrite)]
    [InlineData(ToolRiskLevel.DestructiveOrAdmin)]
    public async Task PolicyEngine_RiskyTools_WithoutConfirmationHandler_AreDeniedFailClosed(ToolRiskLevel riskLevel)
    {
        using var killSwitch = new KillSwitch();
        var engine = new PolicyEngine(killSwitch, confirmationHandler: null);
        var spyTool = new SpyRiskyTool("risky_action", riskLevel);
        using JsonDocument args = JsonDocument.Parse("{}");

        PolicyEvaluation eval = await engine.EvaluateAsync("risky_action", spyTool, args.RootElement);

        Assert.False(eval.IsPermitted);
        Assert.Equal(PolicyDecision.DeniedNoConfirmationHandler, eval.Decision);
        Assert.Equal(riskLevel, eval.RiskLevel);
    }

    [Fact]
    public async Task ChatService_RiskyTool_WhenUserDenies_NeverExecutesAndAuditsDecision()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"gfw-pol-deny-{Guid.NewGuid():N}");
        string dbPath = Path.Combine(tempDir, "policy.db");
        try
        {
            var spyTool = new SpyRiskyTool("kill_process_sim", ToolRiskLevel.DestructiveOrAdmin);
            var registry = new ToolRegistry([spyTool]);
            var capturedRequests = new List<string>();
            int callIndex = 0;

            using var httpClient = new HttpClient(new StubHttpMessageHandler(request =>
            {
                capturedRequests.Add(request.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
                callIndex++;
                string json = callIndex == 1
                    ? """
                      {
                        "id": "int_pol_1",
                        "status": "requires_action",
                        "steps": [
                          {
                            "id": "call_risky_1",
                            "type": "function_call",
                            "name": "kill_process_sim",
                            "arguments": { "pid": 1234 }
                          }
                        ]
                      }
                      """
                    : """{"id":"int_pol_2","status":"completed","outputs":[{"type":"text","text":"Operazione annullata su tua richiesta."}]}""";
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(json, Encoding.UTF8, "application/json")
                };
            }));

            using var killSwitch = new KillSwitch();
            var confirmation = new StubConfirmationHandler(_ => false);
            var service = CreateService(tempDir, dbPath, httpClient, registry, new PolicyEngine(killSwitch, confirmation));

            ChatConversation conv = service.EnsureActiveConversation();
            ChatTurnResult turn = await service.SendMessageAsync(conv.Id, "Termina processo 1234");

            Assert.True(turn.ApiResult.IsSuccess);
            Assert.Single(confirmation.ReceivedRequests);
            Assert.Equal(0, spyTool.ExecuteCount);
            Assert.Contains("rifiutata", capturedRequests[1], StringComparison.Ordinal);

            PolicyAuditEntry entry = Assert.Single(service.GetRecentPolicyAuditEntries());
            Assert.Equal("kill_process_sim", entry.ToolName);
            Assert.Equal(nameof(ToolRiskLevel.DestructiveOrAdmin), entry.RiskLevel);
            Assert.Equal(nameof(PolicyDecision.DeniedByUser), entry.Decision);
            Assert.Empty(service.GetRecentToolAuditEntries());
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
    public async Task ChatService_RiskyTool_WhenUserApproves_RedactsPreviewExecutesAndAudits()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"gfw-pol-ok-{Guid.NewGuid():N}");
        string dbPath = Path.Combine(tempDir, "policy.db");
        try
        {
            const string fakeKey = "synthetic-policy-secret-key";
            var spyTool = new SpyRiskyTool("update_setting_sim", ToolRiskLevel.ReversibleWrite);
            var registry = new ToolRegistry([spyTool]);
            int callIndex = 0;

            using var httpClient = new HttpClient(new StubHttpMessageHandler(_ =>
            {
                callIndex++;
                string json = callIndex == 1
                    ? $$"""
                        {
                          "id": "int_pol_ok_1",
                          "status": "requires_action",
                          "outputs": [
                            {
                              "id": "call_risky_ok",
                              "type": "function_call",
                              "name": "update_setting_sim",
                              "arguments": { "key": "{{fakeKey}}", "theme": "dark" }
                            }
                          ]
                        }
                        """
                    : """{"id":"int_pol_ok_2","status":"completed","outputs":[{"type":"text","text":"Impostazione aggiornata."}]}""";
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(json, Encoding.UTF8, "application/json")
                };
            }));

            using var killSwitch = new KillSwitch();
            var confirmation = new StubConfirmationHandler(_ => true);
            var service = CreateService(tempDir, dbPath, httpClient, registry, new PolicyEngine(killSwitch, confirmation), fakeKey);

            ChatConversation conv = service.EnsureActiveConversation();
            ChatTurnResult turn = await service.SendMessageAsync(conv.Id, "Cambia tema");

            Assert.True(turn.ApiResult.IsSuccess);
            Assert.Equal(1, spyTool.ExecuteCount);
            ToolConfirmationRequest req = Assert.Single(confirmation.ReceivedRequests);
            Assert.Equal(ToolRiskLevel.ReversibleWrite, req.RiskLevel);
            Assert.DoesNotContain(fakeKey, req.ArgumentsPreview, StringComparison.Ordinal);

            PolicyAuditEntry policyEntry = Assert.Single(service.GetRecentPolicyAuditEntries());
            Assert.Equal(nameof(PolicyDecision.ApprovedByUser), policyEntry.Decision);
            Assert.Equal(nameof(ToolRiskLevel.ReversibleWrite), policyEntry.RiskLevel);
            Assert.DoesNotContain(fakeKey, policyEntry.ReasonCode, StringComparison.Ordinal);

            ToolAuditEntry toolEntry = Assert.Single(service.GetRecentToolAuditEntries());
            Assert.Equal("update_setting_sim", toolEntry.ToolName);
            Assert.True(toolEntry.IsSuccess);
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
    public async Task ChatService_KillSwitch_BlocksReadOnlyToolsAndChatTurnsAndAudits()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"gfw-ks-block-{Guid.NewGuid():N}");
        string dbPath = Path.Combine(tempDir, "ks.db");
        try
        {
            var spyReadOnly = new SpyRiskyTool("read_probe", ToolRiskLevel.ReadOnly);
            var registry = new ToolRegistry([spyReadOnly]);
            int httpCalls = 0;

            using var httpClient = new HttpClient(new StubHttpMessageHandler(_ =>
            {
                httpCalls++;
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        """{"id":"int_after_reset","status":"completed","outputs":[{"type":"text","text":"Ripristinato OK"}]}""",
                        Encoding.UTF8,
                        "application/json")
                };
            }));

            using var killSwitch = new KillSwitch();
            var policyEngine = new PolicyEngine(killSwitch, new StubConfirmationHandler(_ => true));
            var service = CreateService(tempDir, dbPath, httpClient, registry, policyEngine);

            // Engage kill switch before evaluating a ReadOnly tool and sending a chat turn.
            Assert.True(service.EngageKillSwitch());
            using JsonDocument emptyArgs = JsonDocument.Parse("{}");
            PolicyEvaluation toolEval = await policyEngine.EvaluateAsync("read_probe", spyReadOnly, emptyArgs.RootElement);
            Assert.False(toolEval.IsPermitted);
            Assert.Equal(PolicyDecision.DeniedKillSwitch, toolEval.Decision);

            ChatConversation conv = service.EnsureActiveConversation();
            ChatTurnResult blockedTurn = await service.SendMessageAsync(conv.Id, "Ciao?");
            Assert.False(blockedTurn.ApiResult.IsSuccess);
            Assert.Equal(0, httpCalls);
            Assert.Equal(0, spyReadOnly.ExecuteCount);

            // Reset restores normal operation.
            Assert.True(service.ResetKillSwitch());
            ChatTurnResult resumedTurn = await service.SendMessageAsync(conv.Id, "Riprovo ora");
            Assert.True(resumedTurn.ApiResult.IsSuccess);
            Assert.Equal(1, httpCalls);

            IReadOnlyList<PolicyAuditEntry> audits = service.GetRecentPolicyAuditEntries();
            Assert.Equal(3, audits.Count);
            Assert.Equal("KillSwitchReset", audits[0].Decision);
            Assert.Equal(nameof(PolicyDecision.DeniedKillSwitch), audits[1].Decision);
            Assert.Equal("KillSwitchEngaged", audits[2].Decision);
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
    public async Task ChatService_KillSwitch_CancelsInFlightRequestImmediately()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"gfw-ks-inflight-{Guid.NewGuid():N}");
        string dbPath = Path.Combine(tempDir, "ks-inflight.db");
        try
        {
            var requestStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var httpClient = new HttpClient(new AsyncStubHttpMessageHandler(async (_, ct) =>
            {
                requestStarted.TrySetResult();
                await Task.Delay(TimeSpan.FromSeconds(10), ct);
                return new HttpResponseMessage(HttpStatusCode.OK);
            }));

            using var killSwitch = new KillSwitch();
            var service = CreateService(
                tempDir,
                dbPath,
                httpClient,
                new ToolRegistry([]),
                new PolicyEngine(killSwitch));

            ChatConversation conv = service.EnsureActiveConversation();
            Task<ChatTurnResult> sendTask = service.SendMessageAsync(conv.Id, "Operazione lunga");
            await requestStarted.Task;

            Assert.True(service.EngageKillSwitch());
            ChatTurnResult result = await sendTask;

            Assert.False(result.ApiResult.IsSuccess);
            Assert.Contains("kill switch", result.ApiResult.Message, StringComparison.OrdinalIgnoreCase);

            IReadOnlyList<PolicyAuditEntry> audits = service.GetRecentPolicyAuditEntries();
            Assert.Contains(audits, a => a.Decision == nameof(PolicyDecision.DeniedKillSwitch) && a.ReasonCode == "KillSwitchCancelledInFlight");
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    private static ChatService CreateService(
        string tempDir,
        string dbPath,
        HttpClient httpClient,
        ToolRegistry registry,
        PolicyEngine policyEngine,
        string apiKey = "synthetic-policy-key-001")
    {
        var keyStore = new GeminiApiKeyStore(
            new DpapiByteProtector(),
            Path.Combine(tempDir, "unused.dpapi"),
            name => name == GeminiApiKeyStore.ApiKeyEnvVar ? apiKey : null);
        var chatStore = new SqliteChatStore(dbPath);
        return new ChatService(keyStore, new GeminiClient(httpClient), chatStore, registry, policyEngine: policyEngine);
    }

    private sealed class SpyRiskyTool(string name, ToolRiskLevel riskLevel) : IAgentTool
    {
        public int ExecuteCount { get; private set; }

        public ToolDefinition Definition { get; } = new(
            Name: name,
            Description: "Strumento di test controllato dal PolicyEngine.",
            RiskLevel: riskLevel,
            ParametersSchema: ParseEmptySchema());

        public Task<ToolExecutionResult> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken = default)
        {
            ExecuteCount++;
            return Task.FromResult(new ToolExecutionResult(true, """{"executed":true}"""));
        }

        private static JsonElement ParseEmptySchema()
        {
            using JsonDocument doc = JsonDocument.Parse("""{"type":"object","properties":{}}""");
            return doc.RootElement.Clone();
        }
    }

    private sealed class StubConfirmationHandler(Func<ToolConfirmationRequest, bool> decision) : IActionConfirmationHandler
    {
        public List<ToolConfirmationRequest> ReceivedRequests { get; } = [];

        public Task<bool> ConfirmAsync(ToolConfirmationRequest request, CancellationToken cancellationToken = default)
        {
            ReceivedRequests.Add(request);
            return Task.FromResult(decision(request));
        }
    }

    private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(handler(request));
    }

    private sealed class AsyncStubHttpMessageHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            handler(request, cancellationToken);
    }
}
