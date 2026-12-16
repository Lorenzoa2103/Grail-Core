namespace GeminiForWindows.Core.Snapshot;

/// <summary>
/// Read-only collector gathering PC state for a versioned JSON snapshot.
/// </summary>
public interface ISystemSnapshotCollector
{
    Task<SystemSnapshot> CollectAsync(CancellationToken cancellationToken = default);
}

