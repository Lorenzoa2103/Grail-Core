namespace Grail.Core.Config;

/// <summary>
/// Descrive una voce della navigazione laterale delle Impostazioni di Grail.
/// I nomi sono sempre in italiano semplice e privi di prefissi numerici.
/// </summary>
public sealed record SettingsNavigationItem(
    string Key,
    string Group,
    string Title,
    string Description,
    string IconName,
    bool IsAdvanced,
    IReadOnlyList<string> Keywords,
    IReadOnlyList<string> Aliases);

/// <summary>
/// Catalogo unico e ordinato delle sezioni Impostazioni (usato dalla sidebar WPF e dalla ricerca).
/// </summary>
public static class SettingsNavigationCatalog
{
    public const string DefaultKey = "gemini";

    public const string GroupEssentials = "Essenziali";
    public const string GroupCopilot = "Co-pilota";
    public const string GroupBackupAndAccess = "Backup e accesso";
    public const string GroupVerification = "Accedi agli strumenti sviluppatore";
    public const string GroupAdvanced = "Avanzate";
    public const string GroupPinned = "Fissate";

    public static IReadOnlyList<SettingsNavigationItem> All { get; } =
    [
        new(
            Key: "gemini",
            Group: GroupEssentials,
            Title: "Modelli AI",
            Description: "Scegli il motore AI (Gemini, Groq, OpenRouter o Ollama locale) e gestisci le chiavi.",
            IconName: "Sparkle20",
            IsAdvanced: false,
            Keywords: ["ai", "modelli", "gemini", "groq", "openrouter", "ollama", "qwen", "deepseek", "chiave", "api", "cascata", "token", "quota", "cervello", "locale"],
            Aliases: ["ai", "brain", "models", "groq", "openrouter", "custom"]),
        new(
            Key: "deps",
            Group: GroupEssentials,
            Title: "Dipendenze e avvio",
            Description: "Installa gli strumenti gratuiti e riapri la configurazione iniziale guidata.",
            IconName: "ArrowDownload20",
            IsAdvanced: false,
            Keywords: ["dipendenze", "installa", "avvio", "primo avvio", "wizard", "sentry", "crash", "ollama", "node", "python", "playwright", "n8n", "rustdesk", "tailscale"],
            Aliases: ["dependencies", "dipendenze", "sentry", "ollama", "install"]),
        new(
            Key: "presence",
            Group: GroupEssentials,
            Title: "Presenza e widget",
            Description: "Icona vicino all'orologio e orbe volante trascinabile sullo schermo.",
            IconName: "Window20",
            IsAdvanced: false,
            Keywords: ["presenza", "widget", "orbe", "tray", "icona", "barra", "volante", "mini chat", "jarvis"],
            Aliases: ["widget", "tray", "orb"]),
        new(
            Key: "memory",
            Group: GroupEssentials,
            Title: "Memoria",
            Description: "Ricordi locali, preferenze e abitudini salvati solo su questo PC.",
            IconName: "Database20",
            IsAdvanced: false,
            Keywords: ["memoria", "ricordi", "fatti", "abitudini", "persona", "profilo", "privacy", "locale"],
            Aliases: ["memoria", "facts", "ricordi"]),

        new(
            Key: "voice",
            Group: GroupCopilot,
            Title: "Voce",
            Description: "Voce solo Gemini Live: microfono verde acceso, rosso spento.",
            IconName: "Mic20",
            IsAdvanced: false,
            Keywords: ["voce", "microfono", "mic", "gemini live", "audio", "parla", "cuffie"],
            Aliases: ["voce", "mic", "voicechat"]),
        new(
            Key: "eyes",
            Group: GroupCopilot,
            Title: "Occhi",
            Description: "Sempre attivi con Grail aperto: finestra attiva, pausa automatica sui campi sensibili.",
            IconName: "Eye20",
            IsAdvanced: false,
            Keywords: ["occhi", "schermo", "visione", "privacy", "password", "carte", "codici", "finestra", "screen"],
            Aliases: ["occhi", "screen", "schermo", "vision"]),
        new(
            Key: "browser",
            Group: GroupCopilot,
            Title: "Browser",
            Description: "Aiuto guidato sul tuo browser reale: invia/paga subito se richiesto, password e CAPTCHA bloccati.",
            IconName: "Globe20",
            IsAdvanced: false,
            Keywords: ["browser", "chrome", "edge", "playwright", "estensione", "web", "moduli", "pagine"],
            Aliases: ["playwright", "web"]),

        new(
            Key: "github",
            Group: GroupBackupAndAccess,
            Title: "Backup GitHub",
            Description: "Salva copie cifrate dei report sul tuo repository GitHub privato.",
            IconName: "CloudSync20",
            IsAdvanced: false,
            Keywords: ["backup", "github", "sync", "sincronizza", "report", "token", "frase segreta", "ripristina", "repository", "cloud"],
            Aliases: ["backup", "sync"]),
        new(
            Key: "remote",
            Group: GroupBackupAndAccess,
            Title: "Controllo remoto",
            Description: "RustDesk per il desktop dal telefono. Tailscale sta in fondo alla scheda Dashboard.",
            IconName: "Desktop20",
            IsAdvanced: false,
            Keywords: ["remoto", "controllo remoto", "rustdesk", "telefono", "desktop", "pc2"],
            Aliases: ["rustdesk", "remoto", "desktop"]),
        new(
            Key: "files",
            Group: GroupBackupAndAccess,
            Title: "Cartelle autorizzate",
            Description: "Scegli quali cartelle Grail può consultare sul tuo computer.",
            IconName: "Folder20",
            IsAdvanced: false,
            Keywords: ["cartelle", "file", "documenti", "autorizzate", "permessi", "esplora", "percorsi", "lettura"],
            Aliases: ["cartelle", "folders", "file"]),

        new(
            Key: "agy",
            Group: GroupAdvanced,
            Title: "Ponte Antigravity",
            Description: "Ponte per far coordinare Antigravity CLI da Muse da remoto: percorso agy.exe e cartelle progetto consentite.",
            IconName: "Code20",
            IsAdvanced: true,
            Keywords: ["agy", "antigravity", "ponte", "codice", "cli", "workspace", "progetto", "timeout", "sviluppo", "muse"],
            Aliases: ["antigravity", "code"]),
        new(
            Key: "agentlink",
            Group: GroupAdvanced,
            Title: "Muse e collegamento",
            Description: "Canale protetto per scambiare riepiloghi e indicazioni con Muse.",
            IconName: "PlugConnected20",
            IsAdvanced: true,
            Keywords: ["muse", "agentlink", "server", "render", "chiave", "ponte", "collegamento", "polling", "indicazioni"],
            Aliases: ["muse", "bridge"]),
        new(
            Key: "wol",
            Group: GroupAdvanced,
            Title: "Risveglio remoto",
            Description: "Informazioni di rete e guida per accendere il PC da lontano.",
            IconName: "Power20",
            IsAdvanced: true,
            Keywords: ["wol", "wake", "wake on lan", "risveglio", "accendi", "mac", "router", "bios", "ethernet", "standby", "ibernazione"],
            Aliases: ["wakeonlan", "risveglio"]),
        new(
            Key: "observer",
            Group: GroupAdvanced,
            Title: "Osservatore PC",
            Description: "Sempre attivo con Grail aperto: salute del PC e avvisi importanti.",
            IconName: "Pulse20",
            IsAdvanced: true,
            Keywords: ["osservatore", "salute", "controllo", "sfondo", "background", "notifiche", "avvisi", "disco", "errori"],
            Aliases: ["osservatore", "health"]),
        new(
            Key: "integrations",
            Group: GroupEssentials,
            Title: "Email e calendario",
            Description: "Email IMAP e calendario ICS privati in sola lettura, per briefing e promemoria.",
            IconName: "Mail20",
            IsAdvanced: false,
            Keywords: ["email", "posta", "mail", "imap", "calendario", "ics", "integrazioni", "appuntamenti", "briefing"],
            Aliases: ["email", "calendar", "calendario"]),
        new(
            Key: "skills",
            Group: GroupAdvanced,
            Title: "Skill e strumenti",
            Description: "Pacchetti di capacità locali, server MCP e subagenti.",
            IconName: "PuzzlePiece20",
            IsAdvanced: true,
            Keywords: ["skill", "mcp", "subagenti", "strumenti", "plugin", "estensioni", "pacchetti"],
            Aliases: ["mcp", "subagents", "strumenti"]),
        new(
            Key: "perception",
            Group: GroupAdvanced,
            Title: "Percezione e avvisi",
            Description: "Ore silenziose, budget notifiche, promemoria e riepiloghi.",
            IconName: "Alert20",
            IsAdvanced: true,
            Keywords: ["percezione", "avvisi", "notifiche", "silenziose", "ore", "promemoria", "briefing", "eventi"],
            Aliases: ["briefing", "reminders", "notifiche"]),
        new(
            Key: "autonomy",
            Group: GroupAdvanced,
            Title: "Autonomia sicura",
            Description: "Permessi temporanei, regole cartelle, coda assenza e autodiagnosi.",
            IconName: "ShieldCheckmark20",
            IsAdvanced: true,
            Keywords: ["autonomia", "permessi", "temporanei", "sicurezza", "regole", "coda", "assenza", "diagnosi", "autodiagnosi"],
            Aliases: ["diagnostics", "leases", "away", "sicurezza"]),
        new(
            Key: "worker",
            Group: GroupAdvanced,
            Title: "Automazioni",
            Description: "Operaio delegato con n8n locale o Zapier per flussi ripetitivi.",
            IconName: "Flash20",
            IsAdvanced: true,
            Keywords: ["automazioni", "operaio", "delegato", "n8n", "zapier", "webhook", "flussi", "workflow"],
            Aliases: ["n8n", "zapier", "automation", "automazioni", "operaio"]),
        new(
            Key: "checklist",
            Group: GroupVerification,
            Title: "Accedi agli strumenti sviluppatore",
            Description: "Collaudo guidato per sviluppatori: prove locali e remote con misure RAM prima e dopo.",
            IconName: "ClipboardCheckmark20",
            IsAdvanced: true,
            Keywords: ["collaudo", "checklist", "test", "prove", "ram", "verifica", "qa", "pass", "fail", "sviluppatore", "strumenti sviluppatore"],
            Aliases: ["collaudo", "test", "qa", "developer", "sviluppatore"])
    ];

    public static IReadOnlyList<string> GroupOrder { get; } =
    [
        GroupEssentials,
        GroupCopilot,
        GroupBackupAndAccess,
        GroupVerification,
        GroupAdvanced
    ];

    /// <summary>
    /// Risolve una chiave o un alias (anche legacy) nella chiave canonica del catalogo.
    /// </summary>
    public static string ResolveKey(string? stepKey)
    {
        if (string.IsNullOrWhiteSpace(stepKey))
        {
            return DefaultKey;
        }

        string normalized = stepKey.Trim();
        foreach (SettingsNavigationItem item in All)
        {
            if (string.Equals(item.Key, normalized, StringComparison.OrdinalIgnoreCase) ||
                item.Aliases.Any(alias => string.Equals(alias, normalized, StringComparison.OrdinalIgnoreCase)))
            {
                return item.Key;
            }
        }

        return DefaultKey;
    }

    public static SettingsNavigationItem FindByKey(string? stepKey)
    {
        string key = ResolveKey(stepKey);
        return All.First(item => string.Equals(item.Key, key, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Filtra le voci in base al testo cercato e al toggle "Mostra opzioni avanzate".
    /// Durante una ricerca attiva (query non vuota) include anche le voci avanzate così l'utente trova sempre ciò che cerca.
    /// </summary>
    public static IReadOnlyList<SettingsNavigationItem> Filter(string? query, bool showAdvanced)
    {
        string trimmed = query?.Trim() ?? string.Empty;
        if (trimmed.Length == 0)
        {
            return showAdvanced
                ? All
                : All.Where(item => !item.IsAdvanced).ToArray();
        }

        string[] tokens = trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return All.Where(item => MatchesAllTokens(item, tokens)).ToArray();
    }

    /// <summary>
    /// Task 69: le voci fissate col pin vanno in alto (nell'ordine in cui sono
    /// state fissate), le altre restano sotto nel loro ordine di catalogo.
    /// Sfissando una voce, torna da sola nella sua posizione in ordine.
    /// </summary>
    public static IReadOnlyList<SettingsNavigationItem> OrderWithPinned(
        IReadOnlyList<SettingsNavigationItem> matches,
        IReadOnlyList<string>? pinnedKeys)
    {
        if (pinnedKeys is null || pinnedKeys.Count == 0)
        {
            return matches;
        }

        var pinned = new List<SettingsNavigationItem>();
        foreach (string key in pinnedKeys)
        {
            SettingsNavigationItem? item = matches.FirstOrDefault(
                m => string.Equals(m.Key, key, StringComparison.OrdinalIgnoreCase));
            if (item is not null && !pinned.Contains(item))
            {
                pinned.Add(item);
            }
        }

        if (pinned.Count == 0)
        {
            return matches;
        }

        return pinned.Concat(matches.Where(m => !pinned.Contains(m))).ToArray();
    }

    public static bool IsPinned(string key, IReadOnlyList<string>? pinnedKeys) =>
        pinnedKeys is not null &&
        pinnedKeys.Any(k => string.Equals(k, key, StringComparison.OrdinalIgnoreCase));

    private static bool MatchesAllTokens(SettingsNavigationItem item, string[] tokens)
    {
        foreach (string token in tokens)
        {
            bool matched =
                item.Title.Contains(token, StringComparison.OrdinalIgnoreCase) ||
                item.Group.Contains(token, StringComparison.OrdinalIgnoreCase) ||
                item.Description.Contains(token, StringComparison.OrdinalIgnoreCase) ||
                item.Key.Contains(token, StringComparison.OrdinalIgnoreCase) ||
                item.Keywords.Any(k => k.Contains(token, StringComparison.OrdinalIgnoreCase));

            if (!matched)
            {
                return false;
            }
        }

        return true;
    }
}
