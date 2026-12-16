using System.Collections.Concurrent;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using GeminiForWindows.Core.Snapshot;
using GeminiForWindows.Core.Storage;
using GeminiForWindows.Core.Sync;
using GeminiForWindows.Tools.Security;

namespace GeminiForWindows.Tests;

public sealed class EncryptedReportSyncTests
{
    private const string FakeGitHubToken = "github_pat_FAKE_TEST_TOKEN_0123456789abcdef";
    private const string RecoveryPassphrase = "correct-horse-battery-staple-recovery-2026!";

    [Fact]
    public async Task EncryptDecrypt_RoundTrip_UsesRandomNonces_AndRecoversWithPassphraseOnly()
    {
        using var temp = new TempDir();
        var snapshotService = new SystemSnapshotService(
            new FakeSnapshotCollector("AppMarkerAlpha", "1.0.0"),
            snapshotsDirectory: Path.Combine(temp.Path, "snapshots"));

        SnapshotGenerationResult snapResult = await snapshotService.CaptureAndSaveAsync("unit_test");
        Assert.True(snapResult.IsSuccess);
        SnapshotChainEntry entry = (await snapshotService.GetChainEntriesAsync())[0];
        byte[] snapshotBytes = await File.ReadAllBytesAsync(snapResult.FilePath!);

        using CachedRecoveryKek kek = ReportCryptoEngine.DeriveRecoveryKek(
            RecoveryPassphrase,
            iterations: EncryptedReportFormat.MinKdfIterations);

        EncryptedReportEnvelope env1 = ReportCryptoEngine.EncryptSnapshot(entry, snapshotBytes, kek);
        EncryptedReportEnvelope env2 = ReportCryptoEngine.EncryptSnapshot(entry, snapshotBytes, kek);

        // Fresh random nonce and DEK per report encryption
        Assert.NotEqual(env1.KeyWrap.NonceBase64, env2.KeyWrap.NonceBase64);
        Assert.NotEqual(env1.KeyWrap.WrappedKeyBase64, env2.KeyWrap.WrappedKeyBase64);
        Assert.NotEqual(env1.Cipher.NonceBase64, env2.Cipher.NonceBase64);
        Assert.NotEqual(env1.Cipher.CiphertextBase64, env2.Cipher.CiphertextBase64);

        // Serialized envelope must not contain cleartext report data or sensitive filenames
        string envJson = JsonSerializer.Serialize(env1);
        Assert.DoesNotContain("AppMarkerAlpha", envJson, StringComparison.Ordinal);
        Assert.DoesNotContain(entry.FileName, envJson, StringComparison.Ordinal);

        // Recovery works with ONLY the passphrase (no DPAPI involved)
        ReportRestoreResult restored = ReportCryptoEngine.DecryptAndVerify(env1, RecoveryPassphrase);
        Assert.True(restored.IsSuccess);
        Assert.Equal(ReportRestoreErrorKind.None, restored.ErrorKind);
        Assert.NotNull(restored.Snapshot);
        Assert.Equal(entry.SnapshotId, restored.Snapshot!.SnapshotId);
        Assert.Contains(restored.Snapshot.InstalledApps, a => a.Name == "AppMarkerAlpha");
        Assert.Equal(entry.FileName, restored.SnapshotFileName);
    }

    [Fact]
    public async Task RestoreAndVerify_WrongPassphrase_FailsClearlyWithoutWritingCleartextToDisk()
    {
        using var temp = new TempDir();
        var fakeGitHub = new FakeGitHubContentsHandler();
        (EncryptedReportSyncService syncService, SystemSnapshotService snapshotService, _) =
            CreateWiredSyncEnvironment(temp.Path, fakeGitHub);

        SnapshotGenerationResult snap = await snapshotService.CaptureAndSaveAsync("unit_test");
        Assert.True(snap.IsSuccess);

        SyncUploadOperationResult upload = await syncService.EnqueueAndSyncSnapshotAsync(snapshotService, snap.SnapshotId);
        Assert.True(upload.IsSuccess);

        string restoreCheckDir = Path.Combine(temp.Path, "sync");
        string[] filesBefore = Directory.GetFiles(restoreCheckDir, "*", SearchOption.AllDirectories);

        ReportRestoreResult badRestore = await syncService.RestoreAndVerifyLatestAsync("wrong-passphrase-xyz");
        Assert.False(badRestore.IsSuccess);
        Assert.Equal(ReportRestoreErrorKind.WrongPassphraseOrTampered, badRestore.ErrorKind);
        Assert.Null(badRestore.Snapshot);
        Assert.Contains("passphrase", badRestore.ErrorMessage!, StringComparison.OrdinalIgnoreCase);

        string[] filesAfter = Directory.GetFiles(restoreCheckDir, "*", SearchOption.AllDirectories);
        Assert.Equal(filesBefore, filesAfter);
    }

    [Fact]
    public async Task RestoreAndVerify_TamperedBlobOrMetadata_FailsIntegrityWithoutWritingCleartext()
    {
        using var temp = new TempDir();
        var fakeGitHub = new FakeGitHubContentsHandler();
        (EncryptedReportSyncService syncService, SystemSnapshotService snapshotService, _) =
            CreateWiredSyncEnvironment(temp.Path, fakeGitHub);

        SnapshotGenerationResult snap = await snapshotService.CaptureAndSaveAsync("unit_test");
        Assert.True(snap.IsSuccess);
        SyncUploadOperationResult upload = await syncService.EnqueueAndSyncSnapshotAsync(snapshotService, snap.SnapshotId);
        Assert.True(upload.IsSuccess);

        string blobPath = fakeGitHub.Files.Keys.Single(k => k.StartsWith("blobs/", StringComparison.Ordinal));
        byte[] originalBlobBytes = fakeGitHub.Files[blobPath].ContentBytes;
        EncryptedReportEnvelope originalEnvelope = JsonSerializer.Deserialize<EncryptedReportEnvelope>(originalBlobBytes)!;

        // 1) Tamper ciphertext byte
        byte[] ct = Convert.FromBase64String(originalEnvelope.Cipher.CiphertextBase64);
        ct[0] ^= 0xFF;
        EncryptedReportEnvelope tamperedCipher = originalEnvelope with
        {
            Cipher = originalEnvelope.Cipher with { CiphertextBase64 = Convert.ToBase64String(ct) }
        };
        fakeGitHub.OverwriteRaw(blobPath, JsonSerializer.SerializeToUtf8Bytes(tamperedCipher));

        ReportRestoreResult r1 = await syncService.RestoreAndVerifyLatestAsync(RecoveryPassphrase);
        Assert.False(r1.IsSuccess);
        Assert.Equal(ReportRestoreErrorKind.WrongPassphraseOrTampered, r1.ErrorKind);
        Assert.Null(r1.Snapshot);

        // 2) Tamper AAD-bound metadata (chain_hash) in blob
        EncryptedReportEnvelope tamperedMeta = originalEnvelope with
        {
            ChainHash = new string('f', 64)
        };
        fakeGitHub.OverwriteRaw(blobPath, JsonSerializer.SerializeToUtf8Bytes(tamperedMeta));

        ReportRestoreResult r2 = await syncService.RestoreAndVerifyLatestAsync(RecoveryPassphrase);
        Assert.False(r2.IsSuccess);
        Assert.Equal(ReportRestoreErrorKind.WrongPassphraseOrTampered, r2.ErrorKind);
        Assert.Null(r2.Snapshot);

        // 3) Restore valid blob, tamper latest.json manifest chain_hash
        fakeGitHub.OverwriteRaw(blobPath, originalBlobBytes);
        RemoteLatestManifest origManifest = JsonSerializer.Deserialize<RemoteLatestManifest>(
            fakeGitHub.Files[EncryptedReportSyncService.LatestManifestRemotePath].ContentBytes)!;
        RemoteLatestManifest tamperedManifest = origManifest with { ChainHash = new string('a', 64) };
        fakeGitHub.OverwriteRaw(
            EncryptedReportSyncService.LatestManifestRemotePath,
            JsonSerializer.SerializeToUtf8Bytes(tamperedManifest));

        ReportRestoreResult r3 = await syncService.RestoreAndVerifyLatestAsync(RecoveryPassphrase);
        Assert.False(r3.IsSuccess);
        Assert.Equal(ReportRestoreErrorKind.HashChainIntegrityFailed, r3.ErrorKind);
        Assert.Null(r3.Snapshot);
    }

    [Fact]
    public async Task GitHubContentsSyncTransport_ShaConflict409_RefetchesShaAndSucceeds_AndRedactsToken()
    {
        var fakeGitHub = new FakeGitHubContentsHandler();
        using var httpClient = new HttpClient(fakeGitHub);
        var transport = new GitHubContentsSyncTransport(
            httpClient,
            maxTransientRetries: 2,
            maxConflictRetries: 2,
            baseRetryDelay: TimeSpan.FromMilliseconds(1),
            delayAsync: (_, _) => Task.CompletedTask);

        var target = new SyncRemoteTarget("example-owner", "private-reports", "main", FakeGitHubToken);

        // Initial write creates file
        RemoteFileWriteResult first = await transport.PutFileAsync(
            target,
            "latest.json",
            Encoding.UTF8.GetBytes("{\"v\":1}"),
            "init");
        Assert.True(first.IsSuccess);

        // Simulate stale SHA conflict on next PUT -> transport should re-GET new SHA and retry PUT
        fakeGitHub.ForceNextPutConflict = true;
        RemoteFileWriteResult second = await transport.PutFileAsync(
            target,
            "latest.json",
            Encoding.UTF8.GetBytes("{\"v\":2}"),
            "update");
        Assert.True(second.IsSuccess);
        Assert.Equal(2, second.Attempts);
        Assert.Equal("{\"v\":2}", Encoding.UTF8.GetString(fakeGitHub.Files["latest.json"].ContentBytes));

        // Simulate 401 error echoing the token -> token MUST be redacted
        fakeGitHub.ForceStatusCode = HttpStatusCode.Unauthorized;
        fakeGitHub.ForcedErrorBody = $"{{\"message\":\"Bad credentials for {FakeGitHubToken}\"}}";
        RemoteFileReadResult authErr = await transport.GetFileAsync(target, "latest.json");
        Assert.False(authErr.IsSuccess);
        Assert.Equal(401, authErr.HttpStatusCode);
        Assert.DoesNotContain(FakeGitHubToken, authErr.ErrorMessage!, StringComparison.Ordinal);
        Assert.Contains("[REDACTED]", authErr.ErrorMessage!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task OfflineQueue_PreservesSnapshotsAndHashChainOrder_AndResumesWhenOnline()
    {
        using var temp = new TempDir();
        var fakeGitHub = new FakeGitHubContentsHandler { IsOffline = true };
        var collector = new FakeSnapshotCollector("QueuedApp", "1.0");
        (EncryptedReportSyncService syncService, SystemSnapshotService snapshotService, SqliteChatStore auditStore) =
            CreateWiredSyncEnvironment(temp.Path, fakeGitHub, collector);

        // Snapshot 1 while offline
        SnapshotGenerationResult s1 = await snapshotService.CaptureAndSaveAsync("unit_test");
        Assert.True(s1.IsSuccess);
        SyncUploadOperationResult u1 = await syncService.EnqueueAndSyncSnapshotAsync(snapshotService, s1.SnapshotId);
        Assert.False(u1.IsSuccess);
        Assert.Equal(1, u1.PendingCount);

        // Snapshot 2 while still offline
        collector.AppVersion = "2.0";
        SnapshotGenerationResult s2 = await snapshotService.CaptureAndSaveAsync("unit_test");
        Assert.True(s2.IsSuccess);
        SyncUploadOperationResult u2 = await syncService.EnqueueAndSyncSnapshotAsync(snapshotService, s2.SnapshotId);
        Assert.False(u2.IsSuccess);
        Assert.Equal(2, u2.PendingCount);

        // Local hash chain remains intact
        SnapshotChainVerificationResult localChain = await snapshotService.VerifyChainAsync("unit_test");
        Assert.True(localChain.IsValid);
        Assert.Equal(2, localChain.VerifiedEntries);

        // Bring remote back online and flush queue
        fakeGitHub.IsOffline = false;
        SyncUploadOperationResult flushed = await syncService.FlushQueueAsync("unit_test");
        Assert.True(flushed.IsSuccess);
        Assert.Equal(2, flushed.UploadedCount);
        Assert.Equal(0, flushed.PendingCount);
        Assert.Empty(await syncService.GetPendingItemsAsync());

        // Remote uploads occurred in strict sequence order (000001 before 000002)
        string[] uploadedBlobs = fakeGitHub.UploadedPaths
            .Where(p => p.StartsWith("blobs/", StringComparison.Ordinal))
            .ToArray();
        Assert.Equal(2, uploadedBlobs.Length);
        Assert.StartsWith("blobs/000001-", uploadedBlobs[0], StringComparison.Ordinal);
        Assert.StartsWith("blobs/000002-", uploadedBlobs[1], StringComparison.Ordinal);

        // Verify remote repo has NO cleartext report data
        foreach (KeyValuePair<string, FakeRemoteFile> kv in fakeGitHub.Files)
        {
            string rawText = Encoding.UTF8.GetString(kv.Value.ContentBytes);
            Assert.DoesNotContain("QueuedApp", rawText, StringComparison.Ordinal);
        }

        // Simulate recovery from a brand new device (empty local DPAPI/config) using ONLY passphrase + target
        using var otherDeviceTemp = new TempDir();
        using var otherHttp = new HttpClient(fakeGitHub);
        var otherDeviceSync = new EncryptedReportSyncService(
            new ReportSyncConfigStore(new DpapiByteProtector(), Path.Combine(otherDeviceTemp.Path, "cfg")),
            new OfflineSyncQueueStore(Path.Combine(otherDeviceTemp.Path, "sync")),
            new GitHubContentsSyncTransport(otherHttp, delayAsync: (_, _) => Task.CompletedTask));

        ReportRestoreResult restored = await otherDeviceSync.RestoreAndVerifyLatestAsync(
            RecoveryPassphrase,
            explicitTarget: new SyncRemoteTarget("example-owner", "private-reports", "main", FakeGitHubToken));

        Assert.True(restored.IsSuccess);
        Assert.NotNull(restored.Snapshot);
        Assert.Equal(s2.SnapshotId, restored.Snapshot!.SnapshotId);
        Assert.Equal(2, restored.Manifest!.Sequence);
        Assert.Contains(restored.Snapshot.InstalledApps, a => a.Name == "QueuedApp" && a.Version == "2.0");

        // Verify SQLite audit has metadata only (never token, passphrase, or cleartext content)
        IReadOnlyList<ReportSyncAuditEntry> audits = auditStore.GetRecentReportSyncAuditEntries(50);
        Assert.NotEmpty(audits);
        string auditDump = JsonSerializer.Serialize(audits);
        Assert.DoesNotContain(FakeGitHubToken, auditDump, StringComparison.Ordinal);
        Assert.DoesNotContain(RecoveryPassphrase, auditDump, StringComparison.Ordinal);
        Assert.DoesNotContain("QueuedApp", auditDump, StringComparison.Ordinal);
    }

    [Fact]
    public async Task OptInDisabledByDefault_BlocksUploadWithZeroHttpCalls()
    {
        using var temp = new TempDir();
        var fakeGitHub = new FakeGitHubContentsHandler();
        var dpapi = new DpapiByteProtector();
        var configStore = new ReportSyncConfigStore(dpapi, Path.Combine(temp.Path, "cfg"));
        var queueStore = new OfflineSyncQueueStore(Path.Combine(temp.Path, "sync"));
        var auditStore = new SqliteChatStore(Path.Combine(temp.Path, "audit.db"));
        var snapshotService = new SystemSnapshotService(
            new FakeSnapshotCollector("OptInApp", "1.0"),
            auditStore,
            Path.Combine(temp.Path, "snapshots"));

        using var http = new HttpClient(fakeGitHub);
        var syncService = new EncryptedReportSyncService(
            configStore,
            queueStore,
            new GitHubContentsSyncTransport(http, delayAsync: (_, _) => Task.CompletedTask),
            auditStore);

        Assert.False(syncService.GetSettings().Enabled);

        SnapshotGenerationResult snap = await snapshotService.CaptureAndSaveAsync("unit_test");
        Assert.True(snap.IsSuccess);

        SyncUploadOperationResult res = await syncService.EnqueueAndSyncSnapshotAsync(snapshotService, snap.SnapshotId);
        Assert.False(res.IsSuccess);
        Assert.Equal("SyncDisabled", res.Summary);
        Assert.Equal(0, fakeGitHub.TotalRequests);
    }

    private static (EncryptedReportSyncService SyncService, SystemSnapshotService SnapshotService, SqliteChatStore AuditStore)
        CreateWiredSyncEnvironment(string rootDir, FakeGitHubContentsHandler handler, FakeSnapshotCollector? collector = null)
    {
        var dpapi = new DpapiByteProtector();
        var configStore = new ReportSyncConfigStore(dpapi, Path.Combine(rootDir, "cfg"));
        var queueStore = new OfflineSyncQueueStore(Path.Combine(rootDir, "sync"));
        var auditStore = new SqliteChatStore(Path.Combine(rootDir, "audit.db"));
        var snapshotService = new SystemSnapshotService(
            collector ?? new FakeSnapshotCollector("TestApp", "1.0"),
            auditStore,
            Path.Combine(rootDir, "snapshots"));

        var http = new HttpClient(handler);
        var transport = new GitHubContentsSyncTransport(
            http,
            maxTransientRetries: 2,
            maxConflictRetries: 2,
            baseRetryDelay: TimeSpan.FromMilliseconds(1),
            delayAsync: (_, _) => Task.CompletedTask);

        var syncService = new EncryptedReportSyncService(configStore, queueStore, transport, auditStore);
        syncService.UpdateSettings(new ReportSyncSettings(
            Enabled: true,
            Owner: "example-owner",
            Repository: "private-reports",
            Branch: "main"));
        syncService.SaveGitHubToken(FakeGitHubToken);
        syncService.SetRecoveryPassphrase(RecoveryPassphrase, EncryptedReportFormat.MinKdfIterations);

        return (syncService, snapshotService, auditStore);
    }

    private sealed class FakeSnapshotCollector(string appName, string appVersion) : ISystemSnapshotCollector
    {
        public string AppName { get; set; } = appName;
        public string AppVersion { get; set; } = appVersion;

        public Task<SystemSnapshot> CollectAsync(CancellationToken cancellationToken = default)
        {
            var snap = new SystemSnapshot(
                SchemaVersion: SystemSnapshotSchema.CurrentVersion,
                SnapshotId: Guid.NewGuid().ToString("N"),
                CapturedUtc: DateTimeOffset.UtcNow,
                AppVersion: "0.1.0",
                Redacted: false,
                Hardware: new HardwareSnapshot("Test CPU", "X64", 8, 16384, 8192, ["Test GPU"]),
                WindowsBuild: new WindowsBuildSnapshot("Microsoft Windows 11", "Windows 11 Pro", "Professional", "24H2", "26100", 1234, "10.0.26100", 60),
                Drivers: [new DriverSnapshot("nvlddmkm", "NVIDIA", "Running", "KernelDriver", "Manual", @"C:\Windows\System32\drivers\nvlddmkm.sys")],
                InstalledApps: [new InstalledAppSnapshot(AppName, AppVersion, "TestPub", "20261216")],
                Services: [new ServiceSnapshot("Spooler", "Print Spooler", "Running", "Automatic")],
                Network: [new NetworkInterfaceSnapshot("Ethernet", "Intel Ethernet", "Ethernet", "Up", 1000, ["192.168.1.50"], ["192.168.1.1"], ["1.1.1.1"])],
                Disks: [new DiskSnapshot("C:\\", "Fixed", "NTFS", 500, 250, 50)],
                RecentErrors: []);

            return Task.FromResult(snap);
        }
    }

    private sealed record FakeRemoteFile(byte[] ContentBytes, string Sha);

    private sealed class FakeGitHubContentsHandler : HttpMessageHandler
    {
        public ConcurrentDictionary<string, FakeRemoteFile> Files { get; } = new(StringComparer.Ordinal);
        public List<string> UploadedPaths { get; } = [];
        public bool IsOffline { get; set; }
        public bool ForceNextPutConflict { get; set; }
        public HttpStatusCode? ForceStatusCode { get; set; }
        public string? ForcedErrorBody { get; set; }
        public int TotalRequests { get; private set; }

        public void OverwriteRaw(string remotePath, byte[] bytes)
        {
            string sha = Convert.ToHexStringLower(SHA256.HashData(bytes))[..40];
            Files[remotePath] = new FakeRemoteFile(bytes, sha);
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            TotalRequests++;

            if (IsOffline)
            {
                throw new HttpRequestException("Simulated offline network failure.");
            }

            if (ForceStatusCode is HttpStatusCode forced)
            {
                return new HttpResponseMessage(forced)
                {
                    Content = new StringContent(ForcedErrorBody ?? "{\"message\":\"forced\"}", Encoding.UTF8, "application/json")
                };
            }

            string path = ExtractContentsPath(request.RequestUri!);

            if (request.Method == HttpMethod.Get)
            {
                if (!Files.TryGetValue(path, out FakeRemoteFile? file))
                {
                    return new HttpResponseMessage(HttpStatusCode.NotFound)
                    {
                        Content = new StringContent("{\"message\":\"Not Found\"}", Encoding.UTF8, "application/json")
                    };
                }

                string json = JsonSerializer.Serialize(new
                {
                    sha = file.Sha,
                    content = Convert.ToBase64String(file.ContentBytes)
                });
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(json, Encoding.UTF8, "application/json")
                };
            }

            if (request.Method == HttpMethod.Put)
            {
                string reqBody = await request.Content!.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                PutBody? parsed = JsonSerializer.Deserialize<PutBody>(reqBody);

                if (ForceNextPutConflict)
                {
                    ForceNextPutConflict = false;
                    // Simulate concurrent remote update changing SHA
                    if (Files.TryGetValue(path, out FakeRemoteFile? cur))
                    {
                        Files[path] = cur with { Sha = "updated-concurrent-sha-00000000000000000" };
                    }

                    return new HttpResponseMessage(HttpStatusCode.Conflict)
                    {
                        Content = new StringContent("{\"message\":\"does not match expected sha\"}", Encoding.UTF8, "application/json")
                    };
                }

                if (Files.TryGetValue(path, out FakeRemoteFile? existing) &&
                    !string.Equals(existing.Sha, parsed?.Sha, StringComparison.Ordinal))
                {
                    return new HttpResponseMessage(HttpStatusCode.Conflict)
                    {
                        Content = new StringContent("{\"message\":\"sha mismatch\"}", Encoding.UTF8, "application/json")
                    };
                }

                byte[] decoded = Convert.FromBase64String(parsed!.Content);
                string newSha = Convert.ToHexStringLower(SHA256.HashData(decoded))[..40];
                Files[path] = new FakeRemoteFile(decoded, newSha);
                lock (UploadedPaths)
                {
                    UploadedPaths.Add(path);
                }

                string respJson = JsonSerializer.Serialize(new { content = new { sha = newSha } });
                return new HttpResponseMessage(existing is null ? HttpStatusCode.Created : HttpStatusCode.OK)
                {
                    Content = new StringContent(respJson, Encoding.UTF8, "application/json")
                };
            }

            return new HttpResponseMessage(HttpStatusCode.MethodNotAllowed);
        }

        private static string ExtractContentsPath(Uri uri)
        {
            const string marker = "/contents/";
            string abs = uri.AbsolutePath;
            int idx = abs.IndexOf(marker, StringComparison.Ordinal);
            return idx < 0 ? abs.TrimStart('/') : Uri.UnescapeDataString(abs[(idx + marker.Length)..]);
        }

        private sealed record PutBody(
            [property: JsonPropertyName("message")] string Message,
            [property: JsonPropertyName("content")] string Content,
            [property: JsonPropertyName("branch")] string Branch,
            [property: JsonPropertyName("sha")] string? Sha);
    }

    private sealed class TempDir : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(),
            "GeminiForWindows.SyncTests." + Guid.NewGuid().ToString("N"));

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
                // Ignore temp cleanup failure.
            }
        }
    }
}
