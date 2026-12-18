using System.Text.RegularExpressions;
using Grail.Core.Snapshot;
using Grail.Core.Sync;

namespace Grail.Core.AgentLink;

public sealed record OutboundGuardResult(bool IsAllowed, string? ReasonCode = null, string? ErrorMessage = null)
{
    public static OutboundGuardResult Allow() => new(true);
    public static OutboundGuardResult Block(string reasonCode, string message) => new(false, reasonCode, message);
}

/// <summary>
/// Client-side security boundary enforced BEFORE any HTTP request leaves the PC toward the AgentLink backend.
/// Rejects cleartext PC snapshots, Gemini API keys, GitHub tokens, passphrases, private keys, and active runtime secrets.
/// </summary>
public static partial class AgentLinkOutboundGuard
{
    public const int MaxDeviceIdLength = 64;
    public const int MaxTitleLength = 200;
    public const int MaxSummaryOrBodyLength = 2000;
    public const int MaxKindLength = 40;
    public const int MaxCorrelationIdLength = 64;
    public const int MaxChainPrefixLength = 16;

    [GeneratedRegex(@"AIza[0-9A-Za-z\-_]{20,}", RegexOptions.CultureInvariant)]
    private static partial Regex GeminiKeyRegex();

    [GeneratedRegex(@"(?:github_pat_[A-Za-z0-9_]{20,}|gh[pousr]_[A-Za-z0-9]{20,})", RegexOptions.CultureInvariant)]
    private static partial Regex GitHubTokenRegex();

    [GeneratedRegex(@"-----BEGIN [A-Z0-9 ]*PRIVATE KEY-----", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex PrivateKeyPemRegex();

    [GeneratedRegex(@"(?i)\b(GRAIL_GEMINI_API_KEY|GRAIL_AGENTLINK_API_KEY|GRAIL_BACKEND_CLIENT_API_KEY|GRAIL_BACKEND_AGENTLINK_API_KEY|gemini_api_key|recovery_passphrase|passphrase|x-api-key|github_token|agentlink_api_key)\b\s*[:=]\s*\S+", RegexOptions.CultureInvariant)]
    private static partial Regex ExplicitSecretAssignmentRegex();

    [GeneratedRegex(@"(?i)\bBearer\s+[A-Za-z0-9_\-\.=]{12,}", RegexOptions.CultureInvariant)]
    private static partial Regex BearerTokenRegex();

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$", RegexOptions.CultureInvariant)]
    private static partial Regex SafeDeviceIdRegex();

    [GeneratedRegex(@"^[a-fA-F0-9]{64}$", RegexOptions.CultureInvariant)]
    private static partial Regex Sha256HexRegex();

    [GeneratedRegex(@"\b(?:[0-9A-Fa-f]{2}[:-]){5}[0-9A-Fa-f]{2}\b", RegexOptions.CultureInvariant)]
    private static partial Regex MacAddressRegex();

    public static OutboundGuardResult ValidateDeviceId(string? deviceId)
    {
        if (string.IsNullOrWhiteSpace(deviceId) ||
            deviceId.Trim().Length > MaxDeviceIdLength ||
            !SafeDeviceIdRegex().IsMatch(deviceId.Trim()))
        {
            return OutboundGuardResult.Block(
                "InvalidDeviceId",
                "Device ID non valido: usa 1..64 caratteri alfanumerici (ammessi . _ -).");
        }

        return OutboundGuardResult.Allow();
    }

    public static OutboundGuardResult ValidateNoSecretsOrCleartext(
        IEnumerable<string?> fields,
        IEnumerable<string?>? activeSecrets = null)
    {
        var secretValues = new List<string>();
        if (activeSecrets is not null)
        {
            foreach (string? secret in activeSecrets)
            {
                if (!string.IsNullOrWhiteSpace(secret) && secret.Trim().Length >= 8)
                {
                    secretValues.Add(secret.Trim());
                }
            }
        }

        foreach (string? field in fields)
        {
            if (string.IsNullOrEmpty(field))
            {
                continue;
            }

            foreach (string secret in secretValues)
            {
                if (field.Contains(secret, StringComparison.OrdinalIgnoreCase))
                {
                    return OutboundGuardResult.Block(
                        "ActiveSecretBlocked",
                        "Invio bloccato: il payload contiene un segreto locale attivo (chiave API, token o passphrase).");
                }
            }

            if (GeminiKeyRegex().IsMatch(field) ||
                GitHubTokenRegex().IsMatch(field) ||
                PrivateKeyPemRegex().IsMatch(field) ||
                ExplicitSecretAssignmentRegex().IsMatch(field) ||
                BearerTokenRegex().IsMatch(field))
            {
                return OutboundGuardResult.Block(
                    "SecretPatternBlocked",
                    "Invio bloccato: chiavi Gemini, token, passphrase o chiavi private non possono mai essere inviati al backend.");
            }

            if (MacAddressRegex().IsMatch(field))
            {
                return OutboundGuardResult.Block(
                    "MacAddressBlocked",
                    "Invio bloccato: gli indirizzi MAC restano locali nelle impostazioni e non possono essere inviati nei riepiloghi.");
            }

            if (LooksLikeCleartextSnapshot(field))
            {
                return OutboundGuardResult.Block(
                    "CleartextReportBlocked",
                    "Invio bloccato: i report/snapshot in chiaro non possono mai essere inviati al backend. Usa solo envelope cifrati AES-256-GCM o metadati redatti.");
            }
        }

        return OutboundGuardResult.Allow();
    }

    public static OutboundGuardResult ValidateEncryptedEnvelope(EncryptedReportEnvelope? envelope)
    {
        if (envelope is null)
        {
            return OutboundGuardResult.Block("MissingEnvelope", "Envelope cifrato mancante.");
        }

        if (!string.Equals(envelope.FormatVersion, EncryptedReportFormat.CurrentVersion, StringComparison.Ordinal))
        {
            return OutboundGuardResult.Block("InvalidFormatVersion", "Formato envelope cifrato non supportato.");
        }

        if (envelope.Sequence < 1 || string.IsNullOrWhiteSpace(envelope.SnapshotId))
        {
            return OutboundGuardResult.Block("InvalidEnvelopeMetadata", "Metadati sequence/snapshot_id dell'envelope non validi.");
        }

        if (!Sha256HexRegex().IsMatch(envelope.ContentSha256 ?? string.Empty) ||
            !Sha256HexRegex().IsMatch(envelope.PreviousChainHash ?? string.Empty) ||
            !Sha256HexRegex().IsMatch(envelope.ChainHash ?? string.Empty))
        {
            return OutboundGuardResult.Block("InvalidHashChain", "Hash chain dell'envelope non valida.");
        }

        if (envelope.Kdf is null ||
            !string.Equals(envelope.Kdf.Algorithm, EncryptedReportFormat.KdfAlgorithm, StringComparison.Ordinal) ||
            envelope.Kdf.Iterations < EncryptedReportFormat.MinKdfIterations ||
            string.IsNullOrWhiteSpace(envelope.Kdf.SaltBase64))
        {
            return OutboundGuardResult.Block("InvalidKdf", "Parametri KDF dell'envelope non validi.");
        }

        if (envelope.KeyWrap is null ||
            !string.Equals(envelope.KeyWrap.Algorithm, EncryptedReportFormat.CipherAlgorithm, StringComparison.Ordinal) ||
            string.IsNullOrWhiteSpace(envelope.KeyWrap.WrappedKeyBase64) ||
            string.IsNullOrWhiteSpace(envelope.KeyWrap.NonceBase64) ||
            string.IsNullOrWhiteSpace(envelope.KeyWrap.TagBase64))
        {
            return OutboundGuardResult.Block("InvalidKeyWrap", "Parametri key wrap AES-256-GCM non validi.");
        }

        if (envelope.Cipher is null ||
            !string.Equals(envelope.Cipher.Algorithm, EncryptedReportFormat.CipherAlgorithm, StringComparison.Ordinal) ||
            string.IsNullOrWhiteSpace(envelope.Cipher.CiphertextBase64) ||
            string.IsNullOrWhiteSpace(envelope.Cipher.NonceBase64) ||
            string.IsNullOrWhiteSpace(envelope.Cipher.TagBase64))
        {
            return OutboundGuardResult.Block("InvalidCipher", "Ciphertext AES-256-GCM mancante o non valido.");
        }

        return ValidateNoSecretsOrCleartext([envelope.SnapshotId]);
    }

    /// <summary>
    /// Produces a compact, redacted metadata summary from a SystemSnapshot (zero raw snapshot dump,
    /// zero personal paths/users/secrets) suitable for POST /agentlink/reports.
    /// </summary>
    public static (string Title, string Summary, int? Sequence, string? ChainHashPrefix) BuildRedactedSnapshotSummary(
        SystemSnapshot snapshot,
        SnapshotChainEntry? chainEntry = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        SnapshotRedactionResult redacted = SnapshotRedactor.Redact(snapshot);
        SystemSnapshot safe = redacted.Snapshot;

        int? sequence = chainEntry?.Sequence;
        string? chainPrefix = string.IsNullOrWhiteSpace(chainEntry?.ChainHash)
            ? null
            : (chainEntry.ChainHash.Length > MaxChainPrefixLength
                ? chainEntry.ChainHash[..MaxChainPrefixLength]
                : chainEntry.ChainHash);

        string seqPart = sequence.HasValue ? $" #{sequence.Value}" : string.Empty;
        string title = $"Snapshot PC{seqPart} ({safe.WindowsBuild.ProductName} {safe.WindowsBuild.CurrentBuild})";
        if (title.Length > MaxTitleLength)
        {
            title = title[..MaxTitleLength];
        }

        int runningServices = safe.Services.Count(s => string.Equals(s.Status, "Running", StringComparison.OrdinalIgnoreCase));
        string outcomeNote = safe.RecentErrors.Count == 0
            ? "Esito: tutto ok (nessun errore recente)."
            : $"Esito: {safe.RecentErrors.Count} errori recenti da verificare.";
        string summary =
            $"Snapshot redatto {safe.SnapshotId} ({safe.CapturedUtc:yyyy-MM-dd HH:mm} UTC). " +
            $"{outcomeNote} " +
            $"OS: {safe.WindowsBuild.ProductName} build {safe.WindowsBuild.CurrentBuild} ({safe.Hardware.Architecture}), " +
            $"RAM: {safe.Hardware.TotalMemoryMb} MB, " +
            $"App: {safe.InstalledApps.Count}, Servizi: {runningServices}/{safe.Services.Count} attivi, " +
            $"Driver: {safe.Drivers.Count}, Dischi: {safe.Disks.Count}, " +
            $"Errori recenti Event Log: {safe.RecentErrors.Count}." +
            (chainPrefix is not null ? $" Chain: {chainPrefix}." : string.Empty);

        if (summary.Length > MaxSummaryOrBodyLength)
        {
            summary = summary[..MaxSummaryOrBodyLength];
        }

        return (title, summary, sequence, chainPrefix);
    }

    private static bool LooksLikeCleartextSnapshot(string text)
    {
        bool hasSchemaOrHardware =
            text.Contains("\"schema_version\"", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("\"hardware\"", StringComparison.OrdinalIgnoreCase);

        bool hasSnapshotSections =
            text.Contains("\"windows_build\"", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("\"installed_apps\"", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("\"recent_errors\"", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("\"snapshot_payload_base64\"", StringComparison.OrdinalIgnoreCase);

        return hasSchemaOrHardware && hasSnapshotSections;
    }
}
