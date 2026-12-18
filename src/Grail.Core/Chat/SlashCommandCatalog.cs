using System.Text;
using Grail.Core.Skills;

namespace Grail.Core.Chat;

public enum SlashCommandKind
{
    BuiltInAction,
    Maintenance,
    Navigation,
    PromptTemplate,
    Skill
}

public sealed record SlashCommandItem(
    string Command,
    string Category,
    string Description,
    string Usage,
    SlashCommandKind Kind,
    string? Target = null,
    bool AcceptsArguments = false);

/// <summary>
/// Deterministic catalog, autocomplete filter, and parser for Grail Chat slash commands ("/").
/// Covers mandatory core commands (including /report), navigation, maintenance, SafeAutonomy,
/// and currently active local skills.
/// </summary>
public static class SlashCommandCatalog
{
    private static readonly IReadOnlyList<SlashCommandItem> BaseCommands =
    [
        new("/report", "Report", "Acquisisci un nuovo report PC, verifica integrità e invia su GitHub", "/report", SlashCommandKind.BuiltInAction, "report"),
        new("/plan", "Chat", "Attiva o disattiva il Plan mode (sola lettura con piano)", "/plan", SlashCommandKind.BuiltInAction, "plan"),
        new("/new", "Chat", "Avvia una nuova conversazione vuota", "/new", SlashCommandKind.BuiltInAction, "new"),
        new("/rename", "Chat", "Rinomina la sessione attiva", "/rename Nuovo titolo", SlashCommandKind.BuiltInAction, "rename", AcceptsArguments: true),
        new("/health", "Manutenzione", "Controlla subito CPU, RAM, dischi e servizi del PC", "/health", SlashCommandKind.Maintenance, "health"),
        new("/disk", "Manutenzione", "Analizza lo spazio su disco (es. /disk C:\\)", "/disk [percorso]", SlashCommandKind.Maintenance, "disk", AcceptsArguments: true),
        new("/clean", "Manutenzione", "Anteprima file temporanei spostabili in quarantena", "/clean", SlashCommandKind.Maintenance, "clean"),
        new("/diagnosi", "Autonomia", "Esegui autodiagnosi delle capacità di Grail", "/diagnosi", SlashCommandKind.PromptTemplate, "esegui autodiagnosi"),
        new("/away", "Autonomia", "Attiva la modalità assenza sicura (o /away off)", "/away [off]", SlashCommandKind.PromptTemplate, "attiva modalità assenza", AcceptsArguments: true),
        new("/windows", "Funzioni", "Apri Impostazioni Windows e manutenzione", "/windows", SlashCommandKind.Navigation, "windows"),
        new("/agy", "Funzioni", "Apri AGY CLI oppure delega una richiesta di codice", "/agy [richiesta]", SlashCommandKind.Navigation, "agy", AcceptsArguments: true),
        new("/muse", "Funzioni", "Apri il collegamento Muse e controllo remoto", "/muse", SlashCommandKind.Navigation, "agentlink"),
        new("/github", "Funzioni", "Apri Backup GitHub cifrato e ripristino report", "/github", SlashCommandKind.Navigation, "github"),
        new("/dashboard", "Funzioni", "Apri la scheda Dashboard Web / PC remoto", "/dashboard", SlashCommandKind.Navigation, "frontend"),
        new("/settings", "Funzioni", "Apri le Impostazioni guidate", "/settings", SlashCommandKind.Navigation, "settings"),
        new("/help", "Aiuto", "Mostra l'elenco dei comandi e delle skill disponibili", "/help", SlashCommandKind.BuiltInAction, "help")
    ];

    public static IReadOnlyList<SlashCommandItem> BuildCatalog(IReadOnlyList<SkillEntry>? activeSkills = null)
    {
        var items = new List<SlashCommandItem>(BaseCommands.Count + (activeSkills?.Count ?? 0));
        items.AddRange(BaseCommands);

        if (activeSkills is { Count: > 0 })
        {
            var seen = new HashSet<string>(BaseCommands.Select(c => c.Command), StringComparer.OrdinalIgnoreCase);
            foreach (SkillEntry skill in activeSkills)
            {
                if (!skill.IsEnabled || !skill.IsValid || string.IsNullOrWhiteSpace(skill.Slug))
                {
                    continue;
                }

                string cmd = "/" + skill.Slug.Trim().ToLowerInvariant();
                if (!seen.Add(cmd))
                {
                    continue;
                }

                string desc = string.IsNullOrWhiteSpace(skill.Description)
                    ? $"Usa la skill {skill.Name}"
                    : skill.Description.Trim();
                items.Add(new SlashCommandItem(
                    Command: cmd,
                    Category: "Skill",
                    Description: desc,
                    Usage: $"{cmd} [richiesta]",
                    Kind: SlashCommandKind.Skill,
                    Target: skill.Slug.Trim(),
                    AcceptsArguments: true));
            }
        }

        return items;
    }

    public static bool ShouldShowAutocomplete(string? inputText)
    {
        if (string.IsNullOrEmpty(inputText))
        {
            return false;
        }

        if (!inputText.StartsWith('/'))
        {
            return false;
        }

        // Only show while typing the command token (first line, no whitespace yet).
        return inputText.IndexOfAny([' ', '\t', '\r', '\n']) < 0;
    }

    public static IReadOnlyList<SlashCommandItem> Filter(IReadOnlyList<SlashCommandItem> catalog, string? inputText)
    {
        if (!ShouldShowAutocomplete(inputText))
        {
            return [];
        }

        string query = inputText!.Trim();
        if (query == "/")
        {
            return catalog;
        }

        string needle = query[1..];
        var prefixMatches = new List<SlashCommandItem>();
        var containsMatches = new List<SlashCommandItem>();

        foreach (SlashCommandItem item in catalog)
        {
            if (item.Command.StartsWith(query, StringComparison.OrdinalIgnoreCase))
            {
                prefixMatches.Add(item);
            }
            else if (item.Command.Contains(needle, StringComparison.OrdinalIgnoreCase) ||
                     item.Description.Contains(needle, StringComparison.OrdinalIgnoreCase) ||
                     item.Category.Contains(needle, StringComparison.OrdinalIgnoreCase))
            {
                containsMatches.Add(item);
            }
        }

        prefixMatches.AddRange(containsMatches);
        return prefixMatches;
    }

    public static bool TryParse(
        string? inputText,
        IReadOnlyList<SlashCommandItem> catalog,
        out SlashCommandItem? command,
        out string arguments)
    {
        command = null;
        arguments = string.Empty;

        if (string.IsNullOrWhiteSpace(inputText))
        {
            return false;
        }

        string trimmed = inputText.Trim();
        if (!trimmed.StartsWith('/'))
        {
            return false;
        }

        int splitIndex = trimmed.IndexOfAny([' ', '\t', '\r', '\n']);
        string token = splitIndex < 0 ? trimmed : trimmed[..splitIndex];
        string args = splitIndex < 0 ? string.Empty : trimmed[(splitIndex + 1)..].Trim();

        foreach (SlashCommandItem item in catalog)
        {
            if (string.Equals(item.Command, token, StringComparison.OrdinalIgnoreCase))
            {
                command = item;
                arguments = args;
                return true;
            }
        }

        return false;
    }

    public static string BuildHelpMarkdown(IReadOnlyList<SlashCommandItem> catalog)
    {
        var sb = new StringBuilder();
        sb.AppendLine("### Comandi rapidi (`/`)");
        sb.AppendLine();
        sb.AppendLine("| Comando | Categoria | Descrizione |");
        sb.AppendLine("| :--- | :--- | :--- |");
        foreach (SlashCommandItem item in catalog)
        {
            string desc = item.Description.Replace("|", "·", StringComparison.Ordinal);
            sb.AppendLine($"| `{item.Usage}` | {item.Category} | {desc} |");
        }

        sb.AppendLine();
        sb.Append("Digita `/` nella casella messaggio per aprire il menu di completamento automatico.");
        return sb.ToString();
    }
}
