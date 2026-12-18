using System.Net;
using System.Net.Http.Json;
using Grail.Backend.Models;
using Grail.Backend.Security;
using Grail.Core.AgentLink;
using Grail.Core.Config;
using Grail.Core.Integrations;
using Grail.Core.Policy;
using Grail.Core.Snapshot;
using Grail.Core.Storage;
using Grail.Core.Sync;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;

namespace Grail.Tests;

public sealed class Task54ReportDashboardTests : IDisposable
{
    private const string TestClientKey = "test-t54-client-key-0001-not-real";
    private const string TestMuseKey = "test-t54-muse-key-0002-not-real";
    private const string TestPassphrase = "t54-recovery-passphrase-test-only";

    private readonly string _tempDir;
    private readonly IByteProtector _protector = new PassThroughTestProtector();

    public Task54ReportDashboardTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "grail-t54-tests-" + Guid.NewGuid().ToString("N")[..8]);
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
            // Ignore temp cleanup errors.
        }
    }

    [Fact]
    public async Task TryEncryptSnapshotForBackend_WorksWithoutGitHubEnabled_AndUploadsIdempotentlyToBackend()
    {
        string snapshotsDir = Path.Combine(_tempDir, "snapshots");
        string syncDir = Path.Combine(_tempDir, "sync");
        string agentLinkDir = Path.Combine(_tempDir, "agentlink");
        var chatStore = new SqliteChatStore(Path.Combine(_tempDir, "grail.db"));

        var snapshotService = new SystemSnapshotService(new StubSnapshotCollector(), chatStore, snapshotsDir);
        SnapshotGenerationResult snapRes = await snapshotService.CaptureAndSaveAsync("report_view");
        Assert.True(snapRes.IsSuccess, snapRes.ErrorMessage);

        var syncConfigStore = new ReportSyncConfigStore(_protector, syncDir);
        // GitHub sync deliberately disabled (default).
        var syncService = new EncryptedReportSyncService(
            syncConfigStore,
            new OfflineSyncQueueStore(Path.Combine(syncDir, "queue")),
            new NoOpSyncTransport(),
            chatStore);

        // Missing recovery passphrase -> honest error code.
        BackendReportEncryptionResult missingPass = await syncService
            .TryEncryptSnapshotForBackendAsync(snapshotService, snapRes.SnapshotId);
        Assert.False(missingPass.IsReady);
        Assert.Equal("missing_recovery_passphrase", missingPass.ErrorCode);

        // Save recovery passphrase ONLY (GitHub sync remains disabled).
        syncService.SetRecoveryPassphrase(TestPassphrase, EncryptedReportFormat.MinKdfIterations, "test");
        BackendReportEncryptionResult encrypted = await syncService
            .TryEncryptSnapshotForBackendAsync(snapshotService, snapRes.SnapshotId);
        Assert.True(encrypted.IsReady, encrypted.ErrorMessage);
        Assert.NotNull(encrypted.Envelope);

        // End-to-end upload to real ASP.NET Core backend + dashboard API verification.
        using WebApplicationFactory<BackendApiEntryPoint> backend = CreateBackendHarness();
        using HttpClient httpClient = backend.CreateClient();
        string baseUrl = httpClient.BaseAddress!.ToString().TrimEnd('/');

        var agentLinkStore = new AgentLinkConfigStore(_protector, agentLinkDir, _ => null);
        agentLinkStore.SaveApiKey(TestClientKey);
        agentLinkStore.SaveSettings(new AgentLinkSettings(
            Enabled: true,
            BackendBaseUrl: baseUrl,
            DeviceId: "lorenzo-custom-pc"));

        var policy = new PolicyEngine(new KillSwitch(), new StubConfirmHandler());
        await using var bridge = new AgentLinkBridgeService(
            agentLinkStore,
            new HttpAgentLinkTransport(httpClient),
            policy,
            chatStore);

        AgentLinkOperationResult upload1 = await bridge.SendEncryptedReportAsync(encrypted.Envelope!, "report_view");
        Assert.True(upload1.IsSuccess, upload1.Message);
        Assert.Equal(201, upload1.HttpStatusCode);

        // Re-uploading the exact same envelope must be idempotent (no duplicate row).
        AgentLinkOperationResult upload2 = await bridge.SendEncryptedReportAsync(encrypted.Envelope!, "report_view");
        Assert.True(upload2.IsSuccess, upload2.Message);

        using var listReq = new HttpRequestMessage(HttpMethod.Get, "/api/reports");
        listReq.Headers.Add(ApiKeyAuthenticator.ApiKeyHeaderName, TestClientKey);
        HttpResponseMessage listRes = await httpClient.SendAsync(listReq);
        Assert.Equal(HttpStatusCode.OK, listRes.StatusCode);
        List<EncryptedReportMetadataDto>? listed = await listRes.Content.ReadFromJsonAsync<List<EncryptedReportMetadataDto>>();
        Assert.NotNull(listed);
        Assert.Single(listed);
        Assert.Equal("lorenzo-custom-pc", listed[0].DeviceId);

        // PC2 overview without explicit deviceId still surfaces latest_report fallback.
        using var ovReq = new HttpRequestMessage(HttpMethod.Get, "/api/pc2/overview");
        ovReq.Headers.Add(ApiKeyAuthenticator.ApiKeyHeaderName, TestClientKey);
        HttpResponseMessage ovRes = await httpClient.SendAsync(ovReq);
        Assert.Equal(HttpStatusCode.OK, ovRes.StatusCode);
        Pc2OverviewDto? overview = await ovRes.Content.ReadFromJsonAsync<Pc2OverviewDto>();
        Assert.NotNull(overview);
        Assert.NotNull(overview.LatestReport);
        Assert.Equal(listed[0].Id, overview.LatestReport!.Id);

        // Client-side decrypt check with recovery passphrase.
        using var getReq = new HttpRequestMessage(HttpMethod.Get, $"/api/reports/{listed[0].Id}");
        getReq.Headers.Add(ApiKeyAuthenticator.ApiKeyHeaderName, TestClientKey);
        EncryptedReportRecordDto? record = await (await httpClient.SendAsync(getReq)).Content.ReadFromJsonAsync<EncryptedReportRecordDto>();
        Assert.NotNull(record);
        ReportRestoreResult decrypted = ReportCryptoEngine.DecryptAndVerify(record.Envelope, TestPassphrase);
        Assert.True(decrypted.IsSuccess, decrypted.ErrorMessage);
        Assert.Equal(snapRes.SnapshotId, decrypted.Snapshot!.SnapshotId);
    }

    [Fact]
    public void SummaryAndBridgeMessages_IncludeOkOutcome_AndUseGenericMuseName()
    {
        var okSnapshot = new SystemSnapshot(
            SchemaVersion: "1.0",
            SnapshotId: "snap-ok-01",
            CapturedUtc: DateTimeOffset.UtcNow,
            AppVersion: "0.1.0",
            Redacted: true,
            Hardware: new HardwareSnapshot("CPU", "X64", 8, 16384, 8192, []),
            WindowsBuild: new WindowsBuildSnapshot("Windows 11", "24H2", "10.0.26100", "26100", "10.0.26100", 1, "X64", 10),
            Drivers: [],
            InstalledApps: [],
            Services: [],
            Network: [],
            Disks: [],
            RecentErrors: []);

        (_, string summary, _, _) = AgentLinkOutboundGuard.BuildRedactedSnapshotSummary(okSnapshot);
        Assert.Contains("tutto ok", summary, StringComparison.OrdinalIgnoreCase);

        string repoRoot = FindRepoRoot();
        string[] task54Files =
        [
            Path.Combine(repoRoot, "src", "Grail.App", "Views", "ReportSectionView.xaml"),
            Path.Combine(repoRoot, "src", "Grail.App", "Views", "AgentLinkSectionView.xaml"),
            Path.Combine(repoRoot, "src", "Grail.App", "Views", "RemoteAccessControl.xaml"),
            Path.Combine(repoRoot, "src", "Grail.Core", "AgentLink", "AgentLinkBridgeService.cs"),
            Path.Combine(repoRoot, "src", "Grail.Backend", "Program.cs"),
            Path.Combine(repoRoot, "src", "Grail.Backend", "Security", "RemoteCommandSignalHub.cs")
        ];

        foreach (string file in task54Files)
        {
            string content = File.ReadAllText(file);
            Assert.DoesNotContain("Adolf", content, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Muser", content, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task RustDeskService_OpenAppAndOfficialMobileLinks_BehaveSafely()
    {
        var runner = new FakeRustDeskRunner { ExePath = @"C:\Program Files\RustDesk\rustdesk.exe" };
        var killSwitch = new KillSwitch();
        await using var service = new RustDeskService(new RustDeskConfigStore(_protector, _tempDir), killSwitch, runner);

        RustDeskOperationResult openRes = await service.OpenAppAsync();
        Assert.True(openRes.IsSuccess);
        Assert.Equal("app_opened", openRes.Method);
        Assert.Equal(@"C:\Program Files\RustDesk\rustdesk.exe", runner.LastStartedExe);

        Assert.True(service.OpenOfficialMobileLink(RustDeskService.OfficialAndroidApkReleasesUrl));
        Assert.Equal(RustDeskService.OfficialAndroidApkReleasesUrl, runner.LastOpenedUrl);
        Assert.True(service.OpenOfficialMobileLink(RustDeskService.OfficialIosAppStoreUrl));
        Assert.Equal(RustDeskService.OfficialIosAppStoreUrl, runner.LastOpenedUrl);
        Assert.False(service.OpenOfficialMobileLink("https://untrusted.example.invalid/rustdesk.apk"));

        killSwitch.Engage();
        RustDeskOperationResult blocked = await service.OpenAppAsync();
        Assert.False(blocked.IsSuccess);
        Assert.Equal("blocked_kill_switch", blocked.Method);
    }

    private WebApplicationFactory<BackendApiEntryPoint> CreateBackendHarness()
    {
        string dbPath = Path.Combine(_tempDir, "backend-t54.db");
        return new WebApplicationFactory<BackendApiEntryPoint>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Testing");
                builder.ConfigureAppConfiguration((_, config) =>
                {
                    config.AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        ["GRAIL_BACKEND_DB_PATH"] = dbPath,
                        ["GRAIL_BACKEND_CLIENT_API_KEY"] = TestClientKey,
                        ["GRAIL_BACKEND_AGENTLINK_API_KEY"] = TestMuseKey
                    });
                });
            });
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (int i = 0; i < 8 && dir is not null; i++)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Grail.slnx")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new InvalidOperationException("Unable to locate Grail repository root.");
    }

    private sealed class StubSnapshotCollector : ISystemSnapshotCollector
    {
        public Task<SystemSnapshot> CollectAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new SystemSnapshot(
                SchemaVersion: "1.0",
                SnapshotId: "snap-t54-" + Guid.NewGuid().ToString("N")[..6],
                CapturedUtc: DateTimeOffset.UtcNow,
                AppVersion: "0.1.0",
                Redacted: true,
                Hardware: new HardwareSnapshot("Test CPU", "X64", 8, 16384, 8192, []),
                WindowsBuild: new WindowsBuildSnapshot("Windows 11", "24H2", "10.0.26100", "26100", "10.0.26100", 1, "X64", 12),
                Drivers: [],
                InstalledApps: [],
                Services: [],
                Network: [],
                Disks: [],
                RecentErrors: []));
    }

    private sealed class NoOpSyncTransport : IReportSyncTransport
    {
        public Task<RemoteFileReadResult> GetFileAsync(SyncRemoteTarget target, string remotePath, CancellationToken cancellationToken = default) =>
            Task.FromResult(new RemoteFileReadResult(true, false, null, null, 404, "not_found", "unused"));

        public Task<RemoteFileWriteResult> PutFileAsync(SyncRemoteTarget target, string remotePath, byte[] contentBytes, string commitMessage, CancellationToken cancellationToken = default) =>
            Task.FromResult(new RemoteFileWriteResult(true, "unused-sha", 200, 1, string.Empty, "ok"));
    }

    private sealed class StubConfirmHandler : IActionConfirmationHandler
    {
        public Task<bool> ConfirmAsync(ToolConfirmationRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(false);
    }

    private sealed class PassThroughTestProtector : IByteProtector
    {
        public byte[] Protect(byte[] plainBytes) => (byte[])plainBytes.Clone();
        public byte[] Unprotect(byte[] protectedBytes) => (byte[])protectedBytes.Clone();
    }

    private sealed class FakeRustDeskRunner : IRustDeskProcessRunner
    {
        public string? ExePath { get; set; }
        public string? LastStartedExe { get; private set; }
        public string? LastOpenedUrl { get; private set; }

        public string? FindRustDeskExecutable() => ExePath;
        public string? FindWingetExecutable() => null;
        public bool IsRustDeskProcessRunning() => false;
        public Task<bool> IsRustDeskServiceRunningAsync(CancellationToken cancellationToken) => Task.FromResult(false);
        public Task<RustDeskCommandOutput> RunAsync(string fileName, IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken cancellationToken) =>
            Task.FromResult(new RustDeskCommandOutput(true, 0, "123456789\r\n", string.Empty));

        public bool StartDetached(string fileName, IReadOnlyList<string> arguments)
        {
            LastStartedExe = fileName;
            return true;
        }

        public (int StoppedCount, bool RemainingElevated) StopUserProcesses() => (0, false);

        public bool OpenUrl(string url)
        {
            LastOpenedUrl = url;
            return true;
        }
    }
}
