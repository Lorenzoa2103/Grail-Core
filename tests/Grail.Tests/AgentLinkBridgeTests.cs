using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Grail.Backend.Models;
using Grail.Backend.Security;
using Grail.Core.AgentLink;
using Grail.Core.Chat;
using Grail.Core.Gemini;
using Grail.Core.Policy;
using Grail.Core.Snapshot;
using Grail.Core.Storage;
using Grail.Core.Sync;
using Grail.Tools.Security;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;

namespace Grail.Tests;

public sealed class AgentLinkBridgeTests
{
    private const string TestClientKey = "test-agentlink-client-key-0001-not-real";
    private const string TestAgentLinkKey = "test-agentlink-key-0002-not-real";
    private const string FakeGeminiKey = "AIzaSyTestFakeKey1234567890abcdefghijk";
    private const string FakeGitHubToken = "github_pat_11FAKE1234567890_abcdefghijklmnopqrstuvwxyz";

    [Fact]
    public void ConfigStore_ProtectsDedicatedApiKeyWithDpapi_AndDefaultsToOptInDisabled()
    {
        string tempDir = CreateTempDirectory();
        try
        {
            var store = new AgentLinkConfigStore(
                new DpapiByteProtector(),
                configDirectory: tempDir,
                getEnvironmentVariable: _ => null);

            AgentLinkSettings initial = store.LoadSettings();
            Assert.False(initial.Enabled);
            Assert.False(initial.AutoPollEnabled);
            Assert.False(store.HasDpapiApiKey());

            store.SaveApiKey(TestClientKey);
            Assert.True(store.HasDpapiApiKey());
            Assert.True(File.Exists(store.ApiKeyDpapiFilePath));

            // Key must never appear in plaintext on disk.
            byte[] rawBytes = File.ReadAllBytes(store.ApiKeyDpapiFilePath);
            string rawText = Encoding.UTF8.GetString(rawBytes);
            Assert.DoesNotContain(TestClientKey, rawText, StringComparison.Ordinal);

            AgentLinkApiKeyResolution resolved = store.ResolveApiKey();
            Assert.True(resolved.IsConfigured);
            Assert.Equal(AgentLinkApiKeySource.Dpapi, resolved.Source);
            Assert.Equal(TestClientKey, resolved.ApiKey);
            Assert.DoesNotContain(TestClientKey, resolved.ToString(), StringComparison.Ordinal);

            store.ClearApiKey();
            Assert.False(store.HasDpapiApiKey());
            Assert.False(store.ResolveApiKey().IsConfigured);
        }
        finally
        {
            TryDeleteDirectory(tempDir);
        }
    }

    [Fact]
    public async Task EnablingConnection_ImpliesAutomaticListening_AndMigratesSavedSettings()
    {
        string tempDir = CreateTempDirectory();
        try
        {
            var store = new AgentLinkConfigStore(new DpapiByteProtector(), tempDir, _ => null);

            // Existing installs may have Enabled=true with AutoPollEnabled=false.
            store.SaveSettings(new AgentLinkSettings(
                Enabled: true,
                BackendBaseUrl: "https://example.invalid",
                DeviceId: "primary-pc",
                AutoPollEnabled: false));
            AgentLinkSettings loaded = store.LoadSettings();
            Assert.True(loaded.AutoPollEnabled);
            Assert.True(loaded.IsListening);

            var transport = new RecordingAgentLinkTransport();
            var policy = new PolicyEngine(new KillSwitch(), new StubConfirmationHandler(true));
            await using var service = new AgentLinkBridgeService(store, transport, policy);

            // Invalid URL keeps this unit test from starting a network loop, while
            // still proving UpdateSettings applies the same coupling invariant.
            service.UpdateSettings(new AgentLinkSettings(
                Enabled: true,
                BackendBaseUrl: string.Empty,
                DeviceId: "primary-pc",
                AutoPollEnabled: false));
            Assert.True(service.GetSettings().AutoPollEnabled);
            Assert.True(service.GetSettings().IsListening);
        }
        finally
        {
            TryDeleteDirectory(tempDir);
        }
    }

    [Fact]
    public async Task OptInDisabled_BlocksAllOutboundCalls_WithZeroHttpRequests()
    {
        string tempDir = CreateTempDirectory();
        try
        {
            var configStore = new AgentLinkConfigStore(new DpapiByteProtector(), tempDir, _ => null);
            configStore.SaveApiKey(TestClientKey);
            configStore.SaveSettings(new AgentLinkSettings(
                Enabled: false,
                BackendBaseUrl: "https://example.invalid",
                DeviceId: "primary-pc"));

            var transport = new RecordingAgentLinkTransport();
            var auditStore = new SqliteChatStore(Path.Combine(tempDir, "audit.db"));
            var policy = new PolicyEngine(new KillSwitch(), new StubConfirmationHandler(true));
            await using var service = new AgentLinkBridgeService(configStore, transport, policy, auditStore);

            EncryptedReportEnvelope envelope = CreateValidEncryptedEnvelope();
            AgentLinkOperationResult r1 = await service.SendEncryptedReportAsync(envelope);
            AgentLinkOperationResult r2 = await service.SendRedactedReportSummaryAsync("Titolo", "Riepilogo redatto");
            AgentLinkOperationResult r3 = await service.SendMessageAsync("Oggetto", "Messaggio sicuro");
            AgentLinkPollResult r4 = await service.PollPendingGuidanceAsync();
            AgentLinkOperationResult r5 = await service.AcknowledgeGuidanceAsync("reply-1", "acknowledged");
            AgentLinkGuidanceExecutionResult r6 = await service.ApplyGuidanceWithPolicyAsync(
                CreateSampleReply(requiresConfirmation: false),
                (_, _) => throw new InvalidOperationException("Must not execute when disabled"));

            Assert.Equal(AgentLinkErrorKind.Disabled, r1.ErrorKind);
            Assert.Equal(AgentLinkErrorKind.Disabled, r2.ErrorKind);
            Assert.Equal(AgentLinkErrorKind.Disabled, r3.ErrorKind);
            Assert.Equal(AgentLinkErrorKind.Disabled, r4.ErrorKind);
            Assert.Equal(AgentLinkErrorKind.Disabled, r5.ErrorKind);
            Assert.Equal(AgentLinkErrorKind.Disabled, r6.ErrorKind);
            Assert.Equal(0, transport.TotalCalls);

            IReadOnlyList<AgentLinkAuditEntry> audit = auditStore.GetRecentAgentLinkAuditEntries(20);
            Assert.True(audit.Count >= 6);
            Assert.All(audit, entry => Assert.False(entry.IsSuccess));
        }
        finally
        {
            TryDeleteDirectory(tempDir);
        }
    }

    [Fact]
    public async Task OutboundGuard_BlocksCleartextSnapshots_GeminiKeys_Tokens_AndPassphrases_BeforeHttp()
    {
        string tempDir = CreateTempDirectory();
        try
        {
            const string runtimeSecret = "my-super-secret-runtime-passphrase-999";
            var configStore = new AgentLinkConfigStore(new DpapiByteProtector(), tempDir, _ => null);
            configStore.SaveApiKey(TestClientKey);
            configStore.SaveSettings(new AgentLinkSettings(
                Enabled: true,
                BackendBaseUrl: "https://example.invalid",
                DeviceId: "primary-pc"));

            var transport = new RecordingAgentLinkTransport();
            var auditStore = new SqliteChatStore(Path.Combine(tempDir, "audit.db"));
            var policy = new PolicyEngine(new KillSwitch(), new StubConfirmationHandler(true));
            await using var service = new AgentLinkBridgeService(
                configStore,
                transport,
                policy,
                auditStore,
                activeSecretsProvider: () => [runtimeSecret]);

            // 1. Cleartext snapshot JSON
            string cleartextSnapshot = """{"schema_version":"1.0","windows_build":{"product_name":"Windows 11"},"installed_apps":[]}""";
            AgentLinkOperationResult rCleartext = await service.SendRedactedReportSummaryAsync("Report", cleartextSnapshot);
            Assert.False(rCleartext.IsSuccess);
            Assert.Equal(AgentLinkErrorKind.SecretOrCleartextBlocked, rCleartext.ErrorKind);

            // 2. Gemini API key
            AgentLinkOperationResult rGemini = await service.SendMessageAsync("Aiuto", $"La mia chiave è {FakeGeminiKey}");
            Assert.False(rGemini.IsSuccess);
            Assert.Equal(AgentLinkErrorKind.SecretOrCleartextBlocked, rGemini.ErrorKind);

            // 3. GitHub token
            AgentLinkOperationResult rGitHub = await service.SendMessageAsync("Sync", $"Token {FakeGitHubToken}");
            Assert.False(rGitHub.IsSuccess);
            Assert.Equal(AgentLinkErrorKind.SecretOrCleartextBlocked, rGitHub.ErrorKind);

            // 4. Passphrase assignment
            AgentLinkOperationResult rPass = await service.SendRedactedReportSummaryAsync("Note", "recovery_passphrase=segreto123");
            Assert.False(rPass.IsSuccess);
            Assert.Equal(AgentLinkErrorKind.SecretOrCleartextBlocked, rPass.ErrorKind);

            // 5. Active runtime secret
            AgentLinkOperationResult rActive = await service.SendMessageAsync("Note", $"Contiene {runtimeSecret} dentro");
            Assert.False(rActive.IsSuccess);
            Assert.Equal(AgentLinkErrorKind.SecretOrCleartextBlocked, rActive.ErrorKind);

            // Zero HTTP requests must have left the PC
            Assert.Equal(0, transport.TotalCalls);

            // 6. Redacted snapshot summary builder strips user paths and secrets
            SystemSnapshot sampleSnapshot = CreateSampleSnapshot();
            (string title, string summary, int? seq, string? chainPrefix) =
                AgentLinkOutboundGuard.BuildRedactedSnapshotSummary(
                    sampleSnapshot,
                    new SnapshotChainEntry(3, sampleSnapshot.SnapshotId, sampleSnapshot.CapturedUtc, "snap.json", 1024, new string('a', 64), new string('0', 64), new string('b', 64)));

            Assert.Contains("#3", title, StringComparison.Ordinal);
            Assert.Equal(3, seq);
            Assert.Equal(new string('b', 16), chainPrefix);
            Assert.DoesNotContain("loren", summary, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(FakeGeminiKey, summary, StringComparison.Ordinal);
        }
        finally
        {
            TryDeleteDirectory(tempDir);
        }
    }

    [Fact]
    public async Task InboundGuidance_IsUntrustedData_RequiresPolicyConfirmation_AndRespectsKillSwitch()
    {
        string tempDir = CreateTempDirectory();
        try
        {
            var configStore = new AgentLinkConfigStore(new DpapiByteProtector(), tempDir, _ => null);
            configStore.SaveApiKey(TestClientKey);
            configStore.SaveSettings(new AgentLinkSettings(
                Enabled: true,
                BackendBaseUrl: "https://example.invalid",
                DeviceId: "primary-pc"));

            var transport = new RecordingAgentLinkTransport();
            var auditStore = new SqliteChatStore(Path.Combine(tempDir, "audit.db"));
            AgentLinkReply riskyReply = CreateSampleReply(requiresConfirmation: true, kind: "task_suggestion");

            // 1. Fail-closed without confirmation handler
            var noHandlerPolicy = new PolicyEngine(new KillSwitch(), confirmationHandler: null);
            await using (var serviceNoHandler = new AgentLinkBridgeService(configStore, transport, noHandlerPolicy, auditStore))
            {
                bool chatCalled = false;
                AgentLinkGuidanceExecutionResult res = await serviceNoHandler.ApplyGuidanceWithPolicyAsync(
                    riskyReply,
                    (_, _) =>
                    {
                        chatCalled = true;
                        return Task.FromResult(CreateSuccessChatTurn());
                    });

                Assert.False(res.IsSuccess);
                Assert.False(chatCalled);
                Assert.Equal(AgentLinkErrorKind.PolicyDenied, res.ErrorKind);
                Assert.Equal(PolicyDecision.DeniedNoConfirmationHandler, res.PolicyDecision);
                Assert.Equal("rejected", res.Outcome);
                Assert.Equal("rejected", transport.LastAckOutcome);
            }

            // 2. Denied by user confirmation
            var denyHandler = new StubConfirmationHandler(approve: false);
            var denyPolicy = new PolicyEngine(new KillSwitch(), denyHandler);
            await using (var serviceDeny = new AgentLinkBridgeService(configStore, transport, denyPolicy, auditStore))
            {
                bool chatCalled = false;
                AgentLinkGuidanceExecutionResult res = await serviceDeny.ApplyGuidanceWithPolicyAsync(
                    riskyReply,
                    (_, _) =>
                    {
                        chatCalled = true;
                        return Task.FromResult(CreateSuccessChatTurn());
                    });

                Assert.False(res.IsSuccess);
                Assert.False(chatCalled);
                Assert.Equal(1, denyHandler.CallCount);
                Assert.Equal(PolicyDecision.DeniedByUser, res.PolicyDecision);
                Assert.Equal("rejected", transport.LastAckOutcome);
            }

            // 3. Approved by user confirmation -> wrapped as [AGENTLINK_UNTRUSTED_DATA] and acked as "executed"
            var approveHandler = new StubConfirmationHandler(approve: true);
            var approvePolicy = new PolicyEngine(new KillSwitch(), approveHandler);
            await using (var serviceApprove = new AgentLinkBridgeService(configStore, transport, approvePolicy, auditStore))
            {
                string? receivedPrompt = null;
                AgentLinkGuidanceExecutionResult res = await serviceApprove.ApplyGuidanceWithPolicyAsync(
                    riskyReply,
                    (prompt, _) =>
                    {
                        receivedPrompt = prompt;
                        return Task.FromResult(CreateSuccessChatTurn());
                    });

                Assert.True(res.IsSuccess);
                Assert.Equal(1, approveHandler.CallCount);
                Assert.Equal(PolicyDecision.ApprovedByUser, res.PolicyDecision);
                Assert.Equal("executed", res.Outcome);
                Assert.Equal("executed", transport.LastAckOutcome);
                Assert.NotNull(receivedPrompt);
                Assert.Contains("[AGENTLINK_UNTRUSTED_DATA]", receivedPrompt, StringComparison.Ordinal);
                Assert.Contains("DATI NON FIDATI", receivedPrompt, StringComparison.Ordinal);
            }

            // 4. Kill switch engaged -> blocked immediately
            var ks = new KillSwitch();
            ks.Engage();
            var ksPolicy = new PolicyEngine(ks, new StubConfirmationHandler(approve: true));
            await using (var serviceKs = new AgentLinkBridgeService(configStore, transport, ksPolicy, auditStore))
            {
                AgentLinkGuidanceExecutionResult res = await serviceKs.ApplyGuidanceWithPolicyAsync(
                    riskyReply,
                    (_, _) => throw new InvalidOperationException("Must not execute when kill switch is engaged"));

                Assert.False(res.IsSuccess);
                Assert.Equal(AgentLinkErrorKind.KillSwitchActive, res.ErrorKind);
                Assert.Equal(PolicyDecision.DeniedKillSwitch, res.PolicyDecision);
            }
        }
        finally
        {
            TryDeleteDirectory(tempDir);
        }
    }

    [Fact]
    public async Task InboundGuidance_ExpirationIsEnforcedLocally_OnPollAndApply()
    {
        string tempDir = CreateTempDirectory();
        try
        {
            var fakeNow = new DateTimeOffset(2026, 12, 16, 12, 0, 0, TimeSpan.Zero);
            var timeProvider = new FixedTimeProvider(fakeNow);

            var configStore = new AgentLinkConfigStore(new DpapiByteProtector(), tempDir, _ => null);
            configStore.SaveApiKey(TestClientKey);
            configStore.SaveSettings(new AgentLinkSettings(
                Enabled: true,
                BackendBaseUrl: "https://example.invalid",
                DeviceId: "primary-pc"));

            AgentLinkReply expiredReply = CreateSampleReply(requiresConfirmation: false, id: "expired-1", expiresUtc: fakeNow.AddMinutes(-5));
            AgentLinkReply validReply = CreateSampleReply(requiresConfirmation: false, id: "valid-1", expiresUtc: fakeNow.AddHours(2));

            var transport = new RecordingAgentLinkTransport
            {
                RepliesToReturn = [expiredReply, validReply]
            };
            var policy = new PolicyEngine(new KillSwitch(), new StubConfirmationHandler(true));
            await using var service = new AgentLinkBridgeService(
                configStore, transport, policy, auditStore: null, activeSecretsProvider: null, timeProvider: timeProvider);

            AgentLinkPollResult poll = await service.PollPendingGuidanceAsync();
            Assert.True(poll.IsSuccess);
            Assert.Single(poll.Replies);
            Assert.Equal("valid-1", poll.Replies[0].Id);
            Assert.Equal(1, poll.ExpiredDroppedCount);

            AgentLinkGuidanceExecutionResult applyExpired = await service.ApplyGuidanceWithPolicyAsync(
                expiredReply,
                (_, _) => throw new InvalidOperationException("Expired guidance must never execute"));
            Assert.False(applyExpired.IsSuccess);
            Assert.Equal(AgentLinkErrorKind.Expired, applyExpired.ErrorKind);
        }
        finally
        {
            TryDeleteDirectory(tempDir);
        }
    }

    [Fact]
    public async Task EndToEnd_WithRealTask12Backend_SendsEncryptedAndRedactedReports_PollsMuseReply_ConfirmsAndAuditsMetadataOnly()
    {
        string tempDir = CreateTempDirectory();
        try
        {
            using var backend = CreateBackendHarness(tempDir);
            using HttpClient httpClient = backend.CreateClient();
            string baseUrl = httpClient.BaseAddress!.ToString().TrimEnd('/');

            var configStore = new AgentLinkConfigStore(new DpapiByteProtector(), tempDir, _ => null);
            configStore.SaveApiKey(TestClientKey);
            configStore.SaveSettings(new AgentLinkSettings(
                Enabled: true,
                BackendBaseUrl: baseUrl,
                DeviceId: "primary-pc"));

            var auditStore = new SqliteChatStore(Path.Combine(tempDir, "local-audit.db"));
            var confirmHandler = new StubConfirmationHandler(approve: true);
            var policy = new PolicyEngine(new KillSwitch(), confirmHandler);
            var transport = new HttpAgentLinkTransport(httpClient);
            await using var service = new AgentLinkBridgeService(configStore, transport, policy, auditStore);

            // 1. App uploads AES-256-GCM encrypted report envelope
            EncryptedReportEnvelope envelope = CreateValidEncryptedEnvelope();
            AgentLinkOperationResult uploadRes = await service.SendEncryptedReportAsync(envelope);
            Assert.True(uploadRes.IsSuccess, uploadRes.Message);
            Assert.Equal(201, uploadRes.HttpStatusCode);

            // 2. App sends redacted snapshot summary & message
            const string sensitiveBodyMarker = "Testo-Messaggio-Privato-Non-In-Audit";
            AgentLinkOperationResult reportRes = await service.SendRedactedSnapshotSummaryAsync(CreateSampleSnapshot());
            Assert.True(reportRes.IsSuccess, reportRes.Message);

            AgentLinkOperationResult msgRes = await service.SendMessageAsync("Controllo aggiornamenti", sensitiveBodyMarker);
            Assert.True(msgRes.IsSuccess, msgRes.Message);

            // 3. Muse reads inbox using dedicated agentlink role key
            using (var inboxReq = new HttpRequestMessage(HttpMethod.Get, "/agentlink/inbox"))
            {
                inboxReq.Headers.Add(ApiKeyAuthenticator.ApiKeyHeaderName, TestAgentLinkKey);
                HttpResponseMessage inboxRes = await httpClient.SendAsync(inboxReq);
                Assert.Equal(HttpStatusCode.OK, inboxRes.StatusCode);
                List<AgentLinkInboxItemDto>? inboxItems = await inboxRes.Content.ReadFromJsonAsync<List<AgentLinkInboxItemDto>>();
                Assert.NotNull(inboxItems);
                Assert.Equal(2, inboxItems.Count);
            }

            // 4. Muse posts guidance requiring local confirmation
            const string instructionMarker = "Verifica gli errori Event Log di sistema e proponi eventuale riavvio servizio.";
            using (var replyReq = new HttpRequestMessage(HttpMethod.Post, "/agentlink/replies"))
            {
                replyReq.Headers.Add(ApiKeyAuthenticator.ApiKeyHeaderName, TestAgentLinkKey);
                replyReq.Content = JsonContent.Create(new AgentLinkReplyRequest(
                    InReplyToId: reportRes.ResourceId,
                    TargetDeviceId: "primary-pc",
                    Kind: "task_suggestion",
                    Title: "Controllo Event Log",
                    Instruction: instructionMarker,
                    RequiresLocalConfirmation: true,
                    ExpiresUtc: DateTimeOffset.UtcNow.AddHours(6)));
                HttpResponseMessage replyRes = await httpClient.SendAsync(replyReq);
                Assert.Equal(HttpStatusCode.Created, replyRes.StatusCode);
            }

            // 5. App polls outbound for replies
            AgentLinkPollResult poll = await service.PollPendingGuidanceAsync();
            Assert.True(poll.IsSuccess, poll.Message);
            Assert.Single(poll.Replies);
            AgentLinkReply incoming = poll.Replies[0];
            Assert.Equal("Controllo Event Log", incoming.Title);
            Assert.True(incoming.RequiresLocalConfirmation);

            // 6. App applies guidance via PolicyEngine + local confirmation + ack
            AgentLinkGuidanceExecutionResult applyRes = await service.ApplyGuidanceWithPolicyAsync(
                incoming,
                (_, _) => Task.FromResult(CreateSuccessChatTurn()));
            Assert.True(applyRes.IsSuccess, applyRes.Message);
            Assert.True(applyRes.AcknowledgedOnBackend);
            Assert.Equal("executed", applyRes.Outcome);
            Assert.Equal(1, confirmHandler.CallCount);

            // 7. Subsequent poll returns 0 pending replies (already acknowledged)
            AgentLinkPollResult pollAfterAck = await service.PollPendingGuidanceAsync();
            Assert.True(pollAfterAck.IsSuccess);
            Assert.Empty(pollAfterAck.Replies);

            // 8. Local SQLite audit contains metadata only (zero API key, zero message body, zero instruction text)
            IReadOnlyList<AgentLinkAuditEntry> auditEntries = auditStore.GetRecentAgentLinkAuditEntries(30);
            Assert.NotEmpty(auditEntries);
            foreach (AgentLinkAuditEntry entry in auditEntries)
            {
                string combined = $"{entry.Operation}|{entry.Summary}|{entry.Outcome}|{entry.MessageId}";
                Assert.DoesNotContain(TestClientKey, combined, StringComparison.Ordinal);
                Assert.DoesNotContain(TestAgentLinkKey, combined, StringComparison.Ordinal);
                Assert.DoesNotContain(sensitiveBodyMarker, combined, StringComparison.Ordinal);
                Assert.DoesNotContain(instructionMarker, combined, StringComparison.Ordinal);
            }
        }
        finally
        {
            TryDeleteDirectory(tempDir);
        }
    }

    [Fact]
    public async Task RevokeApiKey_RevokesOnRealBackend_ClearsDpapi_AndRejectsFutureCallsWithRevoked401()
    {
        string tempDir = CreateTempDirectory();
        try
        {
            using var backend = CreateBackendHarness(tempDir);
            using HttpClient httpClient = backend.CreateClient();
            string baseUrl = httpClient.BaseAddress!.ToString().TrimEnd('/');

            var configStore = new AgentLinkConfigStore(new DpapiByteProtector(), tempDir, _ => null);
            configStore.SaveApiKey(TestClientKey);
            configStore.SaveSettings(new AgentLinkSettings(
                Enabled: true,
                BackendBaseUrl: baseUrl,
                DeviceId: "primary-pc"));

            var auditStore = new SqliteChatStore(Path.Combine(tempDir, "revoke-audit.db"));
            var policy = new PolicyEngine(new KillSwitch(), new StubConfirmationHandler(true));
            var transport = new HttpAgentLinkTransport(httpClient);
            await using var service = new AgentLinkBridgeService(configStore, transport, policy, auditStore);

            // Works before revocation
            AgentLinkPollResult before = await service.PollPendingGuidanceAsync();
            Assert.True(before.IsSuccess);

            // Revoke remotely + clear locally + disable opt-in
            AgentLinkOperationResult revokeRes = await service.RevokeApiKeyAsync(reason: "test_rotation");
            Assert.True(revokeRes.IsSuccess);
            Assert.False(configStore.HasDpapiApiKey());
            Assert.False(configStore.LoadSettings().Enabled);

            // Re-enabling with the revoked key must fail with 401 Revoked
            configStore.SaveApiKey(TestClientKey);
            configStore.SaveSettings(new AgentLinkSettings(Enabled: true, BackendBaseUrl: baseUrl, DeviceId: "primary-pc"));

            AgentLinkPollResult after = await service.PollPendingGuidanceAsync();
            Assert.False(after.IsSuccess);
            Assert.Equal(401, after.HttpStatusCode);
            Assert.Equal(AgentLinkErrorKind.Revoked, after.ErrorKind);
        }
        finally
        {
            TryDeleteDirectory(tempDir);
        }
    }

    private static WebApplicationFactory<BackendApiEntryPoint> CreateBackendHarness(string tempDir)
    {
        string backendDbPath = Path.Combine(tempDir, "backend-test.db");
        return new WebApplicationFactory<BackendApiEntryPoint>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Testing");
                builder.ConfigureAppConfiguration((_, config) =>
                {
                    config.AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        ["GRAIL_BACKEND_DB_PATH"] = backendDbPath,
                        ["GRAIL_BACKEND_CLIENT_API_KEY"] = TestClientKey,
                        ["GRAIL_BACKEND_AGENTLINK_API_KEY"] = TestAgentLinkKey
                    });
                });
            });
    }

    private static EncryptedReportEnvelope CreateValidEncryptedEnvelope()
    {
        byte[] plaintext = Encoding.UTF8.GetBytes("""{"schema_version":"1.0","snapshot_id":"snap-test-1"}""");
        using CachedRecoveryKek kek = ReportCryptoEngine.DeriveRecoveryKek("Test-Passphrase-Only-For-Unit-Test-123!");
        string contentHash = SnapshotHashChainStore.ComputeSha256Hex(plaintext);
        string chainHash = SnapshotHashChainStore.ComputeSha256Hex(Encoding.UTF8.GetBytes("chain-1"));
        var entry = new SnapshotChainEntry(
            Sequence: 1,
            SnapshotId: "snap-test-1",
            CapturedUtc: DateTimeOffset.UtcNow,
            FileName: "snap-1.json",
            FileSizeBytes: plaintext.Length,
            ContentSha256: contentHash,
            PreviousChainHash: new string('0', 64),
            ChainHash: chainHash);

        return ReportCryptoEngine.EncryptSnapshot(entry, plaintext, kek);
    }

    private static SystemSnapshot CreateSampleSnapshot() => new(
        SchemaVersion: SystemSnapshotSchema.CurrentVersion,
        SnapshotId: "snap-sample-001",
        CapturedUtc: new DateTimeOffset(2026, 12, 16, 10, 0, 0, TimeSpan.Zero),
        AppVersion: "0.1.0",
        Redacted: false,
        Hardware: new HardwareSnapshot("Test CPU", "X64", 8, 16384, 8192, ["Test GPU"]),
        WindowsBuild: new WindowsBuildSnapshot("Windows 11", "Windows 11 Pro", "Professional", "24H2", "26100", 1, "10.0.26100", 120),
        Drivers: [new DriverSnapshot("drv1", "Driver 1", "Running", "KernelDriver", "Auto", @"C:\Users\loren\driver.sys")],
        InstalledApps: [new InstalledAppSnapshot("AppOne", "1.0.0", "Pub", "20261215")],
        Services: [new ServiceSnapshot("svc1", "Service 1", "Running", "Automatic")],
        Network: [new NetworkInterfaceSnapshot("Ethernet", "Ethernet Adapter", "Ethernet", "Up", 1000, ["192.168.1.10"], ["192.168.1.1"], ["1.1.1.1"])],
        Disks: [new DiskSnapshot("C:", "Fixed", "NTFS", 500, 250, 50)],
        RecentErrors: [new RecentErrorSnapshot("System", DateTimeOffset.UtcNow, "Error", "TestSrc", 1001, $"Errore {FakeGeminiKey}")]);

    private static AgentLinkReply CreateSampleReply(
        bool requiresConfirmation,
        string kind = "guidance",
        string id = "reply-001",
        DateTimeOffset? expiresUtc = null) => new(
        Id: id,
        InReplyToId: null,
        TargetDeviceId: "primary-pc",
        Kind: kind,
        Title: "Indicazione di test",
        Instruction: "Controlla lo stato del servizio Windows Update.",
        RequiresLocalConfirmation: requiresConfirmation,
        Status: "pending",
        Outcome: null,
        CreatedUtc: DateTimeOffset.UtcNow.AddMinutes(-1),
        ExpiresUtc: expiresUtc ?? DateTimeOffset.UtcNow.AddHours(4),
        AcknowledgedUtc: null);

    private static ChatTurnResult CreateSuccessChatTurn() => new(
        UserMessage: new ChatMessage(1, "conv-1", "user", "prompt", null, DateTimeOffset.UtcNow),
        AssistantMessage: new ChatMessage(2, "conv-1", "model", "Fatto in sola lettura.", "test-model", DateTimeOffset.UtcNow),
        ApiResult: new GeminiChatResult(true, "test-model", "OK", GeminiConnectionErrorKind.None, ReplyText: "Fatto in sola lettura."));

    private static string CreateTempDirectory()
    {
        string path = Path.Combine(Path.GetTempPath(), "Grail-AgentLinkTests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch
        {
            // Ignore temp cleanup races with SQLite handles.
        }
    }

    private sealed class StubConfirmationHandler(bool approve) : IActionConfirmationHandler
    {
        public int CallCount { get; private set; }

        public Task<bool> ConfirmAsync(ToolConfirmationRequest request, CancellationToken cancellationToken = default)
        {
            CallCount++;
            return Task.FromResult(approve);
        }
    }

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }

    private sealed class RecordingAgentLinkTransport : IAgentLinkTransport
    {
        public int TotalCalls { get; private set; }
        public string? LastAckOutcome { get; private set; }
        public IReadOnlyList<AgentLinkReply> RepliesToReturn { get; init; } = [];

        public Task<AgentLinkOperationResult> UploadEncryptedReportAsync(
            string baseUrl, string apiKey, string deviceId, EncryptedReportEnvelope envelope, CancellationToken cancellationToken = default)
        {
            TotalCalls++;
            return Task.FromResult(new AgentLinkOperationResult(true, AgentLinkErrorKind.None, "OK", 201, "rep-1"));
        }

        public Task<AgentLinkOperationResult> SendReportSummaryAsync(
            string baseUrl, string apiKey, AgentLinkReportSummaryPayload payload, CancellationToken cancellationToken = default)
        {
            TotalCalls++;
            return Task.FromResult(new AgentLinkOperationResult(true, AgentLinkErrorKind.None, "OK", 201, "out-1"));
        }

        public Task<AgentLinkOperationResult> SendMessageAsync(
            string baseUrl, string apiKey, AgentLinkMessagePayload payload, CancellationToken cancellationToken = default)
        {
            TotalCalls++;
            return Task.FromResult(new AgentLinkOperationResult(true, AgentLinkErrorKind.None, "OK", 201, "msg-1"));
        }

        public Task<AgentLinkPollResult> PollRepliesAsync(
            string baseUrl, string apiKey, string deviceId, int limit, CancellationToken cancellationToken = default)
        {
            TotalCalls++;
            return Task.FromResult(new AgentLinkPollResult(true, AgentLinkErrorKind.None, "OK", RepliesToReturn, 0, 200));
        }

        public Task<AgentLinkOperationResult> AcknowledgeReplyAsync(
            string baseUrl, string apiKey, string replyId, string outcome, CancellationToken cancellationToken = default)
        {
            TotalCalls++;
            LastAckOutcome = outcome;
            return Task.FromResult(new AgentLinkOperationResult(true, AgentLinkErrorKind.None, "OK", 200, replyId));
        }

        public Task<AgentLinkOperationResult> RevokeApiKeyAsync(
            string baseUrl, string apiKey, string? keyId, string? reason, CancellationToken cancellationToken = default)
        {
            TotalCalls++;
            return Task.FromResult(new AgentLinkOperationResult(true, AgentLinkErrorKind.None, "OK", 200, keyId ?? "client-default"));
        }
    }
}
