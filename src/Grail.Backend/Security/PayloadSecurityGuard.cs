using System.Text.Json;
using System.Text.RegularExpressions;
using Grail.Core.Sync;

namespace Grail.Backend.Security;

public sealed record PayloadValidationResult(bool IsValid, string? ErrorCode = null, string? ErrorMessage = null)
{
    public static PayloadValidationResult Ok() => new(true);
    public static PayloadValidationResult Fail(string code, string message) => new(false, code, message);
}

/// <summary>
/// Enforces the backend zero-cleartext and zero-secret boundary:
/// rejects unencrypted PC snapshots, Gemini API keys, GitHub tokens, passphrases, and private keys.
/// </summary>
public static partial class PayloadSecurityGuard
{
    public const int MaxCiphertextBytes = 1_572_864; // 1.5 MB
    public const int MaxDeviceIdLength = 64;

    private static readonly HashSet<string> ForbiddenEnvelopePropertyNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "hardware",
        "windows_build",
        "drivers",
        "installed_apps",
        "services",
        "network",
        "disks",
        "recent_errors",
        "plaintext",
        "raw_snapshot",
        "snapshot_json",
        "snapshot_payload_base64",
        "passphrase",
        "recovery_passphrase",
        "grail_gemini_api_key",
        "gemini_api_key",
        "api_key",
        "dek",
        "kek",
        "token",
        "secret",
        "password",
        "mac_address",
        "local_ip",
        "public_ip"
    };

    private static readonly HashSet<string> AllowedRootReportProperties = new(StringComparer.Ordinal)
    {
        "device_id",
        "envelope"
    };

    private static readonly HashSet<string> AllowedEnvelopeProperties = new(StringComparer.Ordinal)
    {
        "format_version",
        "sequence",
        "snapshot_id",
        "captured_utc",
        "content_sha256",
        "previous_chain_hash",
        "chain_hash",
        "kdf",
        "key_wrap",
        "cipher"
    };

    private static readonly HashSet<string> AllowedKdfProperties = new(StringComparer.Ordinal)
    {
        "algorithm",
        "iterations",
        "salt_base64"
    };

    private static readonly HashSet<string> AllowedKeyWrapProperties = new(StringComparer.Ordinal)
    {
        "algorithm",
        "nonce_base64",
        "wrapped_key_base64",
        "tag_base64"
    };

    private static readonly HashSet<string> AllowedCipherProperties = new(StringComparer.Ordinal)
    {
        "algorithm",
        "nonce_base64",
        "ciphertext_base64",
        "tag_base64"
    };

    [GeneratedRegex(@"AIza[0-9A-Za-z\-_]{20,}", RegexOptions.CultureInvariant)]
    private static partial Regex GeminiKeyRegex();

    [GeneratedRegex(@"(?:github_pat_[A-Za-z0-9_]{20,}|gh[pousr]_[A-Za-z0-9]{20,})", RegexOptions.CultureInvariant)]
    private static partial Regex GitHubTokenRegex();

    [GeneratedRegex(@"-----BEGIN [A-Z0-9 ]*PRIVATE KEY-----", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex PrivateKeyPemRegex();

    [GeneratedRegex(@"(?i)\b(GRAIL_GEMINI_API_KEY|GRAIL_AGENTLINK_API_KEY|GRAIL_BACKEND_CLIENT_API_KEY|GRAIL_BACKEND_AGENTLINK_API_KEY|gemini_api_key|recovery_passphrase|passphrase)\b\s*[:=]\s*\S+", RegexOptions.CultureInvariant)]
    private static partial Regex ExplicitSecretAssignmentRegex();

    [GeneratedRegex(@"^[a-fA-F0-9]{64}$", RegexOptions.CultureInvariant)]
    private static partial Regex Sha256HexRegex();

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$", RegexOptions.CultureInvariant)]
    private static partial Regex SafeDeviceIdRegex();

    [GeneratedRegex(@"\b(?:[0-9A-Fa-f]{2}[:-]){5}[0-9A-Fa-f]{2}\b", RegexOptions.CultureInvariant)]
    private static partial Regex MacAddressRegex();

    [GeneratedRegex(@"(?<![\d.])(?:(?:25[0-5]|2[0-4]\d|1?\d?\d)\.){3}(?:25[0-5]|2[0-4]\d|1?\d?\d)(?![\d.])", RegexOptions.CultureInvariant)]
    private static partial Regex Ipv4AddressRegex();

    public static string NormalizeDeviceId(string? deviceId)
    {
        if (string.IsNullOrWhiteSpace(deviceId))
        {
            return "primary-pc";
        }

        return deviceId.Trim();
    }

    public static PayloadValidationResult ValidateDeviceId(string deviceId)
    {
        if (string.IsNullOrWhiteSpace(deviceId) ||
            deviceId.Length > MaxDeviceIdLength ||
            !SafeDeviceIdRegex().IsMatch(deviceId))
        {
            return PayloadValidationResult.Fail(
                "invalid_device_id",
                "device_id must be 1..64 alphanumeric characters (._- allowed).");
        }

        return PayloadValidationResult.Ok();
    }

    public static PayloadValidationResult ValidateRawEncryptedReportJson(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            return PayloadValidationResult.Fail("invalid_payload", "Request body must be a JSON object.");
        }

        foreach (var prop in root.EnumerateObject())
        {
            if (ForbiddenEnvelopePropertyNames.Contains(prop.Name))
            {
                return PayloadValidationResult.Fail(
                    "plaintext_or_secret_rejected",
                    "Cleartext report fields, passphrases, or API keys are forbidden.");
            }

            if (!AllowedRootReportProperties.Contains(prop.Name))
            {
                return PayloadValidationResult.Fail(
                    "unexpected_property",
                    $"Unexpected field '{prop.Name}' in encrypted report upload.");
            }
        }

        if (!root.TryGetProperty("envelope", out var envelopeElement) || envelopeElement.ValueKind != JsonValueKind.Object)
        {
            return PayloadValidationResult.Fail("missing_envelope", "Encrypted report 'envelope' object is required.");
        }

        var envelopeCheck = ValidateStrictObjectProperties(envelopeElement, AllowedEnvelopeProperties, "envelope");
        if (!envelopeCheck.IsValid)
        {
            return envelopeCheck;
        }

        if (envelopeElement.TryGetProperty("kdf", out var kdfEl) && kdfEl.ValueKind == JsonValueKind.Object)
        {
            var kdfCheck = ValidateStrictObjectProperties(kdfEl, AllowedKdfProperties, "kdf");
            if (!kdfCheck.IsValid)
            {
                return kdfCheck;
            }
        }

        if (envelopeElement.TryGetProperty("key_wrap", out var kwEl) && kwEl.ValueKind == JsonValueKind.Object)
        {
            var kwCheck = ValidateStrictObjectProperties(kwEl, AllowedKeyWrapProperties, "key_wrap");
            if (!kwCheck.IsValid)
            {
                return kwCheck;
            }
        }

        if (envelopeElement.TryGetProperty("cipher", out var cipherEl) && cipherEl.ValueKind == JsonValueKind.Object)
        {
            var cipherCheck = ValidateStrictObjectProperties(cipherEl, AllowedCipherProperties, "cipher");
            if (!cipherCheck.IsValid)
            {
                return cipherCheck;
            }
        }

        return PayloadValidationResult.Ok();
    }

    public static PayloadValidationResult ValidateEncryptedEnvelope(EncryptedReportEnvelope? envelope)
    {
        if (envelope is null)
        {
            return PayloadValidationResult.Fail("missing_envelope", "Encrypted report envelope is required.");
        }

        if (!string.Equals(envelope.FormatVersion, EncryptedReportFormat.CurrentVersion, StringComparison.Ordinal))
        {
            return PayloadValidationResult.Fail("invalid_format_version", $"Only format_version '{EncryptedReportFormat.CurrentVersion}' is accepted.");
        }

        if (envelope.Sequence < 1)
        {
            return PayloadValidationResult.Fail("invalid_sequence", "Envelope sequence must be >= 1.");
        }

        if (string.IsNullOrWhiteSpace(envelope.SnapshotId) || envelope.SnapshotId.Length > 128)
        {
            return PayloadValidationResult.Fail("invalid_snapshot_id", "Envelope snapshot_id is required (max 128 chars).");
        }

        var idSecretCheck = ValidateNoSecretsOrCleartextSnapshot(envelope.SnapshotId);
        if (!idSecretCheck.IsValid)
        {
            return idSecretCheck;
        }

        if (!Sha256HexRegex().IsMatch(envelope.ContentSha256 ?? string.Empty) ||
            !Sha256HexRegex().IsMatch(envelope.PreviousChainHash ?? string.Empty) ||
            !Sha256HexRegex().IsMatch(envelope.ChainHash ?? string.Empty))
        {
            return PayloadValidationResult.Fail("invalid_hash_chain", "Hash chain fields must be 64-character hex SHA-256 strings.");
        }

        if (envelope.Kdf is null ||
            !string.Equals(envelope.Kdf.Algorithm, EncryptedReportFormat.KdfAlgorithm, StringComparison.Ordinal) ||
            envelope.Kdf.Iterations < EncryptedReportFormat.MinKdfIterations)
        {
            return PayloadValidationResult.Fail("invalid_kdf", "KDF must be PBKDF2-HMAC-SHA256 with >= 100000 iterations.");
        }

        if (!TryDecodeBase64Length(envelope.Kdf.SaltBase64, out var saltLen) ||
            saltLen != EncryptedReportFormat.SaltSizeBytes)
        {
            return PayloadValidationResult.Fail("invalid_kdf_salt", "KDF salt must be 16 bytes (base64).");
        }

        if (envelope.KeyWrap is null ||
            !string.Equals(envelope.KeyWrap.Algorithm, EncryptedReportFormat.CipherAlgorithm, StringComparison.Ordinal) ||
            !TryDecodeBase64Length(envelope.KeyWrap.NonceBase64, out var kwNonceLen) ||
            kwNonceLen != EncryptedReportFormat.NonceSizeBytes ||
            !TryDecodeBase64Length(envelope.KeyWrap.WrappedKeyBase64, out var kwKeyLen) ||
            kwKeyLen != EncryptedReportFormat.KeySizeBytes ||
            !TryDecodeBase64Length(envelope.KeyWrap.TagBase64, out var kwTagLen) ||
            kwTagLen != EncryptedReportFormat.TagSizeBytes)
        {
            return PayloadValidationResult.Fail("invalid_key_wrap", "KeyWrap must be AES-256-GCM with valid nonce, wrapped key, and tag sizes.");
        }

        if (envelope.Cipher is null ||
            !string.Equals(envelope.Cipher.Algorithm, EncryptedReportFormat.CipherAlgorithm, StringComparison.Ordinal) ||
            !TryDecodeBase64Length(envelope.Cipher.NonceBase64, out var cNonceLen) ||
            cNonceLen != EncryptedReportFormat.NonceSizeBytes ||
            !TryDecodeBase64Length(envelope.Cipher.TagBase64, out var cTagLen) ||
            cTagLen != EncryptedReportFormat.TagSizeBytes ||
            !TryDecodeBase64Length(envelope.Cipher.CiphertextBase64, out var cLen) ||
            cLen == 0 ||
            cLen > MaxCiphertextBytes)
        {
            return PayloadValidationResult.Fail("invalid_cipher", "Cipher must be AES-256-GCM with non-empty ciphertext within size limit.");
        }

        return PayloadValidationResult.Ok();
    }

    public static PayloadValidationResult ValidateNoSecretsOrCleartextSnapshot(params string?[] fields)
    {
        foreach (var field in fields)
        {
            if (string.IsNullOrEmpty(field))
            {
                continue;
            }

            if (GeminiKeyRegex().IsMatch(field) ||
                GitHubTokenRegex().IsMatch(field) ||
                PrivateKeyPemRegex().IsMatch(field) ||
                ExplicitSecretAssignmentRegex().IsMatch(field))
            {
                return PayloadValidationResult.Fail(
                    "secret_rejected",
                    "Payload rejected: API keys, tokens, passphrases, or private keys must never be sent to the backend.");
            }

            if (MacAddressRegex().IsMatch(field))
            {
                return PayloadValidationResult.Fail(
                    "mac_address_rejected",
                    "Payload rejected: MAC addresses must stay local and must not be sent in backend summaries.");
            }

            if (LooksLikeCleartextSnapshot(field))
            {
                return PayloadValidationResult.Fail(
                    "cleartext_report_rejected",
                    "Payload rejected: cleartext PC snapshots must never be sent to the backend; upload only AES-256-GCM encrypted envelopes.");
            }
        }

        return PayloadValidationResult.Ok();
    }

    public static PayloadValidationResult ValidateNoNetworkIdentifiers(params string?[] fields)
    {
        foreach (var field in fields)
        {
            if (string.IsNullOrEmpty(field))
            {
                continue;
            }

            if (MacAddressRegex().IsMatch(field) || Ipv4AddressRegex().IsMatch(field))
            {
                return PayloadValidationResult.Fail(
                    "network_identifier_rejected",
                    "Payload rejected: MAC addresses and IP addresses must not be included in wake requests or notes.");
            }
        }

        return PayloadValidationResult.Ok();
    }

    private static PayloadValidationResult ValidateStrictObjectProperties(
        JsonElement element,
        HashSet<string> allowedProperties,
        string sectionName)
    {
        foreach (var prop in element.EnumerateObject())
        {
            if (ForbiddenEnvelopePropertyNames.Contains(prop.Name))
            {
                return PayloadValidationResult.Fail(
                    "plaintext_or_secret_rejected",
                    "Cleartext report fields, passphrases, or API keys are forbidden.");
            }

            if (!allowedProperties.Contains(prop.Name))
            {
                return PayloadValidationResult.Fail(
                    "unexpected_property",
                    $"Unexpected field '{prop.Name}' in '{sectionName}'.");
            }
        }

        return PayloadValidationResult.Ok();
    }

    private static bool LooksLikeCleartextSnapshot(string text)
    {
        var hasSchemaOrHardware =
            text.Contains("\"schema_version\"", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("\"hardware\"", StringComparison.OrdinalIgnoreCase);

        var hasSnapshotSections =
            text.Contains("\"windows_build\"", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("\"installed_apps\"", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("\"recent_errors\"", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("\"snapshot_payload_base64\"", StringComparison.OrdinalIgnoreCase);

        return hasSchemaOrHardware && hasSnapshotSections;
    }

    private static bool TryDecodeBase64Length(string? base64, out int byteLength)
    {
        byteLength = 0;
        if (string.IsNullOrWhiteSpace(base64))
        {
            return false;
        }

        try
        {
            var decoded = Convert.FromBase64String(base64);
            byteLength = decoded.Length;
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }
}

