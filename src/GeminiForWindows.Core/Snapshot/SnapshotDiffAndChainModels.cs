using System.Text.Json.Serialization;

namespace GeminiForWindows.Core.Snapshot;

public static class SnapshotDiffSchema
{
    public const string CurrentVersion = "1.0";
}

public static class SnapshotChainSchema
{
    public const string CurrentVersion = "1.0";
    public const string GenesisHash = "0000000000000000000000000000000000000000000000000000000000000000";
}

public sealed record SnapshotChainDocument(
    [property: JsonPropertyName("schema_version")] string SchemaVersion,
    [property: JsonPropertyName("entries")] IReadOnlyList<SnapshotChainEntry> Entries);

public sealed record SnapshotChainEntry(
    [property: JsonPropertyName("sequence")] int Sequence,
    [property: JsonPropertyName("snapshot_id")] string SnapshotId,
    [property: JsonPropertyName("captured_utc")] DateTimeOffset CapturedUtc,
    [property: JsonPropertyName("file_name")] string FileName,
    [property: JsonPropertyName("file_size_bytes")] long FileSizeBytes,
    [property: JsonPropertyName("content_sha256")] string ContentSha256,
    [property: JsonPropertyName("previous_chain_hash")] string PreviousChainHash,
    [property: JsonPropertyName("chain_hash")] string ChainHash);

public sealed record SnapshotChainIssue(
    [property: JsonPropertyName("sequence")] int Sequence,
    [property: JsonPropertyName("snapshot_id")] string SnapshotId,
    [property: JsonPropertyName("file_name")] string FileName,
    [property: JsonPropertyName("issue_code")] string IssueCode,
    [property: JsonPropertyName("detail")] string Detail);

public sealed record SnapshotChainVerificationResult(
    [property: JsonPropertyName("is_valid")] bool IsValid,
    [property: JsonPropertyName("total_entries")] int TotalEntries,
    [property: JsonPropertyName("verified_entries")] int VerifiedEntries,
    [property: JsonPropertyName("head_chain_hash")] string? HeadChainHash,
    [property: JsonPropertyName("issues")] IReadOnlyList<SnapshotChainIssue> Issues,
    [property: JsonPropertyName("summary")] string Summary);

public sealed record FieldChange(
    [property: JsonPropertyName("field")] string Field,
    [property: JsonPropertyName("before")] string? Before,
    [property: JsonPropertyName("after")] string? After);

public sealed record InstalledAppChange(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("before_version")] string BeforeVersion,
    [property: JsonPropertyName("after_version")] string AfterVersion,
    [property: JsonPropertyName("before_publisher")] string BeforePublisher,
    [property: JsonPropertyName("after_publisher")] string AfterPublisher);

public sealed record ServiceChange(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("display_name")] string DisplayName,
    [property: JsonPropertyName("before_status")] string BeforeStatus,
    [property: JsonPropertyName("after_status")] string AfterStatus,
    [property: JsonPropertyName("before_start_type")] string BeforeStartType,
    [property: JsonPropertyName("after_start_type")] string AfterStartType);

public sealed record DriverChange(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("display_name")] string DisplayName,
    [property: JsonPropertyName("before_status")] string BeforeStatus,
    [property: JsonPropertyName("after_status")] string AfterStatus,
    [property: JsonPropertyName("before_start_type")] string BeforeStartType,
    [property: JsonPropertyName("after_start_type")] string AfterStartType,
    [property: JsonPropertyName("before_image_path")] string? BeforeImagePath,
    [property: JsonPropertyName("after_image_path")] string? AfterImagePath);

public sealed record DiskChange(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("before_free_gb")] double BeforeFreeGb,
    [property: JsonPropertyName("after_free_gb")] double AfterFreeGb,
    [property: JsonPropertyName("delta_free_gb")] double DeltaFreeGb,
    [property: JsonPropertyName("before_used_percent")] double BeforeUsedPercent,
    [property: JsonPropertyName("after_used_percent")] double AfterUsedPercent,
    [property: JsonPropertyName("before_total_gb")] double BeforeTotalGb,
    [property: JsonPropertyName("after_total_gb")] double AfterTotalGb,
    [property: JsonPropertyName("before_format")] string BeforeFormat,
    [property: JsonPropertyName("after_format")] string AfterFormat);

public sealed record NetworkInterfaceChange(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("before_status")] string BeforeStatus,
    [property: JsonPropertyName("after_status")] string AfterStatus,
    [property: JsonPropertyName("before_ips")] IReadOnlyList<string> BeforeIps,
    [property: JsonPropertyName("after_ips")] IReadOnlyList<string> AfterIps);

public sealed record SectionDiff<TAdded, TRemoved, TChanged>(
    [property: JsonPropertyName("added")] IReadOnlyList<TAdded> Added,
    [property: JsonPropertyName("removed")] IReadOnlyList<TRemoved> Removed,
    [property: JsonPropertyName("changed")] IReadOnlyList<TChanged> Changed)
{
    [JsonIgnore]
    public int TotalChanges => Added.Count + Removed.Count + Changed.Count;
}

public sealed record ErrorSectionDiff(
    [property: JsonPropertyName("added")] IReadOnlyList<RecentErrorSnapshot> Added,
    [property: JsonPropertyName("removed")] IReadOnlyList<RecentErrorSnapshot> Removed)
{
    [JsonIgnore]
    public int TotalChanges => Added.Count + Removed.Count;
}

public sealed record SystemSnapshotDiff(
    [property: JsonPropertyName("schema_version")] string SchemaVersion,
    [property: JsonPropertyName("from_snapshot_id")] string FromSnapshotId,
    [property: JsonPropertyName("to_snapshot_id")] string ToSnapshotId,
    [property: JsonPropertyName("from_captured_utc")] DateTimeOffset FromCapturedUtc,
    [property: JsonPropertyName("to_captured_utc")] DateTimeOffset ToCapturedUtc,
    [property: JsonPropertyName("redacted")] bool Redacted,
    [property: JsonPropertyName("has_relevant_changes")] bool HasRelevantChanges,
    [property: JsonPropertyName("total_changes_count")] int TotalChangesCount,
    [property: JsonPropertyName("highlights")] IReadOnlyList<string> Highlights,
    [property: JsonPropertyName("hardware_changes")] IReadOnlyList<FieldChange> HardwareChanges,
    [property: JsonPropertyName("windows_build_changes")] IReadOnlyList<FieldChange> WindowsBuildChanges,
    [property: JsonPropertyName("installed_apps")] SectionDiff<InstalledAppSnapshot, InstalledAppSnapshot, InstalledAppChange> InstalledApps,
    [property: JsonPropertyName("services")] SectionDiff<ServiceSnapshot, ServiceSnapshot, ServiceChange> Services,
    [property: JsonPropertyName("drivers")] SectionDiff<DriverSnapshot, DriverSnapshot, DriverChange> Drivers,
    [property: JsonPropertyName("disks")] SectionDiff<DiskSnapshot, DiskSnapshot, DiskChange> Disks,
    [property: JsonPropertyName("network")] SectionDiff<NetworkInterfaceSnapshot, NetworkInterfaceSnapshot, NetworkInterfaceChange> Network,
    [property: JsonPropertyName("recent_errors")] ErrorSectionDiff RecentErrors);

public sealed record SnapshotDiffOperationResult(
    bool IsSuccess,
    SystemSnapshotDiff? Diff,
    string Summary,
    string? ErrorMessage = null);
