using System.Text;
using Markdig;
using Markdig.Extensions.Tables;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using MdTable = Markdig.Extensions.Tables.Table;
using MdTableCell = Markdig.Extensions.Tables.TableCell;
using MdTableRow = Markdig.Extensions.Tables.TableRow;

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
/// CommonMark + GFM pipe-table Markdown parser for Grail Chat assistant replies.
/// Powered by Markdig (https://github.com/xoofx/markdig, BSD-2-Clause license).
/// Preserves the lightweight typed AST consumed by the WPF renderer without allowing
/// direct script/link navigation from untrusted model output.
/// </summary>
public static class MarkdownDocumentParser
{
    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .UsePipeTables()
        .Build();

    public static IReadOnlyList<MarkdownBlock> Parse(string? markdown)
    {
        if (string.IsNullOrEmpty(markdown))
        {
            return [];
        }

        MarkdownDocument document = Markdown.Parse(markdown, Pipeline);
        var blocks = new List<MarkdownBlock>();
        AppendBlocks(document, blocks);
        return blocks;
    }

    private static void AppendBlocks(ContainerBlock container, List<MarkdownBlock> target)
    {
        foreach (Block block in container)
        {
            switch (block)
            {
                case HeadingBlock heading:
                    target.Add(new MarkdownHeadingBlock(heading.Level, ConvertInlines(heading.Inline)));
                    break;

                case ParagraphBlock paragraph:
                    IReadOnlyList<MarkdownInline> pInlines = ConvertInlines(paragraph.Inline);
                    if (pInlines.Count > 0)
                    {
                        target.Add(new MarkdownParagraphBlock(pInlines));
                    }

                    break;

                case ListBlock list:
                    var items = new List<IReadOnlyList<MarkdownInline>>();
                    foreach (Block itemObj in list)
                    {
                        if (itemObj is ListItemBlock listItem)
                        {
                            items.Add(ExtractListItemInlines(listItem));
                        }
                    }

                    if (items.Count > 0)
                    {
                        target.Add(new MarkdownListBlock(list.IsOrdered, items));
                    }

                    break;

                case FencedCodeBlock fenced:
                    target.Add(new MarkdownCodeBlock(
                        Language: (fenced.Info ?? string.Empty).Trim(),
                        Code: ExtractCodeLines(fenced)));
                    break;

                case CodeBlock code:
                    target.Add(new MarkdownCodeBlock(
                        Language: string.Empty,
                        Code: ExtractCodeLines(code)));
                    break;

                case MdTable table:
                    MarkdownTableBlock? parsedTable = ConvertTable(table);
                    if (parsedTable is not null)
                    {
                        target.Add(parsedTable);
                    }

                    break;

                case ThematicBreakBlock:
                    target.Add(new MarkdownThematicBreakBlock());
                    break;

                case QuoteBlock quote:
                    AppendBlocks(quote, target);
                    break;

                case HtmlBlock html:
                    string rawHtml = ExtractCodeLines(html);
                    if (!string.IsNullOrWhiteSpace(rawHtml))
                    {
                        target.Add(new MarkdownParagraphBlock([new MarkdownTextInline(rawHtml)]));
                    }

                    break;
            }
        }
    }

    private static string ExtractCodeLines(LeafBlock block)
    {
        string raw = block.Lines.ToString();
        return raw.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').TrimEnd('\n');
    }

    private static IReadOnlyList<MarkdownInline> ExtractListItemInlines(ListItemBlock item)
    {
        var result = new List<MarkdownInline>();
        foreach (Block child in item)
        {
            if (child is ParagraphBlock pb)
            {
                if (result.Count > 0)
                {
                    result.Add(new MarkdownTextInline("\n"));
                }

                result.AddRange(ConvertInlines(pb.Inline));
            }
            else if (child is LeafBlock lb && lb.Inline is not null)
            {
                if (result.Count > 0)
                {
                    result.Add(new MarkdownTextInline("\n"));
                }

                result.AddRange(ConvertInlines(lb.Inline));
            }
            else if (child is ContainerBlock cb)
            {
                var nested = new List<MarkdownBlock>();
                AppendBlocks(cb, nested);
                foreach (MarkdownBlock nb in nested)
                {
                    if (nb is MarkdownParagraphBlock npb)
                    {
                        if (result.Count > 0) result.Add(new MarkdownTextInline("\n"));
                        result.AddRange(npb.Inlines);
                    }
                    else if (nb is MarkdownListBlock nlb)
                    {
                        foreach (IReadOnlyList<MarkdownInline> sub in nlb.Items)
                        {
                            if (result.Count > 0) result.Add(new MarkdownTextInline("\n  • "));
                            result.AddRange(sub);
                        }
                    }
                }
            }
        }

        return result;
    }

    private static MarkdownTableBlock? ConvertTable(MdTable table)
    {
        var headers = new List<IReadOnlyList<MarkdownInline>>();
        var rows = new List<IReadOnlyList<IReadOnlyList<MarkdownInline>>>();

        foreach (Block rowObj in table)
        {
            if (rowObj is not MdTableRow row)
            {
                continue;
            }

            var cells = new List<IReadOnlyList<MarkdownInline>>();
            foreach (Block cellObj in row)
            {
                if (cellObj is MdTableCell cell)
                {
                    cells.Add(ExtractCellInlines(cell));
                }
            }

            if (row.IsHeader && headers.Count == 0)
            {
                headers.AddRange(cells);
            }
            else
            {
                rows.Add(cells);
            }
        }

        if (headers.Count == 0 && rows.Count > 0)
        {
            headers.AddRange(rows[0]);
            rows.RemoveAt(0);
        }

        return headers.Count == 0 ? null : new MarkdownTableBlock(headers, rows);
    }

    private static IReadOnlyList<MarkdownInline> ExtractCellInlines(MdTableCell cell)
    {
        var result = new List<MarkdownInline>();
        foreach (Block child in cell)
        {
            if (child is ParagraphBlock pb)
            {
                if (result.Count > 0) result.Add(new MarkdownTextInline(" "));
                result.AddRange(ConvertInlines(pb.Inline));
            }
            else if (child is LeafBlock lb && lb.Inline is not null)
            {
                if (result.Count > 0) result.Add(new MarkdownTextInline(" "));
                result.AddRange(ConvertInlines(lb.Inline));
            }
        }

        return result;
    }

    private static IReadOnlyList<MarkdownInline> ConvertInlines(ContainerInline? container)
    {
        var result = new List<MarkdownInline>();
        if (container is null)
        {
            return result;
        }

        AppendInlines(container, result, isBold: false, isItalic: false);
        return result;
    }

    private static void AppendInlines(ContainerInline container, List<MarkdownInline> target, bool isBold, bool isItalic)
    {
        foreach (Inline inline in container)
        {
            switch (inline)
            {
                case LiteralInline literal:
                    AddStyledText(target, literal.Content.ToString(), isBold, isItalic);
                    break;

                case CodeInline code:
                    target.Add(new MarkdownCodeInline(code.Content));
                    break;

                case EmphasisInline emphasis:
                    bool nextBold = isBold || emphasis.DelimiterCount >= 2;
                    bool nextItalic = isItalic || (emphasis.DelimiterCount == 1 || emphasis.DelimiterCount >= 3);
                    AppendInlines(emphasis, target, nextBold, nextItalic);
                    break;

                case LinkInline link:
                    string label = ExtractPlainText(link);
                    string url = link.Url ?? string.Empty;
                    target.Add(new MarkdownLinkInline(string.IsNullOrEmpty(label) ? url : label, url));
                    break;

                case LineBreakInline lineBreak:
                    AddStyledText(target, lineBreak.IsHard ? "\n" : " ", isBold, isItalic);
                    break;

                case HtmlInline htmlInline:
                    AddStyledText(target, htmlInline.Tag ?? string.Empty, isBold, isItalic);
                    break;

                case ContainerInline nested:
                    AppendInlines(nested, target, isBold, isItalic);
                    break;
            }
        }
    }

    private static void AddStyledText(List<MarkdownInline> target, string text, bool isBold, bool isItalic)
    {
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        MarkdownInline node = (isBold, isItalic) switch
        {
            (true, true) => new MarkdownBoldItalicInline(text),
            (true, false) => new MarkdownBoldInline(text),
            (false, true) => new MarkdownItalicInline(text),
            _ => new MarkdownTextInline(text)
        };

        target.Add(node);
    }

    private static string ExtractPlainText(ContainerInline container)
    {
        var sb = new StringBuilder();
        foreach (Inline inline in container)
        {
            switch (inline)
            {
                case LiteralInline literal:
                    sb.Append(literal.Content.AsSpan());
                    break;
                case CodeInline code:
                    sb.Append(code.Content);
                    break;
                case LineBreakInline:
                    sb.Append(' ');
                    break;
                case ContainerInline nested:
                    sb.Append(ExtractPlainText(nested));
                    break;
            }
        }

        return sb.ToString();
    }
}
