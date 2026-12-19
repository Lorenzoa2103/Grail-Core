using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Grail.Backend.Models;
using Grail.Backend.Security;
using Grail.Core.AgentLink;
using Grail.Core.Power;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;

namespace Grail.Tests;

public sealed class WakeOnLanTests
{
    private const string TestClientKey = "test-wol-client-key-0001-not-real";
    private const string TestAgentLinkKey = "test-wol-agentlink-key-0002-not-real";

    [Fact]
    public void Evaluator_FormatsMac_EvaluatesWindowsWol_AndFastStartup()
    {
        Assert.Equal("AA:BB:CC:DD:EE:FF", WakeOnLanEvaluator.FormatMacAddress([0xAA, 0xBB, 0xCC, 0xDD, 0xEE, 0xFF]));
        Assert.Null(WakeOnLanEvaluator.FormatMacAddress(null));
        Assert.Null(WakeOnLanEvaluator.FormatMacAddress([0x00, 0x00, 0x00, 0x00, 0x00, 0x00]));
        Assert.Null(WakeOnLanEvaluator.FormatMacAddress([0xAA, 0xBB]));

        var enabled = WakeOnLanEvaluator.EvaluateWindowsWol("1", "1", WakeOnLanEvaluator.PnpWakeOnMagicPacketOnlyMask, isEthernet: true);
        Assert.Equal(WolWindowsStatus.Enabled, enabled.Status);
        Assert.DoesNotContain("Wi-Fi", enabled.Detail, StringComparison.OrdinalIgnoreCase);

        var disabled = WakeOnLanEvaluator.EvaluateWindowsWol("0", "1", 0, isEthernet: true);
        Assert.Equal(WolWindowsStatus.Disabled, disabled.Status);

        var disabledByPnp = WakeOnLanEvaluator.EvaluateWindowsWol(null, null, WakeOnLanEvaluator.PnpDisableWakeMask, isEthernet: false);
        Assert.Equal(WolWindowsStatus.Disabled, disabledByPnp.Status);
        Assert.Contains("Wi-Fi", disabledByPnp.Detail, StringComparison.OrdinalIgnoreCase);

        var partial = WakeOnLanEvaluator.EvaluateWindowsWol(null, null, 0, isEthernet: true);
        Assert.Equal(WolWindowsStatus.Partial, partial.Status);

        var unknown = WakeOnLanEvaluator.EvaluateWindowsWol(null, null, null, isEthernet: true);
        Assert.Equal(WolWindowsStatus.Unknown, unknown.Status);

        Assert.True(WakeOnLanEvaluator.EvaluateFastStartup(1).Enabled);
        Assert.False(WakeOnLanEvaluator.EvaluateFastStartup(0).Enabled);
        Assert.Null(WakeOnLanEvaluator.EvaluateFastStartup(null).Enabled);

        Assert.True(WakeOnLanEvaluator.IsLikelyVirtualAdapter("vEthernet (WSL)", "Hyper-V Virtual Ethernet Adapter"));
        Assert.False(WakeOnLanEvaluator.IsLikelyVirtualAdapter("Ethernet", "Realtek PCIe GbE Family Controller"));
    }

    [Fact]
    public void OutboundGuard_AndPayloadGuard_RejectMacAndNetworkIdentifiers()
    {
        var outbound = AgentLinkOutboundGuard.ValidateNoSecretsOrCleartext(["MAC AA:BB:CC:DD:EE:FF"]);
        Assert.False(outbound.IsAllowed);
        Assert.Equal("MacAddressBlocked", outbound.ReasonCode);

        Assert.False(PayloadSecurityGuard.ValidateNoNetworkIdentifiers("wake 00-11-22-33-44-55").IsValid);
        Assert.False(PayloadSecurityGuard.ValidateNoNetworkIdentifiers("send to 203.0.113.10").IsValid);
        Assert.True(PayloadSecurityGuard.ValidateNoNetworkIdentifiers("Richiesta manuale da Muse").IsValid);
    }

    [Fact]
    public async Task BackendWakeEndpoints_EnforceAuth_RejectMacIp_AndReportHonestCloudLimit()
    {
        using var harness = CreateHarness();
        using var client = harness.CreateClient();

        // Unauthenticated -> 401
        var unauth = await client.PostAsync("/agentlink/wake", null);
        Assert.Equal(HttpStatusCode.Unauthorized, unauth.StatusCode);

        // Client key cannot call /agentlink/wake -> 403
        using (var wrongRole = new HttpRequestMessage(HttpMethod.Post, "/agentlink/wake"))
        {
            wrongRole.Headers.Add(ApiKeyAuthenticator.ApiKeyHeaderName, TestClientKey);
            wrongRole.Content = JsonContent.Create(new { device_id = "pc-lorenzo" });
            var res = await client.SendAsync(wrongRole);
            Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
        }

        // Unexpected mac_address field rejected -> 400
        using (var badField = new HttpRequestMessage(HttpMethod.Post, "/agentlink/wake"))
        {
            badField.Headers.Add(ApiKeyAuthenticator.ApiKeyHeaderName, TestAgentLinkKey);
            badField.Content = new StringContent("""{"device_id":"pc-lorenzo","mac_address":"AA:BB:CC:DD:EE:FF"}""", Encoding.UTF8, "application/json");
            var res = await client.SendAsync(badField);
            Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        }

        // IP address in reason rejected -> 400
        using (var badReason = new HttpRequestMessage(HttpMethod.Post, "/agentlink/wake"))
        {
            badReason.Headers.Add(ApiKeyAuthenticator.ApiKeyHeaderName, TestAgentLinkKey);
            badReason.Content = JsonContent.Create(new { device_id = "pc-lorenzo", reason = "wake 198.51.100.7" });
            var res = await client.SendAsync(badReason);
            Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        }

        // Honest cloud_direct request -> 202 with magic_packet_sent = false
        using (var req = new HttpRequestMessage(HttpMethod.Post, "/agentlink/wake"))
        {
            req.Headers.Add(ApiKeyAuthenticator.ApiKeyHeaderName, TestAgentLinkKey);
            req.Content = JsonContent.Create(new { device_id = "pc-lorenzo", channel = "cloud_direct", reason = "Avvio serale" });
            var res = await client.SendAsync(req);
            Assert.Equal(HttpStatusCode.Accepted, res.StatusCode);

            var dto = await res.Content.ReadFromJsonAsync<AgentLinkWakeRecordDto>();
            Assert.NotNull(dto);
            Assert.False(dto.MagicPacketSent);
            Assert.Equal("unsupported_from_cloud", dto.DeliveryMode);
            Assert.Equal("manual_required", dto.Status);
            Assert.Contains("Render", dto.Message, StringComparison.OrdinalIgnoreCase);
        }

        // Audit log contains only metadata (no reason text)
        using (var auditReq = new HttpRequestMessage(HttpMethod.Get, "/api/audit?limit=10"))
        {
            auditReq.Headers.Add(ApiKeyAuthenticator.ApiKeyHeaderName, TestClientKey);
            var auditRes = await client.SendAsync(auditReq);
            Assert.Equal(HttpStatusCode.OK, auditRes.StatusCode);
            var auditBody = await auditRes.Content.ReadAsStringAsync();
            Assert.DoesNotContain("Avvio serale", auditBody, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("198.51.100.7", auditBody, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task BackendDeviceStatus_TracksStandbyAndAutoVerifiesWakeOnResume()
    {
        using var harness = CreateHarness();
        using var client = harness.CreateClient();

        // 1. PC reports standby (Task 27 power_state payload)
        using (var sleepReq = new HttpRequestMessage(HttpMethod.Post, "/agentlink/reports"))
        {
            sleepReq.Headers.Add(ApiKeyAuthenticator.ApiKeyHeaderName, TestClientKey);
            sleepReq.Content = JsonContent.Create(new AgentLinkReportRequest(
                "pc-lorenzo", "power_state", "info", "PC in standby", "Transizione intenzionale in standby.", null, null));
            var res = await client.SendAsync(sleepReq);
            Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        }

        // 2. AgentLink requests wake via lan_relay queue
        string wakeId;
        using (var wakeReq = new HttpRequestMessage(HttpMethod.Post, "/agentlink/wake"))
        {
            wakeReq.Headers.Add(ApiKeyAuthenticator.ApiKeyHeaderName, TestAgentLinkKey);
            wakeReq.Content = JsonContent.Create(new { device_id = "pc-lorenzo", channel = "lan_relay" });
            var res = await client.SendAsync(wakeReq);
            Assert.Equal(HttpStatusCode.Accepted, res.StatusCode);
            var dto = await res.Content.ReadFromJsonAsync<AgentLinkWakeRecordDto>();
            Assert.NotNull(dto);
            Assert.Equal("pending_relay", dto.Status);
            wakeId = dto.Id;
        }

        // 3. Pending list shows the wake request; dashboard status shows standby
        using (var pendingReq = new HttpRequestMessage(HttpMethod.Get, "/agentlink/wake?pendingOnly=true&deviceId=pc-lorenzo"))
        {
            pendingReq.Headers.Add(ApiKeyAuthenticator.ApiKeyHeaderName, TestAgentLinkKey);
            var list = await (await client.SendAsync(pendingReq)).Content.ReadFromJsonAsync<List<AgentLinkWakeRecordDto>>();
            Assert.NotNull(list);
            Assert.Contains(list, item => item.Id == wakeId);
        }

        using (var statusReq = new HttpRequestMessage(HttpMethod.Get, "/api/device-status?deviceId=pc-lorenzo"))
        {
            statusReq.Headers.Add(ApiKeyAuthenticator.ApiKeyHeaderName, TestClientKey);
            var status = await (await client.SendAsync(statusReq)).Content.ReadFromJsonAsync<DevicePowerStatusDto>();
            Assert.NotNull(status);
            Assert.Equal("standby", status.State);
            Assert.Equal("pending_relay", status.LastWakeRequest?.Status);
        }

        // 4. PC reports resume ("PC tornato online") -> state online + wake auto-verified
        using (var resumeReq = new HttpRequestMessage(HttpMethod.Post, "/agentlink/reports"))
        {
            resumeReq.Headers.Add(ApiKeyAuthenticator.ApiKeyHeaderName, TestClientKey);
            resumeReq.Content = JsonContent.Create(new AgentLinkReportRequest(
                "pc-lorenzo", "power_state", "info", "PC tornato online", "PC tornato online dopo standby.", null, null));
            var res = await client.SendAsync(resumeReq);
            Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        }

        using (var statusAfterReq = new HttpRequestMessage(HttpMethod.Get, "/agentlink/device-status?deviceId=pc-lorenzo"))
        {
            statusAfterReq.Headers.Add(ApiKeyAuthenticator.ApiKeyHeaderName, TestAgentLinkKey);
            var status = await (await client.SendAsync(statusAfterReq)).Content.ReadFromJsonAsync<DevicePowerStatusDto>();
            Assert.NotNull(status);
            Assert.Equal("online", status.State);
            Assert.Equal("verified_online", status.LastWakeRequest?.Status);
            Assert.NotNull(status.LastWakeRequest?.VerifiedOnlineUtc);
        }

        // 5. AgentLink key cannot call client /api/device-status -> 403
        using (var forbiddenReq = new HttpRequestMessage(HttpMethod.Get, "/api/device-status"))
        {
            forbiddenReq.Headers.Add(ApiKeyAuthenticator.ApiKeyHeaderName, TestAgentLinkKey);
            var res = await client.SendAsync(forbiddenReq);
            Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
        }
    }

    [Fact]
    public void GuidedSettings_ContainWakeOnLanControls()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        string? repoRoot = null;
        for (int i = 0; i < 8 && dir is not null; i++)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Grail.slnx")))
            {
                repoRoot = dir.FullName;
                break;
            }

            dir = dir.Parent;
        }

        Assert.NotNull(repoRoot);
        string guidedXaml = File.ReadAllText(Path.Combine(repoRoot, "src", "Grail.App", "Views", "GuidedSettingsSectionView.xaml"));
        Assert.Contains("x:Name=\"WolTab\"", guidedXaml, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"WolMacBox\"", guidedXaml, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"CopyWolMacButton\"", guidedXaml, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"WolLocalIpBox\"", guidedXaml, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"WolStatusBadgeText\"", guidedXaml, StringComparison.Ordinal);
        Assert.Contains("BIOS/UEFI", guidedXaml, StringComparison.Ordinal);

        // Task 69: niente menu rapido; la voce sta nel catalogo Impostazioni.
        string catalog = File.ReadAllText(Path.Combine(repoRoot, "src", "Grail.Core", "Config", "SettingsNavigationCatalog.cs"));
        Assert.Contains("Key: \"wol\"", catalog, StringComparison.Ordinal);
    }

    private static WolBackendHarness CreateHarness()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "grail-wol-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        var config = new Dictionary<string, string?>
        {
            ["GRAIL_BACKEND_DB_PATH"] = Path.Combine(tempDir, "backend.db"),
            ["GRAIL_BACKEND_CLIENT_API_KEY"] = TestClientKey,
            ["GRAIL_BACKEND_AGENTLINK_API_KEY"] = TestAgentLinkKey,
            ["GRAIL_BACKEND_API_KEYS"] = string.Empty,
            ["GRAIL_BACKEND_REVOKED_KEY_IDS"] = string.Empty,
            ["GRAIL_BACKEND_RATE_LIMIT_PERMITS"] = "60",
            ["GRAIL_BACKEND_RATE_LIMIT_WINDOW_SECONDS"] = "60"
        };
        return new WolBackendHarness(tempDir, config);
    }

    private sealed class WolBackendHarness : WebApplicationFactory<BackendApiEntryPoint>
    {
        private readonly string _tempDir;
        private readonly Dictionary<string, string?> _config;

        public WolBackendHarness(string tempDir, Dictionary<string, string?> config)
        {
            _tempDir = tempDir;
            _config = config;
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Development");
            builder.ConfigureAppConfiguration((_, configBuilder) => configBuilder.AddInMemoryCollection(_config));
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
                // Best-effort temp cleanup.
            }
        }
    }
}
