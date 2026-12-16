namespace GeminiForWindows.Core.UiAutomation;

public enum UiAutomationOutcome
{
    Succeeded,
    BlockedKillSwitch,
    BlockedConfirmationDenied,
    BlockedNoConfirmationHandler,
    BlockedInvalidSelector,
    BlockedAmbiguousControl,
    BlockedControlNotFound,
    BlockedWindowNotFound,
    BlockedSelfWindow,
    BlockedPasswordControl,
    BlockedFallbackNotAcknowledged,
    BlockedInvalidParameters,
    FailedBackendError
}

public enum UiFallbackActionKind
{
    ClickAt,
    TypeText
}

public sealed record UiBoundingBox(int Left, int Top, int Width, int Height);

public sealed record UiWindowInfo(
    long WindowHandle,
    int ProcessId,
    string ProcessName,
    string Title,
    string ClassName,
    bool IsVisible,
    bool IsMinimized,
    UiBoundingBox Bounds);

public sealed record UiControlNode(
    string AutomationId,
    string Name,
    string ControlType,
    string ClassName,
    bool IsEnabled,
    bool IsOffscreen,
    bool IsPassword,
    IReadOnlyList<string> SupportedPatterns,
    string? ValuePreview,
    int Depth,
    int IndexInParent);

/// <summary>
/// Stable control selector: requires either AutomationId, or both ControlType and Name.
/// Blind coordinates are never accepted by standard UI Automation interactions.
/// </summary>
public sealed record UiControlSelector(
    string? AutomationId = null,
    string? Name = null,
    string? ControlType = null,
    string? ClassName = null,
    int? MatchIndex = null)
{
    public const int MaxAutomationIdLength = 128;
    public const int MaxNameLength = 160;
    public const int MaxControlTypeLength = 64;
    public const int MaxClassNameLength = 128;

    public bool TryValidateStable(out string selectorKind, out string? error)
    {
        selectorKind = "invalid";
        error = null;

        string? automationId = AutomationId?.Trim();
        string? name = Name?.Trim();
        string? controlType = ControlType?.Trim();
        string? className = ClassName?.Trim();

        if (automationId is { Length: > MaxAutomationIdLength })
        {
            error = $"automation_id supera la lunghezza massima ({MaxAutomationIdLength}).";
            return false;
        }

        if (name is { Length: > MaxNameLength })
        {
            error = $"name supera la lunghezza massima ({MaxNameLength}).";
            return false;
        }

        if (controlType is { Length: > MaxControlTypeLength })
        {
            error = $"control_type supera la lunghezza massima ({MaxControlTypeLength}).";
            return false;
        }

        if (className is { Length: > MaxClassNameLength })
        {
            error = $"class_name supera la lunghezza massima ({MaxClassNameLength}).";
            return false;
        }

        if (MatchIndex is < 0 or > 100)
        {
            error = "match_index deve essere compreso tra 0 e 100.";
            return false;
        }

        if (!string.IsNullOrEmpty(automationId))
        {
            selectorKind = "automation_id";
            return true;
        }

        if (!string.IsNullOrEmpty(controlType) && !string.IsNullOrEmpty(name))
        {
            selectorKind = "type_and_name";
            return true;
        }

        error = "Selettore non stabile: specifica 'automation_id' oppure sia 'control_type' sia 'name'.";
        return false;
    }

    public UiControlSelector Normalize() =>
        new(
            AutomationId: string.IsNullOrWhiteSpace(AutomationId) ? null : AutomationId.Trim(),
            Name: string.IsNullOrWhiteSpace(Name) ? null : Name.Trim(),
            ControlType: string.IsNullOrWhiteSpace(ControlType) ? null : ControlType.Trim(),
            ClassName: string.IsNullOrWhiteSpace(ClassName) ? null : ClassName.Trim(),
            MatchIndex: MatchIndex);
}

public sealed record UiListWindowsResult(
    bool IsSuccess,
    UiAutomationOutcome Outcome,
    IReadOnlyList<UiWindowInfo> Windows,
    bool WasTruncated,
    string Message);

public sealed record UiControlTreeResult(
    bool IsSuccess,
    UiAutomationOutcome Outcome,
    UiWindowInfo? Window,
    IReadOnlyList<UiControlNode> Controls,
    bool WasTruncated,
    string Message);

public sealed record UiActionResult(
    bool IsSuccess,
    UiAutomationOutcome Outcome,
    string Operation,
    string? TargetProcessName,
    string? ControlType,
    string SelectorKind,
    bool IsFallback,
    string Message);

public sealed record UiScreenshotFallbackResult(
    bool IsSuccess,
    UiAutomationOutcome Outcome,
    string? CaptureId,
    string? FileName,
    int Width,
    int Height,
    long SizeBytes,
    string? Sha256Prefix,
    string Message);

public sealed record UiFallbackActionRequest(
    long WindowHandle,
    UiFallbackActionKind Action,
    int? X,
    int? Y,
    string? Text,
    string Reason,
    bool ConfirmFallback);

public sealed record UiAutomationAuditEntry(
    long Id,
    DateTimeOffset TimestampUtc,
    string Operation,
    string TriggerSource,
    string RiskLevel,
    string? TargetProcessName,
    string? ControlType,
    string SelectorKind,
    bool IsFallback,
    string Outcome,
    bool WasTruncated,
    int OutputLength,
    string Summary);

public sealed record UiBackendTreeSnapshot(
    UiWindowInfo? Window,
    IReadOnlyList<UiControlNode> Controls,
    bool WasTruncated);

public sealed record UiBackendActionResult(
    bool IsSuccess,
    UiAutomationOutcome Outcome,
    string? ControlType,
    string Message);

public sealed record UiBackendScreenshotData(
    bool IsSuccess,
    UiAutomationOutcome Outcome,
    byte[]? PngBytes,
    int Width,
    int Height,
    string? TargetProcessName,
    string Message);

/// <summary>
/// Platform abstraction for Windows UI Automation and explicit Computer Use fallback.
/// Implemented in GeminiForWindows.Tools using native Windows UI Automation / Win32 APIs (zero NuGet).
/// </summary>
public interface IUiAutomationBackend
{
    IReadOnlyList<UiWindowInfo> ListWindows(string? titleFilter, string? processFilter, int maxWindows);

    UiWindowInfo? GetWindowInfo(long windowHandle);

    UiBackendTreeSnapshot InspectWindowTree(long windowHandle, int maxDepth, int maxNodes);

    UiBackendActionResult ClickControl(long windowHandle, UiControlSelector selector);

    UiBackendActionResult SetControlText(long windowHandle, UiControlSelector selector, string text);

    UiBackendScreenshotData CaptureScreenshot(long? windowHandle, int maxWidth, int maxHeight);

    UiBackendActionResult ExecuteFallbackAction(
        long windowHandle,
        UiFallbackActionKind action,
        int? x,
        int? y,
        string? text);
}

