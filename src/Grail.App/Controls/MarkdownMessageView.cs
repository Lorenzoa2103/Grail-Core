using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using Grail.Core.Chat;

namespace Grail.App.Controls;

/// <summary>
/// Selectable, copy-pasteable, scrollable WPF renderer for <see cref="MarkdownDocumentParser"/> blocks.
/// Uses a read-only <see cref="RichTextBox"/> (<see cref="FlowDocument"/>) wrapped in a dedicated
/// <see cref="ScrollViewer"/> with a configurable <see cref="MaxCollapsedHeight"/> and expand/collapse toggle
/// so long messages and reports are never truncated in the main chat or floating widget.
/// Links are rendered as styled runs with URL tooltips (no direct navigation from untrusted AI output).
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

    public static readonly DependencyProperty MaxCollapsedHeightProperty = DependencyProperty.Register(
        nameof(MaxCollapsedHeight),
        typeof(double),
        typeof(MarkdownMessageView),
        new PropertyMetadata(double.PositiveInfinity, OnHeightLimitChanged));

    public static readonly DependencyProperty IsExpandedProperty = DependencyProperty.Register(
        nameof(IsExpanded),
        typeof(bool),
        typeof(MarkdownMessageView),
        new PropertyMetadata(false, OnHeightLimitChanged));

    private static readonly FontFamily BodyFont = new("Segoe UI Variable Text, Segoe UI");
    private static readonly FontFamily MonoFont = new("Consolas, Cascadia Mono, Courier New");
    private static readonly Brush CodeBgBrush = FreezeBrush(Color.FromArgb(0x26, 0x64, 0x74, 0x8B));
    private static readonly Brush InlineCodeBgBrush = FreezeBrush(Color.FromArgb(0x2E, 0x64, 0x74, 0x8B));
    private static readonly Brush TableHeaderBgBrush = FreezeBrush(Color.FromArgb(0x24, 0x64, 0x74, 0x8B));
    private static readonly Brush TableAltRowBgBrush = FreezeBrush(Color.FromArgb(0x12, 0x64, 0x74, 0x8B));
    private static readonly Brush SubtleBorderBrush = FreezeBrush(Color.FromArgb(0x44, 0x94, 0xA3, 0xB8));

    private readonly StackPanel _container = new();
    private readonly ScrollViewer _scrollViewer;
    private readonly RichTextBox _richTextBox;
    private readonly Button _toggleExpandButton;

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

    public double MaxCollapsedHeight
    {
        get => (double)GetValue(MaxCollapsedHeightProperty);
        set => SetValue(MaxCollapsedHeightProperty, value);
    }

    public bool IsExpanded
    {
        get => (bool)GetValue(IsExpandedProperty);
        set => SetValue(IsExpandedProperty, value);
    }

    public MarkdownMessageView()
    {
        var contextMenu = new ContextMenu();
        contextMenu.Items.Add(new MenuItem { Header = "Copia", Command = ApplicationCommands.Copy });
        contextMenu.Items.Add(new MenuItem { Header = "Seleziona tutto", Command = ApplicationCommands.SelectAll });

        _richTextBox = new RichTextBox
        {
            IsReadOnly = true,
            IsReadOnlyCaretVisible = false,
            IsDocumentEnabled = true,
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
            Padding = new Thickness(0),
            Margin = new Thickness(0),
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            ContextMenu = contextMenu,
            Focusable = true
        };
        _richTextBox.SetResourceReference(Control.ForegroundProperty, "TextFillColorPrimaryBrush");
        _richTextBox.SizeChanged += (_, _) => UpdateOverflowToggle();

        _scrollViewer = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            PanningMode = PanningMode.VerticalOnly,
            Focusable = false,
            Content = _richTextBox
        };
        _scrollViewer.ScrollChanged += (_, _) => UpdateOverflowToggle();
        _scrollViewer.SizeChanged += (_, _) => UpdateOverflowToggle();
        _scrollViewer.PreviewMouseWheel += ScrollViewer_PreviewMouseWheel;

        _toggleExpandButton = new Button
        {
            Content = "Espandi tutto",
            Visibility = Visibility.Collapsed,
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 5, 0, 0),
            Padding = new Thickness(8, 2.5, 8, 2.5),
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Background = Brushes.Transparent,
            BorderBrush = SubtleBorderBrush,
            BorderThickness = new Thickness(1),
            Cursor = Cursors.Hand
        };
        _toggleExpandButton.SetResourceReference(Control.ForegroundProperty, "GrailAccentBrush");
        _toggleExpandButton.Click += (_, _) => IsExpanded = !IsExpanded;

        _container.Children.Add(_scrollViewer);
        _container.Children.Add(_toggleExpandButton);
        Content = _container;

        ApplyHeightLimit();
    }

    private static void OnContentChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is MarkdownMessageView view)
        {
            view.Rebuild();
        }
    }

    private static void OnHeightLimitChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is MarkdownMessageView view)
        {
            view.ApplyHeightLimit();
            view.UpdateOverflowToggle();
        }
    }

    private void ApplyHeightLimit()
    {
        bool hasLimit = !double.IsInfinity(MaxCollapsedHeight) && !double.IsNaN(MaxCollapsedHeight) && MaxCollapsedHeight > 0;
        if (!hasLimit || IsExpanded)
        {
            _scrollViewer.MaxHeight = double.PositiveInfinity;
            _scrollViewer.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
        }
        else
        {
            _scrollViewer.MaxHeight = MaxCollapsedHeight;
            _scrollViewer.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        }
    }

    private void UpdateOverflowToggle()
    {
        bool hasLimit = !double.IsInfinity(MaxCollapsedHeight) && !double.IsNaN(MaxCollapsedHeight) && MaxCollapsedHeight > 0;
        if (!hasLimit)
        {
            _toggleExpandButton.Visibility = Visibility.Collapsed;
            return;
        }

        double contentHeight = Math.Max(_richTextBox.ActualHeight, _scrollViewer.ExtentHeight);
        bool overflows = contentHeight > MaxCollapsedHeight + 6;
        if (IsExpanded)
        {
            _toggleExpandButton.Visibility = overflows ? Visibility.Visible : Visibility.Collapsed;
            _toggleExpandButton.Content = "Riduci";
        }
        else
        {
            _toggleExpandButton.Visibility = overflows ? Visibility.Visible : Visibility.Collapsed;
            _toggleExpandButton.Content = "Espandi tutto";
        }
    }

    private void ScrollViewer_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (_scrollViewer.ScrollableHeight <= 0.5)
        {
            ForwardWheelToParent(e);
            return;
        }

        bool scrollingUpAtTop = e.Delta > 0 && _scrollViewer.VerticalOffset <= 0.5;
        bool scrollingDownAtBottom = e.Delta < 0 && _scrollViewer.VerticalOffset >= _scrollViewer.ScrollableHeight - 0.5;
        if (scrollingUpAtTop || scrollingDownAtBottom)
        {
            ForwardWheelToParent(e);
        }
    }

    private void ForwardWheelToParent(MouseWheelEventArgs e)
    {
        if (Parent is not UIElement parentElement)
        {
            return;
        }

        e.Handled = true;
        var forwarded = new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta)
        {
            RoutedEvent = MouseWheelEvent,
            Source = this
        };
        parentElement.RaiseEvent(forwarded);
    }

    private void Rebuild()
    {
        var doc = new FlowDocument
        {
            PagePadding = new Thickness(0),
            ColumnWidth = double.PositiveInfinity,
            FontFamily = BodyFont,
            FontSize = 13,
            TextAlignment = TextAlignment.Left,
            IsOptimalParagraphEnabled = false,
            IsHyphenationEnabled = false
        };
        doc.SetResourceReference(TextElement.ForegroundProperty, "TextFillColorPrimaryBrush");

        string text = Markdown ?? string.Empty;
        if (!string.IsNullOrEmpty(text))
        {
            if (!RenderMarkdown)
            {
                var plain = new Paragraph(new Run(text))
                {
                    Margin = new Thickness(0),
                    LineHeight = 20
                };
                doc.Blocks.Add(plain);
            }
            else
            {
                IReadOnlyList<MarkdownBlock> blocks = MarkdownDocumentParser.Parse(text);
                for (int i = 0; i < blocks.Count; i++)
                {
                    Block rendered = RenderBlock(blocks[i]);
                    if (i > 0)
                    {
                        rendered.Margin = new Thickness(
                            rendered.Margin.Left,
                            rendered.Margin.Top + 6,
                            rendered.Margin.Right,
                            rendered.Margin.Bottom);
                    }

                    doc.Blocks.Add(rendered);
                }
            }
        }

        _richTextBox.Document = doc;
        _scrollViewer.ScrollToHome();
        Dispatcher.BeginInvoke(UpdateOverflowToggle, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private static Block RenderBlock(MarkdownBlock block) => block switch
    {
        MarkdownHeadingBlock h => RenderHeading(h),
        MarkdownParagraphBlock p => RenderParagraph(p),
        MarkdownListBlock l => RenderList(l),
        MarkdownCodeBlock c => RenderCodeBlock(c),
        MarkdownTableBlock t => RenderTable(t),
        MarkdownThematicBreakBlock => RenderThematicBreak(),
        _ => new Paragraph { Margin = new Thickness(0) }
    };

    private static Paragraph RenderHeading(MarkdownHeadingBlock heading)
    {
        var p = new Paragraph
        {
            FontWeight = FontWeights.SemiBold,
            FontSize = heading.Level switch
            {
                1 => 17.5,
                2 => 15.5,
                3 => 14,
                _ => 13.5
            },
            Margin = new Thickness(0, 2, 0, 2)
        };
        PopulateInlines(p.Inlines, heading.Inlines);
        return p;
    }

    private static Paragraph RenderParagraph(MarkdownParagraphBlock paragraph)
    {
        var p = new Paragraph
        {
            Margin = new Thickness(0),
            LineHeight = 20
        };
        PopulateInlines(p.Inlines, paragraph.Inlines);
        return p;
    }

    private static List RenderList(MarkdownListBlock list)
    {
        var wpfList = new List
        {
            MarkerStyle = list.Ordered ? TextMarkerStyle.Decimal : TextMarkerStyle.Disc,
            Margin = new Thickness(0),
            Padding = new Thickness(20, 0, 0, 0),
            MarkerOffset = 6
        };

        foreach (IReadOnlyList<MarkdownInline> itemInlines in list.Items)
        {
            var p = new Paragraph
            {
                Margin = new Thickness(0, 0, 0, 3),
                LineHeight = 19.5
            };
            PopulateInlines(p.Inlines, itemInlines);
            wpfList.ListItems.Add(new ListItem(p));
        }

        return wpfList;
    }

    private static Section RenderCodeBlock(MarkdownCodeBlock code)
    {
        var section = new Section
        {
            Background = CodeBgBrush,
            BorderBrush = SubtleBorderBrush,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10, 7, 10, 7),
            Margin = new Thickness(0)
        };

        if (!string.IsNullOrWhiteSpace(code.Language))
        {
            var lang = new Paragraph(new Run(code.Language))
            {
                FontSize = 10.5,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 0, 0, 4)
            };
            lang.SetResourceReference(TextElement.ForegroundProperty, "TextFillColorSecondaryBrush");
            section.Blocks.Add(lang);
        }

        var codePara = new Paragraph(new Run(code.Code))
        {
            FontFamily = MonoFont,
            FontSize = 12,
            Margin = new Thickness(0),
            LineHeight = 17
        };
        section.Blocks.Add(codePara);
        return section;
    }

    private static Table RenderTable(MarkdownTableBlock table)
    {
        var wpfTable = new Table
        {
            CellSpacing = 0,
            BorderBrush = SubtleBorderBrush,
            BorderThickness = new Thickness(1),
            Margin = new Thickness(0),
            FontSize = 12.2
        };

        int cols = table.Headers.Count;
        for (int c = 0; c < cols; c++)
        {
            wpfTable.Columns.Add(new TableColumn { Width = GridLength.Auto });
        }

        var group = new TableRowGroup();
        var headerRow = new TableRow { Background = TableHeaderBgBrush };
        for (int c = 0; c < cols; c++)
        {
            var p = new Paragraph
            {
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0)
            };
            PopulateInlines(p.Inlines, table.Headers[c]);
            headerRow.Cells.Add(new TableCell(p)
            {
                BorderBrush = SubtleBorderBrush,
                BorderThickness = new Thickness(c == 0 ? 0 : 1, 0, 0, 1),
                Padding = new Thickness(8, 5, 8, 5)
            });
        }

        group.Rows.Add(headerRow);

        for (int r = 0; r < table.Rows.Count; r++)
        {
            var row = new TableRow
            {
                Background = r % 2 == 1 ? TableAltRowBgBrush : Brushes.Transparent
            };
            IReadOnlyList<IReadOnlyList<MarkdownInline>> dataRow = table.Rows[r];
            for (int c = 0; c < cols; c++)
            {
                var p = new Paragraph { Margin = new Thickness(0) };
                if (c < dataRow.Count)
                {
                    PopulateInlines(p.Inlines, dataRow[c]);
                }

                row.Cells.Add(new TableCell(p)
                {
                    BorderBrush = SubtleBorderBrush,
                    BorderThickness = new Thickness(c == 0 ? 0 : 1, 0, 0, r == table.Rows.Count - 1 ? 0 : 1),
                    Padding = new Thickness(8, 4, 8, 4)
                });
            }

            group.Rows.Add(row);
        }

        wpfTable.RowGroups.Add(group);
        return wpfTable;
    }

    private static BlockUIContainer RenderThematicBreak() =>
        new(new Border
        {
            Height = 1,
            Background = SubtleBorderBrush,
            Margin = new Thickness(0, 4, 0, 4)
        })
        {
            Margin = new Thickness(0)
        };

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
                    var codeRun = new Run(string.Create(CultureInfo.InvariantCulture, $" {c.Code} "))
                    {
                        FontFamily = MonoFont,
                        FontSize = 11.8,
                        Background = InlineCodeBgBrush
                    };
                    target.Add(codeRun);
                    break;
                case MarkdownLinkInline link:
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

    private static SolidColorBrush FreezeBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
