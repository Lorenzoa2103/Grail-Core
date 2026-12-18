using System.Windows;
using System.Windows.Controls;
using Grail.Core.Voice;

namespace Grail.App.Views;

public partial class GeminiLiveControl : UserControl
{
    private VoiceSessionService? _liveVoiceService;

    public GeminiLiveControl()
    {
        InitializeComponent();
    }

    public void Initialize(VoiceSessionService? liveVoiceService)
    {
        _liveVoiceService = liveVoiceService;
        RefreshUi();
    }

    public void RefreshUi()
    {
        if (_liveVoiceService is null)
        {
            StatusDetailText.Text = "Servizio Gemini Live non inizializzato.";
            ToggleGeminiLiveButton.IsEnabled = false;
            return;
        }

        UpdateSnapshot(new VoiceStateSnapshot(
            _liveVoiceService.State,
            _liveVoiceService.IsMicrophoneActive,
            _liveVoiceService.State is VoiceSessionState.Connecting or VoiceSessionState.Listening
                ? "Sessione Gemini Live attiva."
                : "Microfono spento: nessuna sessione Gemini Live."));
    }

    public void UpdateSnapshot(VoiceStateSnapshot snapshot)
    {
        bool on = snapshot.State is VoiceSessionState.Connecting or VoiceSessionState.Listening;
        StatusBadge.Background = on ? UiStatusPalette.GreenBg : UiStatusPalette.RedBg;
        StatusBadge.BorderBrush = on ? UiStatusPalette.GreenBorder : UiStatusPalette.RedBorder;
        StatusDot.Fill = on ? UiStatusPalette.GreenDot : UiStatusPalette.RedDot;
        StatusBadgeText.Foreground = on ? UiStatusPalette.GreenText : UiStatusPalette.RedText;
        StatusBadgeText.Text = on ? "Gemini Live attivo" : "Microfono spento";
        ToggleGeminiLiveButton.Appearance = on
            ? Wpf.Ui.Controls.ControlAppearance.Success
            : Wpf.Ui.Controls.ControlAppearance.Danger;
        ToggleGeminiLiveButton.Icon = new Wpf.Ui.Controls.SymbolIcon(
            on ? Wpf.Ui.Controls.SymbolRegular.Mic20 : Wpf.Ui.Controls.SymbolRegular.MicOff20);
        ToggleGeminiLiveButton.Content = on ? "Ferma Gemini Live" : "Avvia Gemini Live";
        ToggleGeminiLiveButton.ToolTip = on
            ? "Microfono acceso (verde): clicca per fermare Gemini Live."
            : "Microfono spento (rosso): clicca per avviare Gemini Live.";
        StatusDetailText.Text = snapshot.StatusMessage;
    }

    private async void ToggleGeminiLive_Click(object sender, RoutedEventArgs e)
    {
        if (_liveVoiceService is null)
        {
            return;
        }

        ToggleGeminiLiveButton.IsEnabled = false;
        try
        {
            if (_liveVoiceService.State is VoiceSessionState.Connecting or VoiceSessionState.Listening)
            {
                await _liveVoiceService.StopSessionAsync("UserStopped");
                FeedbackText.Text = "Sessione Gemini Live fermata. Microfono spento.";
            }
            else
            {
                VoiceSessionStartResult result = await _liveVoiceService.StartSessionAsync();
                FeedbackText.Text = result.Message;
            }
        }
        finally
        {
            ToggleGeminiLiveButton.IsEnabled = true;
            RefreshUi();
        }
    }
}
