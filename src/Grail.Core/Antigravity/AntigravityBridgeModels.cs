namespace Grail.Core.Antigravity;

/// <summary>
/// Task 70 — Ponte Grail verso Antigravity CLI (agy) per Muse coordinatore da remoto.
/// La chat Grail non richiama più AGY: il ponte è raggiungibile solo dai comandi remoti
/// tipizzati (AgentLink / Tailscale diretto) e dalla scheda stato in app.
/// </summary>
public enum AntigravityBridgeState
{
    Idle,
    Running,
    Completed,
    Failed,
    Stopped,
    TimedOut
}

public enum AntigravityAuthState
{
    /// <summary>Mai verificata in questa sessione Grail: si scopre al primo prompt.</summary>
    Unknown,
    Authenticated,
    NotAuthenticated,
    QuotaExhausted
}

public enum AntigravityBridgeErrorKind
{
    None,
    Disabled,
    NotInstalled,
    NotAuthenticated,
    QuotaExhausted,
    WorkspaceNotAllowed,
    InvalidArguments,
    SessionBusy,
    SessionNotResponding,
    KillSwitch,
    TimedOut,
    Stopped,
    ProcessFailed,
    StartFailed
}

public sealed record AntigravityBridgeEvent(
    long Seq,
    DateTimeOffset TimestampUtc,
    string Type,
    string? ConversationId,
    string Text,
    bool IsError);

public sealed record AntigravityBridgeStatus(
    bool Enabled,
    bool Installed,
    string ExecutableName,
    AntigravityAuthState AuthState,
    string AuthMessage,
    AntigravityBridgeState State,
    bool IsRunning,
    string? ConversationId,
    string? WorkspaceName,
    DateTimeOffset? StartedUtc,
    DateTimeOffset? FinishedUtc,
    int? ExitCode,
    AntigravityBridgeErrorKind LastErrorKind,
    string? LastError,
    long LastEventSeq,
    IReadOnlyList<string> AllowedWorkspaceNames,
    int DefaultTimeoutSeconds);

public sealed record AntigravityBridgePromptRequest(
    string Prompt,
    string? WorkspacePath = null,
    string? WorkingSubdirectory = null,
    AntigravityTaskMode Mode = AntigravityTaskMode.Code,
    int? TimeoutSeconds = null,
    string? ConversationId = null,
    bool ContinueLatest = false,
    string TriggerSource = "muse");

public sealed record AntigravityBridgeStartResult(
    bool IsSuccess,
    AntigravityBridgeErrorKind ErrorKind,
    string Message,
    AntigravityBridgeStatus Status);

public sealed record AntigravityBridgeEventsPage(
    IReadOnlyList<AntigravityBridgeEvent> Events,
    long NextSeq,
    bool HasMore,
    AntigravityBridgeStatus Status);
