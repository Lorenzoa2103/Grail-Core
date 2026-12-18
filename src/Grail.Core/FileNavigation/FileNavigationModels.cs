namespace Grail.Core.FileNavigation;

public static class FileNavigationDefaults
{
    public const int DefaultMaxEntries = 50;
    public const int HardMaxEntries = 200;
    public const int DefaultMaxSearchDepth = 4;
    public const int HardMaxSearchDepth = 8;
    public const int MaxVisitedEntriesPerSearch = 10_000;
    public const int MaxPathLength = 512;
    public const int MaxQueryLength = 128;
}

public enum FileNavigationOutcome
{
    Succeeded,
    BlockedKillSwitch,
    BlockedNotAuthorized,
    BlockedPathTraversal,
    BlockedSymlinkEscape,
    BlockedSensitivePath,
    BlockedInvalidArguments,
    NotFound,
    Error
}

public sealed record FileNavigationSettings(
    IReadOnlyList<string> AllowedFolders,
    bool AllowAllFolders = false)
{
    public static FileNavigationSettings Empty => new([], false);
}

public sealed record FileSystemEntryInfo(
    string Name,
    string RelativePath,
    string DisplayPath,
    string Kind,
    long? SizeBytes,
    DateTimeOffset LastModifiedUtc,
    string? Extension,
    bool IsReadOnly,
    bool IsHidden);

public sealed record DirectoryListingResult(
    bool IsSuccess,
    FileNavigationOutcome Outcome,
    string? RequestedPath,
    string? ResolvedDisplayPath,
    IReadOnlyList<FileSystemEntryInfo> Entries,
    int TotalReturned,
    bool Truncated,
    string? TruncationReason,
    int HiddenSensitiveCount,
    int SkippedOutsideLinkCount,
    string? ErrorMessage = null);

public sealed record FileSearchResult(
    bool IsSuccess,
    FileNavigationOutcome Outcome,
    string Query,
    string? ScopeDisplayPath,
    IReadOnlyList<FileSystemEntryInfo> Matches,
    int TotalReturned,
    bool Truncated,
    string? TruncationReason,
    int HiddenSensitiveCount,
    int SkippedOutsideLinkCount,
    string? ErrorMessage = null);

public sealed record FileInfoResult(
    bool IsSuccess,
    FileNavigationOutcome Outcome,
    FileSystemEntryInfo? Entry,
    DateTimeOffset? CreatedUtc,
    string? ErrorMessage = null);

public sealed record ExplorerOpenResult(
    bool IsSuccess,
    FileNavigationOutcome Outcome,
    string? TargetKind,
    string? DisplayPath,
    int? ProcessId,
    string? ErrorMessage = null);

public sealed record FileNavigationAuditEntry(
    long Id,
    DateTimeOffset TimestampUtc,
    string Operation,
    FileNavigationOutcome Outcome,
    int EntryCount,
    bool WasTruncated,
    bool IsDirectory,
    string Summary);

/// <summary>
/// Metadata-only audit sink for file navigation actions (never persists paths, filenames, queries, or file content).
/// </summary>
public interface IFileNavigationAuditSink
{
    void AppendFileNavigationAuditEntry(
        string operation,
        FileNavigationOutcome outcome,
        int entryCount,
        bool wasTruncated,
        bool isDirectory,
        string summary);
}

/// <summary>
/// Platform abstraction for opening a verified authorized folder or selecting a file in Windows Explorer.
/// </summary>
public interface IExplorerLauncher
{
    int? OpenFolder(string canonicalDirectoryPath);
    int? SelectFile(string canonicalFilePath);
}

