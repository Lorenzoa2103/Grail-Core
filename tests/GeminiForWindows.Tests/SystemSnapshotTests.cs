using System.Net;
using System.Text;
using System.Text.Json;
using GeminiForWindows.Core.Snapshot;
using GeminiForWindows.Core.Storage;
using GeminiForWindows.Core.Tools;
using GeminiForWindows.Tools;
using GeminiForWindows.Tools.Snapshot;

namespace GeminiForWindows.Tests;

public sealed class SystemSnapshotTests
{
    [Fact]
    public void SnapshotRedactor_RedactsSensitiveData_AndPreservesPrivateIpsAndVersions()
    {
        var context = new SnapshotRedactionContext(
            UserName: "mario.rossi",
            UserDomainName: "CASA-PC",
            UserProfilePath: @"C:\Users\mario.rossi",
            ExtraSensitiveValues: ["SUPER-SECRET-TOKEN-999"]);

        SystemSnapshot raw = CreateSyntheticSensitiveSnapshot();
        SnapshotRedactionResult result = SnapshotRedactor.Redact(raw, context);

        Assert.True(result.Snapshot.Redacted);
        Assert.True(result.RedactionsApplied >= 10, $"Attese >= 10 redazioni, ottenute {result.RedactionsApplied}");

        string json = JsonSerializer.Serialize(result.Snapshot, SystemSnapshotService.SerializerOptions);

        // Sensitive items MUST NOT appear in serialized JSON.
        Assert.DoesNotContain("mario.rossi", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("altro_utente", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(@"C:\Users\mario.rossi", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("ABCDE-12345-FGHIJ-67890-KLMNO", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("SN99887766", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("AA:BB:CC:DD:EE:FF", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("00-1A-2B-3C-4D-5E", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("mario.rossi@example.com", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("AIzaSyD1234567890abcdefghijklmno", json, StringComparison.Ordinal);
        Assert.DoesNotContain("SUPER-SECRET-TOKEN-999", json, StringComparison.Ordinal);
        Assert.DoesNotContain("93.184.216.34", json, StringComparison.Ordinal);
        Assert.DoesNotContain("8.8.8.8", json, StringComparison.Ordinal);
        Assert.DoesNotContain("2001:4860:4860::8888", json, StringComparison.OrdinalIgnoreCase);

        // Redaction markers MUST appear.
        Assert.Contains(SnapshotRedactor.RedactedPublicIp, json, StringComparison.Ordinal);
        Assert.Contains(SnapshotRedactor.RedactedSerial, json, StringComparison.Ordinal);
        Assert.Contains(SnapshotRedactor.RedactedMac, json, StringComparison.Ordinal);
        Assert.Contains(SnapshotRedactor.RedactedUser, json, StringComparison.Ordinal);

        // Private/local IPs and 4-part app versions MUST be preserved.
        Assert.Contains("192.168.1.42", json, StringComparison.Ordinal);
        Assert.Contains("10.0.0.5", json, StringComparison.Ordinal);
        Assert.Contains("127.0.0.1", json, StringComparison.Ordinal);
        Assert.Contains("fe80::1%12", json, StringComparison.Ordinal);
        Assert.Contains("14.2.1.0", json, StringComparison.Ordinal);
        Assert.True(SnapshotRedactor.IsPublicIpAddress(IPAddress.Parse("93.184.216.34")));
        Assert.True(SnapshotRedactor.IsPublicIpAddress(IPAddress.Parse("2001:4860:4860::8888")));
        Assert.False(SnapshotRedactor.IsPublicIpAddress(IPAddress.Parse("192.168.1.42")));
        Assert.False(SnapshotRedactor.IsPublicIpAddress(IPAddress.Parse("172.16.5.4")));
        Assert.False(SnapshotRedactor.IsPublicIpAddress(IPAddress.Parse("fd12:3456::1")));
    }

    [Fact]
    public void SystemSnapshotService_DefaultDirectory_IsInLocalAppDataOutsideRepo()
    {
        string defaultDir = SystemSnapshotService.GetDefaultSnapshotsDirectory();
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

        Assert.StartsWith(localAppData, defaultDir, StringComparison.OrdinalIgnoreCase);
        Assert.EndsWith(Path.Combine("GeminiForWindows", "snapshots"), defaultDir, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(AppContext.BaseDirectory, defaultDir, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task SystemSnapshotService_SavesRedactedVersionedJsonAndRecordsMetadataOnlyAudit()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"gfw-snap-{Guid.NewGuid():N}");
        string snapshotsDir = Path.Combine(tempDir, "snapshots");
        string dbPath = Path.Combine(tempDir, "audit.db");

        try
        {
            var store = new SqliteChatStore(dbPath);
            var collector = new StubSnapshotCollector(CreateSyntheticSensitiveSnapshot());
            var service = new SystemSnapshotService(
                collector,
                store,
                snapshotsDir,
                () => new SnapshotRedactionContext("mario.rossi", "CASA-PC", @"C:\Users\mario.rossi", ["SUPER-SECRET-TOKEN-999"]));

            SnapshotGenerationResult result = await service.CaptureAndSaveAsync("manual_ui");

            Assert.True(result.IsSuccess, result.ErrorMessage);
            Assert.Equal(SystemSnapshotSchema.CurrentVersion, result.SchemaVersion);
            Assert.NotNull(result.FilePath);
            Assert.NotNull(result.FileName);
            Assert.True(File.Exists(result.FilePath));
            Assert.True(result.FileSizeBytes > 0);
            Assert.True(result.RedactionsApplied >= 10);

            string savedJson = await File.ReadAllTextAsync(result.FilePath);
            using JsonDocument doc = JsonDocument.Parse(savedJson);
            Assert.Equal("1.0", doc.RootElement.GetProperty("schema_version").GetString());
            Assert.True(doc.RootElement.GetProperty("redacted").GetBoolean());
            Assert.DoesNotContain("mario.rossi", savedJson, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("93.184.216.34", savedJson, StringComparison.Ordinal);

            SnapshotAuditEntry audit = Assert.Single(store.GetRecentSnapshotAuditEntries());
            Assert.Equal(result.SnapshotId, audit.SnapshotId);
            Assert.Equal("1.0", audit.SchemaVersion);
            Assert.Equal("manual_ui", audit.TriggerSource);
            Assert.True(audit.IsSuccess);
            Assert.Equal(result.FileName, audit.FileName);
            Assert.DoesNotContain(Path.DirectorySeparatorChar, audit.FileName);
            Assert.Equal(result.FileSizeBytes, audit.FileSizeBytes);
            Assert.Equal(1, audit.DriversCount);
            Assert.Equal(1, audit.AppsCount);
            Assert.Equal(1, audit.ServicesCount);
            Assert.Equal(1, audit.NetworkInterfacesCount);
            Assert.Equal(1, audit.DisksCount);
            Assert.Equal(1, audit.RecentErrorsCount);
            Assert.Equal(result.RedactionsApplied, audit.RedactionsApplied);
            Assert.Equal("OK", audit.Summary);

            // Verify raw SQLite bytes do not contain sensitive snapshot values or full temp directory path.
            string rawDbText = Encoding.Latin1.GetString(await File.ReadAllBytesAsync(dbPath));
            Assert.DoesNotContain("mario.rossi", rawDbText, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("93.184.216.34", rawDbText, StringComparison.Ordinal);
            Assert.DoesNotContain("SUPER-SECRET-TOKEN-999", rawDbText, StringComparison.Ordinal);
            Assert.DoesNotContain(snapshotsDir, rawDbText, StringComparison.OrdinalIgnoreCase);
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
    public async Task WindowsSystemSnapshotCollector_CollectsRealReadOnlySnapshotWithAllSectionsRedacted()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"gfw-snap-real-{Guid.NewGuid():N}");
        string snapshotsDir = Path.Combine(tempDir, "snapshots");
        string dbPath = Path.Combine(tempDir, "real-audit.db");

        try
        {
            var store = new SqliteChatStore(dbPath);
            var collector = new WindowsSystemSnapshotCollector(maxErrorsPerLog: 5);
            var service = new SystemSnapshotService(collector, store, snapshotsDir);

            SnapshotGenerationResult result = await service.CaptureAndSaveAsync("integration_test");

            Assert.True(result.IsSuccess, result.ErrorMessage);
            Assert.NotNull(result.FilePath);
            Assert.True(File.Exists(result.FilePath));

            string savedJson = await File.ReadAllTextAsync(result.FilePath);
            using JsonDocument doc = JsonDocument.Parse(savedJson);
            JsonElement root = doc.RootElement;

            Assert.Equal(SystemSnapshotSchema.CurrentVersion, root.GetProperty("schema_version").GetString());
            Assert.True(root.GetProperty("redacted").GetBoolean());
            Assert.True(root.TryGetProperty("hardware", out JsonElement hw));
            Assert.True(hw.GetProperty("logical_processors").GetInt32() > 0);
            Assert.True(root.TryGetProperty("windows_build", out JsonElement win));
            Assert.False(string.IsNullOrWhiteSpace(win.GetProperty("current_build").GetString()));
            Assert.True(root.GetProperty("drivers").GetArrayLength() > 0);
            Assert.True(root.GetProperty("services").GetArrayLength() > 0);
            Assert.True(root.GetProperty("disks").GetArrayLength() > 0);
            Assert.True(root.GetProperty("network").GetArrayLength() > 0);
            Assert.True(root.TryGetProperty("installed_apps", out _));
            Assert.True(root.TryGetProperty("recent_errors", out _));

            // Personal user profile path must never appear in saved snapshot.
            string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!string.IsNullOrWhiteSpace(userProfile))
            {
                Assert.DoesNotContain(userProfile, savedJson, StringComparison.OrdinalIgnoreCase);
            }

            SnapshotAuditEntry audit = Assert.Single(store.GetRecentSnapshotAuditEntries());
            Assert.True(audit.IsSuccess);
            Assert.Equal("integration_test", audit.TriggerSource);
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
    public async Task CaptureSystemSnapshotTool_IsReadOnly_ReturnsMetadataOnly_AndRegistersWithCatalog()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"gfw-snap-tool-{Guid.NewGuid():N}");
        string snapshotsDir = Path.Combine(tempDir, "snapshots");
        string dbPath = Path.Combine(tempDir, "tool-audit.db");

        try
        {
            var store = new SqliteChatStore(dbPath);
            var service = new SystemSnapshotService(
                new StubSnapshotCollector(CreateSyntheticSensitiveSnapshot()),
                store,
                snapshotsDir,
                () => new SnapshotRedactionContext("mario.rossi", "CASA-PC", @"C:\Users\mario.rossi"));

            ToolRegistry registry = ToolsCatalog.CreateDefaultRegistry(service);
            Assert.Equal(11, registry.Definitions.Count);
            Assert.True(registry.TryGetTool("capture_system_snapshot", out IAgentTool? tool));
            Assert.NotNull(tool);
            Assert.Equal(ToolRiskLevel.ReadOnly, tool.Definition.RiskLevel);

            using JsonDocument emptyArgs = JsonDocument.Parse("{}");
            ToolExecutionResult exec = await tool.ExecuteAsync(emptyArgs.RootElement);
            Assert.True(exec.IsSuccess, exec.ErrorMessage);
            Assert.DoesNotContain(snapshotsDir, exec.Output, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("mario.rossi", exec.Output, StringComparison.OrdinalIgnoreCase);

            using JsonDocument output = JsonDocument.Parse(exec.Output);
            Assert.Equal("1.0", output.RootElement.GetProperty("schema_version").GetString());
            Assert.True(output.RootElement.GetProperty("file_size_bytes").GetInt64() > 0);
            Assert.Equal(1, output.RootElement.GetProperty("drivers_count").GetInt32());

            SnapshotAuditEntry audit = Assert.Single(store.GetRecentSnapshotAuditEntries());
            Assert.Equal("agent_tool", audit.TriggerSource);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    private static SystemSnapshot CreateSyntheticSensitiveSnapshot() =>
        new(
            SchemaVersion: SystemSnapshotSchema.CurrentVersion,
            SnapshotId: "1234567890abcdef1234567890abcdef",
            CapturedUtc: new DateTimeOffset(2026, 12, 16, 10, 0, 0, TimeSpan.Zero),
            AppVersion: "0.1.0",
            Redacted: false,
            Hardware: new HardwareSnapshot(
                CpuName: "Intel Core i7 serial_number=SN99887766",
                Architecture: "X64",
                LogicalProcessors: 16,
                TotalMemoryMb: 32768,
                AvailableMemoryMb: 16384,
                Gpus: ["NVIDIA RTX mac_address=AA:BB:CC:DD:EE:FF"]),
            WindowsBuild: new WindowsBuildSnapshot(
                OsDescription: "Microsoft Windows 11 Pro",
                ProductName: "Windows 11 Pro",
                EditionId: "Professional",
                DisplayVersion: "24H2",
                CurrentBuild: "26100",
                Ubr: 2605,
                OsVersion: "10.0.26100.0",
                UptimeMinutes: 120.5),
            Drivers:
            [
                new DriverSnapshot(
                    Name: "customdrv",
                    DisplayName: "Driver di CASA-PC\\mario.rossi",
                    Status: "Running",
                    ServiceType: "KernelDriver",
                    StartType: "Manual",
                    ImagePath: @"C:\Users\mario.rossi\AppData\Local\drv\custom.sys")
            ],
            InstalledApps:
            [
                new InstalledAppSnapshot(
                    Name: "MyApp",
                    Version: "14.2.1.0",
                    Publisher: "Contoso (mario.rossi@example.com)",
                    InstallDate: "20261215")
            ],
            Services:
            [
                new ServiceSnapshot(
                    Name: "Spooler",
                    DisplayName: "Print Spooler",
                    Status: "Running",
                    StartType: "Automatic")
            ],
            Network:
            [
                new NetworkInterfaceSnapshot(
                    Name: "Ethernet",
                    Description: "Intel NIC 00-1A-2B-3C-4D-5E",
                    InterfaceType: "Ethernet",
                    OperationalStatus: "Up",
                    SpeedMbps: 1000,
                    IpAddresses: ["192.168.1.42", "93.184.216.34", "fe80::1%12", "2001:4860:4860::8888"],
                    GatewayAddresses: ["10.0.0.5"],
                    DnsAddresses: ["127.0.0.1", "8.8.8.8"])
            ],
            Disks:
            [
                new DiskSnapshot(
                    Name: @"C:\",
                    DriveType: "Fixed",
                    Format: "NTFS",
                    TotalGb: 950.0,
                    FreeGb: 400.0,
                    UsedPercent: 57.9)
            ],
            RecentErrors:
            [
                new RecentErrorSnapshot(
                    LogName: "Application",
                    TimeUtc: new DateTimeOffset(2026, 12, 16, 9, 55, 0, TimeSpan.Zero),
                    Level: "Error",
                    Source: "DemoSource",
                    EventId: 1001,
                    Message: @"Failure for mario.rossi in D:\Users\altro_utente\app.exe key=ABCDE-12345-FGHIJ-67890-KLMNO AIzaSyD1234567890abcdefghijklmno SUPER-SECRET-TOKEN-999 host 93.184.216.34")
            ]);

    private sealed class StubSnapshotCollector(SystemSnapshot snapshot) : ISystemSnapshotCollector
    {
        public Task<SystemSnapshot> CollectAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(snapshot);
    }
}

