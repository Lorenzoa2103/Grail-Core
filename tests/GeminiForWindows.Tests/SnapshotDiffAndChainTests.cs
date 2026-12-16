using System.Text;
using System.Text.Json;
using GeminiForWindows.Core.Snapshot;
using GeminiForWindows.Core.Storage;
using GeminiForWindows.Core.Tools;
using GeminiForWindows.Tools;

namespace GeminiForWindows.Tests;

public sealed class SnapshotDiffAndChainTests
{
    [Fact]
    public void SnapshotDiffEngine_HighlightsRelevantChanges_AcrossAppsServicesDriversDisksErrorsAndIgnoresVolatileFields()
    {
        SystemSnapshot prev = CreateBaselineSnapshot("snap-prev-00000001", new DateTimeOffset(2026, 12, 16, 8, 0, 0, TimeSpan.Zero));
        SystemSnapshot curr = prev with
        {
            SnapshotId = "snap-curr-00000002",
            CapturedUtc = new DateTimeOffset(2026, 12, 16, 9, 0, 0, TimeSpan.Zero),
            Hardware = prev.Hardware with { AvailableMemoryMb = 9000 }, // Volatile: should be ignored
            WindowsBuild = prev.WindowsBuild with { UptimeMinutes = 999.0, Ubr = 2700 }, // Uptime ignored, UBR tracked
            InstalledApps =
            [
                new InstalledAppSnapshot("AppKept", "1.0.0", "VendorA", "20261201"),
                new InstalledAppSnapshot("AppUpdated", "2.1.0", "VendorB", "20261216"),
                new InstalledAppSnapshot("AppAdded", "3.0.0", "VendorC", "20261216")
            ],
            Services =
            [
                new ServiceSnapshot("Spooler", "Print Spooler", "Stopped", "Manual"),
                new ServiceSnapshot("NewSvc", "New Service", "Running", "Automatic")
            ],
            Drivers =
            [
                new DriverSnapshot("drvA", "Driver A", "Stopped", "KernelDriver", "Manual", @"C:\Windows\System32\drivers\drva_v2.sys"),
                new DriverSnapshot("drvNew", "Driver New", "Running", "KernelDriver", "Boot", @"C:\Windows\System32\drivers\drvnew.sys")
            ],
            Disks =
            [
                new DiskSnapshot(@"C:\", "Fixed", "NTFS", 950.0, 385.0, 59.5), // -15 GB -> relevant
                new DiskSnapshot(@"D:\", "Fixed", "NTFS", 500.0, 299.8, 40.0), // -0.2 GB -> below threshold, ignored
                new DiskSnapshot(@"E:\", "Removable", "exFAT", 64.0, 60.0, 6.2) // added
            ],
            RecentErrors =
            [
                prev.RecentErrors[0],
                new RecentErrorSnapshot("System", new DateTimeOffset(2026, 12, 16, 8, 45, 0, TimeSpan.Zero), "Critical", "Kernel-Power", 41, "Unexpected reboot.")
            ]
        };

        SystemSnapshotDiff diff = SnapshotDiffEngine.ComputeDiff(prev, curr);

        Assert.True(diff.Redacted);
        Assert.True(diff.HasRelevantChanges);
        Assert.Equal("snap-prev-00000001", diff.FromSnapshotId);
        Assert.Equal("snap-curr-00000002", diff.ToSnapshotId);

        // Volatile hardware/uptime ignored; UBR tracked
        Assert.Empty(diff.HardwareChanges);
        FieldChange ubrChange = Assert.Single(diff.WindowsBuildChanges);
        Assert.Equal("ubr", ubrChange.Field);
        Assert.Equal("2605", ubrChange.Before);
        Assert.Equal("2700", ubrChange.After);

        // Apps: +AppAdded, -AppRemoved, ~AppUpdated
        Assert.Equal("AppAdded", Assert.Single(diff.InstalledApps.Added).Name);
        Assert.Equal("AppRemoved", Assert.Single(diff.InstalledApps.Removed).Name);
        InstalledAppChange appChange = Assert.Single(diff.InstalledApps.Changed);
        Assert.Equal("AppUpdated", appChange.Name);
        Assert.Equal("2.0.0", appChange.BeforeVersion);
        Assert.Equal("2.1.0", appChange.AfterVersion);

        // Services: +NewSvc, -OldSvc, ~Spooler
        Assert.Equal("NewSvc", Assert.Single(diff.Services.Added).Name);
        Assert.Equal("OldSvc", Assert.Single(diff.Services.Removed).Name);
        ServiceChange svcChange = Assert.Single(diff.Services.Changed);
        Assert.Equal("Spooler", svcChange.Name);
        Assert.Equal("Running", svcChange.BeforeStatus);
        Assert.Equal("Stopped", svcChange.AfterStatus);

        // Drivers: +drvNew, -drvOld, ~drvA
        Assert.Equal("drvNew", Assert.Single(diff.Drivers.Added).Name);
        Assert.Equal("drvOld", Assert.Single(diff.Drivers.Removed).Name);
        Assert.Equal("drvA", Assert.Single(diff.Drivers.Changed).Name);

        // Disks: +E:\, ~C:\ (D:\ micro delta ignored)
        Assert.Equal(@"E:\", Assert.Single(diff.Disks.Added).Name);
        Assert.Empty(diff.Disks.Removed);
        DiskChange diskChange = Assert.Single(diff.Disks.Changed);
        Assert.Equal(@"C:\", diskChange.Name);
        Assert.Equal(-15.0, diskChange.DeltaFreeGb);

        // Recent errors: +Kernel-Power 41
        Assert.Equal(41, Assert.Single(diff.RecentErrors.Added).EventId);
        Assert.Empty(diff.RecentErrors.Removed);

        // No relevant changes when only volatile fields differ
        SystemSnapshot sameExceptVolatile = prev with
        {
            SnapshotId = "snap-same-00000003",
            Hardware = prev.Hardware with { AvailableMemoryMb = 1234 },
            WindowsBuild = prev.WindowsBuild with { UptimeMinutes = 555.5 }
        };
        SystemSnapshotDiff noDiff = SnapshotDiffEngine.ComputeDiff(prev, sameExceptVolatile);
        Assert.False(noDiff.HasRelevantChanges);
        Assert.Equal(0, noDiff.TotalChangesCount);
    }

    [Fact]
    public void SnapshotDiffEngine_RedactsSensitiveDataWithTask9Rules_AndPreservesPrivateIpsAndVersions()
    {
        var redactionContext = new SnapshotRedactionContext(
            UserName: "mario.rossi",
            UserDomainName: "CASA-PC",
            UserProfilePath: @"C:\Users\mario.rossi",
            ExtraSensitiveValues: ["SUPER_SECRET_DIFF_VALUE"]);

        SystemSnapshot prev = CreateBaselineSnapshot("snap-raw-1", new DateTimeOffset(2026, 12, 16, 8, 0, 0, TimeSpan.Zero));
        SystemSnapshot curr = prev with
        {
            SnapshotId = "snap-raw-2",
            Redacted = false,
            InstalledApps =
            [
                .. prev.InstalledApps,
                new InstalledAppSnapshot(
                    Name: "PersonalTool",
                    Version: "14.2.1.0",
                    Publisher: "mario.rossi@example.com",
                    InstallDate: "20261216")
            ],
            Drivers =
            [
                .. prev.Drivers,
                new DriverSnapshot(
                    Name: "leakdrv",
                    DisplayName: @"Driver CASA-PC\mario.rossi",
                    Status: "Running",
                    ServiceType: "KernelDriver",
                    StartType: "Manual",
                    ImagePath: @"C:\Users\mario.rossi\AppData\Local\leak.sys")
            ],
            Network =
            [
                new NetworkInterfaceSnapshot(
                    Name: "Ethernet",
                    Description: "NIC 00-1A-2B-3C-4D-5E",
                    InterfaceType: "Ethernet",
                    OperationalStatus: "Up",
                    SpeedMbps: 1000,
                    IpAddresses: ["192.168.1.50", "8.8.4.4"],
                    GatewayAddresses: ["192.168.1.1"],
                    DnsAddresses: ["1.1.1.1"])
            ],
            RecentErrors =
            [
                .. prev.RecentErrors,
                new RecentErrorSnapshot(
                    LogName: "Application",
                    TimeUtc: new DateTimeOffset(2026, 12, 16, 8, 50, 0, TimeSpan.Zero),
                    Level: "Error",
                    Source: "MyApp",
                    EventId: 777,
                    Message: @"Failed for C:\Users\mario.rossi key=AIzaSyA1234567890123456789012345 serial=SN9999 token=SUPER_SECRET_DIFF_VALUE remote 93.184.216.34")
            ]
        };

        SystemSnapshotDiff diff = SnapshotDiffEngine.ComputeDiff(prev, curr, redactionContext);
        string json = JsonSerializer.Serialize(diff);

        Assert.True(diff.Redacted);
        Assert.DoesNotContain("mario.rossi", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("CASA-PC", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("mario.rossi@example.com", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("00-1A-2B-3C-4D-5E", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("AIzaSyA1234567890123456789012345", json, StringComparison.Ordinal);
        Assert.DoesNotContain("SUPER_SECRET_DIFF_VALUE", json, StringComparison.Ordinal);
        Assert.DoesNotContain("93.184.216.34", json, StringComparison.Ordinal);
        Assert.DoesNotContain("8.8.4.4", json, StringComparison.Ordinal);

        // Private IP and app version are preserved
        Assert.Contains("192.168.1.50", json, StringComparison.Ordinal);
        Assert.Contains("14.2.1.0", json, StringComparison.Ordinal);
        Assert.Contains(SnapshotRedactor.RedactedPublicIp, json, StringComparison.Ordinal);
        Assert.Contains(SnapshotRedactor.RedactedPath, json, StringComparison.Ordinal);
    }

    [Fact]
    public async Task HashChain_ChainsSha256AcrossReports_AndDetectsContentChainAndMissingFileTampering()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"gfw-chain-{Guid.NewGuid():N}");
        string snapshotsDir = Path.Combine(tempDir, "snapshots");
        string dbPath = Path.Combine(tempDir, "chain-audit.db");

        try
        {
            var store = new SqliteChatStore(dbPath);
            var collector = new SequenceSnapshotCollector(
            [
                CreateBaselineSnapshot("11111111111111111111111111111111", new DateTimeOffset(2026, 12, 16, 8, 0, 0, TimeSpan.Zero)),
                CreateBaselineSnapshot("22222222222222222222222222222222", new DateTimeOffset(2026, 12, 16, 9, 0, 0, TimeSpan.Zero)),
                CreateBaselineSnapshot("33333333333333333333333333333333", new DateTimeOffset(2026, 12, 16, 10, 0, 0, TimeSpan.Zero))
            ]);
            var service = new SystemSnapshotService(collector, store, snapshotsDir);

            SnapshotGenerationResult r1 = await service.CaptureAndSaveAsync("test_1");
            SnapshotGenerationResult r2 = await service.CaptureAndSaveAsync("test_2");
            SnapshotGenerationResult r3 = await service.CaptureAndSaveAsync("test_3");

            Assert.True(r1.IsSuccess && r2.IsSuccess && r3.IsSuccess);
            Assert.Equal(1, r1.ChainSequence);
            Assert.Equal(2, r2.ChainSequence);
            Assert.Equal(3, r3.ChainSequence);
            Assert.Equal(SnapshotChainSchema.GenesisHash, r1.PreviousChainHash);
            Assert.Equal(r1.ChainHash, r2.PreviousChainHash);
            Assert.Equal(r2.ChainHash, r3.PreviousChainHash);
            Assert.Equal(64, r3.ChainHash?.Length);
            Assert.Equal(64, r3.ContentSha256?.Length);

            // Verify valid chain
            SnapshotChainVerificationResult validCheck = await service.VerifyChainAsync("test_verify_ok");
            Assert.True(validCheck.IsValid);
            Assert.Equal(3, validCheck.TotalEntries);
            Assert.Equal(3, validCheck.VerifiedEntries);
            Assert.Equal(r3.ChainHash, validCheck.HeadChainHash);
            Assert.Empty(validCheck.Issues);

            // Tamper #1: modify 1 byte in snapshot #2 file
            string snap2Path = Path.Combine(snapshotsDir, r2.FileName!);
            string originalSnap2 = await File.ReadAllTextAsync(snap2Path, Encoding.UTF8);
            await File.WriteAllTextAsync(snap2Path, originalSnap2 + " ", Encoding.UTF8);

            SnapshotChainVerificationResult tamperedFileCheck = await service.VerifyChainAsync("test_verify_file_tamper");
            Assert.False(tamperedFileCheck.IsValid);
            Assert.Contains(tamperedFileCheck.Issues, i => i.IssueCode == "CONTENT_HASH_MISMATCH" && i.Sequence == 2);

            // Restore snapshot #2 and verify clean again
            await File.WriteAllTextAsync(snap2Path, originalSnap2, new UTF8Encoding(false));
            Assert.True((await service.VerifyChainAsync("test_verify_restored")).IsValid);

            // Tamper #2: delete snapshot #3 file
            string snap3Path = Path.Combine(snapshotsDir, r3.FileName!);
            byte[] originalSnap3Bytes = await File.ReadAllBytesAsync(snap3Path);
            File.Delete(snap3Path);

            SnapshotChainVerificationResult missingFileCheck = await service.VerifyChainAsync("test_verify_missing");
            Assert.False(missingFileCheck.IsValid);
            Assert.Contains(missingFileCheck.Issues, i => i.IssueCode == "SNAPSHOT_FILE_MISSING" && i.Sequence == 3);

            // Restore snapshot #3, then tamper with entry #2 chain_hash only
            await File.WriteAllBytesAsync(snap3Path, originalSnap3Bytes);
            string chainJson = await File.ReadAllTextAsync(service.ChainFilePath, Encoding.UTF8);
            string tamperedChainJson = chainJson.Replace(
                $"\"chain_hash\": \"{r2.ChainHash}\"",
                $"\"chain_hash\": \"{new string('f', 64)}\"",
                StringComparison.Ordinal);
            await File.WriteAllTextAsync(service.ChainFilePath, tamperedChainJson, new UTF8Encoding(false));

            SnapshotChainVerificationResult tamperedChainCheck = await service.VerifyChainAsync("test_verify_chain_tamper");
            Assert.False(tamperedChainCheck.IsValid);
            Assert.Contains(tamperedChainCheck.Issues, i => i.IssueCode == "CHAIN_HASH_MISMATCH" && i.Sequence == 2);
            Assert.Contains(tamperedChainCheck.Issues, i => i.IssueCode == "PREVIOUS_HASH_MISMATCH" && i.Sequence == 3);

            // Audit log has metadata only (no local full paths)
            IReadOnlyList<SnapshotChainAuditEntry> audits = store.GetRecentSnapshotChainAuditEntries(20);
            Assert.True(audits.Count >= 7);
            Assert.All(audits, a =>
            {
                Assert.DoesNotContain(tempDir, a.Summary, StringComparison.OrdinalIgnoreCase);
                Assert.True(a.ChainHashPrefix is null || a.ChainHashPrefix.Length <= 16);
            });
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task ReadOnlyTools_CompareAndVerify_WorkEndToEnd_WithMetadataOnlyAudit()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"gfw-diff-tools-{Guid.NewGuid():N}");
        string snapshotsDir = Path.Combine(tempDir, "snapshots");
        string dbPath = Path.Combine(tempDir, "diff-tools.db");

        try
        {
            var store = new SqliteChatStore(dbPath);
            SystemSnapshot snap1 = CreateBaselineSnapshot("aaaaaaaa111111111111111111111111", new DateTimeOffset(2026, 12, 16, 8, 0, 0, TimeSpan.Zero));
            SystemSnapshot snap2 = snap1 with
            {
                SnapshotId = "bbbbbbbb222222222222222222222222",
                CapturedUtc = new DateTimeOffset(2026, 12, 16, 9, 0, 0, TimeSpan.Zero),
                InstalledApps =
                [
                    .. snap1.InstalledApps,
                    new InstalledAppSnapshot("NewUtility", "1.5.0", "OpenSource", "20261216")
                ]
            };

            var service = new SystemSnapshotService(
                new SequenceSnapshotCollector([snap1, snap2]),
                store,
                snapshotsDir);

            await service.CaptureAndSaveAsync("tool_setup");
            await service.CaptureAndSaveAsync("tool_setup");

            ToolRegistry registry = ToolsCatalog.CreateDefaultRegistry(service);
            Assert.True(registry.TryGetTool("compare_system_snapshots", out IAgentTool? compareTool));
            Assert.True(registry.TryGetTool("verify_snapshot_chain", out IAgentTool? verifyTool));
            Assert.NotNull(compareTool);
            Assert.NotNull(verifyTool);
            Assert.Equal(ToolRiskLevel.ReadOnly, compareTool.Definition.RiskLevel);
            Assert.Equal(ToolRiskLevel.ReadOnly, verifyTool.Definition.RiskLevel);

            using JsonDocument emptyArgs = JsonDocument.Parse("{}");
            ToolExecutionResult verifyExec = await verifyTool.ExecuteAsync(emptyArgs.RootElement);
            Assert.True(verifyExec.IsSuccess);
            Assert.DoesNotContain(tempDir, verifyExec.Output, StringComparison.OrdinalIgnoreCase);
            using (JsonDocument verifyJson = JsonDocument.Parse(verifyExec.Output))
            {
                Assert.True(verifyJson.RootElement.GetProperty("is_valid").GetBoolean());
                Assert.Equal(2, verifyJson.RootElement.GetProperty("verified_entries").GetInt32());
            }

            ToolExecutionResult diffExec = await compareTool.ExecuteAsync(emptyArgs.RootElement);
            Assert.True(diffExec.IsSuccess, diffExec.ErrorMessage);
            Assert.DoesNotContain(tempDir, diffExec.Output, StringComparison.OrdinalIgnoreCase);
            using (JsonDocument diffJson = JsonDocument.Parse(diffExec.Output))
            {
                Assert.True(diffJson.RootElement.GetProperty("redacted").GetBoolean());
                Assert.True(diffJson.RootElement.GetProperty("has_relevant_changes").GetBoolean());
                Assert.Equal(1, diffJson.RootElement.GetProperty("total_changes_count").GetInt32());
                Assert.Equal("NewUtility", diffJson.RootElement.GetProperty("installed_apps").GetProperty("added")[0].GetProperty("name").GetString());
            }

            IReadOnlyList<SnapshotChainAuditEntry> audits = store.GetRecentSnapshotChainAuditEntries(10);
            Assert.Contains(audits, a => a.Operation == "diff" && a.TriggerSource == "agent_tool" && a.ChangesCount == 1);
            Assert.Contains(audits, a => a.Operation == "verify" && a.TriggerSource == "agent_tool" && a.IsSuccess);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    private static SystemSnapshot CreateBaselineSnapshot(string snapshotId, DateTimeOffset capturedUtc) =>
        new(
            SchemaVersion: SystemSnapshotSchema.CurrentVersion,
            SnapshotId: snapshotId,
            CapturedUtc: capturedUtc,
            AppVersion: "0.1.0",
            Redacted: true,
            Hardware: new HardwareSnapshot(
                CpuName: "Intel Core i7",
                Architecture: "X64",
                LogicalProcessors: 16,
                TotalMemoryMb: 32768,
                AvailableMemoryMb: 16000,
                Gpus: ["NVIDIA RTX"]),
            WindowsBuild: new WindowsBuildSnapshot(
                OsDescription: "Microsoft Windows 11 Pro",
                ProductName: "Windows 11 Pro",
                EditionId: "Professional",
                DisplayVersion: "24H2",
                CurrentBuild: "26100",
                Ubr: 2605,
                OsVersion: "10.0.26100.0",
                UptimeMinutes: 60.0),
            Drivers:
            [
                new DriverSnapshot("drvA", "Driver A", "Running", "KernelDriver", "Manual", @"C:\Windows\System32\drivers\drva.sys"),
                new DriverSnapshot("drvOld", "Driver Old", "Stopped", "KernelDriver", "Manual", @"C:\Windows\System32\drivers\drvold.sys")
            ],
            InstalledApps:
            [
                new InstalledAppSnapshot("AppKept", "1.0.0", "VendorA", "20261201"),
                new InstalledAppSnapshot("AppUpdated", "2.0.0", "VendorB", "20261205"),
                new InstalledAppSnapshot("AppRemoved", "1.2.3", "VendorX", "20261110")
            ],
            Services:
            [
                new ServiceSnapshot("Spooler", "Print Spooler", "Running", "Automatic"),
                new ServiceSnapshot("OldSvc", "Old Service", "Stopped", "Disabled")
            ],
            Network:
            [
                new NetworkInterfaceSnapshot("Ethernet", "Intel NIC", "Ethernet", "Up", 1000, ["192.168.1.50"], ["192.168.1.1"], ["192.168.1.1"])
            ],
            Disks:
            [
                new DiskSnapshot(@"C:\", "Fixed", "NTFS", 950.0, 400.0, 57.9),
                new DiskSnapshot(@"D:\", "Fixed", "NTFS", 500.0, 300.0, 40.0)
            ],
            RecentErrors:
            [
                new RecentErrorSnapshot("Application", new DateTimeOffset(2026, 12, 16, 7, 30, 0, TimeSpan.Zero), "Error", "AppCrash", 1000, "Sample error.")
            ]);

    private sealed class SequenceSnapshotCollector(IReadOnlyList<SystemSnapshot> snapshots) : ISystemSnapshotCollector
    {
        private int _index;

        public Task<SystemSnapshot> CollectAsync(CancellationToken cancellationToken = default)
        {
            SystemSnapshot next = snapshots[Math.Min(_index, snapshots.Count - 1)];
            _index++;
            return Task.FromResult(next);
        }
    }
}
