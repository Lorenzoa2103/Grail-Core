using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Grail.Backend.Models;
using Grail.Backend.Security;
using Grail.Core.AgentLink;
using Grail.Core.Config;
using Grail.Core.Policy;
using Grail.Core.Storage;
using Grail.Core.Tools;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;

namespace Grail.Tests;

public sealed class RemoteMuseTests
{
    private const string TestClientKey = "test-remote-client-key-0043-not-a-secret";
    private const string TestAgentLinkKey = "test-remote-agentlink-key-0043-not-a-secret";

    [Fact]
    public async Task EndToEnd_LongPolling_WakesUpInstantly_ExecutesSafeTool_AndReportsToDashboardAndWhatsApp()
    {
        using var harness = CreateBackendHarness();
        using var httpClient = harness.CreateClient();
        using var tempDir = new TempTestDirectory();

        var chatStore = new SqliteChatStore(Path.Combine(tempDir.Path, "grail.db"));
        var killSwitch = new KillSwitch();
        var policyEngine = new PolicyEngine(killSwitch);
        var safeTool = new StubTool("get_system_status", ToolRiskLevel.ReadOnly, _ => "CPU 12%, RAM 6.2/16 GB liberi");
        var registry = new ToolRegistry([safeTool]);
        var executor = new RemoteCommandExecutor(registry, policyEngine, chatStore);

        var configStore = new AgentLinkConfigStore(new PassthroughProtector(), tempDir.Path, _ => null);
        configStore.SaveSettings(new AgentLinkSettings(true, httpClient.BaseAddress!.ToString(), "primary-pc", 60, true));
        configStore.SaveApiKey(TestClientKey);

        var transport = new HttpAgentLinkTransport(httpClient);
        await using var bridge = new AgentLinkBridgeService(
            configStore,
            transport,
            policyEngine,
            chatStore,
            remoteCommandExecutor: executor,
            longPollWaitSeconds: 10);

        // Start PC long poll waiting up to 10s
        var sw = Stopwatch.StartNew();
        Task<AgentLinkLongPollResult> pollTask = bridge.RunLongPollOnceAsync(waitSeconds: 10, triggerSource: "test");

        // Wait briefly so poller is registered, then Adolf enqueues a command
        await Task.Delay(80);
        using (var enqueueReq = new HttpRequestMessage(HttpMethod.Post, "/agentlink/commands"))
        {
            enqueueReq.Headers.Add(ApiKeyAuthenticator.ApiKeyHeaderName, TestAgentLinkKey);
            enqueueReq.Content = JsonContent.Create(new
            {
                device_id = "primary-pc",
                tool_name = "get_system_status",
                arguments = new { },
                ttl_seconds = 120,
                whatsapp_confirmed = false
            });
            HttpResponseMessage enqueueRes = await httpClient.SendAsync(enqueueReq);
            Assert.Equal(HttpStatusCode.Created, enqueueRes.StatusCode);

            RemoteCommandRecordDto? enqueued = await enqueueRes.Content.ReadFromJsonAsync<RemoteCommandRecordDto>();
            Assert.NotNull(enqueued);

            // Long poll should wake up almost immediately (well below 10s timeout)
            AgentLinkLongPollResult pollResult = await pollTask;
            sw.Stop();
            Assert.True(pollResult.IsSuccess);
            Assert.Single(pollResult.Commands);
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5), $"Long poll took too long: {sw.Elapsed}");
            Assert.Equal(1, safeTool.ExecutionCount);

            // Adolf checks command result (WhatsApp brief + Dashboard detail)
            using var getCmdReq = new HttpRequestMessage(HttpMethod.Get, $"/agentlink/commands/{enqueued.Id}");
            getCmdReq.Headers.Add(ApiKeyAuthenticator.ApiKeyHeaderName, TestAgentLinkKey);
            HttpResponseMessage getCmdRes = await httpClient.SendAsync(getCmdReq);
            Assert.Equal(HttpStatusCode.OK, getCmdRes.StatusCode);
            RemoteCommandRecordDto? completed = await getCmdRes.Content.ReadFromJsonAsync<RemoteCommandRecordDto>();
            Assert.NotNull(completed);
            Assert.Equal("completed", completed.Status);
            Assert.Equal("SafeNoConfirmation", completed.ConfirmationTier);
            Assert.Contains("CPU 12%", completed.WhatsAppSummary);
            Assert.Contains("RAM 6.2/16 GB", completed.DashboardDetail);

            // Dashboard checks /api/remote/status
            using var statusReq = new HttpRequestMessage(HttpMethod.Get, "/api/remote/status?deviceId=primary-pc");
            statusReq.Headers.Add(ApiKeyAuthenticator.ApiKeyHeaderName, TestClientKey);
            HttpResponseMessage statusRes = await httpClient.SendAsync(statusReq);
            Assert.Equal(HttpStatusCode.OK, statusRes.StatusCode);
            RemoteChannelStatusDto? statusDto = await statusRes.Content.ReadFromJsonAsync<RemoteChannelStatusDto>();
            Assert.NotNull(statusDto);
            Assert.True(statusDto.Connected);
            Assert.Contains(statusDto.RecentCommands, c => c.Id == enqueued.Id && c.Status == "completed");
        }
    }

    [Fact]
    public async Task LongPolling_PreservesLegacyRemoteSuspendAndLockReplies()
    {
        using var harness = CreateBackendHarness();
        using var httpClient = harness.CreateClient();
        using var tempDir = new TempTestDirectory();

        var chatStore = new SqliteChatStore(Path.Combine(tempDir.Path, "grail.db"));
        var policyEngine = new PolicyEngine(new KillSwitch());
        var configStore = new AgentLinkConfigStore(new PassthroughProtector(), tempDir.Path, _ => null);
        configStore.SaveSettings(new AgentLinkSettings(true, httpClient.BaseAddress!.ToString(), "primary-pc", 60, true));
        configStore.SaveApiKey(TestClientKey);

        string? dispatchedInstruction = null;
        await using var bridge = new AgentLinkBridgeService(
            configStore,
            new HttpAgentLinkTransport(httpClient),
            policyEngine,
            chatStore,
            remoteSuspendHandler: (reply, _) =>
            {
                dispatchedInstruction = reply.Instruction;
                return Task.FromResult(true);
            },
            longPollWaitSeconds: 10);

        Task<AgentLinkLongPollResult> pollTask = bridge.RunLongPollOnceAsync(waitSeconds: 10, triggerSource: "test");
        await Task.Delay(60);

        using var replyReq = new HttpRequestMessage(HttpMethod.Post, "/agentlink/replies");
        replyReq.Headers.Add(ApiKeyAuthenticator.ApiKeyHeaderName, TestAgentLinkKey);
        replyReq.Content = JsonContent.Create(new AgentLinkReplyRequest(
            InReplyToId: null,
            TargetDeviceId: "primary-pc",
            Kind: "guidance",
            Title: "Blocca schermo",
            Instruction: "suspend_pc:lock",
            RequiresLocalConfirmation: false,
            ExpiresUtc: DateTimeOffset.UtcNow.AddMinutes(5)));
        HttpResponseMessage replyRes = await httpClient.SendAsync(replyReq);
        Assert.Equal(HttpStatusCode.Created, replyRes.StatusCode);

        AgentLinkLongPollResult pollResult = await pollTask;
        Assert.True(pollResult.IsSuccess);
        Assert.Equal("suspend_pc:lock", dispatchedInstruction);
    }

    [Fact]
    public async Task Executor_RejectsInvalidSignature_WrongDevice_Expired_AndReplayAcrossRestarts()
    {
        using var tempDir = new TempTestDirectory();
        string dbPath = Path.Combine(tempDir.Path, "grail.db");
        var chatStore = new SqliteChatStore(dbPath);
        var policyEngine = new PolicyEngine(new KillSwitch());
        var safeTool = new StubTool("get_system_status", ToolRiskLevel.ReadOnly, _ => "OK");
        var registry = new ToolRegistry([safeTool]);
        var now = new DateTimeOffset(2026, 12, 17, 17, 0, 0, TimeSpan.Zero);
        var fakeTime = new FixedTimeProvider(now);
        byte[] signingKey = RemoteCommandSigner.DeriveSigningKey(TestClientKey);

        var executor = new RemoteCommandExecutor(registry, policyEngine, chatStore, timeProvider: fakeTime);

        // 1. Tampered signature -> denied
        RemoteCommandEnvelope validCmd = CreateSignedCommand(signingKey, "cmd-1", "primary-pc", "get_system_status", "{}", false, now, now.AddMinutes(2));
        RemoteCommandEnvelope tampered = validCmd with { ArgumentsJson = "{\"tampered\":true}" };
        (RemoteCommandResultPayload tamperRes, _) = await executor.ExecuteAsync(tampered, "primary-pc", signingKey);
        Assert.Equal("denied", tamperRes.Status);
        Assert.Equal("InvalidSignature", tamperRes.ErrorCode);
        Assert.Equal(0, safeTool.ExecutionCount);

        // 2. Wrong device_id -> denied
        RemoteCommandEnvelope otherPc = CreateSignedCommand(signingKey, "cmd-2", "other-pc", "get_system_status", "{}", false, now, now.AddMinutes(2));
        (RemoteCommandResultPayload devRes, _) = await executor.ExecuteAsync(otherPc, "primary-pc", signingKey);
        Assert.Equal("denied", devRes.Status);
        Assert.Equal("DeviceMismatch", devRes.ErrorCode);

        // 3. Expired -> denied
        RemoteCommandEnvelope expired = CreateSignedCommand(signingKey, "cmd-3", "primary-pc", "get_system_status", "{}", false, now.AddMinutes(-5), now.AddMinutes(-1));
        (RemoteCommandResultPayload expRes, _) = await executor.ExecuteAsync(expired, "primary-pc", signingKey);
        Assert.Equal("denied", expRes.Status);
        Assert.Equal("CommandExpired", expRes.ErrorCode);

        // 4. First valid execution succeeds
        (RemoteCommandResultPayload okRes, _) = await executor.ExecuteAsync(validCmd, "primary-pc", signingKey);
        Assert.Equal("completed", okRes.Status);
        Assert.Equal(1, safeTool.ExecutionCount);

        // 5. Replay in same instance -> denied
        (RemoteCommandResultPayload replay1, _) = await executor.ExecuteAsync(validCmd, "primary-pc", signingKey);
        Assert.Equal("denied", replay1.Status);
        Assert.Equal("ReplayDetected", replay1.ErrorCode);
        Assert.Equal(1, safeTool.ExecutionCount);

        // 6. Replay after app restart (new RemoteCommandExecutor, same SQLite DB) -> still denied!
        var restartedExecutor = new RemoteCommandExecutor(registry, policyEngine, new SqliteChatStore(dbPath), timeProvider: fakeTime);
        (RemoteCommandResultPayload replay2, _) = await restartedExecutor.ExecuteAsync(validCmd, "primary-pc", signingKey);
        Assert.Equal("denied", replay2.Status);
        Assert.Equal("ReplayDetected", replay2.ErrorCode);
        Assert.Equal(1, safeTool.ExecutionCount);
    }

    [Fact]
    public async Task ConfirmationTiers_EnforceSafe_RiskyWhatsApp_AndIrreversibleLocalOnly()
    {
        using var tempDir = new TempTestDirectory();
        var chatStore = new SqliteChatStore(Path.Combine(tempDir.Path, "grail.db"));
        var killSwitch = new KillSwitch();
        int localPromptCount = 0;
        bool localApprove = false;
        var localHandler = new DelegateConfirmationHandler((_, _) =>
        {
            localPromptCount++;
            return Task.FromResult(localApprove);
        });
        var policyEngine = new PolicyEngine(killSwitch, localHandler);

        var safeTool = new StubTool("os_media_status", ToolRiskLevel.ReadOnly, _ => "Playing Song A");
        var conditionalSafeTool = new StubConditionalTool("os_media_control", requiresConfirm: false, "Prossima canzone");
        var riskyTool = new StubTool("start_app", ToolRiskLevel.ReversibleWrite, _ => "Notepad avviato");
        var irreversibleTool = new StubTool("delete_file", ToolRiskLevel.DestructiveOrAdmin, _ => "File eliminato");

        var registry = new ToolRegistry([safeTool, conditionalSafeTool, riskyTool, irreversibleTool]);
        var now = DateTimeOffset.UtcNow;
        byte[] signingKey = RemoteCommandSigner.DeriveSigningKey(TestClientKey);
        var executor = new RemoteCommandExecutor(registry, policyEngine, chatStore);

        // 1. Safe ReadOnly + Safe Conditional execute with zero confirmation
        (RemoteCommandResultPayload r1, _) = await executor.ExecuteAsync(
            CreateSignedCommand(signingKey, "c-safe-1", "primary-pc", "os_media_status", "{}", false, now, now.AddMinutes(2)),
            "primary-pc", signingKey);
        Assert.Equal("completed", r1.Status);
        Assert.Equal("SafeNoConfirmation", r1.ConfirmationTier);
        Assert.Equal(0, localPromptCount);

        (RemoteCommandResultPayload r2, _) = await executor.ExecuteAsync(
            CreateSignedCommand(signingKey, "c-safe-2", "primary-pc", "os_media_control", "{\"action\":\"next\"}", false, now, now.AddMinutes(2)),
            "primary-pc", signingKey);
        Assert.Equal("completed", r2.Status);
        Assert.Equal("SafeNoConfirmation", r2.ConfirmationTier);
        Assert.Equal(0, localPromptCount);

        // 2. Risky tool WITHOUT WhatsApp confirmation -> awaiting_whatsapp_confirmation, never executed
        (RemoteCommandResultPayload r3, _) = await executor.ExecuteAsync(
            CreateSignedCommand(signingKey, "c-risky-1", "primary-pc", "start_app", "{\"app\":\"notepad\"}", whatsAppConfirmed: false, now, now.AddMinutes(2)),
            "primary-pc", signingKey);
        Assert.Equal("awaiting_whatsapp_confirmation", r3.Status);
        Assert.Equal("RiskyWhatsAppConfirmation", r3.ConfirmationTier);
        Assert.Equal(0, riskyTool.ExecutionCount);
        Assert.Equal(0, localPromptCount);

        // 3. Risky tool WITH WhatsApp confirmation -> executes without local PC prompt
        (RemoteCommandResultPayload r4, _) = await executor.ExecuteAsync(
            CreateSignedCommand(signingKey, "c-risky-2", "primary-pc", "start_app", "{\"app\":\"notepad\"}", whatsAppConfirmed: true, now, now.AddMinutes(2)),
            "primary-pc", signingKey);
        Assert.Equal("completed", r4.Status);
        Assert.Equal("RiskyWhatsAppConfirmation", r4.ConfirmationTier);
        Assert.Equal(1, riskyTool.ExecutionCount);
        Assert.Equal(0, localPromptCount);

        // 4. Irreversible tool EVEN WITH whatsapp_confirmed=true -> MUST ask local PC confirmation!
        localApprove = false;
        (RemoteCommandResultPayload r5, _) = await executor.ExecuteAsync(
            CreateSignedCommand(signingKey, "c-irrev-1", "primary-pc", "delete_file", "{\"path\":\"doc.txt\"}", whatsAppConfirmed: true, now, now.AddMinutes(2)),
            "primary-pc", signingKey);
        Assert.Equal("denied", r5.Status);
        Assert.Equal("IrreversibleLocalOnlyConfirmation", r5.ConfirmationTier);
        Assert.Equal(1, localPromptCount);
        Assert.Equal(0, irreversibleTool.ExecutionCount);

        // 5. Irreversible tool when local user approves on PC -> executes
        localApprove = true;
        (RemoteCommandResultPayload r6, _) = await executor.ExecuteAsync(
            CreateSignedCommand(signingKey, "c-irrev-2", "primary-pc", "delete_file", "{\"path\":\"doc.txt\"}", whatsAppConfirmed: true, now, now.AddMinutes(2)),
            "primary-pc", signingKey);
        Assert.Equal("completed", r6.Status);
        Assert.Equal("IrreversibleLocalOnlyConfirmation", r6.ConfirmationTier);
        Assert.Equal(2, localPromptCount);
        Assert.Equal(1, irreversibleTool.ExecutionCount);
    }

    [Fact]
    public async Task KillSwitch_BlocksAllRemoteCommandsImmediately_AndRedactsSecretsInResults()
    {
        var killSwitch = new KillSwitch();
        var policyEngine = new PolicyEngine(killSwitch);
        const string fakeSecret = "AIzaSyD-TEST-SECRET-KEY-123456789012345";
        var leakyTool = new StubTool("get_system_status", ToolRiskLevel.ReadOnly, _ => $"Status ok token={fakeSecret}");
        var registry = new ToolRegistry([leakyTool]);
        var now = DateTimeOffset.UtcNow;
        byte[] signingKey = RemoteCommandSigner.DeriveSigningKey(TestClientKey);
        var executor = new RemoteCommandExecutor(registry, policyEngine, activeSecretsProvider: () => [fakeSecret]);

        // 1. Secret leaked by tool is redacted before leaving PC
        (RemoteCommandResultPayload cleanRes, _) = await executor.ExecuteAsync(
            CreateSignedCommand(signingKey, "c-sec-1", "primary-pc", "get_system_status", "{}", false, now, now.AddMinutes(2)),
            "primary-pc", signingKey);
        Assert.Equal("completed", cleanRes.Status);
        Assert.DoesNotContain(fakeSecret, cleanRes.WhatsAppSummary, StringComparison.Ordinal);
        Assert.DoesNotContain(fakeSecret, cleanRes.DashboardDetail, StringComparison.Ordinal);

        // 2. Engage kill switch -> blocks even safe ReadOnly command immediately
        killSwitch.Engage();
        (RemoteCommandResultPayload ksRes, _) = await executor.ExecuteAsync(
            CreateSignedCommand(signingKey, "c-ks-1", "primary-pc", "get_system_status", "{}", false, now, now.AddMinutes(2)),
            "primary-pc", signingKey);
        Assert.Equal("denied", ksRes.Status);
        Assert.Equal("KillSwitchActive", ksRes.ErrorCode);
        Assert.Equal(1, leakyTool.ExecutionCount);
    }

    [Fact]
    public async Task Backend_EnforcesRoleSeparation_RejectsSecrets_AndImmediateKeyRevocationStopsChannel()
    {
        using var harness = CreateBackendHarness();
        using var httpClient = harness.CreateClient();

        // Client role cannot enqueue remote commands (403)
        using (var wrongRole = new HttpRequestMessage(HttpMethod.Post, "/agentlink/commands"))
        {
            wrongRole.Headers.Add(ApiKeyAuthenticator.ApiKeyHeaderName, TestClientKey);
            wrongRole.Content = JsonContent.Create(new { device_id = "primary-pc", tool_name = "get_system_status" });
            HttpResponseMessage res = await httpClient.SendAsync(wrongRole);
            Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
        }

        // AgentLink role cannot long-poll (403)
        using (var wrongRole2 = new HttpRequestMessage(HttpMethod.Get, "/agentlink/commands/poll?deviceId=primary-pc&waitSeconds=0"))
        {
            wrongRole2.Headers.Add(ApiKeyAuthenticator.ApiKeyHeaderName, TestAgentLinkKey);
            HttpResponseMessage res = await httpClient.SendAsync(wrongRole2);
            Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
        }

        // Secrets in command arguments rejected (400)
        using (var secretCmd = new HttpRequestMessage(HttpMethod.Post, "/agentlink/commands"))
        {
            secretCmd.Headers.Add(ApiKeyAuthenticator.ApiKeyHeaderName, TestAgentLinkKey);
            secretCmd.Content = JsonContent.Create(new
            {
                device_id = "primary-pc",
                tool_name = "write_file",
                arguments = new { content = "AIzaSyD-TEST-SECRET-KEY-123456789012345" }
            });
            HttpResponseMessage res = await httpClient.SendAsync(secretCmd);
            Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        }

        // Revoke client key -> long poll immediately returns 401 Revoked
        using (var revokeReq = new HttpRequestMessage(HttpMethod.Post, "/api/auth/revoke"))
        {
            revokeReq.Headers.Add(ApiKeyAuthenticator.ApiKeyHeaderName, TestClientKey);
            revokeReq.Content = JsonContent.Create(new RevokeApiKeyRequest("client-default", "remote_compromise_test"));
            HttpResponseMessage revokeRes = await httpClient.SendAsync(revokeReq);
            Assert.Equal(HttpStatusCode.OK, revokeRes.StatusCode);
        }

        using var pollAfterRevoke = new HttpRequestMessage(HttpMethod.Get, "/agentlink/commands/poll?deviceId=primary-pc&waitSeconds=0");
        pollAfterRevoke.Headers.Add(ApiKeyAuthenticator.ApiKeyHeaderName, TestClientKey);
        HttpResponseMessage pollRes = await httpClient.SendAsync(pollAfterRevoke);
        Assert.Equal(HttpStatusCode.Unauthorized, pollRes.StatusCode);
    }

    [Fact]
    public async Task AutoPollingLoop_ReconnectsWithBackoff_AndStopsOnRevokedKey()
    {
        using var tempDir = new TempTestDirectory();
        var configStore = new AgentLinkConfigStore(new PassthroughProtector(), tempDir.Path, _ => null);
        configStore.SaveSettings(new AgentLinkSettings(true, "https://backend.example.test", "primary-pc", 60, true));
        configStore.SaveApiKey(TestClientKey);

        var states = new List<RemoteChannelState>();
        var transport = new FlakyLongPollTransport();
        var policyEngine = new PolicyEngine(new KillSwitch());
        await using var bridge = new AgentLinkBridgeService(
            configStore,
            transport,
            policyEngine,
            retryDelayOverride: _ => TimeSpan.FromMilliseconds(10));

        var connectedTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var revokedTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        bridge.ChannelStatusChanged += (_, s) =>
        {
            states.Add(s.State);
            if (s.State == RemoteChannelState.Connected)
            {
                connectedTcs.TrySetResult(true);
            }
            else if (s.State == RemoteChannelState.Revoked)
            {
                revokedTcs.TrySetResult(true);
            }
        };

        bridge.StartAutoPolling();

        // Transient error -> Reconnecting -> Connected -> then Revoked stops loop
        Assert.True(await connectedTcs.Task.WaitAsync(TimeSpan.FromSeconds(3)));
        Assert.Contains(RemoteChannelState.Reconnecting, states);
        Assert.True(await revokedTcs.Task.WaitAsync(TimeSpan.FromSeconds(3)));
        Assert.Equal(RemoteChannelState.Revoked, bridge.ChannelStatus.State);
    }

    private static RemoteCommandEnvelope CreateSignedCommand(
        byte[] signingKey,
        string id,
        string deviceId,
        string toolName,
        string argumentsJson,
        bool whatsAppConfirmed,
        DateTimeOffset issuedUtc,
        DateTimeOffset expiresUtc)
    {
        string nonce = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
        string argsHash = RemoteCommandSigner.ComputeArgumentsSha256(argumentsJson);
        string sig = RemoteCommandSigner.ComputeSignature(
            signingKey, id, deviceId, toolName, argsHash, nonce, issuedUtc, expiresUtc, whatsAppConfirmed);
        return new RemoteCommandEnvelope(
            id, deviceId, toolName, argumentsJson, argsHash, nonce, sig, whatsAppConfirmed, null, issuedUtc, expiresUtc);
    }

    private static BackendHarness CreateBackendHarness() => new();

    private sealed class BackendHarness : IDisposable
    {
        private readonly string _tempDir;
        private readonly WebApplicationFactory<BackendApiEntryPoint> _factory;

        public BackendHarness()
        {
            _tempDir = Path.Combine(Path.GetTempPath(), $"grail-remote-test-{Guid.NewGuid():N}");
            Directory.CreateDirectory(_tempDir);
            string dbPath = Path.Combine(_tempDir, "backend.db");

            _factory = new WebApplicationFactory<BackendApiEntryPoint>()
                .WithWebHostBuilder(builder =>
                {
                    builder.UseEnvironment("Development");
                    builder.ConfigureAppConfiguration((_, config) =>
                    {
                        config.AddInMemoryCollection(new Dictionary<string, string?>
                        {
                            ["GRAIL_BACKEND_DB_PATH"] = dbPath,
                            ["GRAIL_BACKEND_CLIENT_API_KEY"] = TestClientKey,
                            ["GRAIL_BACKEND_AGENTLINK_API_KEY"] = TestAgentLinkKey,
                            ["GRAIL_BACKEND_RATE_LIMIT_PERMITS"] = "200",
                            ["GRAIL_BACKEND_RATE_LIMIT_WINDOW_SECONDS"] = "60"
                        });
                    });
                });
        }

        public HttpClient CreateClient() => _factory.CreateClient();

        public void Dispose()
        {
            _factory.Dispose();
            try
            {
                if (Directory.Exists(_tempDir))
                {
                    Directory.Delete(_tempDir, recursive: true);
                }
            }
            catch
            {
                // Ignore temp cleanup races on Windows SQLite handles.
            }
        }
    }

    private sealed class TempTestDirectory : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"grail-core-remote-{Guid.NewGuid():N}");

        public TempTestDirectory() => Directory.CreateDirectory(Path);

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(Path))
                {
                    Directory.Delete(Path, recursive: true);
                }
            }
            catch
            {
                // Ignore SQLite file lock races.
            }
        }
    }

    private sealed class PassthroughProtector : IByteProtector
    {
        public byte[] Protect(byte[] plainBytes) => plainBytes.ToArray();
        public byte[] Unprotect(byte[] protectedBytes) => protectedBytes.ToArray();
    }

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }

    private sealed class DelegateConfirmationHandler(Func<ToolConfirmationRequest, CancellationToken, Task<bool>> handler) : IActionConfirmationHandler
    {
        public Task<bool> ConfirmAsync(ToolConfirmationRequest request, CancellationToken cancellationToken = default) =>
            handler(request, cancellationToken);
    }

    private sealed class StubTool(string name, ToolRiskLevel riskLevel, Func<JsonElement, string> run) : IAgentTool
    {
        private static readonly JsonElement EmptySchema = JsonDocument.Parse("""{"type":"object"}""").RootElement.Clone();
        public int ExecutionCount { get; private set; }
        public ToolDefinition Definition { get; } = new(name, $"Stub {name}", riskLevel, EmptySchema);

        public Task<ToolExecutionResult> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken = default)
        {
            ExecutionCount++;
            return Task.FromResult(new ToolExecutionResult(true, run(arguments)));
        }
    }

    private sealed class StubConditionalTool(string name, bool requiresConfirm, string output) : IAgentTool, IConditionalConfirmationTool
    {
        private static readonly JsonElement EmptySchema = JsonDocument.Parse("""{"type":"object"}""").RootElement.Clone();
        public ToolDefinition Definition { get; } = new(name, $"Conditional {name}", ToolRiskLevel.ReversibleWrite, EmptySchema);

        public bool RequiresConfirmation(JsonElement arguments, out string bypassReasonCode)
        {
            bypassReasonCode = "SafeConditionalAction";
            return requiresConfirm;
        }

        public Task<ToolExecutionResult> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ToolExecutionResult(true, output));
    }

    private sealed class FlakyLongPollTransport : IAgentLinkTransport
    {
        private int _call;

        public Task<AgentLinkLongPollResult> LongPollCommandsAsync(
            string baseUrl,
            string apiKey,
            string deviceId,
            int waitSeconds,
            int limit,
            CancellationToken cancellationToken = default)
        {
            int n = Interlocked.Increment(ref _call);
            if (n == 1)
            {
                return Task.FromResult(new AgentLinkLongPollResult(false, AgentLinkErrorKind.NetworkError, "Transient network drop", [], []));
            }

            if (n == 2)
            {
                return Task.FromResult(new AgentLinkLongPollResult(true, AgentLinkErrorKind.None, "Connected", [], [], 200));
            }

            return Task.FromResult(new AgentLinkLongPollResult(false, AgentLinkErrorKind.Revoked, "Key revoked", [], [], 401));
        }

        public Task<AgentLinkOperationResult> UploadEncryptedReportAsync(string baseUrl, string apiKey, string deviceId, Grail.Core.Sync.EncryptedReportEnvelope envelope, CancellationToken cancellationToken = default) =>
            Task.FromResult(new AgentLinkOperationResult(true, AgentLinkErrorKind.None, "OK"));
        public Task<AgentLinkOperationResult> SendReportSummaryAsync(string baseUrl, string apiKey, AgentLinkReportSummaryPayload payload, CancellationToken cancellationToken = default) =>
            Task.FromResult(new AgentLinkOperationResult(true, AgentLinkErrorKind.None, "OK"));
        public Task<AgentLinkOperationResult> SendMessageAsync(string baseUrl, string apiKey, AgentLinkMessagePayload payload, CancellationToken cancellationToken = default) =>
            Task.FromResult(new AgentLinkOperationResult(true, AgentLinkErrorKind.None, "OK"));
        public Task<AgentLinkPollResult> PollRepliesAsync(string baseUrl, string apiKey, string deviceId, int limit, CancellationToken cancellationToken = default) =>
            Task.FromResult(new AgentLinkPollResult(true, AgentLinkErrorKind.None, "OK", []));
        public Task<AgentLinkOperationResult> AcknowledgeReplyAsync(string baseUrl, string apiKey, string replyId, string outcome, CancellationToken cancellationToken = default) =>
            Task.FromResult(new AgentLinkOperationResult(true, AgentLinkErrorKind.None, "OK"));
        public Task<AgentLinkOperationResult> RevokeApiKeyAsync(string baseUrl, string apiKey, string? keyId, string? reason, CancellationToken cancellationToken = default) =>
            Task.FromResult(new AgentLinkOperationResult(true, AgentLinkErrorKind.None, "OK"));
    }
}
