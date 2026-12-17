namespace Grail.Core.Memory;

/// <summary>
/// Controls local 4-layer memory behavior and per-provider / export privacy boundaries.
/// Memory is never exported to reports or AgentLink unless AllowExportToReportsOrAgentLink is explicitly enabled.
/// </summary>
public sealed record MemorySettings(
    bool Enabled = true,
    bool AutoLearnHabits = true,
    bool ShareWithGemini = true,
    bool ShareWithGroq = true,
    bool ShareWithOpenRouter = false,
    bool ShareWithCustom = false,
    bool AllowExportToReportsOrAgentLink = false)
{
    public static readonly MemorySettings Default = new();

    public bool IsProviderAllowed(string providerKey)
    {
        if (!Enabled || string.IsNullOrWhiteSpace(providerKey))
        {
            return false;
        }

        return providerKey.Trim().ToLowerInvariant() switch
        {
            "gemini" => ShareWithGemini,
            "groq" => ShareWithGroq,
            "openrouter" => ShareWithOpenRouter,
            "custom" => ShareWithCustom,
            _ => false
        };
    }
}

/// <summary>
/// Layer 2: Long-term fact, preference, or decision stored locally (zero secrets).
/// </summary>
public sealed record MemoryFact(
    string Id,
    string Content,
    string Category,
    IReadOnlyList<string> Tags,
    DateTimeOffset CreatedUtc,
    DateTimeOffset UpdatedUtc,
    string Source = "manual");

/// <summary>
/// Layer 3: Prudent aggregate habit profile learned from turns and tool usage.
/// Stores counts only — never raw message content or inferred sensitive data.
/// </summary>
public sealed record HabitProfile(
    int TotalTurnsObserved,
    Dictionary<string, int> TopicCounts,
    Dictionary<string, int> ToolCounts,
    Dictionary<string, int> HourBucketCounts,
    string? PreferredResponseStyle,
    DateTimeOffset UpdatedUtc)
{
    public static HabitProfile Empty() => new(
        TotalTurnsObserved: 0,
        TopicCounts: new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase),
        ToolCounts: new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase),
        HourBucketCounts: new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase),
        PreferredResponseStyle: null,
        UpdatedUtc: DateTimeOffset.UtcNow);
}

/// <summary>
/// Layer 4: Resident persona card describing who the user is and how they want Grail to respond.
/// Always injected in compact form when memory is enabled and allowed for the chosen provider.
/// </summary>
public sealed record PersonaCard(
    string UserName = "",
    string RoleOrContext = "",
    string Tone = "chiaro, diretto e collaborativo",
    string Language = "italiano",
    string ResponseStyle = "conciso ma completo",
    string CustomNotes = "",
    DateTimeOffset UpdatedUtc = default)
{
    public static readonly PersonaCard Default = new(
        UserName: "",
        RoleOrContext: "",
        Tone: "chiaro, diretto e collaborativo",
        Language: "italiano",
        ResponseStyle: "conciso ma completo",
        CustomNotes: "",
        UpdatedUtc: DateTimeOffset.UnixEpoch);

    public bool IsEmpty =>
        string.IsNullOrWhiteSpace(UserName) &&
        string.IsNullOrWhiteSpace(RoleOrContext) &&
        string.IsNullOrWhiteSpace(CustomNotes);
}

/// <summary>
/// Compact episodic summary for older turns of a long conversation, preserving decisions and preferences.
/// </summary>
public sealed record EpisodicSummary(
    string ConversationId,
    string SummaryText,
    int SummarizedMessageCount,
    long LastSummarizedMessageId,
    DateTimeOffset UpdatedUtc);

public sealed record MemoryRememberResult(
    bool Triggered,
    bool Saved,
    bool RefusedForSecret,
    MemoryFact? Fact = null,
    string? UserNotice = null);

public interface IMemoryAuditSink
{
    void RecordMemoryAudit(string operation, string layer, bool isSuccess, int itemCount, string summary);
}

public static class MemoryCategories
{
    public const string Fact = "fatto";
    public const string Preference = "preferenza";
    public const string Decision = "decisione";
    public const string Project = "progetto";
    public const string Other = "altro";

    public static readonly IReadOnlyList<string> All = [Fact, Preference, Decision, Project, Other];

    public static string Normalize(string? category)
    {
        if (string.IsNullOrWhiteSpace(category))
        {
            return Fact;
        }

        string clean = category.Trim().ToLowerInvariant();
        return All.Contains(clean, StringComparer.Ordinal) ? clean : Other;
    }
}

