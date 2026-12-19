using System.Text.Json;
using Grail.Core.FileNavigation;
using Grail.Core.Files;
using Grail.Core.OsCopilot;
using Grail.Core.Tools;
using Grail.Tools.System;

namespace Grail.Tools.OsCopilot;

public sealed class OsMediaStatusTool(OsCopilotService service) : IAgentTool
{
    private readonly OsCopilotService _service = service ?? throw new ArgumentNullException(nameof(service));

    public ToolDefinition Definition { get; } = new(
        Name: "os_media_status",
        Description: "Legge cosa sta suonando su Windows (titolo, artista, album, app sorgente via API Windows SMTC) più volume e stato muto (Core Audio).",
        RiskLevel: ToolRiskLevel.ReadOnly,
        ParametersSchema: ToolArgumentParser.ParseSchema("""{"type":"object","properties":{}}"""));

    public async Task<ToolExecutionResult> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken = default)
    {
        OsMediaResult res = await _service.GetMediaStatusAsync("agent_tool", cancellationToken).ConfigureAwait(false);
        if (!res.IsSuccess || res.Status is null)
        {
            return new ToolExecutionResult(false, string.Empty, res.Message);
        }

        string json = JsonSerializer.Serialize(new
        {
            ok = true,
            official_api = res.OfficialApiUsed,
            has_active_session = res.Status.HasActiveSession,
            playback_status = res.Status.PlaybackStatus,
            title = res.Status.Title,
            artist = res.Status.Artist,
            album = res.Status.Album,
            source_app = res.Status.SourceApp,
            volume_percent = res.Status.VolumePercent,
            is_muted = res.Status.IsMuted,
            message = res.Message
        });
        return new ToolExecutionResult(true, json);
    }
}

public sealed class OsMediaControlTool(OsCopilotService service) : IAgentTool, IConditionalConfirmationTool
{
    private readonly OsCopilotService _service = service ?? throw new ArgumentNullException(nameof(service));

    public ToolDefinition Definition { get; } = new(
        Name: "os_media_control",
        Description: "Controlla la riproduzione multimediale e il volume di Windows con API ufficiali (prossima/precedente traccia, play/pausa, alza/abbassa/imposta volume, muto/riattiva audio).",
        RiskLevel: ToolRiskLevel.ReversibleWrite,
        ParametersSchema: ToolArgumentParser.ParseSchema("""
            {
              "type": "object",
              "properties": {
                "action": {
                  "type": "string",
                  "enum": ["next", "previous", "play_pause", "play", "pause", "volume_up", "volume_down", "set_volume", "mute", "unmute", "toggle_mute"],
                  "description": "Azione multimediale tipizzata da eseguire."
                },
                "volume_percent": {
                  "type": "integer",
                  "description": "Livello volume 0..100 (solo per set_volume)."
                },
                "step_percent": {
                  "type": "integer",
                  "description": "Passo 1..50 per volume_up/volume_down (default 10)."
                }
              },
              "required": ["action"]
            }
            """));

    public bool RequiresConfirmation(JsonElement arguments, out string bypassReasonCode)
    {
        bypassReasonCode = "ReversibleOsMediaAllowed";
        return false;
    }

    public async Task<ToolExecutionResult> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken = default)
    {
        if (!ToolArgumentParser.TryGetRequiredString(arguments, "action", 32, out string actionRaw, out string? err) ||
            !ToolArgumentParser.TryGetClampedInt(arguments, "step_percent", OsCopilotDefaults.DefaultVolumeStep, OsCopilotDefaults.MinVolumeStep, OsCopilotDefaults.MaxVolumeStep, out int step, out err))
        {
            return new ToolExecutionResult(false, string.Empty, err);
        }

        int? volumePct = null;
        if (arguments.ValueKind == JsonValueKind.Object &&
            arguments.TryGetProperty("volume_percent", out JsonElement volEl) &&
            volEl.ValueKind != JsonValueKind.Null)
        {
            if (volEl.ValueKind != JsonValueKind.Number || !volEl.TryGetInt32(out int parsed))
            {
                return new ToolExecutionResult(false, string.Empty, "Il parametro 'volume_percent' deve essere un intero tra 0 e 100.");
            }

            volumePct = Math.Clamp(parsed, 0, 100);
        }

        OsMediaAction? parsedAction = actionRaw.Trim().ToLowerInvariant() switch
        {
            "next" => OsMediaAction.NextTrack,
            "previous" => OsMediaAction.PreviousTrack,
            "play_pause" => OsMediaAction.PlayPause,
            "play" => OsMediaAction.Play,
            "pause" => OsMediaAction.Pause,
            "volume_up" => OsMediaAction.VolumeUp,
            "volume_down" => OsMediaAction.VolumeDown,
            "set_volume" => OsMediaAction.SetVolume,
            "mute" => OsMediaAction.Mute,
            "unmute" => OsMediaAction.Unmute,
            "toggle_mute" => OsMediaAction.ToggleMute,
            _ => null
        };

        if (!parsedAction.HasValue)
        {
            return new ToolExecutionResult(false, string.Empty, $"Azione media '{actionRaw}' non valida.");
        }

        OsMediaResult res = await _service.ExecuteMediaActionAsync(parsedAction.Value, volumePct, step, "agent_tool", cancellationToken).ConfigureAwait(false);
        string json = JsonSerializer.Serialize(new
        {
            ok = res.IsSuccess,
            outcome = res.Outcome,
            action = actionRaw,
            official_api = res.OfficialApiUsed,
            volume_percent = res.Status?.VolumePercent,
            is_muted = res.Status?.IsMuted,
            title = res.Status?.Title,
            artist = res.Status?.Artist,
            message = res.Message
        });
        return new ToolExecutionResult(res.IsSuccess, json, res.IsSuccess ? null : res.Message);
    }
}

public sealed class OsListWindowsTool(OsCopilotService service) : IAgentTool
{
    private readonly OsCopilotService _service = service ?? throw new ArgumentNullException(nameof(service));

    public ToolDefinition Definition { get; } = new(
        Name: "os_list_windows",
        Description: "Elenca le finestre aperte su Windows (titolo redatto, app, stato, primo piano e indicatore di possibili dati non salvati).",
        RiskLevel: ToolRiskLevel.ReadOnly,
        ParametersSchema: ToolArgumentParser.ParseSchema("""
            {
              "type": "object",
              "properties": {
                "query": { "type": "string", "description": "Filtro opzionale per nome app o titolo." },
                "max_windows": { "type": "integer", "description": "Numero massimo finestre (default 25, max 60)." }
              }
            }
            """));

    public Task<ToolExecutionResult> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken = default)
    {
        if (!ToolArgumentParser.TryGetOptionalFilter(arguments, "query", 80, out string? query, out string? err) ||
            !ToolArgumentParser.TryGetClampedInt(arguments, "max_windows", OsCopilotDefaults.DefaultMaxWindows, 1, OsCopilotDefaults.HardMaxWindows, out int maxWin, out err))
        {
            return Task.FromResult(new ToolExecutionResult(false, string.Empty, err));
        }

        OsWindowListResult res = _service.ListWindows(query, maxWin, "agent_tool");
        if (!res.IsSuccess)
        {
            return Task.FromResult(new ToolExecutionResult(false, string.Empty, res.Message));
        }

        string json = JsonSerializer.Serialize(new
        {
            ok = true,
            official_api = res.OfficialApiUsed,
            count = res.Windows.Count,
            truncated = res.WasTruncated,
            windows = res.Windows.Select(w => new
            {
                window_handle = w.WindowHandle,
                process_name = w.ProcessName,
                title = w.Title,
                state = w.State.ToString(),
                is_foreground = w.IsForeground,
                has_unsaved_changes = w.HasUnsavedChanges,
                unsaved_reason = w.UnsavedReason
            })
        });
        return Task.FromResult(new ToolExecutionResult(true, json));
    }
}

public sealed class OsOpenAppTool(OsCopilotService service) : IAgentTool, IConditionalConfirmationTool
{
    private readonly OsCopilotService _service = service ?? throw new ArgumentNullException(nameof(service));

    public ToolDefinition Definition { get; } = new(
        Name: "os_open_app",
        Description: $"Apre un'applicazione Windows dalla allowlist sicura ({OsAppCatalog.FormatAllowedKeys()}) senza shell.",
        RiskLevel: ToolRiskLevel.ReversibleWrite,
        ParametersSchema: ToolArgumentParser.ParseSchema("""
            {
              "type": "object",
              "properties": {
                "app_name": { "type": "string", "description": "Nome o alias dell'app in allowlist (es. notepad, blocco note, calc, spotify, chrome, edge, vscode, word, excel)." }
              },
              "required": ["app_name"]
            }
            """));

    public bool RequiresConfirmation(JsonElement arguments, out string bypassReasonCode)
    {
        if (arguments.ValueKind == JsonValueKind.Object &&
            arguments.TryGetProperty("app_name", out JsonElement el) &&
            el.ValueKind == JsonValueKind.String &&
            OsAppCatalog.TryResolve(el.GetString(), out OsAppEntry? entry) &&
            entry is not null &&
            !entry.RequireConfirmationToOpen)
        {
            bypassReasonCode = "AllowlistedSafeAppOpen";
            return false;
        }

        bypassReasonCode = string.Empty;
        return true;
    }

    public async Task<ToolExecutionResult> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken = default)
    {
        if (!ToolArgumentParser.TryGetRequiredString(arguments, "app_name", 64, out string appName, out string? err))
        {
            return new ToolExecutionResult(false, string.Empty, err);
        }

        OsAppLaunchResult res = await _service.OpenAppAsync(appName, "agent_tool", alreadyPolicyApproved: true, cancellationToken).ConfigureAwait(false);
        string json = JsonSerializer.Serialize(new
        {
            ok = res.IsSuccess,
            outcome = res.Outcome,
            app_key = res.AppKey,
            display_name = res.DisplayName,
            pid = res.ProcessId,
            official_api = res.OfficialApiUsed,
            message = res.Message
        });
        return new ToolExecutionResult(res.IsSuccess, json, res.IsSuccess ? null : res.Message);
    }
}

/// <summary>
/// Task 64: chiude solo l'app Fotocamera di Windows. Stessa policy
/// dell'apertura (os_open_app fotocamera): ReversibleWrite con conferma
/// richiesta, quindi da dashboard/AgentLink passa dal tier rischioso con
/// conferma esistente. Nessuna conferma nuova, nessun kill generico.
/// </summary>
public sealed class OsCloseCameraTool(OsCopilotService service) : IAgentTool, IConditionalConfirmationTool
{
    private readonly OsCopilotService _service = service ?? throw new ArgumentNullException(nameof(service));

    public ToolDefinition Definition { get; } = new(
        Name: "os_close_camera",
        Description: "Chiude in modo pulito solo l'app Fotocamera di Windows se è attiva (verifica processo/finestra prima e dopo, dichiara chiusa/già chiusa/fallita). Nessuna foto scattata, salvata o inviata; nessun altro processo viene chiuso.",
        RiskLevel: ToolRiskLevel.ReversibleWrite,
        ParametersSchema: ToolArgumentParser.ParseSchema("""{"type":"object","properties":{}}"""));

    public bool RequiresConfirmation(JsonElement arguments, out string bypassReasonCode)
    {
        bypassReasonCode = string.Empty;
        return true;
    }

    public async Task<ToolExecutionResult> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken = default)
    {
        OsCameraCloseResult res = await _service.CloseWindowsCameraAsync(
            "agent_tool", alreadyPolicyApproved: true, cancellationToken).ConfigureAwait(false);
        string json = JsonSerializer.Serialize(new
        {
            ok = res.IsSuccess,
            outcome = res.Outcome,
            was_running = res.WasRunning,
            camera_running = res.IsRunningAfter,
            official_api = res.OfficialApiUsed,
            message = res.Message
        });
        return new ToolExecutionResult(res.IsSuccess, json, res.IsSuccess ? null : res.Message);
    }
}

public sealed class OsWindowActionTool(OsCopilotService service) : IAgentTool, IConditionalConfirmationTool
{
    private readonly OsCopilotService _service = service ?? throw new ArgumentNullException(nameof(service));

    public ToolDefinition Definition { get; } = new(
        Name: "os_window_action",
        Description: "Gestisce una finestra Windows con UI Automation e API ufficiali: primo piano (focus), massimizza, minimizza, ripristina, affianca sinistra/destra/due finestre, chiudi (con conferma se rilevati dati non salvati o app fuori allowlist).",
        RiskLevel: ToolRiskLevel.ReversibleWrite,
        ParametersSchema: ToolArgumentParser.ParseSchema("""
            {
              "type": "object",
              "properties": {
                "action": {
                  "type": "string",
                  "enum": ["focus", "maximize", "minimize", "restore", "snap_left", "snap_right", "snap_side_by_side", "close"],
                  "description": "Azione da eseguire sulla finestra."
                },
                "window_handle": { "type": "integer", "description": "Handle opzionale della finestra (da os_list_windows)." },
                "target": { "type": "string", "description": "Nome app o parte del titolo della finestra (es. 'notepad', 'chrome')." },
                "secondary_window_handle": { "type": "integer", "description": "Handle seconda finestra (solo per snap_side_by_side)." },
                "secondary_target": { "type": "string", "description": "Nome app o titolo della seconda finestra (solo per snap_side_by_side)." }
              },
              "required": ["action"]
            }
            """));

    public bool RequiresConfirmation(JsonElement arguments, out string bypassReasonCode)
    {
        bypassReasonCode = "ReversibleWindowActionAllowed";
        if (arguments.ValueKind != JsonValueKind.Object ||
            !arguments.TryGetProperty("action", out JsonElement actEl) ||
            actEl.ValueKind != JsonValueKind.String)
        {
            return true;
        }

        string act = actEl.GetString()?.Trim().ToLowerInvariant() ?? string.Empty;
        if (act != "close")
        {
            return false;
        }

        long? handle = TryGetOptionalLong(arguments, "window_handle");
        string? target = arguments.TryGetProperty("target", out JsonElement tEl) && tEl.ValueKind == JsonValueKind.String
            ? tEl.GetString()
            : null;

        bool needsConfirm = _service.CloseRequiresConfirmation(handle, target, out _, out string reason);
        bypassReasonCode = needsConfirm ? string.Empty : reason;
        return needsConfirm;
    }

    public async Task<ToolExecutionResult> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken = default)
    {
        if (!ToolArgumentParser.TryGetRequiredString(arguments, "action", 32, out string actRaw, out string? err) ||
            !ToolArgumentParser.TryGetOptionalFilter(arguments, "target", 120, out string? target, out err) ||
            !ToolArgumentParser.TryGetOptionalFilter(arguments, "secondary_target", 120, out string? secTarget, out err))
        {
            return new ToolExecutionResult(false, string.Empty, err);
        }

        OsWindowAction? action = actRaw.Trim().ToLowerInvariant() switch
        {
            "focus" => OsWindowAction.Focus,
            "maximize" => OsWindowAction.Maximize,
            "minimize" => OsWindowAction.Minimize,
            "restore" => OsWindowAction.Restore,
            "snap_left" => OsWindowAction.SnapLeft,
            "snap_right" => OsWindowAction.SnapRight,
            "snap_side_by_side" => OsWindowAction.SnapSideBySide,
            "close" => OsWindowAction.Close,
            _ => null
        };

        if (!action.HasValue)
        {
            return new ToolExecutionResult(false, string.Empty, $"Azione finestra '{actRaw}' non valida.");
        }

        long? handle = TryGetOptionalLong(arguments, "window_handle");
        long? secHandle = TryGetOptionalLong(arguments, "secondary_window_handle");

        OsWindowActionResult res = await _service.PerformWindowActionAsync(
            action.Value,
            handle,
            target,
            secHandle,
            secTarget,
            triggerSource: "agent_tool",
            alreadyPolicyApproved: true,
            cancellationToken).ConfigureAwait(false);

        string json = JsonSerializer.Serialize(new
        {
            ok = res.IsSuccess,
            outcome = res.Outcome,
            action = actRaw,
            official_api = res.OfficialApiUsed,
            had_unsaved_warning = res.HadUnsavedWarning,
            target_process = res.TargetWindow?.ProcessName,
            target_title = res.TargetWindow?.Title,
            message = res.Message
        });
        return new ToolExecutionResult(res.IsSuccess, json, res.IsSuccess ? null : res.Message);
    }

    private static long? TryGetOptionalLong(JsonElement args, string prop) =>
        args.ValueKind == JsonValueKind.Object &&
        args.TryGetProperty(prop, out JsonElement el) &&
        el.ValueKind == JsonValueKind.Number &&
        el.TryGetInt64(out long val)
            ? val
            : null;
}

public sealed class OsOpenFileTool(OsCopilotService service) : IAgentTool, IConditionalConfirmationTool
{
    private readonly OsCopilotService _service = service ?? throw new ArgumentNullException(nameof(service));

    public ToolDefinition Definition { get; } = new(
        Name: "os_open_file",
        Description: "Apre un file documento sicuro dentro le cartelle autorizzate con la sua app predefinita Windows (blocca eseguibili, script e file sensibili).",
        RiskLevel: ToolRiskLevel.ReversibleWrite,
        ParametersSchema: ToolArgumentParser.ParseSchema("""
            {
              "type": "object",
              "properties": {
                "path": { "type": "string", "description": "Nome o percorso del file autorizzato da aprire (es. 'note.txt' o 'Documenti/piano.pdf')." }
              },
              "required": ["path"]
            }
            """));

    public bool RequiresConfirmation(JsonElement arguments, out string bypassReasonCode)
    {
        bypassReasonCode = "SafeAuthorizedDocumentOpen";
        return false;
    }

    public Task<ToolExecutionResult> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken = default)
    {
        if (!ToolArgumentParser.TryGetRequiredString(arguments, "path", FileNavigationDefaults.MaxPathLength, out string path, out string? err))
        {
            return Task.FromResult(new ToolExecutionResult(false, string.Empty, err));
        }

        OsFileActionResult res = _service.OpenAuthorizedFile(path, "agent_tool");
        return Task.FromResult(ToToolResult(res));
    }

    internal static ToolExecutionResult ToToolResult(OsFileActionResult res)
    {
        string json = JsonSerializer.Serialize(new
        {
            ok = res.IsSuccess,
            outcome = res.Outcome,
            operation = res.Operation,
            path = res.DisplayPath,
            opened_after = res.OpenedAfter,
            undo_available = res.UndoAvailable,
            undo_run_id = res.UndoRunId,
            pending_confirmation = res.PendingConfirmation,
            candidates = res.CandidateDisplayPaths,
            official_api = res.OfficialApiUsed,
            message = res.Message
        });
        return new ToolExecutionResult(res.IsSuccess, json, res.IsSuccess ? null : res.Message);
    }
}

public sealed class OsSearchAndOpenFileTool(OsCopilotService service) : IAgentTool, IConditionalConfirmationTool
{
    private readonly OsCopilotService _service = service ?? throw new ArgumentNullException(nameof(service));

    public ToolDefinition Definition { get; } = new(
        Name: "os_search_and_open_file",
        Description: "Cerca un file per nome nelle cartelle autorizzate e apre subito il risultato sicuro trovato.",
        RiskLevel: ToolRiskLevel.ReversibleWrite,
        ParametersSchema: ToolArgumentParser.ParseSchema("""
            {
              "type": "object",
              "properties": {
                "query": { "type": "string", "description": "Nome o parola chiave del file da cercare e aprire." },
                "folder": { "type": "string", "description": "Cartella autorizzata opzionale in cui cercare." },
                "open_first": { "type": "boolean", "description": "Se true apre il primo risultato anche se ci sono più corrispondenze." }
              },
              "required": ["query"]
            }
            """));

    public bool RequiresConfirmation(JsonElement arguments, out string bypassReasonCode)
    {
        bypassReasonCode = "SafeAuthorizedSearchAndOpen";
        return false;
    }

    public Task<ToolExecutionResult> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken = default)
    {
        if (!ToolArgumentParser.TryGetRequiredString(arguments, "query", FileNavigationDefaults.MaxQueryLength, out string query, out string? err) ||
            !ToolArgumentParser.TryGetOptionalFilter(arguments, "folder", FileNavigationDefaults.MaxPathLength, out string? folder, out err))
        {
            return Task.FromResult(new ToolExecutionResult(false, string.Empty, err));
        }

        bool openFirst = arguments.ValueKind == JsonValueKind.Object &&
                         arguments.TryGetProperty("open_first", out JsonElement of) &&
                         of.ValueKind == JsonValueKind.True;

        OsFileActionResult res = _service.SearchAndOpenFile(query, folder, openFirst, "agent_tool");
        return Task.FromResult(OsOpenFileTool.ToToolResult(res));
    }
}

public sealed class OsFileWriteTextTool(OsCopilotService service, FileOperationsService fileOps) : IAgentTool, IFileModifyingTool
{
    private readonly OsCopilotService _service = service ?? throw new ArgumentNullException(nameof(service));
    private readonly FileOperationsService _fileOps = fileOps ?? throw new ArgumentNullException(nameof(fileOps));

    public ToolDefinition Definition { get; } = new(
        Name: "os_file_write_text",
        Description: "Crea, aggiorna o aggiunge testo a un documento dentro una cartella autorizzata con anteprima, rispetto regole cartella Task 37, backup Undo Task 33 e apertura opzionale.",
        RiskLevel: ToolRiskLevel.ReversibleWrite,
        ParametersSchema: ToolArgumentParser.ParseSchema("""
            {
              "type": "object",
              "properties": {
                "path": { "type": "string", "description": "Percorso o nome del file autorizzato (es. 'Documenti/appunti.txt')." },
                "mode": { "type": "string", "enum": ["append", "write", "create"], "description": "Modalità: append (aggiungi in fondo), write (aggiorna), create (crea nuovo documento)." },
                "text": { "type": "string", "description": "Testo da scrivere o aggiungere." },
                "open_after": { "type": "boolean", "description": "Se true apre il file dopo il salvataggio." },
                "preview_only": { "type": "boolean", "description": "Se true mostra solo l'anteprima senza ancora scrivere." },
                "folder_hint": { "type": "string", "description": "Cartella autorizzata opzionale per create." }
              },
              "required": ["path", "text"]
            }
            """));

    public string? GetTargetFilePath(JsonElement arguments)
    {
        if (arguments.ValueKind == JsonValueKind.Object &&
            arguments.TryGetProperty("path", out JsonElement p) &&
            p.ValueKind == JsonValueKind.String)
        {
            return _fileOps.TryResolveAuthorizedFilePath(p.GetString(), requireExisting: false);
        }

        return null;
    }

    public Task<ToolExecutionResult> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken = default)
    {
        if (!ToolArgumentParser.TryGetRequiredString(arguments, "path", FileNavigationDefaults.MaxPathLength, out string path, out string? err) ||
            !ToolArgumentParser.TryGetOptionalFilter(arguments, "mode", 16, out string? modeRaw, out err) ||
            !ToolArgumentParser.TryGetOptionalFilter(arguments, "folder_hint", FileNavigationDefaults.MaxPathLength, out string? folderHint, out err))
        {
            return Task.FromResult(new ToolExecutionResult(false, string.Empty, err));
        }

        if (arguments.ValueKind != JsonValueKind.Object ||
            !arguments.TryGetProperty("text", out JsonElement textEl) ||
            textEl.ValueKind != JsonValueKind.String)
        {
            return Task.FromResult(new ToolExecutionResult(false, string.Empty, "Il parametro obbligatorio 'text' deve essere una stringa."));
        }

        OsFileWriteMode mode = (modeRaw ?? "append").Trim().ToLowerInvariant() switch
        {
            "create" => OsFileWriteMode.Create,
            "write" => OsFileWriteMode.Write,
            _ => OsFileWriteMode.Append
        };

        bool openAfter = arguments.TryGetProperty("open_after", out JsonElement oa) && oa.ValueKind == JsonValueKind.True;
        bool previewOnly = arguments.TryGetProperty("preview_only", out JsonElement po) && po.ValueKind == JsonValueKind.True;

        bool captureInternalUndo = GetTargetFilePath(arguments) is null;
        OsFileActionResult res = _service.WriteOrAppendNaturalFile(
            path,
            mode,
            textEl.GetString() ?? string.Empty,
            openAfter: openAfter,
            previewOnly: previewOnly,
            folderHint: folderHint,
            triggerSource: "agent_tool",
            alreadyConfirmed: !previewOnly,
            captureInternalUndo: captureInternalUndo);

        return Task.FromResult(OsOpenFileTool.ToToolResult(res));
    }
}
