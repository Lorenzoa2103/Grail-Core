using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Grail.App.Views;
using Grail.Core.Agent;

namespace Grail.App.Controls;

public partial class AgentTimelineControl : UserControl
{
    public static readonly DependencyProperty IsCompactProperty =
        DependencyProperty.Register(nameof(IsCompact), typeof(bool), typeof(AgentTimelineControl),
            new PropertyMetadata(false, OnIsCompactChanged));

    private readonly ObservableCollection<AgentStepViewItem> _steps = [];
    private readonly ObservableCollection<SubagentViewItem> _subagents = [];
    private readonly HashSet<string> _dismissedRunIds = new(StringComparer.Ordinal);
    private AgentRunSnapshot? _current;

    public bool IsCompact
    {
        get => (bool)GetValue(IsCompactProperty);
        set => SetValue(IsCompactProperty, value);
    }

    public event EventHandler? CancelRunRequested;
    public event EventHandler<string>? CancelSubagentRequested;
    public event EventHandler<string>? ApprovePlanRequested;
    public event EventHandler<(string PlanId, string Feedback)>? ModifyPlanRequested;
    public event EventHandler<string>? CancelPlanRequested;
    public event EventHandler<string?>? UndoLastRequested;
    public event EventHandler<string>? RunDismissed;

    public AgentTimelineControl()
    {
        InitializeComponent();
        StepsItemsControl.ItemsSource = _steps;
        SubagentsItemsControl.ItemsSource = _subagents;
        ApplyCompactLayout();
    }

    private static void OnIsCompactChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is AgentTimelineControl ctrl)
        {
            ctrl.ApplyCompactLayout();
        }
    }

    private void ApplyCompactLayout()
    {
        if (IsCompact)
        {
            RootBorder.Padding = new Thickness(8, 6, 8, 6);
            StepsScrollViewer.MaxHeight = 86;
            HeaderTitleText.FontSize = 11;
            UndoLastButton.Content = "Annulla azione";
            CancelRunButton.Content = "Ferma";
        }
        else
        {
            RootBorder.Padding = new Thickness(10, 8, 10, 8);
            StepsScrollViewer.MaxHeight = 160;
            HeaderTitleText.FontSize = 12;
            UndoLastButton.Content = "Annulla ultima azione";
            CancelRunButton.Content = "Annulla lavoro";
        }
    }

    public void UpdateSnapshot(AgentRunSnapshot? snapshot)
    {
        if (snapshot is null)
        {
            _current = null;
            Visibility = Visibility.Collapsed;
            _steps.Clear();
            _subagents.Clear();
            SubagentsPanel.Visibility = Visibility.Collapsed;
            return;
        }

        bool isRunning = snapshot.Status == AgentRunStatus.Running;
        bool isAwaitingPlan = snapshot.Status == AgentRunStatus.AwaitingPlanApproval && snapshot.PendingPlan is not null;
        if (!isRunning && !isAwaitingPlan &&
            !string.IsNullOrWhiteSpace(snapshot.RunId) &&
            _dismissedRunIds.Contains(snapshot.RunId.Trim()))
        {
            _current = null;
            Visibility = Visibility.Collapsed;
            return;
        }

        _current = snapshot;
        Visibility = Visibility.Visible;

        HeaderTitleText.Text = !string.IsNullOrWhiteSpace(snapshot.StatusMessage)
            ? snapshot.StatusMessage
            : snapshot.Summary?.Headline ?? FormatRunStatus(snapshot.Status);

        string elapsed = snapshot.ElapsedMs >= 1000
            ? $"{snapshot.ElapsedMs / 1000.0:0.0}s"
            : $"{snapshot.ElapsedMs}ms";
        HeaderMetaText.Text = snapshot.StepCount > 0 || isRunning
            ? $"{snapshot.StepCount}/{snapshot.MaxSteps} · {elapsed}"
            : elapsed;

        StatusDot.Fill = snapshot.Status switch
        {
            AgentRunStatus.Running => new SolidColorBrush(Color.FromRgb(0x0E, 0xA5, 0xE9)),
            AgentRunStatus.AwaitingPlanApproval => UiStatusPalette.AmberDot,
            AgentRunStatus.Completed => UiStatusPalette.GreenDot,
            AgentRunStatus.CancelledByUser => UiStatusPalette.GrayDot,
            _ => UiStatusPalette.RedDot
        };

        CancelRunButton.Visibility = isRunning ? Visibility.Visible : Visibility.Collapsed;
        DismissButton.Visibility = !isRunning && !isAwaitingPlan ? Visibility.Visible : Visibility.Collapsed;
        UndoLastButton.Visibility = !isRunning && snapshot.CanUndo ? Visibility.Visible : Visibility.Collapsed;

        PlanApprovalPanel.Visibility = isAwaitingPlan ? Visibility.Visible : Visibility.Collapsed;
        if (isAwaitingPlan && snapshot.PendingPlan is not null)
        {
            PlanReasonText.Text = string.IsNullOrWhiteSpace(snapshot.PendingPlan.ReasonSummary)
                ? "Piano pronto in sola lettura. Approva per procedere."
                : snapshot.PendingPlan.ReasonSummary;
        }
        else
        {
            PlanModifyBox.Visibility = Visibility.Collapsed;
            PlanModifyBox.Clear();
            ModifyPlanButton.Content = "Modifica";
        }

        _steps.Clear();
        int maxToShow = IsCompact ? Math.Min(snapshot.Steps.Count, 4) : snapshot.Steps.Count;
        int start = snapshot.Steps.Count - maxToShow;
        for (int i = start; i < snapshot.Steps.Count; i++)
        {
            _steps.Add(AgentStepViewItem.From(snapshot.Steps[i]));
        }

        StepsScrollViewer.Visibility = _steps.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_steps.Count > 0)
        {
            StepsScrollViewer.ScrollToEnd();
        }

        _subagents.Clear();
        if (snapshot.Subagents is { Count: > 0 })
        {
            int maxSubs = IsCompact ? Math.Min(snapshot.Subagents.Count, 3) : snapshot.Subagents.Count;
            for (int i = 0; i < maxSubs; i++)
            {
                _subagents.Add(SubagentViewItem.From(snapshot.Subagents[i]));
            }
        }

        SubagentsPanel.Visibility = _subagents.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        if (!isRunning && snapshot.Summary is not null && (snapshot.Summary.DoneItems.Count > 0 || snapshot.Summary.NotDoneItems.Count > 0))
        {
            SummaryPanel.Visibility = Visibility.Visible;
            if (snapshot.Summary.DoneItems.Count > 0)
            {
                SummaryDoneText.Visibility = Visibility.Visible;
                SummaryDoneText.Text = "Fatto: " + string.Join(", ", snapshot.Summary.DoneItems.Take(IsCompact ? 3 : 8));
            }
            else
            {
                SummaryDoneText.Visibility = Visibility.Collapsed;
            }

            if (snapshot.Summary.NotDoneItems.Count > 0)
            {
                SummaryNotDoneText.Visibility = Visibility.Visible;
                SummaryNotDoneText.Text = "Non eseguito: " + string.Join(", ", snapshot.Summary.NotDoneItems.Take(IsCompact ? 2 : 6));
            }
            else
            {
                SummaryNotDoneText.Visibility = Visibility.Collapsed;
            }
        }
        else
        {
            SummaryPanel.Visibility = Visibility.Collapsed;
        }
    }

    public void Hide() => UpdateSnapshot(null);

    private static string FormatRunStatus(AgentRunStatus status) =>
        status switch
        {
            AgentRunStatus.Running => "Agente in esecuzione…",
            AgentRunStatus.AwaitingPlanApproval => "In attesa di approvazione piano",
            AgentRunStatus.Completed => "Lavoro completato",
            AgentRunStatus.MaxStepsReached => "Limite passi raggiunto",
            AgentRunStatus.TimedOut => "Tempo massimo superato",
            AgentRunStatus.CancelledByUser => "Lavoro annullato",
            AgentRunStatus.BlockedKillSwitch => "Bloccato dallo Stop emergenza",
            _ => "Lavoro terminato con errori"
        };

    private void CancelRun_Click(object sender, RoutedEventArgs e) =>
        CancelRunRequested?.Invoke(this, EventArgs.Empty);

    private void CancelSubagent_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string subId } && !string.IsNullOrWhiteSpace(subId))
        {
            CancelSubagentRequested?.Invoke(this, subId);
        }
    }

    private void Dismiss_Click(object sender, RoutedEventArgs e)
    {
        string? runId = _current?.RunId;
        if (!string.IsNullOrWhiteSpace(runId))
        {
            string cleanId = runId.Trim();
            _dismissedRunIds.Add(cleanId);
            RunDismissed?.Invoke(this, cleanId);
        }

        Hide();
    }

    private void UndoLast_Click(object sender, RoutedEventArgs e) =>
        UndoLastRequested?.Invoke(this, _current?.UndoGroupId);

    private void ApprovePlan_Click(object sender, RoutedEventArgs e)
    {
        if (_current?.PendingPlan is not null)
        {
            ApprovePlanRequested?.Invoke(this, _current.PendingPlan.PlanId);
        }
    }

    private void ModifyPlan_Click(object sender, RoutedEventArgs e)
    {
        if (_current?.PendingPlan is null)
        {
            return;
        }

        if (PlanModifyBox.Visibility != Visibility.Visible)
        {
            PlanModifyBox.Visibility = Visibility.Visible;
            ModifyPlanButton.Content = "Invia modifica";
            PlanModifyBox.Focus();
            return;
        }

        string feedback = PlanModifyBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(feedback))
        {
            PlanModifyBox.Focus();
            return;
        }

        PlanModifyBox.Clear();
        PlanModifyBox.Visibility = Visibility.Collapsed;
        ModifyPlanButton.Content = "Modifica";
        ModifyPlanRequested?.Invoke(this, (_current.PendingPlan.PlanId, feedback));
    }

    private void CancelPlan_Click(object sender, RoutedEventArgs e)
    {
        if (_current?.PendingPlan is not null)
        {
            CancelPlanRequested?.Invoke(this, _current.PendingPlan.PlanId);
        }
    }

    public sealed record AgentStepViewItem(
        string IndexLabel,
        string ToolLabel,
        string TargetLabel,
        string DurationText,
        string StatusLabel,
        Brush BadgeBackground,
        Brush BadgeForeground)
    {
        public static AgentStepViewItem From(AgentStepRecord record)
        {
            string duration = record.Status == AgentStepStatus.Running
                ? "…"
                : (record.DurationMs >= 1000 ? $"{record.DurationMs / 1000.0:0.0}s" : $"{record.DurationMs}ms");

            (string label, Brush bg, Brush fg) = record.Status switch
            {
                AgentStepStatus.Running => ("In corso", UiStatusPalette.AmberBg, UiStatusPalette.AmberText),
                AgentStepStatus.Succeeded => (record.IsUndoable ? "Fatto · undo" : "Fatto", UiStatusPalette.GreenBg, UiStatusPalette.GreenText),
                AgentStepStatus.BlockedPlanMode => ("Solo piano", UiStatusPalette.AmberBg, UiStatusPalette.AmberText),
                AgentStepStatus.Denied => ("Rifiutato", UiStatusPalette.RedBg, UiStatusPalette.RedText),
                AgentStepStatus.BlockedKillSwitch => ("Stop", UiStatusPalette.RedBg, UiStatusPalette.RedText),
                AgentStepStatus.Cancelled => ("Annullato", UiStatusPalette.GrayBg, UiStatusPalette.GrayText),
                _ => ("Errore", UiStatusPalette.RedBg, UiStatusPalette.RedText)
            };

            string target = string.IsNullOrWhiteSpace(record.RedactedTarget) || record.RedactedTarget == "—"
                ? string.Empty
                : $"· {record.RedactedTarget}";

            return new AgentStepViewItem(
                IndexLabel: $"#{record.StepIndex}",
                ToolLabel: AgentPlanDetector.FormatReadableToolName(record.ToolName),
                TargetLabel: target,
                DurationText: duration,
                StatusLabel: label,
                BadgeBackground: bg,
                BadgeForeground: fg);
        }
    }

    public sealed record SubagentViewItem(
        string SubagentId,
        string Title,
        string Summary,
        string MetaText,
        string StatusLabel,
        Brush BadgeBackground,
        Brush BadgeForeground,
        Visibility StopButtonVisibility)
    {
        public static SubagentViewItem From(SubagentCardRecord record)
        {
            bool canStop = record.Status is SubagentStatus.Queued or SubagentStatus.Running;
            string elapsed = canStop
                ? (record.ElapsedMs >= 1000 ? $"{record.ElapsedMs / 1000.0:0.0}s" : "…")
                : (record.ElapsedMs >= 1000 ? $"{record.ElapsedMs / 1000.0:0.0}s" : $"{record.ElapsedMs}ms");
            string meta = $"{record.StepCount}/{record.MaxSteps} · {elapsed}";

            (string label, Brush bg, Brush fg) = record.Status switch
            {
                SubagentStatus.Queued => ("In coda", UiStatusPalette.GrayBg, UiStatusPalette.GrayText),
                SubagentStatus.Running => ("In corso", UiStatusPalette.AmberBg, UiStatusPalette.AmberText),
                SubagentStatus.Completed => ("Fatto", UiStatusPalette.GreenBg, UiStatusPalette.GreenText),
                SubagentStatus.Cancelled => ("Fermato", UiStatusPalette.GrayBg, UiStatusPalette.GrayText),
                SubagentStatus.TimedOut => ("Timeout", UiStatusPalette.AmberBg, UiStatusPalette.AmberText),
                SubagentStatus.MaxStepsReached => ("Limite passi", UiStatusPalette.AmberBg, UiStatusPalette.AmberText),
                SubagentStatus.BlockedKillSwitch => ("Stop", UiStatusPalette.RedBg, UiStatusPalette.RedText),
                _ => ("Errore", UiStatusPalette.RedBg, UiStatusPalette.RedText)
            };

            return new SubagentViewItem(
                record.SubagentId,
                record.Title,
                record.Summary,
                meta,
                label,
                bg,
                fg,
                canStop ? Visibility.Visible : Visibility.Collapsed);
        }
    }
}
