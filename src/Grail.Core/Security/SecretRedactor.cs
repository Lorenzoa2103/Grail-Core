using System.Text.RegularExpressions;

namespace Grail.Core.Security;

/// <summary>
/// Scrubs sensitive values (such as API keys and GitHub tokens) from user-facing messages and logs.
/// </summary>
public static partial class SecretRedactor
{
    public const string Placeholder = "[REDACTED]";

    public static string Redact(string? text, string? secret)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        string result = text;
        if (!string.IsNullOrWhiteSpace(secret))
        {
            result = result.Replace(secret.Trim(), Placeholder, StringComparison.OrdinalIgnoreCase);
        }

        result = GitHubTokenRegex().Replace(result, Placeholder);
        result = GroqKeyRegex().Replace(result, Placeholder);
        result = OpenRouterKeyRegex().Replace(result, Placeholder);
        result = GeminiKeyRegex().Replace(result, Placeholder);
        result = GenericSkKeyRegex().Replace(result, Placeholder);
        result = BearerTokenRegex().Replace(result, $"Bearer {Placeholder}");
        return result;
    }

    public static string RedactMultiple(string? text, params string?[] secrets)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        string result = text;
        foreach (string? secret in secrets)
        {
            if (!string.IsNullOrWhiteSpace(secret))
            {
                result = result.Replace(secret.Trim(), Placeholder, StringComparison.OrdinalIgnoreCase);
            }
        }

        return Redact(result, null);
    }

    [GeneratedRegex(@"\b(?:github_pat_[A-Za-z0-9_]{10,}|gh[pousr]_[A-Za-z0-9]{16,})\b", RegexOptions.IgnoreCase)]
    private static partial Regex GitHubTokenRegex();

    [GeneratedRegex(@"\bgsk_[A-Za-z0-9_\-]{16,}\b", RegexOptions.IgnoreCase)]
    private static partial Regex GroqKeyRegex();

    [GeneratedRegex(@"\bsk-or-v1-[A-Za-z0-9_\-]{16,}\b", RegexOptions.IgnoreCase)]
    private static partial Regex OpenRouterKeyRegex();

    [GeneratedRegex(@"\bAIza[0-9A-Za-z_\-]{20,}\b")]
    private static partial Regex GeminiKeyRegex();

    [GeneratedRegex(@"\bsk-[A-Za-z0-9_\-]{20,}\b")]
    private static partial Regex GenericSkKeyRegex();

    [GeneratedRegex(@"(?i)\bBearer\s+[A-Za-z0-9_\-\.=]{8,}")]
    private static partial Regex BearerTokenRegex();
}

