using System.Security.Cryptography;
using System.Text.Json;
using GeminiForWindows.Core.Policy;
using GeminiForWindows.Core.Security;
using GeminiForWindows.Core.Storage;
using GeminiForWindows.Core.Tools;

namespace GeminiForWindows.Core.UiAutomation;

/// <summary>
/// Coordinates read-only UI Automation inspection, policy-gated control interactions (stable selectors only),
/// and explicit last-resort Computer Use fallback (screenshot / coordinate action) with mandatory confirmation,
/// kill switch enforcement, output redaction/truncation, self-window protection, and metadata-only audit.
/// </summary>
public sealed class UiAutomationService
{
    public const string ToolListWindows = "ui_list_windows";
    public const string ToolGetWindowControls = "ui_get_window_controls";
    public const string ToolClickControl = "ui_click_control";
    public const string ToolSetControlText = "ui_set_control_text";
    public const string ToolCaptureScreenshotFallback = "ui_capture_screenshot_fallback";
    public const string ToolComputerUseFallback = "ui_computer_use_fallback";

    public const int DefaultMaxWindows = 25;
    public const int MaxWindowsLimit = 50;
    public const int DefaultMaxDepth = 3;
    public const int MaxDepthLimit = 6;
    public const int DefaultMaxNodes = 60;
    public const int MaxNodesLimit = 150;
    public const int MaxTextInputChars = 2000;
    public const int MaxReasonChars = 300;
    public const int MaxTitleChars = 160;
    public const int MaxControlNameChars = 120;
    public const int MaxValuePreviewChars = 200;
    public const int DefaultScreenshotMaxWidth = 1280;
    public const int DefaultScreenshotMaxHeight = 720;
    public const int MaxScreenshotWidth = 1920;
    public const int MaxScreenshotHeight = 1080;
    public const string PasswordPlaceholder = "[PASSWORD_REDACTED]";

    private readonly IUiAutomationBackend _backend;
    private readonly PolicyEngine _policyEngine;
    private readonly SqliteChatStore _store;
    private readonly SharedKillSwitchState? _sharedKillSwitch;
    private readonly Func<string?>? _activeApiKeyProvider;
    private readonly string _screenshotsDirectory;
    private readonly int _currentProcessId;
    private readonly SemaphoreSlim _mutationGate = new(1, 1);

    public UiAutomationService(
        IUiAutomationBackend backend,
        PolicyEngine policyEngine,
        SqliteChatStore store,
        SharedKillSwitchState? sharedKillSwitch = null,
        Func<string?>? activeApiKeyProvider = null,
        string? screenshotsDirectory = null,
        int? currentProcessId = null)
    {
        _backend = backend ?? throw new ArgumentNullException(nameof(backend));
        _policyEngine = policyEngine ?? throw new ArgumentNullException(nameof(policyEngine));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _sharedKillSwitch = sharedKillSwitch;
        _activeApiKeyProvider = activeApiKeyProvider;
        _screenshotsDirectory = string.IsNullOrWhiteSpace(screenshotsDirectory)
            ? GetDefaultScreenshotsDirectory()
            : screenshotsDirectory;
        _currentProcessId = currentProcessId ?? Environment.ProcessId;
    }

    public string ScreenshotsDirectory => _screenshotsDirectory;

    public UiListWindowsResult ListWindows(
        string? titleFilter = null,
        string? processFilter = null,
        int maxWindows = DefaultMaxWindows,
        string triggerSource = "ui")
    {
        if (IsKillSwitchEngaged())
        {
            RecordAudit("ListWindows", triggerSource, ToolRiskLevel.ReadOnly, null, null, "none", false,
                UiAutomationOutcome.BlockedKillSwitch, false, 0);
            return new UiListWindowsResult(false, UiAutomationOutcome.BlockedKillSwitch, [], false,
                "Operazione UI Automation bloccata dal kill switch globale.");
        }

        int clampedMax = Math.Clamp(maxWindows, 1, MaxWindowsLimit);
        try
        {
            IReadOnlyList<UiWindowInfo> raw = _backend.ListWindows(
                string.IsNullOrWhiteSpace(titleFilter) ? null : titleFilter.Trim(),
                string.IsNullOrWhiteSpace(processFilter) ? null : processFilter.Trim(),
                clampedMax + 1);

            bool wasTruncated = raw.Count > clampedMax;
            string? activeKey = _activeApiKeyProvider?.Invoke();
            var sanitized = new List<UiWindowInfo>(Math.Min(raw.Count, clampedMax));

            foreach (UiWindowInfo win in raw.Take(clampedMax))
            {
                SanitizedToolOutput title = ToolOutputSanitizer.Sanitize(win.Title, activeKey, MaxTitleChars);
                SanitizedToolOutput className = ToolOutputSanitizer.Sanitize(win.ClassName, activeKey, 80);
                if (title.WasTruncated || className.WasTruncated)
                {
                    wasTruncated = true;
                }

                sanitized.Add(win with
                {
                    Title = title.Text,
                    ClassName = className.Text,
                    ProcessName = SanitizeProcessName(win.ProcessName)
                });
            }

            RecordAudit("ListWindows", triggerSource, ToolRiskLevel.ReadOnly, null, null, "none", false,
                UiAutomationOutcome.Succeeded, wasTruncated, sanitized.Count);
            return new UiListWindowsResult(true, UiAutomationOutcome.Succeeded, sanitized, wasTruncated,
                $"Trovate {sanitized.Count} finestre aperte.");
        }
        catch (Exception ex)
        {
            RecordAudit("ListWindows", triggerSource, ToolRiskLevel.ReadOnly, null, null, "none", false,
                UiAutomationOutcome.FailedBackendError, false, 0);
            return new UiListWindowsResult(false, UiAutomationOutcome.FailedBackendError, [], false,
                $"Impossibile elencare le finestre ({ex.GetType().Name}).");
        }
    }

    public UiControlTreeResult GetWindowControls(
        long windowHandle,
        int maxDepth = DefaultMaxDepth,
        int maxNodes = DefaultMaxNodes,
        string triggerSource = "ui")
    {
        if (IsKillSwitchEngaged())
        {
            RecordAudit("GetWindowControls", triggerSource, ToolRiskLevel.ReadOnly, null, null, "none", false,
                UiAutomationOutcome.BlockedKillSwitch, false, 0);
            return new UiControlTreeResult(false, UiAutomationOutcome.BlockedKillSwitch, null, [], false,
                "Operazione UI Automation bloccata dal kill switch globale.");
        }

        if (windowHandle <= 0)
        {
            RecordAudit("GetWindowControls", triggerSource, ToolRiskLevel.ReadOnly, null, null, "none", false,
                UiAutomationOutcome.BlockedInvalidParameters, false, 0);
            return new UiControlTreeResult(false, UiAutomationOutcome.BlockedInvalidParameters, null, [], false,
                "window_handle deve essere un intero positivo.");
        }

        int clampedDepth = Math.Clamp(maxDepth, 1, MaxDepthLimit);
        int clampedNodes = Math.Clamp(maxNodes, 1, MaxNodesLimit);

        try
        {
            UiBackendTreeSnapshot snapshot = _backend.InspectWindowTree(windowHandle, clampedDepth, clampedNodes);
            if (snapshot.Window is null)
            {
                RecordAudit("GetWindowControls", triggerSource, ToolRiskLevel.ReadOnly, null, null, "none", false,
                    UiAutomationOutcome.BlockedWindowNotFound, false, 0);
                return new UiControlTreeResult(false, UiAutomationOutcome.BlockedWindowNotFound, null, [], false,
                    "Finestra non trovata o non più disponibile.");
            }

            string? activeKey = _activeApiKeyProvider?.Invoke();
            bool wasTruncated = snapshot.WasTruncated;
            string safeProcessName = SanitizeProcessName(snapshot.Window.ProcessName);
            SanitizedToolOutput safeWinTitle = ToolOutputSanitizer.Sanitize(snapshot.Window.Title, activeKey, MaxTitleChars);
            if (safeWinTitle.WasTruncated)
            {
                wasTruncated = true;
            }

            UiWindowInfo safeWindow = snapshot.Window with
            {
                ProcessName = safeProcessName,
                Title = safeWinTitle.Text
            };

            var safeControls = new List<UiControlNode>(Math.Min(snapshot.Controls.Count, clampedNodes));
            if (snapshot.Controls.Count > clampedNodes)
            {
                wasTruncated = true;
            }

            foreach (UiControlNode node in snapshot.Controls.Take(clampedNodes))
            {
                SanitizedToolOutput safeName = ToolOutputSanitizer.Sanitize(node.Name, activeKey, MaxControlNameChars);
                SanitizedToolOutput safeAutomationId = ToolOutputSanitizer.Sanitize(node.AutomationId, activeKey, UiControlSelector.MaxAutomationIdLength);
                string? safeValue;
                if (node.IsPassword)
                {
                    safeValue = PasswordPlaceholder;
                }
                else if (string.IsNullOrEmpty(node.ValuePreview))
                {
                    safeValue = null;
                }
                else
                {
                    SanitizedToolOutput val = ToolOutputSanitizer.Sanitize(node.ValuePreview, activeKey, MaxValuePreviewChars);
                    safeValue = val.Text;
                    if (val.WasTruncated)
                    {
                        wasTruncated = true;
                    }
                }

                if (safeName.WasTruncated || safeAutomationId.WasTruncated)
                {
                    wasTruncated = true;
                }

                safeControls.Add(node with
                {
                    AutomationId = safeAutomationId.Text,
                    Name = safeName.Text,
                    ValuePreview = safeValue
                });
            }

            RecordAudit("GetWindowControls", triggerSource, ToolRiskLevel.ReadOnly, safeProcessName, null, "none", false,
                UiAutomationOutcome.Succeeded, wasTruncated, safeControls.Count);
            return new UiControlTreeResult(true, UiAutomationOutcome.Succeeded, safeWindow, safeControls, wasTruncated,
                $"Letti {safeControls.Count} controlli per '{safeProcessName}'.");
        }
        catch (Exception ex)
        {
            RecordAudit("GetWindowControls", triggerSource, ToolRiskLevel.ReadOnly, null, null, "none", false,
                UiAutomationOutcome.FailedBackendError, false, 0);
            return new UiControlTreeResult(false, UiAutomationOutcome.FailedBackendError, null, [], false,
                $"Errore lettura albero controlli ({ex.GetType().Name}).");
        }
    }

    public Task<UiActionResult> ClickControlAsync(
        long windowHandle,
        UiControlSelector selector,
        string triggerSource = "ui",
        CancellationToken cancellationToken = default) =>
        ClickControlCoreAsync(windowHandle, selector, triggerSource, requireConfirmation: true, cancellationToken);

    public Task<UiActionResult> ClickControlAfterPolicyApprovalAsync(
        long windowHandle,
        UiControlSelector selector,
        string triggerSource = "agent_tool",
        CancellationToken cancellationToken = default) =>
        ClickControlCoreAsync(windowHandle, selector, triggerSource, requireConfirmation: false, cancellationToken);

    private async Task<UiActionResult> ClickControlCoreAsync(
        long windowHandle,
        UiControlSelector selector,
        string triggerSource,
        bool requireConfirmation,
        CancellationToken cancellationToken)
    {
        if (IsKillSwitchEngaged())
        {
            return RecordAction("ClickControl", triggerSource, ToolRiskLevel.ReversibleWrite, null, null, "none", false,
                UiAutomationOutcome.BlockedKillSwitch, "Operazione UI Automation bloccata dal kill switch globale.");
        }

        if (windowHandle <= 0)
        {
            return RecordAction("ClickControl", triggerSource, ToolRiskLevel.ReversibleWrite, null, null, "invalid", false,
                UiAutomationOutcome.BlockedInvalidParameters, "window_handle deve essere un intero positivo.");
        }

        if (selector is null)
        {
            return RecordAction("ClickControl", triggerSource, ToolRiskLevel.ReversibleWrite, null, null, "invalid", false,
                UiAutomationOutcome.BlockedInvalidSelector, "Selettore controllo non valido.");
        }

        if (!selector.TryValidateStable(out string selectorKind, out string? selectorError))
        {
            return RecordAction("ClickControl", triggerSource, ToolRiskLevel.ReversibleWrite, null, null, "invalid", false,
                UiAutomationOutcome.BlockedInvalidSelector, selectorError ?? "Selettore controllo non valido.");
        }

        UiControlSelector normalized = selector.Normalize();
        UiWindowInfo? targetWindow = SafeGetWindowInfo(windowHandle);
        if (targetWindow is null)
        {
            return RecordAction("ClickControl", triggerSource, ToolRiskLevel.ReversibleWrite, null, normalized.ControlType, selectorKind, false,
                UiAutomationOutcome.BlockedWindowNotFound, "Finestra di destinazione non trovata.");
        }

        string safeProcessName = SanitizeProcessName(targetWindow.ProcessName);
        if (targetWindow.ProcessId == _currentProcessId)
        {
            return RecordAction("ClickControl", triggerSource, ToolRiskLevel.ReversibleWrite, safeProcessName, normalized.ControlType, selectorKind, false,
                UiAutomationOutcome.BlockedSelfWindow, "Interazione bloccata sulla finestra dell'agente stesso (protezione anti-auto-approvazione).");
        }

        await _mutationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (requireConfirmation)
            {
                UiActionResult? denied = await ConfirmMutationAsync(
                    ToolClickControl,
                    $"Click UI Automation su controllo stabile ({selectorKind}) nella finestra '{safeProcessName}'.",
                    ToolRiskLevel.ReversibleWrite,
                    new
                    {
                        window_handle = windowHandle,
                        process = safeProcessName,
                        automation_id = normalized.AutomationId,
                        control_type = normalized.ControlType,
                        name = normalized.Name,
                        match_index = normalized.MatchIndex
                    },
                    "ClickControl",
                    triggerSource,
                    safeProcessName,
                    normalized.ControlType,
                    selectorKind,
                    isFallback: false,
                    cancellationToken).ConfigureAwait(false);
                if (denied is not null)
                {
                    return denied;
                }
            }

            if (IsKillSwitchEngaged())
            {
                return RecordAction("ClickControl", triggerSource, ToolRiskLevel.ReversibleWrite, safeProcessName, normalized.ControlType, selectorKind, false,
                    UiAutomationOutcome.BlockedKillSwitch, "Operazione UI Automation bloccata dal kill switch globale.");
            }

            try
            {
                UiBackendActionResult backendResult = _backend.ClickControl(windowHandle, normalized);
                string? controlType = backendResult.ControlType ?? normalized.ControlType;
                return RecordAction("ClickControl", triggerSource, ToolRiskLevel.ReversibleWrite, safeProcessName, controlType, selectorKind, false,
                    backendResult.Outcome, backendResult.Message, backendResult.IsSuccess);
            }
            catch (Exception ex)
            {
                return RecordAction("ClickControl", triggerSource, ToolRiskLevel.ReversibleWrite, safeProcessName, normalized.ControlType, selectorKind, false,
                    UiAutomationOutcome.FailedBackendError, $"Errore durante click UI Automation ({ex.GetType().Name}).");
            }
        }
        finally
        {
            _mutationGate.Release();
        }
    }

    public Task<UiActionResult> SetControlTextAsync(
        long windowHandle,
        UiControlSelector selector,
        string text,
        string triggerSource = "ui",
        CancellationToken cancellationToken = default) =>
        SetControlTextCoreAsync(windowHandle, selector, text, triggerSource, requireConfirmation: true, cancellationToken);

    public Task<UiActionResult> SetControlTextAfterPolicyApprovalAsync(
        long windowHandle,
        UiControlSelector selector,
        string text,
        string triggerSource = "agent_tool",
        CancellationToken cancellationToken = default) =>
        SetControlTextCoreAsync(windowHandle, selector, text, triggerSource, requireConfirmation: false, cancellationToken);

    private async Task<UiActionResult> SetControlTextCoreAsync(
        long windowHandle,
        UiControlSelector selector,
        string text,
        string triggerSource,
        bool requireConfirmation,
        CancellationToken cancellationToken)
    {
        if (IsKillSwitchEngaged())
        {
            return RecordAction("SetControlText", triggerSource, ToolRiskLevel.ReversibleWrite, null, null, "none", false,
                UiAutomationOutcome.BlockedKillSwitch, "Operazione UI Automation bloccata dal kill switch globale.");
        }

        if (windowHandle <= 0 || text is null || text.Length > MaxTextInputChars)
        {
            return RecordAction("SetControlText", triggerSource, ToolRiskLevel.ReversibleWrite, null, null, "invalid", false,
                UiAutomationOutcome.BlockedInvalidParameters, $"Parametri non validi (window_handle > 0 e testo <= {MaxTextInputChars} caratteri).");
        }

        if (selector is null)
        {
            return RecordAction("SetControlText", triggerSource, ToolRiskLevel.ReversibleWrite, null, null, "invalid", false,
                UiAutomationOutcome.BlockedInvalidSelector, "Selettore controllo non valido.");
        }

        if (!selector.TryValidateStable(out string selectorKind, out string? selectorError))
        {
            return RecordAction("SetControlText", triggerSource, ToolRiskLevel.ReversibleWrite, null, null, "invalid", false,
                UiAutomationOutcome.BlockedInvalidSelector, selectorError ?? "Selettore controllo non valido.");
        }

        UiControlSelector normalized = selector.Normalize();
        UiWindowInfo? targetWindow = SafeGetWindowInfo(windowHandle);
        if (targetWindow is null)
        {
            return RecordAction("SetControlText", triggerSource, ToolRiskLevel.ReversibleWrite, null, normalized.ControlType, selectorKind, false,
                UiAutomationOutcome.BlockedWindowNotFound, "Finestra di destinazione non trovata.");
        }

        string safeProcessName = SanitizeProcessName(targetWindow.ProcessName);
        if (targetWindow.ProcessId == _currentProcessId)
        {
            return RecordAction("SetControlText", triggerSource, ToolRiskLevel.ReversibleWrite, safeProcessName, normalized.ControlType, selectorKind, false,
                UiAutomationOutcome.BlockedSelfWindow, "Interazione bloccata sulla finestra dell'agente stesso (protezione anti-auto-approvazione).");
        }

        await _mutationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (requireConfirmation)
            {
                string? activeKey = _activeApiKeyProvider?.Invoke();
                string safeTextPreview = ToolOutputSanitizer.Sanitize(text, activeKey, 120).Text;
                UiActionResult? denied = await ConfirmMutationAsync(
                    ToolSetControlText,
                    $"Inserimento testo UI Automation ({text.Length} caratteri) su controllo stabile ({selectorKind}) in '{safeProcessName}'.",
                    ToolRiskLevel.ReversibleWrite,
                    new
                    {
                        window_handle = windowHandle,
                        process = safeProcessName,
                        automation_id = normalized.AutomationId,
                        control_type = normalized.ControlType,
                        name = normalized.Name,
                        text_length = text.Length,
                        text_preview = safeTextPreview
                    },
                    "SetControlText",
                    triggerSource,
                    safeProcessName,
                    normalized.ControlType,
                    selectorKind,
                    isFallback: false,
                    cancellationToken).ConfigureAwait(false);
                if (denied is not null)
                {
                    return denied;
                }
            }

            if (IsKillSwitchEngaged())
            {
                return RecordAction("SetControlText", triggerSource, ToolRiskLevel.ReversibleWrite, safeProcessName, normalized.ControlType, selectorKind, false,
                    UiAutomationOutcome.BlockedKillSwitch, "Operazione UI Automation bloccata dal kill switch globale.");
            }

            try
            {
                UiBackendActionResult backendResult = _backend.SetControlText(windowHandle, normalized, text);
                string? controlType = backendResult.ControlType ?? normalized.ControlType;
                return RecordAction("SetControlText", triggerSource, ToolRiskLevel.ReversibleWrite, safeProcessName, controlType, selectorKind, false,
                    backendResult.Outcome, backendResult.Message, backendResult.IsSuccess);
            }
            catch (Exception ex)
            {
                return RecordAction("SetControlText", triggerSource, ToolRiskLevel.ReversibleWrite, safeProcessName, normalized.ControlType, selectorKind, false,
                    UiAutomationOutcome.FailedBackendError, $"Errore inserimento testo UI Automation ({ex.GetType().Name}).");
            }
        }
        finally
        {
            _mutationGate.Release();
        }
    }

    public Task<UiScreenshotFallbackResult> CaptureScreenshotFallbackAsync(
        long? windowHandle,
        string reason,
        bool confirmFallback,
        int maxWidth = DefaultScreenshotMaxWidth,
        int maxHeight = DefaultScreenshotMaxHeight,
        string triggerSource = "ui",
        CancellationToken cancellationToken = default) =>
        CaptureScreenshotFallbackCoreAsync(windowHandle, reason, confirmFallback, maxWidth, maxHeight, triggerSource, requireConfirmation: true, cancellationToken);

    public Task<UiScreenshotFallbackResult> CaptureScreenshotFallbackAfterPolicyApprovalAsync(
        long? windowHandle,
        string reason,
        bool confirmFallback,
        int maxWidth = DefaultScreenshotMaxWidth,
        int maxHeight = DefaultScreenshotMaxHeight,
        string triggerSource = "agent_tool",
        CancellationToken cancellationToken = default) =>
        CaptureScreenshotFallbackCoreAsync(windowHandle, reason, confirmFallback, maxWidth, maxHeight, triggerSource, requireConfirmation: false, cancellationToken);

    private async Task<UiScreenshotFallbackResult> CaptureScreenshotFallbackCoreAsync(
        long? windowHandle,
        string reason,
        bool confirmFallback,
        int maxWidth,
        int maxHeight,
        string triggerSource,
        bool requireConfirmation,
        CancellationToken cancellationToken)
    {
        if (IsKillSwitchEngaged())
        {
            RecordAudit("CaptureScreenshotFallback", triggerSource, ToolRiskLevel.DestructiveOrAdmin, null, null, "fallback_screenshot", true,
                UiAutomationOutcome.BlockedKillSwitch, false, 0);
            return new UiScreenshotFallbackResult(false, UiAutomationOutcome.BlockedKillSwitch, null, null, 0, 0, 0, null,
                "Cattura screenshot fallback bloccata dal kill switch globale.");
        }

        if (!confirmFallback || string.IsNullOrWhiteSpace(reason) || reason.Trim().Length > MaxReasonChars)
        {
            RecordAudit("CaptureScreenshotFallback", triggerSource, ToolRiskLevel.DestructiveOrAdmin, null, null, "fallback_screenshot", true,
                UiAutomationOutcome.BlockedFallbackNotAcknowledged, false, 0);
            return new UiScreenshotFallbackResult(false, UiAutomationOutcome.BlockedFallbackNotAcknowledged, null, null, 0, 0, 0, null,
                "Screenshot Computer Use è solo un fallback esplicito: richiede confirm_fallback=true e una motivazione non vuota.");
        }

        if (windowHandle is <= 0)
        {
            RecordAudit("CaptureScreenshotFallback", triggerSource, ToolRiskLevel.DestructiveOrAdmin, null, null, "fallback_screenshot", true,
                UiAutomationOutcome.BlockedInvalidParameters, false, 0);
            return new UiScreenshotFallbackResult(false, UiAutomationOutcome.BlockedInvalidParameters, null, null, 0, 0, 0, null,
                "window_handle deve essere positivo oppure omesso per lo schermo principale.");
        }

        string? safeProcessName = null;
        if (windowHandle.HasValue)
        {
            UiWindowInfo? targetWindow = SafeGetWindowInfo(windowHandle.Value);
            if (targetWindow is null)
            {
                RecordAudit("CaptureScreenshotFallback", triggerSource, ToolRiskLevel.DestructiveOrAdmin, null, null, "fallback_screenshot", true,
                    UiAutomationOutcome.BlockedWindowNotFound, false, 0);
                return new UiScreenshotFallbackResult(false, UiAutomationOutcome.BlockedWindowNotFound, null, null, 0, 0, 0, null,
                    "Finestra richiesta per lo screenshot non trovata.");
            }

            safeProcessName = SanitizeProcessName(targetWindow.ProcessName);
        }

        int clampedW = Math.Clamp(maxWidth, 320, MaxScreenshotWidth);
        int clampedH = Math.Clamp(maxHeight, 240, MaxScreenshotHeight);
        string safeReason = ToolOutputSanitizer.Sanitize(reason.Trim(), _activeApiKeyProvider?.Invoke(), MaxReasonChars).Text;

        await _mutationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (requireConfirmation)
            {
                string targetDesc = windowHandle.HasValue
                    ? $"finestra '{safeProcessName}' (handle {windowHandle.Value})"
                    : "schermo principale";
                using JsonDocument preview = JsonDocument.Parse(JsonSerializer.Serialize(new
                {
                    target = targetDesc,
                    max_width = clampedW,
                    max_height = clampedH,
                    reason = safeReason
                }));
                PolicyEvaluation eval = await _policyEngine
                    .EvaluateAsync(ToolCaptureScreenshotFallback,
                        new SyntheticToolDescriptor(ToolCaptureScreenshotFallback,
                            $"FALLBACK Computer Use: cattura singolo screenshot on-demand ({targetDesc}). Motivo: {safeReason}",
                            ToolRiskLevel.DestructiveOrAdmin),
                        preview.RootElement,
                        _activeApiKeyProvider?.Invoke(),
                        cancellationToken)
                    .ConfigureAwait(false);
                _store.AppendPolicyAuditEntry(null, ToolCaptureScreenshotFallback, ToolRiskLevel.DestructiveOrAdmin,
                    eval.Decision.ToString(), eval.ReasonCode);
                if (!eval.IsPermitted)
                {
                    UiAutomationOutcome deniedOutcome = MapPolicyDecision(eval.Decision);
                    RecordAudit("CaptureScreenshotFallback", triggerSource, ToolRiskLevel.DestructiveOrAdmin, safeProcessName, null, "fallback_screenshot", true,
                        deniedOutcome, false, 0);
                    return new UiScreenshotFallbackResult(false, deniedOutcome, null, null, 0, 0, 0, null, eval.UserFacingMessage);
                }
            }

            if (IsKillSwitchEngaged())
            {
                RecordAudit("CaptureScreenshotFallback", triggerSource, ToolRiskLevel.DestructiveOrAdmin, safeProcessName, null, "fallback_screenshot", true,
                    UiAutomationOutcome.BlockedKillSwitch, false, 0);
                return new UiScreenshotFallbackResult(false, UiAutomationOutcome.BlockedKillSwitch, null, null, 0, 0, 0, null,
                    "Cattura screenshot fallback bloccata dal kill switch globale.");
            }

            try
            {
                UiBackendScreenshotData shot = _backend.CaptureScreenshot(windowHandle, clampedW, clampedH);
                if (!shot.IsSuccess || shot.PngBytes is null || shot.PngBytes.Length == 0)
                {
                    RecordAudit("CaptureScreenshotFallback", triggerSource, ToolRiskLevel.DestructiveOrAdmin, safeProcessName, null, "fallback_screenshot", true,
                        shot.Outcome, false, 0);
                    return new UiScreenshotFallbackResult(false, shot.Outcome, null, null, 0, 0, 0, null, shot.Message);
                }

                Directory.CreateDirectory(_screenshotsDirectory);
                string captureId = Guid.NewGuid().ToString("N")[..12];
                string fileName = $"fallback-{DateTimeOffset.UtcNow:yyyyMMdd-HHmmss}-{captureId}.png";
                string fullPath = Path.Combine(_screenshotsDirectory, fileName);
                await File.WriteAllBytesAsync(fullPath, shot.PngBytes, cancellationToken).ConfigureAwait(false);

                string sha256Prefix = Convert.ToHexString(SHA256.HashData(shot.PngBytes))[..16].ToLowerInvariant();
                string? proc = safeProcessName ?? (string.IsNullOrWhiteSpace(shot.TargetProcessName) ? "desktop" : SanitizeProcessName(shot.TargetProcessName));

                RecordAudit("CaptureScreenshotFallback", triggerSource, ToolRiskLevel.DestructiveOrAdmin, proc, null, "fallback_screenshot", true,
                    UiAutomationOutcome.Succeeded, false, shot.PngBytes.Length);
                return new UiScreenshotFallbackResult(
                    IsSuccess: true,
                    Outcome: UiAutomationOutcome.Succeeded,
                    CaptureId: captureId,
                    FileName: fileName,
                    Width: shot.Width,
                    Height: shot.Height,
                    SizeBytes: shot.PngBytes.Length,
                    Sha256Prefix: sha256Prefix,
                    Message: $"Screenshot fallback catturato ({shot.Width}x{shot.Height}, {shot.PngBytes.Length} byte).");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                RecordAudit("CaptureScreenshotFallback", triggerSource, ToolRiskLevel.DestructiveOrAdmin, safeProcessName, null, "fallback_screenshot", true,
                    UiAutomationOutcome.FailedBackendError, false, 0);
                return new UiScreenshotFallbackResult(false, UiAutomationOutcome.FailedBackendError, null, null, 0, 0, 0, null,
                    $"Errore cattura screenshot fallback ({ex.GetType().Name}).");
            }
        }
        finally
        {
            _mutationGate.Release();
        }
    }

    public Task<UiActionResult> ExecuteComputerUseFallbackAsync(
        UiFallbackActionRequest request,
        string triggerSource = "ui",
        CancellationToken cancellationToken = default) =>
        ExecuteComputerUseFallbackCoreAsync(request, triggerSource, requireConfirmation: true, cancellationToken);

    public Task<UiActionResult> ExecuteComputerUseFallbackAfterPolicyApprovalAsync(
        UiFallbackActionRequest request,
        string triggerSource = "agent_tool",
        CancellationToken cancellationToken = default) =>
        ExecuteComputerUseFallbackCoreAsync(request, triggerSource, requireConfirmation: false, cancellationToken);

    private async Task<UiActionResult> ExecuteComputerUseFallbackCoreAsync(
        UiFallbackActionRequest request,
        string triggerSource,
        bool requireConfirmation,
        CancellationToken cancellationToken)
    {
        if (IsKillSwitchEngaged())
        {
            return RecordAction("ComputerUseFallback", triggerSource, ToolRiskLevel.DestructiveOrAdmin, null, null, "fallback_coordinates", true,
                UiAutomationOutcome.BlockedKillSwitch, "Azione Computer Use fallback bloccata dal kill switch globale.");
        }

        if (request is null || !request.ConfirmFallback || string.IsNullOrWhiteSpace(request.Reason) || request.Reason.Trim().Length > MaxReasonChars)
        {
            return RecordAction("ComputerUseFallback", triggerSource, ToolRiskLevel.DestructiveOrAdmin, null, null, "fallback_coordinates", true,
                UiAutomationOutcome.BlockedFallbackNotAcknowledged,
                "Computer Use è solo un fallback esplicito: richiede confirm_fallback=true e una motivazione del perché UI Automation non basta.");
        }

        if (request.WindowHandle <= 0)
        {
            return RecordAction("ComputerUseFallback", triggerSource, ToolRiskLevel.DestructiveOrAdmin, null, null, "fallback_coordinates", true,
                UiAutomationOutcome.BlockedInvalidParameters, "window_handle deve essere un intero positivo.");
        }

        if (request.Action == UiFallbackActionKind.ClickAt && (!request.X.HasValue || !request.Y.HasValue || request.X < 0 || request.Y < 0))
        {
            return RecordAction("ComputerUseFallback", triggerSource, ToolRiskLevel.DestructiveOrAdmin, null, null, "fallback_coordinates", true,
                UiAutomationOutcome.BlockedInvalidParameters, "Coordinate x, y non valide per click_at.");
        }

        if (request.Action == UiFallbackActionKind.TypeText && (string.IsNullOrEmpty(request.Text) || request.Text.Length > MaxTextInputChars))
        {
            return RecordAction("ComputerUseFallback", triggerSource, ToolRiskLevel.DestructiveOrAdmin, null, null, "fallback_coordinates", true,
                UiAutomationOutcome.BlockedInvalidParameters, $"Testo obbligatorio (<= {MaxTextInputChars} caratteri) per type_text.");
        }

        UiWindowInfo? targetWindow = SafeGetWindowInfo(request.WindowHandle);
        if (targetWindow is null)
        {
            return RecordAction("ComputerUseFallback", triggerSource, ToolRiskLevel.DestructiveOrAdmin, null, null, "fallback_coordinates", true,
                UiAutomationOutcome.BlockedWindowNotFound, "Finestra di destinazione non trovata.");
        }

        string safeProcessName = SanitizeProcessName(targetWindow.ProcessName);
        if (targetWindow.ProcessId == _currentProcessId)
        {
            return RecordAction("ComputerUseFallback", triggerSource, ToolRiskLevel.DestructiveOrAdmin, safeProcessName, null, "fallback_coordinates", true,
                UiAutomationOutcome.BlockedSelfWindow, "Computer Use fallback bloccato sulla finestra dell'agente stesso.");
        }

        string selectorKind = request.Action == UiFallbackActionKind.ClickAt ? "fallback_coordinates" : "fallback_keyboard";
        string? activeKey = _activeApiKeyProvider?.Invoke();
        string safeReason = ToolOutputSanitizer.Sanitize(request.Reason.Trim(), activeKey, MaxReasonChars).Text;

        await _mutationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (requireConfirmation)
            {
                object previewPayload = request.Action == UiFallbackActionKind.ClickAt
                    ? new { action = "click_at", window_handle = request.WindowHandle, process = safeProcessName, x = request.X, y = request.Y, reason = safeReason }
                    : new { action = "type_text", window_handle = request.WindowHandle, process = safeProcessName, text_length = request.Text!.Length, text_preview = ToolOutputSanitizer.Sanitize(request.Text, activeKey, 120).Text, reason = safeReason };

                UiActionResult? denied = await ConfirmMutationAsync(
                    ToolComputerUseFallback,
                    $"FALLBACK Computer Use ({request.Action}) su finestra '{safeProcessName}'. Motivo: {safeReason}",
                    ToolRiskLevel.DestructiveOrAdmin,
                    previewPayload,
                    "ComputerUseFallback",
                    triggerSource,
                    safeProcessName,
                    null,
                    selectorKind,
                    isFallback: true,
                    cancellationToken).ConfigureAwait(false);
                if (denied is not null)
                {
                    return denied;
                }
            }

            if (IsKillSwitchEngaged())
            {
                return RecordAction("ComputerUseFallback", triggerSource, ToolRiskLevel.DestructiveOrAdmin, safeProcessName, null, selectorKind, true,
                    UiAutomationOutcome.BlockedKillSwitch, "Azione Computer Use fallback bloccata dal kill switch globale.");
            }

            try
            {
                UiBackendActionResult backendResult = _backend.ExecuteFallbackAction(
                    request.WindowHandle, request.Action, request.X, request.Y, request.Text);
                return RecordAction("ComputerUseFallback", triggerSource, ToolRiskLevel.DestructiveOrAdmin, safeProcessName, backendResult.ControlType, selectorKind, true,
                    backendResult.Outcome, backendResult.Message, backendResult.IsSuccess);
            }
            catch (Exception ex)
            {
                return RecordAction("ComputerUseFallback", triggerSource, ToolRiskLevel.DestructiveOrAdmin, safeProcessName, null, selectorKind, true,
                    UiAutomationOutcome.FailedBackendError, $"Errore durante azione Computer Use fallback ({ex.GetType().Name}).");
            }
        }
        finally
        {
            _mutationGate.Release();
        }
    }

    private async Task<UiActionResult?> ConfirmMutationAsync(
        string toolName,
        string description,
        ToolRiskLevel riskLevel,
        object previewPayload,
        string operation,
        string triggerSource,
        string? processName,
        string? controlType,
        string selectorKind,
        bool isFallback,
        CancellationToken cancellationToken)
    {
        using JsonDocument preview = JsonDocument.Parse(JsonSerializer.Serialize(previewPayload));
        PolicyEvaluation evaluation = await _policyEngine
            .EvaluateAsync(
                toolName,
                new SyntheticToolDescriptor(toolName, description, riskLevel),
                preview.RootElement,
                _activeApiKeyProvider?.Invoke(),
                cancellationToken)
            .ConfigureAwait(false);
        _store.AppendPolicyAuditEntry(null, toolName, riskLevel, evaluation.Decision.ToString(), evaluation.ReasonCode);

        if (evaluation.IsPermitted)
        {
            return null;
        }

        UiAutomationOutcome outcome = MapPolicyDecision(evaluation.Decision);
        return RecordAction(operation, triggerSource, riskLevel, processName, controlType, selectorKind, isFallback,
            outcome, evaluation.UserFacingMessage);
    }

    private UiActionResult RecordAction(
        string operation,
        string triggerSource,
        ToolRiskLevel riskLevel,
        string? targetProcessName,
        string? controlType,
        string selectorKind,
        bool isFallback,
        UiAutomationOutcome outcome,
        string message,
        bool isSuccess = false)
    {
        RecordAudit(operation, triggerSource, riskLevel, targetProcessName, controlType, selectorKind, isFallback, outcome, false, 0);
        return new UiActionResult(isSuccess, outcome, operation, targetProcessName, controlType, selectorKind, isFallback, message);
    }

    private void RecordAudit(
        string operation,
        string triggerSource,
        ToolRiskLevel riskLevel,
        string? targetProcessName,
        string? controlType,
        string selectorKind,
        bool isFallback,
        UiAutomationOutcome outcome,
        bool wasTruncated,
        int outputLength)
    {
        _store.AppendUiAutomationAuditEntry(
            operation: operation,
            triggerSource: triggerSource,
            riskLevel: riskLevel.ToString(),
            targetProcessName: targetProcessName,
            controlType: controlType,
            selectorKind: selectorKind,
            isFallback: isFallback,
            outcome: outcome.ToString(),
            wasTruncated: wasTruncated,
            outputLength: outputLength,
            summary: $"{operation}:{outcome}");
    }

    private UiWindowInfo? SafeGetWindowInfo(long windowHandle)
    {
        try
        {
            return _backend.GetWindowInfo(windowHandle);
        }
        catch
        {
            return null;
        }
    }

    private bool IsKillSwitchEngaged() =>
        _policyEngine.KillSwitch.IsEngaged || (_sharedKillSwitch?.IsEngaged() ?? false);

    private static UiAutomationOutcome MapPolicyDecision(PolicyDecision decision) =>
        decision switch
        {
            PolicyDecision.DeniedKillSwitch => UiAutomationOutcome.BlockedKillSwitch,
            PolicyDecision.DeniedNoConfirmationHandler => UiAutomationOutcome.BlockedNoConfirmationHandler,
            _ => UiAutomationOutcome.BlockedConfirmationDenied
        };

    private static string SanitizeProcessName(string? processName)
    {
        if (string.IsNullOrWhiteSpace(processName))
        {
            return "unknown";
        }

        string trimmed = Path.GetFileName(processName.Trim());
        return trimmed.Length > 64 ? trimmed[..64] : trimmed;
    }

    private static string GetDefaultScreenshotsDirectory()
    {
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(localAppData, "GeminiForWindows", "screenshots");
    }

    private sealed class SyntheticToolDescriptor(string name, string description, ToolRiskLevel riskLevel) : IAgentTool
    {
        public ToolDefinition Definition { get; } = new(
            Name: name,
            Description: description,
            RiskLevel: riskLevel,
            ParametersSchema: JsonDocument.Parse("""{"type":"object"}""").RootElement.Clone());

        public Task<ToolExecutionResult> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Synthetic descriptor only.");
    }
}
