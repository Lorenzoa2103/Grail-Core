namespace GeminiForWindows.Core.Security;

/// <summary>
/// Scrubs sensitive values (such as API keys) from user-facing messages and logs.
/// </summary>
public static class SecretRedactor
{
    public const string Placeholder = "[REDACTED]";

    public static string Redact(string? text, string? secret)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        if (string.IsNullOrWhiteSpace(secret))
        {
            return text;
        }

        return text.Replace(secret.Trim(), Placeholder, StringComparison.OrdinalIgnoreCase);
    }
}

