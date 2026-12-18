using System.Text.Json.Serialization;

namespace Grail.Core.Perception;

public static class PerceptionDefaults
{
    public const string AgentLinkAlertKind = "perception_alert";
    public const string AgentLinkBriefingKind = "perception_briefing";

    public const int DefaultDailyBudget = 12;
    public const int MinDailyBudget = 1;
    public const int MaxDailyBudget = 100;

    public const int DefaultQuietStartHour = 22;
    public const int DefaultQuietStartMinute = 0;
    public const int DefaultQuietEndHour = 8;
    public const int DefaultQuietEndMinute = 0;

    public const int DefaultGroupingWindowMinutes = 5;
    public const int MinGroupingWindowMinutes = 0;
    public const int MaxGroupingWindowMinutes = 60;
    public const int GroupingFlushBatchThreshold = 5;

    public const int DefaultDedupWindowMinutes = 60;
    public const int MinDedupWindowMinutes = 1;
    public const int MaxDedupWindowMinutes = 1440;

    public const int DefaultPollIntervalMinutes = 10;
    public const int MinPollIntervalMinutes = 1;
    public const int MaxPollIntervalMinutes = 120;

    public const int DefaultBriefingHour = 8;
    public const int DefaultBriefingMinute = 30;

    public const int DefaultRamAlertPercent = 88;
    public const int DefaultDiskFreeAlertPercent = 12;
    public const int DefaultFolderGrowthAlertMb = 1024;
    public const int DefaultFolderMaxSizeAlertMb = 10240;
    public const int DefaultBatteryLowPercent = 20;
    public const int DefaultCalendarLeadMinutes = 30;

    public const int MaxRetainedEvents = 200;
    public const int MaxTitleLength = 120;
    public const int MaxSummaryLength = 280;
    public const int MaxReminderTitleLength = 160;
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum PerceptionSourceKind
{
    ActiveWindow,
    GitRepos,
    SystemResources,
    Calendar,
    GrowingFolders,
    BatteryPower,
    Observer,
    Reminder,
    Briefing
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum PerceptionPriority
{
    Low = 1,
    Normal = 2,
    High = 3,
    Critical = 4
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum NotificationDispatchDecision
{
    DeliverNow,
    SuppressedDuplicate,
    DeferredQuietHours,
    DeferredGrouping,
    SuppressedBudgetExhausted,
    BlockedKillSwitch,
    BlockedChannelDisabled
}

public sealed record PerceptionSourceDescriptor(
    PerceptionSourceKind Kind,
    string DisplayName,
    string PlainDescription,
    string WhatItCollects,
    string WhatItNeverCollects,
    bool IsPreparedOnly = false);

public static class PerceptionSourceCatalog
{
    public static IReadOnlyList<PerceptionSourceDescriptor> All { get; } =
    [
        new(
            PerceptionSourceKind.ActiveWindow,
            "Finestra attiva",
            "Rileva solo quale programma è in primo piano in questo momento.",
            "Nome del processo (es. devenv, msedge, explorer).",
            "Titoli delle finestre, indirizzi web, testi scritti o immagini dello schermo."),
        new(
            PerceptionSourceKind.GitRepos,
            "Repository Git autorizzati",
            "Controlla lo stato dei repository nelle sole cartelle che hai autorizzato.",
            "Nome della cartella del repository, ramo attivo e numero di file modificati.",
            "Contenuto dei file, diff, messaggi di commit o credenziali Git."),
        new(
            PerceptionSourceKind.SystemResources,
            "Risorse del PC",
            "Tiene d'occhio memoria RAM, spazio libero sui dischi e ore di accensione.",
            "Percentuali e gigabyte aggregati (RAM, dischi fissi, core CPU, uptime).",
            "Nomi dei tuoi file personali o contenuto dei programmi."),
        new(
            PerceptionSourceKind.Calendar,
            "Calendario imminente",
            "Ti avvisa prima degli impegni del calendario ICS collegato in Email e calendario.",
            "Solo numero di impegni in arrivo e orario del prossimo quando collegato.",
            "Descrizione completa degli eventi, allegati, partecipanti o email.",
            IsPreparedOnly: false),
        new(
            PerceptionSourceKind.GrowingFolders,
            "Cartelle che si riempiono",
            "Controlla se una cartella autorizzata cresce rapidamente o supera la soglia.",
            "Nome della cartella e dimensione totale in MB/GB (baseline con impronta protetta).",
            "Elenco dei file interni, nomi o contenuti dei documenti."),
        new(
            PerceptionSourceKind.BatteryPower,
            "Batteria ed energia",
            "Avvisa se il PC è a batteria sotto la soglia o se cambia l'alimentazione.",
            "Percentuale batteria, presenza alimentatore e stato risparmio energetico.",
            "Dati personali, posizioni o cronologia d'uso.")
    ];
}

/// <summary>
/// User preferences for local perception and proactivity.
/// Every sensor source, morning briefing, and external AgentLink forwarding defaults to OFF.
/// </summary>
public sealed record PerceptionSettings(
    [property: JsonPropertyName("enabled")] bool Enabled = false,
    [property: JsonPropertyName("poll_interval_minutes")] int PollIntervalMinutes = PerceptionDefaults.DefaultPollIntervalMinutes,
    [property: JsonPropertyName("source_active_window")] bool ActiveWindowEnabled = false,
    [property: JsonPropertyName("source_git_repos")] bool GitReposEnabled = false,
    [property: JsonPropertyName("source_system_resources")] bool SystemResourcesEnabled = false,
    [property: JsonPropertyName("source_calendar")] bool CalendarEnabled = false,
    [property: JsonPropertyName("source_growing_folders")] bool GrowingFoldersEnabled = false,
    [property: JsonPropertyName("source_battery_power")] bool BatteryPowerEnabled = false,
    [property: JsonPropertyName("daily_budget")] int DailyBudget = PerceptionDefaults.DefaultDailyBudget,
    [property: JsonPropertyName("quiet_hours_enabled")] bool QuietHoursEnabled = true,
    [property: JsonPropertyName("quiet_start_hour")] int QuietStartHour = PerceptionDefaults.DefaultQuietStartHour,
    [property: JsonPropertyName("quiet_start_minute")] int QuietStartMinute = PerceptionDefaults.DefaultQuietStartMinute,
    [property: JsonPropertyName("quiet_end_hour")] int QuietEndHour = PerceptionDefaults.DefaultQuietEndHour,
    [property: JsonPropertyName("quiet_end_minute")] int QuietEndMinute = PerceptionDefaults.DefaultQuietEndMinute,
    [property: JsonPropertyName("allow_critical_in_quiet_hours")] bool AllowCriticalInQuietHours = true,
    [property: JsonPropertyName("grouping_window_minutes")] int GroupingWindowMinutes = PerceptionDefaults.DefaultGroupingWindowMinutes,
    [property: JsonPropertyName("dedup_window_minutes")] int DedupWindowMinutes = PerceptionDefaults.DefaultDedupWindowMinutes,
    [property: JsonPropertyName("notify_windows")] bool NotifyWindows = true,
    [property: JsonPropertyName("notify_agentlink")] bool NotifyAgentLink = false,
    [property: JsonPropertyName("briefing_enabled")] bool BriefingEnabled = false,
    [property: JsonPropertyName("briefing_hour")] int BriefingHour = PerceptionDefaults.DefaultBriefingHour,
    [property: JsonPropertyName("briefing_minute")] int BriefingMinute = PerceptionDefaults.DefaultBriefingMinute,
    [property: JsonPropertyName("send_briefing_to_agentlink")] bool SendBriefingToAgentLink = false,
    [property: JsonPropertyName("ram_alert_percent")] int RamAlertPercent = PerceptionDefaults.DefaultRamAlertPercent,
    [property: JsonPropertyName("disk_free_alert_percent")] int DiskFreeAlertPercent = PerceptionDefaults.DefaultDiskFreeAlertPercent,
    [property: JsonPropertyName("folder_growth_alert_mb")] int FolderGrowthAlertMb = PerceptionDefaults.DefaultFolderGrowthAlertMb,
    [property: JsonPropertyName("folder_max_size_alert_mb")] int FolderMaxSizeAlertMb = PerceptionDefaults.DefaultFolderMaxSizeAlertMb,
    [property: JsonPropertyName("battery_low_percent")] int BatteryLowPercent = PerceptionDefaults.DefaultBatteryLowPercent,
    [property: JsonPropertyName("calendar_lead_minutes")] int CalendarLeadMinutes = PerceptionDefaults.DefaultCalendarLeadMinutes)
{
    public static PerceptionSettings Default { get; } = new();

    public bool IsSourceEnabled(PerceptionSourceKind source) => source switch
    {
        PerceptionSourceKind.ActiveWindow => ActiveWindowEnabled,
        PerceptionSourceKind.GitRepos => GitReposEnabled,
        PerceptionSourceKind.SystemResources => SystemResourcesEnabled,
        PerceptionSourceKind.Calendar => CalendarEnabled,
        PerceptionSourceKind.GrowingFolders => GrowingFoldersEnabled,
        PerceptionSourceKind.BatteryPower => BatteryPowerEnabled,
        _ => false
    };

    public int EnabledSensorCount =>
        (ActiveWindowEnabled ? 1 : 0) +
        (GitReposEnabled ? 1 : 0) +
        (SystemResourcesEnabled ? 1 : 0) +
        (CalendarEnabled ? 1 : 0) +
        (GrowingFoldersEnabled ? 1 : 0) +
        (BatteryPowerEnabled ? 1 : 0);

    public PerceptionSettings Normalize() => new(
        Enabled: Enabled,
        PollIntervalMinutes: Math.Clamp(PollIntervalMinutes, PerceptionDefaults.MinPollIntervalMinutes, PerceptionDefaults.MaxPollIntervalMinutes),
        ActiveWindowEnabled: ActiveWindowEnabled,
        GitReposEnabled: GitReposEnabled,
        SystemResourcesEnabled: SystemResourcesEnabled,
        CalendarEnabled: CalendarEnabled,
        GrowingFoldersEnabled: GrowingFoldersEnabled,
        BatteryPowerEnabled: BatteryPowerEnabled,
        DailyBudget: Math.Clamp(DailyBudget, PerceptionDefaults.MinDailyBudget, PerceptionDefaults.MaxDailyBudget),
        QuietHoursEnabled: QuietHoursEnabled,
        QuietStartHour: Math.Clamp(QuietStartHour, 0, 23),
        QuietStartMinute: Math.Clamp(QuietStartMinute, 0, 59),
        QuietEndHour: Math.Clamp(QuietEndHour, 0, 23),
        QuietEndMinute: Math.Clamp(QuietEndMinute, 0, 59),
        AllowCriticalInQuietHours: AllowCriticalInQuietHours,
        GroupingWindowMinutes: Math.Clamp(GroupingWindowMinutes, PerceptionDefaults.MinGroupingWindowMinutes, PerceptionDefaults.MaxGroupingWindowMinutes),
        DedupWindowMinutes: Math.Clamp(DedupWindowMinutes, PerceptionDefaults.MinDedupWindowMinutes, PerceptionDefaults.MaxDedupWindowMinutes),
        NotifyWindows: NotifyWindows,
        NotifyAgentLink: NotifyAgentLink,
        BriefingEnabled: BriefingEnabled,
        BriefingHour: Math.Clamp(BriefingHour, 0, 23),
        BriefingMinute: Math.Clamp(BriefingMinute, 0, 59),
        SendBriefingToAgentLink: SendBriefingToAgentLink,
        RamAlertPercent: Math.Clamp(RamAlertPercent, 50, 99),
        DiskFreeAlertPercent: Math.Clamp(DiskFreeAlertPercent, 1, 50),
        FolderGrowthAlertMb: Math.Clamp(FolderGrowthAlertMb, 50, 102_400),
        FolderMaxSizeAlertMb: Math.Clamp(FolderMaxSizeAlertMb, 100, 1_048_576),
        BatteryLowPercent: Math.Clamp(BatteryLowPercent, 5, 50),
        CalendarLeadMinutes: Math.Clamp(CalendarLeadMinutes, 5, 240));
}

/// <summary>
/// Metadata-only event routed through the local perception bus.
/// Never carries file contents, mail bodies, screen pixels, or secrets.
/// </summary>
public sealed record PerceptionEvent(
    [property: JsonPropertyName("event_id")] string EventId,
    [property: JsonPropertyName("timestamp_utc")] DateTimeOffset TimestampUtc,
    [property: JsonPropertyName("source")] PerceptionSourceKind Source,
    [property: JsonPropertyName("category")] string Category,
    [property: JsonPropertyName("dedup_key")] string DedupKey,
    [property: JsonPropertyName("priority")] PerceptionPriority Priority,
    [property: JsonPropertyName("title")] string Title,
    [property: JsonPropertyName("summary")] string Summary,
    [property: JsonPropertyName("metadata")] IReadOnlyDictionary<string, string>? Metadata = null);

public sealed record NotificationBudgetState(
    [property: JsonPropertyName("local_date")] string LocalDate = "",
    [property: JsonPropertyName("sent_today_count")] int SentTodayCount = 0,
    [property: JsonPropertyName("recent_dedup_keys")] Dictionary<string, DateTimeOffset>? RecentDedupKeys = null,
    [property: JsonPropertyName("pending_grouped")] List<PerceptionEvent>? PendingGrouped = null,
    [property: JsonPropertyName("last_group_flush_utc")] DateTimeOffset? LastGroupFlushUtc = null,
    [property: JsonPropertyName("last_briefing_local_date")] string? LastBriefingLocalDate = null,
    [property: JsonPropertyName("folder_size_baselines_mb")] Dictionary<string, double>? FolderSizeBaselinesMb = null)
{
    public static NotificationBudgetState Empty { get; } = new();
}

public sealed record NotificationDispatchResult(
    NotificationDispatchDecision Decision,
    int EventCount,
    bool WindowsNotified,
    bool AgentLinkNotified,
    string Reason);

public sealed record PerceptionProbeReading(
    PerceptionSourceKind Source,
    bool IsAvailable,
    string Status,
    string Summary,
    IReadOnlyDictionary<string, string> Metrics,
    IReadOnlyList<PerceptionEvent> CandidateEvents,
    IReadOnlyDictionary<string, double>? FolderBaselineUpdates = null);

public sealed record PerceptionPreviewItem(
    PerceptionSourceKind Source,
    string DisplayName,
    bool IsEnabled,
    bool IsAvailable,
    string Status,
    string PreviewText,
    DateTimeOffset CapturedUtc);

public sealed record PerceptionPreviewSnapshot(
    DateTimeOffset CapturedUtc,
    IReadOnlyList<PerceptionPreviewItem> Items,
    int PendingRemindersCount,
    int SentTodayCount,
    int DailyBudget,
    bool IsQuietHoursNow);

public sealed record ReminderItem(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("title")] string Title,
    [property: JsonPropertyName("due_utc")] DateTimeOffset DueUtc,
    [property: JsonPropertyName("created_utc")] DateTimeOffset CreatedUtc,
    [property: JsonPropertyName("is_completed")] bool IsCompleted = false,
    [property: JsonPropertyName("notified_utc")] DateTimeOffset? NotifiedUtc = null,
    [property: JsonPropertyName("source")] string Source = "chat");

public sealed record ReminderChatResult(
    bool Matched,
    bool Saved,
    bool RefusedForSecret,
    ReminderItem? Reminder = null,
    string? UserReply = null);

public sealed record BriefingSnapshot(
    DateTimeOffset GeneratedUtc,
    string Title,
    string Summary,
    IReadOnlyList<string> Sections,
    bool WindowsNotified,
    bool AgentLinkNotified);

public sealed record PerceptionExportPayload(
    [property: JsonPropertyName("exported_utc")] DateTimeOffset ExportedUtc,
    [property: JsonPropertyName("privacy_note")] string PrivacyNote,
    [property: JsonPropertyName("settings")] PerceptionSettings Settings,
    [property: JsonPropertyName("budget_state")] NotificationBudgetState BudgetState,
    [property: JsonPropertyName("recent_events")] IReadOnlyList<PerceptionEvent> RecentEvents,
    [property: JsonPropertyName("reminders")] IReadOnlyList<ReminderItem> Reminders);

public sealed record PerceptionAuditEntry(
    long Id,
    DateTimeOffset TimestampUtc,
    string Operation,
    string Source,
    string Decision,
    int ItemCount,
    bool WindowsNotified,
    bool AgentLinkNotified,
    string Summary);

/// <summary>
/// Read-only probe that collects metadata-only perception readings from the local machine.
/// </summary>
public interface IPerceptionProbe
{
    Task<PerceptionProbeReading> SampleAsync(
        PerceptionSourceKind source,
        PerceptionSettings settings,
        IReadOnlyList<string> allowedFolders,
        IReadOnlyDictionary<string, double> folderBaselinesMb,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Metadata-only audit sink for perception events, budget decisions, briefings, and reminders.
/// </summary>
public interface IPerceptionAuditSink
{
    void RecordPerceptionAudit(
        string operation,
        string source,
        string decision,
        int itemCount,
        bool windowsNotified,
        bool agentLinkNotified,
        string summary);
}

