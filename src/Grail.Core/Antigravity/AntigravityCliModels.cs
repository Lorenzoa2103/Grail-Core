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
/// Explicit opt-in configuration for invoking the Antigravity CLI (agy) with strict executable and workspace allowlists.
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

public sealed record AntigravityCliResult(
    bool IsSuccess,
    AntigravityCliOutcome Outcome,
    int? ExitCode,
    string Output,
    bool WasTruncated,
    int OriginalOutputLength,
    long DurationMs,
    string WorkspaceName,
    string? ErrorMessage = null);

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

public sealed record AntigravityProgressUpdate(
    string Phase,
    string Message,
    string? OutputChunk = null,
    bool IsErrorChunk = false,
    string WorkspaceName = "",
    string Mode = "",
    int? ElapsedSeconds = null,
    int? TimeoutSeconds = null,
    bool IsRunning = false);
