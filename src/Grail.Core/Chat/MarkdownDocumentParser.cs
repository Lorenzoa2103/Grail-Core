using System.Text;

namespace Grail.Core.Chat;

public abstract record MarkdownBlock;

public sealed record MarkdownHeadingBlock(int Level, IReadOnlyList<MarkdownInline> Inlines) : MarkdownBlock;

public sealed record MarkdownParagraphBlock(IReadOnlyList<MarkdownInline> Inlines) : MarkdownBlock;

public sealed record MarkdownListBlock(bool Ordered, IReadOnlyList<IReadOnlyList<MarkdownInline>> Items) : MarkdownBlock;

public sealed record MarkdownCodeBlock(string Language, string Code) : MarkdownBlock;

public sealed record MarkdownTableBlock(
    IReadOnlyList<IReadOnlyList<MarkdownInline>> Headers,
    IReadOnlyList<IReadOnlyList<IReadOnlyList<MarkdownInline>>> Rows) : MarkdownBlock;

public sealed record MarkdownThematicBreakBlock : MarkdownBlock;

public abstract record MarkdownInline;

public sealed record MarkdownTextInline(string Text) : MarkdownInline;

public sealed record MarkdownBoldInline(string Text) : MarkdownInline;

public sealed record MarkdownItalicInline(string Text) : MarkdownInline;

public sealed record MarkdownBoldItalicInline(string Text) : MarkdownInline;

public sealed record MarkdownCodeInline(string Code) : MarkdownInline;

public sealed record MarkdownLinkInline(string Label, string Url) : MarkdownInline;

/// <summary>
/// Lightweight, zero-dependency Markdown parser for Grail Chat assistant replies.
/// Supports headings, paragraphs, bold/italic/bold-italic, inline code, links,
/// unordered/ordered lists, fenced code blocks, GFM pipe tables, and thematic breaks.
/// </summary>
public static class MarkdownDocumentParser
{
    public static IReadOnlyList<MarkdownBlock> Parse(string? markdown)
    {
        if (string.IsNullOrEmpty(markdown))
        {
            return [];
        }

        string normalized = markdown.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        string[] lines = normalized.Split('\n');
        var blocks = new List<MarkdownBlock>();

        int i = 0;
        while (i < lines.Length)
        {
            string line = lines[i];
            string trimmed = line.Trim();

            if (string.IsNullOrEmpty(trimmed))
            {
                i++;
                continue;
            }

            if (TryStartFence(trimmed, out char fenceChar, out int fenceLen, out string language))
            {
                var codeLines = new List<string>();
                i++;
                while (i < lines.Length)
                {
                    if (IsClosingFence(lines[i].Trim(), fenceChar, fenceLen))
                    {
                        i++;
                        break;
                    }

                    codeLines.Add(lines[i]);
                    i++;
                }

                blocks.Add(new MarkdownCodeBlock(language, string.Join("\n", codeLines)));
                continue;
            }

            if (IsThematicBreak(trimmed))
            {
                blocks.Add(new MarkdownThematicBreakBlock());
                i++;
                continue;
            }

            if (TryParseHeading(trimmed, out int level, out string headingText))
            {
                blocks.Add(new MarkdownHeadingBlock(level, ParseInlines(headingText)));
                i++;
                continue;
            }

            if (i + 1 < lines.Length && LooksLikeTableRow(trimmed) && IsTableSeparator(lines[i + 1].Trim()))
            {
                IReadOnlyList<string> headerCells = SplitTableRow(trimmed);
                var headers = headerCells.Select(ParseInlines).ToList();
                var rows = new List<IReadOnlyList<IReadOnlyList<MarkdownInline>>>();
                i += 2;
                while (i < lines.Length)
                {
                    string rowTrimmed = lines[i].Trim();
                    if (string.IsNullOrEmpty(rowTrimmed) || !LooksLikeTableRow(rowTrimmed) || IsTableSeparator(rowTrimmed))
                    {
                        break;
                    }

                    IReadOnlyList<string> rawCells = SplitTableRow(rowTrimmed);
                    var parsedRow = new List<IReadOnlyList<MarkdownInline>>(headers.Count);
                    for (int c = 0; c < headers.Count; c++)
                    {
                        string cellText = c < rawCells.Count ? rawCells[c] : string.Empty;
                        parsedRow.Add(ParseInlines(cellText));
                    }

                    rows.Add(parsedRow);
                    i++;
                }

                blocks.Add(new MarkdownTableBlock(headers, rows));
                continue;
            }

            if (TryParseListItem(trimmed, out bool ordered, out string firstItem))
            {
                var items = new List<IReadOnlyList<MarkdownInline>> { ParseInlines(firstItem) };
                i++;
                while (i < lines.Length)
                {
                    string nextTrimmed = lines[i].Trim();
                    if (string.IsNullOrEmpty(nextTrimmed))
                    {
                        break;
                    }

                    if (TryParseListItem(nextTrimmed, out bool nextOrdered, out string nextItem) && nextOrdered == ordered)
                    {
                        items.Add(ParseInlines(nextItem));
                        i++;
                        continue;
                    }

                    break;
                }

                blocks.Add(new MarkdownListBlock(ordered, items));
                continue;
            }

            // Paragraph: collect contiguous lines until a blank line or block opener.
            var paragraphLines = new List<string> { trimmed };
            i++;
            while (i < lines.Length)
            {
                string nextTrimmed = lines[i].Trim();
                if (string.IsNullOrEmpty(nextTrimmed) ||
                    TryStartFence(nextTrimmed, out _, out _, out _) ||
                    IsThematicBreak(nextTrimmed) ||
                    TryParseHeading(nextTrimmed, out _, out _) ||
                    TryParseListItem(nextTrimmed, out _, out _) ||
                    (i + 1 < lines.Length && LooksLikeTableRow(nextTrimmed) && IsTableSeparator(lines[i + 1].Trim())))
                {
                    break;
                }

                paragraphLines.Add(nextTrimmed);
                i++;
            }

            blocks.Add(new MarkdownParagraphBlock(ParseInlines(string.Join(" ", paragraphLines))));
        }

        return blocks;
    }

    public static IReadOnlyList<MarkdownInline> ParseInlines(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return [];
        }

        var inlines = new List<MarkdownInline>();
        var buffer = new StringBuilder();

        void FlushText()
        {
            if (buffer.Length > 0)
            {
                inlines.Add(new MarkdownTextInline(buffer.ToString()));
                buffer.Clear();
            }
        }

        int i = 0;
        while (i < text.Length)
        {
            char ch = text[i];

            // Backslash escape for markdown punctuation.
            if (ch == '\\' && i + 1 < text.Length && IsEscapable(text[i + 1]))
            {
                buffer.Append(text[i + 1]);
                i += 2;
                continue;
            }

            // Inline code: `...`
            if (ch == '`')
            {
                int end = text.IndexOf('`', i + 1);
                if (end > i + 1)
                {
                    FlushText();
                    inlines.Add(new MarkdownCodeInline(text[(i + 1)..end]));
                    i = end + 1;
                    continue;
                }
            }

            // Link: [label](url)
            if (ch == '[')
            {
                int closeBracket = text.IndexOf(']', i + 1);
                if (closeBracket > i + 1 && closeBracket + 1 < text.Length && text[closeBracket + 1] == '(')
                {
                    int closeParen = text.IndexOf(')', closeBracket + 2);
                    if (closeParen > closeBracket + 2)
                    {
                        FlushText();
                        string label = text[(i + 1)..closeBracket];
                        string url = text[(closeBracket + 2)..closeParen].Trim();
                        inlines.Add(new MarkdownLinkInline(label, url));
                        i = closeParen + 1;
                        continue;
                    }
                }
            }

            // Bold+Italic: ***...***
            if (ch == '*' && i + 2 < text.Length && text[i + 1] == '*' && text[i + 2] == '*')
            {
                int end = text.IndexOf("***", i + 3, StringComparison.Ordinal);
                if (end > i + 3)
                {
                    FlushText();
                    inlines.Add(new MarkdownBoldItalicInline(text[(i + 3)..end]));
                    i = end + 3;
                    continue;
                }
            }

            // Bold: **...** or __...__
            if ((ch == '*' || ch == '_') && i + 1 < text.Length && text[i + 1] == ch)
            {
                string delim = ch == '*' ? "**" : "__";
                int end = text.IndexOf(delim, i + 2, StringComparison.Ordinal);
                if (end > i + 2)
                {
                    FlushText();
                    inlines.Add(new MarkdownBoldInline(text[(i + 2)..end]));
                    i = end + 2;
                    continue;
                }
            }

            // Italic: *...* or _..._ (avoid splitting snake_case identifiers like list_directory).
            if (ch == '*' || ch == '_')
            {
                bool validOpen = i + 1 < text.Length && !char.IsWhiteSpace(text[i + 1]);
                if (ch == '_' && i > 0 && char.IsLetterOrDigit(text[i - 1]))
                {
                    validOpen = false;
                }

                if (validOpen)
                {
                    int end = FindClosingItalic(text, i + 1, ch);
                    if (end > i + 1)
                    {
                        FlushText();
                        inlines.Add(new MarkdownItalicInline(text[(i + 1)..end]));
                        i = end + 1;
                        continue;
                    }
                }
            }

            buffer.Append(ch);
            i++;
        }

        FlushText();
        return inlines;
    }

    private static int FindClosingItalic(string text, int startIndex, char delim)
    {
        int idx = startIndex;
        while (idx < text.Length)
        {
            if (text[idx] == delim && !char.IsWhiteSpace(text[idx - 1]))
            {
                if (delim == '_' && idx + 1 < text.Length && char.IsLetterOrDigit(text[idx + 1]))
                {
                    idx++;
                    continue;
                }

                return idx;
            }

            idx++;
        }

        return -1;
    }

    private static bool TryStartFence(string trimmed, out char fenceChar, out int fenceLen, out string language)
    {
        fenceChar = '\0';
        fenceLen = 0;
        language = string.Empty;

        if (trimmed.Length < 3 || (trimmed[0] != '`' && trimmed[0] != '~'))
        {
            return false;
        }

        char ch = trimmed[0];
        int count = 0;
        while (count < trimmed.Length && trimmed[count] == ch)
        {
            count++;
        }

        if (count < 3)
        {
            return false;
        }

        fenceChar = ch;
        fenceLen = count;
        language = trimmed[count..].Trim();
        return true;
    }

    private static bool IsClosingFence(string trimmed, char fenceChar, int minLen)
    {
        if (trimmed.Length < minLen)
        {
            return false;
        }

        foreach (char ch in trimmed)
        {
            if (ch != fenceChar)
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsThematicBreak(string trimmed)
    {
        if (trimmed.Length < 3)
        {
            return false;
        }

        char marker = '\0';
        int count = 0;
        foreach (char ch in trimmed)
        {
            if (ch == ' ')
            {
                continue;
            }

            if (ch is not ('-' or '*' or '_'))
            {
                return false;
            }

            if (marker == '\0')
            {
                marker = ch;
            }
            else if (ch != marker)
            {
                return false;
            }

            count++;
        }

        return count >= 3;
    }

    private static bool TryParseHeading(string trimmed, out int level, out string text)
    {
        level = 0;
        text = string.Empty;

        while (level < trimmed.Length && level < 6 && trimmed[level] == '#')
        {
            level++;
        }

        if (level == 0 || level >= trimmed.Length || trimmed[level] != ' ')
        {
            return false;
        }

        text = trimmed[(level + 1)..].Trim().TrimEnd('#').TrimEnd();
        return text.Length > 0;
    }

    private static bool TryParseListItem(string trimmed, out bool ordered, out string itemText)
    {
        ordered = false;
        itemText = string.Empty;

        if (trimmed.Length >= 2 && (trimmed[0] is '-' or '*' or '+') && trimmed[1] == ' ')
        {
            itemText = trimmed[2..].Trim();
            return itemText.Length > 0;
        }

        int digits = 0;
        while (digits < trimmed.Length && digits < 4 && char.IsDigit(trimmed[digits]))
        {
            digits++;
        }

        if (digits > 0 && digits + 1 < trimmed.Length && (trimmed[digits] is '.' or ')') && trimmed[digits + 1] == ' ')
        {
            ordered = true;
            itemText = trimmed[(digits + 2)..].Trim();
            return itemText.Length > 0;
        }

        return false;
    }

    private static bool LooksLikeTableRow(string trimmed) => trimmed.Contains('|', StringComparison.Ordinal);

    private static bool IsTableSeparator(string trimmed)
    {
        if (!trimmed.Contains('|', StringComparison.Ordinal) || !trimmed.Contains('-', StringComparison.Ordinal))
        {
            return false;
        }

        IReadOnlyList<string> cells = SplitTableRow(trimmed);
        if (cells.Count == 0)
        {
            return false;
        }

        foreach (string cell in cells)
        {
            string c = cell.Trim();
            if (c.Length < 3)
            {
                return false;
            }

            for (int i = 0; i < c.Length; i++)
            {
                char ch = c[i];
                if (ch == '-')
                {
                    continue;
                }

                if (ch == ':' && (i == 0 || i == c.Length - 1))
                {
                    continue;
                }

                return false;
            }
        }

        return true;
    }

    private static IReadOnlyList<string> SplitTableRow(string trimmed)
    {
        string inner = trimmed;
        if (inner.StartsWith('|'))
        {
            inner = inner[1..];
        }

        if (inner.EndsWith('|') && !inner.EndsWith("\\|", StringComparison.Ordinal))
        {
            inner = inner[..^1];
        }

        var cells = new List<string>();
        var current = new StringBuilder();
        for (int i = 0; i < inner.Length; i++)
        {
            if (inner[i] == '\\' && i + 1 < inner.Length && inner[i + 1] == '|')
            {
                current.Append('|');
                i++;
                continue;
            }

            if (inner[i] == '|')
            {
                cells.Add(current.ToString().Trim());
                current.Clear();
                continue;
            }

            current.Append(inner[i]);
        }

        cells.Add(current.ToString().Trim());
        return cells;
    }

    private static bool IsEscapable(char ch) => ch is '\\' or '*' or '_' or '`' or '[' or ']' or '(' or ')' or '#' or '|' or '-';
}
