using System.Text.RegularExpressions;

namespace GeminiForWindows.Core.Security;

public sealed record SanitizedToolOutput(string Text, bool WasTruncated, int OriginalLength);

/// <summary>
/// Redacts secrets and truncates tool outputs before sending them back to the model.
/// </summary>
public static partial class ToolOutputSanitizer
{
    public const int DefaultMaxChars = 4000;

    [GeneratedRegex(@"AIza[0-9A-Za-z_-]{20,}", RegexOptions.CultureInvariant)]
    private static partial Regex GoogleApiKeyRegex();

    [GeneratedRegex(@"Bearer\s+[A-Za-z0-9\-._~+/]+=*", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BearerTokenRegex();

    [GeneratedRegex(@"(api[_-]?key|password|passwd|secret|token)\s*[:=]\s*[^\s,;""']+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SecretAssignmentRegex();

    public static SanitizedToolOutput Sanitize(
        string? rawOutput,
        string? activeApiKey = null,
        int maxChars = DefaultMaxChars)
    {
        if (maxChars <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxChars), "maxChars deve essere positivo.");
        }

        if (string.IsNullOrEmpty(rawOutput))
        {
            return new SanitizedToolOutput(string.Empty, WasTruncated: false, OriginalLength: 0);
        }

        string scrubbed = SecretRedactor.Redact(rawOutput, activeApiKey);
        scrubbed = GoogleApiKeyRegex().Replace(scrubbed, SecretRedactor.Placeholder);
        scrubbed = BearerTokenRegex().Replace(scrubbed, SecretRedactor.Placeholder);
        scrubbed = SecretAssignmentRegex().Replace(scrubbed, "$1=" + SecretRedactor.Placeholder);

        int originalLength = scrubbed.Length;
        if (originalLength <= maxChars)
        {
            return new SanitizedToolOutput(scrubbed, WasTruncated: false, OriginalLength: originalLength);
        }

        string truncated = string.Concat(scrubbed.AsSpan(0, maxChars), "\n...[troncato]");
        return new SanitizedToolOutput(truncated, WasTruncated: true, OriginalLength: originalLength);
    }
}
