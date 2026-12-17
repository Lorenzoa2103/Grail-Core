using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Grail.Core.Skills;

/// <summary>
/// Parses and renders open Agent Skills <c>SKILL.md</c> documents (YAML frontmatter + Markdown body).
/// Treats all content strictly as data.
/// </summary>
public static partial class SkillDocumentParser
{
    public static bool TryParse(
        string rawContent,
        out SkillMetadata metadata,
        out string instructions,
        out string? error)
    {
        metadata = new SkillMetadata(string.Empty, string.Empty, string.Empty);
        instructions = string.Empty;
        error = null;

        if (string.IsNullOrWhiteSpace(rawContent))
        {
            error = "Il file SKILL.md è vuoto.";
            return false;
        }

        string normalized = rawContent.Replace("\r\n", "\n", StringComparison.Ordinal);
        string[] lines = normalized.Split('\n');

        int startIdx = 0;
        while (startIdx < lines.Length && string.IsNullOrWhiteSpace(lines[startIdx]))
        {
            startIdx++;
        }

        if (startIdx >= lines.Length || !string.Equals(lines[startIdx].Trim(), "---", StringComparison.Ordinal))
        {
            error = "Intestazione YAML frontmatter mancante (atteso '---' all'inizio di SKILL.md).";
            return false;
        }

        int endIdx = -1;
        for (int i = startIdx + 1; i < lines.Length; i++)
        {
            if (string.Equals(lines[i].Trim(), "---", StringComparison.Ordinal))
            {
                endIdx = i;
                break;
            }
        }

        if (endIdx < 0)
        {
            error = "Intestazione YAML frontmatter non chiusa ('---' finale mancante).";
            return false;
        }

        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int i = startIdx + 1; i < endIdx; i++)
        {
            string line = lines[i].Trim();
            if (string.IsNullOrEmpty(line) || line.StartsWith('#'))
            {
                continue;
            }

            int colon = line.IndexOf(':');
            if (colon <= 0)
            {
                continue;
            }

            string key = line[..colon].Trim();
            string value = UnquoteYamlScalar(line[(colon + 1)..].Trim());
            if (!string.IsNullOrEmpty(key))
            {
                fields[key] = value;
            }
        }

        fields.TryGetValue("name", out string? name);
        fields.TryGetValue("description", out string? description);
        if (!fields.TryGetValue("when_to_use", out string? whenToUse))
        {
            if (!fields.TryGetValue("when-to-use", out whenToUse))
            {
                fields.TryGetValue("quando_usarla", out whenToUse);
            }
        }

        name = (name ?? string.Empty).Trim();
        description = (description ?? string.Empty).Trim();
        whenToUse = (whenToUse ?? string.Empty).Trim();

        if (string.IsNullOrWhiteSpace(name))
        {
            error = "Campo obbligatorio 'name' mancante nel frontmatter di SKILL.md.";
            return false;
        }

        if (string.IsNullOrWhiteSpace(description))
        {
            error = "Campo obbligatorio 'description' mancante nel frontmatter di SKILL.md.";
            return false;
        }

        if (name.Length > 120) name = name[..120];
        if (description.Length > 400) description = description[..400];
        if (whenToUse.Length > 400) whenToUse = whenToUse[..400];

        instructions = string.Join('\n', lines.Skip(endIdx + 1)).Trim();
        if (string.IsNullOrWhiteSpace(instructions))
        {
            error = "Il corpo delle istruzioni di SKILL.md è vuoto.";
            return false;
        }

        metadata = new SkillMetadata(name, description, whenToUse);
        return true;
    }

    public static string Render(string name, string description, string whenToUse, string instructions)
    {
        var sb = new StringBuilder();
        sb.AppendLine("---");
        sb.AppendLine($"name: {QuoteYamlScalar(name.Trim())}");
        sb.AppendLine($"description: {QuoteYamlScalar(description.Trim())}");
        if (!string.IsNullOrWhiteSpace(whenToUse))
        {
            sb.AppendLine($"when_to_use: {QuoteYamlScalar(whenToUse.Trim())}");
        }

        sb.AppendLine("---");
        sb.AppendLine();
        sb.AppendLine(instructions.Replace("\r\n", "\n", StringComparison.Ordinal).Trim());
        return sb.ToString();
    }

    public static string NormalizeSlug(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        string lower = raw.Trim().ToLowerInvariant();
        string cleaned = InvalidSlugCharsRegex().Replace(lower, "-");
        cleaned = MultiDashRegex().Replace(cleaned, "-").Trim('-');
        if (cleaned.Length > SkillDefaults.MaxSlugLength)
        {
            cleaned = cleaned[..SkillDefaults.MaxSlugLength].Trim('-');
        }

        return cleaned;
    }

    public static bool IsValidSlug(string? slug) =>
        !string.IsNullOrWhiteSpace(slug)
        && slug.Length <= SkillDefaults.MaxSlugLength
        && ValidSlugRegex().IsMatch(slug);

    public static string ComputeSha256Hex(string content)
    {
        string normalized = content.Replace("\r\n", "\n", StringComparison.Ordinal);
        byte[] bytes = Encoding.UTF8.GetBytes(normalized);
        return Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    }

    private static string UnquoteYamlScalar(string value)
    {
        if (value.Length >= 2 &&
            ((value[0] == '"' && value[^1] == '"') || (value[0] == '\'' && value[^1] == '\'')))
        {
            return value[1..^1]
                .Replace("\\\"", "\"", StringComparison.Ordinal)
                .Replace("\\\\", "\\", StringComparison.Ordinal);
        }

        return value;
    }

    private static string QuoteYamlScalar(string value)
    {
        string singleLine = value.Replace("\r", " ", StringComparison.Ordinal).Replace("\n", " ", StringComparison.Ordinal).Trim();
        string escaped = singleLine.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal);
        return $"\"{escaped}\"";
    }

    [GeneratedRegex(@"[^a-z0-9-]+", RegexOptions.CultureInvariant)]
    private static partial Regex InvalidSlugCharsRegex();

    [GeneratedRegex(@"-{2,}", RegexOptions.CultureInvariant)]
    private static partial Regex MultiDashRegex();

    [GeneratedRegex(@"^[a-z0-9][a-z0-9-]{0,63}$", RegexOptions.CultureInvariant)]
    private static partial Regex ValidSlugRegex();
}

