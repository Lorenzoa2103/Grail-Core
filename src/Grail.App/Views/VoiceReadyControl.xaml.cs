using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using Grail.Core.Voice;

namespace Grail.App.Views;

public partial class VoiceReadyControl : UserControl
{
    private VoiceReadyCoordinator? _coordinator;
    private VoiceSessionService? _liveVoiceService;
    private bool _suppressEvents;

    public event EventHandler? SettingsChanged;

    public VoiceReadyControl()
    {
        InitializeComponent();
    }

    public void Initialize(VoiceReadyCoordinator? coordinator, VoiceSessionService? liveVoiceService = null)
    {
        _coordinator = coordinator;
        _liveVoiceService = liveVoiceService;
        RefreshUi();
    }

    public void RefreshUi()
    {
        if (_coordinator is null)
        {
            StatusDetailText.Text = "Servizio voce non inizializzato.";
            return;
        }

        VoiceReadySettings settings = _coordinator.Settings;
        _suppressEvents = true;
        try
        {
            WakeWordToggle.IsChecked = settings.WakeWordEnabled;
            VoiceChatModeToggle.IsChecked = settings.VoiceChatModeEnabled;
            SensitivitySlider.Value = Math.Round(settings.Sensitivity * 100.0);
            SensitivityValueText.Text = $"{SensitivitySlider.Value:0}%";
            SilenceTimeoutSlider.Value = settings.SilenceTimeoutSeconds;
            SilenceTimeoutValueText.Text = $"{settings.SilenceTimeoutSeconds} s";

            string tag = settings.PreferredEngine.ToString();
            foreach (object item in EngineComboBox.Items)
            {
                if (item is ComboBoxItem cbi && string.Equals(cbi.Tag as string, tag, StringComparison.Ordinal))
                {
                    EngineComboBox.SelectedItem = cbi;
                    break;
                }
            }
        }
        finally
        {
            _suppressEvents = false;
        }

        UpdateSnapshot(_coordinator.CurrentSnapshot);

        IReadOnlyList<VoiceEngineDiagnostics> diags = _coordinator.GetEngineDiagnostics();
        (bool sttOk, string sttName, string sttNote) = _coordinator.GetTranscriberStatus();
        IEnumerable<string> lines = diags
            .Select(d => $"• {d.DisplayName}: {(d.IsAvailable ? "OK" : "non disponibile")} — {d.Note}")
            .Append($"• Trascrizione locale: {(sttOk ? "OK" : "non disponibile")} ({sttName}) — {sttNote}");
        EnginesDiagText.Text = string.Join(Environment.NewLine, lines);

        bool liveActive = _liveVoiceService?.State is VoiceSessionState.Connecting or VoiceSessionState.Listening;
        ToggleGeminiLiveButton.Content = liveActive ? "Ferma Gemini Live" : "Sessione Gemini Live (audio cloud)";
    }

    public void UpdateSnapshot(VoiceReadySnapshot snapshot)
    {
        StatusBadgeText.Text = snapshot.BadgeText;
        StatusDetailText.Text = snapshot.StatusMessage;
        CpuMetricText.Text = string.Format(
            CultureInfo.GetCultureInfo("it-IT"),
            "CPU rilevamento wake word: {0:0.00}% · Audio inviato prima della wake word: MAI · Motore: {1}",
            snapshot.EstimatedCpuPercent,
            snapshot.ActiveEngineName);

        switch (snapshot.State)
        {
            case VoiceReadyState.CommandListening:
                ApplyBadge(UiStatusPalette.RedBg, UiStatusPalette.RedBorder, UiStatusPalette.RedDot, UiStatusPalette.RedText);
                break;
            case VoiceReadyState.WakeListening:
            case VoiceReadyState.Processing:
                ApplyBadge(UiStatusPalette.AmberBg, UiStatusPalette.AmberBorder, UiStatusPalette.AmberDot, UiStatusPalette.AmberText);
                break;
            case VoiceReadyState.Speaking:
                ApplyBadge(UiStatusPalette.GreenBg, UiStatusPalette.GreenBorder, UiStatusPalette.GreenDot, UiStatusPalette.GreenText);
                break;
            case VoiceReadyState.BlockedByKillSwitch:
            case VoiceReadyState.Error:
                ApplyBadge(UiStatusPalette.RedBg, UiStatusPalette.RedBorder, UiStatusPalette.RedDot, UiStatusPalette.RedText);
                break;
            default:
                ApplyBadge(UiStatusPalette.GrayBg, UiStatusPalette.GrayBorder, UiStatusPalette.GrayDot, UiStatusPalette.GrayText);
                break;
        }

        bool isActive = snapshot.State is VoiceReadyState.CommandListening or VoiceReadyState.Processing or VoiceReadyState.Speaking;
        ToggleVoiceButton.Content = isActive ? "Ferma voicechat (Ctrl+Alt+V)" : "Avvia voicechat (Ctrl+Alt+V)";
        ToggleMuteButton.Content = snapshot.IsMuted ? "Riattiva microfono" : "Muta microfono";
        ToggleVoiceButton.IsEnabled = snapshot.State != VoiceReadyState.BlockedByKillSwitch;
        ToggleMuteButton.IsEnabled = snapshot.State != VoiceReadyState.BlockedByKillSwitch;
    }

    private void ApplyBadge(
        System.Windows.Media.Brush bg,
        System.Windows.Media.Brush border,
        System.Windows.Media.Brush dot,
        System.Windows.Media.Brush text)
    {
        StatusBadge.Background = bg;
        StatusBadge.BorderBrush = border;
        StatusDot.Fill = dot;
        StatusBadgeText.Foreground = text;
    }

    private void Slider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (SensitivityValueText is null || SilenceTimeoutValueText is null)
        {
            return;
        }

        SensitivityValueText.Text = $"{SensitivitySlider.Value:0}%";
        SilenceTimeoutValueText.Text = $"{SilenceTimeoutSlider.Value:0} s";
    }

    private void SettingsControl_Changed(object sender, RoutedEventArgs e)
    {
        if (!_suppressEvents)
        {
            ApplyAndSave();
        }
    }

    private void EngineCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_suppressEvents)
        {
            ApplyAndSave();
        }
    }

    private void SaveSettings_Click(object sender, RoutedEventArgs e) => ApplyAndSave();

    private void ApplyAndSave()
    {
        if (_coordinator is null)
        {
            return;
        }

        WakeWordEngineKind engine = WakeWordEngineKind.Auto;
        if (EngineComboBox.SelectedItem is ComboBoxItem cbi &&
            cbi.Tag is string tag &&
            Enum.TryParse(tag, out WakeWordEngineKind parsed))
        {
            engine = parsed;
        }

        VoiceReadySettings updated = _coordinator.Settings with
        {
            WakeWordEnabled = WakeWordToggle.IsChecked == true,
            VoiceChatModeEnabled = VoiceChatModeToggle.IsChecked == true,
            Sensitivity = SensitivitySlider.Value / 100.0,
            SilenceTimeoutSeconds = (int)Math.Round(SilenceTimeoutSlider.Value),
            PreferredEngine = engine,
            SaveAudioRecordings = false
        };

        VoiceReadySnapshot snap = _coordinator.UpdateSettings(updated);
        UpdateSnapshot(snap);
        FeedbackText.Text = "Preferenze voce salvate su questo PC.";
        SettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ToggleVoice_Click(object sender, RoutedEventArgs e)
    {
        if (_coordinator is null) return;
        VoiceReadySnapshot snap = _coordinator.ToggleVoiceChat();
        RefreshUi();
        UpdateSnapshot(snap);
    }

    private void ToggleMute_Click(object sender, RoutedEventArgs e)
    {
        if (_coordinator is null) return;
        VoiceReadySnapshot snap = _coordinator.ToggleMute();
        UpdateSnapshot(snap);
    }

    private async void ToggleGeminiLive_Click(object sender, RoutedEventArgs e)
    {
        if (_liveVoiceService is null) return;
        ToggleGeminiLiveButton.IsEnabled = false;
        try
        {
            if (_liveVoiceService.State is VoiceSessionState.Connecting or VoiceSessionState.Listening)
            {
                await _liveVoiceService.StopSessionAsync("UserStopped");
                FeedbackText.Text = "Sessione Gemini Live fermata.";
            }
            else
            {
                VoiceSessionStartResult res = await _liveVoiceService.StartSessionAsync();
                FeedbackText.Text = res.Message;
            }
        }
        finally
        {
            ToggleGeminiLiveButton.IsEnabled = true;
            RefreshUi();
        }
    }
}
