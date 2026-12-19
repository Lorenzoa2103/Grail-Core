using System.Windows;
using System.Windows.Controls;
using Grail.Core.BrowserCopilot;

namespace Grail.App.Views;

/// <summary>
/// Task 68: scheda Browser semplificata in Strumenti (fuori dalle
/// Impostazioni). Solo Collega al browser, campo/stato token estensione e
/// stato chiaro del collegamento; la scheda completa resta in Impostazioni.
/// Il token si aggancia al servizio esistente (Task 67): incollato qui viene
/// salvato cifrato una volta sola con SaveExtensionToken e riusato a ogni
/// collegamento, esattamente come nella scheda completa. Nessun secondo flusso.
/// </summary>
public partial class BrowserSectionView : UserControl
{
    private BrowserCopilotService? _service;

    public event EventHandler? StatusChanged;
    public event EventHandler<string>? OpenGuidedSettingsRequested;

    public BrowserSectionView()
    {
        InitializeComponent();
    }

    public void Initialize(BrowserCopilotService service)
    {
        if (_service is not null)
        {
            _service.StatusChanged -= OnServiceStatusChanged;
        }

        _service = service;
        _service.StatusChanged += OnServiceStatusChanged;
        RefreshUiState();
    }

    public void RefreshUiState()
    {
        if (_service is null)
        {
            return;
        }

        ApplyStatus(_service.GetStatusSnapshot());
        ExtensionTokenStatusText.Text = _service.GetExtensionTokenStatus().Message;
    }

    private void OnServiceStatusChanged(object? sender, BrowserCopilotStatusSnapshot snapshot) =>
        Dispatcher.BeginInvoke(() =>
        {
            ApplyStatus(snapshot);
            if (_service is not null)
            {
                ExtensionTokenStatusText.Text = _service.GetExtensionTokenStatus().Message;
            }
        });

    private void ApplyStatus(BrowserCopilotStatusSnapshot snapshot)
    {
        bool connected = snapshot.ConnectionState is BrowserCopilotConnectionState.Connected
            or BrowserCopilotConnectionState.PausedPrivacy;
        ConnectButton.IsEnabled = !connected
            && snapshot.ConnectionState != BrowserCopilotConnectionState.Connecting
            && snapshot.ConnectionState != BrowserCopilotConnectionState.BlockedByKillSwitch;
        DisconnectButton.IsEnabled = connected
            || snapshot.ConnectionState == BrowserCopilotConnectionState.Connecting;
        ConnectionBadgeText.Text = snapshot.BadgeText;
        StatusText.Text = connected
            ? snapshot.StatusMessage
            : snapshot.Environment.HonestStatusSummary;

        switch (snapshot.ConnectionState)
        {
            case BrowserCopilotConnectionState.Connected:
                ConnectionBadge.Background = UiStatusPalette.GreenBg;
                ConnectionBadge.BorderBrush = UiStatusPalette.GreenBorder;
                ConnectionDot.Fill = UiStatusPalette.GreenDot;
                ConnectionBadgeText.Foreground = UiStatusPalette.GreenText;
                break;
            case BrowserCopilotConnectionState.PausedPrivacy:
            case BrowserCopilotConnectionState.Connecting:
                ConnectionBadge.Background = UiStatusPalette.AmberBg;
                ConnectionBadge.BorderBrush = UiStatusPalette.AmberBorder;
                ConnectionDot.Fill = UiStatusPalette.AmberDot;
                ConnectionBadgeText.Foreground = UiStatusPalette.AmberText;
                break;
            case BrowserCopilotConnectionState.BlockedByKillSwitch:
            case BrowserCopilotConnectionState.Error:
                ConnectionBadge.Background = UiStatusPalette.RedBg;
                ConnectionBadge.BorderBrush = UiStatusPalette.RedBorder;
                ConnectionDot.Fill = UiStatusPalette.RedDot;
                ConnectionBadgeText.Foreground = UiStatusPalette.RedText;
                break;
            default:
                ConnectionBadge.Background = UiStatusPalette.GrayBg;
                ConnectionBadge.BorderBrush = UiStatusPalette.GrayBorder;
                ConnectionDot.Fill = UiStatusPalette.GrayDot;
                ConnectionBadgeText.Foreground = UiStatusPalette.GrayText;
                break;
        }
    }

    private async void Connect_Click(object sender, RoutedEventArgs e)
    {
        if (_service is null)
        {
            return;
        }

        string token = ExtensionTokenBox.Password.Trim();
        ExtensionTokenBox.Clear();
        if (!string.IsNullOrWhiteSpace(token))
        {
            // Task 67 aggancio: salva cifrato una volta sola, poi ConnectAsync
            // riusa il token salvato (mai solo-sessione, mai reinserirlo).
            BrowserActionResult saved = _service.SaveExtensionToken(token);
            if (!saved.IsSuccess)
            {
                FeedbackText.Text = saved.Message;
                RefreshUiState();
                return;
            }
        }
        FeedbackText.Text = "Collegamento al browser in corso…";
        BrowserActionResult res = await _service.ConnectAsync();
        FeedbackText.Text = res.Message;
        RefreshUiState();
        StatusChanged?.Invoke(this, EventArgs.Empty);
    }

    private async void Disconnect_Click(object sender, RoutedEventArgs e)
    {
        if (_service is null)
        {
            return;
        }

        // Disconnetti manuale esplicito: scelta salvata e rispettata ai riavvii.
        await _service.DisconnectAsync(manual: true);
        FeedbackText.Text = "Disconnesso dal browser. Le tue schede sono rimaste aperte; Grail non si ricollegherà da solo finché non premi Collega al browser.";
        RefreshUiState();
        StatusChanged?.Invoke(this, EventArgs.Empty);
    }

    private void RefreshStatus_Click(object sender, RoutedEventArgs e)
    {
        RefreshUiState();
        FeedbackText.Text = "Stato aggiornato.";
    }

    private void OpenBrowserSettings_Click(object sender, RoutedEventArgs e) =>
        OpenGuidedSettingsRequested?.Invoke(this, "browser");
}
