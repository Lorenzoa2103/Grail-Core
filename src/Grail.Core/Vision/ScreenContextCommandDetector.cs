using System.Text.RegularExpressions;

namespace Grail.Core.Vision;

public enum ScreenCommandKind
{
    None,
    DescribeCurrentView,
    SummarizePage,
    WhereToClick,
    CheckEyesStatus
}

public sealed record ScreenCommandMatch(ScreenCommandKind Kind, string? TargetQuery);

/// <summary>
/// Deterministic detector for natural-language screen context questions
/// ("cosa sto guardando?", "riassumi questa pagina", "dove clicco per...?").
/// </summary>
public static partial class ScreenContextCommandDetector
{
    public static ScreenCommandMatch Detect(string? userMessage)
    {
        if (string.IsNullOrWhiteSpace(userMessage))
        {
            return new ScreenCommandMatch(ScreenCommandKind.None, null);
        }

        string trimmed = userMessage.Trim();

        Match whereMatch = WhereToClickRegex().Match(trimmed);
        if (whereMatch.Success)
        {
            string query = whereMatch.Groups["target"].Value.Trim().TrimEnd('?', '.', '!');
            if (query.Length > 120)
            {
                query = query[..120].Trim();
            }

            return new ScreenCommandMatch(
                ScreenCommandKind.WhereToClick,
                string.IsNullOrWhiteSpace(query) ? null : query);
        }

        if (SummarizePageRegex().IsMatch(trimmed))
        {
            return new ScreenCommandMatch(ScreenCommandKind.SummarizePage, null);
        }

        if (DescribeCurrentViewRegex().IsMatch(trimmed))
        {
            return new ScreenCommandMatch(ScreenCommandKind.DescribeCurrentView, null);
        }

        if (CheckEyesStatusRegex().IsMatch(trimmed))
        {
            return new ScreenCommandMatch(ScreenCommandKind.CheckEyesStatus, null);
        }

        return new ScreenCommandMatch(ScreenCommandKind.None, null);
    }

    /// <summary>
    /// Detects when an AI model erroneously claims it cannot see or access the screen
    /// despite Copilot Eyes being enabled.
    /// </summary>
    public static bool LooksLikeScreenAccessDenial(string? replyText)
    {
        if (string.IsNullOrWhiteSpace(replyText))
        {
            return false;
        }

        return ScreenAccessDenialRegex().IsMatch(replyText);
    }

    [GeneratedRegex(
        @"\b(cosa\s+sto\s+guardando|che\s+sto\s+guardando|cosa\s+c['’]?[eè]\s+sullo\s+schermo|che\s+c['’]?[eè]\s+sullo\s+schermo|cosa\s+vedi\s*(sullo\s+schermo|adesso|ora|qui)?|che\s+vedi\s*(sullo\s+schermo|adesso|ora)?|dimmi\s+(cosa|che)\s+vedi|che\s+(finestra|app|applicazione|programma|schermata)\s+(sto\s+guardando|ho\s+apert[oa]|c['’]?[eè]\s+apert[oa])|che\s+pagina\s+[eè]\s+questa|guarda\s+(il\s+mio\s+|lo\s+)?schermo|descrivi(mi)?\s+(lo\s+schermo|la\s+schermata|cosa\s+vedi)|vedi\s+cosa\s+ho\s+aperto|what\s+am\s+i\s+looking\s+at|what\s+do\s+you\s+see|what\s+is\s+on\s+my\s+screen|what['’]s\s+on\s+my\s+screen)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DescribeCurrentViewRegex();

    [GeneratedRegex(
        @"\b((mi\s+)?vedi\s+(il\s+mio\s+|lo\s+)?schermo|(mi\s+)?riesci\s+a\s+vedere\s+(il\s+mio\s+|lo\s+)?schermo|puoi\s+(vedere|guardare)\s+(il\s+mio\s+|lo\s+)?schermo|stai\s+guardando\s+(il\s+mio\s+|lo\s+)?schermo|hai\s+gli\s+occhi\s+attivi|gli\s+occhi(\s+co-?pilota)?\s+(sono\s+attivi|funzionano)|vedi\s+quello\s+che\s+(faccio|vedo)|can\s+you\s+see\s+my\s+screen|are\s+your\s+eyes\s+on)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CheckEyesStatusRegex();

    [GeneratedRegex(
        @"\b(non\s+(posso|riesco\s+a|sono\s+in\s+grado\s+di)\s+(vedere|guardare|osservare|accedere\s+a(l)?|leggere)\s+(il\s+tuo\s+|lo\s+)?schermo|non\s+ho\s+(accesso|la\s+possibilit[àa]\s+di\s+vedere)\s+(continuo\s+)?(al\s+tuo|allo|al|il\s+tuo|lo)\s+schermo|non\s+vedo\s+(il\s+tuo\s+|lo\s+)?schermo|per\s+(motivi\s+di\s+)?privacy\s+non\s+(posso|ho\s+accesso\s+a)\s+(vedere|guardare|monitorare|lo\s+schermo)|non\s+ho\s+occhi|cannot\s+see\s+your\s+screen|can['’]t\s+see\s+your\s+screen|don['’]t\s+have\s+access\s+to\s+your\s+screen)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ScreenAccessDenialRegex();

    [GeneratedRegex(
        @"\b(riassumi(mi)?\s+(questa\s+|questo\s+)?(pagina|schermata|lo\s+schermo|file|modulo|codice|quello\s+che\s+vedo|cosa\s+sto\s+guardando|cosa\s+fa\s+(questo\s+)?(file|modulo|codice))|fammi\s+un\s+riassunto\s+di\s+questa\s+pagina|summarize\s+this\s+(page|screen|file))\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SummarizePageRegex();

    [GeneratedRegex(
        @"\b(?:dove\s+(?:devo\s+)?clicc(?:o|are)\s+(?:per\s+)?|dove\s+(?:devo\s+)?prem(?:o|ere)\s+(?:per\s+)?|qual\s+[eè]\s+il\s+pulsante\s+(?:per\s+)?|trova\s+il\s+pulsante\s+(?:per\s+)?|where\s+do\s+i\s+click\s+(?:to\s+)?)(?<target>.+)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex WhereToClickRegex();
}

