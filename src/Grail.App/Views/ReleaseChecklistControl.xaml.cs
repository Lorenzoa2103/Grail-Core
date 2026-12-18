using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using Grail.Core.Diagnostics;
using Wpf.Ui.Controls;
using TextBlock = System.Windows.Controls.TextBlock;
using TextBox = System.Windows.Controls.TextBox;
using MessageBox = System.Windows.MessageBox;
using MessageBoxButton = System.Windows.MessageBoxButton;
using MessageBoxResult = System.Windows.MessageBoxResult;

namespace Grail.App.Views;

public partial class ReleaseChecklistControl : UserControl
{
    private static readonly SolidColorBrush PassBrush = CreateFrozenBrush(0x16, 0xA3, 0x4A);
    private static readonly SolidColorBrush FailBrush = CreateFrozenBrush(0xDC, 0x26, 0x26);
    private static readonly SolidColorBrush PendingBrush = CreateFrozenBrush(0x64, 0x74, 0x8B);
    private static readonly SolidColorBrush RemoteBadgeBrush = CreateFrozenBrush(0x02, 0x84, 0xC7);
    private static readonly SolidColorBrush LocalBadgeBrush = CreateFrozenBrush(0x47, 0x55, 0x69);

    private readonly Dictionary<string, TextBox> _noteBoxes = new(StringComparer.OrdinalIgnoreCase);
    private ReleaseChecklistStore? _store;
    private IRamSampler _ramSampler = new RuntimeProcessRamSampler();
    private ReleaseChecklistState _state = ReleaseChecklistState.Empty;
    private string _activeFilter = "all";

    /// <summary>
    /// Richiede la navigazione verso la sezione o scheda impostazioni pertinente alla voce selezionata.
    /// </summary>
    public event EventHandler<string>? NavigateRequested;

    public ReleaseChecklistControl()
    {
        InitializeComponent();
    }

    public void Initialize(ReleaseChecklistStore store, IRamSampler? ramSampler = null)
    {
        _store = store;
        _ramSampler = ramSampler ?? new RuntimeProcessRamSampler();
        _state = _store.Load();
        RefreshUi();
    }

    public void RefreshUi()
    {
        if (_store is null)
        {
            return;
        }

        _state = _store.Load();
        RenderSummary();
        RenderRamCard();
        RenderItems();
    }

    private void RenderSummary()
    {
        ReleaseChecklistSummary summary = ReleaseChecklistStore.ComputeSummary(_state);
        SummaryCountersText.Text =
            $"{summary.Completed}/{summary.Total} provate · {summary.Passed} Pass · {summary.Failed} Fail · {summary.Pending} da provare";
        ProgressPercentText.Text = $"{summary.CompletionPercent:0}%";
        ChecklistProgressBar.Value = summary.CompletionPercent;

        FilterAllButton.Content = $"Tutte ({summary.Total})";
        FilterPendingButton.Content = $"Da provare ({summary.Pending})";
        FilterPassButton.Content = $"Pass ({summary.Passed})";
        FilterFailButton.Content = $"Fail ({summary.Failed})";
        int remoteCount = ReleaseChecklistCatalog.All.Count(static i => i.IsRemote);
        FilterRemoteButton.Content = $"Solo remoto ({remoteCount})";

        FilterAllButton.Appearance = _activeFilter == "all" ? ControlAppearance.Primary : ControlAppearance.Secondary;
        FilterPendingButton.Appearance = _activeFilter == "pending" ? ControlAppearance.Primary : ControlAppearance.Secondary;
        FilterPassButton.Appearance = _activeFilter == "pass" ? ControlAppearance.Primary : ControlAppearance.Secondary;
        FilterFailButton.Appearance = _activeFilter == "fail" ? ControlAppearance.Primary : ControlAppearance.Secondary;
        FilterRemoteButton.Appearance = _activeFilter == "remote" ? ControlAppearance.Primary : ControlAppearance.Secondary;
    }

    private void RenderRamCard()
    {
        RamBeforeText.Text = FormatRamLine("Prima (a riposo)", _state.RamBefore);
        RamAfterText.Text = FormatRamLine("Dopo (strumenti spenti)", _state.RamAfter);

        if (_state.RamBefore is not null && _state.RamAfter is not null)
        {
            string wsDelta = ReleaseChecklistStore.FormatDeltaMegabytes(_state.RamBefore.GrailWorkingSetBytes, _state.RamAfter.GrailWorkingSetBytes);
            string privDelta = ReleaseChecklistStore.FormatDeltaMegabytes(_state.RamBefore.GrailPrivateBytes, _state.RamAfter.GrailPrivateBytes);
            string relDelta = ReleaseChecklistStore.FormatDeltaMegabytes(_state.RamBefore.RelatedTotalWorkingSetBytes, _state.RamAfter.RelatedTotalWorkingSetBytes);
            RamDeltaText.Text = $"Differenza (Dopo - Prima): Grail {wsDelta} (privata {privDelta}) · Processi correlati {relDelta}";
        }
        else
        {
            RamDeltaText.Text = "Differenza: registra sia la misura Prima che la misura Dopo per calcolare lo scarto.";
        }
    }

    private static string FormatRamLine(string prefix, RamMeasurementSnapshot? snap)
    {
        if (snap is null)
        {
            return $"{prefix}: non ancora misurata.";
        }

        string related = snap.RelatedProcesses.Count == 0
            ? "nessun processo correlato attivo"
            : string.Join(", ", snap.RelatedProcesses.Select(p => $"{p.ProcessName}×{p.Count} ({ReleaseChecklistStore.FormatMegabytes(p.WorkingSetBytes)})"));
        return $"{prefix} [{snap.CapturedUtc.ToLocalTime():HH:mm:ss}]: Grail {ReleaseChecklistStore.FormatMegabytes(snap.GrailWorkingSetBytes)} (privata {ReleaseChecklistStore.FormatMegabytes(snap.GrailPrivateBytes)}) · {related}";
    }

    private void RenderItems()
    {
        ChecklistItemsHost.Children.Clear();
        _noteBoxes.Clear();

        foreach (ChecklistItemDefinition def in ReleaseChecklistCatalog.All)
        {
            ChecklistItemResult res = ReleaseChecklistStore.GetResult(_state, def.Id);
            if (!MatchesFilter(def, res))
            {
                continue;
            }

            ChecklistItemsHost.Children.Add(BuildItemCard(def, res));
        }

        if (ChecklistItemsHost.Children.Count == 0)
        {
            ChecklistItemsHost.Children.Add(new TextBlock
            {
                Text = "Nessuna voce corrisponde al filtro selezionato.",
                FontSize = 12.5,
                Margin = new Thickness(4, 8, 4, 8),
                Foreground = TryFindResource("TextFillColorSecondaryBrush") as Brush ?? PendingBrush
            });
        }
    }

    private bool MatchesFilter(ChecklistItemDefinition def, ChecklistItemResult res) =>
        _activeFilter switch
        {
            "pending" => res.Status == ChecklistItemStatus.Pending,
            "pass" => res.Status == ChecklistItemStatus.Pass,
            "fail" => res.Status == ChecklistItemStatus.Fail,
            "remote" => def.IsRemote,
            _ => true
        };

    private Border BuildItemCard(ChecklistItemDefinition def, ChecklistItemResult res)
    {
        var card = new Border
        {
            Margin = new Thickness(0, 0, 0, 10),
            BorderThickness = new Thickness(3, 1, 1, 1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12)
        };
        if (TryFindResource("GrailCardStyle") is Style cardStyle)
        {
            card.Style = cardStyle;
        }
        card.BorderThickness = new Thickness(4, 1, 1, 1);
        card.BorderBrush = res.Status switch
        {
            ChecklistItemStatus.Pass => PassBrush,
            ChecklistItemStatus.Fail => FailBrush,
            _ => PendingBrush
        };

        var root = new StackPanel();

        // Riga titolo + pulsanti esito
        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        var actions = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(actions, Dock.Right);

        if (!string.IsNullOrWhiteSpace(def.TargetRoute))
        {
            var openBtn = new Wpf.Ui.Controls.Button
            {
                Content = def.TargetLabel ?? "Apri",
                Appearance = ControlAppearance.Secondary,
                Padding = new Thickness(9, 4, 9, 4),
                Margin = new Thickness(0, 0, 8, 0),
                FontSize = 11.5,
                ToolTip = "Vai subito alla sezione da provare."
            };
            openBtn.Click += (_, _) => NavigateToTarget(def.TargetRoute);
            actions.Children.Add(openBtn);
        }

        actions.Children.Add(CreateStatusButton(def.Id, ChecklistItemStatus.Pending, "Da provare", res.Status == ChecklistItemStatus.Pending, ControlAppearance.Secondary));
        actions.Children.Add(CreateStatusButton(def.Id, ChecklistItemStatus.Pass, "Pass", res.Status == ChecklistItemStatus.Pass, ControlAppearance.Success));
        actions.Children.Add(CreateStatusButton(def.Id, ChecklistItemStatus.Fail, "Fail", res.Status == ChecklistItemStatus.Fail, ControlAppearance.Danger));

        header.Children.Add(actions);

        var titleStack = new WrapPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
        titleStack.Children.Add(CreateBadge($"{def.Order}. {def.Category}", def.IsRemote ? RemoteBadgeBrush : LocalBadgeBrush));
        titleStack.Children.Add(new TextBlock
        {
            Text = def.Title,
            FontSize = 13.5,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap
        });
        header.Children.Add(titleStack);
        root.Children.Add(header);

        Brush secondaryBrush = TryFindResource("TextFillColorSecondaryBrush") as Brush ?? PendingBrush;

        root.Children.Add(new TextBlock
        {
            Text = $"Come provare: {def.HowToTest}",
            FontSize = 12,
            Foreground = secondaryBrush,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 3)
        });
        root.Children.Add(new TextBlock
        {
            Text = $"Quando è OK: {def.ExpectedResult}",
            FontSize = 12,
            FontWeight = FontWeights.Medium,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 8)
        });

        var notesBox = new TextBox
        {
            Text = res.Notes,
            AcceptsReturn = false,
            MaxLength = ReleaseChecklistStore.MaxNoteLength,
            Padding = new Thickness(8, 5, 8, 5),
            FontSize = 12,
            ToolTip = "Note opzionali (salvate automaticamente quando esci dal campo; eventuali chiavi API vengono oscurate)."
        };
        if (string.IsNullOrEmpty(res.Notes))
        {
            notesBox.Tag = "placeholder";
            notesBox.Text = string.Empty;
        }
        notesBox.LostFocus += (_, _) => SaveNotesOnly(def.Id, notesBox.Text);
        _noteBoxes[def.Id] = notesBox;

        var notesLabel = new TextBlock
        {
            Text = "Note (opzionali, salvate automaticamente):",
            FontSize = 11,
            Foreground = secondaryBrush,
            Margin = new Thickness(0, 0, 0, 2)
        };
        root.Children.Add(notesLabel);
        root.Children.Add(notesBox);

        card.Child = root;
        return card;
    }

    private static Border CreateBadge(string text, Brush background) =>
        new()
        {
            Background = background,
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(7, 2, 7, 2),
            Margin = new Thickness(0, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = text,
                FontSize = 10.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = Brushes.White
            }
        };

    private Wpf.Ui.Controls.Button CreateStatusButton(
        string itemId,
        ChecklistItemStatus status,
        string label,
        bool isSelected,
        ControlAppearance selectedAppearance)
    {
        var btn = new Wpf.Ui.Controls.Button
        {
            Content = label,
            Appearance = isSelected ? selectedAppearance : ControlAppearance.Transparent,
            Padding = new Thickness(9, 4, 9, 4),
            Margin = new Thickness(0, 0, 4, 0),
            FontSize = 11.5,
            FontWeight = isSelected ? FontWeights.SemiBold : FontWeights.Normal
        };
        btn.Click += (_, _) => SetItemStatus(itemId, status);
        return btn;
    }

    private void SetItemStatus(string itemId, ChecklistItemStatus status)
    {
        if (_store is null)
        {
            return;
        }

        string notes = _noteBoxes.TryGetValue(itemId, out TextBox? box)
            ? box.Text
            : ReleaseChecklistStore.GetResult(_state, itemId).Notes;
        _state = _store.UpdateItem(itemId, status, notes);
        RenderSummary();
        RenderItems();
    }

    private void SaveNotesOnly(string itemId, string rawNotes)
    {
        if (_store is null)
        {
            return;
        }

        ChecklistItemResult current = ReleaseChecklistStore.GetResult(_state, itemId);
        string sanitized = ReleaseChecklistStore.SanitizeNotes(rawNotes);
        if (string.Equals(current.Notes, sanitized, StringComparison.Ordinal))
        {
            return;
        }

        _state = _store.UpdateItem(itemId, current.Status, sanitized);
        if (_noteBoxes.TryGetValue(itemId, out TextBox? box) && !string.Equals(box.Text, sanitized, StringComparison.Ordinal))
        {
            box.Text = sanitized;
        }
    }

    private void FlushAllOpenNotes()
    {
        foreach (KeyValuePair<string, TextBox> kvp in _noteBoxes)
        {
            SaveNotesOnly(kvp.Key, kvp.Value.Text);
        }
    }

    private void NavigateToTarget(string route)
    {
        FlushAllOpenNotes();
        if (string.Equals(route, "ram", StringComparison.OrdinalIgnoreCase))
        {
            MainScrollViewer.ScrollToTop();
            RamCard.BringIntoView();
            return;
        }

        NavigateRequested?.Invoke(this, route);
    }

    private void Filter_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is string filter)
        {
            FlushAllOpenNotes();
            _activeFilter = filter;
            RenderSummary();
            RenderItems();
        }
    }

    private void CaptureRamBefore_Click(object sender, RoutedEventArgs e) => CaptureRam(isBefore: true);

    private void CaptureRamAfter_Click(object sender, RoutedEventArgs e) => CaptureRam(isBefore: false);

    private void CaptureRam(bool isBefore)
    {
        if (_store is null)
        {
            return;
        }

        try
        {
            string label = isBefore ? "Prima (a riposo)" : "Dopo (strumenti spenti)";
            RamMeasurementSnapshot snap = _ramSampler.Capture(label);
            _state = _store.SaveRamMeasurement(isBefore, snap);
            RenderRamCard();
            ShowFeedback($"Misura RAM '{label}' salvata: Grail {ReleaseChecklistStore.FormatMegabytes(snap.GrailWorkingSetBytes)}.");
        }
        catch (Exception ex)
        {
            ShowFeedback($"Impossibile rilevare la RAM in questo momento: {ex.Message}");
        }
    }

    private void CopyReport_Click(object sender, RoutedEventArgs e)
    {
        FlushAllOpenNotes();
        try
        {
            string markdown = ReleaseChecklistStore.ExportMarkdown(_state);
            Clipboard.SetText(markdown);
            ShowFeedback("Report Markdown copiato negli appunti (eventuali segreti sono stati oscurati).");
        }
        catch (Exception ex)
        {
            ShowFeedback($"Impossibile copiare negli appunti: {ex.Message}");
        }
    }

    private void ExportReport_Click(object sender, RoutedEventArgs e)
    {
        FlushAllOpenNotes();
        var dialog = new SaveFileDialog
        {
            Title = "Esporta report collaudo Grail",
            Filter = "File Markdown (*.md)|*.md|Tutti i file (*.*)|*.*",
            FileName = $"collaudo-grail-{DateTime.Now:yyyyMMdd-HHmm}.md",
            DefaultExt = ".md"
        };

        if (dialog.ShowDialog() != true)
        {
            return;
        }

        try
        {
            string markdown = ReleaseChecklistStore.ExportMarkdown(_state);
            File.WriteAllText(dialog.FileName, markdown, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            ShowFeedback($"Report salvato in {Path.GetFileName(dialog.FileName)}.");
        }
        catch (Exception ex)
        {
            ShowFeedback($"Impossibile salvare il file: {ex.Message}");
        }
    }

    private void ResetChecklist_Click(object sender, RoutedEventArgs e)
    {
        if (_store is null)
        {
            return;
        }

        MessageBoxResult confirm = MessageBox.Show(
            "Vuoi azzerare tutti gli esiti (Pass/Fail), le note e le misure RAM del collaudo?",
            "Azzera collaudo",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning,
            MessageBoxResult.No);

        if (confirm != MessageBoxResult.Yes)
        {
            return;
        }

        _state = _store.Reset();
        RefreshUi();
        ShowFeedback("Checklist di collaudo azzerata.");
    }

    private void ShowFeedback(string message)
    {
        FeedbackBannerText.Text = message;
        FeedbackBanner.Visibility = Visibility.Visible;
    }

    private static SolidColorBrush CreateFrozenBrush(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }
}
