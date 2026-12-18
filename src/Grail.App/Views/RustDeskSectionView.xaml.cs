using System.Windows;
using System.Windows.Controls;
using Grail.Core.Integrations;

namespace Grail.App.Views;

public partial class RustDeskSectionView : UserControl
{
    private RustDeskService? _rustDeskService;
    private bool _suppressEvents;
    private string? _currentId;

    public event EventHandler<string>? OpenGuidedSettingsRequested;
    public event EventHandler? StatusChanged;

    public RustDeskSectionView()
    {
        InitializeComponent();
    }

    public void Initialize(RustDeskService rustDeskService)
    {
        _rustDeskService = rustDeskService;
        _rustDeskService.StatusChanged += (_, snap) => Dispatcher.BeginInvoke(() => ApplySnapshot(snap));
        RefreshUiState();
    }

    public void RefreshUiState()
    {
        if (_rustDeskService is null)
        {
            return;
        }

        _suppressEvents = true;
        try
        {
            RustDeskSettings settings = _rustDeskService.GetSettings();
            DesktopControlToggle.IsChecked = settings.Enabled;
            SettingsSummaryText.Text = _rustDeskService.HasPermanentPassword()
                ? "Password permanente salvata in modo cifrato (DPAPI) su questo PC. Apri le impostazioni per modificarla o configurare Tailscale/server proprio."
                : "Nessuna password permanente configurata: apri le impostazioni Controllo remoto per impostarla e configurare Tailscale o un server proprio.";

            if (_rustDeskService.LastKnownStatus is not null)
            {
                ApplySnapshot(_rustDeskService.LastKnownStatus);
            }
        }
        finally
        {
            _suppressEvents = false;
        }
    }

    public void SetActionsEnabled(bool enabled)
    {
        DesktopControlToggle.IsEnabled = enabled;
        OpenAppButton.IsEnabled = enabled;
        CheckStatusButton.IsEnabled = enabled;
    }

    private void ApplySnapshot(RustDeskStatusSnapshot snap)
    {
        _currentId = snap.DeviceId;
        DeviceIdText.Text = string.IsNullOrWhiteSpace(snap.DeviceId) ? "—" : FormatRustDeskId(snap.DeviceId);
        CopyIdButton.IsEnabled = !string.IsNullOrWhiteSpace(snap.DeviceId);

        _suppressEvents = true;
        try
        {
            if (_rustDeskService is not null)
            {
                DesktopControlToggle.IsChecked = _rustDeskService.GetSettings().Enabled || snap.State == RustDeskState.Running;
            }
        }
        finally
        {
            _suppressEvents = false;
        }

        DependencyHealthResult health = DependencyHealthEvaluator.EvaluateBinaryTool(
            "RustDesk",
            snap.ExecutablePath,
            DependencyHealthEvaluator.MinRustDeskVersion,
            notInstalledReason: "Installa RustDesk ufficiale tramite winget oppure apri la pagina di download.");
        DependencyInstallButtonHelper.Apply(InstallButton, health, "Installa RustDesk");
        StatusText.Text = health.IsBrokenOrOutdated ? $"{health.Reason} ({snap.Summary})" : snap.Summary;

        StatusBadgeText.Text = snap.State switch
        {
            RustDeskState.Running => "Attivo",
            RustDeskState.Stopped => "Fermo",
            RustDeskState.NotInstalled => "Non installato",
            RustDeskState.BlockedKillSwitch => "Bloccato",
            _ => "Errore"
        };
    }

    private async void DesktopControlToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents || _rustDeskService is null)
        {
            return;
        }

        bool enabled = DesktopControlToggle.IsChecked == true;
        StatusText.Text = enabled ? "Avvio controllo desktop RustDesk in corso..." : "Arresto RustDesk in corso...";
        RustDeskOperationResult res = await _rustDeskService.SetEnabledAsync(enabled, "tools_rustdesk");
        StatusText.Text = res.Message;

        if (!res.IsSuccess && enabled)
        {
            _suppressEvents = true;
            DesktopControlToggle.IsChecked = false;
            _suppressEvents = false;
        }

        StatusChanged?.Invoke(this, EventArgs.Empty);
    }

    private async void Install_Click(object sender, RoutedEventArgs e)
    {
        if (_rustDeskService is null)
        {
            return;
        }

        InstallButton.IsEnabled = false;
        StatusText.Text = "Installazione RustDesk ufficiale in corso...";
        try
        {
            RustDeskOperationResult res = await _rustDeskService.InstallGuidedAsync();
            StatusText.Text = res.Message;
            StatusChanged?.Invoke(this, EventArgs.Empty);
        }
        finally
        {
            if (_rustDeskService.LastKnownStatus is { } latest)
            {
                ApplySnapshot(latest);
            }
            else
            {
                InstallButton.IsEnabled = true;
            }
        }
    }

    private async void OpenApp_Click(object sender, RoutedEventArgs e)
    {
        if (_rustDeskService is null)
        {
            return;
        }

        OpenAppButton.IsEnabled = false;
        try
        {
            RustDeskOperationResult res = await _rustDeskService.OpenAppAsync("tools_rustdesk");
            StatusText.Text = res.Message;
            StatusChanged?.Invoke(this, EventArgs.Empty);
        }
        finally
        {
            OpenAppButton.IsEnabled = true;
        }
    }

    private async void CheckStatus_Click(object sender, RoutedEventArgs e)
    {
        if (_rustDeskService is null)
        {
            return;
        }

        CheckStatusButton.IsEnabled = false;
        try
        {
            RustDeskStatusSnapshot snap = await _rustDeskService.CheckStatusAsync();
            ApplySnapshot(snap);
            StatusChanged?.Invoke(this, EventArgs.Empty);
        }
        finally
        {
            CheckStatusButton.IsEnabled = true;
        }
    }

    private void ToggleGuide_Click(object sender, RoutedEventArgs e)
    {
        bool show = MobileGuidePanel.Visibility != Visibility.Visible;
        MobileGuidePanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        GuideButton.Content = show ? "Chiudi guida" : "? Guida";
    }

    private void OpenAndroidApk_Click(object sender, RoutedEventArgs e)
    {
        if (_rustDeskService is null)
        {
            return;
        }

        bool opened = _rustDeskService.OpenOfficialMobileLink(RustDeskService.OfficialAndroidApkReleasesUrl);
        StatusText.Text = opened
            ? "Aperta la pagina ufficiale GitHub Releases per scaricare l'APK aarch64."
            : "Impossibile aprire il link GitHub Releases dal browser.";
    }

    private void OpenIosAppStore_Click(object sender, RoutedEventArgs e)
    {
        if (_rustDeskService is null)
        {
            return;
        }

        bool opened = _rustDeskService.OpenOfficialMobileLink(RustDeskService.OfficialIosAppStoreUrl);
        StatusText.Text = opened
            ? "Aperta la pagina ufficiale di RustDesk su Apple App Store."
            : "Impossibile aprire il link App Store dal browser.";
    }

    private void CopyId_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(_currentId))
        {
            Clipboard.SetText(_currentId);
            StatusText.Text = "ID RustDesk copiato negli appunti.";
        }
    }

    private void OpenRemoteSettings_Click(object sender, RoutedEventArgs e) =>
        OpenGuidedSettingsRequested?.Invoke(this, "remote");

    private static string FormatRustDeskId(string raw)
    {
        string compact = raw.Replace(" ", string.Empty, StringComparison.Ordinal);
        return compact.Length == 9 && compact.All(char.IsDigit)
            ? $"{compact[..3]} {compact[3..6]} {compact[6..]}"
            : compact;
    }
}
