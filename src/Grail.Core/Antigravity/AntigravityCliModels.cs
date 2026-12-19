namespace Grail.Core.Antigravity;

public enum AntigravityTaskMode
{
    Ask,
    Code
}

public enum AntigravityCliOutcome
{
    Succeeded,
    BlockedDisabled,
    BlockedKillSwitch,
    BlockedExecutableNotAllowed,
    BlockedWorkspaceNotAllowed,
    BlockedInvalidArguments,
    BlockedConfirmationDenied,
    BlockedNoConfirmationHandler,
    TimedOut,
    CancelledByKillSwitch,
    CancelledByUser,
    FailedProcessError,
    FailedStart
}

/// <summary>
/// Explicit opt-in configuration for the Antigravity bridge (Task 70): agy executable and
/// workspace allowlists. ChatDefaultWorkspace is the bridge default workspace (name kept
/// for config-file compatibility; the Grail chat no longer invokes AGY).
/// Stored outside the repository in %LOCALAPPDATA%\Grail\antigravity_cli_config.json.
/// </summary>
public sealed record AntigravityCliSettings(
    bool Enabled = false,
    string ExecutablePath = "",
    IReadOnlyList<string>? AllowedWorkspaces = null,
    int DefaultTimeoutSeconds = AntigravityCliDefaults.DefaultTimeoutSeconds,
    int MaxOutputChars = AntigravityCliDefaults.DefaultMaxOutputChars,
    string? ChatDefaultWorkspace = null)
{
    public IReadOnlyList<string> EffectiveAllowedWorkspaces => AllowedWorkspaces ?? [];
}

public static class AntigravityCliDefaults
{
    public const int MinTimeoutSeconds = 5;
    public const int DefaultTimeoutSeconds = 120;
    public const int MaxTimeoutSeconds = 600;

    public const int MinOutputChars = 256;
    public const int DefaultMaxOutputChars = 4000;
    public const int MaxOutputChars = 16000;

    public const int MaxPromptLength = 4000;
    public const int MaxSubdirectoryLength = 260;
    public const int MaxCaptureBytes = 65536;
}

public sealed record AntigravityCliRequest(
    string Prompt,
    string WorkspacePath,
    string? WorkingSubdirectory = null,
    AntigravityTaskMode Mode = AntigravityTaskMode.Code,
    int? TimeoutSeconds = null,
    string TriggerSource = "ui");

public sealed record AntigravityCliAuditEntry(
    long Id,
    DateTimeOffset TimestampUtc,
    string TriggerSource,
    string Mode,
    string WorkspaceName,
    string ExecutableName,
    string Outcome,
    int? ExitCode,
    long DurationMs,
    bool WasTruncated,
    int OutputLength,
    string Summary);
