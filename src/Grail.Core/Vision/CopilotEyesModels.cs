using System.Text.Json.Serialization;
using Grail.Core.UiAutomation;

namespace Grail.Core.Vision;

public enum CopilotEyesState
{
    Off,
    Watching,
    PausedPrivacy,
    PausedSelfWindow,
    PausedIdle,
    PausedCpuCap,
    BlockedByKillSwitch,
    Error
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
    [property: JsonPropertyName("activeIntervalMs")] int ActiveIntervalMs = 2000,
    [property: JsonPropertyName("idleIntervalMs")] int IdleIntervalMs = 8000,
    [property: JsonPropertyName("idleAfterSeconds")] int IdleAfterSeconds = 12,
    [property: JsonPropertyName("cpuCapPercent")] double CpuCapPercent = 3.0,
    [property: JsonPropertyName("pauseWhenGrailForeground")] bool PauseWhenGrailForeground = true,
    [property: JsonPropertyName("saveScreenshotsToDisk")] bool SaveScreenshotsToDisk = false,
    [property: JsonPropertyName("maxPrimaryControls")] int MaxPrimaryControls = 20,
    [property: JsonPropertyName("includeContextInAgentLoop")] bool IncludeContextInAgentLoop = true)
{
    public const int MinActiveIntervalMs = 1000;
    public const int MaxActiveIntervalMs = 15000;
    public const int MinIdleIntervalMs = 3000;
    public const int MaxIdleIntervalMs = 60000;
    public const int MinIdleAfterSeconds = 5;
    public const int MaxIdleAfterSeconds = 120;
    public const double MinCpuCapPercent = 0.5;
    public const double MaxCpuCapPercent = 10.0;
    public const int MinPrimaryControls = 5;
    public const int MaxPrimaryControlsLimit = 40;

    public static CopilotEyesSettings Default { get; } = new();

    public CopilotEyesSettings Normalize()
    {
        int activeMs = Math.Clamp(ActiveIntervalMs, MinActiveIntervalMs, MaxActiveIntervalMs);
        int idleMs = Math.Clamp(Math.Max(IdleIntervalMs, activeMs), MinIdleIntervalMs, MaxIdleIntervalMs);
        int idleAfter = Math.Clamp(IdleAfterSeconds, MinIdleAfterSeconds, MaxIdleAfterSeconds);
        double cpuCap = double.IsFinite(CpuCapPercent)
            ? Math.Round(Math.Clamp(CpuCapPercent, MinCpuCapPercent, MaxCpuCapPercent), 1)
            : Default.CpuCapPercent;
        int maxControls = Math.Clamp(MaxPrimaryControls, MinPrimaryControls, MaxPrimaryControlsLimit);

        return new CopilotEyesSettings(
            Enabled: true, // Task 61: occhi sempre attivi con Grail aperto; per fermarli chiudi Grail.
            ActiveIntervalMs: activeMs,
            IdleIntervalMs: idleMs,
            IdleAfterSeconds: idleAfter,
            CpuCapPercent: cpuCap,
            PauseWhenGrailForeground: PauseWhenGrailForeground,
            SaveScreenshotsToDisk: false, // Privacy guarantee: never save screenshots silently to disk.
            MaxPrimaryControls: maxControls,
            IncludeContextInAgentLoop: true);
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
    string? VisibleTextOnDemand = null);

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
    string? RedactedVisibleText = null);

public sealed record CopilotEyesSnapshot(
    CopilotEyesState State,
    bool IsMonitoringEnabled,
    bool ShowAlwaysVisibleBadge,
    string BadgeText,
    string StatusMessage,
    SensitiveReasonKind PrivacyReason,
    string? ActiveProcessName,
    string? RedactedWindowTitle,
    int PrimaryControlsCount,
    DateTimeOffset? LastSampleUtc,
    int CurrentIntervalMs,
    double EstimatedCpuPercent,
    bool SaveScreenshotsToDisk = false)
{
    public static string FormatBadgeText(CopilotEyesState state) => state switch
    {
        CopilotEyesState.Watching => "Sta guardando lo schermo",
        CopilotEyesState.PausedPrivacy => "Pausa privacy",
        CopilotEyesState.PausedSelfWindow => "Occhi in pausa (Grail)",
        CopilotEyesState.PausedIdle => "Occhi in attesa",
        CopilotEyesState.PausedCpuCap => "Occhi in pausa (CPU)",
        CopilotEyesState.BlockedByKillSwitch => "Occhi bloccati",
        _ => "Occhi attivi"
    };

    public static bool ShouldShowBadge(CopilotEyesState state) => state is
        CopilotEyesState.Watching or
        CopilotEyesState.PausedPrivacy or
        CopilotEyesState.PausedSelfWindow or
        CopilotEyesState.PausedIdle or
        CopilotEyesState.PausedCpuCap;
}

public sealed record CopilotOnDemandContextResult(
    bool IsSuccess,
    CopilotEyesState State,
    SensitiveReasonKind PrivacyReason,
    CopilotScreenContext? Context,
    bool UsedVision,
    string? VisionAnalysis,
    bool SavedToDisk,
    string Message);

public sealed record CopilotEyesAuditEntry(
    long Id,
    DateTimeOffset TimestampUtc,
    string EventKind,
    string StateAfter,
    string? ProcessName,
    string? PrivacyReason,
    int ControlsCount,
    bool SentScreenshotToVision,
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
        bool sentScreenshotToVision,
        double cpuPercent,
        string reasonCode);
}

