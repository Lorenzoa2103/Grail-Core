using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Grail.Core.Agent;
using Grail.Core.Autonomy;
using Grail.Core.FileNavigation;
using Grail.Core.Files;
using Grail.Core.Policy;
using Grail.Core.Security;
using Grail.Core.Tools;

namespace Grail.Core.OsCopilot;

/// <summary>
/// Unified Task 41 OS Co-pilot service:
/// 1) Media control & now-playing status (Windows SMTC + Core Audio + typed Win32 media keys).
/// 2) App allowlist open/close & window management (UI Automation + Win32 Window APIs, unsaved-data confirmation).
/// 3) Natural file operations (open safe documents, write/append with preview + Task 33 undo, create, rename, search & open)
///    strictly confined to authorized folders and Task 37 folder rules.
/// 4) Natural Italian/English command execution connected to the Agent Timeline, immediate Stop, Kill Switch,
///    PolicyEngine confirmations (only for send/pay/delete, unsaved-close, irreversible, and WriteWithConfirmation folders),
///    and metadata-only SQLite audit.
/// </summary>
public sealed class OsCopilotService
{
    private readonly IOsMediaBackend _mediaBackend;
    private readonly IOsWindowBackend _windowBackend;
    private readonly IOsFileOpenerBackend _fileOpenerBackend;
    private readonly FileNavigationService _fileNavigation;
    private readonly FileOperationsService _fileOperations;
    private readonly FileNavigationConfigStore _fileNavConfigStore;
    private readonly PolicyEngine _policyEngine;
    private readonly KillSwitch _killSwitch;
    private readonly AgentUndoService? _undoService;
    private readonly SafeAutonomyService? _safeAutonomy;
    private readonly SharedKillSwitchState? _sharedKillSwitch;
    private readonly IOsCopilotAuditSink? _auditSink;
    private readonly FileNavigationPathGuard _pathGuard;
    private readonly Func<IEnumerable<string?>>? _extraSecretsProvider;
    private readonly int _currentProcessId;
    private readonly TimeProvider _time;

    private readonly ConcurrentDictionary<string, string> _lastReferencedFileByConversation = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, OsFileEditPreview> _pendingPreviewsByConversation = new(StringComparer.Ordinal);

    public OsCopilotService(
        IOsMediaBackend mediaBackend,
        IOsWindowBackend windowBackend,
        IOsFileOpenerBackend fileOpenerBackend,
        FileNavigationService fileNavigationService,
        FileOperationsService fileOperationsService,
        FileNavigationConfigStore fileNavConfigStore,
        PolicyEngine policyEngine,
        KillSwitch killSwitch,
        AgentUndoService? undoService = null,
        SafeAutonomyService? safeAutonomyService = null,
        SharedKillSwitchState? sharedKillSwitch = null,
        IOsCopilotAuditSink? auditSink = null,
        FileNavigationPathGuard? pathGuard = null,
        Func<IEnumerable<string?>>? extraSecretsProvider = null,
        int? currentProcessId = null,
        TimeProvider? timeProvider = null)
    {
        _mediaBackend = mediaBackend ?? throw new ArgumentNullException(nameof(mediaBackend));
        _windowBackend = windowBackend ?? throw new ArgumentNullException(nameof(windowBackend));
        _fileOpenerBackend = fileOpenerBackend ?? throw new ArgumentNullException(nameof(fileOpenerBackend));
        _fileNavigation = fileNavigationService ?? throw new ArgumentNullException(nameof(fileNavigationService));
        _fileOperations = fileOperationsService ?? throw new ArgumentNullException(nameof(fileOperationsService));
        _fileNavConfigStore = fileNavConfigStore ?? throw new ArgumentNullException(nameof(fileNavConfigStore));
        _policyEngine = policyEngine ?? throw new ArgumentNullException(nameof(policyEngine));
        _killSwitch = killSwitch ?? throw new ArgumentNullException(nameof(killSwitch));
        _undoService = undoService;
        _safeAutonomy = safeAutonomyService;
        _sharedKillSwitch = sharedKillSwitch;
        _auditSink = auditSink;
        _pathGuard = pathGuard ?? new FileNavigationPathGuard();
        _extraSecretsProvider = extraSecretsProvider;
        _currentProcessId = currentProcessId ?? Environment.ProcessId;
        _time = timeProvider ?? TimeProvider.System;
    }

    public void RememberReferencedFile(string? conversationId, string canonicalFilePath)
    {
        if (!string.IsNullOrWhiteSpace(conversationId) && !string.IsNullOrWhiteSpace(canonicalFilePath))
        {
            _lastReferencedFileByConversation[conversationId] = canonicalFilePath;
        }
    }

    public OsFileEditPreview? GetPendingPreview(string? conversationId)
    {
        if (string.IsNullOrWhiteSpace(conversationId))
        {
            return null;
        }

        if (_pendingPreviewsByConversation.TryGetValue(conversationId, out OsFileEditPreview? preview))
        {
            if (_time.GetUtcNow() <= preview.ExpiresUtc)
            {
                return preview;
            }

            _pendingPreviewsByConversation.TryRemove(conversationId, out _);
        }

        return null;
    }

    // -------------------------------------------------------------------------
    // 1. Media
    // -------------------------------------------------------------------------

    public async Task<OsMediaResult> GetMediaStatusAsync(string triggerSource = "chat", CancellationToken cancellationToken = default)
    {
        if (IsKillSwitchEngaged())
        {
            Audit("media", "get_status", triggerSource, ToolRiskLevel.ReadOnly, "BlockedKillSwitch", null, false, false, "none", "KillSwitchActive");
            return new OsMediaResult(false, "BlockedKillSwitch", OsMediaAction.GetStatus, "none", null, "Azione bloccata dallo Stop emergenza.");
        }

        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            OsMediaStatus raw = await _mediaBackend.GetStatusAsync(cancellationToken).ConfigureAwait(false);
            OsMediaStatus safe = SanitizeMediaStatus(raw);
            Audit("media", "get_status", triggerSource, ToolRiskLevel.ReadOnly, "Succeeded", null, false, false, safe.OfficialApiUsed, safe.PlaybackStatus);

            string summary = FormatMediaStatusReply(safe);
            return new OsMediaResult(true, "Succeeded", OsMediaAction.GetStatus, safe.OfficialApiUsed, safe, summary);
        }
        catch (OperationCanceledException)
        {
            Audit("media", "get_status", triggerSource, ToolRiskLevel.ReadOnly, "CancelledByUser", null, false, false, "none", "Cancelled");
            throw;
        }
        catch (Exception ex)
        {
            Audit("media", "get_status", triggerSource, ToolRiskLevel.ReadOnly, "FailedBackendError", null, false, false, "error", ex.GetType().Name);
            return new OsMediaResult(false, "FailedBackendError", OsMediaAction.GetStatus, "error", null, $"Impossibile leggere lo stato multimediale ({ex.GetType().Name}).");
        }
    }

    public async Task<OsMediaResult> ExecuteMediaActionAsync(
        OsMediaAction action,
        int? volumePercent = null,
        int volumeStep = OsCopilotDefaults.DefaultVolumeStep,
        string triggerSource = "chat",
        CancellationToken cancellationToken = default)
    {
        if (action == OsMediaAction.GetStatus)
        {
            return await GetMediaStatusAsync(triggerSource, cancellationToken).ConfigureAwait(false);
        }

        if (IsKillSwitchEngaged())
        {
            Audit("media", action.ToString(), triggerSource, ToolRiskLevel.ReversibleWrite, "BlockedKillSwitch", null, false, false, "none", "KillSwitchActive");
            return new OsMediaResult(false, "BlockedKillSwitch", action, "none", null, "Comando multimediale bloccato dallo Stop emergenza.");
        }

        cancellationToken.ThrowIfCancellationRequested();

        int clampedStep = Math.Clamp(volumeStep, OsCopilotDefaults.MinVolumeStep, OsCopilotDefaults.MaxVolumeStep);
        int? clampedVolume = volumePercent.HasValue ? Math.Clamp(volumePercent.Value, 0, 100) : null;

        if (action == OsMediaAction.SetVolume && !clampedVolume.HasValue)
        {
            Audit("media", action.ToString(), triggerSource, ToolRiskLevel.ReversibleWrite, "BlockedInvalidArguments", null, false, false, "none", "MissingVolumePercent");
            return new OsMediaResult(false, "BlockedInvalidArguments", action, "none", null, "Specifica il livello del volume tra 0 e 100.");
        }

        try
        {
            OsMediaBackendActionResult res = await _mediaBackend
                .ExecuteActionAsync(action, clampedVolume, clampedStep, cancellationToken)
                .ConfigureAwait(false);

            OsMediaStatus? safeStatus = res.Status is null ? null : SanitizeMediaStatus(res.Status);
            string outcome = res.IsSuccess ? "Succeeded" : "FailedBackendError";
            Audit("media", action.ToString(), triggerSource, ToolRiskLevel.ReversibleWrite, outcome, null, false, false, res.OfficialApiUsed, outcome);

            string safeMessage = RedactText(res.Message, 240);
            return new OsMediaResult(res.IsSuccess, outcome, action, res.OfficialApiUsed, safeStatus, safeMessage);
        }
        catch (OperationCanceledException)
        {
            Audit("media", action.ToString(), triggerSource, ToolRiskLevel.ReversibleWrite, "CancelledByUser", null, false, false, "none", "Cancelled");
            throw;
        }
        catch (Exception ex)
        {
            Audit("media", action.ToString(), triggerSource, ToolRiskLevel.ReversibleWrite, "FailedBackendError", null, false, false, "error", ex.GetType().Name);
            return new OsMediaResult(false, "FailedBackendError", action, "error", null, $"Errore comando multimediale ({ex.GetType().Name}).");
        }
    }

    // -------------------------------------------------------------------------
    // 2. Apps & Windows
    // -------------------------------------------------------------------------

    public OsWindowListResult ListWindows(
        string? query = null,
        int maxWindows = OsCopilotDefaults.DefaultMaxWindows,
        string triggerSource = "chat")
    {
        if (IsKillSwitchEngaged())
        {
            Audit("window", "list_windows", triggerSource, ToolRiskLevel.ReadOnly, "BlockedKillSwitch", null, false, false, "none", "KillSwitchActive");
            return new OsWindowListResult(false, "BlockedKillSwitch", [], false, "none", "Operazione bloccata dallo Stop emergenza.");
        }

        int limit = Math.Clamp(maxWindows, 1, OsCopilotDefaults.HardMaxWindows);
        try
        {
            IReadOnlyList<OsWindowSnapshot> raw = _windowBackend.ListWindows(string.IsNullOrWhiteSpace(query) ? null : query.Trim(), limit + 1);
            bool truncated = raw.Count > limit;
            var sanitized = new List<OsWindowSnapshot>(Math.Min(raw.Count, limit));
            foreach (OsWindowSnapshot w in raw.Take(limit))
            {
                sanitized.Add(SanitizeWindowSnapshot(w));
            }

            Audit("window", "list_windows", triggerSource, ToolRiskLevel.ReadOnly, "Succeeded", null, false, false, "win32_uia_window", $"count={sanitized.Count}");
            return new OsWindowListResult(true, "Succeeded", sanitized, truncated, "win32_uia_window", $"Trovate {sanitized.Count} finestre aperte.");
        }
        catch (Exception ex)
        {
            Audit("window", "list_windows", triggerSource, ToolRiskLevel.ReadOnly, "FailedBackendError", null, false, false, "win32_uia_window", ex.GetType().Name);
            return new OsWindowListResult(false, "FailedBackendError", [], false, "win32_uia_window", $"Impossibile elencare le finestre ({ex.GetType().Name}).");
        }
    }

    public async Task<OsAppLaunchResult> OpenAppAsync(
        string appName,
        string triggerSource = "chat",
        bool alreadyPolicyApproved = false,
        CancellationToken cancellationToken = default)
    {
        if (IsKillSwitchEngaged())
        {
            Audit("app", "open_app", triggerSource, ToolRiskLevel.ReversibleWrite, "BlockedKillSwitch", null, false, false, "none", "KillSwitchActive");
            return new OsAppLaunchResult(false, "BlockedKillSwitch", string.Empty, string.Empty, null, "none", "Apertura app bloccata dallo Stop emergenza.");
        }

        cancellationToken.ThrowIfCancellationRequested();
        string clean = (appName ?? string.Empty).Trim();
        if (!OsAppCatalog.TryResolve(clean, out OsAppEntry? entry) || entry is null)
        {
            Audit("app", "open_app", triggerSource, ToolRiskLevel.ReversibleWrite, "BlockedNotInAllowlist", HashTarget(clean), false, false, "none", "NotAllowlisted");
            return new OsAppLaunchResult(false, "BlockedNotInAllowlist", clean, clean, null, "none",
                $"Applicazione '{RedactText(clean, 40)}' non presente nella lista sicura consentita. App consentite: {OsAppCatalog.FormatAllowedKeys()}.");
        }

        if (entry.RequireConfirmationToOpen && !alreadyPolicyApproved)
        {
            PolicyEvaluation eval = await ConfirmWithPolicyAsync(
                "os_open_app",
                $"Avvio applicazione '{entry.DisplayName}' ({entry.Key}).",
                ToolRiskLevel.DestructiveOrAdmin,
                new { app_key = entry.Key, display_name = entry.DisplayName },
                cancellationToken).ConfigureAwait(false);

            if (!eval.IsPermitted)
            {
                Audit("app", "open_app", triggerSource, ToolRiskLevel.DestructiveOrAdmin, eval.Decision.ToString(), HashTarget(entry.Key), false, false, "none", eval.ReasonCode);
                return new OsAppLaunchResult(false, eval.Decision.ToString(), entry.Key, entry.DisplayName, null, "none", eval.UserFacingMessage);
            }
        }

        if (IsKillSwitchEngaged())
        {
            Audit("app", "open_app", triggerSource, ToolRiskLevel.ReversibleWrite, "BlockedKillSwitch", HashTarget(entry.Key), false, false, "none", "KillSwitchAfterConfirm");
            return new OsAppLaunchResult(false, "BlockedKillSwitch", entry.Key, entry.DisplayName, null, "none", "Apertura app bloccata dallo Stop emergenza.");
        }

        try
        {
            OsAppLaunchBackendResult res = _windowBackend.LaunchAllowlistedApp(entry);
            string outcome = res.IsSuccess ? "Succeeded" : "FailedBackendError";
            Audit("app", "open_app", triggerSource, ToolRiskLevel.ReversibleWrite, outcome, HashTarget(entry.Key), false, false, res.OfficialApiUsed, outcome);
            return new OsAppLaunchResult(res.IsSuccess, outcome, entry.Key, entry.DisplayName, res.ProcessId, res.OfficialApiUsed, RedactText(res.Message, 220));
        }
        catch (Exception ex)
        {
            Audit("app", "open_app", triggerSource, ToolRiskLevel.ReversibleWrite, "FailedBackendError", HashTarget(entry.Key), false, false, "process_start", ex.GetType().Name);
            return new OsAppLaunchResult(false, "FailedBackendError", entry.Key, entry.DisplayName, null, "process_start", $"Impossibile avviare {entry.DisplayName} ({ex.GetType().Name}).");
        }
    }

    /// <summary>Task 64: Fotocamera attiva = finestra Fotocamera presente
    /// oppure processo WindowsCamera in esecuzione.</summary>
    public bool IsWindowsCameraRunning()
    {
        try
        {
            return _windowBackend.FindCameraWindows().Count > 0 ||
                   _windowBackend.IsProcessRunning(OsCameraWindowMatcher.CameraProcessName);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Task 64: chiude SOLO l'app Fotocamera di Windows, in modo pulito
    /// (WM_CLOSE/UIA sulla sua finestra, mai kill generico di altri
    /// processi), verifica l'esito reale e lo dichiara: chiusa, già
    /// chiusa/non attiva, oppure chiusura fallita col motivo. Nessuna foto
    /// viene scattata, salvata o inviata. Stessa policy/conferma
    /// dell'apertura Fotocamera (webcam): nessuna conferma nuova.
    /// </summary>
    public async Task<OsCameraCloseResult> CloseWindowsCameraAsync(
        string triggerSource = "chat",
        bool alreadyPolicyApproved = false,
        CancellationToken cancellationToken = default)
    {
        if (IsKillSwitchEngaged())
        {
            Audit("app", "close_camera", triggerSource, ToolRiskLevel.ReversibleWrite, "BlockedKillSwitch", HashTarget("fotocamera"), false, false, "none", "KillSwitchActive");
            return new OsCameraCloseResult(false, "BlockedKillSwitch", IsWindowsCameraRunning(), IsWindowsCameraRunning(), "none",
                "Chiusura Fotocamera bloccata dallo Stop emergenza.");
        }

        cancellationToken.ThrowIfCancellationRequested();

        IReadOnlyList<OsWindowSnapshot> cameraWindows;
        bool processRunning;
        try
        {
            cameraWindows = _windowBackend.FindCameraWindows();
            processRunning = _windowBackend.IsProcessRunning(OsCameraWindowMatcher.CameraProcessName);
        }
        catch (Exception ex)
        {
            Audit("app", "close_camera", triggerSource, ToolRiskLevel.ReversibleWrite, "FailedBackendError", HashTarget("fotocamera"), false, false, "win32_uia_window", ex.GetType().Name);
            return new OsCameraCloseResult(false, "FailedBackendError", false, false, "win32_uia_window",
                $"Impossibile verificare se la Fotocamera è attiva ({ex.GetType().Name}).");
        }

        if (cameraWindows.Count == 0 && !processRunning)
        {
            Audit("app", "close_camera", triggerSource, ToolRiskLevel.ReversibleWrite, "AlreadyClosed", HashTarget("fotocamera"), false, false, "win32_uia_window", "AlreadyClosed");
            return new OsCameraCloseResult(true, "AlreadyClosed", false, false, "win32_uia_window",
                "Fotocamera già chiusa: nessuna finestra o processo Fotocamera attivo sul PC.");
        }

        if (!alreadyPolicyApproved)
        {
            PolicyEvaluation eval = await ConfirmWithPolicyAsync(
                "os_close_camera",
                "Chiusura applicazione 'Fotocamera' (fotocamera): interrompe l'uso della webcam.",
                ToolRiskLevel.DestructiveOrAdmin,
                new { app_key = "fotocamera", display_name = "Fotocamera" },
                cancellationToken).ConfigureAwait(false);

            if (!eval.IsPermitted)
            {
                Audit("app", "close_camera", triggerSource, ToolRiskLevel.DestructiveOrAdmin, eval.Decision.ToString(), HashTarget("fotocamera"), false, false, "none", eval.ReasonCode);
                return new OsCameraCloseResult(false, eval.Decision.ToString(), true, IsWindowsCameraRunning(), "none", eval.UserFacingMessage);
            }
        }

        if (IsKillSwitchEngaged())
        {
            Audit("app", "close_camera", triggerSource, ToolRiskLevel.ReversibleWrite, "BlockedKillSwitch", HashTarget("fotocamera"), false, false, "none", "KillSwitchAfterConfirm");
            return new OsCameraCloseResult(false, "BlockedKillSwitch", true, IsWindowsCameraRunning(), "none",
                "Chiusura Fotocamera bloccata dallo Stop emergenza.");
        }

        string officialApi = "win32_wm_close";
        bool closeRequested = false;
        string? failureDetail = null;
        try
        {
            foreach (OsWindowSnapshot window in cameraWindows)
            {
                if (window.ProcessId == _currentProcessId)
                {
                    continue;
                }

                OsWindowBackendActionResult res = _windowBackend.PerformWindowAction(window.WindowHandle, OsWindowAction.Close);
                officialApi = res.OfficialApiUsed;
                closeRequested |= res.IsSuccess;
                if (!res.IsSuccess)
                {
                    failureDetail = res.Message;
                }
            }

            if (!closeRequested && processRunning)
            {
                OsWindowBackendActionResult res = _windowBackend.CloseProcessMainWindows(OsCameraWindowMatcher.CameraProcessName);
                officialApi = res.OfficialApiUsed;
                closeRequested = res.IsSuccess;
                if (!res.IsSuccess)
                {
                    failureDetail = res.Message;
                }
            }
        }
        catch (Exception ex)
        {
            failureDetail = ex.GetType().Name;
        }

        if (!closeRequested)
        {
            Audit("app", "close_camera", triggerSource, ToolRiskLevel.ReversibleWrite, "CloseFailed", HashTarget("fotocamera"), false, false, officialApi, "CloseFailed");
            return new OsCameraCloseResult(false, "CloseFailed", true, IsWindowsCameraRunning(), officialApi,
                $"Chiusura Fotocamera fallita: {RedactText(failureDetail ?? "richiesta di chiusura non accettata", 180)}. Nessun altro processo è stato chiuso.");
        }

        // Verifica esito reale: finestra sparita (e processo uscito, o in
        // chiusura/sospensione UWP dichiarata onestamente).
        for (int attempt = 0; attempt < 15; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            bool windowGone = _windowBackend.FindCameraWindows().Count == 0;
            bool processGone = !_windowBackend.IsProcessRunning(OsCameraWindowMatcher.CameraProcessName);
            if (windowGone && processGone)
            {
                Audit("app", "close_camera", triggerSource, ToolRiskLevel.ReversibleWrite, "Succeeded", HashTarget("fotocamera"), false, false, officialApi, "Succeeded");
                return new OsCameraCloseResult(true, "Succeeded", true, false, officialApi,
                    "Fotocamera chiusa. Nessuna foto scattata, salvata o inviata.");
            }

            if (windowGone && attempt >= 9)
            {
                Audit("app", "close_camera", triggerSource, ToolRiskLevel.ReversibleWrite, "ClosedWindowProcessLingering", HashTarget("fotocamera"), false, false, officialApi, "ClosedWindowProcessLingering");
                return new OsCameraCloseResult(true, "ClosedWindowProcessLingering", true, true, officialApi,
                    "Finestra Fotocamera chiusa; il processo Windows resta in chiusura/sospensione per qualche secondo. Nessuna foto scattata, salvata o inviata.");
            }

            await Task.Delay(200, cancellationToken).ConfigureAwait(false);
        }

        Audit("app", "close_camera", triggerSource, ToolRiskLevel.ReversibleWrite, "CloseFailed", HashTarget("fotocamera"), false, false, officialApi, "StillRunningAfterClose");
        return new OsCameraCloseResult(false, "CloseFailed", true, true, officialApi,
            "Chiusura Fotocamera fallita: la finestra risulta ancora aperta dopo la richiesta. Nessun altro processo è stato chiuso; chiudila dal PC se resta bloccata.");
    }

    public bool CloseRequiresConfirmation(long? windowHandle, string? targetQuery, out bool hadUnsavedChanges, out string reason)
    {
        hadUnsavedChanges = false;
        reason = "CleanAllowlistedClose";
        OsWindowSnapshot? target = ResolveWindowTarget(windowHandle, targetQuery);
        if (target is null)
        {
            return false;
        }

        if (target.HasUnsavedChanges)
        {
            hadUnsavedChanges = true;
            reason = "UnsavedChangesDetected";
            return true;
        }

        if (!OsAppCatalog.IsProcessAllowlisted(target.ProcessName))
        {
            reason = "CloseNonAllowlistedApp";
            return true;
        }

        return false;
    }

    public async Task<OsWindowActionResult> PerformWindowActionAsync(
        OsWindowAction action,
        long? windowHandle = null,
        string? targetQuery = null,
        long? secondaryWindowHandle = null,
        string? secondaryQuery = null,
        string triggerSource = "chat",
        bool alreadyPolicyApproved = false,
        CancellationToken cancellationToken = default)
    {
        if (IsKillSwitchEngaged())
        {
            Audit("window", action.ToString(), triggerSource, ToolRiskLevel.ReversibleWrite, "BlockedKillSwitch", null, false, false, "none", "KillSwitchActive");
            return new OsWindowActionResult(false, "BlockedKillSwitch", action, null, null, false, false, "none", "Operazione finestra bloccata dallo Stop emergenza.");
        }

        cancellationToken.ThrowIfCancellationRequested();

        OsWindowSnapshot? target = ResolveWindowTarget(windowHandle, targetQuery);
        if (target is null)
        {
            Audit("window", action.ToString(), triggerSource, ToolRiskLevel.ReversibleWrite, "NotFound", HashTarget(targetQuery), false, false, "win32_uia_window", "WindowNotFound");
            return new OsWindowActionResult(false, "NotFound", action, null, null, false, false, "win32_uia_window",
                $"Non ho trovato una finestra aperta corrispondente a '{RedactText(targetQuery ?? windowHandle?.ToString() ?? string.Empty, 60)}'.");
        }

        OsWindowSnapshot safeTarget = SanitizeWindowSnapshot(target);

        // Anti-self-window guard: never close or hijack Grail's own window.
        if (target.ProcessId == _currentProcessId)
        {
            Audit("window", action.ToString(), triggerSource, ToolRiskLevel.ReversibleWrite, "BlockedSelfWindow", HashTarget(target.ProcessName), false, false, "win32_uia_window", "SelfWindowProtected");
            return new OsWindowActionResult(false, "BlockedSelfWindow", action, safeTarget, null, false, false, "win32_uia_window",
                "Operazione bloccata sulla finestra stessa di Grail per sicurezza.");
        }

        OsWindowSnapshot? secondary = null;
        OsWindowSnapshot? safeSecondary = null;
        if (action == OsWindowAction.SnapSideBySide)
        {
            secondary = ResolveWindowTarget(secondaryWindowHandle, secondaryQuery, excludeHandle: target.WindowHandle);
            if (secondary is null)
            {
                Audit("window", action.ToString(), triggerSource, ToolRiskLevel.ReversibleWrite, "NotFound", HashTarget(secondaryQuery), false, false, "win32_uia_window", "SecondaryWindowNotFound");
                return new OsWindowActionResult(false, "NotFound", action, safeTarget, null, false, false, "win32_uia_window",
                    $"Non ho trovato la seconda finestra '{RedactText(secondaryQuery ?? secondaryWindowHandle?.ToString() ?? string.Empty, 60)}' da affiancare.");
            }

            if (secondary.ProcessId == _currentProcessId)
            {
                Audit("window", action.ToString(), triggerSource, ToolRiskLevel.ReversibleWrite, "BlockedSelfWindow", HashTarget(secondary.ProcessName), false, false, "win32_uia_window", "SecondarySelfWindow");
                return new OsWindowActionResult(false, "BlockedSelfWindow", action, safeTarget, SanitizeWindowSnapshot(secondary), false, false, "win32_uia_window",
                    "Non posso affiancare o manipolare la finestra stessa di Grail.");
            }

            safeSecondary = SanitizeWindowSnapshot(secondary);
        }

        bool requiredConfirmation = false;
        bool hadUnsavedWarning = false;

        if (action == OsWindowAction.Close)
        {
            string procKey = NormalizeProcessKey(target.ProcessName);
            if (OsCopilotDefaults.ProtectedSystemProcesses.Contains(procKey) ||
                (procKey.Equals("explorer", StringComparison.OrdinalIgnoreCase) && string.Equals(target.ClassName, "Progman", StringComparison.OrdinalIgnoreCase)))
            {
                Audit("window", "Close", triggerSource, ToolRiskLevel.DestructiveOrAdmin, "BlockedProtectedProcess", HashTarget(procKey), false, false, "win32_uia_window", "ProtectedSystemProcess");
                return new OsWindowActionResult(false, "BlockedProtectedProcess", action, safeTarget, null, false, false, "win32_uia_window",
                    $"Impossibile chiudere '{safeTarget.ProcessName}': è un processo di sistema protetto.");
            }

            bool allowlisted = OsAppCatalog.IsProcessAllowlisted(target.ProcessName);
            hadUnsavedWarning = target.HasUnsavedChanges;
            requiredConfirmation = hadUnsavedWarning || !allowlisted;

            if (requiredConfirmation && !alreadyPolicyApproved)
            {
                string confirmDesc = hadUnsavedWarning
                    ? $"ATTENZIONE: la finestra '{safeTarget.Title}' ({safeTarget.ProcessName}) sembra avere dati non salvati ({safeTarget.UnsavedReason ?? "modifiche pendenti"}). Confermi la chiusura?"
                    : $"Chiusura finestra '{safeTarget.Title}' ({safeTarget.ProcessName}) non presente nella lista rapida di chiusura.";

                PolicyEvaluation eval = await ConfirmWithPolicyAsync(
                    "os_window_action",
                    confirmDesc,
                    ToolRiskLevel.DestructiveOrAdmin,
                    new
                    {
                        action = "close",
                        process = safeTarget.ProcessName,
                        title = safeTarget.Title,
                        has_unsaved_changes = hadUnsavedWarning,
                        unsaved_reason = safeTarget.UnsavedReason
                    },
                    cancellationToken).ConfigureAwait(false);

                if (!eval.IsPermitted)
                {
                    Audit("window", "Close", triggerSource, ToolRiskLevel.DestructiveOrAdmin, eval.Decision.ToString(), HashTarget(safeTarget.ProcessName), hadUnsavedWarning, false, "win32_uia_window", eval.ReasonCode);
                    return new OsWindowActionResult(false, eval.Decision.ToString(), action, safeTarget, null, true, hadUnsavedWarning, "win32_uia_window", eval.UserFacingMessage);
                }
            }
        }

        if (IsKillSwitchEngaged())
        {
            Audit("window", action.ToString(), triggerSource, ToolRiskLevel.ReversibleWrite, "BlockedKillSwitch", HashTarget(safeTarget.ProcessName), hadUnsavedWarning, false, "none", "KillSwitchAfterConfirm");
            return new OsWindowActionResult(false, "BlockedKillSwitch", action, safeTarget, safeSecondary, requiredConfirmation, hadUnsavedWarning, "none", "Operazione finestra bloccata dallo Stop emergenza.");
        }

        try
        {
            OsWindowBackendActionResult res = _windowBackend.PerformWindowAction(target.WindowHandle, action, secondary?.WindowHandle);
            string outcome = res.IsSuccess ? "Succeeded" : "FailedBackendError";
            Audit(
                "window",
                action.ToString(),
                triggerSource,
                requiredConfirmation ? ToolRiskLevel.DestructiveOrAdmin : ToolRiskLevel.ReversibleWrite,
                outcome,
                HashTarget(safeTarget.ProcessName),
                hadUnsavedWarning,
                false,
                res.OfficialApiUsed,
                outcome);

            return new OsWindowActionResult(
                res.IsSuccess,
                outcome,
                action,
                safeTarget,
                safeSecondary,
                requiredConfirmation,
                hadUnsavedWarning,
                res.OfficialApiUsed,
                RedactText(res.Message, 240));
        }
        catch (Exception ex)
        {
            Audit("window", action.ToString(), triggerSource, ToolRiskLevel.ReversibleWrite, "FailedBackendError", HashTarget(safeTarget.ProcessName), hadUnsavedWarning, false, "win32_uia_window", ex.GetType().Name);
            return new OsWindowActionResult(false, "FailedBackendError", action, safeTarget, safeSecondary, requiredConfirmation, hadUnsavedWarning, "win32_uia_window",
                $"Errore gestione finestra ({ex.GetType().Name}).");
        }
    }

    // -------------------------------------------------------------------------
    // 3. Natural File Operations (Authorized folders + Task 37 rules + Task 33 Undo)
    // -------------------------------------------------------------------------

    public OsFileActionResult OpenAuthorizedFile(
        string? pathOrQuery,
        string triggerSource = "chat",
        string? conversationId = null,
        bool useLastReferencedIfEmpty = false)
    {
        if (IsKillSwitchEngaged())
        {
            Audit("file", "open_file", triggerSource, ToolRiskLevel.ReversibleWrite, "BlockedKillSwitch", null, false, false, "none", "KillSwitchActive");
            return FailFile("open_file", "BlockedKillSwitch", "Apertura file bloccata dallo Stop emergenza.");
        }

        if (!TryResolveExistingFile(pathOrQuery, conversationId, useLastReferencedIfEmpty, out string? canonical, out string? display, out List<string>? candidates, out string? failOutcome, out string? failMsg))
        {
            Audit("file", "open_file", triggerSource, ToolRiskLevel.ReversibleWrite, failOutcome!, HashTarget(pathOrQuery), false, false, "none", failOutcome!);
            return new OsFileActionResult(false, failOutcome!, "open_file", null, null, false, false, false, null, candidates, "none", failMsg!);
        }

        if (!IsSafeOpenableExtension(canonical!, out string extError))
        {
            Audit("file", "open_file", triggerSource, ToolRiskLevel.ReversibleWrite, "BlockedUnsafeExtension", HashTarget(canonical), false, false, "none", "UnsafeExtension");
            return FailFile("open_file", "BlockedUnsafeExtension", extError);
        }

        try
        {
            OsFileOpenBackendResult opened = _fileOpenerBackend.OpenDocumentFile(canonical!);
            if (opened.IsSuccess)
            {
                RememberReferencedFile(conversationId, canonical!);
            }

            string outcome = opened.IsSuccess ? "Succeeded" : "FailedBackendError";
            Audit("file", "open_file", triggerSource, ToolRiskLevel.ReversibleWrite, outcome, HashTarget(canonical), false, false, opened.OfficialApiUsed, outcome);
            return new OsFileActionResult(
                opened.IsSuccess,
                outcome,
                "open_file",
                display,
                null,
                false,
                opened.IsSuccess,
                false,
                null,
                null,
                opened.OfficialApiUsed,
                opened.IsSuccess ? $"File aperto: `{display}`." : RedactText(opened.Message, 220));
        }
        catch (Exception ex)
        {
            Audit("file", "open_file", triggerSource, ToolRiskLevel.ReversibleWrite, "FailedBackendError", HashTarget(canonical), false, false, "win32_shellexecute", ex.GetType().Name);
            return FailFile("open_file", "FailedBackendError", $"Impossibile aprire il file ({ex.GetType().Name}).");
        }
    }

    public OsFileActionResult SearchAndOpenFile(
        string query,
        string? folder = null,
        bool openFirst = true,
        string triggerSource = "chat",
        string? conversationId = null)
    {
        if (IsKillSwitchEngaged())
        {
            Audit("file", "search_and_open", triggerSource, ToolRiskLevel.ReversibleWrite, "BlockedKillSwitch", null, false, false, "none", "KillSwitchActive");
            return FailFile("search_and_open", "BlockedKillSwitch", "Ricerca file bloccata dallo Stop emergenza.");
        }

        FileSearchResult search = _fileNavigation.SearchFiles(query, folder, maxEntries: 15);
        if (!search.IsSuccess)
        {
            Audit("file", "search_and_open", triggerSource, ToolRiskLevel.ReadOnly, search.Outcome.ToString(), HashTarget(query), false, false, "file_navigation", search.Outcome.ToString());
            return FailFile("search_and_open", search.Outcome.ToString(), search.ErrorMessage ?? "Ricerca non riuscita.");
        }

        List<FileSystemEntryInfo> fileMatches = search.Matches
            .Where(m => string.Equals(m.Kind, "file", StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (fileMatches.Count == 0)
        {
            Audit("file", "search_and_open", triggerSource, ToolRiskLevel.ReadOnly, "NotFound", HashTarget(query), false, false, "file_navigation", "NoMatches");
            return FailFile("search_and_open", "NotFound", $"Nessun file trovato per '{RedactText(query, 60)}' nelle cartelle autorizzate.");
        }

        // If exact filename match exists, prioritize it.
        FileSystemEntryInfo? exact = fileMatches.FirstOrDefault(m =>
            string.Equals(m.Name, query.Trim(), StringComparison.OrdinalIgnoreCase) ||
            string.Equals(Path.GetFileNameWithoutExtension(m.Name), query.Trim(), StringComparison.OrdinalIgnoreCase));

        if (exact is null && fileMatches.Count > 1 && !openFirst)
        {
            var cands = fileMatches.Take(8).Select(m => m.DisplayPath).ToList();
            Audit("file", "search_and_open", triggerSource, ToolRiskLevel.ReadOnly, "Ambiguous", HashTarget(query), false, false, "file_navigation", $"count={fileMatches.Count}");
            return new OsFileActionResult(
                false,
                "Ambiguous",
                "search_and_open",
                null,
                null,
                false,
                false,
                false,
                null,
                cands,
                "file_navigation",
                $"Ho trovato {fileMatches.Count} file corrispondenti a '{RedactText(query, 60)}'. Dimmi quale vuoi aprire:\n" +
                string.Join('\n', cands.Select(c => $"- `{c}`")));
        }

        FileSystemEntryInfo chosen = exact ?? fileMatches[0];
        OsFileActionResult openRes = OpenAuthorizedFile(chosen.DisplayPath, triggerSource, conversationId);
        if (!openRes.IsSuccess)
        {
            return openRes;
        }

        string extraNote = fileMatches.Count > 1
            ? $" (trovati {fileMatches.Count} risultati, aperto il più pertinente)"
            : string.Empty;
        return openRes with
        {
            Operation = "search_and_open",
            Message = $"File trovato e aperto: `{openRes.DisplayPath}`{extraNote}.",
            CandidateDisplayPaths = fileMatches.Count > 1 ? fileMatches.Take(5).Select(m => m.DisplayPath).ToList() : null
        };
    }

    public OsFileActionResult WriteOrAppendNaturalFile(
        string? pathOrQuery,
        OsFileWriteMode mode,
        string text,
        bool openAfter = false,
        bool previewOnly = false,
        string? folderHint = null,
        string triggerSource = "chat",
        string? conversationId = null,
        string? undoRunId = null,
        bool useLastReferencedIfEmpty = false,
        bool alreadyConfirmed = false,
        bool captureInternalUndo = true)
    {
        if (IsKillSwitchEngaged())
        {
            Audit("file", $"file_{mode}", triggerSource, ToolRiskLevel.ReversibleWrite, "BlockedKillSwitch", null, false, false, "none", "KillSwitchActive");
            return FailFile($"file_{mode}", "BlockedKillSwitch", "Modifica file bloccata dallo Stop emergenza.");
        }

        text ??= string.Empty;
        if (text.Length > OsCopilotDefaults.MaxNaturalWriteChars)
        {
            Audit("file", $"file_{mode}", triggerSource, ToolRiskLevel.ReversibleWrite, "BlockedInvalidArguments", null, false, false, "none", "TextTooLarge");
            return FailFile($"file_{mode}", "BlockedInvalidArguments", $"Testo troppo lungo (massimo {OsCopilotDefaults.MaxNaturalWriteChars} caratteri).");
        }

        string? canonical;
        string? display;
        bool existedBefore;

        if (mode == OsFileWriteMode.Create)
        {
            if (!TryResolveCreateTarget(pathOrQuery, folderHint, out canonical, out display, out string? errOutcome, out string? errMsg))
            {
                Audit("file", "file_create", triggerSource, ToolRiskLevel.ReversibleWrite, errOutcome!, HashTarget(pathOrQuery), false, false, "none", errOutcome!);
                return FailFile("file_create", errOutcome!, errMsg!);
            }

            existedBefore = File.Exists(canonical!);
            if (existedBefore)
            {
                Audit("file", "file_create", triggerSource, ToolRiskLevel.ReversibleWrite, "BlockedInvalidArguments", HashTarget(canonical), false, false, "none", "AlreadyExists");
                return FailFile("file_create", "BlockedInvalidArguments", $"Il file `{display}` esiste già. Chiedimi di aggiungerci testo o sovrascriverlo se vuoi modificarlo.");
            }
        }
        else
        {
            if (!TryResolveExistingFile(pathOrQuery, conversationId, useLastReferencedIfEmpty, out canonical, out display, out List<string>? cands, out string? errOutcome, out string? errMsg))
            {
                Audit("file", $"file_{mode}", triggerSource, ToolRiskLevel.ReversibleWrite, errOutcome!, HashTarget(pathOrQuery), false, false, "none", errOutcome!);
                return new OsFileActionResult(false, errOutcome!, $"file_{mode}", null, null, false, false, false, null, cands, "none", errMsg!);
            }

            existedBefore = File.Exists(canonical!);
        }

        if (!IsSafeOpenableExtension(canonical!, out string extErr))
        {
            Audit("file", $"file_{mode}", triggerSource, ToolRiskLevel.ReversibleWrite, "BlockedUnsafeExtension", HashTarget(canonical), false, false, "none", "UnsafeExtension");
            return FailFile($"file_{mode}", "BlockedUnsafeExtension", extErr);
        }

        // Enforce Task 37 folder rules!
        FolderAccessLevel folderLevel = EvaluateFolderWriteLevel(canonical!);
        if (folderLevel == FolderAccessLevel.ReadOnly)
        {
            Audit("file", $"file_{mode}", triggerSource, ToolRiskLevel.ReversibleWrite, "BlockedReadOnlyFolder", HashTarget(canonical), false, false, "safe_autonomy", "FolderRuleReadOnly");
            return FailFile($"file_{mode}", "BlockedReadOnlyFolder",
                "La cartella è impostata in **sola lettura** (regole cartella Task 37). Abilita la scrittura in **Impostazioni → 13. Autonomia sicura** oppure concedi un permesso temporaneo.");
        }

        // Read current content if existing so we can build a clean preview & compute final content for append.
        string existingText = string.Empty;
        if (existedBefore)
        {
            ReadFileResult read = _fileOperations.ReadTextFile(canonical, FileOperationsDefaults.HardReadMaxChars, 0);
            if (!read.IsSuccess)
            {
                Audit("file", $"file_{mode}", triggerSource, ToolRiskLevel.ReversibleWrite, read.Outcome.ToString(), HashTarget(canonical), false, false, "file_ops", read.Outcome.ToString());
                return FailFile($"file_{mode}", read.Outcome.ToString(), read.ErrorMessage ?? "Impossibile leggere il file prima della modifica.");
            }

            existingText = read.Content ?? string.Empty;
        }

        string finalContent = mode switch
        {
            OsFileWriteMode.Append => ComputeAppendedContent(existingText, text),
            _ => text
        };

        bool requiresConfirmation = folderLevel == FolderAccessLevel.WriteWithConfirmation && !alreadyConfirmed && !HasActiveFolderLease(canonical!);
        DateTimeOffset now = _time.GetUtcNow();
        var preview = new OsFileEditPreview(
            ProposalId: "fedit_" + Guid.NewGuid().ToString("N")[..10],
            ConversationId: conversationId ?? string.Empty,
            Mode: mode,
            DisplayPath: display!,
            CanonicalPath: canonical!,
            ExistedBefore: existedBefore,
            RawTextToApply: text,
            TextToApplyRedacted: RedactSnippet(text),
            BeforeSnippetRedacted: existedBefore ? RedactSnippet(TakeTail(existingText, OsCopilotDefaults.MaxSnippetChars)) : "(nuovo file)",
            AfterSnippetRedacted: RedactSnippet(TakeTail(finalContent, OsCopilotDefaults.MaxSnippetChars)),
            OpenAfterWrite: openAfter,
            RequiresConfirmation: requiresConfirmation,
            CreatedUtc: now,
            ExpiresUtc: now.AddMinutes(OsCopilotDefaults.PendingPreviewTtlMinutes));

        if (previewOnly || requiresConfirmation)
        {
            if (!string.IsNullOrWhiteSpace(conversationId))
            {
                _pendingPreviewsByConversation[conversationId] = preview;
            }

            Audit("file", $"file_{mode}_preview", triggerSource, ToolRiskLevel.ReversibleWrite, "PreviewAwaitingConfirmation", HashTarget(canonical), false, false, "file_ops", requiresConfirmation ? "WriteWithConfirmation" : "PreviewOnly");
            string previewMsg = FormatPreviewReply(preview);
            return new OsFileActionResult(
                true,
                "PreviewAwaitingConfirmation",
                $"file_{mode}",
                display,
                null,
                false,
                false,
                PendingConfirmation: true,
                Preview: preview,
                CandidateDisplayPaths: null,
                OfficialApiUsed: "file_ops_preview",
                Message: previewMsg);
        }

        return ExecuteVerifiedFileWrite(preview, finalContent, triggerSource, undoRunId, captureInternalUndo);
    }

    public OsFileActionResult ConfirmPendingFileEdit(
        string conversationId,
        string triggerSource = "chat",
        string? undoRunId = null)
    {
        if (IsKillSwitchEngaged())
        {
            Audit("file", "confirm_file_edit", triggerSource, ToolRiskLevel.ReversibleWrite, "BlockedKillSwitch", null, false, false, "none", "KillSwitchActive");
            return FailFile("confirm_file_edit", "BlockedKillSwitch", "Conferma bloccata dallo Stop emergenza.");
        }

        OsFileEditPreview? pending = GetPendingPreview(conversationId);
        if (pending is null)
        {
            return FailFile("confirm_file_edit", "NotFound", "Non c'è nessuna modifica file in attesa di conferma (o l'anteprima è scaduta).");
        }

        _pendingPreviewsByConversation.TryRemove(conversationId, out _);

        // Re-validate path and Task 37 rule at execution time (fail-closed).
        FolderAccessLevel level = EvaluateFolderWriteLevel(pending.CanonicalPath);
        if (level == FolderAccessLevel.ReadOnly)
        {
            Audit("file", "confirm_file_edit", triggerSource, ToolRiskLevel.ReversibleWrite, "BlockedReadOnlyFolder", HashTarget(pending.CanonicalPath), false, false, "safe_autonomy", "FolderRuleReadOnly");
            return FailFile("confirm_file_edit", "BlockedReadOnlyFolder", "La cartella è tornata in sola lettura: modifica annullata.");
        }

        string existingText = string.Empty;
        if (pending.Mode == OsFileWriteMode.Append && File.Exists(pending.CanonicalPath))
        {
            ReadFileResult read = _fileOperations.ReadTextFile(pending.CanonicalPath, FileOperationsDefaults.HardReadMaxChars, 0);
            if (!read.IsSuccess)
            {
                return FailFile("confirm_file_edit", read.Outcome.ToString(), read.ErrorMessage ?? "Impossibile rileggere il file.");
            }

            existingText = read.Content ?? string.Empty;
        }

        string finalContent = pending.Mode == OsFileWriteMode.Append
            ? ComputeAppendedContent(existingText, pending.RawTextToApply)
            : pending.RawTextToApply;

        return ExecuteVerifiedFileWrite(pending, finalContent, triggerSource, undoRunId);
    }

    public OsFileActionResult CancelPendingFileEdit(string conversationId, string triggerSource = "chat")
    {
        if (_pendingPreviewsByConversation.TryRemove(conversationId, out OsFileEditPreview? removed))
        {
            Audit("file", "cancel_file_edit", triggerSource, ToolRiskLevel.ReadOnly, "CancelledByUser", HashTarget(removed.CanonicalPath), false, false, "file_ops", "UserCancelled");
            return new OsFileActionResult(true, "CancelledByUser", "cancel_file_edit", removed.DisplayPath, null, false, false, false, null, null, "file_ops",
                $"Modifica annullata. Il file `{removed.DisplayPath}` non è stato toccato.");
        }

        return FailFile("cancel_file_edit", "NotFound", "Non c'è nessuna modifica file in attesa da annullare.");
    }

    public async Task<OsFileActionResult> RenameNaturalFileAsync(
        string pathOrQuery,
        string newName,
        string triggerSource = "chat",
        string? conversationId = null,
        string? undoRunId = null,
        bool alreadyConfirmed = false,
        CancellationToken cancellationToken = default)
    {
        if (IsKillSwitchEngaged())
        {
            Audit("file", "rename_file", triggerSource, ToolRiskLevel.ReversibleWrite, "BlockedKillSwitch", null, false, false, "none", "KillSwitchActive");
            return FailFile("rename_file", "BlockedKillSwitch", "Rinomina bloccata dallo Stop emergenza.");
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (!TryResolveExistingFile(pathOrQuery, conversationId, false, out string? canonical, out string? display, out List<string>? cands, out string? errOutcome, out string? errMsg))
        {
            Audit("file", "rename_file", triggerSource, ToolRiskLevel.ReversibleWrite, errOutcome!, HashTarget(pathOrQuery), false, false, "none", errOutcome!);
            return new OsFileActionResult(false, errOutcome!, "rename_file", null, null, false, false, false, null, cands, "none", errMsg!);
        }

        string cleanNewName = (newName ?? string.Empty).Trim();
        if (!IsSafeOpenableExtension(cleanNewName, out string extErr))
        {
            Audit("file", "rename_file", triggerSource, ToolRiskLevel.ReversibleWrite, "BlockedUnsafeExtension", HashTarget(canonical), false, false, "none", "UnsafeNewExtension");
            return FailFile("rename_file", "BlockedUnsafeExtension", extErr);
        }

        FolderAccessLevel level = EvaluateFolderWriteLevel(canonical!);
        if (level == FolderAccessLevel.ReadOnly)
        {
            Audit("file", "rename_file", triggerSource, ToolRiskLevel.ReversibleWrite, "BlockedReadOnlyFolder", HashTarget(canonical), false, false, "safe_autonomy", "FolderRuleReadOnly");
            return FailFile("rename_file", "BlockedReadOnlyFolder", "La cartella è impostata in sola lettura (regole cartella Task 37).");
        }

        if (level == FolderAccessLevel.WriteWithConfirmation && !alreadyConfirmed && !HasActiveFolderLease(canonical!))
        {
            PolicyEvaluation eval = await ConfirmWithPolicyAsync(
                "rename_file",
                $"Rinomina file '{Path.GetFileName(canonical)}' in '{cleanNewName}' (annullabile con Undo).",
                ToolRiskLevel.ReversibleWrite,
                new { path = display, new_name = cleanNewName },
                cancellationToken).ConfigureAwait(false);
            if (!eval.IsPermitted)
            {
                Audit("file", "rename_file", triggerSource, ToolRiskLevel.ReversibleWrite, eval.Decision.ToString(), HashTarget(canonical), false, false, "file_ops", eval.ReasonCode);
                return FailFile("rename_file", eval.Decision.ToString(), eval.UserFacingMessage);
            }
        }

        string effectiveRunId = string.IsNullOrWhiteSpace(undoRunId) ? "os_" + Guid.NewGuid().ToString("N")[..10] : undoRunId;
        string? parentDir = Path.GetDirectoryName(canonical!);
        string destCanonical = string.IsNullOrEmpty(parentDir) ? cleanNewName : Path.Combine(parentDir, cleanNewName);

        string? srcUndoEntry = _undoService?.CaptureFileBeforeWrite(effectiveRunId, "rename_file", canonical!);
        string? dstUndoEntry = _undoService?.CaptureFileBeforeWrite(effectiveRunId, "rename_file", destCanonical);

        FileMutationResult renamed = _fileOperations.RenameFile(canonical, cleanNewName, overwrite: false);
        if (!renamed.IsSuccess)
        {
            Audit("file", "rename_file", triggerSource, ToolRiskLevel.ReversibleWrite, renamed.Outcome.ToString(), HashTarget(canonical), false, false, "file_ops", renamed.Outcome.ToString());
            return FailFile("rename_file", renamed.Outcome.ToString(), renamed.Message);
        }

        if (srcUndoEntry is not null) _undoService?.RecordFileAfterWrite(effectiveRunId, srcUndoEntry, canonical!);
        if (dstUndoEntry is not null) _undoService?.RecordFileAfterWrite(effectiveRunId, dstUndoEntry, destCanonical);
        RememberReferencedFile(conversationId, destCanonical);

        bool undoCaptured = srcUndoEntry is not null || dstUndoEntry is not null;
        Audit("file", "rename_file", triggerSource, ToolRiskLevel.ReversibleWrite, "Succeeded", HashTarget(destCanonical), false, undoCaptured, "file_ops_undo", "Renamed");

        string undoNote = undoCaptured ? " Puoi annullare la modifica con **Annulla ultima azione**." : string.Empty;
        return new OsFileActionResult(
            true,
            "Succeeded",
            "rename_file",
            renamed.DestinationDisplayPath ?? display,
            undoCaptured ? effectiveRunId : null,
            undoCaptured,
            false,
            false,
            null,
            null,
            "file_ops_undo",
            $"File rinominato in `{renamed.DestinationDisplayPath}`.{undoNote}");
    }

    // -------------------------------------------------------------------------
    // 4. Natural Command Orchestrator (Voice & Chat -> Timeline + Stop + Undo + KillSwitch)
    // -------------------------------------------------------------------------

    public async Task<OsCopilotNaturalCommandResult> TryHandleNaturalCommandAsync(
        string conversationId,
        string userMessage,
        string runId,
        Action<AgentRunSnapshot>? onTimelineProgress = null,
        string triggerSource = "chat",
        bool readOnlyOnly = false,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(userMessage))
        {
            return OsCopilotNaturalCommandResult.NotMatched;
        }

        // Handle short "conferma" / "annulla" ONLY when a pending file preview exists for this conversation.
        string trimmed = userMessage.Trim();
        bool hasPending = GetPendingPreview(conversationId) is not null;
        OsNaturalCommandMatch match;
        if (hasPending && (trimmed.Equals("conferma", StringComparison.OrdinalIgnoreCase) || trimmed.Equals("sì", StringComparison.OrdinalIgnoreCase) || trimmed.Equals("si", StringComparison.OrdinalIgnoreCase)))
        {
            match = new OsNaturalCommandMatch(OsNaturalCommandKind.ConfirmPendingFileEdit);
        }
        else if (hasPending && (trimmed.Equals("annulla", StringComparison.OrdinalIgnoreCase) || trimmed.Equals("no", StringComparison.OrdinalIgnoreCase)))
        {
            match = new OsNaturalCommandMatch(OsNaturalCommandKind.CancelPendingFileEdit);
        }
        else
        {
            match = OsCopilotCommandDetector.Detect(userMessage);
        }

        if (match.Kind == OsNaturalCommandKind.None)
        {
            return OsCopilotNaturalCommandResult.NotMatched;
        }

        if (readOnlyOnly && !IsReadOnlyNaturalMatch(match))
        {
            return OsCopilotNaturalCommandResult.NotMatched;
        }

        var sw = Stopwatch.StartNew();
        string effectiveRunId = string.IsNullOrWhiteSpace(runId) ? "os_" + Guid.NewGuid().ToString("N")[..10] : runId;
        string stepTool = MapStepToolName(match);
        string stepTarget = RedactText(match.Target ?? match.MediaAction.ToString(), 48);

        var runningStep = new AgentStepRecord(1, stepTool, stepTarget, AgentStepStatus.Running, 0, "In corso…");
        onTimelineProgress?.Invoke(new AgentRunSnapshot(
            RunId: effectiveRunId,
            ConversationId: conversationId,
            Mode: AgentRunMode.Normal,
            Status: AgentRunStatus.Running,
            StepCount: 1,
            MaxSteps: 1,
            ElapsedMs: 0,
            Steps: [runningStep],
            StatusMessage: $"Eseguo: {AgentPlanDetector.FormatReadableToolName(stepTool)}…"));

        try
        {
            cancellationToken.ThrowIfCancellationRequested();

            string reply;
            bool ok;
            bool isUndoable = false;
            string? undoGroupId = null;
            AgentStepStatus finalStepStatus;

            switch (match.Kind)
            {
                case OsNaturalCommandKind.MediaAction:
                {
                    OsMediaResult m = await ExecuteMediaActionAsync(match.MediaAction, match.VolumePercent, match.VolumeStep, triggerSource, cancellationToken).ConfigureAwait(false);
                    ok = m.IsSuccess;
                    reply = m.Message;
                    finalStepStatus = MapStepStatus(m.IsSuccess, m.Outcome);
                    break;
                }

                case OsNaturalCommandKind.ListWindows:
                {
                    OsWindowListResult list = ListWindows(null, OsCopilotDefaults.DefaultMaxWindows, triggerSource);
                    ok = list.IsSuccess;
                    reply = list.IsSuccess ? FormatWindowListReply(list) : list.Message;
                    finalStepStatus = MapStepStatus(list.IsSuccess, list.Outcome);
                    break;
                }

                case OsNaturalCommandKind.OpenApp:
                {
                    OsAppLaunchResult app = await OpenAppAsync(match.Target!, triggerSource, alreadyPolicyApproved: false, cancellationToken).ConfigureAwait(false);
                    ok = app.IsSuccess;
                    reply = app.Message;
                    finalStepStatus = MapStepStatus(app.IsSuccess, app.Outcome);
                    break;
                }

                case OsNaturalCommandKind.WindowAction:
                {
                    OsWindowActionResult win = await PerformWindowActionAsync(
                        match.WindowAction,
                        windowHandle: null,
                        targetQuery: match.Target,
                        secondaryWindowHandle: null,
                        secondaryQuery: match.SecondaryTarget,
                        triggerSource: triggerSource,
                        alreadyPolicyApproved: false,
                        cancellationToken: cancellationToken).ConfigureAwait(false);
                    ok = win.IsSuccess;
                    reply = win.Message;
                    finalStepStatus = MapStepStatus(win.IsSuccess, win.Outcome);
                    break;
                }

                case OsNaturalCommandKind.OpenFile:
                {
                    OsFileActionResult f = OpenAuthorizedFile(match.Target, triggerSource, conversationId, match.UseLastReferencedFile);
                    ok = f.IsSuccess;
                    reply = f.Message;
                    finalStepStatus = MapStepStatus(f.IsSuccess, f.Outcome);
                    break;
                }

                case OsNaturalCommandKind.SearchAndOpenFile:
                {
                    OsFileActionResult f = SearchAndOpenFile(match.Target!, match.FolderHint, openFirst: false, triggerSource, conversationId);
                    ok = f.IsSuccess;
                    reply = f.Message;
                    finalStepStatus = MapStepStatus(f.IsSuccess, f.Outcome);
                    break;
                }

                case OsNaturalCommandKind.WriteOrAppendFile:
                {
                    OsFileActionResult f = WriteOrAppendNaturalFile(
                        match.Target,
                        match.FileWriteMode,
                        match.TextContent ?? string.Empty,
                        openAfter: match.OpenAfterWrite,
                        previewOnly: false,
                        folderHint: match.FolderHint,
                        triggerSource: triggerSource,
                        conversationId: conversationId,
                        undoRunId: effectiveRunId,
                        useLastReferencedIfEmpty: match.UseLastReferencedFile);
                    ok = f.IsSuccess;
                    reply = f.Message;
                    isUndoable = f.UndoAvailable;
                    undoGroupId = f.UndoRunId;
                    finalStepStatus = MapStepStatus(f.IsSuccess, f.Outcome);
                    break;
                }

                case OsNaturalCommandKind.CreateDocument:
                {
                    OsFileActionResult f = WriteOrAppendNaturalFile(
                        match.Target,
                        OsFileWriteMode.Create,
                        match.TextContent ?? string.Empty,
                        openAfter: match.OpenAfterWrite,
                        previewOnly: false,
                        folderHint: match.FolderHint,
                        triggerSource: triggerSource,
                        conversationId: conversationId,
                        undoRunId: effectiveRunId);
                    ok = f.IsSuccess;
                    reply = f.Message;
                    isUndoable = f.UndoAvailable;
                    undoGroupId = f.UndoRunId;
                    finalStepStatus = MapStepStatus(f.IsSuccess, f.Outcome);
                    break;
                }

                case OsNaturalCommandKind.RenameFile:
                {
                    OsFileActionResult f = await RenameNaturalFileAsync(
                        match.Target!,
                        match.SecondaryTarget!,
                        triggerSource,
                        conversationId,
                        effectiveRunId,
                        alreadyConfirmed: false,
                        cancellationToken: cancellationToken).ConfigureAwait(false);
                    ok = f.IsSuccess;
                    reply = f.Message;
                    isUndoable = f.UndoAvailable;
                    undoGroupId = f.UndoRunId;
                    finalStepStatus = MapStepStatus(f.IsSuccess, f.Outcome);
                    break;
                }

                case OsNaturalCommandKind.ConfirmPendingFileEdit:
                {
                    OsFileActionResult f = ConfirmPendingFileEdit(conversationId, triggerSource, effectiveRunId);
                    ok = f.IsSuccess;
                    reply = f.Message;
                    isUndoable = f.UndoAvailable;
                    undoGroupId = f.UndoRunId;
                    finalStepStatus = MapStepStatus(f.IsSuccess, f.Outcome);
                    break;
                }

                case OsNaturalCommandKind.CancelPendingFileEdit:
                {
                    OsFileActionResult f = CancelPendingFileEdit(conversationId, triggerSource);
                    ok = f.IsSuccess;
                    reply = f.Message;
                    finalStepStatus = AgentStepStatus.Cancelled;
                    break;
                }

                case OsNaturalCommandKind.UndoLastAction:
                {
                    if (_undoService is null)
                    {
                        ok = false;
                        reply = "Servizio ripristino non disponibile.";
                        finalStepStatus = AgentStepStatus.Failed;
                    }
                    else
                    {
                        AgentUndoResult u = await _undoService.UndoLatestRunAsync(cancellationToken).ConfigureAwait(false);
                        ok = u.IsSuccess;
                        reply = u.Message;
                        finalStepStatus = u.IsSuccess ? AgentStepStatus.Succeeded : AgentStepStatus.Failed;
                    }
                    break;
                }

                default:
                    return OsCopilotNaturalCommandResult.NotMatched;
            }

            sw.Stop();
            AgentRunStatus runStatus = finalStepStatus switch
            {
                AgentStepStatus.BlockedKillSwitch => AgentRunStatus.BlockedKillSwitch,
                AgentStepStatus.Cancelled => AgentRunStatus.CancelledByUser,
                _ => ok ? AgentRunStatus.Completed : AgentRunStatus.Failed
            };

            var doneStep = new AgentStepRecord(1, stepTool, stepTarget, finalStepStatus, sw.ElapsedMilliseconds, ok ? (isUndoable ? "Completato (annullabile)" : "Completato") : "Bloccato o non riuscito", isUndoable);
            var snapshot = new AgentRunSnapshot(
                RunId: effectiveRunId,
                ConversationId: conversationId,
                Mode: AgentRunMode.Normal,
                Status: runStatus,
                StepCount: 1,
                MaxSteps: 1,
                ElapsedMs: sw.ElapsedMilliseconds,
                Steps: [doneStep],
                Summary: new AgentRunSummary(
                    ok ? [AgentPlanDetector.FormatReadableToolName(stepTool)] : [],
                    ok ? [] : [AgentPlanDetector.FormatReadableToolName(stepTool)],
                    ok ? "Azione OS completata." : "Azione OS non completata."),
                UndoGroupId: undoGroupId,
                CanUndo: isUndoable,
                StatusMessage: ok ? "Completato." : "Azione interrotta o bloccata.");

            onTimelineProgress?.Invoke(snapshot);
            return new OsCopilotNaturalCommandResult(true, reply, OsCopilotDefaults.BadgeLabel, snapshot, undoGroupId);
        }
        catch (OperationCanceledException) when (IsKillSwitchEngaged())
        {
            sw.Stop();
            var ksStep = new AgentStepRecord(1, stepTool, stepTarget, AgentStepStatus.BlockedKillSwitch, sw.ElapsedMilliseconds, "Bloccato dallo Stop emergenza");
            var ksSnapshot = new AgentRunSnapshot(
                RunId: effectiveRunId,
                ConversationId: conversationId,
                Mode: AgentRunMode.Normal,
                Status: AgentRunStatus.BlockedKillSwitch,
                StepCount: 1,
                MaxSteps: 1,
                ElapsedMs: sw.ElapsedMilliseconds,
                Steps: [ksStep],
                StatusMessage: "Azione bloccata immediatamente dallo Stop emergenza.");
            onTimelineProgress?.Invoke(ksSnapshot);
            return new OsCopilotNaturalCommandResult(true, "Azione bloccata immediatamente dallo Stop emergenza.", OsCopilotDefaults.BadgeLabel, ksSnapshot);
        }
        catch (OperationCanceledException)
        {
            sw.Stop();
            var cancelledStep = new AgentStepRecord(1, stepTool, stepTarget, AgentStepStatus.Cancelled, sw.ElapsedMilliseconds, "Fermato dall'utente");
            var cancelledSnapshot = new AgentRunSnapshot(
                RunId: effectiveRunId,
                ConversationId: conversationId,
                Mode: AgentRunMode.Normal,
                Status: AgentRunStatus.CancelledByUser,
                StepCount: 1,
                MaxSteps: 1,
                ElapsedMs: sw.ElapsedMilliseconds,
                Steps: [cancelledStep],
                StatusMessage: "Azione fermata subito su tua richiesta.");
            onTimelineProgress?.Invoke(cancelledSnapshot);
            return new OsCopilotNaturalCommandResult(true, "Azione fermata subito su tua richiesta.", OsCopilotDefaults.BadgeLabel, cancelledSnapshot);
        }
    }

    // -------------------------------------------------------------------------
    // Helpers
    // -------------------------------------------------------------------------

    private static bool IsReadOnlyNaturalMatch(OsNaturalCommandMatch match) =>
        match.Kind == OsNaturalCommandKind.ListWindows ||
        (match.Kind == OsNaturalCommandKind.MediaAction && match.MediaAction == OsMediaAction.GetStatus);

    private OsFileActionResult ExecuteVerifiedFileWrite(
        OsFileEditPreview preview,
        string finalContent,
        string triggerSource,
        string? undoRunId,
        bool captureInternalUndo = true)
    {
        if (IsKillSwitchEngaged())
        {
            Audit("file", $"file_{preview.Mode}", triggerSource, ToolRiskLevel.ReversibleWrite, "BlockedKillSwitch", HashTarget(preview.CanonicalPath), false, false, "none", "KillSwitchBeforeWrite");
            return FailFile($"file_{preview.Mode}", "BlockedKillSwitch", "Scrittura bloccata dallo Stop emergenza.");
        }

        string effectiveRunId = string.IsNullOrWhiteSpace(undoRunId) ? "os_" + Guid.NewGuid().ToString("N")[..10] : undoRunId;
        string? undoEntryId = captureInternalUndo
            ? _undoService?.CaptureFileBeforeWrite(effectiveRunId, $"os_file_{preview.Mode}", preview.CanonicalPath)
            : null;

        FileMutationResult write = _fileOperations.WriteTextFile(
            preview.CanonicalPath,
            finalContent,
            overwrite: preview.Mode != OsFileWriteMode.Create,
            createParentDirs: false);

        if (!write.IsSuccess)
        {
            Audit("file", $"file_{preview.Mode}", triggerSource, ToolRiskLevel.ReversibleWrite, write.Outcome.ToString(), HashTarget(preview.CanonicalPath), false, false, "file_ops", write.Outcome.ToString());
            return FailFile($"file_{preview.Mode}", write.Outcome.ToString(), write.Message);
        }

        if (undoEntryId is not null)
        {
            _undoService?.RecordFileAfterWrite(effectiveRunId, undoEntryId, preview.CanonicalPath);
        }

        RememberReferencedFile(preview.ConversationId, preview.CanonicalPath);

        bool openedAfter = false;
        string openNote = string.Empty;
        string apiUsed = "file_ops_undo";
        if (preview.OpenAfterWrite)
        {
            OsFileOpenBackendResult openRes = _fileOpenerBackend.OpenDocumentFile(preview.CanonicalPath);
            openedAfter = openRes.IsSuccess;
            apiUsed = openedAfter ? $"file_ops_undo+{openRes.OfficialApiUsed}" : apiUsed;
            openNote = openedAfter ? "\n- File aperto con l'app predefinita di Windows." : $"\n- Nota apertura: {RedactText(openRes.Message, 140)}";
        }

        bool undoCaptured = undoEntryId is not null;
        Audit("file", $"file_{preview.Mode}", triggerSource, ToolRiskLevel.ReversibleWrite, "Succeeded", HashTarget(preview.CanonicalPath), false, undoCaptured, apiUsed, preview.Mode.ToString());

        string actionLabel = preview.Mode switch
        {
            OsFileWriteMode.Create => "Documento creato",
            OsFileWriteMode.Append => "Testo aggiunto",
            _ => "File aggiornato"
        };
        string undoNote = undoCaptured ? "\n- Backup **Undo (Task 33)** salvato: puoi ripristinare lo stato precedente in un clic." : string.Empty;
        string msg =
            $"**{actionLabel}**: `{preview.DisplayPath}`\n" +
            $"- **Anteprima testo scritto**: `{preview.TextToApplyRedacted}`" +
            openNote +
            undoNote;

        return new OsFileActionResult(
            true,
            "Succeeded",
            $"file_{preview.Mode}",
            preview.DisplayPath,
            undoCaptured ? effectiveRunId : null,
            undoCaptured,
            openedAfter,
            PendingConfirmation: false,
            Preview: preview,
            CandidateDisplayPaths: null,
            OfficialApiUsed: apiUsed,
            Message: msg);
    }

    private bool TryResolveExistingFile(
        string? pathOrQuery,
        string? conversationId,
        bool useLastReferencedIfEmpty,
        out string? canonical,
        out string? display,
        out List<string>? candidateDisplayPaths,
        out string? failureOutcome,
        out string? failureMessage)
    {
        canonical = null;
        display = null;
        candidateDisplayPaths = null;
        failureOutcome = null;
        failureMessage = null;

        FileNavigationSettings settings = _fileNavConfigStore.Load();
        if (settings.AllowedFolders.Count == 0 && !settings.AllowAllFolders)
        {
            failureOutcome = "BlockedNotAuthorized";
            failureMessage = "Nessuna cartella autorizzata configurata. Aggiungi almeno una cartella (o attiva 'Tutte') in **Impostazioni → Cartelle autorizzate**.";
            return false;
        }

        string? candidateInput = pathOrQuery;
        if (string.IsNullOrWhiteSpace(candidateInput) && useLastReferencedIfEmpty && !string.IsNullOrWhiteSpace(conversationId))
        {
            _lastReferencedFileByConversation.TryGetValue(conversationId, out candidateInput);
            if (string.IsNullOrWhiteSpace(candidateInput))
            {
                failureOutcome = "NotFound";
                failureMessage = "Non ho ancora un file recente in questa conversazione. Dimmi il nome del file (es. *\"aprimi note.txt e scrivici ciao\"*).";
                return false;
            }
        }

        if (string.IsNullOrWhiteSpace(candidateInput))
        {
            failureOutcome = "BlockedInvalidArguments";
            failureMessage = "Specifica il nome o il percorso del file autorizzato.";
            return false;
        }

        // First try direct validation (handles full authorized path or alias like "Documenti/note.txt").
        FilePathValidationResult direct = _pathGuard.ValidatePath(settings, candidateInput, requireExisting: true);
        if (direct.IsValid && direct.ExistsAsFile && !string.IsNullOrEmpty(direct.CanonicalPath))
        {
            canonical = direct.CanonicalPath;
            display = FileNavigationPathGuard.RedactDisplayPath(canonical, GetPrimarySecret());
            return true;
        }

        // If the input clearly had a drive letter, UNC, or traversal, NEVER fall back to search: fail closed!
        if (candidateInput.Contains("..", StringComparison.Ordinal) ||
            candidateInput.StartsWith(@"\\", StringComparison.Ordinal) ||
            (candidateInput.Length >= 2 && candidateInput[1] == ':'))
        {
            failureOutcome = direct.FailureOutcome.ToString();
            failureMessage = direct.ErrorMessage ?? "Percorso non autorizzato.";
            return false;
        }

        // Otherwise search authorized folders by filename!
        FileSearchResult search = _fileNavigation.SearchFiles(candidateInput.Trim(), path: null, maxEntries: 10);
        if (!search.IsSuccess)
        {
            failureOutcome = search.Outcome.ToString();
            failureMessage = search.ErrorMessage ?? "Ricerca file non riuscita.";
            return false;
        }

        List<FileSystemEntryInfo> files = search.Matches
            .Where(m => string.Equals(m.Kind, "file", StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (files.Count == 0)
        {
            failureOutcome = "NotFound";
            failureMessage = $"Non ho trovato '{RedactText(candidateInput, 60)}' nelle cartelle autorizzate.";
            return false;
        }

        FileSystemEntryInfo? exact = files.FirstOrDefault(m =>
            string.Equals(m.Name, candidateInput.Trim(), StringComparison.OrdinalIgnoreCase));

        if (exact is null && files.Count > 1)
        {
            candidateDisplayPaths = files.Take(8).Select(f => f.DisplayPath).ToList();
            failureOutcome = "Ambiguous";
            failureMessage = $"Ho trovato più file corrispondenti a '{RedactText(candidateInput, 60)}'. Specifica il nome esatto:\n" +
                             string.Join('\n', candidateDisplayPaths.Select(c => $"- `{c}`"));
            return false;
        }

        FileSystemEntryInfo picked = exact ?? files[0];
        // Re-resolve canonical path from authorized roots using relative path or full validation.
        foreach (string root in _pathGuard.GetExistingNormalizedRoots(settings))
        {
            string combined = Path.Combine(root, picked.RelativePath);
            FilePathValidationResult check = _pathGuard.ValidatePath(settings, combined, requireExisting: true);
            if (check.IsValid && check.ExistsAsFile && !string.IsNullOrEmpty(check.CanonicalPath))
            {
                canonical = check.CanonicalPath;
                display = FileNavigationPathGuard.RedactDisplayPath(canonical, GetPrimarySecret());
                return true;
            }
        }

        failureOutcome = "NotFound";
        failureMessage = "Impossibile confermare il percorso del file trovato.";
        return false;
    }

    private bool TryResolveCreateTarget(
        string? fileNameOrPath,
        string? folderHint,
        out string? canonical,
        out string? display,
        out string? failureOutcome,
        out string? failureMessage)
    {
        canonical = null;
        display = null;
        failureOutcome = null;
        failureMessage = null;

        FileNavigationSettings settings = _fileNavConfigStore.Load();
        List<string> roots = _pathGuard.GetExistingNormalizedRoots(settings);
        if (roots.Count == 0)
        {
            failureOutcome = "BlockedNotAuthorized";
            failureMessage = "Nessuna cartella autorizzata configurata. Aggiungi almeno una cartella (o attiva 'Tutte') in **Impostazioni → Cartelle autorizzate**.";
            return false;
        }

        string cleanName = (fileNameOrPath ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(cleanName))
        {
            failureOutcome = "BlockedInvalidArguments";
            failureMessage = "Specifica il nome del documento da creare (es. `appunti.txt`).";
            return false;
        }

        // Default extension .txt if none was provided for a bare document name.
        if (string.IsNullOrEmpty(Path.GetExtension(cleanName)))
        {
            cleanName += ".txt";
        }

        string candidatePath;
        if (cleanName.Contains('\\') || cleanName.Contains('/'))
        {
            candidatePath = cleanName;
        }
        else if (!string.IsNullOrWhiteSpace(folderHint))
        {
            FilePathValidationResult folderVal = _pathGuard.ValidatePath(settings, folderHint, requireExisting: true);
            if (!folderVal.IsValid || !folderVal.ExistsAsDirectory || string.IsNullOrEmpty(folderVal.CanonicalPath))
            {
                failureOutcome = folderVal.FailureOutcome.ToString();
                failureMessage = folderVal.ErrorMessage ?? "Cartella di destinazione non autorizzata.";
                return false;
            }

            candidatePath = Path.Combine(folderVal.CanonicalPath, cleanName);
        }
        else
        {
            // Prefer first authorized folder that is writable according to Task 37 rules, else first authorized folder.
            string targetRoot = roots.FirstOrDefault(r => EvaluateFolderWriteLevel(r) != FolderAccessLevel.ReadOnly) ?? roots[0];
            candidatePath = Path.Combine(targetRoot, cleanName);
        }

        FilePathValidationResult validation = _pathGuard.ValidatePath(settings, candidatePath, requireExisting: false);
        if (!validation.IsValid || string.IsNullOrEmpty(validation.CanonicalPath))
        {
            failureOutcome = validation.FailureOutcome.ToString();
            failureMessage = validation.ErrorMessage ?? "Percorso non valido o non autorizzato.";
            return false;
        }

        canonical = validation.CanonicalPath;
        display = FileNavigationPathGuard.RedactDisplayPath(canonical, GetPrimarySecret());
        return true;
    }

    private FolderAccessLevel EvaluateFolderWriteLevel(string canonicalPath) =>
        _safeAutonomy?.GetFolderAccessLevel(canonicalPath) ?? FolderAccessLevel.ReversibleWriteFree;

    private bool HasActiveFolderLease(string canonicalPath)
    {
        if (_safeAutonomy is null)
        {
            return false;
        }

        string normPath = Path.GetFullPath(canonicalPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        foreach (AuthorizationLease lease in _safeAutonomy.GetLeases(includeInactive: false))
        {
            if (lease.ScopeKind == LeaseScopeKind.FolderReversibleWrite)
            {
                string leaseNorm = Path.GetFullPath(lease.ScopeTarget).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (normPath.Equals(leaseNorm, StringComparison.OrdinalIgnoreCase) ||
                    normPath.StartsWith(leaseNorm + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool IsSafeOpenableExtension(string pathOrName, out string error)
    {
        error = string.Empty;
        string ext = Path.GetExtension(pathOrName);
        if (string.IsNullOrWhiteSpace(ext))
        {
            error = "Estensione file mancante o non consentita per l'apertura sicura.";
            return false;
        }

        if (OsCopilotDefaults.BlockedExecutableExtensions.Contains(ext) ||
            !OsCopilotDefaults.SafeOpenDocumentExtensions.Contains(ext))
        {
            error = $"Per sicurezza Grail non apre né crea file eseguibili o con estensione '{ext}'. Sono consentiti solo documenti, testi, immagini, audio/video e file dati.";
            return false;
        }

        return true;
    }

    private OsWindowSnapshot? ResolveWindowTarget(long? windowHandle, string? query, long? excludeHandle = null)
    {
        if (windowHandle.HasValue && windowHandle.Value > 0 && windowHandle.Value != excludeHandle)
        {
            return _windowBackend.GetWindow(windowHandle.Value);
        }

        if (string.IsNullOrWhiteSpace(query))
        {
            return null;
        }

        string clean = query.Trim();
        IReadOnlyList<OsWindowSnapshot> all = _windowBackend.ListWindows(null, OsCopilotDefaults.HardMaxWindows);
        IEnumerable<OsWindowSnapshot> candidates = all.Where(w => w.WindowHandle != excludeHandle && w.ProcessId != _currentProcessId);

        // If query resolves to an allowlisted app alias ("blocco note" -> notepad), match by its process names first!
        if (OsAppCatalog.TryResolve(clean, out OsAppEntry? app) && app is not null)
        {
            OsWindowSnapshot? byProcess = candidates.FirstOrDefault(w =>
                string.Equals(NormalizeProcessKey(w.ProcessName), app.ProcessName, StringComparison.OrdinalIgnoreCase) ||
                app.AdditionalProcessNames.Any(p => string.Equals(NormalizeProcessKey(w.ProcessName), p, StringComparison.OrdinalIgnoreCase)));
            if (byProcess is not null)
            {
                return byProcess;
            }
        }

        return candidates.FirstOrDefault(w =>
                   w.ProcessName.Contains(clean, StringComparison.OrdinalIgnoreCase) ||
                   w.Title.Contains(clean, StringComparison.OrdinalIgnoreCase));
    }

    private async Task<PolicyEvaluation> ConfirmWithPolicyAsync(
        string toolName,
        string description,
        ToolRiskLevel riskLevel,
        object previewArgs,
        CancellationToken cancellationToken)
    {
        using JsonDocument doc = JsonDocument.Parse(JsonSerializer.Serialize(previewArgs));
        return await _policyEngine.EvaluateAsync(
            toolName,
            new SyntheticOsTool(toolName, description, riskLevel),
            doc.RootElement,
            GetPrimarySecret(),
            cancellationToken).ConfigureAwait(false);
    }

    private OsMediaStatus SanitizeMediaStatus(OsMediaStatus raw) =>
        raw with
        {
            Title = string.IsNullOrWhiteSpace(raw.Title) ? null : RedactText(raw.Title, OsCopilotDefaults.MaxMediaTextChars),
            Artist = string.IsNullOrWhiteSpace(raw.Artist) ? null : RedactText(raw.Artist, OsCopilotDefaults.MaxMediaTextChars),
            Album = string.IsNullOrWhiteSpace(raw.Album) ? null : RedactText(raw.Album, OsCopilotDefaults.MaxMediaTextChars),
            SourceApp = string.IsNullOrWhiteSpace(raw.SourceApp) ? null : RedactText(raw.SourceApp, 80)
        };

    private OsWindowSnapshot SanitizeWindowSnapshot(OsWindowSnapshot raw) =>
        raw with
        {
            Title = RedactText(raw.Title, OsCopilotDefaults.MaxWindowTitleChars),
            ProcessName = RedactText(raw.ProcessName, 64),
            ClassName = RedactText(raw.ClassName, 64),
            UnsavedReason = string.IsNullOrWhiteSpace(raw.UnsavedReason) ? null : RedactText(raw.UnsavedReason, 80)
        };

    private string RedactText(string? input, int maxChars)
    {
        if (string.IsNullOrEmpty(input))
        {
            return string.Empty;
        }

        string redacted = SecretRedactor.RedactMultiple(input, [.. CollectSecrets()]);
        return ToolOutputSanitizer.Sanitize(redacted, GetPrimarySecret(), maxChars).Text;
    }

    private string RedactSnippet(string text)
    {
        string singleLine = RedactText(text, OsCopilotDefaults.MaxSnippetChars).Replace("\r\n", " ↵ ").Replace('\n', '↵');
        return string.IsNullOrEmpty(singleLine) ? "(vuoto)" : singleLine;
    }

    private static string TakeTail(string text, int maxChars) =>
        text.Length <= maxChars ? text : "…" + text[^maxChars..];

    private static string ComputeAppendedContent(string existing, string addition)
    {
        if (string.IsNullOrEmpty(existing))
        {
            return addition;
        }

        return existing.EndsWith('\n') ? existing + addition : existing + Environment.NewLine + addition;
    }

    private static string FormatMediaStatusReply(OsMediaStatus status)
    {
        var sb = new StringBuilder();
        if (status.HasActiveSession)
        {
            string stateIt = status.PlaybackStatus switch
            {
                "Playing" => "In riproduzione",
                "Paused" => "In pausa",
                "Stopped" => "Fermo",
                _ => status.PlaybackStatus
            };
            sb.Append($"**{stateIt}**: ");
            sb.Append(string.IsNullOrWhiteSpace(status.Title) ? "Brano sconosciuto" : status.Title);
            if (!string.IsNullOrWhiteSpace(status.Artist))
            {
                sb.Append($" — {status.Artist}");
            }
            if (!string.IsNullOrWhiteSpace(status.SourceApp))
            {
                sb.Append($" ({status.SourceApp})");
            }
        }
        else
        {
            sb.Append("Nessuna riproduzione multimediale attiva al momento.");
        }

        if (status.VolumePercent.HasValue)
        {
            string muteTag = status.IsMuted == true ? " (muto)" : string.Empty;
            sb.Append($"\nVolume sistema: **{status.VolumePercent.Value}%**{muteTag}.");
        }

        return sb.ToString();
    }

    private static string FormatWindowListReply(OsWindowListResult list)
    {
        if (list.Windows.Count == 0)
        {
            return "Non risultano finestre visibili aperte al momento.";
        }

        var sb = new StringBuilder();
        sb.AppendLine($"**Finestre aperte ({list.Windows.Count})**:");
        foreach (OsWindowSnapshot w in list.Windows)
        {
            string flags = w.IsForeground ? " · in primo piano" : string.Empty;
            string unsaved = w.HasUnsavedChanges ? " · ⚠️ modifiche non salvate" : string.Empty;
            sb.AppendLine($"- **{w.Title}** (`{w.ProcessName}`, {w.State}{flags}{unsaved})");
        }

        return sb.ToString().TrimEnd();
    }

    private static string FormatPreviewReply(OsFileEditPreview preview)
    {
        string verb = preview.Mode switch
        {
            OsFileWriteMode.Create => "Creazione nuovo documento",
            OsFileWriteMode.Append => "Aggiunta testo al file",
            _ => "Aggiornamento file"
        };

        var sb = new StringBuilder();
        sb.AppendLine($"**Anteprima modifica file ({verb})**");
        sb.AppendLine($"- **File**: `{preview.DisplayPath}`");
        sb.AppendLine($"- **Prima**: `{preview.BeforeSnippetRedacted}`");
        sb.AppendLine($"- **Dopo**: `{preview.AfterSnippetRedacted}`");
        if (preview.OpenAfterWrite)
        {
            sb.AppendLine("- **Dopo il salvataggio**: aprirò il file con l'app predefinita.");
        }

        sb.AppendLine("- **Undo (Task 33)**: prima di scrivere salverò uno snapshot per annullare in un clic.");
        sb.Append("Scrivi **conferma** (o *conferma modifica*) per applicare, oppure **annulla** per fermarti.");
        return sb.ToString();
    }

    private static string MapStepToolName(OsNaturalCommandMatch match) =>
        match.Kind switch
        {
            OsNaturalCommandKind.MediaAction => match.MediaAction == OsMediaAction.GetStatus ? "os_media_status" : "os_media_control",
            OsNaturalCommandKind.ListWindows => "os_list_windows",
            OsNaturalCommandKind.OpenApp => "os_open_app",
            OsNaturalCommandKind.WindowAction => "os_window_action",
            OsNaturalCommandKind.OpenFile => "os_open_file",
            OsNaturalCommandKind.SearchAndOpenFile => "os_search_and_open_file",
            OsNaturalCommandKind.WriteOrAppendFile or OsNaturalCommandKind.CreateDocument or OsNaturalCommandKind.ConfirmPendingFileEdit => "os_file_write_text",
            OsNaturalCommandKind.RenameFile => "rename_file",
            OsNaturalCommandKind.CancelPendingFileEdit => "os_file_write_text",
            OsNaturalCommandKind.UndoLastAction => "agent_undo",
            _ => "os_copilot"
        };

    private static AgentStepStatus MapStepStatus(bool isSuccess, string outcome)
    {
        if (isSuccess)
        {
            return AgentStepStatus.Succeeded;
        }

        if (outcome.Contains("KillSwitch", StringComparison.OrdinalIgnoreCase))
        {
            return AgentStepStatus.BlockedKillSwitch;
        }

        if (outcome.Contains("Denied", StringComparison.OrdinalIgnoreCase) ||
            outcome.Contains("Blocked", StringComparison.OrdinalIgnoreCase))
        {
            return AgentStepStatus.Denied;
        }

        if (outcome.Contains("Cancel", StringComparison.OrdinalIgnoreCase))
        {
            return AgentStepStatus.Cancelled;
        }

        return AgentStepStatus.Failed;
    }

    private static OsFileActionResult FailFile(string operation, string outcome, string message) =>
        new(false, outcome, operation, null, null, false, false, false, null, null, "none", message);

    private static string NormalizeProcessKey(string processName)
    {
        string clean = (processName ?? string.Empty).Trim();
        return clean.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? clean[..^4] : clean;
    }

    private static string? HashTarget(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(raw.Trim().ToLowerInvariant()));
        return Convert.ToHexString(hash)[..16].ToLowerInvariant();
    }

    private bool IsKillSwitchEngaged() =>
        _killSwitch.IsEngaged || (_sharedKillSwitch?.IsEngaged() ?? false);

    private IEnumerable<string?> CollectSecrets()
    {
        try
        {
            return _extraSecretsProvider?.Invoke() ?? [];
        }
        catch
        {
            return [];
        }
    }

    private string? GetPrimarySecret() => CollectSecrets().FirstOrDefault(s => !string.IsNullOrWhiteSpace(s));

    private void Audit(
        string category,
        string operation,
        string triggerSource,
        ToolRiskLevel riskLevel,
        string outcome,
        string? targetHash,
        bool hadUnsavedWarning,
        bool usedUndoSnapshot,
        string officialApi,
        string summary)
    {
        _auditSink?.RecordOsCopilotAudit(
            category,
            operation,
            triggerSource,
            riskLevel.ToString(),
            outcome,
            targetHash,
            hadUnsavedWarning,
            usedUndoSnapshot,
            officialApi,
            summary);
    }

    private sealed class SyntheticOsTool(string name, string description, ToolRiskLevel riskLevel) : IAgentTool
    {
        public ToolDefinition Definition { get; } = new(name, description, riskLevel, JsonDocument.Parse("{}").RootElement.Clone());
        public Task<ToolExecutionResult> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ToolExecutionResult(true, "{}"));
    }
}
