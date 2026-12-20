using System.Windows;
using System.Windows.Controls;
using Grail.Core.Integrations;
using Grail.Core.Vision;
using Grail.Tools.Vision;
using Wpf.Ui.Controls;

namespace Grail.App.Views;

/// <summary>Occhi pronti su richiesta con Grail aperto: solo stato, nessuna scansione continua.</summary>
public partial class CopilotEyesControl : UserControl
{
    private CopilotEyesCoordinator? _coordinator;

    public event EventHandler? SettingsChanged;

    public CopilotEyesControl()
    {
        InitializeComponent();
        Loaded += (_, _) => RefreshAgentDesktopUi();
    }

    public void Initialize(CopilotEyesCoordinator? coordinator)
    {
        _coordinator = coordinator;
        RefreshAgentDesktopUi();
        RefreshUi();
    }

    public void RefreshUi()
    {
        if (_coordinator is null)
        {
            StatusDetailText.Text = "Servizio occhi co-pilota non inizializzato.";
            return;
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
            ContextSummaryText.Text = "Finestra attiva: nessuna lettura finché non la chiedi.";
        }

        ResourceMetricText.Text = "A riposo: nessuna scansione e nessun tetto CPU · lettura solo su richiesta via agent-desktop, nessuna immagine";

        switch (snapshot.State)
        {
            case CopilotEyesState.Ready:
                StatusIcon.Symbol = SymbolRegular.Eye20;
                ApplyBadge(UiStatusPalette.GrayBg, UiStatusPalette.GrayBorder, UiStatusPalette.GrayDot, UiStatusPalette.GrayText);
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

        RefreshSampleButton.IsEnabled = snapshot.State != CopilotEyesState.BlockedByKillSwitch;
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

    private void RefreshAgentDesktopUi()
    {
        bool installed = AgentDesktopInstaller.IsInstalled();
        var health = installed
            ? new DependencyHealthResult(DependencyInstallState.InstalledOk, AgentDesktopInstaller.Version,
                "agent-desktop presente accanto a Grail: occhi pronti su richiesta, nessuna immagine.")
            : new DependencyHealthResult(DependencyInstallState.NotInstalled, null,
                "agent-desktop assente: Grail lo scarica da solo al primo avvio, oppure premi Installa agent-desktop.");
        DependencyInstallButtonHelper.Apply(InstallAgentDesktopButton, health, "Installa agent-desktop");
        AgentDesktopStatusText.Text = health.Reason;
    }

    private async void InstallAgentDesktop_Click(object sender, RoutedEventArgs e)
    {
        InstallAgentDesktopButton.IsEnabled = false;
        try
        {
            FeedbackText.Text = "Download agent-desktop ufficiale in corso (SHA256 verificato)...";
            (bool ok, string message) = await AgentDesktopInstaller.EnsureInstalledAsync();
            FeedbackText.Text = message;
            if (ok)
            {
                SettingsChanged?.Invoke(this, EventArgs.Empty);
            }
        }
        finally
        {
            RefreshAgentDesktopUi();
        }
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
            SettingsChanged?.Invoke(this, EventArgs.Empty);
        }
        finally
        {
            RefreshSampleButton.IsEnabled = _coordinator.State != CopilotEyesState.BlockedByKillSwitch;
        }
    }
}
