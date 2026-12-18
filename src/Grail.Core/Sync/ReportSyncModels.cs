using System.Text.Json.Serialization;
using Grail.Core.Snapshot;

namespace Grail.Core.Sync;

public static class EncryptedReportFormat
{
    public const string CurrentVersion = "1.0";
    public const string KdfAlgorithm = "PBKDF2-HMAC-SHA256";
    public const int DefaultKdfIterations = 600_000;
    public const int MinKdfIterations = 100_000;
    public const int SaltSizeBytes = 16;
    public const int KeySizeBytes = 32;
    public const int NonceSizeBytes = 12;
    public const int TagSizeBytes = 16;
    public const string CipherAlgorithm = "AES-256-GCM";
}

public sealed record ReportKdfMetadata(
    [property: JsonPropertyName("algorithm")] string Algorithm,
    [property: JsonPropertyName("iterations")] int Iterations,
    [property: JsonPropertyName("salt_base64")] string SaltBase64);

public sealed record WrappedKeyMetadata(
    [property: JsonPropertyName("algorithm")] string Algorithm,
    [property: JsonPropertyName("nonce_base64")] string NonceBase64,
    [property: JsonPropertyName("wrapped_key_base64")] string WrappedKeyBase64,
    [property: JsonPropertyName("tag_base64")] string TagBase64);

public sealed record EncryptedCipherPayload(
    [property: JsonPropertyName("algorithm")] string Algorithm,
    [property: JsonPropertyName("nonce_base64")] string NonceBase64,
    [property: JsonPropertyName("ciphertext_base64")] string CiphertextBase64,
    [property: JsonPropertyName("tag_base64")] string TagBase64);

/// <summary>
/// Encrypted report envelope stored remotely. Contains only minimal non-sensitive metadata
/// (format version, timestamp, hash chain fields) and AES-256-GCM ciphertext + wrapped DEK.
/// </summary>
public sealed record EncryptedReportEnvelope(
    [property: JsonPropertyName("format_version")] string FormatVersion,
    [property: JsonPropertyName("sequence")] int Sequence,
    [property: JsonPropertyName("snapshot_id")] string SnapshotId,
    [property: JsonPropertyName("captured_utc")] DateTimeOffset CapturedUtc,
    [property: JsonPropertyName("content_sha256")] string ContentSha256,
    [property: JsonPropertyName("previous_chain_hash")] string PreviousChainHash,
    [property: JsonPropertyName("chain_hash")] string ChainHash,
    [property: JsonPropertyName("kdf")] ReportKdfMetadata Kdf,
    [property: JsonPropertyName("key_wrap")] WrappedKeyMetadata KeyWrap,
    [property: JsonPropertyName("cipher")] EncryptedCipherPayload Cipher);

/// <summary>
/// Minimal pointer manifest stored at latest.json in the private remote repo.
/// </summary>
public sealed record RemoteLatestManifest(
    [property: JsonPropertyName("format_version")] string FormatVersion,
    [property: JsonPropertyName("updated_utc")] DateTimeOffset UpdatedUtc,
    [property: JsonPropertyName("blob_path")] string BlobPath,
    [property: JsonPropertyName("sequence")] int Sequence,
    [property: JsonPropertyName("snapshot_id")] string SnapshotId,
    [property: JsonPropertyName("captured_utc")] DateTimeOffset CapturedUtc,
    [property: JsonPropertyName("content_sha256")] string ContentSha256,
    [property: JsonPropertyName("previous_chain_hash")] string PreviousChainHash,
    [property: JsonPropertyName("chain_hash")] string ChainHash);

/// <summary>
/// Inner plaintext payload encrypted inside AES-256-GCM. Never written to remote storage in cleartext.
/// </summary>
internal sealed record EncryptedReportInnerPayload(
    [property: JsonPropertyName("snapshot_file_name")] string SnapshotFileName,
    [property: JsonPropertyName("snapshot_payload_base64")] string SnapshotPayloadBase64);

/// <summary>
/// Non-sensitive local sync configuration (backup attivo di default, no secrets).
/// </summary>
public sealed record ReportSyncSettings(
    [property: JsonPropertyName("enabled")] bool Enabled,
    [property: JsonPropertyName("owner")] string Owner,
    [property: JsonPropertyName("repository")] string Repository,
    [property: JsonPropertyName("branch")] string Branch,
    // Task 68: il backup nasce attivo di default; resta spento solo dopo
    // uno spegnimento manuale esplicito (AutoBackupManuallyDisabled).
    [property: JsonPropertyName("auto_backup_enabled")] bool AutoBackupEnabled = true,
    [property: JsonPropertyName("auto_backup_interval_hours")] int AutoBackupIntervalHours = ReportSyncSettings.DefaultAutoBackupIntervalHours,
    [property: JsonPropertyName("auto_backup_manually_disabled")] bool AutoBackupManuallyDisabled = false)
{
    public const int DefaultAutoBackupIntervalHours = 24;
    public const int MinAutoBackupIntervalHours = 1;
    public const int MaxAutoBackupIntervalHours = 168;

    public static ReportSyncSettings Default => new(
        Enabled: false,
        Owner: string.Empty,
        Repository: string.Empty,
        Branch: "main",
        AutoBackupEnabled: true,
        AutoBackupIntervalHours: DefaultAutoBackupIntervalHours,
        AutoBackupManuallyDisabled: false);

    public static int NormalizeAutoBackupIntervalHours(int hours) =>
        hours < MinAutoBackupIntervalHours || hours > MaxAutoBackupIntervalHours
            ? DefaultAutoBackupIntervalHours
            : hours;

    [JsonIgnore]
    public bool HasRepositoryTarget =>
        !string.IsNullOrWhiteSpace(Owner) &&
        !string.IsNullOrWhiteSpace(Repository);
}

/// <summary>
/// Local cached KEK material protected via DPAPI so the PC can encrypt reports without
/// prompting for the passphrase every time. Recovery on another device uses only the passphrase.
/// </summary>
public sealed class CachedRecoveryKek : IDisposable
{
    private readonly byte[] _kek;
    private readonly byte[] _salt;
    private bool _disposed;

    public string Algorithm { get; }
    public int Iterations { get; }

    public CachedRecoveryKek(byte[] kek, byte[] salt, int iterations, string algorithm = EncryptedReportFormat.KdfAlgorithm)
    {
        ArgumentNullException.ThrowIfNull(kek);
        ArgumentNullException.ThrowIfNull(salt);
        if (kek.Length != EncryptedReportFormat.KeySizeBytes)
        {
            throw new ArgumentException($"KEK must be {EncryptedReportFormat.KeySizeBytes} bytes.", nameof(kek));
        }

        if (salt.Length != EncryptedReportFormat.SaltSizeBytes)
        {
            throw new ArgumentException($"Salt must be {EncryptedReportFormat.SaltSizeBytes} bytes.", nameof(salt));
        }

        if (iterations < EncryptedReportFormat.MinKdfIterations)
        {
            throw new ArgumentOutOfRangeException(nameof(iterations), $"KDF iterations must be >= {EncryptedReportFormat.MinKdfIterations}.");
        }

        _kek = (byte[])kek.Clone();
        _salt = (byte[])salt.Clone();
        Iterations = iterations;
        Algorithm = algorithm;
    }

    public ReadOnlySpan<byte> KekSpan
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _kek;
        }
    }

    public ReadOnlySpan<byte> SaltSpan
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _salt;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        System.Security.Cryptography.CryptographicOperations.ZeroMemory(_kek);
        System.Security.Cryptography.CryptographicOperations.ZeroMemory(_salt);
        _disposed = true;
    }

    public override string ToString() =>
        $"CachedRecoveryKek(Algorithm={Algorithm}, Iterations={Iterations}, Disposed={_disposed})";
}

public sealed record PendingSyncItem(
    [property: JsonPropertyName("sequence")] int Sequence,
    [property: JsonPropertyName("snapshot_id")] string SnapshotId,
    [property: JsonPropertyName("captured_utc")] DateTimeOffset CapturedUtc,
    [property: JsonPropertyName("chain_hash")] string ChainHash,
    [property: JsonPropertyName("previous_chain_hash")] string PreviousChainHash,
    [property: JsonPropertyName("content_sha256")] string ContentSha256,
    [property: JsonPropertyName("remote_blob_path")] string RemoteBlobPath,
    [property: JsonPropertyName("local_blob_file_name")] string LocalBlobFileName,
    [property: JsonPropertyName("enqueued_utc")] DateTimeOffset EnqueuedUtc,
    [property: JsonPropertyName("attempt_count")] int AttemptCount,
    [property: JsonPropertyName("last_attempt_utc")] DateTimeOffset? LastAttemptUtc,
    [property: JsonPropertyName("last_error_code")] string? LastErrorCode);

public sealed record SyncQueueDocument(
    [property: JsonPropertyName("schema_version")] string SchemaVersion,
    [property: JsonPropertyName("items")] IReadOnlyList<PendingSyncItem> Items);

public sealed record SyncUploadOperationResult(
    bool IsSuccess,
    int UploadedCount,
    int PendingCount,
    int? LastHttpStatusCode,
    string Summary,
    string? ErrorMessage = null);

public enum ReportRestoreErrorKind
{
    None,
    NotConfigured,
    RemoteNotFound,
    NetworkOrRemoteError,
    InvalidFormat,
    WrongPassphraseOrTampered,
    HashChainIntegrityFailed
}

public sealed record ReportRestoreResult(
    bool IsSuccess,
    ReportRestoreErrorKind ErrorKind,
    SystemSnapshot? Snapshot,
    RemoteLatestManifest? Manifest,
    string? SnapshotFileName,
    string Summary,
    string? ErrorMessage = null);
