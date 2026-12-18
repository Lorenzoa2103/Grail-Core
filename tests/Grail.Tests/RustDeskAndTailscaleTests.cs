using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using Grail.Core.AgentLink;
using Grail.Core.Config;
using Grail.Core.Integrations;
using Grail.Core.Policy;
using Grail.Core.Remote;
using Grail.Core.Tools;

namespace Grail.Tests;

public sealed class RustDeskAndTailscaleTests : IDisposable
{
    private readonly string _tempDir;
    private readonly IByteProtector _protector = new PassThroughTestProtector();

    public RustDeskAndTailscaleTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "grail-t47-tests-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(_tempDir);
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
            // Ignore cleanup errors.
        }
    }

    [Fact]
    public void RustDeskConfigStore_ProtectsAndValidatesPassword()
    {
        var store = new RustDeskConfigStore(_protector, _tempDir);
        Assert.False(store.HasPermanentPassword());

        Assert.False(store.ValidatePassword("short").IsValid);
        Assert.False(store.ValidatePassword("has space 123").IsValid);
        Assert.True(store.ValidatePassword("ValidPass!2026").IsValid);

        store.SavePermanentPassword("ValidPass!2026");
        Assert.True(store.HasPermanentPassword());
        Assert.Equal("ValidPass!2026", store.LoadPermanentPassword());

        string generated = RustDeskConfigStore.GenerateStrongPassword(16);
        Assert.Equal(16, generated.Length);
        Assert.True(store.ValidatePassword(generated).IsValid);

        store.ClearPermanentPassword();
        Assert.False(store.HasPermanentPassword());
        Assert.Null(store.LoadPermanentPassword());
    }

    [Fact]
    public void RustDeskConfigStore_ValidatesServerHosts()
    {
        Assert.False(RustDeskConfigStore.ValidateServerHost("", "ID", required: true).IsValid);
        Assert.True(RustDeskConfigStore.ValidateServerHost("", "Relay", required: false).IsValid);
        Assert.False(RustDeskConfigStore.ValidateServerHost("https://example.com", "ID", required: true).IsValid);
        Assert.False(RustDeskConfigStore.ValidateServerHost("host/path", "ID", required: true).IsValid);
        Assert.True(RustDeskConfigStore.ValidateServerHost("rustdesk.example.com:21116", "ID", required: true).IsValid);
    }

    [Fact]
    public async Task RustDeskService_ReportsNotInstalledAndInstallsViaWingetOrFallback()
    {
        var runner = new FakeRustDeskRunner { ExePath = null, WingetPath = null };
        var ks = new KillSwitch();
        await using var service = new RustDeskService(new RustDeskConfigStore(_protector, _tempDir), ks, runner);

        RustDeskStatusSnapshot snap = await service.CheckStatusAsync();
        Assert.False(snap.IsInstalled);
        Assert.Equal(RustDeskState.NotInstalled, snap.State);

        RustDeskOperationResult fallback = await service.InstallGuidedAsync();
        Assert.True(fallback.IsSuccess);
        Assert.True(fallback.LaunchedExternalBrowser);
        Assert.Equal(RustDeskService.OfficialDownloadUrl, runner.LastOpenedUrl);

        runner.WingetPath = @"C:\winget.exe";
        runner.OnRun = (exe, args) =>
        {
            if (args.Contains("RustDesk.RustDesk"))
            {
                runner.ExePath = @"C:\Program Files\RustDesk\rustdesk.exe";
                return new RustDeskCommandOutput(true, 0, "Installed", string.Empty);
            }

            return new RustDeskCommandOutput(true, 0, "123456789", string.Empty);
        };

        RustDeskOperationResult wingetRes = await service.InstallGuidedAsync();
        Assert.True(wingetRes.IsSuccess);
        Assert.Equal("winget", wingetRes.Method);
        Assert.True(service.LastKnownStatus?.IsInstalled);
    }

    [Fact]
    public async Task RustDeskService_LifecyclePasswordNeverLeakedAndKillSwitchStops()
    {
        var runner = new FakeRustDeskRunner
        {
            ExePath = @"C:\Program Files\RustDesk\rustdesk.exe",
            OnRun = (_, args) =>
            {
                if (args.Contains("--get-id"))
                {
                    return new RustDeskCommandOutput(true, 0, "987 654 321\r\n", string.Empty);
                }

                return new RustDeskCommandOutput(true, 0, string.Empty, string.Empty);
            }
        };
        var ks = new KillSwitch();
        var store = new RustDeskConfigStore(_protector, _tempDir);
        await using var service = new RustDeskService(store, ks, runner);

        RustDeskOperationResult pwdRes = await service.ApplyPermanentPasswordAsync("SuperSecret!99");
        Assert.True(pwdRes.IsSuccess);

        RustDeskOperationResult startRes = await service.SetEnabledAsync(true);
        Assert.True(startRes.IsSuccess);
        Assert.True(runner.ProcessRunning);

        RustDeskStatusSnapshot? snap = service.LastKnownStatus;
        Assert.NotNull(snap);
        Assert.Equal("987654321", snap!.DeviceId);
        Assert.True(snap.HasPermanentPassword);
        Assert.DoesNotContain("SuperSecret!99", snap.ToString(), StringComparison.Ordinal);

        ks.Engage();
        Assert.False(runner.ProcessRunning);

        RustDeskOperationResult blockedStart = await service.StartAsync();
        Assert.False(blockedStart.IsSuccess);
        Assert.Equal("blocked_kill_switch", blockedStart.Method);
    }

    [Theory]
    [InlineData("100.64.0.1", true)]
    [InlineData("100.100.100.100", true)]
    [InlineData("100.127.255.254", true)]
    [InlineData("100.63.255.255", false)]
    [InlineData("100.128.0.1", false)]
    [InlineData("192.168.1.10", false)]
    [InlineData("10.0.0.5", false)]
    [InlineData("127.0.0.1", false)]
    [InlineData("8.8.8.8", false)]
    public void TailscaleService_IsTailscaleCgnatIpv4_MatchesRfc6598(string ip, bool expected)
    {
        Assert.Equal(expected, TailscaleService.IsTailscaleCgnatIpv4(IPAddress.Parse(ip)));
    }

    [Fact]
    public void TailscaleService_TryParseStatusJson_ExtractsCgnatIpv4AndDns()
    {
        const string json = """
        {
          "BackendState": "Running",
          "Self": {
            "Online": true,
            "DNSName": "hplorenzo7.tail1234.ts.net.",
            "TailscaleIPs": ["100.88.12.34", "fd7a:115c:a1e0::1"]
          }
        }
        """;

        bool ok = TailscaleService.TryParseStatusJson(json, out string state, out bool online, out string? dns, out string? ipv4);
        Assert.True(ok);
        Assert.Equal("Running", state);
        Assert.True(online);
        Assert.Equal("hplorenzo7.tail1234.ts.net", dns);
        Assert.Equal("100.88.12.34", ipv4);
    }

    [Fact]
    public async Task TailscaleDirectServer_FailClosedBindAuthAndCommandExecution()
    {
        const string apiKey = "test-secret-api-key-12345";
        var ks = new KillSwitch();
        var registry = new ToolRegistry([new EchoReadOnlyTool()]);
        var policy = new PolicyEngine(ks);
        var executor = new RemoteCommandExecutor(registry, policy);

        await using var server = new TailscaleDirectServer(
            executor,
            credentialsProvider: () => ("test-pc", apiKey),
            telemetryProvider: () => new Pc2TelemetryPayload(
                "test-pc", false, null, 0, "ok", false, 0, "ok", "off", null, false, false, false, true, true, "Running", "ok", DateTimeOffset.UtcNow),
            allowedOriginsProvider: () => ["https://grail.pages.dev"],
            screenLeaseChanged: _ => { },
            killSwitch: ks);

        // 1. Refuses non-Tailscale LAN IP fail-closed.
        TailscaleDirectServerStatus badBind = await server.StartAsync("192.168.1.50", 18470, null);
        Assert.False(badBind.IsRunning);

        // 2. Start on ephemeral loopback port for test verification.
        TailscaleDirectServerStatus started = await server.StartForTestsAsync("127.0.0.1", 0);
        Assert.True(started.IsRunning);
        Assert.NotNull(started.DirectHttpUrlForLocal);

        using var http = new HttpClient { BaseAddress = new Uri(started.DirectHttpUrlForLocal!) };

        // 3. /health works without key.
        HttpResponseMessage healthRes = await http.GetAsync("/health");
        Assert.Equal(HttpStatusCode.OK, healthRes.StatusCode);

        // 4. Query-string key is forbidden (400).
        HttpResponseMessage queryKeyRes = await http.GetAsync($"/api/pc2/overview?api_key={apiKey}");
        Assert.Equal(HttpStatusCode.BadRequest, queryKeyRes.StatusCode);

        // 5. Missing header -> 401.
        HttpResponseMessage noKeyRes = await http.GetAsync("/api/pc2/overview");
        Assert.Equal(HttpStatusCode.Unauthorized, noKeyRes.StatusCode);

        // 6. Wrong header -> 401.
        using var badReq = new HttpRequestMessage(HttpMethod.Get, "/api/pc2/overview");
        badReq.Headers.Add("X-Api-Key", "wrong-key");
        HttpResponseMessage wrongKeyRes = await http.SendAsync(badReq);
        Assert.Equal(HttpStatusCode.Unauthorized, wrongKeyRes.StatusCode);

        // 7. Valid header -> executes read-only tool through RemoteCommandExecutor.
        using var cmdReq = new HttpRequestMessage(HttpMethod.Post, "/agentlink/commands");
        cmdReq.Headers.Add("X-Api-Key", apiKey);
        cmdReq.Content = JsonContent.Create(new { tool_name = "echo_test", arguments = new { } });
        HttpResponseMessage cmdRes = await http.SendAsync(cmdReq);
        Assert.Equal(HttpStatusCode.OK, cmdRes.StatusCode);
        string cmdJson = await cmdRes.Content.ReadAsStringAsync();
        Assert.Contains("completed", cmdJson, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("tailscale_direct", cmdJson, StringComparison.OrdinalIgnoreCase);

        // 8. Stop releases listener completely.
        await server.StopAsync();
        Assert.False(server.IsRunning);
    }

    [Fact]
    public async Task TailscaleRouteCoordinator_OneActiveRouteAtATimeWithTransparentFallback()
    {
        var ks = new KillSwitch();
        var registry = new ToolRegistry([new EchoReadOnlyTool()]);
        var executor = new RemoteCommandExecutor(registry, new PolicyEngine(ks));

        var tsRunner = new FakeTailscaleRunner { Connected = true };
        var tsService = new TailscaleService(tsRunner);
        var store = new TailscaleDirectConfigStore(_tempDir);
        store.SaveSettings(new TailscaleDirectSettings(Enabled: true, Port: 0, PreferDirectWhenAvailable: true));

        bool renderPollingActive = false;
        await using var server = new TailscaleDirectServer(
            executor,
            () => ("test-pc", "key-123"),
            () => new Pc2TelemetryPayload("test-pc", false, null, 0, "ok", false, 0, "ok", "off", null, false, false, false, true, true, "Running", "ok", DateTimeOffset.UtcNow),
            () => Array.Empty<string>(),
            _ => { },
            ks);

        await using var coordinator = new TailscaleRouteCoordinator(
            tsService,
            server,
            store,
            isRenderPollingEnabled: () => true,
            startRenderPolling: () => renderPollingActive = true,
            stopRenderPolling: () => renderPollingActive = false,
            killSwitch: ks,
            useTestLoopbackBind: true);

        // Connected -> TailscaleDirect active, Render polling STAYS ON (fix-4):
        // è il canale comandi Muse e il fallback; spegnerlo lasciava lo
        // stato arancione a ogni avvio finché l'utente non ritoccava il toggle.
        RemoteRouteStatusSnapshot s1 = await coordinator.ReconcileAsync();
        Assert.Equal(ActiveRemoteRoute.TailscaleDirect, s1.ActiveRoute);
        Assert.True(server.IsRunning);
        Assert.True(renderPollingActive);
        Assert.False(s1.RenderPollingPausedByDirect);

        // Tailscale drops -> Direct server stopped (0 RAM), Render polling resumed transparently.
        tsRunner.Connected = false;
        RemoteRouteStatusSnapshot s2 = await coordinator.ReconcileAsync();
        Assert.Equal(ActiveRemoteRoute.RenderCloudFallback, s2.ActiveRoute);
        Assert.False(server.IsRunning);
        Assert.True(renderPollingActive);
    }

    [Fact]
    public async Task TailscaleService_EnsureServeHttps_DoesNotStealOccupied443()
    {
        var runner = new FakeServeRunner();
        var service = new TailscaleService(runner);

        TailscaleServeResult result = await service.EnsureServeHttpsAsync(18470);

        Assert.True(result.IsSuccess);
        Assert.Equal(8443, result.HttpsPort);
        Assert.Contains(runner.Commands, c => c.Contains("--https=8443"));
        Assert.DoesNotContain(runner.Commands, c => c.Contains("--https=443 http"));
    }

    [Fact]
    public void TailscaleDirectSettings_EnabledMigratesLoopbackServeOn()
    {
        var normalized = TailscaleDirectConfigStore.Normalize(
            new TailscaleDirectSettings(Enabled: true, AllowLoopbackForServe: false));
        Assert.True(normalized.AllowLoopbackForServe);
    }

    private sealed class FakeServeRunner : ITailscaleProcessRunner
    {
        public List<string> Commands { get; } = [];
        public string? FindTailscaleExecutable() => @"C:\Program Files\Tailscale\tailscale.exe";
        public string? FindWingetExecutable() => null;
        public bool OpenDownloadPage(string url) => true;
        public Task<TailscaleCommandOutput> RunAsync(string fileName, IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken cancellationToken)
        {
            Commands.Add(string.Join(' ', arguments));
            string stdout = arguments.Contains("status")
                ? Commands.Any(c => c.Contains("--https=8443"))
                    ? """{"Web":{"pc.tail.ts.net:443":{"Handlers":{"/":{"Proxy":"http://127.0.0.1:9999"}}},"pc.tail.ts.net:8443":{"Handlers":{"/":{"Proxy":"http://127.0.0.1:18470"}}}}}"""
                    : """{"Web":{"pc.tail.ts.net:443":{"Handlers":{"/":{"Proxy":"http://127.0.0.1:9999"}}}}}"""
                : string.Empty;
            return Task.FromResult(new TailscaleCommandOutput(true, 0, stdout, string.Empty));
        }
    }

    private sealed class PassThroughTestProtector : IByteProtector
    {
        public byte[] Protect(byte[] plaintext) => [.. plaintext];
        public byte[] Unprotect(byte[] ciphertext) => [.. ciphertext];
    }

    private sealed class FakeRustDeskRunner : IRustDeskProcessRunner
    {
        public string? ExePath { get; set; }
        public string? WingetPath { get; set; }
        public bool ProcessRunning { get; set; }
        public string? LastOpenedUrl { get; private set; }
        public Func<string, IReadOnlyList<string>, RustDeskCommandOutput>? OnRun { get; set; }

        public string? FindRustDeskExecutable() => ExePath;
        public string? FindWingetExecutable() => WingetPath;
        public bool IsRustDeskProcessRunning() => ProcessRunning;
        public Task<bool> IsRustDeskServiceRunningAsync(CancellationToken cancellationToken) => Task.FromResult(false);

        public Task<RustDeskCommandOutput> RunAsync(string fileName, IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken cancellationToken) =>
            Task.FromResult(OnRun?.Invoke(fileName, arguments) ?? new RustDeskCommandOutput(true, 0, string.Empty, string.Empty));

        public bool StartDetached(string fileName, IReadOnlyList<string> arguments)
        {
            ProcessRunning = true;
            return true;
        }

        public (int StoppedCount, bool RemainingElevated) StopUserProcesses()
        {
            int count = ProcessRunning ? 1 : 0;
            ProcessRunning = false;
            return (count, false);
        }

        public bool OpenUrl(string url)
        {
            LastOpenedUrl = url;
            return true;
        }
    }

    private sealed class FakeTailscaleRunner : ITailscaleProcessRunner
    {
        public bool Connected { get; set; }
        public string? FindTailscaleExecutable() => @"C:\Program Files\Tailscale\tailscale.exe";
        public string? FindWingetExecutable() => null;
        public bool OpenDownloadPage(string url) => true;

        public Task<TailscaleCommandOutput> RunAsync(string fileName, IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken cancellationToken)
        {
            string json = Connected
                ? """{"BackendState":"Running","Self":{"Online":true,"DNSName":"pc.tail.ts.net.","TailscaleIPs":["100.64.1.2"]}}"""
                : """{"BackendState":"Stopped","Self":{"Online":false,"DNSName":"pc.tail.ts.net.","TailscaleIPs":[]}}""";
            return Task.FromResult(new TailscaleCommandOutput(true, 0, json, string.Empty));
        }
    }

    private sealed class EchoReadOnlyTool : IAgentTool
    {
        public ToolDefinition Definition { get; } = new(
            "echo_test",
            "Test read-only tool",
            ToolRiskLevel.ReadOnly,
            JsonDocument.Parse("""{"type":"object","properties":{}}""").RootElement.Clone());

        public Task<ToolExecutionResult> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ToolExecutionResult(true, """{"pong":true}"""));
    }
}
