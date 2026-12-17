using System.Text.RegularExpressions;
using Grail.Core.Security;

namespace Grail.Core.Memory;

/// <summary>
/// Prevents secrets, credentials, tokens, or sensitive personal identifiers from entering local memory layers.
/// </summary>
public static partial class MemorySecretGuard
{
    public static bool ContainsSecret(string? text, IEnumerable<string?>? extraSecrets = null)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        string redacted = extraSecrets is null
            ? SecretRedactor.Redact(text, null)
            : SecretRedactor.RedactMultiple(text, extraSecrets.ToArray());

        if (!string.Equals(redacted, text, StringComparison.Ordinal))
        {
            return true;
        }

        return CredentialAssignmentRegex().IsMatch(text)
            || PrivateKeyRegex().IsMatch(text)
            || IbanRegex().IsMatch(text)
            || CreditCardRegex().IsMatch(text);
    }

    public static string Sanitize(string? text, IEnumerable<string?>? extraSecrets = null, int maxLength = 500)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        string result = extraSecrets is null
            ? SecretRedactor.Redact(text, null)
            : SecretRedactor.RedactMultiple(text, extraSecrets.ToArray());

        result = CredentialAssignmentRegex().Replace(result, "$1 [REDACTED]");
        result = PrivateKeyRegex().Replace(result, "[REDACTED]");
        result = IbanRegex().Replace(result, "[REDACTED]");
        result = CreditCardRegex().Replace(result, "[REDACTED]");

        string normalized = result.Trim();
        return normalized.Length <= maxLength ? normalized : normalized[..maxLength].TrimEnd() + "…";
    }

    [GeneratedRegex(
        @"(?i)\b((?:la\s+mia\s+|il\s+mio\s+)?(?:password|passphrase|passwd|pwd|pin|segreto|secret|api[_\s-]?key|chiave\s+api|token)\s*(?:è|e'|:|=|\s+è\s+))\s*\S{3,}",
        RegexOptions.CultureInvariant)]
    private static partial Regex CredentialAssignmentRegex();

    [GeneratedRegex(@"-----BEGIN\s+[A-Z ]*PRIVATE KEY-----", RegexOptions.CultureInvariant)]
    private static partial Regex PrivateKeyRegex();

    [GeneratedRegex(@"\b[A-Z]{2}\d{2}[A-Z0-9]{11,26}\b", RegexOptions.CultureInvariant)]
    private static partial Regex IbanRegex();

    [GeneratedRegex(@"\b(?:\d[ -]*?){13,19}\b", RegexOptions.CultureInvariant)]
    private static partial Regex CreditCardRegex();
}

