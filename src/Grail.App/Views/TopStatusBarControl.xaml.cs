using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Shapes;
using Grail.Core.BrowserCopilot;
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
    public event EventHandler? BrowserCopilotSettingsRequested;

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

    public void SetCopilotEyesState(CopilotEyesSnapshot snapshot)
    {
        _copilotEyesSnapshot = snapshot;
        RefreshVisionBadge();
    }

    public void SetBrowserCopilotState(BrowserCopilotStatusSnapshot snapshot)
    {
        if (!snapshot.ShowTopBarBadge)
        {
            BrowserBadge.Visibility = Visibility.Collapsed;
            return;
        }

        BrowserBadge.Visibility = Visibility.Visible;
        BrowserBadgeText.Text = snapshot.BadgeText;
        BrowserBadge.ToolTip = $"{snapshot.StatusMessage} (Clicca per aprire Browser co-pilota · Ctrl+Alt+K stop)";

        if (snapshot.ConnectionState == BrowserCopilotConnectionState.PausedPrivacy)
        {
            BrowserBadgeIcon.Symbol = Wpf.Ui.Controls.SymbolRegular.ShieldCheckmark20;
            BrowserBadge.Background = UiStatusPalette.AmberBg;
            BrowserBadge.BorderBrush = UiStatusPalette.AmberBorder;
            BrowserBadgeIcon.Foreground = UiStatusPalette.AmberDot;
            BrowserBadgeText.Foreground = UiStatusPalette.AmberText;
        }
        else if (snapshot.ConnectionState == BrowserCopilotConnectionState.Connected)
        {
            BrowserBadgeIcon.Symbol = Wpf.Ui.Controls.SymbolRegular.Globe20;
            BrowserBadge.Background = UiStatusPalette.GreenBg;
            BrowserBadge.BorderBrush = UiStatusPalette.GreenBorder;
            BrowserBadgeIcon.Foreground = UiStatusPalette.GreenDot;
            BrowserBadgeText.Foreground = UiStatusPalette.GreenText;
        }
        else
        {
            BrowserBadgeIcon.Symbol = Wpf.Ui.Controls.SymbolRegular.Globe20;
            BrowserBadge.Background = UiStatusPalette.GrayBg;
            BrowserBadge.BorderBrush = UiStatusPalette.GrayBorder;
            BrowserBadgeIcon.Foreground = UiStatusPalette.GrayDot;
            BrowserBadgeText.Foreground = UiStatusPalette.GrayText;
        }
    }

    private void RefreshVisionBadge()
    {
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

        if (_copilotEyesSnapshot is { ShowBadge: true })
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

    public void SetVoiceState(VoiceStateSnapshot snapshot)
    {
        bool on = snapshot.State is VoiceSessionState.Connecting or VoiceSessionState.Listening;
        MicBadge.Visibility = Visibility.Visible;
        MicBadgeText.Text = on ? "Gemini Live attivo" : "Microfono spento";
        string tooltip = on
            ? "Microfono acceso (verde): Gemini Live attivo. Ctrl+Alt+V per fermare."
            : "Microfono spento (rosso): Gemini Live non attivo. Ctrl+Alt+V per avviare.";
        ApplyPill(MicBadge, MicBadgeDot, MicBadgeText,
            on ? StatusDotTone.Green : StatusDotTone.Red, tooltip);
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
        bool isAlertBadge = pill.BorderThickness.Top > 0;
        switch (tone)
        {
            case StatusDotTone.Green:
                if (isAlertBadge)
                {
                    pill.Background = UiStatusPalette.GreenBg;
                    pill.BorderBrush = UiStatusPalette.GreenBorder;
                }
                else
                {
                    pill.Background = System.Windows.Media.Brushes.Transparent;
                    pill.BorderBrush = System.Windows.Media.Brushes.Transparent;
                }
                dot.Fill = UiStatusPalette.GreenDot;
                label.Foreground = UiStatusPalette.GreenText;
                break;
            case StatusDotTone.Amber:
                if (isAlertBadge)
                {
                    pill.Background = UiStatusPalette.AmberBg;
                    pill.BorderBrush = UiStatusPalette.AmberBorder;
                }
                else
                {
                    pill.Background = System.Windows.Media.Brushes.Transparent;
                    pill.BorderBrush = System.Windows.Media.Brushes.Transparent;
                }
                dot.Fill = UiStatusPalette.AmberDot;
                label.Foreground = UiStatusPalette.AmberText;
                break;
            case StatusDotTone.Red:
                if (isAlertBadge)
                {
                    pill.Background = UiStatusPalette.RedBg;
                    pill.BorderBrush = UiStatusPalette.RedBorder;
                }
                else
                {
                    pill.Background = System.Windows.Media.Brushes.Transparent;
                    pill.BorderBrush = System.Windows.Media.Brushes.Transparent;
                }
                dot.Fill = UiStatusPalette.RedDot;
                label.Foreground = UiStatusPalette.RedText;
                break;
            default:
                if (isAlertBadge)
                {
                    pill.Background = UiStatusPalette.GrayBg;
                    pill.BorderBrush = UiStatusPalette.GrayBorder;
                }
                else
                {
                    pill.Background = System.Windows.Media.Brushes.Transparent;
                    pill.BorderBrush = System.Windows.Media.Brushes.Transparent;
                }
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

    private void BrowserBadge_Click(object sender, MouseButtonEventArgs e) =>
        BrowserCopilotSettingsRequested?.Invoke(this, EventArgs.Empty);
}
