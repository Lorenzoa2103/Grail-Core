using System.Text.Json.Serialization;

namespace Grail.Core.Power;

public enum PowerAction
{
    Suspend,
    Lock,
    Hibernate
}

public enum PowerActionOutcome
{
    Succeeded,
    BlockedKillSwitch,
    InvalidAction,
    HibernateDisabled,
    Failed
}

public sealed record PowerStateRecord(
    [property: JsonPropertyName("state")] string State,
    [property: JsonPropertyName("timestamp_utc")] DateTimeOffset TimestampUtc,
    [property: JsonPropertyName("action")] string Action,
    [property: JsonPropertyName("trigger_source")] string TriggerSource,
    [property: JsonPropertyName("snapshot_id")] string? SnapshotId = null);

public sealed record PreSuspendReportResult(
    bool SnapshotSaved,
    bool ReportSynced,
    bool BackendNotified,
    string? SnapshotId = null,
    string? Note = null);

public sealed record PowerBackendResult(
    bool IsSuccess,
    bool IsHibernateDisabled = false,
    int? Win32ErrorCode = null,
    string? ErrorMessage = null);

public sealed record PowerActionResult(
    bool IsSuccess,
    PowerActionOutcome Outcome,
    PowerAction? Action,
    string Message,
    bool SnapshotSaved = false,
    bool ReportSynced = false,
    bool BackendNotified = false,
    string? Warning = null);

public sealed record PowerAuditEntry(
    long Id,
    DateTimeOffset TimestampUtc,
    string Action,
    string TriggerSource,
    PowerActionOutcome Outcome,
    bool SnapshotSaved,
    bool ReportSynced,
    bool BackendNotified,
    string Summary);

public interface IPowerAuditSink
{
    void RecordPowerAudit(
        string action,
        string triggerSource,
        PowerActionOutcome outcome,
        bool snapshotSaved,
        bool reportSynced,
        bool backendNotified,
        string summary);

    IReadOnlyList<PowerAuditEntry> GetRecentPowerAuditEntries(int limit = 20);
}

public interface ISystemPowerBackend
{
    bool IsHibernateEnabled();
    PowerBackendResult Execute(PowerAction action);
}

