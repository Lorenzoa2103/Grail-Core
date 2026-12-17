using System.Text.RegularExpressions;

namespace Grail.Core.Vision;

public enum ScreenCommandKind
{
    None,
    DescribeCurrentView,
    SummarizePage,
    WhereToClick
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

        return new ScreenCommandMatch(ScreenCommandKind.None, null);
    }

    [GeneratedRegex(
        @"\b(cosa\s+sto\s+guardando|che\s+sto\s+guardando|cosa\s+c['’]?[eè]\s+sullo\s+schermo|che\s+c['’]?[eè]\s+sullo\s+schermo|cosa\s+vedi\s+sullo\s+schermo|che\s+finestra\s+sto\s+guardando|che\s+pagina\s+[eè]\s+questa|what\s+am\s+i\s+looking\s+at|what\s+is\s+on\s+my\s+screen|what['’]s\s+on\s+my\s+screen)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DescribeCurrentViewRegex();

    [GeneratedRegex(
        @"\b(riassumi\s+(questa\s+)?(pagina|schermata|lo\s+schermo|quello\s+che\s+vedo|cosa\s+sto\s+guardando)|fammi\s+un\s+riassunto\s+di\s+questa\s+pagina|summarize\s+this\s+(page|screen))\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SummarizePageRegex();

    [GeneratedRegex(
        @"\b(?:dove\s+(?:devo\s+)?clicc(?:o|are)\s+(?:per\s+)?|dove\s+(?:devo\s+)?prem(?:o|ere)\s+(?:per\s+)?|qual\s+[eè]\s+il\s+pulsante\s+(?:per\s+)?|trova\s+il\s+pulsante\s+(?:per\s+)?|where\s+do\s+i\s+click\s+(?:to\s+)?)(?<target>.+)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex WhereToClickRegex();
}

