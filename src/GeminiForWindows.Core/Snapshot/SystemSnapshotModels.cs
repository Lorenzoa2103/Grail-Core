using System.Text.Json.Serialization;

namespace GeminiForWindows.Core.Snapshot;

public static class SystemSnapshotSchema
{
    public const string CurrentVersion = "1.0";
}

public sealed record SystemSnapshot(
    [property: JsonPropertyName("schema_version")] string SchemaVersion,
    [property: JsonPropertyName("snapshot_id")] string SnapshotId,
    [property: JsonPropertyName("captured_utc")] DateTimeOffset CapturedUtc,
    [property: JsonPropertyName("app_version")] string AppVersion,
    [property: JsonPropertyName("redacted")] bool Redacted,
    [property: JsonPropertyName("hardware")] HardwareSnapshot Hardware,
    [property: JsonPropertyName("windows_build")] WindowsBuildSnapshot WindowsBuild,
    [property: JsonPropertyName("drivers")] IReadOnlyList<DriverSnapshot> Drivers,
    [property: JsonPropertyName("installed_apps")] IReadOnlyList<InstalledAppSnapshot> InstalledApps,
    [property: JsonPropertyName("services")] IReadOnlyList<ServiceSnapshot> Services,
    [property: JsonPropertyName("network")] IReadOnlyList<NetworkInterfaceSnapshot> Network,
    [property: JsonPropertyName("disks")] IReadOnlyList<DiskSnapshot> Disks,
    [property: JsonPropertyName("recent_errors")] IReadOnlyList<RecentErrorSnapshot> RecentErrors);

public sealed record HardwareSnapshot(
    [property: JsonPropertyName("cpu_name")] string CpuName,
    [property: JsonPropertyName("architecture")] string Architecture,
    [property: JsonPropertyName("logical_processors")] int LogicalProcessors,
    [property: JsonPropertyName("total_memory_mb")] double? TotalMemoryMb,
    [property: JsonPropertyName("available_memory_mb")] double? AvailableMemoryMb,
    [property: JsonPropertyName("gpus")] IReadOnlyList<string> Gpus);

public sealed record WindowsBuildSnapshot(
    [property: JsonPropertyName("os_description")] string OsDescription,
    [property: JsonPropertyName("product_name")] string ProductName,
    [property: JsonPropertyName("edition_id")] string EditionId,
    [property: JsonPropertyName("display_version")] string DisplayVersion,
    [property: JsonPropertyName("current_build")] string CurrentBuild,
    [property: JsonPropertyName("ubr")] int? Ubr,
    [property: JsonPropertyName("os_version")] string OsVersion,
    [property: JsonPropertyName("uptime_minutes")] double UptimeMinutes);

public sealed record DriverSnapshot(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("display_name")] string DisplayName,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("service_type")] string ServiceType,
    [property: JsonPropertyName("start_type")] string StartType,
    [property: JsonPropertyName("image_path")] string? ImagePath);

public sealed record InstalledAppSnapshot(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("version")] string Version,
    [property: JsonPropertyName("publisher")] string Publisher,
    [property: JsonPropertyName("install_date")] string? InstallDate);

public sealed record ServiceSnapshot(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("display_name")] string DisplayName,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("start_type")] string StartType);

public sealed record NetworkInterfaceSnapshot(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("description")] string Description,
    [property: JsonPropertyName("interface_type")] string InterfaceType,
    [property: JsonPropertyName("operational_status")] string OperationalStatus,
    [property: JsonPropertyName("speed_mbps")] double? SpeedMbps,
    [property: JsonPropertyName("ip_addresses")] IReadOnlyList<string> IpAddresses,
    [property: JsonPropertyName("gateway_addresses")] IReadOnlyList<string> GatewayAddresses,
    [property: JsonPropertyName("dns_addresses")] IReadOnlyList<string> DnsAddresses);

public sealed record DiskSnapshot(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("drive_type")] string DriveType,
    [property: JsonPropertyName("format")] string Format,
    [property: JsonPropertyName("total_gb")] double TotalGb,
    [property: JsonPropertyName("free_gb")] double FreeGb,
    [property: JsonPropertyName("used_percent")] double UsedPercent);

public sealed record RecentErrorSnapshot(
    [property: JsonPropertyName("log_name")] string LogName,
    [property: JsonPropertyName("time_utc")] DateTimeOffset TimeUtc,
    [property: JsonPropertyName("level")] string Level,
    [property: JsonPropertyName("source")] string Source,
    [property: JsonPropertyName("event_id")] long EventId,
    [property: JsonPropertyName("message")] string Message);

public sealed record SnapshotRedactionContext(
    string? UserName,
    string? UserDomainName,
    string? UserProfilePath,
    IReadOnlyList<string>? ExtraSensitiveValues = null)
{
    public static SnapshotRedactionContext CreateFromEnvironment(IReadOnlyList<string>? extraSensitiveValues = null) =>
        new(
            UserName: Environment.UserName,
            UserDomainName: Environment.UserDomainName,
            UserProfilePath: Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            ExtraSensitiveValues: extraSensitiveValues);
}

public sealed record SnapshotRedactionResult(
    SystemSnapshot Snapshot,
    int RedactionsApplied);

public sealed record SnapshotGenerationResult(
    bool IsSuccess,
    string SnapshotId,
    string SchemaVersion,
    DateTimeOffset CapturedUtc,
    string? FilePath,
    string? FileName,
    long FileSizeBytes,
    int DriversCount,
    int AppsCount,
    int ServicesCount,
    int NetworkInterfacesCount,
    int DisksCount,
    int RecentErrorsCount,
    int RedactionsApplied,
    string Summary,
    string? ErrorMessage = null,
    string? ContentSha256 = null,
    string? PreviousChainHash = null,
    string? ChainHash = null,
    int? ChainSequence = null);

