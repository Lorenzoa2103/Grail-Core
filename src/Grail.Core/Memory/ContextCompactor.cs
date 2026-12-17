using System.Text;
using System.Text.RegularExpressions;
using Grail.Core.Storage;

namespace Grail.Core.Memory;

/// <summary>
/// Deterministically compacts older messages of a long conversation into a concise episodic summary,
/// prioritizing decisions, preferences, and user intents while scrubbing any secrets.
/// </summary>
public static partial class ContextCompactor
{
    public const int DefaultMaxSummaryChars = 2200;
    public const int MaxBulletLength = 180;

    public static EpisodicSummary? CompactMessages(
        string conversationId,
        EpisodicSummary? existingSummary,
        IReadOnlyList<ChatMessage> messagesToSummarize,
        IEnumerable<string?>? extraSecrets = null,
        int maxSummaryChars = DefaultMaxSummaryChars,
        DateTimeOffset? nowUtc = null)
    {
        if (string.IsNullOrWhiteSpace(conversationId) || messagesToSummarize.Count == 0)
        {
            return existingSummary;
        }

        long alreadyCoveredId = existingSummary?.LastSummarizedMessageId ?? 0;
        var freshMessages = messagesToSummarize
            .Where(m => m.Id > alreadyCoveredId && !string.IsNullOrWhiteSpace(m.Content))
            .OrderBy(m => m.Id)
            .ToList();

        if (freshMessages.Count == 0)
        {
            return existingSummary;
        }

        var decisions = new List<string>();
        var topics = new List<string>();

        if (existingSummary is not null && !string.IsNullOrWhiteSpace(existingSummary.SummaryText))
        {
            foreach (string rawLine in existingSummary.SummaryText.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (rawLine.StartsWith("- [Decisione/Preferenza]", StringComparison.OrdinalIgnoreCase))
                {
                    decisions.Add(rawLine);
                }
                else if (rawLine.StartsWith("- ", StringComparison.Ordinal))
                {
                    topics.Add(rawLine);
                }
            }
        }

        foreach (ChatMessage msg in freshMessages)
        {
            string safe = MemorySecretGuard.Sanitize(msg.Content, extraSecrets, MaxBulletLength);
            if (string.IsNullOrWhiteSpace(safe))
            {
                continue;
            }

            string singleLine = string.Join(' ', safe.Split(['\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
            bool isUser = string.Equals(msg.Role, "user", StringComparison.OrdinalIgnoreCase);

            if (DecisionOrPreferenceRegex().IsMatch(singleLine))
            {
                string bullet = $"- [Decisione/Preferenza] {singleLine}";
                if (!decisions.Contains(bullet, StringComparer.OrdinalIgnoreCase))
                {
                    decisions.Add(bullet);
                }
            }
            else if (isUser)
            {
                string bullet = $"- Utente: {singleLine}";
                if (!topics.Contains(bullet, StringComparer.OrdinalIgnoreCase))
                {
                    topics.Add(bullet);
                }
            }
        }

        // Keep most recent decisions (higher priority) and recent user topic bullets within maxSummaryChars.
        int cap = Math.Clamp(maxSummaryChars, 300, 6000);
        var sb = new StringBuilder();
        var keptDecisions = decisions.TakeLast(10).ToList();
        var keptTopics = topics.TakeLast(8).ToList();

        foreach (string d in keptDecisions)
        {
            if (sb.Length + d.Length + 1 > cap)
            {
                break;
            }

            sb.AppendLine(d);
        }

        foreach (string t in keptTopics)
        {
            if (sb.Length + t.Length + 1 > cap)
            {
                break;
            }

            sb.AppendLine(t);
        }

        string text = sb.ToString().Trim();
        if (string.IsNullOrWhiteSpace(text))
        {
            return existingSummary;
        }

        int totalCount = (existingSummary?.SummarizedMessageCount ?? 0) + freshMessages.Count;
        long lastId = freshMessages[^1].Id;
        return new EpisodicSummary(
            ConversationId: conversationId,
            SummaryText: text,
            SummarizedMessageCount: totalCount,
            LastSummarizedMessageId: lastId,
            UpdatedUtc: nowUtc ?? DateTimeOffset.UtcNow);
    }

    [GeneratedRegex(
        @"\b(deciso|decidiamo|scelto|scegliamo|preferisco|preferisce|preferenza|usiamo|useremo|confermato|approvato|ricordati|ricorda|fatto|impostato|rispondi\s+sempre|non\s+usare|ok\s+procedi)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DecisionOrPreferenceRegex();
}

