using System.Net;
using System.Net.Http;
using System.Text;
using Grail.Core.Chat;
using Grail.Core.Config;
using Grail.Core.Gemini;
using Grail.Core.Policy;
using Grail.Core.Snapshot;
using Grail.Core.Storage;
using Grail.Core.Sync;
using Grail.Tools.Security;

namespace Grail.Tests;

public sealed class NewUiCoreSupportTests
{
    private const string FakeGitHubToken = "github_pat_FAKE_PERIODIC_TOKEN_0123456789";
    private const string RecoveryPassphrase = "periodic-backup-recovery-passphrase-2026!";

    [Fact]
    public async Task ChatSessions_ListInMostRecentOrder_AndAutoTitleOnFirstUserMessage()
    {
        using var temp = new TempDir();
        var store = new SqliteChatStore(Path.Combine(temp.Path, "chat.db"));
        var keyStore = new GeminiApiKeyStore(
            new DpapiByteProtector(),
            dpapiFilePath: Path.Combine(temp.Path, "gemini.dpapi"),
            envReader: _ => "AIzaFakeKeyForUnitTestOnly1234567890");

        var fakeHttp = new HttpClient(new StubGeminiHandler("""
            {
              "id": "int_001",
              "outputs": [
                { "type": "text", "text": "Ciao! Ecco la risposta." }
              ]
            }
            """));
        var chatService = new ChatService(keyStore, new GeminiClient(fakeHttp), store);

        ChatConversation first = chatService.StartNewConversation();
        ChatConversation second = chatService.StartNewConversation();

        ChatTurnResult turn = await chatService.SendMessageAsync(first.Id, "Controlla lo stato della CPU e della RAM");
        Assert.True(turn.ApiResult.IsSuccess);

        IReadOnlyList<ChatConversation> sessions = chatService.GetConversations(10);
        Assert.Equal(2, sessions.Count);
        Assert.Equal(first.Id, sessions[0].Id);
        Assert.Equal("Controlla lo stato della CPU e della RAM", sessions[0].Title);
        Assert.Equal(second.Id, sessions[1].Id);
        Assert.Equal("Nuova chat", sessions[1].Title);
    }

    [Fact]
    public void ReportSyncConfigStore_PersistsAutoBackupSettings_AndNormalizesInterval()
    {
        using var temp = new TempDir();
        var configStore = new ReportSyncConfigStore(new DpapiByteProtector(), temp.Path);

        ReportSyncSettings defaults = configStore.LoadSettings();
        Assert.False(defaults.Enabled);
        // Task 68: backup attivo di default (mai configurato resta guidato).
        Assert.True(defaults.AutoBackupEnabled);
        Assert.Equal(ReportSyncSettings.DefaultAutoBackupIntervalHours, defaults.AutoBackupIntervalHours);

        configStore.SaveSettings(new ReportSyncSettings(
            Enabled: true,
            Owner: "test-owner",
            Repository: "Grail-Reports",
            Branch: "main",
            AutoBackupEnabled: true,
            AutoBackupIntervalHours: 6));

        ReportSyncSettings loaded = configStore.LoadSettings();
        Assert.True(loaded.Enabled);
        Assert.True(loaded.AutoBackupEnabled);
        Assert.Equal(6, loaded.AutoBackupIntervalHours);

        // Out-of-range interval normalizes safely to default 24h
        configStore.SaveSettings(loaded with { AutoBackupIntervalHours = 0 });
        Assert.Equal(24, configStore.LoadSettings().AutoBackupIntervalHours);

        configStore.SaveSettings(loaded with { AutoBackupIntervalHours = 999 });
        Assert.Equal(24, configStore.LoadSettings().AutoBackupIntervalHours);
    }

    [Fact]
    public async Task PeriodicBackupScheduler_SkipsWhenDisabled_BlocksOnKillSwitch_AndUploadsWhenEnabled()
    {
        using var temp = new TempDir();
        var configStore = new ReportSyncConfigStore(new DpapiByteProtector(), temp.Path);
        var queueStore = new OfflineSyncQueueStore(Path.Combine(temp.Path, "queue"));
        var transport = new InMemorySyncTransport();
        var syncService = new EncryptedReportSyncService(configStore, queueStore, transport);
        var collector = new CountingSnapshotCollector();
        var snapshotService = new SystemSnapshotService(
            collector,
            snapshotsDirectory: Path.Combine(temp.Path, "snapshots"));
        var killSwitch = new KillSwitch();

        await using var scheduler = new PeriodicReportBackupScheduler(syncService, snapshotService, killSwitch);

        // 1) Disabled by default -> zero snapshot/upload calls
        PeriodicBackupRunResult skipped = await scheduler.RunBackupOnceAsync();
        Assert.Equal(PeriodicBackupOutcome.SkippedDisabled, skipped.Outcome);
        Assert.Equal(0, collector.CollectCalls);
        Assert.Equal(0, transport.PutCalls);

        // 2) Enabled + auto backup enabled, but missing token/passphrase -> SkippedNotConfigured
        syncService.UpdateSettings(new ReportSyncSettings(
            Enabled: true,
            Owner: "test-owner",
            Repository: "Grail-Reports",
            Branch: "main",
            AutoBackupEnabled: true,
            AutoBackupIntervalHours: 12));

        PeriodicBackupRunResult incomplete = await scheduler.RunBackupOnceAsync();
        Assert.Equal(PeriodicBackupOutcome.SkippedNotConfigured, incomplete.Outcome);
        Assert.Equal(0, collector.CollectCalls);
        Assert.Equal(0, transport.PutCalls);

        // 3) Configure token + recovery passphrase, but engage Kill Switch -> BlockedByKillSwitch
        syncService.SaveGitHubToken(FakeGitHubToken);
        syncService.SetRecoveryPassphrase(RecoveryPassphrase, EncryptedReportFormat.MinKdfIterations);
        killSwitch.Engage();

        PeriodicBackupRunResult blocked = await scheduler.RunBackupOnceAsync();
        Assert.Equal(PeriodicBackupOutcome.BlockedByKillSwitch, blocked.Outcome);
        Assert.Equal(0, collector.CollectCalls);
        Assert.Equal(0, transport.PutCalls);

        // 4) Reset Kill Switch -> captures snapshot and uploads encrypted report
        killSwitch.Reset();
        PeriodicBackupRunResult? eventResult = null;
        scheduler.BackupCompleted += (_, r) => eventResult = r;

        PeriodicBackupRunResult ok = await scheduler.RunBackupOnceAsync();
        Assert.Equal(PeriodicBackupOutcome.Succeeded, ok.Outcome);
        Assert.Equal(1, ok.UploadedCount);
        Assert.Equal(0, ok.PendingCount);
        Assert.Equal(1, collector.CollectCalls);
        Assert.True(transport.PutCalls >= 2); // encrypted blob + latest.json
        Assert.NotNull(eventResult);
        Assert.Equal(PeriodicBackupOutcome.Succeeded, eventResult!.Outcome);
    }

    private sealed class StubGeminiHandler(string responseJson) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var resp = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(responseJson, Encoding.UTF8, "application/json")
            };
            return Task.FromResult(resp);
        }
    }

    private sealed class CountingSnapshotCollector : ISystemSnapshotCollector
    {
        public int CollectCalls { get; private set; }

        public Task<SystemSnapshot> CollectAsync(CancellationToken cancellationToken = default)
        {
            CollectCalls++;
            return Task.FromResult(new SystemSnapshot(
                SchemaVersion: SystemSnapshotSchema.CurrentVersion,
                SnapshotId: Guid.NewGuid().ToString("N"),
                CapturedUtc: DateTimeOffset.UtcNow,
                AppVersion: "0.1.0",
                Redacted: false,
                Hardware: new HardwareSnapshot("Test CPU", "X64", 8, 16384, 8192, ["Test GPU"]),
                WindowsBuild: new WindowsBuildSnapshot("Microsoft Windows 11", "Windows 11 Pro", "Professional", "24H2", "26100", 1234, "10.0.26100", 60),
                Drivers: [],
                InstalledApps: [new InstalledAppSnapshot("GrailTestApp", "1.0", "UnitTest", "20261216")],
                Services: [],
                Network: [],
                Disks: [],
                RecentErrors: []));
        }
    }

    private sealed class InMemorySyncTransport : IReportSyncTransport
    {
        private readonly Dictionary<string, (byte[] Content, string Sha)> _files = new(StringComparer.OrdinalIgnoreCase);

        public int PutCalls { get; private set; }

        public Task<RemoteFileReadResult> GetFileAsync(SyncRemoteTarget target, string remotePath, CancellationToken cancellationToken = default)
        {
            if (_files.TryGetValue(remotePath, out (byte[] Content, string Sha) existing))
            {
                return Task.FromResult(new RemoteFileReadResult(true, true, existing.Content, existing.Sha, 200, "None"));
            }

            return Task.FromResult(new RemoteFileReadResult(true, false, null, null, 404, "NotFound"));
        }

        public Task<RemoteFileWriteResult> PutFileAsync(
            SyncRemoteTarget target,
            string remotePath,
            byte[] contentBytes,
            string commitMessage,
            CancellationToken cancellationToken = default)
        {
            PutCalls++;
            string sha = Guid.NewGuid().ToString("N");
            _files[remotePath] = ((byte[])contentBytes.Clone(), sha);
            return Task.FromResult(new RemoteFileWriteResult(true, sha, 201, 1, "None"));
        }
    }

    private sealed class TempDir : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(),
            "grail-ui-tests-" + Guid.NewGuid().ToString("N"));

        public TempDir() => Directory.CreateDirectory(Path);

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
                // Ignore cleanup lock in temp.
            }
        }
    }
}
