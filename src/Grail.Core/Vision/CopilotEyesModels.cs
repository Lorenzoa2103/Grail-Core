using System.Text.Json.Serialization;
using Grail.Core.UiAutomation;

namespace Grail.Core.Vision;

public enum CopilotEyesState
{
    Off,
    PausedPrivacy,
    PausedSelfWindow,
    PausedIdle,
    BlockedByKillSwitch,
    Error,
    Ready
}

public enum SensitiveReasonKind
{
    None,
    PasswordField,
    MaskedControl,
    PaymentCardField,
    OtpOrSecretCodeField,
    SensitiveWindowTitle,
    SensitiveProcess
}

public sealed record CopilotEyesSettings(
    [property: JsonPropertyName("enabled")] bool Enabled = true,
    [property: JsonPropertyName("pauseWhenGrailForeground")] bool PauseWhenGrailForeground = true,
    [property: JsonPropertyName("maxPrimaryControls")] int MaxPrimaryControls = 20)
{
    public const int MinPrimaryControls = 5;
    public const int MaxPrimaryControlsLimit = 40;

    public static CopilotEyesSettings Default { get; } = new();

    public CopilotEyesSettings Normalize()
    {
        int maxControls = Math.Clamp(MaxPrimaryControls, MinPrimaryControls, MaxPrimaryControlsLimit);

        return new CopilotEyesSettings(
            Enabled: true, // Task 76: occhi pronti su richiesta con Grail aperto; nessuna scansione continua.
            PauseWhenGrailForeground: PauseWhenGrailForeground,
            MaxPrimaryControls: maxControls);
    }
}

public sealed record SensitiveScreenDetection(
    bool IsSensitive,
    SensitiveReasonKind Reason,
    string? SafeReasonLabel)
{
    public static SensitiveScreenDetection None { get; } = new(false, SensitiveReasonKind.None, null);
}

public sealed record RawFocusedControlProbe(
    string AutomationId,
    string Name,
    string ControlType,
    string ClassName,
    bool IsPassword,
    string? HelpText,
    string? ValuePreview);

public sealed record RawForegroundScreenSample(
    long WindowHandle,
    int ProcessId,
    string ProcessName,
    string RawTitle,
    string WindowClassName,
    bool IsMinimized,
    IReadOnlyList<UiControlNode> Controls,
    RawFocusedControlProbe? FocusedControl,
    long IdleTimeMs,
    string? VisibleTextOnDemand = null,
    string? ReadLimitation = null);

public sealed record CopilotControlSummary(
    string ControlType,
    string Name,
    string? AutomationId,
    bool IsEnabled,
    bool SupportsInvoke);

public sealed record CopilotScreenContext(
    DateTimeOffset CapturedUtc,
    long WindowHandle,
    string ProcessName,
    string RedactedTitle,
    IReadOnlyList<CopilotControlSummary> PrimaryControls,
    string ContextFingerprint,
    bool HasVisibleTextExcerpt = false,
    string? RedactedVisibleText = null,
    string? ReadLimitation = null);

public sealed record CopilotEyesSnapshot(
    CopilotEyesState State,
    bool IsReadyOnDemand,
    bool ShowBadge,
    string BadgeText,
    string StatusMessage,
    SensitiveReasonKind PrivacyReason,
    string? ActiveProcessName,
    string? RedactedWindowTitle,
    int PrimaryControlsCount,
    DateTimeOffset? LastSampleUtc,
    bool IsReading = false)
{
    public static string FormatBadgeText(CopilotEyesState state) => state switch
    {
        CopilotEyesState.Ready => "Occhi pronti su richiesta",
        CopilotEyesState.PausedPrivacy => "Pausa privacy",
        CopilotEyesState.PausedSelfWindow => "Occhi in pausa (Grail)",
        CopilotEyesState.PausedIdle => "Occhi in attesa",
        CopilotEyesState.BlockedByKillSwitch => "Occhi bloccati",
        _ => "Occhi pronti su richiesta"
    };

    public static bool ShouldShowBadge(CopilotEyesState state) =>
        state == CopilotEyesState.PausedPrivacy;
}

public sealed record CopilotOnDemandContextResult(
    bool IsSuccess,
    CopilotEyesState State,
    SensitiveReasonKind PrivacyReason,
    CopilotScreenContext? Context,
    string Message);

public sealed record CopilotEyesAuditEntry(
    long Id,
    DateTimeOffset TimestampUtc,
    string EventKind,
    string StateAfter,
    string? ProcessName,
    string? PrivacyReason,
    int ControlsCount,
    double CpuPercent,
    string ReasonCode);

public interface ICopilotScreenProbe
{
    RawForegroundScreenSample? ProbeForeground(
        int maxControls,
        bool includeVisibleText,
        long? fallbackWindowHandle = null,
        CancellationToken cancellationToken = default);
}

public interface ICopilotEyesAuditSink
{
    void AppendCopilotEyesAuditEntry(
        string eventKind,
        string stateAfter,
        string? processName,
        string? privacyReason,
        int controlsCount,
        double cpuPercent,
        string reasonCode);
}

