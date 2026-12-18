using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using Grail.Core.Chat;
using Grail.Core.Config;
using Grail.Core.Gemini;
using Grail.Core.Policy;
using Grail.Core.Storage;
using Grail.Core.Tools;
using Grail.Tools;
using Grail.Tools.Actions;
using Grail.Tools.Security;
using Grail.Tools.System;

namespace Grail.Tests;

public sealed class Phase1ToolsTests
{
    [Fact]
    public async Task StartAppTool_RejectsDisallowedApp_AndStartsAllowlistedAppWithoutShell()
    {
        ProcessStartInfo? capturedStartInfo = null;
        var tool = new StartAppTool(processStarter: info =>
        {
            capturedStartInfo = info;
            return 4242;
        });

        Assert.Equal(ToolRiskLevel.ReversibleWrite, tool.Definition.RiskLevel);

        using JsonDocument badArgs = JsonDocument.Parse("""{"app_name":"powershell"}""");
        ToolExecutionResult blocked = await tool.ExecuteAsync(badArgs.RootElement);
        Assert.False(blocked.IsSuccess);
        Assert.Null(capturedStartInfo);
        Assert.Contains("allowlist", blocked.ErrorMessage, StringComparison.OrdinalIgnoreCase);

        using JsonDocument okArgs = JsonDocument.Parse("""{"app_name":"notepad"}""");
        ToolExecutionResult ok = await tool.ExecuteAsync(okArgs.RootElement);
        Assert.True(ok.IsSuccess, ok.ErrorMessage);
        Assert.NotNull(capturedStartInfo);
        Assert.False(capturedStartInfo.UseShellExecute);
        Assert.Equal("notepad.exe", capturedStartInfo.FileName);
        Assert.Contains("\"pid\":4242", ok.Output, StringComparison.Ordinal);

        foreach (string alias in new[] { "fotocamera", "camera" })
        {
            capturedStartInfo = null;
            using JsonDocument cameraArgs = JsonDocument.Parse($$"""{"app_name":"{{alias}}"}""");
            ToolExecutionResult camera = await tool.ExecuteAsync(cameraArgs.RootElement);
            Assert.True(camera.IsSuccess, camera.ErrorMessage);
            Assert.NotNull(capturedStartInfo);
            Assert.Equal("microsoft.windows.camera:", capturedStartInfo.FileName);
            Assert.True(capturedStartInfo.UseShellExecute);
        }
    }

    [Fact]
    public async Task KillProcessTool_RejectsSystemSelfAndCriticalProcesses_AndTerminatesAllowedPid()
    {
        int? killedPid = null;
        var tool = new KillProcessTool(
            processNameResolver: pid => pid switch
            {
                100 => "lsass",
                5555 => "notepad",
                _ => null
            },
            processTerminator: pid => killedPid = pid);

        Assert.Equal(ToolRiskLevel.DestructiveOrAdmin, tool.Definition.RiskLevel);

        using JsonDocument systemPidArgs = JsonDocument.Parse("""{"pid":4}""");
        Assert.False((await tool.ExecuteAsync(systemPidArgs.RootElement)).IsSuccess);

        using JsonDocument selfPidArgs = JsonDocument.Parse($$"""{"pid":{{Environment.ProcessId}}}""");
        Assert.False((await tool.ExecuteAsync(selfPidArgs.RootElement)).IsSuccess);

        using JsonDocument criticalArgs = JsonDocument.Parse("""{"pid":100}""");
        ToolExecutionResult criticalResult = await tool.ExecuteAsync(criticalArgs.RootElement);
        Assert.False(criticalResult.IsSuccess);
        Assert.Contains("protetto", criticalResult.ErrorMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Null(killedPid);

        using JsonDocument okArgs = JsonDocument.Parse("""{"pid":5555}""");
        ToolExecutionResult okResult = await tool.ExecuteAsync(okArgs.RootElement);
        Assert.True(okResult.IsSuccess, okResult.ErrorMessage);
        Assert.Equal(5555, killedPid);
        Assert.Contains("\"terminated\":true", okResult.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ChatService_StartAppAndKillProcess_EnforcePolicyConfirmationAndAudit()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"grail-p1-pol-{Guid.NewGuid():N}");
        string dbPath = Path.Combine(tempDir, "p1.db");
        try
        {
            int startedCount = 0;
            int killedCount = 0;
            var startTool = new StartAppTool(processStarter: _ =>
            {
                startedCount++;
                return 7001;
            });
            var killTool = new KillProcessTool(
                processNameResolver: _ => "notepad",
                processTerminator: _ => killedCount++);

            var registry = new ToolRegistry([startTool, killTool]);
            int step = 0;
            using var httpClient = new HttpClient(new StubHttpMessageHandler(_ =>
            {
                step++;
                string json = step switch
                {
                    1 => """{"id":"int_p1_1","status":"requires_action","steps":[{"id":"c1","type":"function_call","name":"kill_process","arguments":{"pid":7001}}]}""",
                    2 => """{"id":"int_p1_2","status":"completed","outputs":[{"type":"text","text":"Kill annullato."}]}""",
                    3 => """{"id":"int_p1_3","status":"requires_action","steps":[{"id":"c2","type":"function_call","name":"start_app","arguments":{"app_name":"calc"}}]}""",
                    _ => """{"id":"int_p1_4","status":"completed","outputs":[{"type":"text","text":"Calcolatrice avviata."}]}"""
                };
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(json, Encoding.UTF8, "application/json")
                };
            }));

            bool allowConfirmation = false;
            using var killSwitch = new KillSwitch();
            var policyEngine = new PolicyEngine(killSwitch, new DelegateConfirmationHandler(_ => allowConfirmation));
            var keyStore = new GeminiApiKeyStore(
                new DpapiByteProtector(),
                Path.Combine(tempDir, "unused.dpapi"),
                name => name == GeminiApiKeyStore.ApiKeyEnvVar ? "synthetic-p1-key" : null);
            var chatStore = new SqliteChatStore(dbPath);
            var service = new ChatService(keyStore, new GeminiClient(httpClient), chatStore, registry, policyEngine: policyEngine);

            ChatConversation conv = service.EnsureActiveConversation();

            // 1. User denies kill_process -> never executes, DeniedByUser audited.
            allowConfirmation = false;
            ChatTurnResult denyTurn = await service.SendMessageAsync(conv.Id, "Chiudi notepad 7001");
            Assert.True(denyTurn.ApiResult.IsSuccess);
            Assert.Equal(0, killedCount);

            // 2. User approves start_app -> executes once, ApprovedByUser + tool OK audited.
            allowConfirmation = true;
            ChatTurnResult approveTurn = await service.SendMessageAsync(conv.Id, "Apri calcolatrice");
            Assert.True(approveTurn.ApiResult.IsSuccess);
            Assert.Equal(1, startedCount);

            IReadOnlyList<PolicyAuditEntry> policyAudits = service.GetRecentPolicyAuditEntries();
            Assert.Equal(2, policyAudits.Count);
            Assert.Equal("start_app", policyAudits[0].ToolName);
            Assert.Equal(nameof(PolicyDecision.ApprovedByUser), policyAudits[0].Decision);
            Assert.Equal("kill_process", policyAudits[1].ToolName);
            Assert.Equal(nameof(PolicyDecision.DeniedByUser), policyAudits[1].Decision);

            ToolAuditEntry toolAudit = Assert.Single(service.GetRecentToolAuditEntries());
            Assert.Equal("start_app", toolAudit.ToolName);
            Assert.True(toolAudit.IsSuccess);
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
    public async Task ReadEventLogTool_ReadsApplicationLogAndRejectsDisallowedLogName()
    {
        var tool = new ReadEventLogTool();
        Assert.Equal(ToolRiskLevel.ReadOnly, tool.Definition.RiskLevel);

        using JsonDocument okArgs = JsonDocument.Parse("""{"log_name":"Application","level":"all","limit":5}""");
        ToolExecutionResult ok = await tool.ExecuteAsync(okArgs.RootElement);
        Assert.True(ok.IsSuccess, ok.ErrorMessage);
        using JsonDocument output = JsonDocument.Parse(ok.Output);
        Assert.Equal("Application", output.RootElement.GetProperty("log_name").GetString());
        Assert.InRange(output.RootElement.GetProperty("returned").GetInt32(), 0, 5);

        using JsonDocument badArgs = JsonDocument.Parse("""{"log_name":"Security"}""");
        ToolExecutionResult bad = await tool.ExecuteAsync(badArgs.RootElement);
        Assert.False(bad.IsSuccess);
    }

    [Fact]
    public async Task ListInstalledAppsTool_ReturnsValidJsonAndRespectsLimit()
    {
        var tool = new ListInstalledAppsTool();
        Assert.Equal(ToolRiskLevel.ReadOnly, tool.Definition.RiskLevel);

        using JsonDocument args = JsonDocument.Parse("""{"limit":10}""");
        ToolExecutionResult result = await tool.ExecuteAsync(args.RootElement);

        Assert.True(result.IsSuccess, result.ErrorMessage);
        using JsonDocument output = JsonDocument.Parse(result.Output);
        int returned = output.RootElement.GetProperty("returned").GetInt32();
        Assert.InRange(returned, 0, 10);
        Assert.Equal(returned, output.RootElement.GetProperty("apps").GetArrayLength());
    }

    [Fact]
    public async Task ListStartupItemsTool_ReturnsValidJsonAndRespectsLimit()
    {
        var tool = new ListStartupItemsTool();
        Assert.Equal(ToolRiskLevel.ReadOnly, tool.Definition.RiskLevel);

        using JsonDocument args = JsonDocument.Parse("""{"limit":10}""");
        ToolExecutionResult result = await tool.ExecuteAsync(args.RootElement);

        Assert.True(result.IsSuccess, result.ErrorMessage);
        using JsonDocument output = JsonDocument.Parse(result.Output);
        int returned = output.RootElement.GetProperty("returned").GetInt32();
        Assert.InRange(returned, 0, 10);
        Assert.Equal(returned, output.RootElement.GetProperty("startup_items").GetArrayLength());
    }

    [Fact]
    public void ToolsCatalog_CreateDefaultRegistry_RegistersAllEightExpectedTools()
    {
        ToolRegistry registry = ToolsCatalog.CreateDefaultRegistry();
        string[] names = registry.Definitions.Select(d => d.Name).ToArray();

        Assert.Equal(8, names.Length);
        Assert.Contains("get_system_status", names);
        Assert.Contains("list_processes", names);
        Assert.Contains("list_services", names);
        Assert.Contains("read_event_log", names);
        Assert.Contains("list_installed_apps", names);
        Assert.Contains("list_startup_items", names);
        Assert.Contains("start_app", names);
        Assert.Contains("kill_process", names);
    }

    private sealed class DelegateConfirmationHandler(Func<ToolConfirmationRequest, bool> handler) : IActionConfirmationHandler
    {
        public Task<bool> ConfirmAsync(ToolConfirmationRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(handler(request));
    }

    private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(handler(request));
    }
}
