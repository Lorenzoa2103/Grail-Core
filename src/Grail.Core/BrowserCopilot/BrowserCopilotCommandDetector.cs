using System.Text.RegularExpressions;

namespace Grail.Core.BrowserCopilot;

public enum BrowserCopilotChatCommandKind
{
    None,
    PlanFormFill,
    ConfirmFormFill,
    CancelFormFill,
    ReadActiveBrowserPage,
    ListGrantedTabs
}

public sealed record BrowserCopilotChatCommand(
    BrowserCopilotChatCommandKind Kind,
    IReadOnlyDictionary<string, string>? InlineFieldValues = null);

/// <summary>
/// Deterministic zero-LLM detector for natural Italian/English browser co-pilot commands
/// such as "Grail, compila questa pagina", "conferma compilazione", or "leggi questa pagina nel browser".
/// </summary>
public static partial class BrowserCopilotCommandDetector
{
    public static BrowserCopilotChatCommand Detect(string? message, bool hasPendingFormPlan = false)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return new BrowserCopilotChatCommand(BrowserCopilotChatCommandKind.None);
        }

        string trimmed = message.Trim();

        if (hasPendingFormPlan)
        {
            if (ConfirmFillRegex().IsMatch(trimmed))
            {
                return new BrowserCopilotChatCommand(BrowserCopilotChatCommandKind.ConfirmFormFill);
            }

            if (CancelFillRegex().IsMatch(trimmed))
            {
                return new BrowserCopilotChatCommand(BrowserCopilotChatCommandKind.CancelFormFill);
            }
        }

        if (PlanFormFillRegex().IsMatch(trimmed))
        {
            return new BrowserCopilotChatCommand(
                BrowserCopilotChatCommandKind.PlanFormFill,
                ExtractInlineFieldValues(trimmed));
        }

        if (ListTabsRegex().IsMatch(trimmed))
        {
            return new BrowserCopilotChatCommand(BrowserCopilotChatCommandKind.ListGrantedTabs);
        }

        if (ReadBrowserPageRegex().IsMatch(trimmed))
        {
            return new BrowserCopilotChatCommand(BrowserCopilotChatCommandKind.ReadActiveBrowserPage);
        }

        return new BrowserCopilotChatCommand(BrowserCopilotChatCommandKind.None);
    }

    private static IReadOnlyDictionary<string, string>? ExtractInlineFieldValues(string text)
    {
        var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match m in InlinePairRegex().Matches(text))
        {
            string key = m.Groups["k"].Value.Trim();
            string val = m.Groups["v"].Value.Trim().Trim('"', '\'');
            if (!string.IsNullOrWhiteSpace(key) && !string.IsNullOrWhiteSpace(val))
            {
                dict[key] = val;
            }
        }

        return dict.Count > 0 ? dict : null;
    }

    [GeneratedRegex(@"^(?:grail[,:\s]+)?(?:conferma(?:\s+la)?\s+compilazione|procedi\s+con\s+la\s+compilazione|s[ìi],?\s*compila(?:\s+ora)?|approva\s+compilazione)\.?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ConfirmFillRegex();

    [GeneratedRegex(@"^(?:grail[,:\s]+)?(?:annulla(?:\s+la)?\s+compilazione|annulla\s+modulo|non\s+compilare)\.?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CancelFillRegex();

    [GeneratedRegex(@"\b(?:compila|riempi|fill(?:\s+out)?)\s+(?:questa\s+pagina|questo\s+modulo|il\s+modulo|this\s+page|this\s+form|the\s+form)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PlanFormFillRegex();

    [GeneratedRegex(@"\b(?:quali\s+schede|elenca\s+(?:le\s+)?schede|schede\s+(?:del\s+)?browser|schede\s+concesse|browser\s+tabs)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ListTabsRegex();

    [GeneratedRegex(@"\b(?:leggi|analizza|ispeziona)\s+(?:questa\s+pagina|la\s+pagina)\s+(?:nel|del)\s+browser\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ReadBrowserPageRegex();

    [GeneratedRegex(@"(?<k>nome|cognome|email|e-mail|telefono|citt[àa]|indirizzo|cap|azienda|ruolo|sito)\s*(?::|=)\s*(?<v>[^,;\n]+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex InlinePairRegex();
}

