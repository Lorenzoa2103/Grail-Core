using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace GeminiForWindows.Core.Snapshot;

/// <summary>
/// Manages the local SHA-256 hash chain for PC state snapshot reports inside the snapshots directory
/// (outside the repository, under %LOCALAPPDATA%\GeminiForWindows\snapshots\snapshot-chain.json).
/// </summary>
public sealed class SnapshotHashChainStore
{
    public const string ChainFileName = "snapshot-chain.json";

    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    public string SnapshotsDirectory { get; }
    public string ChainFilePath { get; }

    public SnapshotHashChainStore(string snapshotsDirectory)
    {
        if (string.IsNullOrWhiteSpace(snapshotsDirectory))
        {
            throw new ArgumentException("Snapshots directory is required.", nameof(snapshotsDirectory));
        }

        SnapshotsDirectory = snapshotsDirectory;
        ChainFilePath = Path.Combine(snapshotsDirectory, ChainFileName);
    }

    public static string ComputeSha256Hex(ReadOnlySpan<byte> payload) =>
        Convert.ToHexStringLower(SHA256.HashData(payload));

    public static string ComputeChainHash(
        int sequence,
        string snapshotId,
        DateTimeOffset capturedUtc,
        string fileName,
        string contentSha256,
        string previousChainHash)
    {
        string safeFileName = Path.GetFileName(fileName);
        string canonical = string.Join(
            '|',
            sequence.ToString(CultureInfo.InvariantCulture),
            snapshotId,
            capturedUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
            safeFileName,
            contentSha256.ToLowerInvariant(),
            previousChainHash.ToLowerInvariant());

        return ComputeSha256Hex(Utf8NoBom.GetBytes(canonical));
    }

    public async Task<IReadOnlyList<SnapshotChainEntry>> ReadEntriesAsync(CancellationToken cancellationToken = default)
    {
        if (!File.Exists(ChainFilePath))
        {
            return [];
        }

        byte[] bytes = await File.ReadAllBytesAsync(ChainFilePath, cancellationToken).ConfigureAwait(false);
        SnapshotChainDocument? doc = JsonSerializer.Deserialize<SnapshotChainDocument>(bytes);
        return doc?.Entries ?? [];
    }

    public async Task<SnapshotChainEntry> AppendAsync(
        string snapshotId,
        DateTimeOffset capturedUtc,
        string fileName,
        byte[] payloadBytes,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(snapshotId))
        {
            throw new ArgumentException("Snapshot ID is required.", nameof(snapshotId));
        }

        if (string.IsNullOrWhiteSpace(fileName))
        {
            throw new ArgumentException("Snapshot file name is required.", nameof(fileName));
        }

        ArgumentNullException.ThrowIfNull(payloadBytes);

        string safeFileName = Path.GetFileName(fileName);
        Directory.CreateDirectory(SnapshotsDirectory);

        List<SnapshotChainEntry> entries = (await ReadEntriesAsync(cancellationToken).ConfigureAwait(false)).ToList();
        int nextSequence = entries.Count == 0 ? 1 : entries[^1].Sequence + 1;
        string previousHash = entries.Count == 0 ? SnapshotChainSchema.GenesisHash : entries[^1].ChainHash;
        string contentSha256 = ComputeSha256Hex(payloadBytes);
        string chainHash = ComputeChainHash(
            nextSequence,
            snapshotId,
            capturedUtc,
            safeFileName,
            contentSha256,
            previousHash);

        var newEntry = new SnapshotChainEntry(
            Sequence: nextSequence,
            SnapshotId: snapshotId,
            CapturedUtc: capturedUtc.ToUniversalTime(),
            FileName: safeFileName,
            FileSizeBytes: payloadBytes.LongLength,
            ContentSha256: contentSha256,
            PreviousChainHash: previousHash,
            ChainHash: chainHash);

        entries.Add(newEntry);

        var updatedDoc = new SnapshotChainDocument(
            SchemaVersion: SnapshotChainSchema.CurrentVersion,
            Entries: entries);

        string json = JsonSerializer.Serialize(updatedDoc, SystemSnapshotService.SerializerOptions);
        byte[] chainBytes = Utf8NoBom.GetBytes(json);
        string tempPath = ChainFilePath + ".tmp";

        try
        {
            await File.WriteAllBytesAsync(tempPath, chainBytes, cancellationToken).ConfigureAwait(false);
            File.Move(tempPath, ChainFilePath, overwrite: true);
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

        return newEntry;
    }

    public async Task<SnapshotChainVerificationResult> VerifyIntegrityAsync(CancellationToken cancellationToken = default)
    {
        if (!File.Exists(ChainFilePath))
        {
            return new SnapshotChainVerificationResult(
                IsValid: true,
                TotalEntries: 0,
                VerifiedEntries: 0,
                HeadChainHash: null,
                Issues: [],
                Summary: "OK:EmptyChain");
        }

        SnapshotChainDocument? doc;
        try
        {
            byte[] bytes = await File.ReadAllBytesAsync(ChainFilePath, cancellationToken).ConfigureAwait(false);
            doc = JsonSerializer.Deserialize<SnapshotChainDocument>(bytes);
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            var issue = new SnapshotChainIssue(
                Sequence: 0,
                SnapshotId: string.Empty,
                FileName: ChainFileName,
                IssueCode: "CHAIN_FILE_CORRUPTED",
                Detail: $"Impossibile leggere o decodificare {ChainFileName} ({ex.GetType().Name}).");
            return new SnapshotChainVerificationResult(
                IsValid: false,
                TotalEntries: 0,
                VerifiedEntries: 0,
                HeadChainHash: null,
                Issues: [issue],
                Summary: "Invalid:ChainFileCorrupted");
        }

        IReadOnlyList<SnapshotChainEntry> entries = doc?.Entries ?? [];
        if (entries.Count == 0)
        {
            return new SnapshotChainVerificationResult(
                IsValid: true,
                TotalEntries: 0,
                VerifiedEntries: 0,
                HeadChainHash: null,
                Issues: [],
                Summary: "OK:EmptyChain");
        }

        var issues = new List<SnapshotChainIssue>();
        int verifiedCount = 0;
        string expectedPreviousHash = SnapshotChainSchema.GenesisHash;

        for (int i = 0; i < entries.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            SnapshotChainEntry entry = entries[i];
            int expectedSequence = i + 1;
            string safeFileName = string.IsNullOrWhiteSpace(entry.FileName) ? string.Empty : Path.GetFileName(entry.FileName);
            bool entryValid = true;

            if (entry.Sequence != expectedSequence)
            {
                entryValid = false;
                issues.Add(new SnapshotChainIssue(
                    Sequence: entry.Sequence,
                    SnapshotId: entry.SnapshotId,
                    FileName: safeFileName,
                    IssueCode: "SEQUENCE_MISMATCH",
                    Detail: $"Sequenza attesa {expectedSequence}, trovata {entry.Sequence}."));
            }

            if (!string.Equals(entry.PreviousChainHash, expectedPreviousHash, StringComparison.OrdinalIgnoreCase))
            {
                entryValid = false;
                issues.Add(new SnapshotChainIssue(
                    Sequence: entry.Sequence,
                    SnapshotId: entry.SnapshotId,
                    FileName: safeFileName,
                    IssueCode: "PREVIOUS_HASH_MISMATCH",
                    Detail: "Collegamento previous_chain_hash non coerente con il report precedente."));
            }

            bool hasSafeFileName =
                !string.IsNullOrWhiteSpace(entry.FileName) &&
                string.Equals(entry.FileName, safeFileName, StringComparison.Ordinal) &&
                !entry.FileName.Contains("..", StringComparison.Ordinal);

            if (!hasSafeFileName)
            {
                entryValid = false;
                issues.Add(new SnapshotChainIssue(
                    Sequence: entry.Sequence,
                    SnapshotId: entry.SnapshotId,
                    FileName: safeFileName,
                    IssueCode: "INVALID_FILE_NAME",
                    Detail: "Nome file snapshot non valido nella catena."));
            }
            else
            {
                string snapshotPath = Path.Combine(SnapshotsDirectory, safeFileName);
                if (!File.Exists(snapshotPath))
                {
                    entryValid = false;
                    issues.Add(new SnapshotChainIssue(
                        Sequence: entry.Sequence,
                        SnapshotId: entry.SnapshotId,
                        FileName: safeFileName,
                        IssueCode: "SNAPSHOT_FILE_MISSING",
                        Detail: $"File snapshot mancante ({safeFileName})."));
                }
                else
                {
                    byte[] fileBytes = await File.ReadAllBytesAsync(snapshotPath, cancellationToken).ConfigureAwait(false);
                    string actualContentHash = ComputeSha256Hex(fileBytes);
                    if (!string.Equals(actualContentHash, entry.ContentSha256, StringComparison.OrdinalIgnoreCase))
                    {
                        entryValid = false;
                        issues.Add(new SnapshotChainIssue(
                            Sequence: entry.Sequence,
                            SnapshotId: entry.SnapshotId,
                            FileName: safeFileName,
                            IssueCode: "CONTENT_HASH_MISMATCH",
                            Detail: $"Hash SHA-256 del file {safeFileName} non corrisponde (possibile modifica o corruzione)."));
                    }
                }
            }

            string recomputedChainHash = ComputeChainHash(
                entry.Sequence,
                entry.SnapshotId,
                entry.CapturedUtc,
                safeFileName,
                entry.ContentSha256 ?? string.Empty,
                entry.PreviousChainHash ?? string.Empty);

            if (!string.Equals(recomputedChainHash, entry.ChainHash, StringComparison.OrdinalIgnoreCase))
            {
                entryValid = false;
                issues.Add(new SnapshotChainIssue(
                    Sequence: entry.Sequence,
                    SnapshotId: entry.SnapshotId,
                    FileName: safeFileName,
                    IssueCode: "CHAIN_HASH_MISMATCH",
                    Detail: $"Hash concatenato chain_hash non valido per {safeFileName}."));
            }

            if (entryValid)
            {
                verifiedCount++;
            }

            expectedPreviousHash = entry.ChainHash;
        }

        bool isValid = issues.Count == 0;
        string summary = isValid
            ? $"OK:{verifiedCount}/{entries.Count}"
            : $"Invalid:{issues.Count}Issues";

        return new SnapshotChainVerificationResult(
            IsValid: isValid,
            TotalEntries: entries.Count,
            VerifiedEntries: verifiedCount,
            HeadChainHash: entries[^1].ChainHash,
            Issues: issues,
            Summary: summary);
    }
}
