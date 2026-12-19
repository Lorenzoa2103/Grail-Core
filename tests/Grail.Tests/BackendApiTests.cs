using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Grail.Backend.Models;
using Grail.Backend.Security;
using Grail.Core.Snapshot;
using Grail.Core.Sync;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;

namespace Grail.Tests;

public sealed class BackendApiTests
{
    private const string TestClientKey = "test-client-key-0001-not-a-real-secret";
    private const string TestAgentLinkKey = "test-agentlink-key-0002-not-a-real-secret";
    private const string TestSecondaryClientKey = "test-client-key-v2-0003-not-a-real-secret";

    [Fact]
    public async Task HealthEndpoint_IsPublic_AndReturnsHealthyWithoutSecrets()
    {
        using var harness = CreateHarness();
        using var client = harness.CreateClient();

        var response = await client.GetAsync("/health");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var body = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain(TestClientKey, body, StringComparison.Ordinal);
        Assert.DoesNotContain(TestAgentLinkKey, body, StringComparison.Ordinal);

        var dto = JsonSerializer.Deserialize<HealthResponseDto>(body);
        Assert.NotNull(dto);
        Assert.Equal("healthy", dto.Status);
        Assert.Equal("Grail.Backend", dto.Service);
    }

    [Fact]
    public async Task Auth_EnforcesHeaderKey_RoleIsolation_FailClosed_AndRevocation()
    {
        // 1. Fail-closed when no keys are configured
        using (var emptyHarness = CreateHarness(configureKeys: false))
        using (var emptyClient = emptyHarness.CreateClient())
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, "/api/reports");
            req.Headers.Add(ApiKeyAuthenticator.ApiKeyHeaderName, TestClientKey);
            var res = await emptyClient.SendAsync(req);
            Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
        }

        // 2. Standard auth, query rejection, role isolation, env-revoked key, and runtime revocation
        using var harness = CreateHarness(extraConfig: new Dictionary<string, string?>
        {
            ["GRAIL_BACKEND_API_KEYS"] = $"client-v2:client:{TestSecondaryClientKey}",
            ["GRAIL_BACKEND_REVOKED_KEY_IDS"] = "client-v2"
        });
        using var client = harness.CreateClient();

        // Missing header -> 401
        var missingRes = await client.GetAsync("/api/reports");
        Assert.Equal(HttpStatusCode.Unauthorized, missingRes.StatusCode);

        // Key in query string -> 400
        var queryRes = await client.GetAsync($"/api/reports?api_key={TestClientKey}");
        Assert.Equal(HttpStatusCode.BadRequest, queryRes.StatusCode);

        // Env-revoked key -> 401
        using (var revokedReq = new HttpRequestMessage(HttpMethod.Get, "/api/reports"))
        {
            revokedReq.Headers.Add(ApiKeyAuthenticator.ApiKeyHeaderName, TestSecondaryClientKey);
            var revokedRes = await client.SendAsync(revokedReq);
            Assert.Equal(HttpStatusCode.Unauthorized, revokedRes.StatusCode);
        }

        // Role isolation: agentlink key cannot list encrypted reports (403)
        using (var wrongRoleReq = new HttpRequestMessage(HttpMethod.Get, "/api/reports"))
        {
            wrongRoleReq.Headers.Add(ApiKeyAuthenticator.ApiKeyHeaderName, TestAgentLinkKey);
            var wrongRoleRes = await client.SendAsync(wrongRoleReq);
            Assert.Equal(HttpStatusCode.Forbidden, wrongRoleRes.StatusCode);
        }

        // Role isolation: client key cannot read agentlink inbox (403)
        using (var wrongRoleReq2 = new HttpRequestMessage(HttpMethod.Get, "/agentlink/inbox"))
        {
            wrongRoleReq2.Headers.Add(ApiKeyAuthenticator.ApiKeyHeaderName, TestClientKey);
            var wrongRoleRes2 = await client.SendAsync(wrongRoleReq2);
            Assert.Equal(HttpStatusCode.Forbidden, wrongRoleRes2.StatusCode);
        }

        // Runtime revocation: client revokes agentlink-default
        using (var revokeReq = new HttpRequestMessage(HttpMethod.Post, "/api/auth/revoke"))
        {
            revokeReq.Headers.Add(ApiKeyAuthenticator.ApiKeyHeaderName, TestClientKey);
            revokeReq.Content = JsonContent.Create(new RevokeApiKeyRequest("agentlink-default", "rotation_test"));
            var revokeRes = await client.SendAsync(revokeReq);
            Assert.Equal(HttpStatusCode.OK, revokeRes.StatusCode);
        }

        // Revoked agentlink key is now rejected with 401
        using (var afterRevokeReq = new HttpRequestMessage(HttpMethod.Get, "/agentlink/inbox"))
        {
            afterRevokeReq.Headers.Add(ApiKeyAuthenticator.ApiKeyHeaderName, TestAgentLinkKey);
            var afterRevokeRes = await client.SendAsync(afterRevokeReq);
            Assert.Equal(HttpStatusCode.Unauthorized, afterRevokeRes.StatusCode);
        }
    }

    [Fact]
    public async Task EncryptedReports_AcceptsValidAesGcmEnvelope_AndRejectsCleartextOrSecrets()
    {
        using var harness = CreateHarness();
        using var client = harness.CreateClient();

        // Build a real AES-256-GCM encrypted envelope using Task 11's ReportCryptoEngine
        const string testPassphrase = "unit-test-recovery-passphrase-only";
        using var kek = ReportCryptoEngine.DeriveRecoveryKek(
            testPassphrase,
            iterations: EncryptedReportFormat.MinKdfIterations);

        var snapshot = new SystemSnapshot(
            SchemaVersion: "1.0",
            SnapshotId: "snap-backend-01",
            CapturedUtc: DateTimeOffset.UtcNow,
            AppVersion: "0.1.0",
            Redacted: true,
            Hardware: new HardwareSnapshot("Test CPU", "X64", 8, 16384, 8192, ["Test GPU"]),
            WindowsBuild: new WindowsBuildSnapshot("Windows 11", "24H2", "10.0.26100", "26100", "10.0.26100", 1, "X64", 42),
            Drivers: [],
            InstalledApps: [],
            Services: [],
            Network: [],
            Disks: [],
            RecentErrors: []);

        var snapshotJson = JsonSerializer.Serialize(snapshot);
        var snapshotBytes = Encoding.UTF8.GetBytes(snapshotJson);
        var genesisHash = new string('0', 64);
        var contentSha256 = SnapshotHashChainStore.ComputeSha256Hex(snapshotBytes);
        var chainHash = SnapshotHashChainStore.ComputeChainHash(
            1,
            snapshot.SnapshotId,
            snapshot.CapturedUtc,
            "snapshot-test.json",
            contentSha256,
            genesisHash);

        var chainEntry = new SnapshotChainEntry(
            Sequence: 1,
            SnapshotId: snapshot.SnapshotId,
            CapturedUtc: snapshot.CapturedUtc,
            FileName: "snapshot-test.json",
            FileSizeBytes: snapshotBytes.Length,
            ContentSha256: contentSha256,
            PreviousChainHash: genesisHash,
            ChainHash: chainHash);

        var envelope = ReportCryptoEngine.EncryptSnapshot(chainEntry, snapshotBytes, kek);

        // 1. Upload valid encrypted envelope -> 201 Created
        using (var uploadReq = new HttpRequestMessage(HttpMethod.Post, "/api/reports"))
        {
            uploadReq.Headers.Add(ApiKeyAuthenticator.ApiKeyHeaderName, TestClientKey);
            uploadReq.Content = JsonContent.Create(new EncryptedReportUploadRequest("workstation-01", envelope));
            var uploadRes = await client.SendAsync(uploadReq);
            Assert.Equal(HttpStatusCode.Created, uploadRes.StatusCode);

            var meta = await uploadRes.Content.ReadFromJsonAsync<EncryptedReportMetadataDto>();
            Assert.NotNull(meta);
            Assert.Equal("workstation-01", meta.DeviceId);
            Assert.Equal(1, meta.Sequence);
            Assert.Equal(chainHash, meta.ChainHash);
        }

        // 2. Fetch latest and verify it decrypts with the recovery passphrase
        using (var latestReq = new HttpRequestMessage(HttpMethod.Get, "/api/reports/latest?deviceId=workstation-01"))
        {
            latestReq.Headers.Add(ApiKeyAuthenticator.ApiKeyHeaderName, TestClientKey);
            var latestRes = await client.SendAsync(latestReq);
            Assert.Equal(HttpStatusCode.OK, latestRes.StatusCode);

            var record = await latestRes.Content.ReadFromJsonAsync<EncryptedReportRecordDto>();
            Assert.NotNull(record);
            var decrypted = ReportCryptoEngine.DecryptAndVerify(record.Envelope, testPassphrase);
            Assert.True(decrypted.IsSuccess);
            Assert.Equal("snap-backend-01", decrypted.Snapshot!.SnapshotId);
        }

        // 3. Reject cleartext snapshot JSON -> 400 Bad Request
        using (var cleartextReq = new HttpRequestMessage(HttpMethod.Post, "/api/reports"))
        {
            cleartextReq.Headers.Add(ApiKeyAuthenticator.ApiKeyHeaderName, TestClientKey);
            cleartextReq.Content = new StringContent(
                """{"device_id":"workstation-01","windows_build":{"version":"10.0"},"hardware":{"cpu":"test"}}""",
                Encoding.UTF8,
                "application/json");
            var cleartextRes = await client.SendAsync(cleartextReq);
            Assert.Equal(HttpStatusCode.BadRequest, cleartextRes.StatusCode);
            var err = await cleartextRes.Content.ReadFromJsonAsync<ApiErrorResponse>();
            Assert.Equal("plaintext_or_secret_rejected", err?.Error);
        }

        // 4. Reject payload containing passphrase field -> 400 Bad Request
        using (var passphraseReq = new HttpRequestMessage(HttpMethod.Post, "/api/reports"))
        {
            passphraseReq.Headers.Add(ApiKeyAuthenticator.ApiKeyHeaderName, TestClientKey);
            passphraseReq.Content = new StringContent(
                """{"device_id":"workstation-01","passphrase":"never-send-this","envelope":{}}""",
                Encoding.UTF8,
                "application/json");
            var passphraseRes = await client.SendAsync(passphraseReq);
            Assert.Equal(HttpStatusCode.BadRequest, passphraseRes.StatusCode);
        }
    }

    [Fact]
    public async Task AgentLink_FullRoundTrip_RejectsSecrets_AndAuditsMetadataOnly()
    {
        using var harness = CreateHarness();
        using var client = harness.CreateClient();

        const string fakeGeminiKey = "AIzaSyTestFakeKey12345678901234567890";

        // 1. Reject AgentLink message containing Gemini API key or passphrase or cleartext snapshot
        using (var badSecretReq = new HttpRequestMessage(HttpMethod.Post, "/agentlink/messages"))
        {
            badSecretReq.Headers.Add(ApiKeyAuthenticator.ApiKeyHeaderName, TestClientKey);
            badSecretReq.Content = JsonContent.Create(new AgentLinkMessageRequest(
                "primary-pc",
                "Config issue",
                $"My key is {fakeGeminiKey}",
                null));
            var badSecretRes = await client.SendAsync(badSecretReq);
            Assert.Equal(HttpStatusCode.BadRequest, badSecretRes.StatusCode);
            var err = await badSecretRes.Content.ReadFromJsonAsync<ApiErrorResponse>();
            Assert.Equal("secret_rejected", err?.Error);
        }

        using (var badCleartextReq = new HttpRequestMessage(HttpMethod.Post, "/agentlink/reports"))
        {
            badCleartextReq.Headers.Add(ApiKeyAuthenticator.ApiKeyHeaderName, TestClientKey);
            badCleartextReq.Content = JsonContent.Create(new AgentLinkReportRequest(
                "primary-pc",
                "status_summary",
                "info",
                "Raw dump",
                """{"schema_version":"1.0","windows_build":{"build":"26100"},"installed_apps":[]}""",
                1,
                "abcdef0123456789"));
            var badCleartextRes = await client.SendAsync(badCleartextReq);
            Assert.Equal(HttpStatusCode.BadRequest, badCleartextRes.StatusCode);
            var err = await badCleartextRes.Content.ReadFromJsonAsync<ApiErrorResponse>();
            Assert.Equal("cleartext_report_rejected", err?.Error);
        }

        // 2. Client sends clean outbound report & message
        string reportId;
        using (var reportReq = new HttpRequestMessage(HttpMethod.Post, "/agentlink/reports"))
        {
            reportReq.Headers.Add(ApiKeyAuthenticator.ApiKeyHeaderName, TestClientKey);
            reportReq.Content = JsonContent.Create(new AgentLinkReportRequest(
                "primary-pc",
                "incident",
                "warning",
                "Disk space low",
                "Encrypted snapshot seq 4 uploaded; C: free space below 15%.",
                4,
                "a1b2c3d4e5f60708"));
            var reportRes = await client.SendAsync(reportReq);
            Assert.Equal(HttpStatusCode.Created, reportRes.StatusCode);
            var created = await reportRes.Content.ReadFromJsonAsync<AgentLinkInboxItemDto>();
            Assert.NotNull(created);
            reportId = created.Id;
        }

        // 3. Muse reads inbox & acknowledges item
        using (var inboxReq = new HttpRequestMessage(HttpMethod.Get, "/agentlink/inbox"))
        {
            inboxReq.Headers.Add(ApiKeyAuthenticator.ApiKeyHeaderName, TestAgentLinkKey);
            var inboxRes = await client.SendAsync(inboxReq);
            Assert.Equal(HttpStatusCode.OK, inboxRes.StatusCode);
            var items = await inboxRes.Content.ReadFromJsonAsync<List<AgentLinkInboxItemDto>>();
            Assert.NotNull(items);
            Assert.Single(items);
            Assert.Equal(reportId, items[0].Id);
        }

        using (var ackInboxReq = new HttpRequestMessage(HttpMethod.Post, $"/agentlink/inbox/{reportId}/ack"))
        {
            ackInboxReq.Headers.Add(ApiKeyAuthenticator.ApiKeyHeaderName, TestAgentLinkKey);
            var ackInboxRes = await client.SendAsync(ackInboxReq);
            Assert.Equal(HttpStatusCode.OK, ackInboxRes.StatusCode);
        }

        // 4. Muse posts inbound guidance reply
        string replyId;
        using (var replyReq = new HttpRequestMessage(HttpMethod.Post, "/agentlink/replies"))
        {
            replyReq.Headers.Add(ApiKeyAuthenticator.ApiKeyHeaderName, TestAgentLinkKey);
            replyReq.Content = JsonContent.Create(new AgentLinkReplyRequest(
                reportId,
                "primary-pc",
                "guidance",
                "Run disk cleanup check",
                "Ask Lorenzo before deleting temporary build caches.",
                true,
                DateTimeOffset.UtcNow.AddHours(6)));
            var replyRes = await client.SendAsync(replyReq);
            Assert.Equal(HttpStatusCode.Created, replyRes.StatusCode);
            var createdReply = await replyRes.Content.ReadFromJsonAsync<AgentLinkReplyDto>();
            Assert.NotNull(createdReply);
            replyId = createdReply.Id;
            Assert.True(createdReply.RequiresLocalConfirmation);
        }

        // 5. Client polls replies and acknowledges execution
        using (var pollReq = new HttpRequestMessage(HttpMethod.Get, "/agentlink/replies?deviceId=primary-pc"))
        {
            pollReq.Headers.Add(ApiKeyAuthenticator.ApiKeyHeaderName, TestClientKey);
            var pollRes = await client.SendAsync(pollReq);
            Assert.Equal(HttpStatusCode.OK, pollRes.StatusCode);
            var replies = await pollRes.Content.ReadFromJsonAsync<List<AgentLinkReplyDto>>();
            Assert.NotNull(replies);
            Assert.Single(replies);
            Assert.Equal(replyId, replies[0].Id);
        }

        using (var ackReplyReq = new HttpRequestMessage(HttpMethod.Post, $"/agentlink/replies/{replyId}/ack"))
        {
            ackReplyReq.Headers.Add(ApiKeyAuthenticator.ApiKeyHeaderName, TestClientKey);
            ackReplyReq.Content = JsonContent.Create(new AgentLinkReplyAckRequest("executed"));
            var ackReplyRes = await client.SendAsync(ackReplyReq);
            Assert.Equal(HttpStatusCode.OK, ackReplyRes.StatusCode);
        }

        // Pending replies list is now empty
        using (var pollAfterReq = new HttpRequestMessage(HttpMethod.Get, "/agentlink/replies?deviceId=primary-pc"))
        {
            pollAfterReq.Headers.Add(ApiKeyAuthenticator.ApiKeyHeaderName, TestClientKey);
            var pollAfterRes = await client.SendAsync(pollAfterReq);
            var repliesAfter = await pollAfterRes.Content.ReadFromJsonAsync<List<AgentLinkReplyDto>>();
            Assert.NotNull(repliesAfter);
            Assert.Empty(repliesAfter);
        }

        // 6. Audit log contains metadata only — never keys, never fakeGeminiKey, never message bodies
        using (var auditReq = new HttpRequestMessage(HttpMethod.Get, "/api/audit?limit=50"))
        {
            auditReq.Headers.Add(ApiKeyAuthenticator.ApiKeyHeaderName, TestClientKey);
            var auditRes = await client.SendAsync(auditReq);
            Assert.Equal(HttpStatusCode.OK, auditRes.StatusCode);
            var auditJson = await auditRes.Content.ReadAsStringAsync();

            Assert.DoesNotContain(TestClientKey, auditJson, StringComparison.Ordinal);
            Assert.DoesNotContain(TestAgentLinkKey, auditJson, StringComparison.Ordinal);
            Assert.DoesNotContain(fakeGeminiKey, auditJson, StringComparison.Ordinal);
            Assert.DoesNotContain("Ask Lorenzo before deleting", auditJson, StringComparison.Ordinal);
            Assert.Contains("secret_rejected", auditJson, StringComparison.Ordinal);
            Assert.Contains("agentlink_report_created", auditJson, StringComparison.Ordinal);
            Assert.Contains("agentlink_reply_created", auditJson, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task RateLimiting_Returns429WithRetryAfter_WhenQuotaExceeded()
    {
        using var harness = CreateHarness(extraConfig: new Dictionary<string, string?>
        {
            ["GRAIL_BACKEND_RATE_LIMIT_PERMITS"] = "3",
            ["GRAIL_BACKEND_RATE_LIMIT_WINDOW_SECONDS"] = "60"
        });
        using var client = harness.CreateClient();

        for (var i = 0; i < 3; i++)
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, "/api/reports");
            req.Headers.Add(ApiKeyAuthenticator.ApiKeyHeaderName, TestClientKey);
            var res = await client.SendAsync(req);
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        }

        using var throttledReq = new HttpRequestMessage(HttpMethod.Get, "/api/reports");
        throttledReq.Headers.Add(ApiKeyAuthenticator.ApiKeyHeaderName, TestClientKey);
        var throttledRes = await client.SendAsync(throttledReq);

        Assert.Equal(HttpStatusCode.TooManyRequests, throttledRes.StatusCode);
        Assert.True(throttledRes.Headers.Contains("Retry-After"));
    }

    [Fact]
    public async Task DashboardCorsPreflightAndReportById_WorkForConfiguredOriginAndReturnEncryptedEnvelopeOnly()
    {
        const string allowedOrigin = "https://dashboard.example.test";
        using var harness = CreateHarness(extraConfig: new Dictionary<string, string?>
        {
            ["GRAIL_BACKEND_CORS_ALLOWED_ORIGINS"] = allowedOrigin
        });
        using var client = harness.CreateClient();

        // CORS preflight OPTIONS for X-Api-Key should succeed without auth header for allowed origin.
        using var preflight = new HttpRequestMessage(HttpMethod.Options, "/api/reports");
        preflight.Headers.Add("Origin", allowedOrigin);
        preflight.Headers.Add("Access-Control-Request-Method", "GET");
        preflight.Headers.Add("Access-Control-Request-Headers", ApiKeyAuthenticator.ApiKeyHeaderName);
        var preflightRes = await client.SendAsync(preflight);
        Assert.Equal(HttpStatusCode.NoContent, preflightRes.StatusCode);
        Assert.True(preflightRes.Headers.TryGetValues("Access-Control-Allow-Origin", out var allowedValues));
        Assert.Contains(allowedOrigin, allowedValues);

        // Disallowed origin does not receive Access-Control-Allow-Origin.
        using var disallowedPreflight = new HttpRequestMessage(HttpMethod.Options, "/api/reports");
        disallowedPreflight.Headers.Add("Origin", "https://evil.example.test");
        disallowedPreflight.Headers.Add("Access-Control-Request-Method", "GET");
        var disallowedRes = await client.SendAsync(disallowedPreflight);
        Assert.False(disallowedRes.Headers.Contains("Access-Control-Allow-Origin"));

        // Upload an encrypted report and retrieve it by ID.
        var snapshot = new SystemSnapshot(
            SchemaVersion: SystemSnapshotSchema.CurrentVersion,
            SnapshotId: "snap-by-id-01",
            CapturedUtc: new DateTimeOffset(2026, 12, 16, 10, 0, 0, TimeSpan.Zero),
            AppVersion: Grail.Core.AppInfo.Version,
            Redacted: true,
            Hardware: new HardwareSnapshot("Test CPU", "X64", 8, 16384, 8192, ["Test GPU"]),
            WindowsBuild: new WindowsBuildSnapshot("Windows 11", "Windows 11 Pro", "Professional", "24H2", "26100", 1, "10.0.26100", 42),
            Drivers: [],
            InstalledApps: [],
            Services: [],
            Network: [],
            Disks: [],
            RecentErrors: []);

        var snapshotBytes = JsonSerializer.SerializeToUtf8Bytes(snapshot);
        var contentSha = SnapshotHashChainStore.ComputeSha256Hex(snapshotBytes);
        var chainHash = SnapshotHashChainStore.ComputeChainHash(
            1, snapshot.SnapshotId, snapshot.CapturedUtc, "snap-by-id.json", contentSha, SnapshotChainSchema.GenesisHash);
        var entry = new SnapshotChainEntry(
            1, snapshot.SnapshotId, snapshot.CapturedUtc, "snap-by-id.json", snapshotBytes.LongLength, contentSha, SnapshotChainSchema.GenesisHash, chainHash);
        using var kek = ReportCryptoEngine.DeriveRecoveryKek("passphrase-by-id-test", iterations: EncryptedReportFormat.MinKdfIterations);
        var envelope = ReportCryptoEngine.EncryptSnapshot(entry, snapshotBytes, kek);

        using var uploadReq = new HttpRequestMessage(HttpMethod.Post, "/api/reports")
        {
            Content = JsonContent.Create(new EncryptedReportUploadRequest("my-pc", envelope))
        };
        uploadReq.Headers.Add(ApiKeyAuthenticator.ApiKeyHeaderName, TestClientKey);
        var uploadRes = await client.SendAsync(uploadReq);
        Assert.Equal(HttpStatusCode.Created, uploadRes.StatusCode);
        var uploadedMeta = await uploadRes.Content.ReadFromJsonAsync<EncryptedReportMetadataDto>();
        Assert.NotNull(uploadedMeta);

        using var getByIdReq = new HttpRequestMessage(HttpMethod.Get, $"/api/reports/{uploadedMeta!.Id}");
        getByIdReq.Headers.Add(ApiKeyAuthenticator.ApiKeyHeaderName, TestClientKey);
        getByIdReq.Headers.Add("Origin", allowedOrigin);
        var getByIdRes = await client.SendAsync(getByIdReq);
        Assert.Equal(HttpStatusCode.OK, getByIdRes.StatusCode);
        Assert.True(getByIdRes.Headers.TryGetValues("Access-Control-Expose-Headers", out var exposed));
        Assert.Contains("Retry-After", string.Join(",", exposed));

        var rawBody = await getByIdRes.Content.ReadAsStringAsync();
        Assert.DoesNotContain("Test CPU", rawBody, StringComparison.Ordinal);

        var fetched = JsonSerializer.Deserialize<EncryptedReportRecordDto>(rawBody);
        Assert.NotNull(fetched);
        Assert.Equal(uploadedMeta.Id, fetched!.Id);
        Assert.Equal(envelope.ChainHash, fetched.Envelope.ChainHash);

        // Unknown ID returns 404.
        using var missingReq = new HttpRequestMessage(HttpMethod.Get, "/api/reports/nonexistent-id");
        missingReq.Headers.Add(ApiKeyAuthenticator.ApiKeyHeaderName, TestClientKey);
        var missingRes = await client.SendAsync(missingReq);
        Assert.Equal(HttpStatusCode.NotFound, missingRes.StatusCode);
    }

    [Fact]
    public async Task ProductionCors_AllowsCloudflareDashboardOrigins_AndBlocksOthersWithoutConfig()
    {
        // 1. Task 62: Production senza GRAIL_BACKEND_CORS_ALLOWED_ORIGINS ->
        // dashboard Cloudflare (workers.dev/pages.dev, anche da telefono e
        // anteprime) autorizzata di default; localhost e origini arbitrarie
        // restano bloccate, niente wildcard generico.
        using (var failClosedHarness = CreateHarness(
            extraConfig: new Dictionary<string, string?>
            {
                ["GRAIL_BACKEND_CORS_ALLOWED_ORIGINS"] = string.Empty
            },
            environmentName: "Production"))
        using (var client = failClosedHarness.CreateClient())
        {
            foreach (var allowedOrigin in new[]
            {
                "https://grail-dashboard.example.workers.dev",
                "https://grail-dashboard.pages.dev",
                "https://abc123.grail-dashboard.pages.dev"
            })
            {
                using var okReq = new HttpRequestMessage(HttpMethod.Options, "/api/reports");
                okReq.Headers.Add("Origin", allowedOrigin);
                okReq.Headers.Add("Access-Control-Request-Method", "GET");
                okReq.Headers.Add("Access-Control-Request-Headers", ApiKeyAuthenticator.ApiKeyHeaderName);
                var okRes = await client.SendAsync(okReq);
                Assert.Equal(HttpStatusCode.NoContent, okRes.StatusCode);
                Assert.True(okRes.Headers.TryGetValues("Access-Control-Allow-Origin", out var okValues));
                Assert.Contains(allowedOrigin, okValues);
                Assert.False(okRes.Headers.Contains("Access-Control-Allow-Credentials"));
            }

            foreach (var blockedOrigin in new[]
            {
                "http://localhost:4200",
                "http://grail-dashboard.pages.dev",
                "https://evil.example.test",
                "https://workers.dev.evil.example.test"
            })
            {
                using var req = new HttpRequestMessage(HttpMethod.Options, "/api/reports");
                req.Headers.Add("Origin", blockedOrigin);
                req.Headers.Add("Access-Control-Request-Method", "GET");
                var res = await client.SendAsync(req);
                Assert.False(res.Headers.Contains("Access-Control-Allow-Origin"));
            }
        }

        // 2. Production con candidati invalidi/wildcard/non-HTTPS in config: ignorati; resta la regola Cloudflare HTTPS.
        const string pagesOrigin = "https://grail-dashboard.pages.dev";
        using (var pagesHarness = CreateHarness(
            extraConfig: new Dictionary<string, string?>
            {
                ["GRAIL_BACKEND_CORS_ALLOWED_ORIGINS"] =
                    $"*, https://*.pages.dev, http://grail-dashboard.pages.dev, {pagesOrigin}/subpath, {pagesOrigin}/"
            },
            environmentName: "Production"))
        using (var client = pagesHarness.CreateClient())
        {
            using var okPreflight = new HttpRequestMessage(HttpMethod.Options, "/api/reports");
            okPreflight.Headers.Add("Origin", pagesOrigin);
            okPreflight.Headers.Add("Access-Control-Request-Method", "GET");
            okPreflight.Headers.Add("Access-Control-Request-Headers", ApiKeyAuthenticator.ApiKeyHeaderName);
            var okRes = await client.SendAsync(okPreflight);
            Assert.Equal(HttpStatusCode.NoContent, okRes.StatusCode);
            Assert.True(okRes.Headers.TryGetValues("Access-Control-Allow-Origin", out var allowed));
            Assert.Contains(pagesOrigin, allowed);

            foreach (var blockedOrigin in new[]
            {
                "http://grail-dashboard.pages.dev",
                "https://evil.example.test"
            })
            {
                using var badPreflight = new HttpRequestMessage(HttpMethod.Options, "/api/reports");
                badPreflight.Headers.Add("Origin", blockedOrigin);
                badPreflight.Headers.Add("Access-Control-Request-Method", "GET");
                var badRes = await client.SendAsync(badPreflight);
                Assert.False(badRes.Headers.Contains("Access-Control-Allow-Origin"));
            }
        }
    }

    private static BackendTestHarness CreateHarness(
        bool configureKeys = true,
        Dictionary<string, string?>? extraConfig = null,
        string environmentName = "Testing")
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "grail-backend-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        var dbPath = Path.Combine(tempDir, "backend-test.db");

        var config = new Dictionary<string, string?>
        {
            ["GRAIL_BACKEND_DB_PATH"] = dbPath,
            ["GRAIL_BACKEND_CLIENT_API_KEY"] = configureKeys ? TestClientKey : string.Empty,
            ["GRAIL_BACKEND_AGENTLINK_API_KEY"] = configureKeys ? TestAgentLinkKey : string.Empty,
            ["GRAIL_BACKEND_API_KEYS"] = string.Empty,
            ["GRAIL_BACKEND_REVOKED_KEY_IDS"] = string.Empty,
            ["GRAIL_BACKEND_RATE_LIMIT_PERMITS"] = "60",
            ["GRAIL_BACKEND_RATE_LIMIT_WINDOW_SECONDS"] = "60"
        };

        if (extraConfig is not null)
        {
            foreach (var kv in extraConfig)
            {
                config[kv.Key] = kv.Value;
            }
        }

        return new BackendTestHarness(tempDir, config, environmentName);
    }

    private sealed class BackendTestHarness : WebApplicationFactory<BackendApiEntryPoint>
    {
        private readonly string _tempDir;
        private readonly Dictionary<string, string?> _config;
        private readonly string _environmentName;

        public BackendTestHarness(string tempDir, Dictionary<string, string?> config, string environmentName)
        {
            _tempDir = tempDir;
            _config = config;
            _environmentName = environmentName;
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment(_environmentName);
            builder.ConfigureAppConfiguration((_, configBuilder) =>
            {
                configBuilder.AddInMemoryCollection(_config);
            });
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            try
            {
                Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
                if (Directory.Exists(_tempDir))
                {
                    Directory.Delete(_tempDir, recursive: true);
                }
            }
            catch
            {
                // Best-effort temp cleanup
            }
        }
    }
}
