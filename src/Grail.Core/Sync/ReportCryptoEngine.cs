using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Grail.Core.Snapshot;

namespace Grail.Core.Sync;

/// <summary>
/// Client-side AES-256-GCM encryption with per-report random DEK and PBKDF2-HMAC-SHA256 key wrapping.
/// Recovery from another device requires only the recovery passphrase and the encrypted envelope.
/// </summary>
public static class ReportCryptoEngine
{
    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    public static CachedRecoveryKek DeriveRecoveryKek(
        string passphrase,
        byte[]? salt = null,
        int iterations = EncryptedReportFormat.DefaultKdfIterations)
    {
        if (string.IsNullOrWhiteSpace(passphrase))
        {
            throw new ArgumentException("La passphrase di recovery non può essere vuota.", nameof(passphrase));
        }

        if (iterations < EncryptedReportFormat.MinKdfIterations)
        {
            throw new ArgumentOutOfRangeException(
                nameof(iterations),
                $"Il numero di iterazioni KDF deve essere almeno {EncryptedReportFormat.MinKdfIterations}.");
        }

        byte[] effectiveSalt = salt is null
            ? RandomNumberGenerator.GetBytes(EncryptedReportFormat.SaltSizeBytes)
            : (byte[])salt.Clone();

        if (effectiveSalt.Length != EncryptedReportFormat.SaltSizeBytes)
        {
            throw new ArgumentException($"Il salt KDF deve essere di {EncryptedReportFormat.SaltSizeBytes} byte.", nameof(salt));
        }

        byte[] passphraseBytes = Utf8NoBom.GetBytes(passphrase);
        byte[] kek = new byte[EncryptedReportFormat.KeySizeBytes];
        try
        {
            Rfc2898DeriveBytes.Pbkdf2(
                passphraseBytes,
                effectiveSalt,
                kek,
                iterations,
                HashAlgorithmName.SHA256);

            return new CachedRecoveryKek(kek, effectiveSalt, iterations, EncryptedReportFormat.KdfAlgorithm);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(passphraseBytes);
            CryptographicOperations.ZeroMemory(kek);
            CryptographicOperations.ZeroMemory(effectiveSalt);
        }
    }

    public static EncryptedReportEnvelope EncryptSnapshot(
        SnapshotChainEntry chainEntry,
        byte[] snapshotUtf8Bytes,
        CachedRecoveryKek recoveryKek)
    {
        ArgumentNullException.ThrowIfNull(chainEntry);
        ArgumentNullException.ThrowIfNull(snapshotUtf8Bytes);
        ArgumentNullException.ThrowIfNull(recoveryKek);

        string actualContentSha = SnapshotHashChainStore.ComputeSha256Hex(snapshotUtf8Bytes);
        if (!string.Equals(actualContentSha, chainEntry.ContentSha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Hash SHA-256 del contenuto snapshot non coerente con la catena locale.");
        }

        string safeFileName = Path.GetFileName(chainEntry.FileName);
        var inner = new EncryptedReportInnerPayload(
            SnapshotFileName: safeFileName,
            SnapshotPayloadBase64: Convert.ToBase64String(snapshotUtf8Bytes));
        byte[] innerPlaintext = JsonSerializer.SerializeToUtf8Bytes(inner);

        byte[] dek = RandomNumberGenerator.GetBytes(EncryptedReportFormat.KeySizeBytes);
        byte[] wrapNonce = RandomNumberGenerator.GetBytes(EncryptedReportFormat.NonceSizeBytes);
        byte[] wrappedDek = new byte[EncryptedReportFormat.KeySizeBytes];
        byte[] wrapTag = new byte[EncryptedReportFormat.TagSizeBytes];

        byte[] payloadNonce = RandomNumberGenerator.GetBytes(EncryptedReportFormat.NonceSizeBytes);
        byte[] ciphertext = new byte[innerPlaintext.Length];
        byte[] payloadTag = new byte[EncryptedReportFormat.TagSizeBytes];

        byte[] aad = BuildAssociatedData(
            EncryptedReportFormat.CurrentVersion,
            chainEntry.Sequence,
            chainEntry.SnapshotId,
            chainEntry.CapturedUtc,
            chainEntry.ContentSha256,
            chainEntry.PreviousChainHash,
            chainEntry.ChainHash);

        try
        {
            using (var wrapAes = new AesGcm(recoveryKek.KekSpan, EncryptedReportFormat.TagSizeBytes))
            {
                wrapAes.Encrypt(wrapNonce, dek, wrappedDek, wrapTag, aad);
            }

            using (var payloadAes = new AesGcm(dek, EncryptedReportFormat.TagSizeBytes))
            {
                payloadAes.Encrypt(payloadNonce, innerPlaintext, ciphertext, payloadTag, aad);
            }

            return new EncryptedReportEnvelope(
                FormatVersion: EncryptedReportFormat.CurrentVersion,
                Sequence: chainEntry.Sequence,
                SnapshotId: chainEntry.SnapshotId,
                CapturedUtc: chainEntry.CapturedUtc.ToUniversalTime(),
                ContentSha256: chainEntry.ContentSha256.ToLowerInvariant(),
                PreviousChainHash: chainEntry.PreviousChainHash.ToLowerInvariant(),
                ChainHash: chainEntry.ChainHash.ToLowerInvariant(),
                Kdf: new ReportKdfMetadata(
                    Algorithm: recoveryKek.Algorithm,
                    Iterations: recoveryKek.Iterations,
                    SaltBase64: Convert.ToBase64String(recoveryKek.SaltSpan)),
                KeyWrap: new WrappedKeyMetadata(
                    Algorithm: EncryptedReportFormat.CipherAlgorithm,
                    NonceBase64: Convert.ToBase64String(wrapNonce),
                    WrappedKeyBase64: Convert.ToBase64String(wrappedDek),
                    TagBase64: Convert.ToBase64String(wrapTag)),
                Cipher: new EncryptedCipherPayload(
                    Algorithm: EncryptedReportFormat.CipherAlgorithm,
                    NonceBase64: Convert.ToBase64String(payloadNonce),
                    CiphertextBase64: Convert.ToBase64String(ciphertext),
                    TagBase64: Convert.ToBase64String(payloadTag)));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(innerPlaintext);
            CryptographicOperations.ZeroMemory(dek);
        }
    }

    public static ReportRestoreResult DecryptAndVerify(
        EncryptedReportEnvelope envelope,
        string passphrase,
        RemoteLatestManifest? manifest = null)
    {
        ArgumentNullException.ThrowIfNull(envelope);

        if (string.IsNullOrWhiteSpace(passphrase))
        {
            return new ReportRestoreResult(
                IsSuccess: false,
                ErrorKind: ReportRestoreErrorKind.WrongPassphraseOrTampered,
                Snapshot: null,
                Manifest: manifest,
                SnapshotFileName: null,
                Summary: "Failed:EmptyPassphrase",
                ErrorMessage: "Inserisci la frase segreta di recupero per decifrare il report.");
        }

        return DecryptAndVerifyCore(
            envelope,
            manifest,
            salt => DeriveRecoveryKek(passphrase, salt, envelope.Kdf!.Iterations),
            disposeResolvedKek: true,
            kekMismatchSummary: "Failed:EmptyPassphrase",
            kekMismatchMessage: "Inserisci la frase segreta di recupero per decifrare il report.");
    }

    /// <summary>
    /// Decrypts and verifies a report with the recovery key already saved on this PC
    /// (protected by the operating system), without asking for the passphrase again.
    /// If the report was encrypted with an older passphrase, the saved key does not
    /// match its KDF metadata and the caller must ask for that older passphrase.
    /// Never writes cleartext to disk.
    /// </summary>
    public static ReportRestoreResult DecryptAndVerifyWithCachedKek(
        EncryptedReportEnvelope envelope,
        CachedRecoveryKek cachedKek,
        RemoteLatestManifest? manifest = null)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        ArgumentNullException.ThrowIfNull(cachedKek);

        return DecryptAndVerifyCore(
            envelope,
            manifest,
            salt => string.Equals(cachedKek.Algorithm, envelope.Kdf!.Algorithm, StringComparison.Ordinal) &&
                    cachedKek.Iterations == envelope.Kdf!.Iterations &&
                    CryptographicOperations.FixedTimeEquals(cachedKek.SaltSpan, salt)
                ? cachedKek
                : null,
            disposeResolvedKek: false,
            kekMismatchSummary: "Failed:SavedRecoveryKeyMismatch",
            kekMismatchMessage: "La frase segreta salvata su questo PC non corrisponde a quella usata per questo report. Inserisci la frase segreta precedente nel campo dedicato e riprova: nessun file è stato scritto su disco.");
    }

    private static ReportRestoreResult DecryptAndVerifyCore(
        EncryptedReportEnvelope envelope,
        RemoteLatestManifest? manifest,
        Func<byte[], CachedRecoveryKek?> resolveKek,
        bool disposeResolvedKek,
        string kekMismatchSummary,
        string kekMismatchMessage)
    {

        if (!string.Equals(envelope.FormatVersion, EncryptedReportFormat.CurrentVersion, StringComparison.Ordinal))
        {
            return new ReportRestoreResult(
                IsSuccess: false,
                ErrorKind: ReportRestoreErrorKind.InvalidFormat,
                Snapshot: null,
                Manifest: manifest,
                SnapshotFileName: null,
                Summary: "Failed:UnsupportedFormatVersion",
                ErrorMessage: $"Versione formato blob non supportata: {envelope.FormatVersion}.");
        }

        if (envelope.Kdf is null ||
            !string.Equals(envelope.Kdf.Algorithm, EncryptedReportFormat.KdfAlgorithm, StringComparison.Ordinal) ||
            envelope.Kdf.Iterations < EncryptedReportFormat.MinKdfIterations ||
            envelope.KeyWrap is null ||
            !string.Equals(envelope.KeyWrap.Algorithm, EncryptedReportFormat.CipherAlgorithm, StringComparison.Ordinal) ||
            envelope.Cipher is null ||
            !string.Equals(envelope.Cipher.Algorithm, EncryptedReportFormat.CipherAlgorithm, StringComparison.Ordinal))
        {
            return new ReportRestoreResult(
                IsSuccess: false,
                ErrorKind: ReportRestoreErrorKind.InvalidFormat,
                Snapshot: null,
                Manifest: manifest,
                SnapshotFileName: null,
                Summary: "Failed:InvalidCryptoHeader",
                ErrorMessage: "Intestazione crittografica del blob non valida o non supportata.");
        }

        byte[] salt;
        byte[] wrapNonce;
        byte[] wrappedDek;
        byte[] wrapTag;
        byte[] payloadNonce;
        byte[] ciphertext;
        byte[] payloadTag;
        try
        {
            salt = Convert.FromBase64String(envelope.Kdf.SaltBase64);
            wrapNonce = Convert.FromBase64String(envelope.KeyWrap.NonceBase64);
            wrappedDek = Convert.FromBase64String(envelope.KeyWrap.WrappedKeyBase64);
            wrapTag = Convert.FromBase64String(envelope.KeyWrap.TagBase64);
            payloadNonce = Convert.FromBase64String(envelope.Cipher.NonceBase64);
            ciphertext = Convert.FromBase64String(envelope.Cipher.CiphertextBase64);
            payloadTag = Convert.FromBase64String(envelope.Cipher.TagBase64);
        }
        catch (FormatException)
        {
            return new ReportRestoreResult(
                IsSuccess: false,
                ErrorKind: ReportRestoreErrorKind.InvalidFormat,
                Snapshot: null,
                Manifest: manifest,
                SnapshotFileName: null,
                Summary: "Failed:InvalidBase64",
                ErrorMessage: "Blob cifrato corrotto (codifica Base64 non valida).");
        }

        if (salt.Length != EncryptedReportFormat.SaltSizeBytes ||
            wrapNonce.Length != EncryptedReportFormat.NonceSizeBytes ||
            wrappedDek.Length != EncryptedReportFormat.KeySizeBytes ||
            wrapTag.Length != EncryptedReportFormat.TagSizeBytes ||
            payloadNonce.Length != EncryptedReportFormat.NonceSizeBytes ||
            payloadTag.Length != EncryptedReportFormat.TagSizeBytes)
        {
            return new ReportRestoreResult(
                IsSuccess: false,
                ErrorKind: ReportRestoreErrorKind.InvalidFormat,
                Snapshot: null,
                Manifest: manifest,
                SnapshotFileName: null,
                Summary: "Failed:InvalidCryptoSizes",
                ErrorMessage: "Dimensioni dei parametri crittografici nel blob non valide.");
        }

        byte[] aad = BuildAssociatedData(
            envelope.FormatVersion,
            envelope.Sequence,
            envelope.SnapshotId,
            envelope.CapturedUtc,
            envelope.ContentSha256,
            envelope.PreviousChainHash,
            envelope.ChainHash);

        CachedRecoveryKek? resolvedKek = resolveKek(salt);
        if (resolvedKek is null)
        {
            return new ReportRestoreResult(
                IsSuccess: false,
                ErrorKind: ReportRestoreErrorKind.WrongPassphraseOrTampered,
                Snapshot: null,
                Manifest: manifest,
                SnapshotFileName: null,
                Summary: kekMismatchSummary,
                ErrorMessage: kekMismatchMessage);
        }

        byte[] dek = new byte[EncryptedReportFormat.KeySizeBytes];
        byte[] innerPlaintext = new byte[ciphertext.Length];

        try
        {
            using (var wrapAes = new AesGcm(resolvedKek.KekSpan, EncryptedReportFormat.TagSizeBytes))
            {
                wrapAes.Decrypt(wrapNonce, wrappedDek, wrapTag, dek, aad);
            }

            using (var payloadAes = new AesGcm(dek, EncryptedReportFormat.TagSizeBytes))
            {
                payloadAes.Decrypt(payloadNonce, ciphertext, payloadTag, innerPlaintext, aad);
            }

            EncryptedReportInnerPayload? inner = JsonSerializer.Deserialize<EncryptedReportInnerPayload>(innerPlaintext);
            if (inner is null ||
                string.IsNullOrWhiteSpace(inner.SnapshotFileName) ||
                string.IsNullOrWhiteSpace(inner.SnapshotPayloadBase64))
            {
                return new ReportRestoreResult(
                    IsSuccess: false,
                    ErrorKind: ReportRestoreErrorKind.InvalidFormat,
                    Snapshot: null,
                    Manifest: manifest,
                    SnapshotFileName: null,
                    Summary: "Failed:InvalidInnerPayload",
                    ErrorMessage: "Payload decifrato incompleto o non valido.");
            }

            byte[] snapshotBytes = Convert.FromBase64String(inner.SnapshotPayloadBase64);
            string actualContentSha = SnapshotHashChainStore.ComputeSha256Hex(snapshotBytes);
            if (!string.Equals(actualContentSha, envelope.ContentSha256, StringComparison.OrdinalIgnoreCase))
            {
                return new ReportRestoreResult(
                    IsSuccess: false,
                    ErrorKind: ReportRestoreErrorKind.HashChainIntegrityFailed,
                    Snapshot: null,
                    Manifest: manifest,
                    SnapshotFileName: null,
                    Summary: "Failed:ContentHashMismatch",
                    ErrorMessage: "Verifica integrità fallita: hash SHA-256 del report non corrisponde.");
            }

            string recomputedChainHash = SnapshotHashChainStore.ComputeChainHash(
                envelope.Sequence,
                envelope.SnapshotId,
                envelope.CapturedUtc,
                inner.SnapshotFileName,
                envelope.ContentSha256,
                envelope.PreviousChainHash);

            if (!string.Equals(recomputedChainHash, envelope.ChainHash, StringComparison.OrdinalIgnoreCase))
            {
                return new ReportRestoreResult(
                    IsSuccess: false,
                    ErrorKind: ReportRestoreErrorKind.HashChainIntegrityFailed,
                    Snapshot: null,
                    Manifest: manifest,
                    SnapshotFileName: null,
                    Summary: "Failed:ChainHashMismatch",
                    ErrorMessage: "Verifica hash chain fallita: chain_hash non coerente con i metadati del report.");
            }

            if (manifest is not null &&
                (!string.Equals(manifest.ChainHash, envelope.ChainHash, StringComparison.OrdinalIgnoreCase) ||
                 !string.Equals(manifest.ContentSha256, envelope.ContentSha256, StringComparison.OrdinalIgnoreCase) ||
                 manifest.Sequence != envelope.Sequence))
            {
                return new ReportRestoreResult(
                    IsSuccess: false,
                    ErrorKind: ReportRestoreErrorKind.HashChainIntegrityFailed,
                    Snapshot: null,
                    Manifest: manifest,
                    SnapshotFileName: null,
                    Summary: "Failed:ManifestMismatch",
                    ErrorMessage: "Verifica integrità fallita: il manifest remoto non corrisponde al blob cifrato.");
            }

            SystemSnapshot? snapshot = JsonSerializer.Deserialize<SystemSnapshot>(snapshotBytes);
            if (snapshot is null ||
                !string.Equals(snapshot.SnapshotId, envelope.SnapshotId, StringComparison.OrdinalIgnoreCase))
            {
                return new ReportRestoreResult(
                    IsSuccess: false,
                    ErrorKind: ReportRestoreErrorKind.HashChainIntegrityFailed,
                    Snapshot: null,
                    Manifest: manifest,
                    SnapshotFileName: null,
                    Summary: "Failed:SnapshotIdMismatch",
                    ErrorMessage: "Verifica integrità fallita: snapshot_id nel report decifrato non corrisponde.");
            }

            return new ReportRestoreResult(
                IsSuccess: true,
                ErrorKind: ReportRestoreErrorKind.None,
                Snapshot: snapshot,
                Manifest: manifest,
                SnapshotFileName: Path.GetFileName(inner.SnapshotFileName),
                Summary: $"OK:Seq{envelope.Sequence}");
        }
        catch (AuthenticationTagMismatchException)
        {
            return new ReportRestoreResult(
                IsSuccess: false,
                ErrorKind: ReportRestoreErrorKind.WrongPassphraseOrTampered,
                Snapshot: null,
                Manifest: manifest,
                SnapshotFileName: null,
                Summary: "Failed:AuthTagMismatch",
                ErrorMessage: "Decifratura fallita: frase segreta errata oppure report cifrato manomesso. Nessun file scritto su disco.");
        }
        catch (CryptographicException)
        {
            return new ReportRestoreResult(
                IsSuccess: false,
                ErrorKind: ReportRestoreErrorKind.WrongPassphraseOrTampered,
                Snapshot: null,
                Manifest: manifest,
                SnapshotFileName: null,
                Summary: "Failed:CryptoError",
                ErrorMessage: "Decifratura fallita: errore crittografico (frase segreta errata o report corrotto). Nessun file scritto su disco.");
        }
        catch (JsonException)
        {
            return new ReportRestoreResult(
                IsSuccess: false,
                ErrorKind: ReportRestoreErrorKind.InvalidFormat,
                Snapshot: null,
                Manifest: manifest,
                SnapshotFileName: null,
                Summary: "Failed:InvalidJson",
                ErrorMessage: "Contenuto decifrato non è un JSON snapshot valido.");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(dek);
            CryptographicOperations.ZeroMemory(innerPlaintext);
            if (disposeResolvedKek)
            {
                resolvedKek.Dispose();
            }
        }
    }

    private static byte[] BuildAssociatedData(
        string formatVersion,
        int sequence,
        string snapshotId,
        DateTimeOffset capturedUtc,
        string contentSha256,
        string previousChainHash,
        string chainHash)
    {
        string canonical = string.Join(
            '|',
            formatVersion,
            sequence.ToString(CultureInfo.InvariantCulture),
            snapshotId,
            capturedUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
            contentSha256.ToLowerInvariant(),
            previousChainHash.ToLowerInvariant(),
            chainHash.ToLowerInvariant());
        return Utf8NoBom.GetBytes(canonical);
    }
}
