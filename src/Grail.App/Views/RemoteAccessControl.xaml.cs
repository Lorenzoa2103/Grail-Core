using System.Windows;
using System.Windows.Controls;
using Grail.Core.Integrations;

namespace Grail.App.Views;

public partial class RemoteAccessControl : UserControl
{
    private RustDeskService? _rustDeskService;
    private bool _suppressEvents;
    private string? _currentRustDeskId;

    public event EventHandler? SettingsChanged;

    public RemoteAccessControl()
    {
        InitializeComponent();
    }

    public void Initialize(
        RustDeskService? rustDeskService,
        TailscaleService? tailscaleService,
        TailscaleRouteCoordinator? routeCoordinator)
    {
        _rustDeskService = rustDeskService;
        // Tailscale vive solo nel blocco in fondo alla scheda Dashboard.
        _ = tailscaleService;
        _ = routeCoordinator;

        if (_rustDeskService is not null)
        {
            _rustDeskService.StatusChanged += (_, snap) => Dispatcher.BeginInvoke(() => ApplyRustDeskSnapshot(snap));
        }

        RefreshUi();
    }

    public void RefreshUi()
    {
        _suppressEvents = true;
        try
        {
            if (_rustDeskService is not null)
            {
                RustDeskSettings rd = _rustDeskService.GetSettings();
                RustDeskEnabledToggle.IsChecked = rd.Enabled;
                RustDeskCustomServerToggle.IsChecked = rd.UseCustomServer;
                RustDeskCustomServerPanel.Visibility = rd.UseCustomServer ? Visibility.Visible : Visibility.Collapsed;
                RustDeskIdServerBox.Text = rd.CustomIdServer;
                RustDeskRelayServerBox.Text = rd.CustomRelayServer;
                RustDeskServerKeyBox.Text = rd.CustomServerKey;
                UpdatePasswordHint(_rustDeskService.HasPermanentPassword());

                if (_rustDeskService.LastKnownStatus is not null)
                {
                    ApplyRustDeskSnapshot(_rustDeskService.LastKnownStatus);
                }
            }

        }
        finally
        {
            _suppressEvents = false;
        }
    }

    private void ApplyRustDeskSnapshot(RustDeskStatusSnapshot snap)
    {
        _currentRustDeskId = snap.DeviceId;
        RustDeskIdText.Text = string.IsNullOrWhiteSpace(snap.DeviceId) ? "—" : FormatRustDeskId(snap.DeviceId);
        CopyRustDeskIdButton.IsEnabled = !string.IsNullOrWhiteSpace(snap.DeviceId);
        UpdatePasswordHint(snap.HasPermanentPassword);

        DependencyHealthResult health = DependencyHealthEvaluator.EvaluateBinaryTool(
            "RustDesk",
            snap.ExecutablePath,
            DependencyHealthEvaluator.MinRustDeskVersion,
            notInstalledReason: "Installa RustDesk ufficiale tramite winget oppure apre la pagina di download.");
        DependencyInstallButtonHelper.Apply(InstallRustDeskButton, health, "Installa RustDesk (automatico)");
        RustDeskStatusText.Text = health.IsBrokenOrOutdated ? $"{health.Reason} ({snap.Summary})" : snap.Summary;

        RustDeskBadgeText.Text = snap.State switch
        {
            RustDeskState.Running => "Attivo",
            RustDeskState.Stopped => "Fermo",
            RustDeskState.NotInstalled => "Non installato",
            RustDeskState.BlockedKillSwitch => "Bloccato",
            _ => "Errore"
        };
    }

    private void UpdatePasswordHint(bool hasPassword)
    {
        CopyRustDeskPasswordButton.IsEnabled = hasPassword;
        RustDeskPasswordHintText.Text = hasPassword
            ? "Password permanente salvata in modo cifrato su questo PC (DPAPI). Non viene mai inviata alla dashboard."
            : "Nessuna password permanente salvata in Grail. Inseriscine una o generala per l'accesso non presidiato.";
    }

    private async void RustDeskEnabledToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents || _rustDeskService is null)
        {
            return;
        }

        bool enabled = RustDeskEnabledToggle.IsChecked == true;
        RustDeskStatusText.Text = enabled ? "Avvio RustDesk in corso..." : "Arresto RustDesk in corso...";
        RustDeskOperationResult res = await _rustDeskService.SetEnabledAsync(enabled, "ui");
        RustDeskStatusText.Text = res.Message;

        if (!res.IsSuccess && enabled)
        {
            _suppressEvents = true;
            RustDeskEnabledToggle.IsChecked = false;
            _suppressEvents = false;
        }

        SettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    private async void InstallRustDesk_Click(object sender, RoutedEventArgs e)
    {
        if (_rustDeskService is null)
        {
            return;
        }

        InstallRustDeskButton.IsEnabled = false;
        RustDeskStatusText.Text = "Installazione RustDesk ufficiale in corso (winget)...";
        try
        {
            RustDeskOperationResult res = await _rustDeskService.InstallGuidedAsync();
            RustDeskStatusText.Text = res.Message;
            SettingsChanged?.Invoke(this, EventArgs.Empty);
        }
        finally
        {
            if (_rustDeskService.LastKnownStatus is { } latest)
            {
                ApplyRustDeskSnapshot(latest);
            }
            else
            {
                InstallRustDeskButton.IsEnabled = true;
            }
        }
    }

    private async void CheckRustDesk_Click(object sender, RoutedEventArgs e)
    {
        if (_rustDeskService is null)
        {
            return;
        }

        CheckRustDeskButton.IsEnabled = false;
        try
        {
            RustDeskStatusSnapshot snap = await _rustDeskService.CheckStatusAsync();
            ApplyRustDeskSnapshot(snap);
            SettingsChanged?.Invoke(this, EventArgs.Empty);
        }
        finally
        {
            CheckRustDeskButton.IsEnabled = true;
        }
    }

    private async void OpenRustDesk_Click(object sender, RoutedEventArgs e)
    {
        if (_rustDeskService is null)
        {
            return;
        }

        OpenRustDeskButton.IsEnabled = false;
        RustDeskStatusText.Text = "Apertura di RustDesk in corso...";
        try
        {
            RustDeskOperationResult res = await _rustDeskService.OpenAppAsync();
            RustDeskStatusText.Text = res.Message;
            SettingsChanged?.Invoke(this, EventArgs.Empty);
        }
        finally
        {
            OpenRustDeskButton.IsEnabled = true;
        }
    }

    private void ToggleRustDeskMobileGuide_Click(object sender, RoutedEventArgs e)
    {
        bool show = RustDeskMobileGuidePanel.Visibility != Visibility.Visible;
        RustDeskMobileGuidePanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        RustDeskMobileGuideButton.Content = show ? "Chiudi guida" : "? Guida";
    }

    private void OpenRustDeskAndroidApk_Click(object sender, RoutedEventArgs e)
    {
        if (_rustDeskService is null)
        {
            return;
        }

        bool opened = _rustDeskService.OpenOfficialMobileLink(RustDeskService.OfficialAndroidApkReleasesUrl);
        RustDeskStatusText.Text = opened
            ? "Aperta la pagina ufficiale GitHub Releases per scaricare l'APK aarch64."
            : "Impossibile aprire il link GitHub Releases dal browser.";
    }

    private void OpenRustDeskIosAppStore_Click(object sender, RoutedEventArgs e)
    {
        if (_rustDeskService is null)
        {
            return;
        }

        bool opened = _rustDeskService.OpenOfficialMobileLink(RustDeskService.OfficialIosAppStoreUrl);
        RustDeskStatusText.Text = opened
            ? "Aperta la pagina ufficiale di RustDesk su Apple App Store."
            : "Impossibile aprire il link App Store dal browser.";
    }

    private void CopyRustDeskId_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(_currentRustDeskId))
        {
            Clipboard.SetText(_currentRustDeskId);
            RustDeskStatusText.Text = "ID RustDesk copiato negli appunti.";
        }
    }

    private void GenerateRustDeskPassword_Click(object sender, RoutedEventArgs e)
    {
        string generated = RustDeskConfigStore.GenerateStrongPassword(16);
        RustDeskPasswordBox.Password = generated;
        RustDeskStatusText.Text = "Password sicura generata. Premi 'Imposta e salva password' per proteggerla e applicarla.";
    }

    private async void SaveRustDeskPassword_Click(object sender, RoutedEventArgs e)
    {
        if (_rustDeskService is null)
        {
            return;
        }

        string pwd = RustDeskPasswordBox.Password;
        SaveRustDeskPasswordButton.IsEnabled = false;
        try
        {
            RustDeskOperationResult res = await _rustDeskService.ApplyPermanentPasswordAsync(pwd);
            RustDeskPasswordBox.Clear();
            RustDeskStatusText.Text = res.Message;
            UpdatePasswordHint(_rustDeskService.HasPermanentPassword());
        }
        finally
        {
            SaveRustDeskPasswordButton.IsEnabled = true;
        }
    }

    private void CopyRustDeskPassword_Click(object sender, RoutedEventArgs e)
    {
        if (_rustDeskService is null)
        {
            return;
        }

        string? pwd = _rustDeskService.LoadPermanentPasswordForLocalCopy();
        if (string.IsNullOrEmpty(pwd))
        {
            RustDeskStatusText.Text = "Nessuna password salvata da copiare.";
            return;
        }

        Clipboard.SetText(pwd);
        RustDeskStatusText.Text = "Password permanente copiata negli appunti (rimane solo in locale su questo PC).";
    }

    private async void ClearRustDeskPassword_Click(object sender, RoutedEventArgs e)
    {
        if (_rustDeskService is null)
        {
            return;
        }

        RustDeskOperationResult res = await _rustDeskService.ClearPermanentPasswordAsync();
        RustDeskPasswordBox.Clear();
        RustDeskStatusText.Text = res.Message;
        UpdatePasswordHint(false);
    }

    private async void RustDeskCustomServerToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents || _rustDeskService is null)
        {
            return;
        }

        bool useCustom = RustDeskCustomServerToggle.IsChecked == true;
        RustDeskCustomServerPanel.Visibility = useCustom ? Visibility.Visible : Visibility.Collapsed;
        if (!useCustom)
        {
            RustDeskOperationResult res = await _rustDeskService.ApplyServerConfigAsync(
                false,
                RustDeskIdServerBox.Text,
                RustDeskRelayServerBox.Text,
                RustDeskServerKeyBox.Text);
            RustDeskStatusText.Text = res.Message;
            SettingsChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private async void ApplyRustDeskServer_Click(object sender, RoutedEventArgs e)
    {
        if (_rustDeskService is null)
        {
            return;
        }

        RustDeskOperationResult res = await _rustDeskService.ApplyServerConfigAsync(
            RustDeskCustomServerToggle.IsChecked == true,
            RustDeskIdServerBox.Text,
            RustDeskRelayServerBox.Text,
            RustDeskServerKeyBox.Text);
        RustDeskStatusText.Text = res.Message;
        SettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    private static string FormatRustDeskId(string raw)
    {
        string compact = raw.Replace(" ", string.Empty, StringComparison.Ordinal);
        if (compact.Length == 9 && compact.All(char.IsDigit))
        {
            return $"{compact[..3]} {compact[3..6]} {compact[6..]}";
        }

        return compact;
    }
}
