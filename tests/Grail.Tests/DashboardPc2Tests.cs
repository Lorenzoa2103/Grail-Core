using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Grail.Backend.Models;
using Grail.Backend.Security;
using Grail.Core.AgentLink;
using Grail.Core.Config;
using Grail.Core.Integrations;
using Grail.Core.Policy;
using Grail.Core.Remote;
using Grail.Core.Security;
using Grail.Core.Storage;
using Grail.Core.Tools;
using Grail.Core.UiAutomation;
using Grail.Core.Vision;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;

namespace Grail.Tests;

public sealed class DashboardPc2Tests
{
    private const string TestClientKey = "test-pc2-client-key-0044-not-a-secret";
    private const string TestAgentLinkKey = "test-pc2-agentlink-key-0044-not-a-secret";

    [Fact]
    public void Pc2ScreenCrypto_RoundTripsAesGcm_AndRejectsWrongKeyOrTamperedAad()
    {
        byte[] samplePng = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3, 4, 5, 6];
        var capturedUtc = new DateTimeOffset(2026, 12, 17, 17, 30, 0, TimeSpan.Zero);

        (string nonce, string cipher, string tag) = Pc2ScreenCrypto.EncryptFrame(
            samplePng, TestClientKey, "primary-pc", 1, capturedUtc, "image/png", 800, 450);

        byte[] decrypted = Pc2ScreenCrypto.DecryptFrame(
            nonce, cipher, tag, TestClientKey, "primary-pc", 1, capturedUtc, "image/png", 800, 450);

        Assert.Equal(samplePng, decrypted);

        // Wrong key must fail authentication tag check.
        Assert.ThrowsAny<CryptographicException>(() =>
            Pc2ScreenCrypto.DecryptFrame(
                nonce, cipher, tag, "wrong-client-key", "primary-pc", 1, capturedUtc, "image/png", 800, 450));

        // Tampered AAD (sequence number changed) must fail authentication tag check.
        Assert.ThrowsAny<CryptographicException>(() =>
            Pc2ScreenCrypto.DecryptFrame(
                nonce, cipher, tag, TestClientKey, "primary-pc", 2, capturedUtc, "image/png", 800, 450));
    }

    [Fact]
    public async Task TailscaleService_ReportsHonestStatus_WhenNotInstalled_AndWhenConnected()
    {
        // 1. Not installed
        var absentRunner = new FakeTailscaleRunner(tailscaleExe: null, wingetExe: null);
        var serviceAbsent = new TailscaleService(absentRunner);
        TailscaleStatusSnapshot notInstalled = await serviceAbsent.CheckStatusAsync();
        Assert.False(notInstalled.IsInstalled);
        Assert.False(notInstalled.IsConnected);
        Assert.Equal(TailscaleConnectionState.NotInstalled, notInstalled.State);
        Assert.Contains("non è installato", notInstalled.Summary, StringComparison.OrdinalIgnoreCase);

        // 2. Guided install falls back to official download page when winget is missing
        TailscaleInstallResult fallbackInstall = await serviceAbsent.InstallGuidedAsync();
        Assert.True(fallbackInstall.IsSuccess);
        Assert.True(fallbackInstall.LaunchedExternalBrowser);
        Assert.Equal("official_download_page", fallbackInstall.Method);
        Assert.Equal(TailscaleService.OfficialDownloadUrl, absentRunner.OpenedDownloadUrl);

        // 3. Connected Tailscale with valid status JSON
        const string connectedJson = """
            {
              "BackendState": "Running",
              "Self": {
                "Online": true,
                "DNSName": "lorenzo-pc.tailnet-demo.ts.net."
              }
            }
            """;
        var connectedRunner = new FakeTailscaleRunner(
            tailscaleExe: @"C:\Program Files\Tailscale\tailscale.exe",
            wingetExe: null,
            commandOutput: new TailscaleCommandOutput(true, 0, connectedJson, string.Empty));
        var serviceConnected = new TailscaleService(connectedRunner);
        TailscaleStatusSnapshot connected = await serviceConnected.CheckStatusAsync();
        Assert.True(connected.IsInstalled);
        Assert.True(connected.IsConnected);
        Assert.Equal(TailscaleConnectionState.Connected, connected.State);
        Assert.Equal("lorenzo-pc.tailnet-demo.ts.net", connected.DeviceDnsName);

        // 4. Guided install via winget when available
        var wingetRunner = new FakeTailscaleRunner(
            tailscaleExe: null,
            wingetExe: @"C:\Windows\System32\winget.exe",
            commandOutput: new TailscaleCommandOutput(true, 0, "Successfully installed", string.Empty));
        var serviceWinget = new TailscaleService(wingetRunner);
        TailscaleInstallResult wingetInstall = await serviceWinget.InstallGuidedAsync();
        Assert.True(wingetInstall.IsSuccess);
        Assert.Equal("winget", wingetInstall.Method);
        Assert.Contains("Tailscale.Tailscale", wingetRunner.LastArguments);
    }

    [Fact]
    public async Task Pc2ScreenProjectionService_EnforcesOptIn_PrivacyPause_Deduplication_AndKillSwitch()
    {
        var killSwitch = new KillSwitch();
        var uploaded = new List<Pc2ScreenFrameUploadPayload>();
        var sensitivity = SensitiveScreenDetection.None;
        byte[] currentFrame = [0x89, 0x50, 0x4E, 0x47, 10, 20, 30, 40];

        var fakeUi = new FakeScreenUiBackend(() => currentFrame);
        await using var service = new Pc2ScreenProjectionService(
            fakeUi,
            sensitivityChecker: () => sensitivity,
            activeWindowTitleProvider: () => "Visual Studio",
            frameUploader: (payload, _) =>
            {
                uploaded.Add(payload);
                return Task.FromResult(new AgentLinkOperationResult(true, AgentLinkErrorKind.None, "OK"));
            },
            credentialsProvider: () => ("primary-pc", TestClientKey),
            killSwitch: killSwitch,
            autoStartLoop: false);

        // Off by default: never captures even if viewer lease is active.
        service.SetViewerLeaseActive(true);
        Assert.False(await service.CaptureAndPushOnceAsync());
        Assert.Empty(uploaded);

        // Enable opt-in: captures and encrypts first frame.
        service.SetEnabled(true);
        Assert.True(await service.CaptureAndPushOnceAsync());
        Assert.Single(uploaded);
        Assert.False(uploaded[0].PrivacyPaused);
        Assert.Equal(Pc2ScreenCrypto.CipherAlgorithm, uploaded[0].Algorithm);
        Assert.NotNull(uploaded[0].CiphertextBase64);

        // Identical frame: skipped by SHA-256 deduplication.
        Assert.False(await service.CaptureAndPushOnceAsync());
        Assert.Single(uploaded);

        // Sensitive screen (Task 39): sends privacy pause with ZERO pixels and ZERO title.
        sensitivity = new SensitiveScreenDetection(true, SensitiveReasonKind.PasswordField, "password");
        Assert.True(await service.CaptureAndPushOnceAsync());
        Assert.Equal(2, uploaded.Count);
        Assert.True(uploaded[1].PrivacyPaused);
        Assert.Null(uploaded[1].CiphertextBase64);
        Assert.Null(uploaded[1].ActiveWindowTitle);
        Assert.Equal(Pc2ScreenProjectionState.PausedPrivacy, service.Status.State);

        // Kill Switch: blocks immediately.
        sensitivity = SensitiveScreenDetection.None;
        currentFrame = [0x89, 0x50, 0x4E, 0x47, 99, 88, 77, 66];
        killSwitch.Engage();
        Assert.False(await service.CaptureAndPushOnceAsync());
        Assert.Equal(Pc2ScreenProjectionState.BlockedKillSwitch, service.Status.State);
    }

    [Fact]
    public async Task BackendPc2_ScreenLeaseAndEncryptedFrame_WipedOnPrivacyPauseAndStop_NeverPersisted()
    {
        using var harness = CreateBackendHarness();
        using var client = harness.CreateClient();

        // 1. Start screen lease -> returns lease_active=true
        using (var leaseReq = CreateClientRequest(HttpMethod.Post, "/api/pc2/screen/lease",
            new { device_id = "primary-pc", active = true, lease_seconds = 45 }))
        {
            HttpResponseMessage res = await client.SendAsync(leaseReq);
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
            Pc2ScreenStatusDto? status = await res.Content.ReadFromJsonAsync<Pc2ScreenStatusDto>();
            Assert.NotNull(status);
            Assert.True(status.LeaseActive);
        }

        // 2. PC uploads encrypted frame
        DateTimeOffset nowUtc = DateTimeOffset.UtcNow;
        byte[] rawPng = [0x89, 0x50, 0x4E, 0x47, 1, 2, 3, 4];
        (string nonce, string cipher, string tag) = Pc2ScreenCrypto.EncryptFrame(
            rawPng, TestClientKey, "primary-pc", 1, nowUtc, "image/png", 640, 360);

        var uploadPayload = new Pc2ScreenFrameUploadPayload(
            "primary-pc", 1, nowUtc, false, null, "Editor", "image/png", 640, 360,
            "abcdef012345", Pc2ScreenCrypto.CipherAlgorithm, nonce, cipher, tag);

        using (var upReq = CreateClientRequest(HttpMethod.Post, "/api/pc2/screen/frame", uploadPayload))
        {
            HttpResponseMessage upRes = await client.SendAsync(upReq);
            Assert.Equal(HttpStatusCode.OK, upRes.StatusCode);
        }

        // 3. Dashboard fetches encrypted frame and decrypts it
        using (var getReq = CreateClientRequest(HttpMethod.Get, "/api/pc2/screen/frame?deviceId=primary-pc"))
        {
            HttpResponseMessage getRes = await client.SendAsync(getReq);
            Assert.Equal(HttpStatusCode.OK, getRes.StatusCode);
            Pc2ScreenFrameResponseDto? frameRes = await getRes.Content.ReadFromJsonAsync<Pc2ScreenFrameResponseDto>();
            Assert.NotNull(frameRes);
            Assert.True(frameRes.FrameAvailable);
            Assert.False(frameRes.PrivacyPaused);
            Assert.NotNull(frameRes.Frame);

            byte[] plain = Pc2ScreenCrypto.DecryptFrame(
                frameRes.Frame.NonceBase64!, frameRes.Frame.CiphertextBase64!, frameRes.Frame.TagBase64!,
                TestClientKey, frameRes.Frame.DeviceId, frameRes.Frame.FrameSeq, frameRes.Frame.CapturedUtc,
                frameRes.Frame.ContentType, frameRes.Frame.Width, frameRes.Frame.Height);
            Assert.Equal(rawPng, plain);
        }

        // 4. PC sends privacy pause -> wipes previous pixels immediately
        var pausePayload = new Pc2ScreenFrameUploadPayload(
            "primary-pc", 2, nowUtc.AddSeconds(1), true, "Campo password attivo", null,
            "image/png", 0, 0, null, Pc2ScreenCrypto.CipherAlgorithm, null, null, null);
        using (var pauseReq = CreateClientRequest(HttpMethod.Post, "/api/pc2/screen/frame", pausePayload))
        {
            Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(pauseReq)).StatusCode);
        }

        using (var getPausedReq = CreateClientRequest(HttpMethod.Get, "/api/pc2/screen/frame?deviceId=primary-pc"))
        {
            Pc2ScreenFrameResponseDto? pausedRes = await (await client.SendAsync(getPausedReq)).Content.ReadFromJsonAsync<Pc2ScreenFrameResponseDto>();
            Assert.NotNull(pausedRes);
            Assert.True(pausedRes.PrivacyPaused);
            Assert.False(pausedRes.FrameAvailable);
            Assert.Null(pausedRes.Frame?.CiphertextBase64);
        }

        // 5. Dashboard stops lease -> wipes RAM frame immediately
        using (var stopReq = CreateClientRequest(HttpMethod.Post, "/api/pc2/screen/lease",
            new { device_id = "primary-pc", active = false }))
        {
            Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(stopReq)).StatusCode);
        }

        using (var getAfterStopReq = CreateClientRequest(HttpMethod.Get, "/api/pc2/screen/frame?deviceId=primary-pc"))
        {
            Pc2ScreenFrameResponseDto? afterStop = await (await client.SendAsync(getAfterStopReq)).Content.ReadFromJsonAsync<Pc2ScreenFrameResponseDto>();
            Assert.NotNull(afterStop);
            Assert.False(afterStop.LeaseActive);
            Assert.False(afterStop.FrameAvailable);
            Assert.Null(afterStop.Frame);
        }
    }

    [Fact]
    public async Task BackendPc2_ChatAndKillSwitch_WorkEndToEndOverSignedLongPolling()
    {
        using var harness = CreateBackendHarness();
        using var httpClient = harness.CreateClient();
        using var tempDir = new TempTestDirectory();

        var chatStore = new SqliteChatStore(Path.Combine(tempDir.Path, "grail-pc2.db"));
        var killSwitch = new KillSwitch();
        var policyEngine = new PolicyEngine(killSwitch);
        var registry = new ToolRegistry([new StubTool("get_system_status", ToolRiskLevel.ReadOnly, _ => "CPU 8%")]);

        var executor = new RemoteCommandExecutor(
            registry,
            policyEngine,
            chatStore,
            remoteChatHandler: (msg, _) => Task.FromResult(
                new Pc2RemoteChatReply(true, $"Risposta PC2 per: {msg}", "gemini-3.8-flash", ToolsExecutedCount: 1)));

        var configStore = new AgentLinkConfigStore(new PassthroughProtector(), tempDir.Path, _ => null);
        configStore.SaveSettings(new AgentLinkSettings(true, httpClient.BaseAddress!.ToString(), "primary-pc", 60, true));
        configStore.SaveApiKey(TestClientKey);

        await using var bridge = new AgentLinkBridgeService(
            configStore,
            new HttpAgentLinkTransport(httpClient),
            policyEngine,
            chatStore,
            remoteCommandExecutor: executor,
            longPollWaitSeconds: 10);

        // 1. Telemetry upload (rejects IPv4s, accepts clean metadata)
        var badTelemetry = new Pc2TelemetryPayload(
            "primary-pc", true, DateTimeOffset.UtcNow, 0, "IP locale 192.168.1.10",
            true, 0, "OK", "watching", null, false, false, false, false, false, "NotInstalled", "Non installato", DateTimeOffset.UtcNow);
        using (var badTelReq = CreateClientRequest(HttpMethod.Post, "/api/pc2/telemetry", badTelemetry))
        {
            Assert.Equal(HttpStatusCode.BadRequest, (await httpClient.SendAsync(badTelReq)).StatusCode);
        }

        var goodTelemetry = badTelemetry with { ObserverSummary = "Tutto regolare" };
        using (var goodTelReq = CreateClientRequest(HttpMethod.Post, "/api/pc2/telemetry", goodTelemetry))
        {
            Assert.Equal(HttpStatusCode.OK, (await httpClient.SendAsync(goodTelReq)).StatusCode);
        }

        // 2. End-to-end PC2 Chat over signed long polling
        Task<AgentLinkLongPollResult> pollChatTask = bridge.RunLongPollOnceAsync(waitSeconds: 10, triggerSource: "test");
        await Task.Delay(80);

        using (var chatReq = CreateClientRequest(HttpMethod.Post, "/api/pc2/chat",
            new { device_id = "primary-pc", message = "Come sta il disco?", wait_seconds = 5 }))
        {
            HttpResponseMessage chatRes = await httpClient.SendAsync(chatReq);
            Assert.Equal(HttpStatusCode.Created, chatRes.StatusCode);
            RemoteCommandRecordDto? chatCmd = await chatRes.Content.ReadFromJsonAsync<RemoteCommandRecordDto>();
            Assert.NotNull(chatCmd);
            Assert.Equal("completed", chatCmd.Status);
            Assert.Contains("Risposta PC2 per: Come sta il disco?", chatCmd.DashboardDetail);
            Assert.Contains("gemini-3.8-flash", chatCmd.DashboardDetail);
        }
        Assert.True((await pollChatTask).IsSuccess);

        // 3. End-to-end PC2 Kill Switch engages local Kill Switch on PC
        Assert.False(killSwitch.IsEngaged);
        Task<AgentLinkLongPollResult> pollKsTask = bridge.RunLongPollOnceAsync(waitSeconds: 10, triggerSource: "test");
        await Task.Delay(80);

        using (var ksReq = CreateClientRequest(HttpMethod.Post, "/api/pc2/killswitch",
            new { device_id = "primary-pc", reason = "Emergenza test" }))
        {
            HttpResponseMessage ksRes = await httpClient.SendAsync(ksReq);
            Assert.Equal(HttpStatusCode.OK, ksRes.StatusCode);
            Pc2KillSwitchResponseDto? ksDto = await ksRes.Content.ReadFromJsonAsync<Pc2KillSwitchResponseDto>();
            Assert.NotNull(ksDto);
            Assert.True(ksDto.KillSwitchRequested);
            Assert.True(ksDto.ScreenCleared);
        }

        await pollKsTask;
        Assert.True(killSwitch.IsEngaged);

        // 4. Overview reflects telemetry and recent commands
        using (var ovReq = CreateClientRequest(HttpMethod.Get, "/api/pc2/overview?deviceId=primary-pc"))
        {
            HttpResponseMessage ovRes = await httpClient.SendAsync(ovReq);
            Assert.Equal(HttpStatusCode.OK, ovRes.StatusCode);
            Pc2OverviewDto? overview = await ovRes.Content.ReadFromJsonAsync<Pc2OverviewDto>();
            Assert.NotNull(overview);
            Assert.NotNull(overview.Telemetry);
            Assert.True(overview.Telemetry.KillSwitchEngaged);
            Assert.True(overview.RemoteStatus.RecentCommands.Count >= 2);
        }
    }

    private static HttpRequestMessage CreateClientRequest(HttpMethod method, string path, object? body = null)
    {
        var req = new HttpRequestMessage(method, path);
        req.Headers.Add(ApiKeyAuthenticator.ApiKeyHeaderName, TestClientKey);
        if (body is not null)
        {
            req.Content = JsonContent.Create(body);
        }
        return req;
    }

    private static BackendTestHarness CreateBackendHarness() => new();

    private sealed class BackendTestHarness : IDisposable
    {
        private readonly TempTestDirectory _dir = new();
        private readonly WebApplicationFactory<BackendApiEntryPoint> _factory;

        public BackendTestHarness()
        {
            string dbPath = Path.Combine(_dir.Path, "backend-pc2.db");
            _factory = new WebApplicationFactory<BackendApiEntryPoint>()
                .WithWebHostBuilder(builder =>
                {
                    builder.UseEnvironment("Development");
                    builder.ConfigureAppConfiguration((_, cfg) =>
                    {
                        cfg.AddInMemoryCollection(new Dictionary<string, string?>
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
            _dir.Dispose();
        }
    }

    private sealed class PassthroughProtector : IByteProtector
    {
        public byte[] Protect(byte[] plaintextBytes) => plaintextBytes.ToArray();
        public byte[] Unprotect(byte[] protectedBytes) => protectedBytes.ToArray();
    }

    private sealed class StubTool(string name, ToolRiskLevel riskLevel, Func<JsonElement, string> handler) : IAgentTool
    {
        public ToolDefinition Definition { get; } = new(
            name,
            $"Stub {name}",
            riskLevel,
            JsonDocument.Parse("""{"type":"object","properties":{}}""").RootElement.Clone());

        public Task<ToolExecutionResult> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken = default)
            => Task.FromResult(new ToolExecutionResult(true, handler(arguments)));
    }

    private sealed class FakeTailscaleRunner(
        string? tailscaleExe,
        string? wingetExe,
        TailscaleCommandOutput? commandOutput = null) : ITailscaleProcessRunner
    {
        public IReadOnlyList<string> LastArguments { get; private set; } = [];
        public string? OpenedDownloadUrl { get; private set; }

        public string? FindTailscaleExecutable() => tailscaleExe;
        public string? FindWingetExecutable() => wingetExe;

        public Task<TailscaleCommandOutput> RunAsync(string fileName, IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken cancellationToken)
        {
            LastArguments = arguments;
            return Task.FromResult(commandOutput ?? new TailscaleCommandOutput(false, -1, string.Empty, "not found"));
        }

        public bool OpenDownloadPage(string url)
        {
            OpenedDownloadUrl = url;
            return true;
        }
    }

    private sealed class FakeScreenUiBackend(Func<byte[]> bytesProvider) : IUiAutomationBackend
    {
        public IReadOnlyList<UiWindowInfo> ListWindows(string? titleFilter, string? processFilter, int maxWindows) => [];
        public UiWindowInfo? GetWindowInfo(long windowHandle) => null;
        public UiBackendTreeSnapshot InspectWindowTree(long windowHandle, int maxDepth, int maxNodes)
            => new(null, [], false);
        public UiBackendActionResult ClickControl(long windowHandle, UiControlSelector selector)
            => new(false, UiAutomationOutcome.FailedBackendError, null, "NotUsed");
        public UiBackendActionResult SetControlText(long windowHandle, UiControlSelector selector, string text)
            => new(false, UiAutomationOutcome.FailedBackendError, null, "NotUsed");
        public UiBackendScreenshotData CaptureScreenshot(long? windowHandle, int maxWidth, int maxHeight)
            => new(true, UiAutomationOutcome.Succeeded, bytesProvider().ToArray(), 640, 360, "test", "OK");
        public UiBackendActionResult ExecuteFallbackAction(long windowHandle, UiFallbackActionKind action, int? x, int? y, string? text)
            => new(false, UiAutomationOutcome.FailedBackendError, null, "NotUsed");
    }

    private sealed class TempTestDirectory : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(),
            "GrailPc2Tests_" + Guid.NewGuid().ToString("N"));

        public TempTestDirectory() => Directory.CreateDirectory(Path);

        public void Dispose()
        {
            try { Directory.Delete(Path, recursive: true); } catch { /* ignore */ }
        }
    }
}
