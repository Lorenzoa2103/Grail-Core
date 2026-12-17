namespace Grail.Core.Maintenance;

public static class MaintenanceDefaults
{
    public const int DefaultDiskMaxDepth = 2;
    public const int HardDiskMaxDepth = 4;
    public const int DefaultDiskTopCount = 15;
    public const int HardDiskTopCount = 50;
    public const int MaxVisitedFilesPerDiskScan = 50_000;
    public const int DefaultCleanMinAgeDays = 3;
    public const int DefaultCleanMaxItems = 50;
    public const int HardCleanMaxItems = 200;
}

public sealed record DiskFolderUsage(
    string Name,
    string DisplayPath,
    long SizeBytes,
    double SizeMb,
    int FileCount,
    double SharePercent);

public sealed record DiskUsageResult(
    bool IsSuccess,
    string ScopeDisplayPath,
    long TotalBytes,
    int TotalFiles,
    int SkippedAccessDeniedCount,
    int SkippedLinkCount,
    bool Truncated,
    IReadOnlyList<DiskFolderUsage> TopFolders,
    string? ErrorMessage = null);

public sealed record CleanableFileItem(
    string FileName,
    string CanonicalPath,
    string DisplayPath,
    long SizeBytes,
    DateTimeOffset LastModifiedUtc,
    string Category);

public sealed record CleanScanResult(
    bool IsSuccess,
    IReadOnlyList<CleanableFileItem> Items,
    long TotalBytes,
    int SkippedLockedOrDenied,
    bool Truncated,
    string? ErrorMessage = null);

public sealed record CleanExecuteResult(
    bool IsSuccess,
    int QuarantinedCount,
    long QuarantinedBytes,
    int SkippedCount,
    IReadOnlyList<string> QuarantineIds,
    string Message);

public sealed record HealthAreaReport(
    string AreaKey,
    string DisplayName,
    string Status,
    string Summary,
    bool RequiresAdmin,
    string? AccessNote,
    IReadOnlyDictionary<string, object?> Metrics);

public sealed record PcHealthReport(
    bool IsSuccess,
    DateTimeOffset CapturedUtc,
    string OverallStatus,
    IReadOnlyList<HealthAreaReport> Areas,
    string? ErrorMessage = null);

public interface IMaintenanceProbe
{
    Task<IReadOnlyList<HealthAreaReport>> CollectSevenAreasAsync(CancellationToken cancellationToken = default);
    string GetUserTempDirectory();
}

