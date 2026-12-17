using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Grail.Core.Agent;
using Grail.Core.Chat;
using Grail.Core.Config;
using Grail.Core.Gemini;
using Grail.Core.Mcp;
using Grail.Core.Policy;
using Grail.Core.Skills;
using Grail.Core.Storage;
using Grail.Core.Tools;
using Grail.Tools.Security;

namespace Grail.Tests;

public sealed class SkillsMcpSubagentsTests
{
    // --- SKILLS ---

    [Fact]
    public void Skills_SeedBuiltIns_AllStartDisabled_AndRequireReviewToEnable()
    {
        using var tmp = new TempDir();
        var audit = new RecordingAuditSink();
        var svc = new SkillService(tmp.Sub("skills"), tmp.Sub("skills-state.json"), audit);

        int seeded = svc.EnsureBuiltInSkills();
        Assert.Equal(5, seeded);
        Assert.Equal(0, svc.EnsureBuiltInSkills());

        IReadOnlyList<SkillEntry> list = svc.ListSkills();
        Assert.Equal(5, list.Count);
        Assert.All(list, s =>
        {
            Assert.True(s.IsBuiltIn);
            Assert.False(s.IsEnabled);
            Assert.True(s.NeedsReview);
            Assert.True(s.IsValid);
            Assert.False(s.HasSecret);
        });

        Assert.Contains(list, s => s.Slug == "briefing-giornaliero");
        Assert.Contains(list, s => s.Slug == "organizzazione-file");
        Assert.Contains(list, s => s.Slug == "dottore-sistema");
        Assert.Contains(list, s => s.Slug == "ricerca-web-fonti");
        Assert.Contains(list, s => s.Slug == "preparazione-riunione");

        // Cannot enable without review.
        SkillOperationResult noReview = svc.SetSkillEnabled("briefing-giornaliero", enabled: true, userReviewedContent: false);
        Assert.False(noReview.IsSuccess);
        Assert.Empty(svc.GetActiveSkills());

        // Enabling with explicit review succeeds.
        SkillOperationResult ok = svc.SetSkillEnabled("briefing-giornaliero", enabled: true, userReviewedContent: true);
        Assert.True(ok.IsSuccess);
        Assert.Single(svc.GetActiveSkills());

        // External edit invalidates review hash and auto-disables (fail-closed).
        string skillFile = Path.Combine(tmp.Sub("skills"), "briefing-giornaliero", "SKILL.md");
        File.AppendAllText(skillFile, "\n\nRiga aggiunta dall'esterno.\n");

        SkillLoadResult loadAfterEdit = svc.LoadEnabledSkillForAgent("briefing-giornaliero");
        Assert.False(loadAfterEdit.IsSuccess);
        Assert.Empty(svc.GetActiveSkills());
        Assert.Contains(audit.Entries, e => e.EventType == "skill_load" && e.Status == "BlockedModified");
    }

    [Fact]
    public void Skills_Import_CopiesOnlySkillMd_StartsDisabled_AndBlocksSecrets()
    {
        using var tmp = new TempDir();
        var svc = new SkillService(tmp.Sub("skills"), tmp.Sub("skills-state.json"));

        string external = tmp.Sub("ext-ok");
        Directory.CreateDirectory(external);
        File.WriteAllText(Path.Combine(external, "SKILL.md"), """
            ---
            name: "Report rapido"
            description: "Crea un report sintetico."
            when_to_use: "Quando l'utente chiede un report."
            ---

            1. Raccogli i dati.
            2. Riassumi.
            """);
        File.WriteAllText(Path.Combine(external, "evil.ps1"), "Write-Host 'nope'");

        SkillPreview preview = svc.PreviewExternalFolder(external);
        Assert.True(preview.IsValid);
        Assert.False(preview.HasSecret);
        Assert.Equal("ext-ok", preview.Slug);

        SkillOperationResult imported = svc.ImportFromFolder(external);
        Assert.True(imported.IsSuccess);
        Assert.False(imported.Entry!.IsEnabled);
        Assert.True(File.Exists(Path.Combine(tmp.Sub("skills"), "ext-ok", "SKILL.md")));
        Assert.False(File.Exists(Path.Combine(tmp.Sub("skills"), "ext-ok", "evil.ps1")));

        // Secret blocks import & create.
        string externalSecret = tmp.Sub("ext-secret");
        Directory.CreateDirectory(externalSecret);
        File.WriteAllText(Path.Combine(externalSecret, "SKILL.md"), """
            ---
            name: "Segreta"
            description: "Contiene chiave."
            ---

            Usa la chiave AIzaSyABCDEFGHIJKLMNOPQRSTUV123456.
            """);

        SkillPreview secPreview = svc.PreviewExternalFolder(externalSecret);
        Assert.True(secPreview.HasSecret);
        Assert.DoesNotContain("AIzaSyABCDEFGHIJKLMNOPQRSTUV123456", secPreview.RawContent);
        Assert.False(svc.ImportFromFolder(externalSecret).IsSuccess);

        SkillOperationResult createdSecret = svc.CreateFromTemplate(
            "Mia skill", "Desc", "Quando", "password = supersegreta123");
        Assert.False(createdSecret.IsSuccess);
    }

    [Fact]
    public async Task Skills_LoadOnDemandInAgentLoop_RejectsDisabledAndReturnsActive()
    {
        using var tmp = new TempDir();
        var skills = new SkillService(tmp.Sub("skills"), tmp.Sub("skills-state.json"));
        skills.EnsureBuiltInSkills();
        skills.SetSkillEnabled("dottore-sistema", enabled: true, userReviewedContent: true);

        string? firstRequestBody = null;
        int call = 0;
        using var http = new HttpClient(new StubHandler(async (req, _) =>
        {
            call++;
            string body = await req.Content!.ReadAsStringAsync();
            if (call == 1)
            {
                firstRequestBody = body;
                return GeminiToolCall("i1", "c1", "load_skill", """{"name":"dottore-sistema"}""");
            }

            if (call == 2)
            {
                Assert.Contains("pc_health_check", body);
                return GeminiToolCall("i2", "c2", "load_skill", """{"name":"briefing-giornaliero"}""");
            }

            Assert.Contains("non attiva", body);
            return GeminiOk("i3", "Skill caricata correttamente.");
        }));

        var registry = new ToolRegistry([
            new FakeTool("get_system_status", "Stato.", ToolRiskLevel.ReadOnly, () => new ToolExecutionResult(true, """{"ok":true}"""))
        ]);

        using var env = new TestEnv(tmp, http, registry, skillService: skills);
        ChatConversation conv = env.Chat.EnsureActiveConversation();
        ChatTurnResult turn = await env.Chat.SendMessageAsync(conv.Id, "Fai un controllo con la skill dottore sistema.");

        Assert.True(turn.ApiResult.IsSuccess);
        Assert.NotNull(firstRequestBody);
        Assert.Contains("dottore-sistema", firstRequestBody!);
        Assert.DoesNotContain("briefing-giornaliero", firstRequestBody!);
        Assert.DoesNotContain("pc_health_check", firstRequestBody!); // instructions are loaded on demand, not dumped upfront
    }

    // --- MCP CLIENT ---

    [Fact]
    public void McpClient_Defaults_Presets_AndCommandGuard_FailClosed()
    {
        using var tmp = new TempDir();
        var store = new McpClientConfigStore(tmp.Sub("mcp.json"));
        var ks = new KillSwitch();
        var svc = new McpClientService(store, ks);

        McpClientConfig cfg = svc.GetConfig();
        Assert.False(cfg.ClientEnabled);
        Assert.Empty(cfg.SafeAllowedCommands);
        Assert.Empty(cfg.SafeServers);

        // Playwright preset added disabled & unapproved, allowlist stays empty.
        McpClientConfig afterPreset = svc.AddPreset("playwright");
        McpServerConfig pw = Assert.Single(afterPreset.SafeServers);
        Assert.Equal("playwright", pw.Id);
        Assert.False(pw.IsEnabled);
        Assert.False(pw.UserApproved);
        Assert.Empty(afterPreset.SafeAllowedCommands);
        Assert.False(McpCommandGuard.Validate(pw, afterPreset.SafeAllowedCommands).IsValid);

        // Shells are always blocked even if allowlisted.
        foreach (string shell in new[] { "cmd.exe", "powershell.exe", "pwsh", "bash.exe", "sh" })
        {
            var srv = new McpServerConfig("s1", "Shell", shell, ["-c", "echo hi"], null, true, true);
            Assert.False(McpCommandGuard.Validate(srv, [shell]).IsValid);
        }

        // Non-allowlisted executable blocked; allowlisted accepted.
        var nodeSrv = new McpServerConfig("demo", "Demo", "node", ["server.js"], null, true, true);
        Assert.False(McpCommandGuard.Validate(nodeSrv, ["python"]).IsValid);
        Assert.True(McpCommandGuard.Validate(nodeSrv, ["node"]).IsValid);
    }

    [Fact]
    public async Task McpClient_MockTransport_Handshake_RiskClassification_PolicyAndKillSwitch()
    {
        using var tmp = new TempDir();
        var store = new McpClientConfigStore(tmp.Sub("mcp.json"));
        var ks = new KillSwitch();
        var audit = new RecordingAuditSink();

        store.Save(new McpClientConfig(
            ClientEnabled: true,
            AllowedCommands: ["mock-mcp"],
            Servers:
            [
                new McpServerConfig("demo", "Demo MCP", "mock-mcp", ["--stdio"], null, IsEnabled: true, UserApproved: true, DefaultRiskLevel: ToolRiskLevel.ReversibleWrite),
                new McpServerConfig("ro", "RO MCP", "mock-mcp", ["--ro"], null, IsEnabled: true, UserApproved: true, DefaultRiskLevel: ToolRiskLevel.ReadOnly)
            ]));

        var transports = new List<MockMcpTransport>();
        await using var mcp = new McpClientService(store, ks, auditSink: audit, transportFactory: _ =>
        {
            var t = new MockMcpTransport();
            transports.Add(t);
            return t;
        });

        McpConnectResult c1 = await mcp.ConnectServerAsync("demo");
        Assert.True(c1.IsSuccess);
        Assert.Equal(3, c1.ToolCount);

        McpConnectResult c2 = await mcp.ConnectServerAsync("ro");
        Assert.True(c2.IsSuccess);

        IReadOnlyList<ToolDefinition> defs = mcp.GetActiveToolDefinitions();
        // Default ReversibleWrite: even readOnlyHint stays ReversibleWrite; destructiveHint -> DestructiveOrAdmin.
        Assert.Equal(ToolRiskLevel.ReversibleWrite, defs.Single(d => d.Name == "mcp__demo__ping").RiskLevel);
        Assert.Equal(ToolRiskLevel.ReversibleWrite, defs.Single(d => d.Name == "mcp__demo__write_item").RiskLevel);
        Assert.Equal(ToolRiskLevel.DestructiveOrAdmin, defs.Single(d => d.Name == "mcp__demo__drop_item").RiskLevel);
        // Default ReadOnly: readOnlyHint -> ReadOnly, write stays ReversibleWrite.
        Assert.Equal(ToolRiskLevel.ReadOnly, defs.Single(d => d.Name == "mcp__ro__ping").RiskLevel);
        Assert.Equal(ToolRiskLevel.ReversibleWrite, defs.Single(d => d.Name == "mcp__ro__write_item").RiskLevel);
        // Category mapped to Mcp.
        Assert.Equal(ChatToolCategory.Mcp, ChatIntentRouter.GetToolCategory("mcp__demo__ping"));

        // Execute through ChatService + PolicyEngine (deny first, approve second).
        bool approve = false;
        int confirmations = 0;
        int call = 0;
        using var http = new HttpClient(new StubHandler(async (req, _) =>
        {
            call++;
            string body = await req.Content!.ReadAsStringAsync();
            if (call == 1)
            {
                return GeminiToolCall("i1", "c1", "mcp__demo__write_item", """{"value":"abc"}""");
            }

            if (call == 2)
            {
                Assert.Contains("rifiutata", body);
                approve = true;
                return GeminiToolCall("i2", "c2", "mcp__demo__write_item", """{"value":"abc"}""");
            }

            // Output secret redacted.
            Assert.Contains("echo:abc", body);
            Assert.DoesNotContain("AIzaSySECRET", body);
            return GeminiOk("i3", "Fatto con MCP.");
        }));

        using var env = new TestEnv(
            tmp,
            http,
            registry: new ToolRegistry([]),
            killSwitch: ks,
            confirmationHandler: new StubConfirmation(_ => { confirmations++; return approve; }),
            mcpClientService: mcp);

        ChatConversation conv = env.Chat.EnsureActiveConversation();
        ChatTurnResult turn = await env.Chat.SendMessageAsync(conv.Id, "Scrivi su MCP.");
        Assert.True(turn.ApiResult.IsSuccess);
        Assert.Equal(2, confirmations);

        // Audit is metadata-only (no payload/secret).
        Assert.DoesNotContain(audit.Entries, e => e.Summary.Contains("AIzaSy", StringComparison.Ordinal));
        Assert.Contains(audit.Entries, e => e.EventType == "mcp_call" && e.Status == "OK");

        // Kill switch disconnects & blocks.
        ks.Engage();
        await Task.Delay(50);
        Assert.Empty(mcp.GetActiveToolDefinitions());
        Assert.False((await mcp.ConnectServerAsync("demo")).IsSuccess);
    }

    // --- SUBAGENTS ---

    [Fact]
    public async Task Subagents_RespectConcurrencyCap_BlockNesting_SupportSingleStop_AndUndoFileEdits()
    {
        using var tmp = new TempDir();
        string targetFile = tmp.Sub("sub-edited.txt");
        File.WriteAllText(targetFile, "ORIGINALE");

        int currentConcurrent = 0;
        int maxConcurrent = 0;
        var cancelStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        string? cancellableSubId = null;

        ChatService? chatRef = null;
        int subCallCounter = 0;

        using var http = new HttpClient(new StubHandler(async (req, ct) =>
        {
            string body = await req.Content!.ReadAsStringAsync(ct);

            // Main agent turn 1: launch 3 subagents (cap = 2).
            if (body.Contains("Lancia i subagenti di test", StringComparison.Ordinal) && !body.Contains("Sotto-compito:", StringComparison.Ordinal))
            {
                string escapedPath = targetFile.Replace("\\", "\\\\");
                string tasksJson = $$"""
                    {
                      "tasks": [
                        { "title": "Task A (modifica)", "instruction": "MODIFICA {{escapedPath}}" },
                        { "title": "Task B (lento)", "instruction": "LENTO" },
                        { "title": "Task C (annidato)", "instruction": "ANNIDATO" }
                      ]
                    }
                    """;
                return GeminiToolCall("main-1", "mc-1", "run_subagents", tasksJson);
            }

            // Main agent turn 2: receives subagents results.
            if (body.Contains("mc-1", StringComparison.Ordinal))
            {
                Assert.Contains("Task A (modifica)", body);
                Assert.Contains("Cancelled", body);
                return GeminiOk("main-2", "Tutti i risultati verificati.");
            }

            // Subagent A: calls write_note then finishes.
            if (body.Contains("MODIFICA", StringComparison.Ordinal))
            {
                return GeminiToolCall("sa-1", "sca-1", "write_note", JsonSerializer.Serialize(new { file_path = targetFile, text = "MODIFICATO_DA_SUB" }));
            }

            if (body.Contains("sca-1", StringComparison.Ordinal))
            {
                return GeminiOk("sa-2", "File aggiornato.");
            }

            // Subagent B: calls slow_tool and gets cancelled individually.
            if (body.Contains("LENTO", StringComparison.Ordinal))
            {
                return GeminiToolCall("sb-1", "scb-1", "slow_tool", "{}");
            }

            // Subagent C: tries to spawn nested subagent (must fail-closed) then runs fast_tool.
            if (body.Contains("ANNIDATO", StringComparison.Ordinal))
            {
                return GeminiToolCall("sc-1", "scc-1", "run_subagents", """{"tasks":[{"title":"Nested","instruction":"No"}]}""");
            }

            if (body.Contains("scc-1", StringComparison.Ordinal))
            {
                Assert.Contains("non consentito", body);
                return GeminiOk("sc-2", "Annidamento bloccato correttamente.");
            }

            int n = Interlocked.Increment(ref subCallCounter);
            return GeminiOk($"other-{n}", "OK");
        }));

        var slowTool = new AsyncFakeTool("slow_tool", "Lento.", ToolRiskLevel.ReadOnly, async (_, ct) =>
        {
            int now = Interlocked.Increment(ref currentConcurrent);
            UpdateMax(ref maxConcurrent, now);
            try
            {
                cancelStarted.TrySetResult();
                await Task.Delay(TimeSpan.FromSeconds(10), ct);
                return new ToolExecutionResult(true, """{"ok":true}""");
            }
            finally
            {
                Interlocked.Decrement(ref currentConcurrent);
            }
        });

        var writeTool = new TrackedFileWriteTool(
            onEnter: () =>
            {
                int now = Interlocked.Increment(ref currentConcurrent);
                UpdateMax(ref maxConcurrent, now);
            },
            onExit: () => Interlocked.Decrement(ref currentConcurrent));

        using var env = new TestEnv(
            tmp,
            http,
            new ToolRegistry([slowTool, writeTool]),
            confirmationHandler: new StubConfirmation(_ => true));
        chatRef = env.Chat;

        env.Chat.SetAgentSettings(AgentSettings.Default with
        {
            AutoPlanForComplex = false,
            SubagentsEnabled = true,
            MaxParallelSubagents = 2,
            SubagentMaxSteps = 4,
            SubagentTimeoutSeconds = 30
        });

        env.Chat.AgentProgressChanged += (_, snap) =>
        {
            SubagentCardRecord? slowCard = snap.Subagents?.FirstOrDefault(s => s.Title.Contains("Task B", StringComparison.Ordinal) && s.Status == SubagentStatus.Running);
            if (slowCard is not null && cancellableSubId is null)
            {
                cancellableSubId = slowCard.SubagentId;
            }
        };

        ChatConversation conv = env.Chat.EnsureActiveConversation();
        Task<ChatTurnResult> runTask = env.Chat.SendMessageAsync(conv.Id, "Lancia i subagenti di test.");

        await cancelStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        // Wait briefly for snapshot event to capture Task B's SubagentId.
        for (int i = 0; i < 40 && cancellableSubId is null; i++) await Task.Delay(25);
        Assert.NotNull(cancellableSubId);
        Assert.True(chatRef.CancelSubagent(cancellableSubId!));

        ChatTurnResult turn = await runTask.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(turn.ApiResult.IsSuccess);
        Assert.True(maxConcurrent <= 2, $"Expected maxConcurrent <= 2, got {maxConcurrent}");
        Assert.NotNull(turn.AgentRun);
        Assert.NotNull(turn.AgentRun!.Subagents);
        Assert.Equal(3, turn.AgentRun.Subagents!.Count);
        Assert.Equal(SubagentStatus.Completed, turn.AgentRun.Subagents.Single(s => s.Title.Contains("Task A")).Status);
        Assert.Equal(SubagentStatus.Cancelled, turn.AgentRun.Subagents.Single(s => s.Title.Contains("Task B")).Status);
        Assert.Equal(SubagentStatus.Completed, turn.AgentRun.Subagents.Single(s => s.Title.Contains("Task C")).Status);

        // File was modified by Subagent A and is undoable via parent run!
        Assert.Equal("MODIFICATO_DA_SUB", File.ReadAllText(targetFile));
        Assert.True(turn.AgentRun.CanUndo);
        AgentUndoResult undo = await env.Chat.UndoLatestAgentActionAsync(turn.AgentRun.UndoGroupId);
        Assert.True(undo.IsSuccess);
        Assert.Equal("ORIGINALE", File.ReadAllText(targetFile));
    }

    // --- HELPERS ---

    private static void UpdateMax(ref int target, int candidate)
    {
        int current;
        while (candidate > (current = Volatile.Read(ref target)))
        {
            Interlocked.CompareExchange(ref target, candidate, current);
        }
    }

    private sealed class TempDir : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "grail-t35-" + Guid.NewGuid().ToString("N")[..8]);
        public TempDir() => Directory.CreateDirectory(Root);
        public string Sub(string name) => Path.Combine(Root, name);
        public void Dispose() { try { if (Directory.Exists(Root)) Directory.Delete(Root, true); } catch { } }
    }

    private sealed class RecordingAuditSink : IAgentAuditSink
    {
        public ConcurrentQueue<(string RunId, string EventType, string Status, int Steps, long Ms, string Summary)> Entries { get; } = new();
        public void RecordAgentAudit(string runId, string eventType, string status, int stepCount, long durationMs, string summary) =>
            Entries.Enqueue((runId, eventType, status, stepCount, durationMs, summary));
    }

    private sealed class TestEnv : IDisposable
    {
        public SqliteChatStore Store { get; }
        public ChatService Chat { get; }

        public TestEnv(
            TempDir tmp,
            HttpClient http,
            ToolRegistry registry,
            KillSwitch? killSwitch = null,
            IActionConfirmationHandler? confirmationHandler = null,
            SkillService? skillService = null,
            McpClientService? mcpClientService = null)
        {
            string sub = tmp.Sub("env-" + Guid.NewGuid().ToString("N")[..6]);
            Directory.CreateDirectory(sub);
            var keyStore = new GeminiApiKeyStore(new DpapiByteProtector(), dpapiFilePath: Path.Combine(sub, "g.dpapi"));
            keyStore.SaveToDpapi("AIzaSyTESTKEY0000000000000000000000");

            Store = new SqliteChatStore(Path.Combine(sub, "chat.db"));
            KillSwitch ks = killSwitch ?? new KillSwitch();
            var policy = new PolicyEngine(ks, confirmationHandler);
            var undo = new AgentUndoService(ks, null, Path.Combine(sub, "undo"), Store);
            var agentConfig = new AgentConfigStore(Path.Combine(sub, "agent.json"));

            Chat = new ChatService(
                keyStore,
                new GeminiClient(http),
                Store,
                registry,
                policyEngine: policy,
                agentConfigStore: agentConfig,
                undoService: undo,
                skillService: skillService,
                mcpClientService: mcpClientService);
        }

        public void Dispose() { }
    }

    private sealed class MockMcpTransport : IMcpClientTransport
    {
        private readonly Channel<string> _incoming = Channel.CreateUnbounded<string>();
        private bool _connected;
        public bool IsConnected => _connected;

        public Task StartAsync(CancellationToken cancellationToken = default)
        {
            _connected = true;
            return Task.CompletedTask;
        }

        public Task SendLineAsync(string jsonLine, CancellationToken cancellationToken = default)
        {
            using JsonDocument doc = JsonDocument.Parse(jsonLine);
            JsonElement root = doc.RootElement;
            string method = root.GetProperty("method").GetString()!;
            if (!root.TryGetProperty("id", out JsonElement idEl))
            {
                return Task.CompletedTask; // notification
            }

            int id = idEl.GetInt32();
            object response = method switch
            {
                "initialize" => new
                {
                    jsonrpc = "2.0",
                    id,
                    result = new { protocolVersion = "2025-03-26", serverInfo = new { name = "mock", version = "1.0" }, capabilities = new { } }
                },
                "tools/list" => new
                {
                    jsonrpc = "2.0",
                    id,
                    result = new
                    {
                        tools = new object[]
                        {
                            new { name = "ping", description = "Ping.", annotations = new { readOnlyHint = true }, inputSchema = new { type = "object", properties = new { } } },
                            new { name = "write_item", description = "Scrive.", inputSchema = new { type = "object", properties = new { value = new { type = "string" } } } },
                            new { name = "drop_item", description = "Elimina.", annotations = new { destructiveHint = true }, inputSchema = new { type = "object", properties = new { } } }
                        }
                    }
                },
                "tools/call" => new
                {
                    jsonrpc = "2.0",
                    id,
                    result = new
                    {
                        content = new[]
                        {
                            new
                            {
                                type = "text",
                                text = "echo:" + (root.GetProperty("params").GetProperty("arguments").TryGetProperty("value", out JsonElement v) ? v.GetString() : "ok") + " AIzaSySECRET1234567890123456789012345"
                            }
                        }
                    }
                },
                _ => new { jsonrpc = "2.0", id, error = new { code = -32601, message = "Method not found" } }
            };

            _incoming.Writer.TryWrite(JsonSerializer.Serialize(response));
            return Task.CompletedTask;
        }

        public async Task<string?> ReadLineAsync(CancellationToken cancellationToken = default)
        {
            while (await _incoming.Reader.WaitToReadAsync(cancellationToken).ConfigureAwait(false))
            {
                if (_incoming.Reader.TryRead(out string? line))
                {
                    return line;
                }
            }

            return null;
        }

        public ValueTask DisposeAsync()
        {
            _connected = false;
            _incoming.Writer.TryComplete();
            return ValueTask.CompletedTask;
        }
    }

    private static HttpResponseMessage GeminiOk(string id, string text) =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent(JsonSerializer.Serialize(new { id, outputs = new[] { new { type = "text", text } } }), Encoding.UTF8, "application/json")
        };

    private static HttpResponseMessage GeminiToolCall(string id, string callId, string name, string argsJson)
    {
        using JsonDocument argsDoc = JsonDocument.Parse(argsJson);
        string json = JsonSerializer.Serialize(new
        {
            id,
            outputs = new object[] { new { type = "function_call", id = callId, name, arguments = argsDoc.RootElement } }
        });
        return new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
    }

    private sealed class StubHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            handler(request, cancellationToken);
    }

    private sealed class StubConfirmation(Func<ToolConfirmationRequest, bool> handler) : IActionConfirmationHandler
    {
        public Task<bool> ConfirmAsync(ToolConfirmationRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(handler(request));
    }

    private sealed class FakeTool(string name, string desc, ToolRiskLevel risk, Func<ToolExecutionResult> exec) : IAgentTool
    {
        public ToolDefinition Definition { get; } = new(name, desc, risk, Parse("""{"type":"object","properties":{}}"""));
        public Task<ToolExecutionResult> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken = default) => Task.FromResult(exec());
        private static JsonElement Parse(string s) { using var d = JsonDocument.Parse(s); return d.RootElement.Clone(); }
    }

    private sealed class AsyncFakeTool(string name, string desc, ToolRiskLevel risk, Func<JsonElement, CancellationToken, Task<ToolExecutionResult>> exec) : IAgentTool
    {
        public ToolDefinition Definition { get; } = new(name, desc, risk, Parse("""{"type":"object","properties":{}}"""));
        public Task<ToolExecutionResult> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken = default) => exec(arguments, cancellationToken);
        private static JsonElement Parse(string s) { using var d = JsonDocument.Parse(s); return d.RootElement.Clone(); }
    }

    private sealed class TrackedFileWriteTool(Action onEnter, Action onExit) : IAgentTool, IFileModifyingTool
    {
        public ToolDefinition Definition { get; } = new(
            "write_note",
            "Scrive file.",
            ToolRiskLevel.ReversibleWrite,
            Parse("""{"type":"object","properties":{"file_path":{"type":"string"},"text":{"type":"string"}},"required":["file_path","text"]}"""));

        public string? GetTargetFilePath(JsonElement arguments) =>
            arguments.TryGetProperty("file_path", out JsonElement el) ? el.GetString() : null;

        public async Task<ToolExecutionResult> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken = default)
        {
            onEnter();
            try
            {
                await Task.Delay(80, cancellationToken);
                File.WriteAllText(arguments.GetProperty("file_path").GetString()!, arguments.GetProperty("text").GetString()!);
                return new ToolExecutionResult(true, """{"ok":true}""");
            }
            finally
            {
                onExit();
            }
        }

        private static JsonElement Parse(string s) { using var d = JsonDocument.Parse(s); return d.RootElement.Clone(); }
    }
}

