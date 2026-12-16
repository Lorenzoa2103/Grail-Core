using System.Text.Json;
using GeminiForWindows.Core.Policy;
using GeminiForWindows.Core.Security;
using GeminiForWindows.Core.Snapshot;
using GeminiForWindows.Core.Storage;
using GeminiForWindows.Core.Tools;
using GeminiForWindows.McpServer;
using GeminiForWindows.Tools;

namespace GeminiForWindows.Tests;

public sealed class McpServerTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _dbPath;
    private readonly string _killSwitchFile;

    public McpServerTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"gfw-mcp-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        _dbPath = Path.Combine(_tempDir, "test.db");
        _killSwitchFile = Path.Combine(_tempDir, "kill_switch.engaged");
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
            // Ignore temp cleanup races on Windows.
        }
    }

    [Fact]
    public async Task InitializeAndToolsList_ExposeClosedRegistryWithSchemasAndAnnotations()
    {
        var store = new SqliteChatStore(_dbPath);
        var snapshotService = new SystemSnapshotService(
            new StubSnapshotCollector(),
            store,
            Path.Combine(_tempDir, "snapshots"));
        ToolRegistry registry = ToolsCatalog.CreateDefaultRegistry(snapshotService);
        using var killSwitch = new KillSwitch();
        var server = new McpToolServer(registry, new PolicyEngine(killSwitch), store, sessionId: "mcp-test-init");

        string? initJson = await server.HandleLineAsync(
            """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-03-26","clientInfo":{"name":"antigravity","version":"1.0"}}}""");
        Assert.NotNull(initJson);

        using (JsonDocument initDoc = JsonDocument.Parse(initJson!))
        {
            JsonElement result = initDoc.RootElement.GetProperty("result");
            Assert.Equal("2025-03-26", result.GetProperty("protocolVersion").GetString());
            Assert.Equal("GeminiForWindows.McpServer", result.GetProperty("serverInfo").GetProperty("name").GetString());
            Assert.True(result.GetProperty("capabilities").TryGetProperty("tools", out _));
        }

        string? notifResponse = await server.HandleLineAsync(
            """{"jsonrpc":"2.0","method":"notifications/initialized"}""");
        Assert.Null(notifResponse);

        string? pingJson = await server.HandleLineAsync("""{"jsonrpc":"2.0","id":"p1","method":"ping"}""");
        Assert.NotNull(pingJson);
        using (JsonDocument pingDoc = JsonDocument.Parse(pingJson!))
        {
            Assert.Equal("p1", pingDoc.RootElement.GetProperty("id").GetString());
            Assert.Equal(JsonValueKind.Object, pingDoc.RootElement.GetProperty("result").ValueKind);
        }

        string? listJson = await server.HandleLineAsync("""{"jsonrpc":"2.0","id":2,"method":"tools/list"}""");
        Assert.NotNull(listJson);

        using (JsonDocument listDoc = JsonDocument.Parse(listJson!))
        {
            JsonElement tools = listDoc.RootElement.GetProperty("result").GetProperty("tools");
            Assert.Equal(11, tools.GetArrayLength());

            var names = new List<string>();
            foreach (JsonElement item in tools.EnumerateArray())
            {
                string name = item.GetProperty("name").GetString()!;
                names.Add(name);
                Assert.Equal("object", item.GetProperty("inputSchema").GetProperty("type").GetString());

                JsonElement annotations = item.GetProperty("annotations");
                Assert.False(annotations.GetProperty("openWorldHint").GetBoolean());
                if (name == "kill_process")
                {
                    Assert.False(annotations.GetProperty("readOnlyHint").GetBoolean());
                    Assert.True(annotations.GetProperty("destructiveHint").GetBoolean());
                }
                else if (name == "get_system_status")
                {
                    Assert.True(annotations.GetProperty("readOnlyHint").GetBoolean());
                    Assert.False(annotations.GetProperty("destructiveHint").GetBoolean());
                }
            }

            Assert.Contains("get_system_status", names);
            Assert.Contains("start_app", names);
            Assert.Contains("kill_process", names);
            Assert.Contains("capture_system_snapshot", names);
            Assert.DoesNotContain("run_powershell", names);
        }

        IReadOnlyList<McpAuditEntry> audit = store.GetRecentMcpAuditEntries(10);
        Assert.Equal(3, audit.Count);
        Assert.Contains(audit, e => e.Method == "initialize" && e.IsSuccess);
        Assert.Contains(audit, e => e.Method == "ping" && e.IsSuccess);
        Assert.Contains(audit, e => e.Method == "tools/list" && e.IsSuccess && e.OutputLength == 11);
    }

    [Fact]
    public async Task ToolsCall_ReadOnlyTool_SanitizesSecretsAndTruncatesIdenticallyToFunctionCalling()
    {
        const string fakeActiveKey = "TEST_ACTIVE_KEY_998877665544332211";
        const string fakeGoogleKey = "AIzaSyFakeKeyForMcpSanitizerTest123456";
        const string fakeBearer = "Bearer eyJfakeMcpTokenPayload12345";
        const string fakePassword = "password=SuperSecretMcpPass!";

        string rawOutput = $"key={fakeActiveKey} google={fakeGoogleKey} auth={fakeBearer} {fakePassword} " +
                           new string('x', ToolOutputSanitizer.DefaultMaxChars + 500);

        var readTool = new StubAgentTool("read_diagnostic", ToolRiskLevel.ReadOnly, _ => new ToolExecutionResult(true, rawOutput));
        var registry = new ToolRegistry([readTool]);
        var store = new SqliteChatStore(_dbPath);
        using var killSwitch = new KillSwitch();
        var server = new McpToolServer(
            registry,
            new PolicyEngine(killSwitch),
            store,
            activeApiKeyProvider: () => fakeActiveKey,
            sessionId: "mcp-test-sanitize");

        string? response = await server.HandleLineAsync(
            """{"jsonrpc":"2.0","id":10,"method":"tools/call","params":{"name":"read_diagnostic","arguments":{"secret_arg":"password=DoNotAuditMe"}}}""");
        Assert.NotNull(response);

        using JsonDocument doc = JsonDocument.Parse(response!);
        JsonElement result = doc.RootElement.GetProperty("result");
        Assert.False(result.GetProperty("isError").GetBoolean());

        string text = result.GetProperty("content")[0].GetProperty("text").GetString()!;
        Assert.DoesNotContain(fakeActiveKey, text, StringComparison.Ordinal);
        Assert.DoesNotContain(fakeGoogleKey, text, StringComparison.Ordinal);
        Assert.DoesNotContain("eyJfakeMcpTokenPayload12345", text, StringComparison.Ordinal);
        Assert.DoesNotContain("SuperSecretMcpPass!", text, StringComparison.Ordinal);
        Assert.Contains(SecretRedactor.Placeholder, text, StringComparison.Ordinal);
        Assert.EndsWith("...[troncato]", text, StringComparison.Ordinal);

        // Verify metadata-only audit across all three tables (never secrets, args, or outputs).
        McpAuditEntry mcpAudit = Assert.Single(store.GetRecentMcpAuditEntries(10));
        Assert.Equal("tools/call", mcpAudit.Method);
        Assert.Equal("read_diagnostic", mcpAudit.ToolName);
        Assert.Equal(nameof(ToolRiskLevel.ReadOnly), mcpAudit.RiskLevel);
        Assert.Equal(nameof(PolicyDecision.Allowed), mcpAudit.PolicyDecision);
        Assert.True(mcpAudit.IsSuccess);
        Assert.True(mcpAudit.WasTruncated);
        Assert.True(mcpAudit.OutputLength > ToolOutputSanitizer.DefaultMaxChars);
        Assert.Equal("OK (Truncated)", mcpAudit.Summary);
        Assert.DoesNotContain("DoNotAuditMe", mcpAudit.Summary, StringComparison.Ordinal);

        ToolAuditEntry toolAudit = Assert.Single(store.GetRecentToolAuditEntries(10));
        Assert.Equal("read_diagnostic", toolAudit.ToolName);
        Assert.True(toolAudit.WasTruncated);

        PolicyAuditEntry policyAudit = Assert.Single(store.GetRecentPolicyAuditEntries(10));
        Assert.Equal(nameof(PolicyDecision.Allowed), policyAudit.Decision);
    }

    [Fact]
    public async Task ToolsCall_UnlistedTool_IsRejectedByClosedRegistryAndAudited()
    {
        var readTool = new StubAgentTool("get_system_status", ToolRiskLevel.ReadOnly, _ => new ToolExecutionResult(true, "ok"));
        var registry = new ToolRegistry([readTool]);
        var store = new SqliteChatStore(_dbPath);
        using var killSwitch = new KillSwitch();
        var server = new McpToolServer(registry, new PolicyEngine(killSwitch), store, sessionId: "mcp-test-unlisted");

        string? response = await server.HandleLineAsync(
            """{"jsonrpc":"2.0","id":11,"method":"tools/call","params":{"name":"run_powershell","arguments":{"command":"whoami"}}}""");
        Assert.NotNull(response);

        using JsonDocument doc = JsonDocument.Parse(response!);
        JsonElement result = doc.RootElement.GetProperty("result");
        Assert.True(result.GetProperty("isError").GetBoolean());
        Assert.Contains("Strumento non consentito", result.GetProperty("content")[0].GetProperty("text").GetString()!);

        PolicyAuditEntry policyAudit = Assert.Single(store.GetRecentPolicyAuditEntries(10));
        Assert.Equal(nameof(PolicyDecision.DeniedToolNotAllowed), policyAudit.Decision);
        Assert.Equal("ToolNotInRegistry", policyAudit.ReasonCode);

        ToolAuditEntry toolAudit = Assert.Single(store.GetRecentToolAuditEntries(10));
        Assert.Equal("ToolNotAllowed", toolAudit.Summary);

        McpAuditEntry mcpAudit = Assert.Single(store.GetRecentMcpAuditEntries(10));
        Assert.False(mcpAudit.IsSuccess);
        Assert.Equal(nameof(PolicyDecision.DeniedToolNotAllowed), mcpAudit.PolicyDecision);
    }

    [Fact]
    public async Task ToolsCall_RiskyTools_EnforceConfirmationFailClosed_RejectAndApprove()
    {
        int executions = 0;
        var riskyTool = new StubAgentTool("kill_process", ToolRiskLevel.DestructiveOrAdmin, _ =>
        {
            executions++;
            return new ToolExecutionResult(true, """{"terminated":true}""");
        });
        var registry = new ToolRegistry([riskyTool]);
        var store = new SqliteChatStore(_dbPath);

        // 1) Fail-closed when no confirmation handler is configured.
        using (var ks1 = new KillSwitch())
        {
            var serverNoHandler = new McpToolServer(registry, new PolicyEngine(ks1, confirmationHandler: null), store, sessionId: "mcp-no-handler");
            string? res1 = await serverNoHandler.HandleLineAsync(
                """{"jsonrpc":"2.0","id":20,"method":"tools/call","params":{"name":"kill_process","arguments":{"pid":9999}}}""");
            using JsonDocument doc1 = JsonDocument.Parse(res1!);
            Assert.True(doc1.RootElement.GetProperty("result").GetProperty("isError").GetBoolean());
            Assert.Equal(0, executions);
        }

        // 2) Denied when confirmation handler rejects.
        using (var ks2 = new KillSwitch())
        {
            var denyHandler = new StubConfirmationHandler(approve: false);
            var serverDeny = new McpToolServer(registry, new PolicyEngine(ks2, denyHandler), store, sessionId: "mcp-deny");
            string? res2 = await serverDeny.HandleLineAsync(
                """{"jsonrpc":"2.0","id":21,"method":"tools/call","params":{"name":"kill_process","arguments":{"pid":9999}}}""");
            using JsonDocument doc2 = JsonDocument.Parse(res2!);
            Assert.True(doc2.RootElement.GetProperty("result").GetProperty("isError").GetBoolean());
            Assert.Equal(0, executions);
            Assert.NotNull(denyHandler.LastRequest);
        }

        // 3) Approved only when user explicitly confirms; preview redacts secrets.
        using (var ks3 = new KillSwitch())
        {
            var approveHandler = new StubConfirmationHandler(approve: true);
            var serverApprove = new McpToolServer(registry, new PolicyEngine(ks3, approveHandler), store, sessionId: "mcp-approve");
            string? res3 = await serverApprove.HandleLineAsync(
                """{"jsonrpc":"2.0","id":22,"method":"tools/call","params":{"name":"kill_process","arguments":{"pid":9999,"token":"AIzaSyShouldBeRedactedInPreview12345"}}}""");
            using JsonDocument doc3 = JsonDocument.Parse(res3!);
            Assert.False(doc3.RootElement.GetProperty("result").GetProperty("isError").GetBoolean());
            Assert.Equal(1, executions);
            Assert.NotNull(approveHandler.LastRequest);
            Assert.DoesNotContain("AIzaSyShouldBeRedactedInPreview12345", approveHandler.LastRequest!.ArgumentsPreview, StringComparison.Ordinal);
            Assert.Contains(SecretRedactor.Placeholder, approveHandler.LastRequest.ArgumentsPreview, StringComparison.Ordinal);
        }

        IReadOnlyList<McpAuditEntry> audits = store.GetRecentMcpAuditEntries(10);
        Assert.Contains(audits, a => a.PolicyDecision == nameof(PolicyDecision.DeniedNoConfirmationHandler) && !a.IsSuccess);
        Assert.Contains(audits, a => a.PolicyDecision == nameof(PolicyDecision.DeniedByUser) && !a.IsSuccess);
        Assert.Contains(audits, a => a.PolicyDecision == nameof(PolicyDecision.ApprovedByUser) && a.IsSuccess);
    }

    [Fact]
    public async Task ToolsCall_KillSwitch_BlocksInMemoryAndCrossProcessSharedMarker()
    {
        int executions = 0;
        var readTool = new StubAgentTool("get_system_status", ToolRiskLevel.ReadOnly, _ =>
        {
            executions++;
            return new ToolExecutionResult(true, """{"ok":true}""");
        });
        var registry = new ToolRegistry([readTool]);
        var store = new SqliteChatStore(_dbPath);
        var sharedState = new SharedKillSwitchState(_killSwitchFile);
        using var killSwitch = new KillSwitch();
        var server = new McpToolServer(registry, new PolicyEngine(killSwitch), store, sharedState, sessionId: "mcp-kill");

        // Engage cross-process shared kill switch (simulating WPF app Stop button / Ctrl+Alt+K).
        sharedState.SetEngaged(true);
        string? blockedRes = await server.HandleLineAsync(
            """{"jsonrpc":"2.0","id":30,"method":"tools/call","params":{"name":"get_system_status","arguments":{}}}""");
        using (JsonDocument blockedDoc = JsonDocument.Parse(blockedRes!))
        {
            Assert.True(blockedDoc.RootElement.GetProperty("result").GetProperty("isError").GetBoolean());
            Assert.Contains("kill switch", blockedDoc.RootElement.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString()!, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(0, executions);
        }

        // Release shared kill switch -> MCP server resumes.
        sharedState.SetEngaged(false);
        string? allowedRes = await server.HandleLineAsync(
            """{"jsonrpc":"2.0","id":31,"method":"tools/call","params":{"name":"get_system_status","arguments":{}}}""");
        using (JsonDocument allowedDoc = JsonDocument.Parse(allowedRes!))
        {
            Assert.False(allowedDoc.RootElement.GetProperty("result").GetProperty("isError").GetBoolean());
            Assert.Equal(1, executions);
        }

        // Engage in-memory kill switch directly -> blocked again.
        killSwitch.Engage();
        string? blockedMemRes = await server.HandleLineAsync(
            """{"jsonrpc":"2.0","id":32,"method":"tools/call","params":{"name":"get_system_status","arguments":{}}}""");
        using (JsonDocument blockedMemDoc = JsonDocument.Parse(blockedMemRes!))
        {
            Assert.True(blockedMemDoc.RootElement.GetProperty("result").GetProperty("isError").GetBoolean());
            Assert.Equal(1, executions);
        }

        IReadOnlyList<McpAuditEntry> audits = store.GetRecentMcpAuditEntries(10);
        Assert.Equal(2, audits.Count(a => a.PolicyDecision == nameof(PolicyDecision.DeniedKillSwitch)));
    }

    [Fact]
    public async Task StdioLoop_HandlesNdjsonFramingAndProtocolErrorsWithoutPollutingStdout()
    {
        var registry = new ToolRegistry([new StubAgentTool("get_system_status", ToolRiskLevel.ReadOnly, _ => new ToolExecutionResult(true, "ok"))]);
        var store = new SqliteChatStore(_dbPath);
        using var killSwitch = new KillSwitch();
        var server = new McpToolServer(registry, new PolicyEngine(killSwitch), store, sessionId: "mcp-stdio");

        string stdinPayload = string.Join('\n', new[]
        {
            "{invalid json",
            """{"jsonrpc":"1.0","id":1,"method":"ping"}""",
            """{"jsonrpc":"2.0","id":2,"method":"resources/list"}""",
            """{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{}}""",
            """{"jsonrpc":"2.0","id":4,"method":"tools/call","params":{"name":"get_system_status","arguments":"not-an-object"}}""",
            """{"jsonrpc":"2.0","method":"notifications/initialized"}""",
            """{"jsonrpc":"2.0","id":5,"method":"ping"}"""
        });

        using var input = new StringReader(stdinPayload);
        using var output = new StringWriter();
        using var error = new StringWriter();

        await server.RunStdioLoopAsync(input, output, error);

        Assert.Contains("transport=stdio", error.ToString(), StringComparison.Ordinal);

        string[] stdoutLines = output.ToString()
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(6, stdoutLines.Length); // 6 requests with responses; 1 notification produces no output line.

        int[] expectedErrorCodes = [-32700, -32600, -32601, -32602, -32602];
        for (int i = 0; i < expectedErrorCodes.Length; i++)
        {
            using JsonDocument errDoc = JsonDocument.Parse(stdoutLines[i]);
            Assert.Equal("2.0", errDoc.RootElement.GetProperty("jsonrpc").GetString());
            Assert.Equal(expectedErrorCodes[i], errDoc.RootElement.GetProperty("error").GetProperty("code").GetInt32());
        }

        using JsonDocument okDoc = JsonDocument.Parse(stdoutLines[5]);
        Assert.Equal(5, okDoc.RootElement.GetProperty("id").GetInt32());
        Assert.True(okDoc.RootElement.TryGetProperty("result", out _));
    }

    private sealed class StubAgentTool(
        string name,
        ToolRiskLevel riskLevel,
        Func<JsonElement, ToolExecutionResult> handler) : IAgentTool
    {
        public ToolDefinition Definition { get; } = new(
            Name: name,
            Description: $"Test tool {name}",
            RiskLevel: riskLevel,
            ParametersSchema: ParseSchema("""{"type":"object","properties":{}}"""));

        private static JsonElement ParseSchema(string json)
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            return doc.RootElement.Clone();
        }

        public Task<ToolExecutionResult> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken = default) =>
            Task.FromResult(handler(arguments));
    }

    private sealed class StubConfirmationHandler(bool approve) : IActionConfirmationHandler
    {
        public ToolConfirmationRequest? LastRequest { get; private set; }

        public Task<bool> ConfirmAsync(ToolConfirmationRequest request, CancellationToken cancellationToken = default)
        {
            LastRequest = request;
            return Task.FromResult(approve);
        }
    }

    private sealed class StubSnapshotCollector : ISystemSnapshotCollector
    {
        public Task<SystemSnapshot> CollectAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Stub collector is only used for registry wiring.");
    }
}
