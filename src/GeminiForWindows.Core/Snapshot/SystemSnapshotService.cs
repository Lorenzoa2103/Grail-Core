using System.Globalization;
using System.Text;
using System.Text.Json;
using GeminiForWindows.Core.Storage;

namespace GeminiForWindows.Core.Snapshot;

/// <summary>
/// Captures a read-only PC state snapshot, redacts sensitive data before persistence,
/// saves versioned JSON locally under %LOCALAPPDATA%, and records metadata-only audit in SQLite.
/// </summary>
public sealed class SystemSnapshotService
{
    public static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true
    };

    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    private readonly ISystemSnapshotCollector _collector;
    private readonly SqliteChatStore? _auditStore;
    private readonly Func<SnapshotRedactionContext> _redactionContextFactory;
    private readonly SnapshotHashChainStore _hashChainStore;

    public string SnapshotsDirectory { get; }
    public string ChainFilePath => _hashChainStore.ChainFilePath;

    public SystemSnapshotService(
        ISystemSnapshotCollector collector,
        SqliteChatStore? auditStore = null,
        string? snapshotsDirectory = null,
        Func<SnapshotRedactionContext>? redactionContextFactory = null)
    {
        _collector = collector ?? throw new ArgumentNullException(nameof(collector));
        _auditStore = auditStore;
        SnapshotsDirectory = string.IsNullOrWhiteSpace(snapshotsDirectory)
            ? GetDefaultSnapshotsDirectory()
            : snapshotsDirectory;
        _redactionContextFactory = redactionContextFactory ?? (() => SnapshotRedactionContext.CreateFromEnvironment());
        _hashChainStore = new SnapshotHashChainStore(SnapshotsDirectory);
    }

    public static string GetDefaultSnapshotsDirectory()
    {
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(localAppData, "GeminiForWindows", "snapshots");
    }

    public async Task<SnapshotGenerationResult> CaptureAndSaveAsync(
        string triggerSource = "manual",
        CancellationToken cancellationToken = default)
    {
        string safeTrigger = string.IsNullOrWhiteSpace(triggerSource) ? "manual" : triggerSource.Trim();
        DateTimeOffset startedUtc = DateTimeOffset.UtcNow;

        try
        {
            SystemSnapshot raw = await _collector.CollectAsync(cancellationToken).ConfigureAwait(false);
            SnapshotRedactionContext redactionContext = _redactionContextFactory();
            SnapshotRedactionResult redactedResult = SnapshotRedactor.Redact(raw, redactionContext);
            SystemSnapshot snapshot = redactedResult.Snapshot;

            Directory.CreateDirectory(SnapshotsDirectory);
            string shortId = snapshot.SnapshotId.Length >= 8 ? snapshot.SnapshotId[..8] : snapshot.SnapshotId;
            string timestampSlug = snapshot.CapturedUtc.ToUniversalTime().ToString("yyyyMMdd-HHmmss'Z'", CultureInfo.InvariantCulture);
            string fileName = $"snapshot-{timestampSlug}-{shortId}.json";
            string targetPath = Path.Combine(SnapshotsDirectory, fileName);
            string tempPath = targetPath + ".tmp";

            string json = JsonSerializer.Serialize(snapshot, SerializerOptions);
            byte[] payloadBytes = Utf8NoBom.GetBytes(json);

            try
            {
                await File.WriteAllBytesAsync(tempPath, payloadBytes, cancellationToken).ConfigureAwait(false);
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
                    // Ignore temp cleanup failures.
                }

                throw;
            }

            SnapshotChainEntry chainEntry = await _hashChainStore.AppendAsync(
                snapshotId: snapshot.SnapshotId,
                capturedUtc: snapshot.CapturedUtc,
                fileName: fileName,
                payloadBytes: payloadBytes,
                cancellationToken: cancellationToken).ConfigureAwait(false);

            const string summary = "OK";
            _auditStore?.RecordSnapshotAudit(
                snapshotId: snapshot.SnapshotId,
                schemaVersion: snapshot.SchemaVersion,
                triggerSource: safeTrigger,
                isSuccess: true,
                fileName: fileName,
                fileSizeBytes: payloadBytes.LongLength,
                driversCount: snapshot.Drivers.Count,
                appsCount: snapshot.InstalledApps.Count,
                servicesCount: snapshot.Services.Count,
                networkInterfacesCount: snapshot.Network.Count,
                disksCount: snapshot.Disks.Count,
                recentErrorsCount: snapshot.RecentErrors.Count,
                redactionsApplied: redactedResult.RedactionsApplied,
                summary: summary);

            _auditStore?.RecordSnapshotChainAudit(
                operation: "append",
                triggerSource: safeTrigger,
                isSuccess: true,
                entriesCount: chainEntry.Sequence,
                issuesCount: 0,
                changesCount: 0,
                fromSnapshotId: null,
                toSnapshotId: snapshot.SnapshotId,
                chainHash: chainEntry.ChainHash,
                summary: summary);

            return new SnapshotGenerationResult(
                IsSuccess: true,
                SnapshotId: snapshot.SnapshotId,
                SchemaVersion: snapshot.SchemaVersion,
                CapturedUtc: snapshot.CapturedUtc,
                FilePath: targetPath,
                FileName: fileName,
                FileSizeBytes: payloadBytes.LongLength,
                DriversCount: snapshot.Drivers.Count,
                AppsCount: snapshot.InstalledApps.Count,
                ServicesCount: snapshot.Services.Count,
                NetworkInterfacesCount: snapshot.Network.Count,
                DisksCount: snapshot.Disks.Count,
                RecentErrorsCount: snapshot.RecentErrors.Count,
                RedactionsApplied: redactedResult.RedactionsApplied,
                Summary: summary,
                ContentSha256: chainEntry.ContentSha256,
                PreviousChainHash: chainEntry.PreviousChainHash,
                ChainHash: chainEntry.ChainHash,
                ChainSequence: chainEntry.Sequence);
        }
        catch (OperationCanceledException)
        {
            _auditStore?.RecordSnapshotAudit(
                snapshotId: string.Empty,
                schemaVersion: SystemSnapshotSchema.CurrentVersion,
                triggerSource: safeTrigger,
                isSuccess: false,
                fileName: string.Empty,
                fileSizeBytes: 0,
                driversCount: 0,
                appsCount: 0,
                servicesCount: 0,
                networkInterfacesCount: 0,
                disksCount: 0,
                recentErrorsCount: 0,
                redactionsApplied: 0,
                summary: "Cancelled");
            throw;
        }
        catch (Exception ex)
        {
            string safeCode = ex.GetType().Name;
            _auditStore?.RecordSnapshotAudit(
                snapshotId: string.Empty,
                schemaVersion: SystemSnapshotSchema.CurrentVersion,
                triggerSource: safeTrigger,
                isSuccess: false,
                fileName: string.Empty,
                fileSizeBytes: 0,
                driversCount: 0,
                appsCount: 0,
                servicesCount: 0,
                networkInterfacesCount: 0,
                disksCount: 0,
                recentErrorsCount: 0,
                redactionsApplied: 0,
                summary: $"Failed:{safeCode}");

            return new SnapshotGenerationResult(
                IsSuccess: false,
                SnapshotId: string.Empty,
                SchemaVersion: SystemSnapshotSchema.CurrentVersion,
                CapturedUtc: startedUtc,
                FilePath: null,
                FileName: null,
                FileSizeBytes: 0,
                DriversCount: 0,
                AppsCount: 0,
                ServicesCount: 0,
                NetworkInterfacesCount: 0,
                DisksCount: 0,
                RecentErrorsCount: 0,
                RedactionsApplied: 0,
                Summary: $"Failed:{safeCode}",
                ErrorMessage: $"Impossibile generare lo snapshot ({safeCode}).");
        }
    }

    public Task<IReadOnlyList<SnapshotChainEntry>> GetChainEntriesAsync(CancellationToken cancellationToken = default) =>
        _hashChainStore.ReadEntriesAsync(cancellationToken);

    public async Task<SystemSnapshot?> LoadSnapshotByIdAsync(string snapshotId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(snapshotId))
        {
            return null;
        }

        IReadOnlyList<SnapshotChainEntry> entries = await _hashChainStore.ReadEntriesAsync(cancellationToken).ConfigureAwait(false);
        SnapshotChainEntry? entry = FindChainEntry(entries, snapshotId.Trim());
        if (entry is null)
        {
            return null;
        }

        return await ReadSnapshotFileAsync(entry.FileName, cancellationToken).ConfigureAwait(false);
    }

    public async Task<SnapshotChainVerificationResult> VerifyChainAsync(
        string triggerSource = "manual",
        CancellationToken cancellationToken = default)
    {
        string safeTrigger = string.IsNullOrWhiteSpace(triggerSource) ? "manual" : triggerSource.Trim();
        SnapshotChainVerificationResult result = await _hashChainStore
            .VerifyIntegrityAsync(cancellationToken)
            .ConfigureAwait(false);

        _auditStore?.RecordSnapshotChainAudit(
            operation: "verify",
            triggerSource: safeTrigger,
            isSuccess: result.IsValid,
            entriesCount: result.TotalEntries,
            issuesCount: result.Issues.Count,
            changesCount: 0,
            fromSnapshotId: null,
            toSnapshotId: null,
            chainHash: result.HeadChainHash,
            summary: result.Summary);

        return result;
    }

    public Task<SnapshotDiffOperationResult> CompareLatestAsync(
        string triggerSource = "manual",
        CancellationToken cancellationToken = default) =>
        CompareSnapshotsAsync(fromSnapshotId: null, toSnapshotId: null, triggerSource: triggerSource, cancellationToken: cancellationToken);

    public async Task<SnapshotDiffOperationResult> CompareSnapshotsAsync(
        string? fromSnapshotId = null,
        string? toSnapshotId = null,
        string triggerSource = "manual",
        CancellationToken cancellationToken = default)
    {
        string safeTrigger = string.IsNullOrWhiteSpace(triggerSource) ? "manual" : triggerSource.Trim();

        try
        {
            IReadOnlyList<SnapshotChainEntry> entries = await _hashChainStore
                .ReadEntriesAsync(cancellationToken)
                .ConfigureAwait(false);

            if (entries.Count < 2)
            {
                const string insufficientSummary = "InsufficientSnapshots";
                _auditStore?.RecordSnapshotChainAudit(
                    operation: "diff",
                    triggerSource: safeTrigger,
                    isSuccess: false,
                    entriesCount: entries.Count,
                    issuesCount: 0,
                    changesCount: 0,
                    fromSnapshotId: null,
                    toSnapshotId: null,
                    chainHash: entries.Count == 1 ? entries[0].ChainHash : null,
                    summary: insufficientSummary);

                return new SnapshotDiffOperationResult(
                    IsSuccess: false,
                    Diff: null,
                    Summary: insufficientSummary,
                    ErrorMessage: "Servono almeno 2 snapshot salvati per calcolare il diff.");
            }

            SnapshotChainEntry? fromEntry = string.IsNullOrWhiteSpace(fromSnapshotId)
                ? entries[^2]
                : FindChainEntry(entries, fromSnapshotId.Trim());

            SnapshotChainEntry? toEntry = string.IsNullOrWhiteSpace(toSnapshotId)
                ? entries[^1]
                : FindChainEntry(entries, toSnapshotId.Trim());

            if (fromEntry is null || toEntry is null)
            {
                const string notFoundSummary = "SnapshotNotFound";
                _auditStore?.RecordSnapshotChainAudit(
                    operation: "diff",
                    triggerSource: safeTrigger,
                    isSuccess: false,
                    entriesCount: entries.Count,
                    issuesCount: 0,
                    changesCount: 0,
                    fromSnapshotId: fromEntry?.SnapshotId,
                    toSnapshotId: toEntry?.SnapshotId,
                    chainHash: entries[^1].ChainHash,
                    summary: notFoundSummary);

                return new SnapshotDiffOperationResult(
                    IsSuccess: false,
                    Diff: null,
                    Summary: notFoundSummary,
                    ErrorMessage: "Snapshot richiesto non trovato nella catena locale.");
            }

            SystemSnapshot? fromSnapshot = await ReadSnapshotFileAsync(fromEntry.FileName, cancellationToken).ConfigureAwait(false);
            SystemSnapshot? toSnapshot = await ReadSnapshotFileAsync(toEntry.FileName, cancellationToken).ConfigureAwait(false);

            if (fromSnapshot is null || toSnapshot is null)
            {
                const string readErrorSummary = "SnapshotFileUnreadable";
                _auditStore?.RecordSnapshotChainAudit(
                    operation: "diff",
                    triggerSource: safeTrigger,
                    isSuccess: false,
                    entriesCount: entries.Count,
                    issuesCount: 1,
                    changesCount: 0,
                    fromSnapshotId: fromEntry.SnapshotId,
                    toSnapshotId: toEntry.SnapshotId,
                    chainHash: entries[^1].ChainHash,
                    summary: readErrorSummary);

                return new SnapshotDiffOperationResult(
                    IsSuccess: false,
                    Diff: null,
                    Summary: readErrorSummary,
                    ErrorMessage: "Impossibile leggere uno dei file snapshot locali.");
            }

            SystemSnapshotDiff diff = SnapshotDiffEngine.ComputeDiff(
                fromSnapshot,
                toSnapshot,
                _redactionContextFactory());

            string summary = diff.HasRelevantChanges
                ? $"OK:{diff.TotalChangesCount}Changes"
                : "OK:NoChanges";

            _auditStore?.RecordSnapshotChainAudit(
                operation: "diff",
                triggerSource: safeTrigger,
                isSuccess: true,
                entriesCount: entries.Count,
                issuesCount: 0,
                changesCount: diff.TotalChangesCount,
                fromSnapshotId: diff.FromSnapshotId,
                toSnapshotId: diff.ToSnapshotId,
                chainHash: toEntry.ChainHash,
                summary: summary);

            return new SnapshotDiffOperationResult(
                IsSuccess: true,
                Diff: diff,
                Summary: summary);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            string safeCode = ex.GetType().Name;
            _auditStore?.RecordSnapshotChainAudit(
                operation: "diff",
                triggerSource: safeTrigger,
                isSuccess: false,
                entriesCount: 0,
                issuesCount: 1,
                changesCount: 0,
                fromSnapshotId: null,
                toSnapshotId: null,
                chainHash: null,
                summary: $"Failed:{safeCode}");

            return new SnapshotDiffOperationResult(
                IsSuccess: false,
                Diff: null,
                Summary: $"Failed:{safeCode}",
                ErrorMessage: $"Impossibile calcolare il diff tra snapshot ({safeCode}).");
        }
    }

    private static SnapshotChainEntry? FindChainEntry(IReadOnlyList<SnapshotChainEntry> entries, string snapshotIdOrPrefix)
    {
        SnapshotChainEntry? exact = entries.FirstOrDefault(e =>
            string.Equals(e.SnapshotId, snapshotIdOrPrefix, StringComparison.OrdinalIgnoreCase));
        if (exact is not null)
        {
            return exact;
        }

        if (snapshotIdOrPrefix.Length >= 8)
        {
            SnapshotChainEntry[] prefixMatches = entries
                .Where(e => e.SnapshotId.StartsWith(snapshotIdOrPrefix, StringComparison.OrdinalIgnoreCase))
                .ToArray();
            if (prefixMatches.Length == 1)
            {
                return prefixMatches[0];
            }
        }

        return null;
    }

    private async Task<SystemSnapshot?> ReadSnapshotFileAsync(string fileName, CancellationToken cancellationToken)
    {
        string safeFileName = Path.GetFileName(fileName);
        if (string.IsNullOrWhiteSpace(safeFileName) ||
            !string.Equals(fileName, safeFileName, StringComparison.Ordinal) ||
            safeFileName.Contains("..", StringComparison.Ordinal))
        {
            return null;
        }

        string fullPath = Path.Combine(SnapshotsDirectory, safeFileName);
        if (!File.Exists(fullPath))
        {
            return null;
        }

        byte[] bytes = await File.ReadAllBytesAsync(fullPath, cancellationToken).ConfigureAwait(false);
        return JsonSerializer.Deserialize<SystemSnapshot>(bytes);
    }
}

