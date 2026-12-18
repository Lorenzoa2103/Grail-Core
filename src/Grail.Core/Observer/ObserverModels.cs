using System.Text.Json.Serialization;

namespace Grail.Core.Observer;

public static class ObserverDefaults
{
    public const string AgentLinkReportKind = "observer_alert";

    public const int DefaultIntervalMinutes = 60;
    public const int MinIntervalMinutes = 15;
    public const int MaxIntervalMinutes = 1440;

    public const int DefaultDiskFreePercentThreshold = 10;
    public const int MinDiskFreePercentThreshold = 1;
    public const int MaxDiskFreePercentThreshold = 50;

    public const int DefaultDiskFreeGbThreshold = 15;
    public const int MinDiskFreeGbThreshold = 1;
    public const int MaxDiskFreeGbThreshold = 500;

    public const int DefaultRamUsedPercentThreshold = 90;
    public const int MinRamUsedPercentThreshold = 50;
    public const int MaxRamUsedPercentThreshold = 99;

    public const int DefaultEventLogErrorsThreshold = 10;
    public const int MinEventLogErrorsThreshold = 1;
    public const int MaxEventLogErrorsThreshold = 500;

    public const int DefaultFailedLoginsThreshold = 5;
    public const int MinFailedLoginsThreshold = 1;
    public const int MaxFailedLoginsThreshold = 100;

    public const int DefaultCooldownHours = 24;
    public const int MinCooldownHours = 1;
    public const int MaxCooldownHours = 168;
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ObserverProfile
{
    Balanced,
    Silent,
    Attentive,
    Custom
}

public sealed record ObserverSettings(
    [property: JsonPropertyName("enabled")] bool Enabled = true,
    [property: JsonPropertyName("run_on_startup")] bool RunOnStartup = true,
    [property: JsonPropertyName("interval_minutes")] int IntervalMinutes = ObserverDefaults.DefaultIntervalMinutes,
    [property: JsonPropertyName("disk_free_percent_threshold")] int DiskFreePercentThreshold = ObserverDefaults.DefaultDiskFreePercentThreshold,
    [property: JsonPropertyName("disk_free_gb_threshold")] int DiskFreeGbThreshold = ObserverDefaults.DefaultDiskFreeGbThreshold,
    [property: JsonPropertyName("ram_used_percent_threshold")] int RamUsedPercentThreshold = ObserverDefaults.DefaultRamUsedPercentThreshold,
    [property: JsonPropertyName("event_log_errors_threshold")] int EventLogErrorsThreshold = ObserverDefaults.DefaultEventLogErrorsThreshold,
    [property: JsonPropertyName("failed_logins_threshold")] int FailedLoginsThreshold = ObserverDefaults.DefaultFailedLoginsThreshold,
    [property: JsonPropertyName("cooldown_hours")] int CooldownHours = ObserverDefaults.DefaultCooldownHours,
    [property: JsonPropertyName("notify_windows")] bool NotifyWindows = true,
    [property: JsonPropertyName("notify_agentlink")] bool NotifyAgentLink = true,
    [property: JsonPropertyName("profile")] ObserverProfile Profile = ObserverProfile.Balanced)
{
    public static ObserverSettings Default { get; } = new();

    // Task 61: osservatore sempre attivo e implicito con Grail aperto.
    // Niente toggle, profili o custom: una sola configurazione bilanciata.
    public ObserverSettings Normalize() => new(
        Enabled: true,
        RunOnStartup: true,
        IntervalMinutes: ObserverDefaults.DefaultIntervalMinutes,
        DiskFreePercentThreshold: ObserverDefaults.DefaultDiskFreePercentThreshold,
        DiskFreeGbThreshold: ObserverDefaults.DefaultDiskFreeGbThreshold,
        RamUsedPercentThreshold: ObserverDefaults.DefaultRamUsedPercentThreshold,
        EventLogErrorsThreshold: ObserverDefaults.DefaultEventLogErrorsThreshold,
        FailedLoginsThreshold: ObserverDefaults.DefaultFailedLoginsThreshold,
        CooldownHours: ObserverDefaults.DefaultCooldownHours,
        NotifyWindows: true,
        NotifyAgentLink: true,
        Profile: ObserverProfile.Balanced);
}

public static class ObserverPresets
{
    public static ObserverSettings ApplyProfile(ObserverProfile profile, ObserverSettings? current = null) =>
        ObserverSettings.Default.Normalize();

    public static string DescribeProfile(ObserverProfile profile) =>
        "Sempre attivo con Grail aperto: controlla all'avvio e ogni 60 minuti con soglie equilibrate (anti-spam 24 ore). Per fermarlo chiudi Grail.";
}

public sealed record DiskMetric(
    string DriveName,
    double TotalGb,
    double FreeGb,
    double FreePercent);

public sealed record ObserverProbeSnapshot(
    DateTimeOffset CapturedUtc,
    IReadOnlyList<DiskMetric> Disks,
    double? RamUsedPercent,
    int RecentEventLogErrors,
    int PendingWindowsUpdates,
    bool WindowsUpdateRebootRequired,
    IReadOnlyList<string> StartupItemIdentifiers,
    IReadOnlyList<string> InstalledAppIdentifiers,
    IReadOnlyList<string> ServiceIdentifiers,
    int? RecentFailedLogins);

public enum ObserverSeverity
{
    Warning = 1,
    Error = 2
}

public sealed record ObserverFinding(
    string IssueKey,
    ObserverSeverity Severity,
    double WorseningScore,
    double WorseningDelta,
    string RedactedMessage);

public sealed record ObserverActiveAlert(
    [property: JsonPropertyName("issue_key")] string IssueKey,
    [property: JsonPropertyName("severity")] string Severity,
    [property: JsonPropertyName("worsening_score")] double WorseningScore,
    [property: JsonPropertyName("first_seen_utc")] DateTimeOffset FirstSeenUtc,
    [property: JsonPropertyName("last_notified_utc")] DateTimeOffset LastNotifiedUtc);

public sealed record ObserverState(
    [property: JsonPropertyName("baseline_initialized")] bool BaselineInitialized = false,
    [property: JsonPropertyName("startup_hashes")] IReadOnlyList<string>? StartupHashes = null,
    [property: JsonPropertyName("installed_app_hashes")] IReadOnlyList<string>? InstalledAppHashes = null,
    [property: JsonPropertyName("service_hashes")] IReadOnlyList<string>? ServiceHashes = null,
    [property: JsonPropertyName("active_alerts")] IReadOnlyList<ObserverActiveAlert>? ActiveAlerts = null,
    [property: JsonPropertyName("last_check_utc")] DateTimeOffset? LastCheckUtc = null,
    [property: JsonPropertyName("last_outcome")] string? LastOutcome = null,
    [property: JsonPropertyName("last_summary")] string? LastSummary = null)
{
    public static ObserverState Empty { get; } = new();
}

public enum ObserverRunOutcome
{
    Ok,
    BaselineInitialized,
    AlertsRaised,
    AlertsSuppressed,
    SkippedDisabled,
    BlockedByKillSwitch,
    Failed
}

public sealed record ObserverRunResult(
    ObserverRunOutcome Outcome,
    DateTimeOffset CompletedUtc,
    string TriggerSource,
    int FindingsCount,
    int NotifiedCount,
    int SuppressedCount,
    bool WindowsNotified,
    bool AgentLinkNotified,
    string Message,
    string? IssueKeysSummary = null);

public sealed record ObserverAuditEntry(
    long Id,
    DateTimeOffset TimestampUtc,
    string TriggerSource,
    ObserverRunOutcome Outcome,
    int FindingsCount,
    int NotifiedCount,
    int SuppressedCount,
    bool WindowsNotified,
    bool AgentLinkNotified,
    string Summary);

/// <summary>
/// Read-only probe gathering lightweight PC health and security signals.
/// </summary>
public interface IObserverProbe
{
    Task<ObserverProbeSnapshot> CollectAsync(TimeSpan lookbackWindow, CancellationToken cancellationToken = default);
}

/// <summary>
/// Delivers local OS notifications (e.g. Windows tray toast/balloon) without throwing on failure.
/// </summary>
public interface IObserverNotifier
{
    void ShowNotification(string title, string message, bool isError);
}

/// <summary>
/// Metadata-only audit sink for background observer runs.
/// </summary>
public interface IObserverAuditSink
{
    void RecordObserverAudit(
        string triggerSource,
        ObserverRunOutcome outcome,
        int findingsCount,
        int notifiedCount,
        int suppressedCount,
        bool windowsNotified,
        bool agentLinkNotified,
        string summary);
}

