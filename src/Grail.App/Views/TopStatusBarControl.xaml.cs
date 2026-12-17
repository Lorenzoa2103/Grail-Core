using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Shapes;
using Grail.Core.Vision;
using Grail.Core.Voice;

namespace Grail.App.Views;

public partial class TopStatusBarControl : UserControl
{
    public event EventHandler? KillSwitchToggleRequested;
    public event EventHandler? HelpGuideRequested;
    public event EventHandler<FrameworkElement>? SettingsMenuRequested;
    public event EventHandler? VoiceSettingsRequested;
    public event EventHandler? CopilotEyesSettingsRequested;

    private bool _onDemandVisionLooking;
    private CopilotEyesSnapshot? _copilotEyesSnapshot;

    public TopStatusBarControl()
    {
        InitializeComponent();
    }

    internal void SetAppStatus(StatusDotTone tone, string tooltip) =>
        ApplyPill(AppPill, AppDot, AppLabel, tone, tooltip);

    internal void SetBackendStatus(StatusDotTone tone, string tooltip) =>
        ApplyPill(BackendPill, BackendDot, BackendLabel, tone, tooltip);

    internal void SetGeminiStatus(StatusDotTone tone, string tooltip) =>
        ApplyPill(GeminiPill, GeminiDot, GeminiLabel, tone, tooltip);

    internal void SetGitHubSyncStatus(StatusDotTone tone, string tooltip) =>
        ApplyPill(GitHubSyncPill, GitHubSyncDot, GitHubSyncLabel, tone, tooltip);

    internal void SetAgyStatus(StatusDotTone tone, string tooltip) =>
        ApplyPill(AgyPill, AgyDot, AgyLabel, tone, tooltip);

    internal void SetAgentLinkStatus(StatusDotTone tone, string tooltip) =>
        ApplyPill(AgentLinkPill, AgentLinkDot, AgentLinkLabel, tone, tooltip);

    public void SetVisionLookingState(bool isLooking)
    {
        _onDemandVisionLooking = isLooking;
        RefreshVisionBadge();
    }

    public void SetCopilotEyesState(CopilotEyesSnapshot snapshot)
    {
        _copilotEyesSnapshot = snapshot;
        RefreshVisionBadge();
    }

    private void RefreshVisionBadge()
    {
        if (_onDemandVisionLooking || _copilotEyesSnapshot?.State == CopilotEyesState.Watching)
        {
            VisionBadge.Visibility = Visibility.Visible;
            VisionBadgeIcon.Symbol = Wpf.Ui.Controls.SymbolRegular.Eye20;
            VisionBadgeText.Text = "Sta guardando lo schermo";
            VisionBadge.Background = UiStatusPalette.AmberBg;
            VisionBadge.BorderBrush = UiStatusPalette.AmberBorder;
            VisionBadgeIcon.Foreground = UiStatusPalette.AmberDot;
            VisionBadgeText.Foreground = UiStatusPalette.AmberText;
            VisionBadge.ToolTip = (_copilotEyesSnapshot?.StatusMessage ?? "Grail sta guardando lo schermo.") + " (Clicca per impostazioni occhi · Ctrl+Alt+K stop)";
            return;
        }

        if (_copilotEyesSnapshot?.State == CopilotEyesState.PausedPrivacy)
        {
            VisionBadge.Visibility = Visibility.Visible;
            VisionBadgeIcon.Symbol = Wpf.Ui.Controls.SymbolRegular.ShieldCheckmark20;
            VisionBadgeText.Text = "Pausa privacy";
            VisionBadge.Background = UiStatusPalette.GreenBg;
            VisionBadge.BorderBrush = UiStatusPalette.GreenBorder;
            VisionBadgeIcon.Foreground = UiStatusPalette.GreenDot;
            VisionBadgeText.Foreground = UiStatusPalette.GreenText;
            VisionBadge.ToolTip = $"{_copilotEyesSnapshot.StatusMessage} (Clicca per impostazioni occhi)";
            return;
        }

        if (_copilotEyesSnapshot is { ShowAlwaysVisibleBadge: true })
        {
            VisionBadge.Visibility = Visibility.Visible;
            VisionBadgeIcon.Symbol = Wpf.Ui.Controls.SymbolRegular.Eye20;
            VisionBadgeText.Text = _copilotEyesSnapshot.BadgeText;
            VisionBadge.Background = UiStatusPalette.GrayBg;
            VisionBadge.BorderBrush = UiStatusPalette.GrayBorder;
            VisionBadgeIcon.Foreground = UiStatusPalette.GrayDot;
            VisionBadgeText.Foreground = UiStatusPalette.GrayText;
            VisionBadge.ToolTip = $"{_copilotEyesSnapshot.StatusMessage} (Clicca per impostazioni occhi)";
            return;
        }

        VisionBadge.Visibility = Visibility.Collapsed;
    }

    public void SetVoiceReadyState(VoiceReadySnapshot snapshot)
    {
        if (!snapshot.ShowAlwaysVisibleMicBadge && snapshot.State != VoiceReadyState.Muted)
        {
            MicBadge.Visibility = Visibility.Collapsed;
            return;
        }

        MicBadge.Visibility = Visibility.Visible;
        MicBadgeText.Text = snapshot.BadgeText;
        MicBadge.ToolTip = $"{snapshot.StatusMessage} (Clicca per impostazioni voce · Ctrl+Alt+V)";

        StatusDotTone tone = snapshot.State switch
        {
            VoiceReadyState.CommandListening => StatusDotTone.Red,
            VoiceReadyState.WakeListening or VoiceReadyState.Processing => StatusDotTone.Amber,
            VoiceReadyState.Speaking => StatusDotTone.Green,
            _ => StatusDotTone.Gray
        };
        ApplyPill(MicBadge, MicBadgeDot, MicBadgeText, tone, MicBadge.ToolTip.ToString() ?? string.Empty);
    }

    public void SetKillSwitchState(bool isEngaged)
    {
        KillSwitchButton.Content = isEngaged ? "Ripristina Grail" : "Stop emergenza";
        KillSwitchButton.Background = isEngaged ? UiStatusPalette.KillSwitchEngaged : UiStatusPalette.KillSwitchReady;
        KillSwitchButton.ToolTip = isEngaged
            ? "Lo stop di emergenza è attivo: Grail è fermo. Clicca per riattivarlo (scorciatoia: Ctrl+Alt+K)."
            : "Ferma subito tutte le operazioni di Grail e la voce (scorciatoie: Ctrl+Alt+K oppure Ctrl+Shift+Esc).";
    }

    private static void ApplyPill(Border pill, Ellipse dot, TextBlock label, StatusDotTone tone, string tooltip)
    {
        pill.ToolTip = tooltip;
        switch (tone)
        {
            case StatusDotTone.Green:
                pill.Background = UiStatusPalette.GreenBg;
                pill.BorderBrush = UiStatusPalette.GreenBorder;
                dot.Fill = UiStatusPalette.GreenDot;
                label.Foreground = UiStatusPalette.GreenText;
                break;
            case StatusDotTone.Amber:
                pill.Background = UiStatusPalette.AmberBg;
                pill.BorderBrush = UiStatusPalette.AmberBorder;
                dot.Fill = UiStatusPalette.AmberDot;
                label.Foreground = UiStatusPalette.AmberText;
                break;
            case StatusDotTone.Red:
                pill.Background = UiStatusPalette.RedBg;
                pill.BorderBrush = UiStatusPalette.RedBorder;
                dot.Fill = UiStatusPalette.RedDot;
                label.Foreground = UiStatusPalette.RedText;
                break;
            default:
                pill.Background = UiStatusPalette.GrayBg;
                pill.BorderBrush = UiStatusPalette.GrayBorder;
                dot.Fill = UiStatusPalette.GrayDot;
                label.Foreground = UiStatusPalette.GrayText;
                break;
        }
    }

    private void KillSwitchButton_Click(object sender, RoutedEventArgs e) =>
        KillSwitchToggleRequested?.Invoke(this, EventArgs.Empty);

    private void HelpGuideButton_Click(object sender, RoutedEventArgs e) =>
        HelpGuideRequested?.Invoke(this, EventArgs.Empty);

    private void QuickSettingsButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement anchor)
        {
            SettingsMenuRequested?.Invoke(this, anchor);
        }
    }

    private void MicBadge_Click(object sender, MouseButtonEventArgs e) =>
        VoiceSettingsRequested?.Invoke(this, EventArgs.Empty);

    private void VisionBadge_Click(object sender, MouseButtonEventArgs e) =>
        CopilotEyesSettingsRequested?.Invoke(this, EventArgs.Empty);
}
