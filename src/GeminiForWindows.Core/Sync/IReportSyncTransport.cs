namespace GeminiForWindows.Core.Sync;

public sealed record SyncRemoteTarget(
    string Owner,
    string Repository,
    string Branch,
    string AccessToken)
{
    public override string ToString() =>
        $"SyncRemoteTarget(Owner={Owner}, Repository={Repository}, Branch={Branch}, HasToken={!string.IsNullOrWhiteSpace(AccessToken)})";
}

public sealed record RemoteFileReadResult(
    bool IsSuccess,
    bool Exists,
    byte[]? ContentBytes,
    string? Sha,
    int? HttpStatusCode,
    string ErrorCode,
    string? ErrorMessage = null);

public sealed record RemoteFileWriteResult(
    bool IsSuccess,
    string? NewSha,
    int? HttpStatusCode,
    int Attempts,
    string ErrorCode,
    string? ErrorMessage = null);

/// <summary>
/// Abstract remote storage transport for encrypted reports (GitHub private repo now; extensible to R2/Drive later).
/// </summary>
public interface IReportSyncTransport
{
    Task<RemoteFileWriteResult> PutFileAsync(
        SyncRemoteTarget target,
        string remotePath,
        byte[] contentBytes,
        string commitMessage,
        CancellationToken cancellationToken = default);

    Task<RemoteFileReadResult> GetFileAsync(
        SyncRemoteTarget target,
        string remotePath,
        CancellationToken cancellationToken = default);
}
