using System.Text.Json;
using System.Text.Json.Serialization;
using Grail.Core.Tools;

namespace Grail.Core.Autonomy;

public static class AutonomyDefaults
{
    public const int MinLeaseMinutes = 1;
    public const int DefaultLeaseMinutes = 60;
    public const int MaxLeaseMinutes = 24 * 60; // Hard cap: 24 hours, never permanent.

    public const int MaxActiveLeases = 50;
    public const int MaxLeaseReasonChars = 160;
    public const int MaxAwayTasks = 100;
    public const int MaxAwayTitleChars = 140;
    public const int MaxAwayInstructionChars = 600;
    public const int ProposalTtlMinutes = 5;

    public const double LowDiskWarningPercent = 15.0;
    public const double LowDiskErrorPercent = 5.0;
    public const double LowDiskWarningGb = 20.0;
    public const double LowDiskErrorGb = 5.0;

    /// <summary>
    /// Strictly reversible file write tools eligible for path-scoped free write or active lease bypass.
    /// Deletions (even to quarantine) and permanent purges are deliberately excluded.
    /// </summary>
    public static readonly IReadOnlySet<string> ReversibleFileWriteTools = new HashSet<string>(StringComparer.Ordinal)
    {
        "write_file",
        "rename_file",
        "move_file",
        "copy_file",
        "restore_quarantined_file"
    };

    /// <summary>
    /// Tools that must NEVER execute autonomously during away mode or be auto-approved by a lease.
    /// </summary>
    public static readonly IReadOnlySet<string> ForbiddenAutonomousTools = new HashSet<string>(StringComparer.Ordinal)
    {
        "delete_file",
        "purge_quarantined_file",
        "clean_files_to_quarantine",
        "kill_process",
        "open_url",
        "suspend_pc",
        "set_windows_setting",
        "undo_windows_setting",
        "antigravity_prompt",
        "antigravity_continue",
        "capture_screen",
        "ui_click",
        "ui_type_text",
        "send_email",
        "send_message"
    };

    /// <summary>
    /// Keywords indicating external sends, payments, or deletions that are blocked in away mode.
    /// </summary>
    public static readonly string[] AwayForbiddenKeywords =
    [
        "invia",
        "spedisci",
        "manda email",
        "manda mail",
        "manda messaggio",
        "paga",
        "pagamento",
        "bonifico",
        "acquista",
        "compra",
        "elimina",
        "cancella",
        "svuota quarantena",
        "rimuovi file",
        "send email",
        "send message",
        "pay",
        "payment",
        "purchase",
        "delete",
        "purge"
    ];
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum FolderAccessLevel
{
    ReadOnly = 0,
    WriteWithConfirmation = 1,
    ReversibleWriteFree = 2
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum LeaseScopeKind
{
    FolderReversibleWrite = 0,
    ToolReversibleWrite = 1
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum AwayTaskStatus
{
    Pending = 0,
    Running = 1,
    Completed = 2,
    PendingConfirmation = 3,
    Blocked = 4,
    Failed = 5,
    Cancelled = 6
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ConversationalConfigActionKind
{
    EnableObserver,
    DisableObserver,
    EnableSilenceUntilTomorrow,
    DisableSilence,
    AddAllowedFolder,
    GrantFolderLease,
    EnableAwayMode,
    DisableAwayMode,
    RunDiagnostics
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum DiagnosticSeverity
{
    Ok = 0,
    Info = 1,
    Warning = 2,
    Error = 3
}

public enum AutonomyPolicyAction
{
    NoOverride = 0,
    AutoAllow = 1,
    Deny = 2
}

public sealed record AutonomyDecisionResult(
    AutonomyPolicyAction Action,
    string ReasonCode,
    string? UserFacingMessage = null)
{
    public static AutonomyDecisionResult None { get; } = new(AutonomyPolicyAction.NoOverride, "NoOverride");
}

/// <summary>
/// Hook consumed by <see cref="Policy.PolicyEngine"/> to enforce path-scoped folder rules,
/// time-bounded authorization leases, and away-mode restrictions (never overriding KillSwitch or DestructiveOrAdmin).
/// </summary>
public interface ISafeAutonomyPolicyHook
{
    AutonomyDecisionResult EvaluateTool(
        string toolName,
        IAgentTool tool,
        JsonElement arguments,
        bool isAwayExecution);
}

public sealed record AuthorizationLease(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("scope_kind")] LeaseScopeKind ScopeKind,
    [property: JsonPropertyName("scope_target")] string ScopeTarget,
    [property: JsonPropertyName("scope_display_label")] string ScopeDisplayLabel,
    [property: JsonPropertyName("reason")] string Reason,
    [property: JsonPropertyName("granted_by")] string GrantedBy,
    [property: JsonPropertyName("created_utc")] DateTimeOffset CreatedUtc,
    [property: JsonPropertyName("expires_utc")] DateTimeOffset ExpiresUtc,
    [property: JsonPropertyName("revoked_utc")] DateTimeOffset? RevokedUtc = null,
    [property: JsonPropertyName("revoked_reason")] string? RevokedReason = null)
{
    public bool IsActiveAt(DateTimeOffset nowUtc) =>
        RevokedUtc is null && nowUtc >= CreatedUtc && nowUtc < ExpiresUtc;

    public bool IsExpiredAt(DateTimeOffset nowUtc) =>
        RevokedUtc is null && nowUtc >= ExpiresUtc;

    public TimeSpan RemainingAt(DateTimeOffset nowUtc) =>
        ExpiresUtc > nowUtc ? ExpiresUtc - nowUtc : TimeSpan.Zero;
}

public sealed record LeaseOperationResult(
    bool IsSuccess,
    AuthorizationLease? Lease,
    string Message);

public sealed record FolderAccessRule(
    [property: JsonPropertyName("folder_path")] string FolderPath,
    [property: JsonPropertyName("level")] FolderAccessLevel Level,
    [property: JsonPropertyName("updated_utc")] DateTimeOffset UpdatedUtc);

public sealed record FolderRuleView(
    string FolderPath,
    string DisplayName,
    FolderAccessLevel Level,
    bool ExistsOnDisk);

public sealed record AwayModeState(
    [property: JsonPropertyName("is_away")] bool IsAway = false,
    [property: JsonPropertyName("enabled_utc")] DateTimeOffset? EnabledUtc = null,
    [property: JsonPropertyName("disabled_utc")] DateTimeOffset? DisabledUtc = null)
{
    public static AwayModeState Default { get; } = new();
}

public sealed record AwayTaskItem(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("title")] string Title,
    [property: JsonPropertyName("instruction")] string Instruction,
    [property: JsonPropertyName("requested_tool_name")] string? RequestedToolName,
    [property: JsonPropertyName("target_path")] string? TargetPath,
    [property: JsonPropertyName("created_utc")] DateTimeOffset CreatedUtc,
    [property: JsonPropertyName("updated_utc")] DateTimeOffset UpdatedUtc,
    [property: JsonPropertyName("status")] AwayTaskStatus Status,
    [property: JsonPropertyName("result_summary")] string? ResultSummary = null,
    [property: JsonPropertyName("block_reason")] string? BlockReason = null,
    [property: JsonPropertyName("scheduled_for_utc")] DateTimeOffset? ScheduledForUtc = null);

public sealed record AwayTaskOperationResult(
    bool IsSuccess,
    AwayTaskItem? Task,
    string Message);

public sealed record AwayTaskExecutionOutcome(
    AwayTaskStatus Status,
    string Summary,
    string? BlockReason = null);

public sealed record AwayReturnSummary(
    int CompletedCount,
    int PendingConfirmationCount,
    int BlockedCount,
    int FailedCount,
    int PendingCount,
    string PlainTextSummary,
    IReadOnlyList<AwayTaskItem> Items);

public sealed record PendingConfigProposal(
    string Id,
    string ConversationId,
    ConversationalConfigActionKind ActionKind,
    string PreviewTitle,
    string PreviewDetails,
    string? TargetValue,
    int? DurationMinutes,
    DateTimeOffset CreatedUtc,
    DateTimeOffset ExpiresUtc);

public sealed record ConversationalConfigResult(
    bool Matched,
    bool RefusedForSecret = false,
    bool Applied = false,
    bool RequiresConfirmation = false,
    string? UserReply = null,
    string BadgeLabel = "Grail · Autonomia")
{
    public static ConversationalConfigResult NotMatched { get; } = new(false);
}

public sealed record DiagnosticsSnapshotInput(
    bool HasGeminiKey,
    bool HasGroqKey,
    bool HasOpenRouterKey,
    bool HasCustomKey,
    bool IsCustomLocalOllama,
    string ActiveProviderLabel,
    bool BackendConfigured,
    bool? BackendReachable,
    string BackendStatusNote,
    bool DashboardConfigured,
    string DashboardStatusNote,
    bool McpEnabled,
    int McpApprovedServers,
    int McpConnectedServers,
    int McpAllowlistCount,
    bool VoiceSupported,
    bool GeminiLiveReady,
    string VoiceStatusNote,
    int AuthorizedFoldersCount,
    int MissingAuthorizedFoldersCount,
    int WritableFoldersCount,
    int ActiveLeasesCount,
    bool KillSwitchActive,
    double? SystemDriveFreeGb,
    double? SystemDriveFreePercent,
    string? SystemDriveName,
    bool ObserverEnabled,
    bool PerceptionEnabled);

public sealed record CapabilityCheckItem(
    string Id,
    string Name,
    DiagnosticSeverity Severity,
    string StatusLabel,
    string PlainSummary,
    string? RepairStepKey,
    string? RepairButtonLabel,
    IReadOnlyList<string> RepairSteps);

public sealed record DiagnosticsReport(
    DateTimeOffset CapturedUtc,
    int OkCount,
    int WarningCount,
    int ErrorCount,
    IReadOnlyList<CapabilityCheckItem> Items,
    string OverallSummary);

public sealed record AutonomyAuditEntry(
    long Id,
    DateTimeOffset TimestampUtc,
    string Category,
    string Operation,
    string Outcome,
    string? TargetHash,
    string Summary);

/// <summary>
/// Metadata-only audit sink for safe autonomy actions (never persists file paths, prompts, or secrets).
/// </summary>
public interface IAutonomyAuditSink
{
    void RecordAutonomyAudit(
        string category,
        string operation,
        string outcome,
        string? targetHash,
        string summary);
}
