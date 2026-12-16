using System.Globalization;
using System.Text;
using System.Text.Json;

namespace GeminiForWindows.Core.Sync;

/// <summary>
/// Persists pending encrypted report blobs in a local offline queue (outside the repository)
/// ordered strictly by hash-chain sequence so retries never lose snapshots or break chain order.
/// </summary>
public sealed class OfflineSyncQueueStore
{
    public const string QueueSchemaVersion = "1.0";
    public const string QueueFileName = "sync-queue.json";

    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
    private static readonly JsonSerializerOptions SerializerOptions = new() { WriteIndented = true };

    public string SyncDirectory { get; }
    public string PendingBlobsDirectory { get; }
    public string QueueFilePath { get; }

    public OfflineSyncQueueStore(string? syncDirectory = null)
    {
        SyncDirectory = string.IsNullOrWhiteSpace(syncDirectory)
            ? GetDefaultSyncDirectory()
            : syncDirectory;
        PendingBlobsDirectory = Path.Combine(SyncDirectory, "pending");
        QueueFilePath = Path.Combine(SyncDirectory, QueueFileName);
    }

    public static string GetDefaultSyncDirectory()
    {
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(localAppData, "GeminiForWindows", "sync");
    }

    public static string BuildRemoteBlobPath(int sequence, string chainHash)
    {
        string prefix = string.IsNullOrWhiteSpace(chainHash)
            ? "000000000000"
            : (chainHash.Length >= 12 ? chainHash[..12].ToLowerInvariant() : chainHash.ToLowerInvariant());
        return $"blobs/{sequence.ToString("D6", CultureInfo.InvariantCulture)}-{prefix}.enc.json";
    }

    public async Task<IReadOnlyList<PendingSyncItem>> GetPendingItemsAsync(CancellationToken cancellationToken = default)
    {
        if (!File.Exists(QueueFilePath))
        {
            return [];
        }

        try
        {
            byte[] bytes = await File.ReadAllBytesAsync(QueueFilePath, cancellationToken).ConfigureAwait(false);
            SyncQueueDocument? doc = JsonSerializer.Deserialize<SyncQueueDocument>(bytes);
            if (doc?.Items is null || doc.Items.Count == 0)
            {
                return [];
            }

            return doc.Items.OrderBy(i => i.Sequence).ToArray();
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            return [];
        }
    }

    public async Task<PendingSyncItem> EnqueueAsync(
        EncryptedReportEnvelope envelope,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(envelope);

        Directory.CreateDirectory(SyncDirectory);
        Directory.CreateDirectory(PendingBlobsDirectory);

        List<PendingSyncItem> items = (await GetPendingItemsAsync(cancellationToken).ConfigureAwait(false)).ToList();
        PendingSyncItem? existing = items.FirstOrDefault(i =>
            i.Sequence == envelope.Sequence &&
            string.Equals(i.ChainHash, envelope.ChainHash, StringComparison.OrdinalIgnoreCase));
        if (existing is not null && File.Exists(GetPendingBlobPath(existing.LocalBlobFileName)))
        {
            return existing;
        }

        string remotePath = BuildRemoteBlobPath(envelope.Sequence, envelope.ChainHash);
        string localBlobFileName = Path.GetFileName(remotePath);
        string localBlobPath = GetPendingBlobPath(localBlobFileName);

        byte[] envelopeBytes = Utf8NoBom.GetBytes(JsonSerializer.Serialize(envelope, SerializerOptions));
        await WriteAtomicAsync(localBlobPath, envelopeBytes, cancellationToken).ConfigureAwait(false);

        var item = new PendingSyncItem(
            Sequence: envelope.Sequence,
            SnapshotId: envelope.SnapshotId,
            CapturedUtc: envelope.CapturedUtc.ToUniversalTime(),
            ChainHash: envelope.ChainHash,
            PreviousChainHash: envelope.PreviousChainHash,
            ContentSha256: envelope.ContentSha256,
            RemoteBlobPath: remotePath,
            LocalBlobFileName: localBlobFileName,
            EnqueuedUtc: DateTimeOffset.UtcNow,
            AttemptCount: 0,
            LastAttemptUtc: null,
            LastErrorCode: null);

        items.RemoveAll(i => i.Sequence == envelope.Sequence);
        items.Add(item);
        items.Sort((a, b) => a.Sequence.CompareTo(b.Sequence));

        await SaveQueueAsync(items, cancellationToken).ConfigureAwait(false);
        return item;
    }

    public async Task<byte[]?> ReadPendingBlobBytesAsync(PendingSyncItem item, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(item);
        string path = GetPendingBlobPath(item.LocalBlobFileName);
        if (!File.Exists(path))
        {
            return null;
        }

        return await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
    }

    public async Task MarkAttemptFailedAsync(
        int sequence,
        string chainHash,
        string errorCode,
        CancellationToken cancellationToken = default)
    {
        List<PendingSyncItem> items = (await GetPendingItemsAsync(cancellationToken).ConfigureAwait(false)).ToList();
        int idx = items.FindIndex(i =>
            i.Sequence == sequence &&
            string.Equals(i.ChainHash, chainHash, StringComparison.OrdinalIgnoreCase));
        if (idx < 0)
        {
            return;
        }

        PendingSyncItem current = items[idx];
        items[idx] = current with
        {
            AttemptCount = current.AttemptCount + 1,
            LastAttemptUtc = DateTimeOffset.UtcNow,
            LastErrorCode = errorCode
        };

        await SaveQueueAsync(items, cancellationToken).ConfigureAwait(false);
    }

    public async Task RemoveCompletedAsync(
        int sequence,
        string chainHash,
        CancellationToken cancellationToken = default)
    {
        List<PendingSyncItem> items = (await GetPendingItemsAsync(cancellationToken).ConfigureAwait(false)).ToList();
        PendingSyncItem? removed = items.FirstOrDefault(i =>
            i.Sequence == sequence &&
            string.Equals(i.ChainHash, chainHash, StringComparison.OrdinalIgnoreCase));

        if (removed is null)
        {
            return;
        }

        items.Remove(removed);
        await SaveQueueAsync(items, cancellationToken).ConfigureAwait(false);

        string blobPath = GetPendingBlobPath(removed.LocalBlobFileName);
        try
        {
            if (File.Exists(blobPath))
            {
                File.Delete(blobPath);
            }
        }
        catch
        {
            // Ignore local cleanup errors after queue removal.
        }
    }

    private string GetPendingBlobPath(string localBlobFileName)
    {
        string safeName = Path.GetFileName(localBlobFileName);
        if (string.IsNullOrWhiteSpace(safeName) ||
            !string.Equals(safeName, localBlobFileName, StringComparison.Ordinal) ||
            safeName.Contains("..", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Nome file blob in coda non valido.");
        }

        return Path.Combine(PendingBlobsDirectory, safeName);
    }

    private async Task SaveQueueAsync(IReadOnlyList<PendingSyncItem> items, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(SyncDirectory);
        var doc = new SyncQueueDocument(QueueSchemaVersion, items);
        byte[] bytes = Utf8NoBom.GetBytes(JsonSerializer.Serialize(doc, SerializerOptions));
        await WriteAtomicAsync(QueueFilePath, bytes, cancellationToken).ConfigureAwait(false);
    }

    private static async Task WriteAtomicAsync(string targetPath, byte[] bytes, CancellationToken cancellationToken)
    {
        string tempPath = targetPath + ".tmp";
        try
        {
            await File.WriteAllBytesAsync(tempPath, bytes, cancellationToken).ConfigureAwait(false);
            File.Move(tempPath, targetPath, overwrite: true);
        }
        catch
        {
            try
            {
                if (File.Exists(tempPath))
                {
                    File.Delete(tempPath);
                }
            }
            catch
            {
                // Ignore temp cleanup failure.
            }

            throw;
        }
    }
}
