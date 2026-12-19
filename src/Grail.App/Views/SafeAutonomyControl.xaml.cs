using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Grail.Core.Autonomy;
using Wpf.Ui.Controls;
using Button = System.Windows.Controls.Button;
using TextBlock = System.Windows.Controls.TextBlock;

namespace Grail.App.Views;

public partial class SafeAutonomyControl : UserControl
{
    private SafeAutonomyService? _service;
    private Func<AwayTaskItem, CancellationToken, Task<AwayTaskExecutionOutcome>>? _awayExecutor;
    private bool _isLoading;

    public event EventHandler<string>? OpenSettingsStepRequested;
    public event EventHandler? SettingsChanged;

    public SafeAutonomyControl()
    {
        InitializeComponent();
        SetPlaceholderHints();
    }

    public void Initialize(
        SafeAutonomyService? service,
        Func<AwayTaskItem, CancellationToken, Task<AwayTaskExecutionOutcome>>? awayExecutor = null)
    {
        _awayExecutor = awayExecutor;
        if (_service is not null)
        {
            _service.StateChanged -= OnServiceStateChanged;
        }

        _service = service;
        if (_service is not null)
        {
            _service.StateChanged += OnServiceStateChanged;
        }

        RefreshUi();
    }

    public void RefreshUi()
    {
        if (_service is null)
        {
            return;
        }

        _isLoading = true;
        try
        {
            RefreshFolderRulesAndCombo();
            RefreshActiveLeases();
            RefreshAwayQueue();
        }
        finally
        {
            _isLoading = false;
        }
    }

    private void OnServiceStateChanged(object? sender, EventArgs e)
    {
        Dispatcher.BeginInvoke(RefreshUi);
    }

    private void SetPlaceholderHints()
    {
        LeaseReasonBox.Text = string.Empty;
        AwayTitleBox.Text = string.Empty;
        AwayInstructionBox.Text = string.Empty;
    }

    private void RefreshFolderRulesAndCombo()
    {
        if (_service is null) return;

        IReadOnlyList<FolderRuleView> rules = _service.GetAllFolderRules();
        string? selectedFolder = LeaseFolderCombo.SelectedItem is ComboBoxItem prev ? prev.Tag as string : null;
        LeaseFolderCombo.Items.Clear();
        FolderRulesPanel.Children.Clear();

        if (rules.Count == 0)
        {
            FolderRulesPanel.Children.Add(new TextBlock
            {
                Text = "Nessuna cartella autorizzata. Aggiungine una in 5. Cartelle autorizzate.",
                FontSize = 12,
                Opacity = 0.75,
                Margin = new Thickness(0, 2, 0, 4)
            });
            return;
        }

        int selectIdx = 0;
        for (int i = 0; i < rules.Count; i++)
        {
            FolderRuleView rule = rules[i];
            LeaseFolderCombo.Items.Add(new ComboBoxItem
            {
                Content = rule.DisplayName,
                Tag = rule.FolderPath,
                ToolTip = rule.FolderPath
            });
            if (string.Equals(selectedFolder, rule.FolderPath, StringComparison.OrdinalIgnoreCase))
            {
                selectIdx = i;
            }

            var row = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
            var combo = new ComboBox { Width = 215, Tag = rule.FolderPath };
            DockPanel.SetDock(combo, Dock.Right);
            combo.Items.Add(new ComboBoxItem { Content = "Sola lettura", Tag = FolderAccessLevel.ReadOnly });
            combo.Items.Add(new ComboBoxItem { Content = "Scrittura", Tag = FolderAccessLevel.WriteWithConfirmation });
            combo.SelectedIndex = rule.Level == FolderAccessLevel.ReadOnly ? 0 : 1;
            combo.SelectionChanged += FolderRuleCombo_SelectionChanged;

            var labelPanel = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
            labelPanel.Children.Add(new TextBlock
            {
                Text = rule.ExistsOnDisk ? rule.DisplayName : $"{rule.DisplayName} (non trovata)",
                FontSize = 12.5,
                FontWeight = FontWeights.Medium
            });
            labelPanel.Children.Add(new TextBlock
            {
                Text = rule.FolderPath,
                FontSize = 11,
                Opacity = 0.65,
                TextTrimming = TextTrimming.CharacterEllipsis
            });

            row.Children.Add(combo);
            row.Children.Add(labelPanel);
            FolderRulesPanel.Children.Add(row);
        }

        LeaseFolderCombo.SelectedIndex = selectIdx;
    }

    private void RefreshActiveLeases()
    {
        if (_service is null) return;

        ActiveLeasesPanel.Children.Clear();
        IReadOnlyList<AuthorizationLease> active = _service.GetLeases(includeInactive: false);
        DateTimeOffset now = _service.UtcNow;

        if (active.Count == 0)
        {
            ActiveLeasesPanel.Children.Add(new TextBlock
            {
                Text = "Nessun permesso temporaneo attivo al momento.",
                FontSize = 12,
                Opacity = 0.75,
                Margin = new Thickness(0, 2, 0, 2)
            });
            return;
        }

        foreach (AuthorizationLease lease in active)
        {
            var border = new Border
            {
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10, 6, 10, 6),
                Margin = new Thickness(0, 2, 0, 4),
                BorderThickness = new Thickness(1),
                BorderBrush = TryFindResource("ControlStrokeColorDefaultBrush") as Brush ?? Brushes.Gray
            };

            var dock = new DockPanel();
            var revokeBtn = new Wpf.Ui.Controls.Button
            {
                Content = "Revoca",
                Appearance = ControlAppearance.Secondary,
                Padding = new Thickness(8, 3, 8, 3),
                FontSize = 11.5,
                Tag = lease.Id,
                VerticalAlignment = VerticalAlignment.Center
            };
            DockPanel.SetDock(revokeBtn, Dock.Right);
            revokeBtn.Click += RevokeLease_Click;

            int remMinutes = Math.Max(1, (int)Math.Ceiling(lease.RemainingAt(now).TotalMinutes));
            string expiryStr = lease.ExpiresUtc.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture);

            var info = new StackPanel { Margin = new Thickness(0, 0, 10, 0) };
            info.Children.Add(new TextBlock
            {
                Text = $"{lease.ScopeDisplayLabel} · scade alle {expiryStr} (restano {SafeAutonomyService.FormatDuration(remMinutes)})",
                FontSize = 12,
                FontWeight = FontWeights.Medium,
                TextWrapping = TextWrapping.Wrap
            });
            info.Children.Add(new TextBlock
            {
                Text = lease.Reason,
                FontSize = 11,
                Opacity = 0.72,
                TextWrapping = TextWrapping.Wrap
            });

            dock.Children.Add(revokeBtn);
            dock.Children.Add(info);
            border.Child = dock;
            ActiveLeasesPanel.Children.Add(border);
        }
    }

    private void RefreshAwayQueue()
    {
        if (_service is null) return;

        AwayModeState state = _service.GetAwayState();
        AwayModeToggle.IsChecked = state.IsAway;

        AwayTasksPanel.Children.Clear();
        IReadOnlyList<AwayTaskItem> tasks = _service.GetAwayTasks(includeCompleted: true);

        if (tasks.Count == 0)
        {
            AwayTasksPanel.Children.Add(new TextBlock
            {
                Text = "La coda assenza è vuota.",
                FontSize = 12,
                Opacity = 0.75,
                Margin = new Thickness(0, 2, 0, 2)
            });
            return;
        }

        foreach (AwayTaskItem task in tasks.Take(20))
        {
            var border = new Border
            {
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10, 6, 10, 6),
                Margin = new Thickness(0, 2, 0, 4),
                BorderThickness = new Thickness(1),
                BorderBrush = TryFindResource("ControlStrokeColorDefaultBrush") as Brush ?? Brushes.Gray
            };

            var dock = new DockPanel();
            if (task.Status is AwayTaskStatus.Pending)
            {
                var cancelBtn = new Wpf.Ui.Controls.Button
                {
                    Content = "Annulla",
                    Appearance = ControlAppearance.Secondary,
                    Padding = new Thickness(8, 3, 8, 3),
                    FontSize = 11.5,
                    Tag = task.Id,
                    VerticalAlignment = VerticalAlignment.Center
                };
                DockPanel.SetDock(cancelBtn, Dock.Right);
                cancelBtn.Click += CancelAwayTask_Click;
                dock.Children.Add(cancelBtn);
            }

            string badge = task.Status switch
            {
                AwayTaskStatus.Completed => "Completata",
                AwayTaskStatus.PendingConfirmation => "In coda",
                AwayTaskStatus.Blocked => "Bloccata",
                AwayTaskStatus.Failed => "Errore",
                AwayTaskStatus.Cancelled => "Annullata",
                AwayTaskStatus.Running => "In corso",
                _ => "In coda"
            };

            var info = new StackPanel { Margin = new Thickness(0, 0, 10, 0) };
            info.Children.Add(new TextBlock
            {
                Text = $"[{badge}] {task.Title}",
                FontSize = 12,
                FontWeight = FontWeights.Medium,
                TextWrapping = TextWrapping.Wrap
            });
            string detail = string.IsNullOrWhiteSpace(task.ResultSummary)
                ? (task.BlockReason ?? task.Instruction)
                : task.ResultSummary;
            if (!string.IsNullOrWhiteSpace(detail))
            {
                info.Children.Add(new TextBlock
                {
                    Text = detail,
                    FontSize = 11,
                    Opacity = 0.72,
                    TextWrapping = TextWrapping.Wrap
                });
            }

            dock.Children.Add(info);
            border.Child = dock;
            AwayTasksPanel.Children.Add(border);
        }
    }

    private async void RunDiagnostics_Click(object sender, RoutedEventArgs e)
    {
        if (_service is null) return;

        RunDiagnosticsButton.IsEnabled = false;
        DiagnosticsSummaryText.Text = "Controllo in corso...";
        RepairGuideBorder.Visibility = Visibility.Collapsed;

        try
        {
            DiagnosticsReport report = await _service.RunDiagnosticsAsync();
            DiagnosticsSummaryText.Text = report.OverallSummary;
            DiagnosticsListPanel.Children.Clear();

            foreach (CapabilityCheckItem item in report.Items)
            {
                var border = new Border
                {
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(10, 6, 10, 6),
                    Margin = new Thickness(0, 2, 0, 4),
                    BorderThickness = new Thickness(1),
                    BorderBrush = TryFindResource("ControlStrokeColorDefaultBrush") as Brush ?? Brushes.Gray
                };

                var dock = new DockPanel();
                if (!string.IsNullOrWhiteSpace(item.RepairButtonLabel) || item.RepairSteps.Count > 0)
                {
                    var repairBtn = new Wpf.Ui.Controls.Button
                    {
                        Content = item.RepairButtonLabel ?? "Guida",
                        Appearance = item.Severity == DiagnosticSeverity.Error
                            ? ControlAppearance.Primary
                            : ControlAppearance.Secondary,
                        Padding = new Thickness(9, 4, 9, 4),
                        FontSize = 11.5,
                        Tag = item,
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    DockPanel.SetDock(repairBtn, Dock.Right);
                    repairBtn.Click += RepairCapability_Click;
                    dock.Children.Add(repairBtn);
                }

                Brush dotBrush = item.Severity switch
                {
                    DiagnosticSeverity.Ok => Brushes.SeaGreen,
                    DiagnosticSeverity.Warning => Brushes.DarkOrange,
                    DiagnosticSeverity.Error => Brushes.Crimson,
                    _ => Brushes.SteelBlue
                };

                var info = new StackPanel { Margin = new Thickness(0, 0, 10, 0) };
                var header = new StackPanel { Orientation = Orientation.Horizontal };
                header.Children.Add(new Border
                {
                    Width = 8,
                    Height = 8,
                    CornerRadius = new CornerRadius(4),
                    Background = dotBrush,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 7, 0)
                });
                header.Children.Add(new TextBlock
                {
                    Text = $"{item.Name} — {item.StatusLabel}",
                    FontSize = 12.5,
                    FontWeight = FontWeights.SemiBold
                });
                info.Children.Add(header);
                info.Children.Add(new TextBlock
                {
                    Text = item.PlainSummary,
                    FontSize = 11.5,
                    Opacity = 0.78,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(15, 2, 0, 0)
                });

                dock.Children.Add(info);
                border.Child = dock;
                DiagnosticsListPanel.Children.Add(border);
            }
        }
        catch (Exception ex)
        {
            DiagnosticsSummaryText.Text = $"Errore durante il controllo: {ex.GetType().Name}.";
        }
        finally
        {
            RunDiagnosticsButton.IsEnabled = true;
        }
    }

    private void RepairCapability_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not CapabilityCheckItem item)
        {
            return;
        }

        if (item.RepairSteps.Count > 0)
        {
            RepairGuideTitle.Text = $"Riparazione guidata — {item.Name}";
            RepairGuideBody.Text = string.Join("\n", item.RepairSteps.Select((s, idx) => $"{idx + 1}. {s}"));
            RepairGuideBorder.Visibility = Visibility.Visible;
        }

        if (!string.IsNullOrWhiteSpace(item.RepairStepKey))
        {
            OpenSettingsStepRequested?.Invoke(this, item.RepairStepKey);
        }
    }

    private void GrantLease_Click(object sender, RoutedEventArgs e)
    {
        if (_service is null) return;

        if (LeaseFolderCombo.SelectedItem is not ComboBoxItem folderItem || folderItem.Tag is not string folderPath)
        {
            LeaseStatusText.Text = "Aggiungi e seleziona prima una cartella autorizzata.";
            return;
        }

        int minutes = 60;
        if (LeaseDurationCombo.SelectedItem is ComboBoxItem durItem &&
            int.TryParse(durItem.Tag?.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed))
        {
            minutes = parsed;
        }

        LeaseOperationResult res = _service.GrantLease(
            LeaseScopeKind.FolderReversibleWrite,
            folderPath,
            minutes,
            LeaseReasonBox.Text,
            grantedBy: "ui");

        LeaseStatusText.Text = res.Message;
        if (res.IsSuccess)
        {
            LeaseReasonBox.Text = string.Empty;
            SettingsChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private void RevokeLease_Click(object sender, RoutedEventArgs e)
    {
        if (_service is null || sender is not Button btn || btn.Tag is not string leaseId) return;

        bool ok = _service.RevokeLease(leaseId, "Revocato da Impostazioni");
        LeaseStatusText.Text = ok ? "Permesso revocato subito." : "Permesso già revocato o non trovato.";
        if (ok)
        {
            SettingsChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private void RevokeAllLeases_Click(object sender, RoutedEventArgs e)
    {
        if (_service is null) return;

        int count = _service.RevokeAllActiveLeases("Revoca globale da Impostazioni");
        LeaseStatusText.Text = count > 0
            ? $"Revocati {count} permessi temporanei attivi."
            : "Non c'erano permessi temporanei attivi.";
        SettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    private void FolderRuleCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoading || _service is null) return;
        if (sender is not ComboBox combo || combo.Tag is not string folderPath) return;
        if (combo.SelectedItem is not ComboBoxItem item || item.Tag is not FolderAccessLevel level) return;

        bool ok = _service.SetFolderAccessLevel(folderPath, level, out string msg);
        FolderRuleStatusText.Text = msg;
        if (ok)
        {
            SettingsChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private void OpenFilesSettings_Click(object sender, RoutedEventArgs e) =>
        OpenSettingsStepRequested?.Invoke(this, "files");

    private void AwayModeToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_isLoading || _service is null) return;
        bool enable = AwayModeToggle.IsChecked == true;
        _service.SetAwayMode(enable);
        AwayStatusText.Text = enable
            ? "Modalità assenza attiva: invii, pagamenti ed eliminazioni restano bloccati."
            : "Modalità assenza disattivata.";
        if (!enable)
        {
            AwayReturnSummary summary = _service.BuildReturnSummary(disableAwayMode: false);
            AwaySummaryBox.Text = summary.PlainTextSummary;
            AwaySummaryBox.Visibility = Visibility.Visible;
        }
        SettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    private void AddAwayTask_Click(object sender, RoutedEventArgs e)
    {
        if (_service is null) return;
        AwayTaskOperationResult res = _service.EnqueueAwayTask(AwayTitleBox.Text, AwayInstructionBox.Text);
        AwayStatusText.Text = res.Message;
        if (res.IsSuccess)
        {
            AwayTitleBox.Text = string.Empty;
            AwayInstructionBox.Text = string.Empty;
        }
    }

    private async void ProcessAwayQueue_Click(object sender, RoutedEventArgs e)
    {
        if (_service is null) return;
        AwayReturnSummary summary = await _service.ProcessAwayQueueAsync(_awayExecutor);
        AwaySummaryBox.Text = summary.PlainTextSummary;
        AwaySummaryBox.Visibility = Visibility.Visible;
        AwayStatusText.Text = $"Coda elaborata: {summary.CompletedCount} completate, {summary.PendingCount} in coda, {summary.BlockedCount} bloccate.";
    }

    private void ShowAwaySummary_Click(object sender, RoutedEventArgs e)
    {
        if (_service is null) return;
        AwayReturnSummary summary = _service.BuildReturnSummary(disableAwayMode: false);
        AwaySummaryBox.Text = summary.PlainTextSummary;
        AwaySummaryBox.Visibility = Visibility.Visible;
    }

    private void ClearAwayTasks_Click(object sender, RoutedEventArgs e)
    {
        if (_service is null) return;
        int removed = _service.ClearCompletedAwayTasks();
        AwayStatusText.Text = removed > 0
            ? $"Rimosse {removed} attività concluse."
            : "Nessuna attività conclusa da rimuovere.";
    }

    private void CancelAwayTask_Click(object sender, RoutedEventArgs e)
    {
        if (_service is null || sender is not Button btn || btn.Tag is not string taskId) return;
        if (_service.CancelAwayTask(taskId))
        {
            AwayStatusText.Text = "Attività annullata.";
        }
    }
}
