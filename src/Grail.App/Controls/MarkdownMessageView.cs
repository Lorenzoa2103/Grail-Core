using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using Grail.Core.Chat;

namespace Grail.App.Controls;

/// <summary>
/// Lightweight WPF renderer for <see cref="MarkdownDocumentParser"/> blocks using Fluent theme brushes.
/// </summary>
public sealed class MarkdownMessageView : UserControl
{
    public static readonly DependencyProperty MarkdownProperty = DependencyProperty.Register(
        nameof(Markdown),
        typeof(string),
        typeof(MarkdownMessageView),
        new PropertyMetadata(string.Empty, OnContentChanged));

    public static readonly DependencyProperty RenderMarkdownProperty = DependencyProperty.Register(
        nameof(RenderMarkdown),
        typeof(bool),
        typeof(MarkdownMessageView),
        new PropertyMetadata(true, OnContentChanged));

    private static readonly FontFamily MonoFont = new("Consolas, Cascadia Mono, Courier New");
    private static readonly Brush CodeBgBrush = FreezeBrush(Color.FromArgb(0x26, 0x64, 0x74, 0x8B));
    private static readonly Brush InlineCodeBgBrush = FreezeBrush(Color.FromArgb(0x2E, 0x64, 0x74, 0x8B));
    private static readonly Brush TableHeaderBgBrush = FreezeBrush(Color.FromArgb(0x24, 0x64, 0x74, 0x8B));
    private static readonly Brush TableAltRowBgBrush = FreezeBrush(Color.FromArgb(0x12, 0x64, 0x74, 0x8B));
    private static readonly Brush SubtleBorderBrush = FreezeBrush(Color.FromArgb(0x44, 0x94, 0xA3, 0xB8));

    private readonly StackPanel _rootPanel = new();

    public string Markdown
    {
        get => (string)GetValue(MarkdownProperty);
        set => SetValue(MarkdownProperty, value);
    }

    public bool RenderMarkdown
    {
        get => (bool)GetValue(RenderMarkdownProperty);
        set => SetValue(RenderMarkdownProperty, value);
    }

    public MarkdownMessageView()
    {
        Content = _rootPanel;
    }

    private static void OnContentChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is MarkdownMessageView view)
        {
            view.Rebuild();
        }
    }

    private void Rebuild()
    {
        _rootPanel.Children.Clear();
        string text = Markdown ?? string.Empty;
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        if (!RenderMarkdown)
        {
            var plain = CreateBaseTextBlock();
            plain.Text = text;
            _rootPanel.Children.Add(plain);
            return;
        }

        IReadOnlyList<MarkdownBlock> blocks = MarkdownDocumentParser.Parse(text);
        for (int i = 0; i < blocks.Count; i++)
        {
            UIElement element = RenderBlock(blocks[i]);
            if (i > 0 && element is FrameworkElement fe)
            {
                fe.Margin = new Thickness(fe.Margin.Left, fe.Margin.Top + 6, fe.Margin.Right, fe.Margin.Bottom);
            }

            _rootPanel.Children.Add(element);
        }
    }

    private UIElement RenderBlock(MarkdownBlock block) => block switch
    {
        MarkdownHeadingBlock h => RenderHeading(h),
        MarkdownParagraphBlock p => RenderParagraph(p),
        MarkdownListBlock l => RenderList(l),
        MarkdownCodeBlock c => RenderCodeBlock(c),
        MarkdownTableBlock t => RenderTable(t),
        MarkdownThematicBreakBlock => new Border
        {
            Height = 1,
            Background = SubtleBorderBrush,
            Margin = new Thickness(0, 4, 0, 4)
        },
        _ => CreateBaseTextBlock()
    };

    private TextBlock RenderHeading(MarkdownHeadingBlock heading)
    {
        var tb = CreateBaseTextBlock();
        tb.FontWeight = FontWeights.SemiBold;
        tb.FontSize = heading.Level switch
        {
            1 => 18,
            2 => 16,
            3 => 14.5,
            _ => 13.5
        };
        tb.Margin = new Thickness(0, 2, 0, 2);
        PopulateInlines(tb.Inlines, heading.Inlines);
        return tb;
    }

    private TextBlock RenderParagraph(MarkdownParagraphBlock paragraph)
    {
        var tb = CreateBaseTextBlock();
        tb.LineHeight = 20;
        PopulateInlines(tb.Inlines, paragraph.Inlines);
        return tb;
    }

    private StackPanel RenderList(MarkdownListBlock list)
    {
        var panel = new StackPanel();
        for (int i = 0; i < list.Items.Count; i++)
        {
            var row = new Grid { Margin = new Thickness(4, i == 0 ? 0 : 3, 0, 0) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var bullet = CreateBaseTextBlock();
            bullet.Text = list.Ordered
                ? string.Create(CultureInfo.InvariantCulture, $"{i + 1}.")
                : "•";
            bullet.FontWeight = FontWeights.SemiBold;
            bullet.Margin = new Thickness(0, 0, 8, 0);
            bullet.MinWidth = list.Ordered ? 18 : 10;
            bullet.SetResourceReference(TextBlock.ForegroundProperty, "GrailAccentBrush");
            Grid.SetColumn(bullet, 0);

            var content = CreateBaseTextBlock();
            content.LineHeight = 19.5;
            PopulateInlines(content.Inlines, list.Items[i]);
            Grid.SetColumn(content, 1);

            row.Children.Add(bullet);
            row.Children.Add(content);
            panel.Children.Add(row);
        }

        return panel;
    }

    private Border RenderCodeBlock(MarkdownCodeBlock code)
    {
        var stack = new StackPanel();
        if (!string.IsNullOrWhiteSpace(code.Language))
        {
            var lang = new TextBlock
            {
                Text = code.Language,
                FontSize = 10.5,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 0, 0, 4)
            };
            lang.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
            stack.Children.Add(lang);
        }

        var box = new TextBox
        {
            Text = code.Code,
            IsReadOnly = true,
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
            FontFamily = MonoFont,
            FontSize = 12,
            TextWrapping = TextWrapping.NoWrap,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(0)
        };
        box.SetResourceReference(Control.ForegroundProperty, "TextFillColorPrimaryBrush");
        stack.Children.Add(box);

        return new Border
        {
            Background = CodeBgBrush,
            BorderBrush = SubtleBorderBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(7),
            Padding = new Thickness(10, 8, 10, 8),
            Child = stack
        };
    }

    private Border RenderTable(MarkdownTableBlock table)
    {
        int cols = table.Headers.Count;
        var grid = new Grid();
        for (int c = 0; c < cols; c++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        }

        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        for (int c = 0; c < cols; c++)
        {
            var cellText = CreateBaseTextBlock();
            cellText.FontWeight = FontWeights.SemiBold;
            cellText.FontSize = 12.5;
            PopulateInlines(cellText.Inlines, table.Headers[c]);

            var cell = new Border
            {
                Background = TableHeaderBgBrush,
                BorderBrush = SubtleBorderBrush,
                BorderThickness = new Thickness(c == 0 ? 0 : 1, 0, 0, 1),
                Padding = new Thickness(10, 6, 10, 6),
                Child = cellText
            };
            Grid.SetRow(cell, 0);
            Grid.SetColumn(cell, c);
            grid.Children.Add(cell);
        }

        for (int r = 0; r < table.Rows.Count; r++)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            IReadOnlyList<IReadOnlyList<MarkdownInline>> row = table.Rows[r];
            for (int c = 0; c < cols; c++)
            {
                var cellText = CreateBaseTextBlock();
                cellText.FontSize = 12.5;
                if (c < row.Count)
                {
                    PopulateInlines(cellText.Inlines, row[c]);
                }

                var cell = new Border
                {
                    Background = r % 2 == 1 ? TableAltRowBgBrush : Brushes.Transparent,
                    BorderBrush = SubtleBorderBrush,
                    BorderThickness = new Thickness(c == 0 ? 0 : 1, 0, 0, r == table.Rows.Count - 1 ? 0 : 1),
                    Padding = new Thickness(10, 5, 10, 5),
                    Child = cellText
                };
                Grid.SetRow(cell, r + 1);
                Grid.SetColumn(cell, c);
                grid.Children.Add(cell);
            }
        }

        var scroller = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = grid
        };

        return new Border
        {
            BorderBrush = SubtleBorderBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(7),
            ClipToBounds = true,
            Child = scroller
        };
    }

    private static void PopulateInlines(InlineCollection target, IReadOnlyList<MarkdownInline> inlines)
    {
        foreach (MarkdownInline inline in inlines)
        {
            switch (inline)
            {
                case MarkdownTextInline t:
                    target.Add(new Run(t.Text));
                    break;
                case MarkdownBoldInline b:
                    target.Add(new Bold(new Run(b.Text)));
                    break;
                case MarkdownItalicInline it:
                    target.Add(new Italic(new Run(it.Text)));
                    break;
                case MarkdownBoldItalicInline bi:
                    target.Add(new Bold(new Italic(new Run(bi.Text))));
                    break;
                case MarkdownCodeInline c:
                    var codeRun = new Run($" {c.Code} ")
                    {
                        FontFamily = MonoFont,
                        FontSize = 12,
                        Background = InlineCodeBgBrush
                    };
                    target.Add(codeRun);
                    break;
                case MarkdownLinkInline link:
                    // Render as styled text with URL tooltip (no direct navigation from untrusted AI output).
                    var linkRun = new Run(link.Label)
                    {
                        TextDecorations = TextDecorations.Underline,
                        ToolTip = link.Url
                    };
                    linkRun.SetResourceReference(TextElement.ForegroundProperty, "GrailAccentBrush");
                    target.Add(linkRun);
                    break;
            }
        }
    }

    private static TextBlock CreateBaseTextBlock()
    {
        var tb = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            FontSize = 13
        };
        tb.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        return tb;
    }

    private static SolidColorBrush FreezeBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
