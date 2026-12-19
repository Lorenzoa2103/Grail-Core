using System.Text;
using System.Text.Json;
using Grail.Core.Security;
using Grail.Core.Snapshot;
using Grail.Core.Storage;

namespace Grail.Core.Sync;

public sealed record BackendReportEncryptionResult(
    bool IsReady,
    string? ErrorCode,
    string? ErrorMessage,
    EncryptedReportEnvelope? Envelope,
    SnapshotChainEntry? Entry);

/// <summary>
/// Orchestrates opt-in client-side encrypted report sync to a private remote repository (GitHub Contents API),
/// maintaining a persistent offline queue in hash-chain order, metadata-only SQLite audit, and
/// passphrase-based restore/verification without writing cleartext to disk on failure.
/// </summary>
public sealed class EncryptedReportSyncService
{
    public const string LatestManifestRemotePath = "latest.json";

    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
    private static readonly JsonSerializerOptions SerializerOptions = new() { WriteIndented = true };

    private readonly ReportSyncConfigStore _configStore;
    private readonly OfflineSyncQueueStore _queueStore;
    private readonly IReportSyncTransport _transport;
    private readonly SqliteChatStore? _auditStore;

    public EncryptedReportSyncService(
        ReportSyncConfigStore configStore,
        OfflineSyncQueueStore queueStore,
        IReportSyncTransport transport,
        SqliteChatStore? auditStore = null)
    {
        _configStore = configStore ?? throw new ArgumentNullException(nameof(configStore));
        _queueStore = queueStore ?? throw new ArgumentNullException(nameof(queueStore));
        _transport = transport ?? throw new ArgumentNullException(nameof(transport));
        _auditStore = auditStore;
    }

    public ReportSyncSettings GetSettings() => _configStore.LoadSettings();

    public bool HasGitHubToken() => _configStore.HasGitHubToken();

    public bool HasRecoveryKek() => _configStore.HasRecoveryKek();

    public Task<IReadOnlyList<PendingSyncItem>> GetPendingItemsAsync(CancellationToken cancellationToken = default) =>
        _queueStore.GetPendingItemsAsync(cancellationToken);

    /// <summary>
    /// Task 68: backup sempre attivo di default. Se è già configurato
    /// (attivo + repository) e l'utente non l'ha spento a mano in modo
    /// esplicito, all'avvio il backup automatico risulta attivo da solo.
    /// Mai configurato resta spento e guidato, niente attivazioni sorprese.
    /// </summary>
    public ReportSyncSettings EnsureAutoBackupActiveByDefault()
    {
        ReportSyncSettings settings = GetSettings();
        if (settings.AutoBackupEnabled || settings.AutoBackupManuallyDisabled ||
            !settings.Enabled || !settings.HasRepositoryTarget)
        {
            return settings;
        }

        ReportSyncSettings updated = settings with { AutoBackupEnabled = true };
        UpdateSettings(updated, triggerSource: "auto_start");
        return updated;
    }

    public void UpdateSettings(ReportSyncSettings settings, string triggerSource = "ui")
    {
        ArgumentNullException.ThrowIfNull(settings);
        _configStore.SaveSettings(settings);
        _auditStore?.RecordReportSyncAudit(
            operation: "config_update",
            triggerSource: NormalizeTrigger(triggerSource),
            isSuccess: true,
            httpStatusCode: null,
            sequence: null,
            chainHash: null,
            pendingCount: 0,
            summary: settings.Enabled ? "Enabled" : "Disabled");
    }

    public void SaveGitHubToken(string token, string triggerSource = "ui")
    {
        _configStore.SaveGitHubToken(token);
        _auditStore?.RecordReportSyncAudit(
            operation: "token_save",
            triggerSource: NormalizeTrigger(triggerSource),
            isSuccess: true,
            httpStatusCode: null,
            sequence: null,
            chainHash: null,
            pendingCount: 0,
            summary: "TokenSavedDpapi");
    }

    public void ClearGitHubToken(string triggerSource = "ui")
    {
        _configStore.ClearGitHubToken();
        _auditStore?.RecordReportSyncAudit(
            operation: "token_clear",
            triggerSource: NormalizeTrigger(triggerSource),
            isSuccess: true,
            httpStatusCode: null,
            sequence: null,
            chainHash: null,
            pendingCount: 0,
            summary: "TokenCleared");
    }

    public void SetRecoveryPassphrase(
        string passphrase,
        int iterations = EncryptedReportFormat.DefaultKdfIterations,
        string triggerSource = "ui")
    {
        _configStore.SaveRecoveryPassphrase(passphrase, iterations);
        _auditStore?.RecordReportSyncAudit(
            operation: "kek_set",
            triggerSource: NormalizeTrigger(triggerSource),
            isSuccess: true,
            httpStatusCode: null,
            sequence: null,
            chainHash: null,
            pendingCount: 0,
            summary: $"KekDerived:{EncryptedReportFormat.KdfAlgorithm}:{iterations}");
    }

    /// <summary>
    /// Encrypts a locally chained snapshot report client-side, adds it to the persistent offline queue,
    /// and attempts to flush the queue in sequence order if opt-in sync is enabled.
    /// </summary>
    public async Task<SyncUploadOperationResult> EnqueueAndSyncSnapshotAsync(
        SystemSnapshotService snapshotService,
        string? snapshotId = null,
        string triggerSource = "manual",
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(snapshotService);
        string safeTrigger = NormalizeTrigger(triggerSource);

        ReportSyncSettings settings = _configStore.LoadSettings();
        if (!settings.Enabled)
        {
            int pending = (await _queueStore.GetPendingItemsAsync(cancellationToken).ConfigureAwait(false)).Count;
            _auditStore?.RecordReportSyncAudit(
                operation: "upload",
                triggerSource: safeTrigger,
                isSuccess: false,
                httpStatusCode: null,
                sequence: null,
                chainHash: null,
                pendingCount: pending,
                summary: "SyncDisabled");

            return new SyncUploadOperationResult(
                IsSuccess: false,
                UploadedCount: 0,
                PendingCount: pending,
                LastHttpStatusCode: null,
                Summary: "SyncDisabled",
                ErrorMessage: "La sync cifrata è disattivata (opt-in richiesto nelle impostazioni).");
        }

        IReadOnlyList<SnapshotChainEntry> chainEntries = await snapshotService
            .GetChainEntriesAsync(cancellationToken)
            .ConfigureAwait(false);
        if (chainEntries.Count == 0)
        {
            return new SyncUploadOperationResult(
                IsSuccess: false,
                UploadedCount: 0,
                PendingCount: 0,
                LastHttpStatusCode: null,
                Summary: "NoSnapshots",
                ErrorMessage: "Nessuno snapshot locale disponibile da cifrare e sincronizzare.");
        }

        SnapshotChainEntry? targetEntry = string.IsNullOrWhiteSpace(snapshotId)
            ? chainEntries[^1]
            : chainEntries.FirstOrDefault(e => string.Equals(e.SnapshotId, snapshotId.Trim(), StringComparison.OrdinalIgnoreCase));

        if (targetEntry is null)
        {
            return new SyncUploadOperationResult(
                IsSuccess: false,
                UploadedCount: 0,
                PendingCount: (await _queueStore.GetPendingItemsAsync(cancellationToken).ConfigureAwait(false)).Count,
                LastHttpStatusCode: null,
                Summary: "SnapshotNotFound",
                ErrorMessage: "Snapshot richiesto non trovato nella catena hash locale.");
        }

        string safeFileName = Path.GetFileName(targetEntry.FileName);
        string snapshotPath = Path.Combine(snapshotService.SnapshotsDirectory, safeFileName);
        if (!File.Exists(snapshotPath))
        {
            return new SyncUploadOperationResult(
                IsSuccess: false,
                UploadedCount: 0,
                PendingCount: (await _queueStore.GetPendingItemsAsync(cancellationToken).ConfigureAwait(false)).Count,
                LastHttpStatusCode: null,
                Summary: "SnapshotFileMissing",
                ErrorMessage: "File snapshot locale mancante: impossibile cifrare per la sync.");
        }

        using CachedRecoveryKek? recoveryKek = _configStore.LoadRecoveryKek();
        if (recoveryKek is null)
        {
            int pending = (await _queueStore.GetPendingItemsAsync(cancellationToken).ConfigureAwait(false)).Count;
            _auditStore?.RecordReportSyncAudit(
                operation: "enqueue",
                triggerSource: safeTrigger,
                isSuccess: false,
                httpStatusCode: null,
                sequence: targetEntry.Sequence,
                chainHash: targetEntry.ChainHash,
                pendingCount: pending,
                summary: "MissingRecoveryPassphrase");

            return new SyncUploadOperationResult(
                IsSuccess: false,
                UploadedCount: 0,
                PendingCount: pending,
                LastHttpStatusCode: null,
                Summary: "MissingRecoveryPassphrase",
                ErrorMessage: "Imposta prima una passphrase di recovery per cifrare i report.");
        }

        byte[] snapshotBytes = await File.ReadAllBytesAsync(snapshotPath, cancellationToken).ConfigureAwait(false);
        EncryptedReportEnvelope envelope = ReportCryptoEngine.EncryptSnapshot(targetEntry, snapshotBytes, recoveryKek);
        PendingSyncItem queued = await _queueStore.EnqueueAsync(envelope, cancellationToken).ConfigureAwait(false);

        int pendingAfterEnqueue = (await _queueStore.GetPendingItemsAsync(cancellationToken).ConfigureAwait(false)).Count;
        _auditStore?.RecordReportSyncAudit(
            operation: "enqueue",
            triggerSource: safeTrigger,
            isSuccess: true,
            httpStatusCode: null,
            sequence: queued.Sequence,
            chainHash: queued.ChainHash,
            pendingCount: pendingAfterEnqueue,
            summary: "Enqueued");

        return await FlushQueueAsync(safeTrigger, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Encrypts a local chained snapshot into an AES-256-GCM envelope for upload to the Render backend
    /// (POST /api/reports), without requiring GitHub sync to be enabled.
    /// </summary>
    public async Task<BackendReportEncryptionResult> TryEncryptSnapshotForBackendAsync(
        SystemSnapshotService snapshotService,
        string? snapshotId = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(snapshotService);

        IReadOnlyList<SnapshotChainEntry> chainEntries = await snapshotService
            .GetChainEntriesAsync(cancellationToken)
            .ConfigureAwait(false);
        if (chainEntries.Count == 0)
        {
            return new BackendReportEncryptionResult(false, "no_snapshots", "Nessuno snapshot locale disponibile.", null, null);
        }

        SnapshotChainEntry? targetEntry = string.IsNullOrWhiteSpace(snapshotId)
            ? chainEntries[^1]
            : chainEntries.FirstOrDefault(e => string.Equals(e.SnapshotId, snapshotId.Trim(), StringComparison.OrdinalIgnoreCase));
        if (targetEntry is null)
        {
            return new BackendReportEncryptionResult(false, "snapshot_not_found", "Snapshot non trovato nella catena locale.", null, null);
        }

        string safeFileName = Path.GetFileName(targetEntry.FileName);
        string snapshotPath = Path.Combine(snapshotService.SnapshotsDirectory, safeFileName);
        if (!File.Exists(snapshotPath))
        {
            return new BackendReportEncryptionResult(false, "snapshot_file_missing", "File snapshot locale mancante.", null, targetEntry);
        }

        using CachedRecoveryKek? recoveryKek = _configStore.LoadRecoveryKek();
        if (recoveryKek is null)
        {
            return new BackendReportEncryptionResult(
                false,
                "missing_recovery_passphrase",
                "Imposta prima la frase segreta di recupero (Impostazioni → Backup GitHub) per inviare il report cifrato alla Dashboard Web.",
                null,
                targetEntry);
        }

        byte[] snapshotBytes = await File.ReadAllBytesAsync(snapshotPath, cancellationToken).ConfigureAwait(false);
        EncryptedReportEnvelope envelope = ReportCryptoEngine.EncryptSnapshot(targetEntry, snapshotBytes, recoveryKek);
        return new BackendReportEncryptionResult(true, null, null, envelope, targetEntry);
    }

    /// <summary>
    /// Uploads all pending encrypted blobs in strict ascending sequence order so the remote hash chain
    /// never has gaps or out-of-order updates. Any failed item remains in the queue for later retry.
    /// </summary>
    public async Task<SyncUploadOperationResult> FlushQueueAsync(
        string triggerSource = "manual",
        CancellationToken cancellationToken = default)
    {
        string safeTrigger = NormalizeTrigger(triggerSource);
        ReportSyncSettings settings = _configStore.LoadSettings();
        IReadOnlyList<PendingSyncItem> pendingItems = await _queueStore
            .GetPendingItemsAsync(cancellationToken)
            .ConfigureAwait(false);

        if (!settings.Enabled)
        {
            _auditStore?.RecordReportSyncAudit(
                operation: "queue_flush",
                triggerSource: safeTrigger,
                isSuccess: false,
                httpStatusCode: null,
                sequence: null,
                chainHash: null,
                pendingCount: pendingItems.Count,
                summary: "SyncDisabled");

            return new SyncUploadOperationResult(
                IsSuccess: false,
                UploadedCount: 0,
                PendingCount: pendingItems.Count,
                LastHttpStatusCode: null,
                Summary: "SyncDisabled",
                ErrorMessage: "La sync cifrata è disattivata.");
        }

        if (pendingItems.Count == 0)
        {
            _auditStore?.RecordReportSyncAudit(
                operation: "queue_flush",
                triggerSource: safeTrigger,
                isSuccess: true,
                httpStatusCode: null,
                sequence: null,
                chainHash: null,
                pendingCount: 0,
                summary: "OK:QueueEmpty");

            return new SyncUploadOperationResult(
                IsSuccess: true,
                UploadedCount: 0,
                PendingCount: 0,
                LastHttpStatusCode: null,
                Summary: "OK:QueueEmpty");
        }

        if (!settings.HasRepositoryTarget)
        {
            _auditStore?.RecordReportSyncAudit(
                operation: "queue_flush",
                triggerSource: safeTrigger,
                isSuccess: false,
                httpStatusCode: null,
                sequence: null,
                chainHash: null,
                pendingCount: pendingItems.Count,
                summary: "MissingRepoConfig");

            return new SyncUploadOperationResult(
                IsSuccess: false,
                UploadedCount: 0,
                PendingCount: pendingItems.Count,
                LastHttpStatusCode: null,
                Summary: "MissingRepoConfig",
                ErrorMessage: "Configura owner e nome del repo GitHub privato prima di sincronizzare.");
        }

        string? token;
        try
        {
            token = _configStore.ResolveGitHubToken();
        }
        catch (InvalidOperationException ex)
        {
            _auditStore?.RecordReportSyncAudit(
                operation: "queue_flush",
                triggerSource: safeTrigger,
                isSuccess: false,
                httpStatusCode: null,
                sequence: null,
                chainHash: null,
                pendingCount: pendingItems.Count,
                summary: "TokenDpapiError");

            return new SyncUploadOperationResult(
                IsSuccess: false,
                UploadedCount: 0,
                PendingCount: pendingItems.Count,
                LastHttpStatusCode: null,
                Summary: "TokenDpapiError",
                ErrorMessage: ex.Message);
        }

        if (string.IsNullOrWhiteSpace(token))
        {
            _auditStore?.RecordReportSyncAudit(
                operation: "queue_flush",
                triggerSource: safeTrigger,
                isSuccess: false,
                httpStatusCode: null,
                sequence: null,
                chainHash: null,
                pendingCount: pendingItems.Count,
                summary: "MissingGitHubToken");

            return new SyncUploadOperationResult(
                IsSuccess: false,
                UploadedCount: 0,
                PendingCount: pendingItems.Count,
                LastHttpStatusCode: null,
                Summary: "MissingGitHubToken",
                ErrorMessage: "Inserisci il fine-grained token GitHub (protetto in DPAPI) prima di sincronizzare.");
        }

        var target = new SyncRemoteTarget(settings.Owner, settings.Repository, settings.Branch, token);
        int uploadedCount = 0;
        int? lastHttpStatus = null;

        foreach (PendingSyncItem item in pendingItems.OrderBy(i => i.Sequence))
        {
            cancellationToken.ThrowIfCancellationRequested();

            byte[]? blobBytes = await _queueStore.ReadPendingBlobBytesAsync(item, cancellationToken).ConfigureAwait(false);
            if (blobBytes is null)
            {
                await _queueStore.MarkAttemptFailedAsync(item.Sequence, item.ChainHash, "LocalBlobMissing", cancellationToken).ConfigureAwait(false);
                int remaining = (await _queueStore.GetPendingItemsAsync(cancellationToken).ConfigureAwait(false)).Count;
                _auditStore?.RecordReportSyncAudit(
                    operation: "upload",
                    triggerSource: safeTrigger,
                    isSuccess: false,
                    httpStatusCode: null,
                    sequence: item.Sequence,
                    chainHash: item.ChainHash,
                    pendingCount: remaining,
                    summary: "Failed:LocalBlobMissing");

                return new SyncUploadOperationResult(
                    IsSuccess: false,
                    UploadedCount: uploadedCount,
                    PendingCount: remaining,
                    LastHttpStatusCode: lastHttpStatus,
                    Summary: "Failed:LocalBlobMissing",
                    ErrorMessage: "Blob cifrato locale mancante nella coda di sync.");
            }

            string blobCommitMessage = $"sync: encrypted report seq {item.Sequence} ({ShortHash(item.ChainHash)})";
            RemoteFileWriteResult blobWrite = await _transport
                .PutFileAsync(target, item.RemoteBlobPath, blobBytes, blobCommitMessage, cancellationToken)
                .ConfigureAwait(false);
            lastHttpStatus = blobWrite.HttpStatusCode;

            if (!blobWrite.IsSuccess)
            {
                await _queueStore.MarkAttemptFailedAsync(item.Sequence, item.ChainHash, blobWrite.ErrorCode, cancellationToken).ConfigureAwait(false);
                int remaining = (await _queueStore.GetPendingItemsAsync(cancellationToken).ConfigureAwait(false)).Count;
                _auditStore?.RecordReportSyncAudit(
                    operation: "upload",
                    triggerSource: safeTrigger,
                    isSuccess: false,
                    httpStatusCode: blobWrite.HttpStatusCode,
                    sequence: item.Sequence,
                    chainHash: item.ChainHash,
                    pendingCount: remaining,
                    summary: $"QueuedRetry:{blobWrite.ErrorCode}");

                return new SyncUploadOperationResult(
                    IsSuccess: false,
                    UploadedCount: uploadedCount,
                    PendingCount: remaining,
                    LastHttpStatusCode: blobWrite.HttpStatusCode,
                    Summary: $"QueuedRetry:{blobWrite.ErrorCode}",
                    ErrorMessage: SecretRedactor.Redact(blobWrite.ErrorMessage, token));
            }

            var manifest = new RemoteLatestManifest(
                FormatVersion: EncryptedReportFormat.CurrentVersion,
                UpdatedUtc: DateTimeOffset.UtcNow,
                BlobPath: item.RemoteBlobPath,
                Sequence: item.Sequence,
                SnapshotId: item.SnapshotId,
                CapturedUtc: item.CapturedUtc,
                ContentSha256: item.ContentSha256,
                PreviousChainHash: item.PreviousChainHash,
                ChainHash: item.ChainHash);
            byte[] manifestBytes = Utf8NoBom.GetBytes(JsonSerializer.Serialize(manifest, SerializerOptions));
            string manifestCommitMessage = $"sync: update latest manifest seq {item.Sequence} ({ShortHash(item.ChainHash)})";

            RemoteFileWriteResult manifestWrite = await _transport
                .PutFileAsync(target, LatestManifestRemotePath, manifestBytes, manifestCommitMessage, cancellationToken)
                .ConfigureAwait(false);
            lastHttpStatus = manifestWrite.HttpStatusCode;

            if (!manifestWrite.IsSuccess)
            {
                await _queueStore.MarkAttemptFailedAsync(item.Sequence, item.ChainHash, manifestWrite.ErrorCode, cancellationToken).ConfigureAwait(false);
                int remaining = (await _queueStore.GetPendingItemsAsync(cancellationToken).ConfigureAwait(false)).Count;
                _auditStore?.RecordReportSyncAudit(
                    operation: "upload",
                    triggerSource: safeTrigger,
                    isSuccess: false,
                    httpStatusCode: manifestWrite.HttpStatusCode,
                    sequence: item.Sequence,
                    chainHash: item.ChainHash,
                    pendingCount: remaining,
                    summary: $"QueuedRetry:Manifest:{manifestWrite.ErrorCode}");

                return new SyncUploadOperationResult(
                    IsSuccess: false,
                    UploadedCount: uploadedCount,
                    PendingCount: remaining,
                    LastHttpStatusCode: manifestWrite.HttpStatusCode,
                    Summary: $"QueuedRetry:Manifest:{manifestWrite.ErrorCode}",
                    ErrorMessage: SecretRedactor.Redact(manifestWrite.ErrorMessage, token));
            }

            await _queueStore.RemoveCompletedAsync(item.Sequence, item.ChainHash, cancellationToken).ConfigureAwait(false);
            uploadedCount++;
            int remainingNow = (await _queueStore.GetPendingItemsAsync(cancellationToken).ConfigureAwait(false)).Count;
            _auditStore?.RecordReportSyncAudit(
                operation: "upload",
                triggerSource: safeTrigger,
                isSuccess: true,
                httpStatusCode: manifestWrite.HttpStatusCode,
                sequence: item.Sequence,
                chainHash: item.ChainHash,
                pendingCount: remainingNow,
                summary: $"OK:Seq{item.Sequence}");
        }

        return new SyncUploadOperationResult(
            IsSuccess: true,
            UploadedCount: uploadedCount,
            PendingCount: 0,
            LastHttpStatusCode: lastHttpStatus,
            Summary: $"OK:Uploaded{uploadedCount}");
    }

    /// <summary>
    /// Downloads latest.json and the referenced encrypted blob from the remote repo, decrypts in memory
    /// and verifies AES-GCM integrity + SHA-256 hash chain. Never writes cleartext to disk and never
    /// restores or changes the state of this PC: it only proves the latest report is readable.
    /// When <paramref name="recoveryPassphrase"/> is empty, the recovery key already saved on this PC
    /// is used, so a passphrase saved in the configuration is not asked again. An explicitly entered
    /// passphrase always takes precedence (needed on another PC or for a report encrypted with an
    /// older passphrase).
    /// </summary>
    public async Task<ReportRestoreResult> RestoreAndVerifyLatestAsync(
        string? recoveryPassphrase,
        SyncRemoteTarget? explicitTarget = null,
        string triggerSource = "manual",
        CancellationToken cancellationToken = default)
    {
        string safeTrigger = NormalizeTrigger(triggerSource);

        SyncRemoteTarget? target = explicitTarget;
        if (target is null)
        {
            ReportSyncSettings settings = _configStore.LoadSettings();
            if (!settings.HasRepositoryTarget)
            {
                return RecordAndReturnRestore(
                    safeTrigger,
                    null,
                    new ReportRestoreResult(
                        IsSuccess: false,
                        ErrorKind: ReportRestoreErrorKind.NotConfigured,
                        Snapshot: null,
                        Manifest: null,
                        SnapshotFileName: null,
                        Summary: "Failed:MissingRepoConfig",
                        ErrorMessage: "Configura owner e nome del repo GitHub privato prima del restore."));
            }

            string? token = _configStore.ResolveGitHubToken();
            if (string.IsNullOrWhiteSpace(token))
            {
                return RecordAndReturnRestore(
                    safeTrigger,
                    null,
                    new ReportRestoreResult(
                        IsSuccess: false,
                        ErrorKind: ReportRestoreErrorKind.NotConfigured,
                        Snapshot: null,
                        Manifest: null,
                        SnapshotFileName: null,
                        Summary: "Failed:MissingGitHubToken",
                        ErrorMessage: "Inserisci il token GitHub prima del restore."));
            }

            target = new SyncRemoteTarget(settings.Owner, settings.Repository, settings.Branch, token);
        }

        RemoteFileReadResult manifestRead = await _transport
            .GetFileAsync(target, LatestManifestRemotePath, cancellationToken)
            .ConfigureAwait(false);

        if (!manifestRead.IsSuccess)
        {
            return RecordAndReturnRestore(
                safeTrigger,
                manifestRead.HttpStatusCode,
                new ReportRestoreResult(
                    IsSuccess: false,
                    ErrorKind: ReportRestoreErrorKind.NetworkOrRemoteError,
                    Snapshot: null,
                    Manifest: null,
                    SnapshotFileName: null,
                    Summary: $"Failed:Manifest:{manifestRead.ErrorCode}",
                    ErrorMessage: SecretRedactor.Redact(manifestRead.ErrorMessage, target.AccessToken)));
        }

        if (!manifestRead.Exists || manifestRead.ContentBytes is null)
        {
            return RecordAndReturnRestore(
                safeTrigger,
                manifestRead.HttpStatusCode,
                new ReportRestoreResult(
                    IsSuccess: false,
                    ErrorKind: ReportRestoreErrorKind.RemoteNotFound,
                    Snapshot: null,
                    Manifest: null,
                    SnapshotFileName: null,
                    Summary: "Failed:RemoteManifestNotFound",
                    ErrorMessage: "Nessun report sincronizzato trovato nel repo remoto (latest.json assente)."));
        }

        RemoteLatestManifest? manifest;
        try
        {
            manifest = JsonSerializer.Deserialize<RemoteLatestManifest>(manifestRead.ContentBytes);
        }
        catch (JsonException)
        {
            manifest = null;
        }

        if (manifest is null || string.IsNullOrWhiteSpace(manifest.BlobPath) || manifest.BlobPath.Contains("..", StringComparison.Ordinal))
        {
            return RecordAndReturnRestore(
                safeTrigger,
                manifestRead.HttpStatusCode,
                new ReportRestoreResult(
                    IsSuccess: false,
                    ErrorKind: ReportRestoreErrorKind.InvalidFormat,
                    Snapshot: null,
                    Manifest: null,
                    SnapshotFileName: null,
                    Summary: "Failed:InvalidManifest",
                    ErrorMessage: "Manifest remoto latest.json corrotto o non valido."));
        }

        RemoteFileReadResult blobRead = await _transport
            .GetFileAsync(target, manifest.BlobPath, cancellationToken)
            .ConfigureAwait(false);

        if (!blobRead.IsSuccess)
        {
            return RecordAndReturnRestore(
                safeTrigger,
                blobRead.HttpStatusCode,
                new ReportRestoreResult(
                    IsSuccess: false,
                    ErrorKind: ReportRestoreErrorKind.NetworkOrRemoteError,
                    Snapshot: null,
                    Manifest: manifest,
                    SnapshotFileName: null,
                    Summary: $"Failed:Blob:{blobRead.ErrorCode}",
                    ErrorMessage: SecretRedactor.Redact(blobRead.ErrorMessage, target.AccessToken)));
        }

        if (!blobRead.Exists || blobRead.ContentBytes is null)
        {
            return RecordAndReturnRestore(
                safeTrigger,
                blobRead.HttpStatusCode,
                new ReportRestoreResult(
                    IsSuccess: false,
                    ErrorKind: ReportRestoreErrorKind.RemoteNotFound,
                    Snapshot: null,
                    Manifest: manifest,
                    SnapshotFileName: null,
                    Summary: "Failed:RemoteBlobNotFound",
                    ErrorMessage: "Blob cifrato referenziato da latest.json non trovato nel repo remoto."));
        }

        EncryptedReportEnvelope? envelope;
        try
        {
            envelope = JsonSerializer.Deserialize<EncryptedReportEnvelope>(blobRead.ContentBytes);
        }
        catch (JsonException)
        {
            envelope = null;
        }

        if (envelope is null)
        {
            return RecordAndReturnRestore(
                safeTrigger,
                blobRead.HttpStatusCode,
                new ReportRestoreResult(
                    IsSuccess: false,
                    ErrorKind: ReportRestoreErrorKind.InvalidFormat,
                    Snapshot: null,
                    Manifest: manifest,
                    SnapshotFileName: null,
                    Summary: "Failed:InvalidEnvelopeJson",
                    ErrorMessage: "Blob cifrato remoto non è un envelope JSON valido."));
        }

        ReportRestoreResult verified;
        if (!string.IsNullOrWhiteSpace(recoveryPassphrase))
        {
            verified = ReportCryptoEngine.DecryptAndVerify(envelope, recoveryPassphrase, manifest);
        }
        else
        {
            using CachedRecoveryKek? cachedKek = _configStore.LoadRecoveryKek();
            verified = cachedKek is null
                ? new ReportRestoreResult(
                    IsSuccess: false,
                    ErrorKind: ReportRestoreErrorKind.WrongPassphraseOrTampered,
                    Snapshot: null,
                    Manifest: manifest,
                    SnapshotFileName: null,
                    Summary: "Failed:MissingRecoveryPassphrase",
                    ErrorMessage: "Inserisci e salva prima la frase segreta di recupero nella configurazione, oppure scrivila nel campo dedicato per questa verifica. Nessun file è stato scritto su disco.")
                : ReportCryptoEngine.DecryptAndVerifyWithCachedKek(envelope, cachedKek, manifest);
        }

        return RecordAndReturnRestore(safeTrigger, blobRead.HttpStatusCode, verified);
    }

    private ReportRestoreResult RecordAndReturnRestore(
        string triggerSource,
        int? httpStatusCode,
        ReportRestoreResult result)
    {
        _auditStore?.RecordReportSyncAudit(
            operation: "restore_verify",
            triggerSource: triggerSource,
            isSuccess: result.IsSuccess,
            httpStatusCode: httpStatusCode,
            sequence: result.Manifest?.Sequence,
            chainHash: result.Manifest?.ChainHash,
            pendingCount: 0,
            summary: result.Summary);

        return result;
    }

    private static string NormalizeTrigger(string? triggerSource) =>
        string.IsNullOrWhiteSpace(triggerSource) ? "manual" : triggerSource.Trim();

    private static string ShortHash(string hash) =>
        string.IsNullOrWhiteSpace(hash) ? "none" : (hash.Length > 12 ? hash[..12] : hash);
}
