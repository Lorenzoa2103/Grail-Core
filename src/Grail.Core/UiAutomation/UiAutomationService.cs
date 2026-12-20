using System.Text.Json;
using Grail.Core.Policy;
using Grail.Core.Security;
using Grail.Core.Storage;
using Grail.Core.Tools;

namespace Grail.Core.UiAutomation;

/// <summary>
/// Coordinates read-only UI Automation inspection, policy-gated control interactions (stable selectors only)
/// and explicit last-resort coordinate fallback. Task 76: nessuno screenshot degli occhi/tool;
/// i fotogrammi esistono solo per la proiezione dashboard via Tailscale (Pc2ScreenProjectionService).
/// </summary>
public sealed class UiAutomationService
{
    public const string ToolListWindows = "ui_list_windows";
    public const string ToolGetWindowControls = "ui_get_window_controls";
    public const string ToolClickControl = "ui_click_control";
    public const string ToolSetControlText = "ui_set_control_text";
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
    public const string PasswordPlaceholder = "[PASSWORD_REDACTED]";

    private readonly IUiAutomationBackend _backend;
    private readonly PolicyEngine _policyEngine;
    private readonly SqliteChatStore _store;
    private readonly SharedKillSwitchState? _sharedKillSwitch;
    private readonly Func<string?>? _activeApiKeyProvider;
    private readonly int _currentProcessId;
    private readonly SemaphoreSlim _mutationGate = new(1, 1);

    public UiAutomationService(
        IUiAutomationBackend backend,
        PolicyEngine policyEngine,
        SqliteChatStore store,
        SharedKillSwitchState? sharedKillSwitch = null,
        Func<string?>? activeApiKeyProvider = null,
        int? currentProcessId = null)
    {
        _backend = backend ?? throw new ArgumentNullException(nameof(backend));
        _policyEngine = policyEngine ?? throw new ArgumentNullException(nameof(policyEngine));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _sharedKillSwitch = sharedKillSwitch;
        _activeApiKeyProvider = activeApiKeyProvider;
        _currentProcessId = currentProcessId ?? Environment.ProcessId;
    }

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
        ClickControlCoreAsync(windowHandle, selector, triggerSource, evaluatePolicy: true, cancellationToken);

    public Task<UiActionResult> ClickControlAfterPolicyEvaluationAsync(
        long windowHandle,
        UiControlSelector selector,
        string triggerSource = "agent_tool",
        CancellationToken cancellationToken = default) =>
        ClickControlCoreAsync(windowHandle, selector, triggerSource, evaluatePolicy: false, cancellationToken);

    private async Task<UiActionResult> ClickControlCoreAsync(
        long windowHandle,
        UiControlSelector selector,
        string triggerSource,
        bool evaluatePolicy,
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
            if (evaluatePolicy)
            {
                UiActionResult? denied = await EvaluatePolicyAsync(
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
        SetControlTextCoreAsync(windowHandle, selector, text, triggerSource, evaluatePolicy: true, cancellationToken);

    public Task<UiActionResult> SetControlTextAfterPolicyEvaluationAsync(
        long windowHandle,
        UiControlSelector selector,
        string text,
        string triggerSource = "agent_tool",
        CancellationToken cancellationToken = default) =>
        SetControlTextCoreAsync(windowHandle, selector, text, triggerSource, evaluatePolicy: false, cancellationToken);

    private async Task<UiActionResult> SetControlTextCoreAsync(
        long windowHandle,
        UiControlSelector selector,
        string text,
        string triggerSource,
        bool evaluatePolicy,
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
            if (evaluatePolicy)
            {
                string? activeKey = _activeApiKeyProvider?.Invoke();
                string safeTextPreview = ToolOutputSanitizer.Sanitize(text, activeKey, 120).Text;
                UiActionResult? denied = await EvaluatePolicyAsync(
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

    public Task<UiActionResult> ExecuteComputerUseFallbackAsync(
        UiFallbackActionRequest request,
        string triggerSource = "ui",
        CancellationToken cancellationToken = default) =>
        ExecuteComputerUseFallbackCoreAsync(request, triggerSource, evaluatePolicy: true, cancellationToken);

    public Task<UiActionResult> ExecuteComputerUseFallbackAfterPolicyEvaluationAsync(
        UiFallbackActionRequest request,
        string triggerSource = "agent_tool",
        CancellationToken cancellationToken = default) =>
        ExecuteComputerUseFallbackCoreAsync(request, triggerSource, evaluatePolicy: false, cancellationToken);

    private async Task<UiActionResult> ExecuteComputerUseFallbackCoreAsync(
        UiFallbackActionRequest request,
        string triggerSource,
        bool evaluatePolicy,
        CancellationToken cancellationToken)
    {
        if (IsKillSwitchEngaged())
        {
            return RecordAction("ComputerUseFallback", triggerSource, ToolRiskLevel.DestructiveOrAdmin, null, null, "fallback_coordinates", true,
                UiAutomationOutcome.BlockedKillSwitch, "Azione Computer Use fallback bloccata dal kill switch globale.");
        }

        if (request is null || string.IsNullOrWhiteSpace(request.Reason) || request.Reason.Trim().Length > MaxReasonChars)
        {
            return RecordAction("ComputerUseFallback", triggerSource, ToolRiskLevel.DestructiveOrAdmin, null, null, "fallback_coordinates", true,
                UiAutomationOutcome.BlockedFallbackNotAcknowledged,
                "Computer Use è solo un fallback esplicito: richiede una motivazione del perché UI Automation non basta.");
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
            if (evaluatePolicy)
            {
                object previewPayload = request.Action == UiFallbackActionKind.ClickAt
                    ? new { action = "click_at", window_handle = request.WindowHandle, process = safeProcessName, x = request.X, y = request.Y, reason = safeReason }
                    : new { action = "type_text", window_handle = request.WindowHandle, process = safeProcessName, text_length = request.Text!.Length, text_preview = ToolOutputSanitizer.Sanitize(request.Text, activeKey, 120).Text, reason = safeReason };

                UiActionResult? denied = await EvaluatePolicyAsync(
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

    private async Task<UiActionResult?> EvaluatePolicyAsync(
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
            _ => UiAutomationOutcome.BlockedByPolicy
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
