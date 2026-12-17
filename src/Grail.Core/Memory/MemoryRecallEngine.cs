using System.Text.RegularExpressions;

namespace Grail.Core.Memory;

/// <summary>
/// Deterministic, zero-LLM extraction of explicit "ricordati..." requests and relevance-based
/// recall over long-term memory facts.
/// </summary>
public static partial class MemoryRecallEngine
{
    private static readonly HashSet<string> StopWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "della", "delle", "dello", "degli", "nella", "nelle", "nello", "negli", "sulla", "sulle",
        "dalla", "dalle", "questo", "questa", "questi", "queste", "quello", "quella", "come", "cosa",
        "quando", "dove", "perche", "perché", "anche", "solo", "tutto", "tutti", "tutte", "sono",
        "siamo", "siete", "stato", "stata", "stati", "state", "essere", "avere", "fare", "fatto",
        "puoi", "posso", "voglio", "vorrei", "devo", "devi", "sempre", "molto", "poco", "bene",
        "male", "grazie", "ciao", "grail", "with", "that", "this", "from", "have", "your", "about",
        "ricordati", "ricorda", "memorizza", "ricordi", "dimmi", "qual", "quale", "quali", "mio", "mia"
    };

    public static bool TryExtractRememberRequest(string? userMessage, out string content, out string category)
    {
        content = string.Empty;
        category = MemoryCategories.Fact;

        if (string.IsNullOrWhiteSpace(userMessage))
        {
            return false;
        }

        string trimmed = userMessage.Trim();
        Match match = RememberPrefixRegex().Match(trimmed);
        if (!match.Success)
        {
            return false;
        }

        string raw = match.Groups["body"].Value.Trim().TrimEnd('.');
        if (raw.Length < 4)
        {
            return false;
        }

        content = raw.Length <= 400 ? raw : raw[..400].TrimEnd() + "…";
        category = InferCategory(content);
        return true;
    }

    public static IReadOnlyList<string> ExtractTags(string? text, int maxTags = 6)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return [];
        }

        var tags = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match m in TokenRegex().Matches(text))
        {
            string token = m.Value.ToLowerInvariant();
            if (token.Length < 4 || StopWords.Contains(token) || !seen.Add(token))
            {
                continue;
            }

            tags.Add(token);
            if (tags.Count >= maxTags)
            {
                break;
            }
        }

        return tags;
    }

    public static IReadOnlyList<MemoryFact> RecallRelevantFacts(
        IReadOnlyList<MemoryFact> facts,
        string? query,
        int maxResults = 6,
        DateTimeOffset? nowUtc = null)
    {
        if (facts.Count == 0 || maxResults <= 0)
        {
            return [];
        }

        HashSet<string> queryTokens = ExtractQueryTokens(query);
        DateTimeOffset now = nowUtc ?? DateTimeOffset.UtcNow;

        if (queryTokens.Count == 0)
        {
            // No specific tokens (e.g. "Ciao!"): return most recent preferences/decisions up to 3.
            return facts
                .Where(f => f.Category is MemoryCategories.Preference or MemoryCategories.Decision)
                .OrderByDescending(f => f.UpdatedUtc)
                .Take(Math.Min(3, maxResults))
                .ToList();
        }

        var scored = new List<(MemoryFact Fact, double Score)>();
        foreach (MemoryFact fact in facts)
        {
            double score = 0;
            HashSet<string> factTokens = ExtractQueryTokens(fact.Content);
            foreach (string qt in queryTokens)
            {
                if (factTokens.Contains(qt))
                {
                    score += 3.0;
                }
                else if (fact.Tags.Any(t => string.Equals(t, qt, StringComparison.OrdinalIgnoreCase)))
                {
                    score += 2.5;
                }
                else if (fact.Content.Contains(qt, StringComparison.OrdinalIgnoreCase))
                {
                    score += 1.0;
                }
            }

            if (score <= 0)
            {
                continue;
            }

            if (fact.Category is MemoryCategories.Preference or MemoryCategories.Decision)
            {
                score += 0.6;
            }

            double ageDays = Math.Max(0, (now - fact.UpdatedUtc).TotalDays);
            score += 1.0 / (1.0 + ageDays / 30.0);
            scored.Add((fact, score));
        }

        return scored
            .OrderByDescending(x => x.Score)
            .ThenByDescending(x => x.Fact.UpdatedUtc)
            .Take(maxResults)
            .Select(x => x.Fact)
            .ToList();
    }

    private static HashSet<string> ExtractQueryTokens(string? text)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(text))
        {
            return set;
        }

        foreach (Match m in TokenRegex().Matches(text))
        {
            string token = m.Value.ToLowerInvariant();
            if (token.Length >= 3 && !StopWords.Contains(token))
            {
                set.Add(token);
            }
        }

        return set;
    }

    private static string InferCategory(string content)
    {
        if (PreferenceCueRegex().IsMatch(content))
        {
            return MemoryCategories.Preference;
        }

        if (DecisionCueRegex().IsMatch(content))
        {
            return MemoryCategories.Decision;
        }

        if (ProjectCueRegex().IsMatch(content))
        {
            return MemoryCategories.Project;
        }

        return MemoryCategories.Fact;
    }

    [GeneratedRegex(
        @"^\s*(?:per\s+favore\s+)?(?:ricordati|ricorda|memorizza|tieni\s+a\s+mente|segnati|annota)(?:\s+(?:che|di))?(?:\s*[:,\-]\s*|\s+)(?<body>.+)$",
        RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex RememberPrefixRegex();

    [GeneratedRegex(@"[\p{L}\p{N}_]+", RegexOptions.CultureInvariant)]
    private static partial Regex TokenRegex();

    [GeneratedRegex(@"\b(preferisco|preferisce|mi\s+piace|non\s+mi\s+piace|odio|amo|rispondi\s+sempre|usa\s+sempre|stile|tono|formato|breve|conciso|dettagliato)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PreferenceCueRegex();

    [GeneratedRegex(@"\b(abbiamo\s+deciso|ho\s+deciso|deciso|scelto|usiamo|useremo|confermato|adottato|approvato)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DecisionCueRegex();

    [GeneratedRegex(@"\b(progetto|repo|repository|grail|lavoro|tflive|app|branch|task)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ProjectCueRegex();
}

