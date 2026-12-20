using System.Numerics;
using System.Text.Json;
using System.Text.RegularExpressions;
using Grail.Core.Chat;
using Grail.Core.Security;

namespace Grail.Core.Agent;

/// <summary>
/// Deterministic detector for Plan mode (read-only first before risky/complex actions)
/// and safe target redaction for the live timeline UI and audit metadata.
/// </summary>
public static partial class AgentPlanDetector
{
    public static bool RequiresPlanMode(
        string? userMessage,
        ChatIntentClassification classification,
        bool manualPlanMode,
        bool autoPlanForComplex,
        out string reason)
    {
        if (manualPlanMode)
        {
            reason = "Plan mode attivato manualmente.";
            return true;
        }

        if (string.IsNullOrWhiteSpace(userMessage))
        {
            reason = string.Empty;
            return false;
        }

        string text = userMessage.Trim();

        if (ExplicitPlanCueRegex().IsMatch(text))
        {
            reason = "Richiesto piano prima di procedere.";
            return true;
        }

        if (!autoPlanForComplex)
        {
            reason = string.Empty;
            return false;
        }

        // Richiesta browser già specifica e non distruttiva: deve usare
        // subito Playwright/browser_fill_fields, non entrare in plan mode
        // solo perché il prompt contiene parole come "snapshot", "Chrome"
        // e "poi", che gonfiano categorie e connettori multi-passo.
        if (IsDirectBrowserRequest(text) && !DestructiveVerbRegex().IsMatch(text))
        {
            reason = string.Empty;
            return false;
        }

        bool hasRiskyVerb = RiskyOrWriteVerbRegex().IsMatch(text);
        bool hasMultiStepCue = MultiStepConnectorRegex().IsMatch(text);
        int categoryCount = BitOperations.PopCount((uint)classification.Categories);

        if (hasRiskyVerb && (hasMultiStepCue || categoryCount >= 2 || DestructiveVerbRegex().IsMatch(text)))
        {
            reason = DestructiveVerbRegex().IsMatch(text)
                ? "Richiesta potenzialmente rischiosa: prima analisi in sola lettura e piano."
                : "Richiesta multi-passo con modifiche: prima piano da approvare.";
            return true;
        }

        if (categoryCount >= 3 && hasMultiStepCue)
        {
            reason = "Richiesta complessa su più aree del PC: prima piano da approvare.";
            return true;
        }

        reason = string.Empty;
        return false;
    }


    private static bool IsDirectBrowserRequest(string text) =>
        DirectBrowserToolRegex().IsMatch(text) &&
        DirectBrowserActionRegex().IsMatch(text);

    /// <summary>
    /// Extracts a short, redacted target label for timeline display (never leaks secrets or raw full paths).
    /// </summary>
    public static string RedactToolTarget(string toolName, JsonElement arguments, string? activeApiKey = null)
    {
        if (arguments.ValueKind != JsonValueKind.Object)
        {
            return "—";
        }

        string? raw = TryPickString(arguments, "setting")
            ?? TryPickString(arguments, "category")
            ?? TryPickString(arguments, "app_name")
            ?? TryPickString(arguments, "target")
            ?? TryPickString(arguments, "action")
            ?? TryPickString(arguments, "service_name")
            ?? TryPickString(arguments, "process_name")
            ?? TryPickString(arguments, "window_title")
            ?? TryPickString(arguments, "control_name")
            ?? TryPickString(arguments, "log_name")
            ?? TryPickString(arguments, "query")
            ?? TryPickString(arguments, "pattern")
            ?? TryPickString(arguments, "change_id");

        if (raw is null)
        {
            if (arguments.TryGetProperty("pid", out JsonElement pidEl) && pidEl.ValueKind == JsonValueKind.Number)
            {
                raw = $"PID {pidEl.GetRawText()}";
            }
            else
            {
                string? path = TryPickString(arguments, "path")
                    ?? TryPickString(arguments, "file_path")
                    ?? TryPickString(arguments, "directory")
                    ?? TryPickString(arguments, "folder")
                    ?? TryPickString(arguments, "workspace");
                if (!string.IsNullOrWhiteSpace(path))
                {
                    raw = RedactPath(path);
                }
            }
        }

        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Equals(toolName, AgentDefaults.DiscoverToolsName, StringComparison.Ordinal)
                ? "tutte le categorie"
                : "sistema locale";
        }

        string scrubbed = SecretRedactor.Redact(raw, activeApiKey).Trim();
        scrubbed = UserProfilePathRegex().Replace(scrubbed, @"C:\Users\[USER]\");
        if (scrubbed.Length > 48)
        {
            scrubbed = scrubbed[..47].TrimEnd() + "…";
        }

        return scrubbed;
    }

    public static string RedactPath(string path)
    {
        string trimmed = path.Trim().Trim('"');
        if (trimmed.Length == 0)
        {
            return "—";
        }

        string scrubbed = SecretRedactor.Redact(trimmed, null);
        try
        {
            string fileName = Path.GetFileName(scrubbed.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (!string.IsNullOrWhiteSpace(fileName))
            {
                return fileName;
            }
        }
        catch
        {
            // Ignore malformed paths and fall back to user-segment redaction.
        }

        return UserProfilePathRegex().Replace(scrubbed, @"C:\Users\[USER]\");
    }

    public static string FormatReadableToolName(string toolName) =>
        toolName switch
        {
            "get_system_status" or "get_pc_status" => "Stato sistema",
            "list_processes" => "Elenco processi",
            "kill_process" => "Termina processo",
            "list_services" => "Elenco servizi",
            "read_event_log" => "Registro eventi",
            "list_installed_apps" => "App installate",
            "list_startup_items" => "Avvio automatico",
            "start_app" => "Avvia app",
            "list_directory" => "Elenca cartella",
            "search_files" => "Cerca file",
            "get_file_info" => "Dettagli file",
            "open_in_explorer" => "Apri Esplora file",
            "suspend_pc" => "Alimentazione PC",
            "capture_system_snapshot" => "Report PC",
            "compare_system_snapshots" => "Confronta report",
            "verify_snapshot_chain" => "Verifica integrità",
            "list_windows_settings" => "Impostazioni Windows",
            "set_windows_setting" => "Cambia impostazione",
            "undo_windows_setting" => "Ripristina impostazione",
            "elevated_helper" => "Helper elevato",
            "ui_list_windows" => "Finestre aperte",
            "ui_get_window_controls" => "Controlli finestra",
            "ui_click_control" => "Clic controllo",
            "ui_set_control_text" => "Scrivi testo UI",
            "ui_computer_use_fallback" => "Azione schermo",
            "os_media_status" => "Stato media",
            "os_media_control" => "Controllo media",
            "os_list_windows" => "Finestre aperte",
            "os_open_app" => "Apri app",
            "os_close_camera" => "Chiudi Fotocamera",
            "os_window_action" => "Gestisci finestra",
            "os_open_file" => "Apri file",
            "os_search_and_open_file" => "Cerca e apri file",
            "os_file_write_text" => "Modifica file",
            "rename_file" => "Rinomina file",
            "agent_undo" => "Annulla ultima azione",
            AgentDefaults.DiscoverToolsName => "Cerca strumenti",
            AgentDefaults.RunSubagentsToolName => "Subagenti paralleli",
            "load_skill" => "Carica skill",
            "worker_status" => "Stato operaio delegato",
            "worker_list_workflows" => "Elenco flussi automazione",
            "worker_run_workflow" => "Avvia flusso delegato",
            _ when toolName.StartsWith("mcp__", StringComparison.OrdinalIgnoreCase) => "MCP · " + toolName[5..].Replace("__", " / ").Replace('_', ' '),
            _ => toolName.Replace('_', ' ')
        };

    private static string? TryPickString(JsonElement obj, string propertyName)
    {
        if (obj.TryGetProperty(propertyName, out JsonElement el) && el.ValueKind == JsonValueKind.String)
        {
            string? val = el.GetString();
            return string.IsNullOrWhiteSpace(val) ? null : val;
        }

        return null;
    }


    [GeneratedRegex(
        @"\b(playwright|browser_fill_fields|browser_navigate|browser_read_page|browser_click|browser_tabs)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DirectBrowserToolRegex();

    [GeneratedRegex(
        @"\b(compila\w*|imposta\w*|seleziona\w*|apri\w*|leggi\w*|cerca\w*|clicca\w*|campo|modulo|form|pagina|scheda)\b|https?://[^\s]+",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DirectBrowserActionRegex();

    [GeneratedRegex(
        @"\b(fai\s+un\s+piano|prima\s+pianifica|pianifica\s+prima|modalit[aà]\s+piano|plan\s+mode|mostra(mi)?\s+il\s+piano\s+prima)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ExplicitPlanCueRegex();

    [GeneratedRegex(
        @"\b(elimina\w*|cancella\w*|rimuov\w*|termina\w*|uccidi\w*|kill|formatta\w*|disinstalla\w*|sovrascrivi\w*|riavvia\s+(il\s+)?(servizio|pc|computer)|resetta\w*)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DestructiveVerbRegex();

    [GeneratedRegex(
        @"\b(elimina|cancella|rimuovi|termina|uccidi|kill|formatta|disinstalla|sovrascrivi|riavvia|modifica|cambia|imposta|scrivi|sposta|rinomina|chiudi|iberna|pulisc[ia]|ripara|refactor)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RiskyOrWriteVerbRegex();

    [GeneratedRegex(
        @"\b(e\s+poi|poi|dopo\s+di\s+ch[eé]|dopo|quindi|infine|prima\s+.{3,}\s+e\s+dopo|inoltre|successivamente)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex MultiStepConnectorRegex();

    [GeneratedRegex(@"(?i)[a-z]:\\users\\[^\\]+\\", RegexOptions.CultureInvariant)]
    private static partial Regex UserProfilePathRegex();
}
