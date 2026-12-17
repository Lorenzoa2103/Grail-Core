using System.Text;
using System.Text.RegularExpressions;
using Grail.Core.Storage;

namespace Grail.Core.Memory;

/// <summary>
/// Coordinates the 4 local memory layers:
/// 1) Persistent sessions (backed by SqliteChatStore)
/// 2) Long-term facts and preferences (editable, "ricordati..." in chat, relevance recall)
/// 3) Prudent aggregate habit profile (inspectable, resettable, zero raw content)
/// 4) Resident persona card (always in compact context when allowed)
/// Plus episodic compaction for long conversations.
/// Never stores secrets and never leaks memory to non-selected providers or reports without opt-in.
/// </summary>
public sealed partial class MemoryService(
    MemoryStore? store = null,
    IMemoryAuditSink? auditSink = null,
    Func<IEnumerable<string?>>? extraSecretsProvider = null)
{
    private const int MinHabitObservationsToSurface = 3;
    private const int MaxLongTermFacts = 250;

    private readonly MemoryStore _store = store ?? new MemoryStore();
    private readonly IMemoryAuditSink? _auditSink = auditSink;
    private readonly Func<IEnumerable<string?>>? _extraSecretsProvider = extraSecretsProvider;

    public string MemoryDirectory => _store.MemoryDirectory;

    public MemorySettings GetSettings() => _store.LoadSettings();

    public void SaveSettings(MemorySettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _store.SaveSettings(settings);
        _auditSink?.RecordMemoryAudit("save_settings", "settings", true, 1, $"enabled={settings.Enabled},exportOptIn={settings.AllowExportToReportsOrAgentLink}");
    }

    // --- Layer 2: Long-term facts ---

    public IReadOnlyList<MemoryFact> GetAllFacts() =>
        _store.LoadFacts().OrderByDescending(f => f.UpdatedUtc).ToList();

    public MemoryRememberResult TryHandleRememberInChat(string userMessage, DateTimeOffset? nowUtc = null)
    {
        if (!MemoryRecallEngine.TryExtractRememberRequest(userMessage, out string content, out string category))
        {
            return new MemoryRememberResult(Triggered: false, Saved: false, RefusedForSecret: false);
        }

        if (MemorySecretGuard.ContainsSecret(content, GetExtraSecrets()))
        {
            _auditSink?.RecordMemoryAudit("remember_refused", "long_term", false, 0, "SecretDetected");
            return new MemoryRememberResult(
                Triggered: true,
                Saved: false,
                RefusedForSecret: true,
                UserNotice: "Per sicurezza non salvo password, chiavi API, token o dati sensibili nella memoria.");
        }

        MemoryFact saved = AddOrUpdateFact(content, category, source: "chat", nowUtc: nowUtc);
        return new MemoryRememberResult(
            Triggered: true,
            Saved: true,
            RefusedForSecret: false,
            Fact: saved,
            UserNotice: $"Salvato in memoria ({saved.Category}). Puoi modificarlo o eliminarlo in Impostazioni → Memoria.");
    }

    public MemoryFact AddOrUpdateFact(
        string content,
        string? category = null,
        string source = "manual",
        DateTimeOffset? nowUtc = null)
    {
        if (string.IsNullOrWhiteSpace(content))
        {
            throw new ArgumentException("Il contenuto del ricordo non può essere vuoto.", nameof(content));
        }

        if (MemorySecretGuard.ContainsSecret(content, GetExtraSecrets()))
        {
            _auditSink?.RecordMemoryAudit("add_fact_refused", "long_term", false, 0, "SecretDetected");
            throw new InvalidOperationException("Per sicurezza non è possibile salvare password, chiavi API, token o dati sensibili nella memoria.");
        }

        string clean = content.Trim();
        if (clean.Length > 400)
        {
            clean = clean[..400].TrimEnd() + "…";
        }

        string normCategory = MemoryCategories.Normalize(category);
        DateTimeOffset now = nowUtc ?? DateTimeOffset.UtcNow;
        List<MemoryFact> facts = _store.LoadFacts();

        int existingIndex = facts.FindIndex(f => string.Equals(f.Content.Trim(), clean, StringComparison.OrdinalIgnoreCase));
        MemoryFact result;
        if (existingIndex >= 0)
        {
            MemoryFact existing = facts[existingIndex];
            result = existing with
            {
                Category = normCategory,
                Tags = MemoryRecallEngine.ExtractTags(clean),
                UpdatedUtc = now
            };
            facts[existingIndex] = result;
        }
        else
        {
            result = new MemoryFact(
                Id: Guid.NewGuid().ToString("N")[..12],
                Content: clean,
                Category: normCategory,
                Tags: MemoryRecallEngine.ExtractTags(clean),
                CreatedUtc: now,
                UpdatedUtc: now,
                Source: string.IsNullOrWhiteSpace(source) ? "manual" : source.Trim());
            facts.Add(result);
            if (facts.Count > MaxLongTermFacts)
            {
                facts = facts.OrderByDescending(f => f.UpdatedUtc).Take(MaxLongTermFacts).ToList();
            }
        }

        _store.SaveFacts(facts);
        _auditSink?.RecordMemoryAudit("upsert_fact", "long_term", true, facts.Count, $"cat={normCategory},src={result.Source}");
        return result;
    }

    public bool UpdateFactById(string id, string newContent, string? newCategory = null, DateTimeOffset? nowUtc = null)
    {
        if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(newContent))
        {
            return false;
        }

        if (MemorySecretGuard.ContainsSecret(newContent, GetExtraSecrets()))
        {
            _auditSink?.RecordMemoryAudit("update_fact_refused", "long_term", false, 0, "SecretDetected");
            throw new InvalidOperationException("Per sicurezza non è possibile salvare password, chiavi API, token o dati sensibili nella memoria.");
        }

        List<MemoryFact> facts = _store.LoadFacts();
        int idx = facts.FindIndex(f => string.Equals(f.Id, id, StringComparison.Ordinal));
        if (idx < 0)
        {
            return false;
        }

        string clean = newContent.Trim();
        if (clean.Length > 400)
        {
            clean = clean[..400].TrimEnd() + "…";
        }

        facts[idx] = facts[idx] with
        {
            Content = clean,
            Category = MemoryCategories.Normalize(newCategory ?? facts[idx].Category),
            Tags = MemoryRecallEngine.ExtractTags(clean),
            UpdatedUtc = nowUtc ?? DateTimeOffset.UtcNow
        };
        _store.SaveFacts(facts);
        _auditSink?.RecordMemoryAudit("update_fact", "long_term", true, facts.Count, "OK");
        return true;
    }

    public bool DeleteFact(string id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return false;
        }

        List<MemoryFact> facts = _store.LoadFacts();
        int removed = facts.RemoveAll(f => string.Equals(f.Id, id, StringComparison.Ordinal));
        if (removed > 0)
        {
            _store.SaveFacts(facts);
            _auditSink?.RecordMemoryAudit("delete_fact", "long_term", true, facts.Count, "OK");
            return true;
        }

        return false;
    }

    public void ClearAllFacts()
    {
        _store.SaveFacts([]);
        _auditSink?.RecordMemoryAudit("clear_facts", "long_term", true, 0, "Cleared");
    }

    public IReadOnlyList<MemoryFact> RecallRelevantFacts(string? query, int maxResults = 6) =>
        MemoryRecallEngine.RecallRelevantFacts(_store.LoadFacts(), query, maxResults);

    // --- Layer 3: Habit profile ---

    public HabitProfile GetHabitProfile() => _store.LoadHabits();

    public void ObserveTurn(
        string intentOrTopic,
        string? userMessageForStyleCue,
        IEnumerable<string>? executedTools = null,
        DateTimeOffset? localTime = null)
    {
        MemorySettings settings = _store.LoadSettings();
        if (!settings.Enabled || !settings.AutoLearnHabits)
        {
            return;
        }

        HabitProfile profile = _store.LoadHabits();
        var topics = new Dictionary<string, int>(profile.TopicCounts, StringComparer.OrdinalIgnoreCase);
        var tools = new Dictionary<string, int>(profile.ToolCounts, StringComparer.OrdinalIgnoreCase);
        var buckets = new Dictionary<string, int>(profile.HourBucketCounts, StringComparer.OrdinalIgnoreCase);

        if (!string.IsNullOrWhiteSpace(intentOrTopic))
        {
            string key = intentOrTopic.Trim();
            topics[key] = topics.GetValueOrDefault(key) + 1;
        }

        if (executedTools is not null)
        {
            foreach (string tool in executedTools)
            {
                if (!string.IsNullOrWhiteSpace(tool))
                {
                    string key = tool.Trim();
                    tools[key] = tools.GetValueOrDefault(key) + 1;
                }
            }
        }

        int hour = (localTime ?? DateTimeOffset.Now).Hour;
        string bucket = hour switch
        {
            >= 6 and < 12 => "mattina",
            >= 12 and < 18 => "pomeriggio",
            >= 18 and < 23 => "sera",
            _ => "notte"
        };
        buckets[bucket] = buckets.GetValueOrDefault(bucket) + 1;

        string? style = profile.PreferredResponseStyle;
        if (!string.IsNullOrWhiteSpace(userMessageForStyleCue))
        {
            if (BriefStyleRegex().IsMatch(userMessageForStyleCue))
            {
                style = "conciso";
            }
            else if (DetailedStyleRegex().IsMatch(userMessageForStyleCue))
            {
                style = "dettagliato";
            }
        }

        var updated = new HabitProfile(
            TotalTurnsObserved: profile.TotalTurnsObserved + 1,
            TopicCounts: topics,
            ToolCounts: tools,
            HourBucketCounts: buckets,
            PreferredResponseStyle: style,
            UpdatedUtc: DateTimeOffset.UtcNow);
        _store.SaveHabits(updated);
    }

    public void ResetHabitProfile()
    {
        _store.SaveHabits(HabitProfile.Empty());
        _auditSink?.RecordMemoryAudit("reset_habits", "habits", true, 0, "Cleared");
    }

    // --- Layer 4: Persona card ---

    public PersonaCard GetPersonaCard() => _store.LoadPersonaCard();

    public PersonaCard SavePersonaCard(PersonaCard card)
    {
        ArgumentNullException.ThrowIfNull(card);
        IEnumerable<string?>? secrets = GetExtraSecrets();
        var sanitized = new PersonaCard(
            UserName: MemorySecretGuard.Sanitize(card.UserName, secrets, 60),
            RoleOrContext: MemorySecretGuard.Sanitize(card.RoleOrContext, secrets, 160),
            Tone: string.IsNullOrWhiteSpace(card.Tone) ? PersonaCard.Default.Tone : MemorySecretGuard.Sanitize(card.Tone, secrets, 80),
            Language: string.IsNullOrWhiteSpace(card.Language) ? "italiano" : MemorySecretGuard.Sanitize(card.Language, secrets, 40),
            ResponseStyle: string.IsNullOrWhiteSpace(card.ResponseStyle) ? PersonaCard.Default.ResponseStyle : MemorySecretGuard.Sanitize(card.ResponseStyle, secrets, 100),
            CustomNotes: MemorySecretGuard.Sanitize(card.CustomNotes, secrets, 300),
            UpdatedUtc: DateTimeOffset.UtcNow);

        _store.SavePersonaCard(sanitized);
        _auditSink?.RecordMemoryAudit("save_persona", "persona_card", true, 1, "OK");
        return sanitized;
    }

    // --- Episodic compaction ---

    public EpisodicSummary? GetEpisodicSummary(string conversationId)
    {
        if (string.IsNullOrWhiteSpace(conversationId))
        {
            return null;
        }

        Dictionary<string, EpisodicSummary> all = _store.LoadSummaries();
        return all.TryGetValue(conversationId, out EpisodicSummary? summary) ? summary : null;
    }

    public EpisodicSummary? CompactConversationMessages(
        string conversationId,
        IReadOnlyList<ChatMessage> droppedMessages,
        int maxSummaryChars = ContextCompactor.DefaultMaxSummaryChars)
    {
        if (string.IsNullOrWhiteSpace(conversationId) || droppedMessages.Count == 0)
        {
            return GetEpisodicSummary(conversationId);
        }

        Dictionary<string, EpisodicSummary> all = _store.LoadSummaries();
        all.TryGetValue(conversationId, out EpisodicSummary? existing);
        EpisodicSummary? updated = ContextCompactor.CompactMessages(
            conversationId,
            existing,
            droppedMessages,
            GetExtraSecrets(),
            maxSummaryChars);

        if (updated is not null && updated != existing)
        {
            all[conversationId] = updated;
            _store.SaveSummaries(all);
            _auditSink?.RecordMemoryAudit("compact_session", "episodic", true, updated.SummarizedMessageCount, "OK");
        }

        return updated;
    }

    /// <summary>
    /// Records a compact, metadata-only episode of a multi-step agent run (outcome, tools used, and optional lesson)
    /// into the conversation's episodic summary. Never stores secrets or file contents.
    /// </summary>
    public EpisodicSummary? RecordAgentRunEpisode(
        string conversationId,
        string runStatus,
        int stepCount,
        IReadOnlyList<string> succeededTools,
        IReadOnlyList<string> failedTools,
        string? lesson = null,
        int maxSummaryChars = ContextCompactor.DefaultMaxSummaryChars)
    {
        if (string.IsNullOrWhiteSpace(conversationId))
        {
            return null;
        }

        MemorySettings settings = _store.LoadSettings();
        if (!settings.Enabled)
        {
            return null;
        }

        IEnumerable<string?>? secrets = GetExtraSecrets();
        var parts = new List<string>
        {
            $"Lavoro agente ({MemorySecretGuard.Sanitize(runStatus, secrets, 32)}, {Math.Max(0, stepCount)} passi)"
        };

        var okTools = succeededTools
            .Where(t => !string.IsNullOrWhiteSpace(t))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(8)
            .ToList();
        if (okTools.Count > 0)
        {
            parts.Add($"completati: {string.Join(", ", okTools)}");
        }

        var koTools = failedTools
            .Where(t => !string.IsNullOrWhiteSpace(t))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(6)
            .ToList();
        if (koTools.Count > 0)
        {
            parts.Add($"non riusciti/bloccati: {string.Join(", ", koTools)}");
        }

        if (!string.IsNullOrWhiteSpace(lesson) && !MemorySecretGuard.ContainsSecret(lesson, secrets))
        {
            parts.Add($"nota: {MemorySecretGuard.Sanitize(lesson, secrets, 140)}");
        }

        string episodeLine = "- " + string.Join("; ", parts);

        Dictionary<string, EpisodicSummary> all = _store.LoadSummaries();
        all.TryGetValue(conversationId, out EpisodicSummary? existing);

        string combined = existing is null || string.IsNullOrWhiteSpace(existing.SummaryText)
            ? episodeLine
            : existing.SummaryText.TrimEnd() + "\n" + episodeLine;

        if (combined.Length > maxSummaryChars)
        {
            combined = "…" + combined[^(maxSummaryChars - 1)..];
        }

        var updated = new EpisodicSummary(
            ConversationId: conversationId,
            SummaryText: combined,
            SummarizedMessageCount: (existing?.SummarizedMessageCount ?? 0) + 1,
            LastSummarizedMessageId: existing?.LastSummarizedMessageId ?? 0,
            UpdatedUtc: DateTimeOffset.UtcNow);

        all[conversationId] = updated;
        _store.SaveSummaries(all);
        _auditSink?.RecordMemoryAudit("record_agent_episode", "episodic", true, updated.SummarizedMessageCount, $"status={runStatus},steps={stepCount}");
        return updated;
    }

    // --- Context assembly with provider privacy gate ---

    /// <summary>
    /// Builds a compact prompt block containing persona card, prudent habits, and relevant long-term facts.
    /// Returns null if memory is disabled or the target provider is NOT explicitly allowed by the user.
    /// </summary>
    public string? BuildPromptContextIfAllowed(string providerKey, string? currentQuery, bool compactOnly = false)
    {
        MemorySettings settings = _store.LoadSettings();
        if (!settings.IsProviderAllowed(providerKey))
        {
            return null;
        }

        var sb = new StringBuilder();
        PersonaCard persona = _store.LoadPersonaCard();
        var personaParts = new List<string>();
        if (!string.IsNullOrWhiteSpace(persona.UserName)) personaParts.Add($"Nome: {persona.UserName}");
        if (!string.IsNullOrWhiteSpace(persona.RoleOrContext)) personaParts.Add($"Contesto: {persona.RoleOrContext}");
        if (!string.IsNullOrWhiteSpace(persona.Tone)) personaParts.Add($"Tono: {persona.Tone}");
        if (!string.IsNullOrWhiteSpace(persona.Language)) personaParts.Add($"Lingua: {persona.Language}");
        if (!string.IsNullOrWhiteSpace(persona.ResponseStyle)) personaParts.Add($"Stile: {persona.ResponseStyle}");
        if (!string.IsNullOrWhiteSpace(persona.CustomNotes) && !compactOnly) personaParts.Add($"Note: {persona.CustomNotes}");

        if (personaParts.Count > 0)
        {
            sb.AppendLine("[Persona utente] " + string.Join(" | ", personaParts));
        }

        if (!compactOnly)
        {
            HabitProfile habits = _store.LoadHabits();
            if (habits.TotalTurnsObserved >= MinHabitObservationsToSurface)
            {
                var habitParts = new List<string>();
                if (!string.IsNullOrWhiteSpace(habits.PreferredResponseStyle))
                {
                    habitParts.Add($"stile preferito: {habits.PreferredResponseStyle}");
                }

                var topTools = habits.ToolCounts
                    .Where(kv => kv.Value >= MinHabitObservationsToSurface)
                    .OrderByDescending(kv => kv.Value)
                    .Take(3)
                    .Select(kv => kv.Key)
                    .ToList();
                if (topTools.Count > 0)
                {
                    habitParts.Add($"strumenti frequenti: {string.Join(", ", topTools)}");
                }

                var topBucket = habits.HourBucketCounts
                    .OrderByDescending(kv => kv.Value)
                    .FirstOrDefault();
                if (!string.IsNullOrEmpty(topBucket.Key) && topBucket.Value >= MinHabitObservationsToSurface)
                {
                    habitParts.Add($"fascia abituale: {topBucket.Key}");
                }

                if (habitParts.Count > 0)
                {
                    sb.AppendLine("[Abitudini osservate] " + string.Join(" | ", habitParts));
                }
            }
        }

        int maxFacts = compactOnly ? 3 : 6;
        IReadOnlyList<MemoryFact> recalled = RecallRelevantFacts(currentQuery, maxFacts);
        if (recalled.Count > 0)
        {
            sb.AppendLine("[Memoria rilevante]");
            foreach (MemoryFact fact in recalled)
            {
                sb.Append("- (").Append(fact.Category).Append(") ").AppendLine(fact.Content);
            }
        }

        string result = sb.ToString().Trim();
        return string.IsNullOrWhiteSpace(result) ? null : result;
    }

    /// <summary>
    /// Returns a redacted summary for reports/AgentLink strictly when the user opted in.
    /// Defaults to null (zero memory ever leaves for reports or AgentLink without explicit opt-in).
    /// </summary>
    public string? GetExportableSummaryIfOptedIn()
    {
        MemorySettings settings = _store.LoadSettings();
        if (!settings.Enabled || !settings.AllowExportToReportsOrAgentLink)
        {
            return null;
        }

        return BuildPromptContextIfAllowed("gemini", null, compactOnly: true);
    }

    private IEnumerable<string?>? GetExtraSecrets()
    {
        try
        {
            return _extraSecretsProvider?.Invoke();
        }
        catch
        {
            return null;
        }
    }

    [GeneratedRegex(@"\b(rispondi\s+(in\s+modo\s+)?(breve|sintetico|conciso)|sii\s+breve|in\s+breve|tl;?dr)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BriefStyleRegex();

    [GeneratedRegex(@"\b(rispondi\s+in\s+modo\s+dettagliato|spiega\s+bene|approfondisci\s+tutto|nel\s+dettaglio)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DetailedStyleRegex();
}

