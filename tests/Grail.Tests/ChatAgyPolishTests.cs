using Grail.Core.Chat;

namespace Grail.Tests;

public sealed class ChatAgyPolishTests
{
    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (int i = 0; i < 8 && dir is not null; i++)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Grail.slnx")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new InvalidOperationException("Unable to locate Grail repository root.");
    }

    [Fact]
    public void MarkdownParser_ParsesHeadingsBoldListsCodeTables_WithoutRawDelimiters()
    {
        string md = """
            ## Riepilogo **Grail**

            Testo con **grassetto**, *corsivo*, `codice_inline`, identificatore list_directory e [docs](https://example.com).

            - Primo **elemento**
            - Secondo elemento

            1. Passo uno
            2. Passo due

            ```csharp
            int x = 1 + 2;
            ```

            | Nome | Stato |
            | :--- | :---: |
            | **Chat** | `OK` |
            | AGY | Pronto |

            ---
            """;

        IReadOnlyList<MarkdownBlock> blocks = MarkdownDocumentParser.Parse(md);

        Assert.Equal(7, blocks.Count);

        var heading = Assert.IsType<MarkdownHeadingBlock>(blocks[0]);
        Assert.Equal(2, heading.Level);
        Assert.Contains(heading.Inlines, i => i is MarkdownBoldInline { Text: "Grail" });

        var paragraph = Assert.IsType<MarkdownParagraphBlock>(blocks[1]);
        Assert.Contains(paragraph.Inlines, i => i is MarkdownBoldInline { Text: "grassetto" });
        Assert.Contains(paragraph.Inlines, i => i is MarkdownItalicInline { Text: "corsivo" });
        Assert.Contains(paragraph.Inlines, i => i is MarkdownCodeInline { Code: "codice_inline" });
        Assert.Contains(paragraph.Inlines, i => i is MarkdownTextInline t && t.Text.Contains("list_directory", StringComparison.Ordinal));
        Assert.Contains(paragraph.Inlines, i => i is MarkdownLinkInline { Label: "docs", Url: "https://example.com" });

        var ul = Assert.IsType<MarkdownListBlock>(blocks[2]);
        Assert.False(ul.Ordered);
        Assert.Equal(2, ul.Items.Count);
        Assert.Contains(ul.Items[0], i => i is MarkdownBoldInline { Text: "elemento" });

        var ol = Assert.IsType<MarkdownListBlock>(blocks[3]);
        Assert.True(ol.Ordered);
        Assert.Equal(2, ol.Items.Count);

        var code = Assert.IsType<MarkdownCodeBlock>(blocks[4]);
        Assert.Equal("csharp", code.Language);
        Assert.Equal("int x = 1 + 2;", code.Code);

        var table = Assert.IsType<MarkdownTableBlock>(blocks[5]);
        Assert.Equal(2, table.Headers.Count);
        Assert.Equal(2, table.Rows.Count);
        Assert.Contains(table.Rows[0][0], i => i is MarkdownBoldInline { Text: "Chat" });
        Assert.Contains(table.Rows[0][1], i => i is MarkdownCodeInline { Code: "OK" });

        Assert.IsType<MarkdownThematicBreakBlock>(blocks[6]);

        // Ensure no stray raw ** or | leaked into text runs.
        foreach (MarkdownBlock block in blocks)
        {
            foreach (string raw in ExtractTextRuns(block))
            {
                Assert.DoesNotContain("**", raw, StringComparison.Ordinal);
                Assert.DoesNotContain("|", raw, StringComparison.Ordinal);
            }
        }
    }

    [Fact]
    public void MarkdownParser_HandlesUnclosedCodeFence_AndEmptyInput()
    {
        Assert.Empty(MarkdownDocumentParser.Parse(null));
        Assert.Empty(MarkdownDocumentParser.Parse(string.Empty));

        IReadOnlyList<MarkdownBlock> blocks = MarkdownDocumentParser.Parse("```python\nprint('hi')");
        var code = Assert.Single(blocks) as MarkdownCodeBlock;
        Assert.NotNull(code);
        Assert.Equal("python", code!.Language);
        Assert.Equal("print('hi')", code.Code);
    }

    [Fact]
    public void WpfViews_ChatHasNoAgy_BridgeSectionShowsStatus()
    {
        string repoRoot = FindRepoRoot();
        string viewsDir = Path.Combine(repoRoot, "src", "Grail.App", "Views");

        string chatXaml = File.ReadAllText(Path.Combine(viewsDir, "ChatSectionView.xaml"));
        Assert.Contains("controls:MarkdownMessageView", chatXaml, StringComparison.Ordinal);
        Assert.DoesNotContain("AgyProgressBanner", chatXaml, StringComparison.Ordinal);
        Assert.DoesNotContain("CancelAgyButton", chatXaml, StringComparison.Ordinal);

        string agyXaml = File.ReadAllText(Path.Combine(viewsDir, "AgySectionView.xaml"));
        Assert.Contains("BridgeStatusText", agyXaml, StringComparison.Ordinal);
        Assert.Contains("StopBridgeButton", agyXaml, StringComparison.Ordinal);
        Assert.Contains("AgyChatWorkspaceTextBox", agyXaml, StringComparison.Ordinal);
        Assert.DoesNotContain("AgyPromptTextBox", agyXaml, StringComparison.Ordinal);
        Assert.DoesNotContain("RunAgyTaskButton", agyXaml, StringComparison.Ordinal);

        string guidedXaml = File.ReadAllText(Path.Combine(viewsDir, "GuidedSettingsSectionView.xaml"));
        Assert.Contains("AgyChatWorkspaceBox", guidedXaml, StringComparison.Ordinal);
        Assert.Contains("CreateDefaultChatWorkspace_Click", guidedXaml, StringComparison.Ordinal);
    }

    private static IEnumerable<string> ExtractTextRuns(MarkdownBlock block)
    {
        switch (block)
        {
            case MarkdownHeadingBlock h:
                foreach (string s in ExtractInlineTexts(h.Inlines)) yield return s;
                break;
            case MarkdownParagraphBlock p:
                foreach (string s in ExtractInlineTexts(p.Inlines)) yield return s;
                break;
            case MarkdownListBlock l:
                foreach (IReadOnlyList<MarkdownInline> item in l.Items)
                    foreach (string s in ExtractInlineTexts(item)) yield return s;
                break;
            case MarkdownTableBlock t:
                foreach (IReadOnlyList<MarkdownInline> header in t.Headers)
                    foreach (string s in ExtractInlineTexts(header)) yield return s;
                foreach (IReadOnlyList<IReadOnlyList<MarkdownInline>> row in t.Rows)
                    foreach (IReadOnlyList<MarkdownInline> cell in row)
                        foreach (string s in ExtractInlineTexts(cell)) yield return s;
                break;
        }
    }

    private static IEnumerable<string> ExtractInlineTexts(IReadOnlyList<MarkdownInline> inlines)
    {
        foreach (MarkdownInline inline in inlines)
        {
            if (inline is MarkdownTextInline t)
            {
                yield return t.Text;
            }
        }
    }

}
