using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using Grail.Core.Vision;
using Wpf.Ui.Controls;

namespace Grail.App.Views;

public partial class CopilotEyesControl : UserControl
{
    private CopilotEyesCoordinator? _coordinator;
    private bool _suppressEvents;

    public event EventHandler? SettingsChanged;

    public CopilotEyesControl()
    {
        InitializeComponent();
    }

    public void Initialize(CopilotEyesCoordinator? coordinator)
    {
        _coordinator = coordinator;
        RefreshUi();
    }

    public void RefreshUi()
    {
        if (_coordinator is null)
        {
            StatusDetailText.Text = "Servizio occhi co-pilota non inizializzato.";
            return;
        }

        CopilotEyesSettings settings = _coordinator.Settings;
        _suppressEvents = true;
        try
        {
            EnabledToggle.IsChecked = settings.Enabled;
            AgentContextToggle.IsChecked = settings.IncludeContextInAgentLoop;
            PauseSelfWindowToggle.IsChecked = settings.PauseWhenGrailForeground;

            ActiveIntervalSlider.Value = Math.Round(settings.ActiveIntervalMs / 1000.0);
            IdleIntervalSlider.Value = Math.Round(settings.IdleIntervalMs / 1000.0);
            CpuCapSlider.Value = settings.CpuCapPercent;
            UpdateSliderLabels();
        }
        finally
        {
            _suppressEvents = false;
        }

        UpdateSnapshot(_coordinator.CurrentSnapshot);
    }

    public void UpdateSnapshot(CopilotEyesSnapshot snapshot)
    {
        StatusBadgeText.Text = snapshot.BadgeText;
        StatusDetailText.Text = snapshot.StatusMessage;

        if (snapshot.State == CopilotEyesState.PausedPrivacy)
        {
            ContextSummaryText.Text = "Finestra attiva: nascosta automaticamente per pausa privacy.";
        }
        else if (!string.IsNullOrWhiteSpace(snapshot.ActiveProcessName))
        {
            string titlePart = string.IsNullOrWhiteSpace(snapshot.RedactedWindowTitle)
                ? string.Empty
                : $" — \"{snapshot.RedactedWindowTitle}\"";
            ContextSummaryText.Text = $"Finestra attiva: {snapshot.ActiveProcessName}{titlePart} ({snapshot.PrimaryControlsCount} controlli principali)";
        }
        else
        {
            ContextSummaryText.Text = snapshot.IsMonitoringEnabled
                ? "Finestra attiva: in attesa del primo rilevamento."
                : "Finestra attiva: nessuna (monitoraggio spento)";
        }

        ResourceMetricText.Text = string.Format(
            CultureInfo.GetCultureInfo("it-IT"),
            "CPU occhi co-pilota: {0:0.00}% · Cadenza attuale: {1:0.0} s · Screenshot salvati su disco: MAI",
            snapshot.EstimatedCpuPercent,
            snapshot.CurrentIntervalMs / 1000.0);

        switch (snapshot.State)
        {
            case CopilotEyesState.Watching:
                StatusIcon.Symbol = SymbolRegular.Eye20;
                ApplyBadge(UiStatusPalette.AmberBg, UiStatusPalette.AmberBorder, UiStatusPalette.AmberDot, UiStatusPalette.AmberText);
                break;
            case CopilotEyesState.PausedPrivacy:
                StatusIcon.Symbol = SymbolRegular.ShieldCheckmark20;
                ApplyBadge(UiStatusPalette.GreenBg, UiStatusPalette.GreenBorder, UiStatusPalette.GreenDot, UiStatusPalette.GreenText);
                break;
            case CopilotEyesState.BlockedByKillSwitch:
            case CopilotEyesState.Error:
                StatusIcon.Symbol = SymbolRegular.EyeOff20;
                ApplyBadge(UiStatusPalette.RedBg, UiStatusPalette.RedBorder, UiStatusPalette.RedDot, UiStatusPalette.RedText);
                break;
            default:
                StatusIcon.Symbol = SymbolRegular.Eye20;
                ApplyBadge(UiStatusPalette.GrayBg, UiStatusPalette.GrayBorder, UiStatusPalette.GrayDot, UiStatusPalette.GrayText);
                break;
        }

        bool isBlocked = snapshot.State == CopilotEyesState.BlockedByKillSwitch;
        ToggleEyesButton.IsEnabled = !isBlocked;
        RefreshSampleButton.IsEnabled = !isBlocked && snapshot.IsMonitoringEnabled;
        ToggleEyesButton.Content = _coordinator?.Settings.Enabled == true
            ? "Spegni occhi co-pilota"
            : "Attiva occhi co-pilota";
    }

    private void ApplyBadge(
        System.Windows.Media.Brush bg,
        System.Windows.Media.Brush border,
        System.Windows.Media.Brush iconBrush,
        System.Windows.Media.Brush text)
    {
        StatusBadge.Background = bg;
        StatusBadge.BorderBrush = border;
        StatusIcon.Foreground = iconBrush;
        StatusBadgeText.Foreground = text;
    }

    private void UpdateSliderLabels()
    {
        if (ActiveIntervalValueText is null || IdleIntervalValueText is null || CpuCapValueText is null)
        {
            return;
        }

        CultureInfo it = CultureInfo.GetCultureInfo("it-IT");
        ActiveIntervalValueText.Text = string.Format(it, "{0:0.0} s", ActiveIntervalSlider.Value);
        IdleIntervalValueText.Text = string.Format(it, "{0:0} s", IdleIntervalSlider.Value);
        CpuCapValueText.Text = string.Format(it, "{0:0.0}%", CpuCapSlider.Value);
    }

    private void Slider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e) =>
        UpdateSliderLabels();

    private void SettingsControl_Changed(object sender, RoutedEventArgs e)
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

        CopilotEyesSettings updated = _coordinator.Settings with
        {
            Enabled = EnabledToggle.IsChecked == true,
            IncludeContextInAgentLoop = AgentContextToggle.IsChecked == true,
            PauseWhenGrailForeground = PauseSelfWindowToggle.IsChecked == true,
            ActiveIntervalMs = (int)Math.Round(ActiveIntervalSlider.Value * 1000.0),
            IdleIntervalMs = (int)Math.Round(IdleIntervalSlider.Value * 1000.0),
            CpuCapPercent = Math.Round(CpuCapSlider.Value, 1),
            SaveScreenshotsToDisk = false
        };

        CopilotEyesSnapshot snap = _coordinator.UpdateSettings(updated);
        UpdateSnapshot(snap);
        FeedbackText.Text = "Preferenze occhi co-pilota salvate su questo PC.";
        SettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ToggleEyes_Click(object sender, RoutedEventArgs e)
    {
        if (_coordinator is null)
        {
            return;
        }

        bool nextEnabled = !_coordinator.Settings.Enabled;
        CopilotEyesSnapshot snap = _coordinator.SetEnabled(nextEnabled);
        RefreshUi();
        UpdateSnapshot(snap);
        SettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    private async void RefreshSample_Click(object sender, RoutedEventArgs e)
    {
        if (_coordinator is null)
        {
            return;
        }

        RefreshSampleButton.IsEnabled = false;
        try
        {
            CopilotEyesSnapshot snap = await _coordinator.SampleOnceAsync();
            UpdateSnapshot(snap);
            FeedbackText.Text = snap.StatusMessage;
        }
        finally
        {
            RefreshSampleButton.IsEnabled = _coordinator.Settings.Enabled && _coordinator.State != CopilotEyesState.BlockedByKillSwitch;
        }
    }
}

