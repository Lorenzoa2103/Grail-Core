using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using Grail.Core.Background;
using Grail.Core.Notifications;
using Grail.Tools.System;

namespace Grail.App.Views;

public partial class FrontendSectionView : UserControl
{
    private BackgroundServicesSupervisor? _backgroundSupervisor;
    private StartupEmailConfigStore? _startupEmailConfigStore;
    private StartupEmailNotificationService? _startupEmailService;
    private WindowsStartupManager? _startupManager;
    private string? _lastError;

    public event EventHandler<BackgroundSupervisorSnapshot>? BackgroundStateUpdated;
    public event EventHandler<(string SectionName, string ErrorMessage)>? SendErrorToChatRequested;

    public FrontendSectionView()
    {
        InitializeComponent();
    }

    public void Initialize(
        BackgroundServicesSupervisor backgroundSupervisor,
        StartupEmailConfigStore startupEmailConfigStore,
        StartupEmailNotificationService startupEmailService,
        WindowsStartupManager startupManager)
    {
        _backgroundSupervisor = backgroundSupervisor;
        _startupEmailConfigStore = startupEmailConfigStore;
        _startupEmailService = startupEmailService;
        _startupManager = startupManager;

        RefreshBackgroundSettingsUi();
        RefreshStartupEmailUiState();
        UpdateBackgroundStatus(_backgroundSupervisor.GetSnapshot());
    }

    public void UpdateBackgroundStatus(BackgroundSupervisorSnapshot snapshot)
    {
        BgServicesStatusText.Text =
            $"Servizi automatici: {(snapshot.OptInEnabled ? "attivi" : "disattivati")} • " +
            $"Backend (:{snapshot.Backend.Port}): {FormatServiceStateLabel(snapshot.Backend.State)} • " +
            $"Frontend (:{snapshot.Frontend.Port}): {FormatServiceStateLabel(snapshot.Frontend.State)}.";

        UpdateDashboardHint(snapshot);
    }

    public void SetStartupEmailStatus(string message)
    {
        StartupEmailStatusText.Text = message;
    }

    public void OpenDashboard()
    {
        if (_backgroundSupervisor is null || _startupEmailConfigStore is null)
        {
            return;
        }

        BackgroundSupervisorSnapshot snapshot = _backgroundSupervisor.GetSnapshot();
        Uri? targetUri = ResolveDashboardTargetUri(snapshot);

        if (targetUri is null)
        {
            BgServicesStatusText.Text = "Indirizzo della dashboard non valido.";
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = targetUri.AbsoluteUri,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            SetError($"Impossibile aprire il browser su {targetUri.AbsoluteUri}: {ex.Message}", isBgStatus: true);
        }
    }

    private Uri? ResolveDashboardTargetUri(BackgroundSupervisorSnapshot snapshot)
    {
        if (_backgroundSupervisor is null || _startupEmailConfigStore is null)
        {
            return null;
        }

        if (snapshot.Frontend.State == BackgroundServiceState.Running)
        {
            string localUrl = _backgroundSupervisor.CurrentSettings.GetFrontendLocalUrl();
            if (Uri.TryCreate(localUrl, UriKind.Absolute, out Uri? localUri) &&
                localUri.IsLoopback &&
                localUri.Scheme == Uri.UriSchemeHttp)
            {
                return localUri;
            }
        }

        StartupEmailSettings emailSettings = _startupEmailConfigStore.LoadSettings();
        if (StartupEmailNotificationService.TryNormalizeDashboardUrl(emailSettings.DashboardUrl, out string remoteUrl, out _) &&
            Uri.TryCreate(remoteUrl, UriKind.Absolute, out Uri? remoteUri) &&
            remoteUri.Scheme == Uri.UriSchemeHttps)
        {
            return remoteUri;
        }

        string fallbackUrl = _backgroundSupervisor.CurrentSettings.GetFrontendLocalUrl();
        if (Uri.TryCreate(fallbackUrl, UriKind.Absolute, out Uri? fallbackUri) &&
            fallbackUri.IsLoopback &&
            fallbackUri.Scheme == Uri.UriSchemeHttp)
        {
            return fallbackUri;
        }

        return null;
    }

    private void UpdateDashboardHint(BackgroundSupervisorSnapshot snapshot)
    {
        Uri? target = ResolveDashboardTargetUri(snapshot);
        DashboardTargetHintText.Text = target is not null
            ? $"Aprirà nel browser: {target.AbsoluteUri}"
            : "Avvia il frontend locale oppure inserisci l'indirizzo online della dashboard qui sotto.";
    }

    private void RefreshBackgroundSettingsUi()
    {
        if (_backgroundSupervisor is null)
        {
            return;
        }

        BackgroundServicesSettings s = _backgroundSupervisor.CurrentSettings;
        BgEnabledCheckBox.IsChecked = s.Enabled;
        BgBackendEnabledCheckBox.IsChecked = s.BackendEnabled;
        BgFrontendEnabledCheckBox.IsChecked = s.FrontendEnabled;
        BgBackendPortTextBox.Text = s.BackendPort.ToString(CultureInfo.InvariantCulture);
        BgFrontendPortTextBox.Text = s.FrontendPort.ToString(CultureInfo.InvariantCulture);
        BgStartMinimizedCheckBox.IsChecked = s.StartAppMinimized;
    }

    private void RefreshStartupEmailUiState()
    {
        if (_startupEmailConfigStore is null)
        {
            return;
        }

        StartupEmailSettings settings = _startupEmailConfigStore.LoadSettings();
        StartupEmailEnabledCheckBox.IsChecked = settings.Enabled;
        StartupEmailRecipientTextBox.Text = settings.RecipientEmail;
        StartupEmailDashboardUrlTextBox.Text = settings.DashboardUrl;
        StartupEmailSmtpHostTextBox.Text = settings.SmtpHost;
        StartupEmailSmtpPortTextBox.Text = settings.SmtpPort.ToString(CultureInfo.InvariantCulture);
        StartupEmailSmtpUserTextBox.Text = settings.SmtpUsername;

        StartupEmailPasswordSource source;
        try
        {
            source = _startupEmailConfigStore.ResolvePassword().Source;
        }
        catch
        {
            source = StartupEmailPasswordSource.None;
        }

        string passwordLabel = source switch
        {
            StartupEmailPasswordSource.EnvironmentVariable => "presente nelle variabili Windows",
            StartupEmailPasswordSource.Dpapi => "salvata su questo PC",
            _ => "non configurata"
        };

        StartupEmailStatusText.Text =
            $"Notifica email: {(settings.Enabled ? "attiva (solo all'accensione del PC)" : "disattivata")} • Password: {passwordLabel}.";

        if (_backgroundSupervisor is not null)
        {
            UpdateDashboardHint(_backgroundSupervisor.GetSnapshot());
        }
    }

    private void OpenDashboard_Click(object sender, RoutedEventArgs e) => OpenDashboard();

    private async void SaveBgConfig_Click(object sender, RoutedEventArgs e)
    {
        if (_backgroundSupervisor is null || _startupManager is null)
        {
            return;
        }

        if (!int.TryParse(BgBackendPortTextBox.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int backendPort) ||
            !int.TryParse(BgFrontendPortTextBox.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int frontendPort))
        {
            BgServicesStatusText.Text = "Inserisci numeri di porta validi (tra 1024 e 65535).";
            return;
        }

        BackgroundServicesSettings current = _backgroundSupervisor.CurrentSettings;
        var updated = new BackgroundServicesSettings
        {
            Enabled = BgEnabledCheckBox.IsChecked == true,
            BackendEnabled = BgBackendEnabledCheckBox.IsChecked == true,
            FrontendEnabled = BgFrontendEnabledCheckBox.IsChecked == true,
            BackendPort = backendPort,
            FrontendPort = frontendPort,
            StartAppMinimized = BgStartMinimizedCheckBox.IsChecked == true,
            BackendWorkingDirectory = current.BackendWorkingDirectory,
            FrontendWorkingDirectory = current.FrontendWorkingDirectory
        };

        if (!updated.TryValidate(out string? validationError))
        {
            BgServicesStatusText.Text = validationError ?? "Configurazione porte non valida.";
            return;
        }

        SaveBgConfigButton.IsEnabled = false;
        try
        {
            BackgroundSupervisorSnapshot snapshot = await _backgroundSupervisor.ApplySettingsAsync(updated);
            if (_startupManager.IsEnabled())
            {
                _startupManager.SetEnabled(true, startMinimized: updated.StartAppMinimized);
            }

            UpdateBackgroundStatus(snapshot);
            BackgroundStateUpdated?.Invoke(this, snapshot);
        }
        catch (Exception ex)
        {
            BgServicesStatusText.Text = $"Errore nel salvataggio: {ex.Message}";
        }
        finally
        {
            SaveBgConfigButton.IsEnabled = true;
        }
    }

    private async void StartBgServices_Click(object sender, RoutedEventArgs e)
    {
        if (_backgroundSupervisor is null)
        {
            return;
        }

        if (!_backgroundSupervisor.CurrentSettings.Enabled)
        {
            BgServicesStatusText.Text = "Attiva prima la spunta 'Mantieni attivi Backend e Frontend' e premi 'Salva e applica'.";
            return;
        }

        StartBgServicesButton.IsEnabled = false;
        try
        {
            BackgroundSupervisorSnapshot snapshot = await _backgroundSupervisor.StartAllAsync();
            UpdateBackgroundStatus(snapshot);
            BackgroundStateUpdated?.Invoke(this, snapshot);
        }
        finally
        {
            StartBgServicesButton.IsEnabled = true;
        }
    }

    private async void StopBgServices_Click(object sender, RoutedEventArgs e)
    {
        if (_backgroundSupervisor is null)
        {
            return;
        }

        StopBgServicesButton.IsEnabled = false;
        try
        {
            BackgroundSupervisorSnapshot snapshot = await _backgroundSupervisor.StopAllAsync("user_stopped");
            UpdateBackgroundStatus(snapshot);
            BackgroundStateUpdated?.Invoke(this, snapshot);
        }
        finally
        {
            StopBgServicesButton.IsEnabled = true;
        }
    }

    private void SaveStartupEmailConfig_Click(object sender, RoutedEventArgs e)
    {
        if (_startupEmailConfigStore is null)
        {
            return;
        }

        if (!int.TryParse(StartupEmailSmtpPortTextBox.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int smtpPort))
        {
            StartupEmailStatusText.Text = "Inserisci un numero di porta valido (es. 587).";
            return;
        }

        string username = StartupEmailSmtpUserTextBox.Text.Trim();
        var updated = new StartupEmailSettings(
            Enabled: StartupEmailEnabledCheckBox.IsChecked == true,
            RecipientEmail: StartupEmailRecipientTextBox.Text.Trim(),
            DashboardUrl: StartupEmailDashboardUrlTextBox.Text.Trim(),
            SmtpHost: StartupEmailSmtpHostTextBox.Text.Trim(),
            SmtpPort: smtpPort,
            SmtpUsername: username,
            SenderEmail: username);

        if (updated.Enabled)
        {
            var (isValid, error) = StartupEmailNotificationService.ValidateSettings(updated);
            if (!isValid)
            {
                StartupEmailStatusText.Text = error ?? "Controlla i dati inseriti per l'email.";
                return;
            }
        }

        try
        {
            _startupEmailConfigStore.SaveSettings(updated);

            string enteredPassword = StartupEmailPasswordBox.Password;
            if (!string.IsNullOrWhiteSpace(enteredPassword))
            {
                _startupEmailConfigStore.SavePassword(enteredPassword);
                StartupEmailPasswordBox.Clear();
            }

            RefreshStartupEmailUiState();
            StartupEmailStatusText.Text += " • Impostazioni salvate.";
        }
        catch (Exception ex)
        {
            StartupEmailStatusText.Text = $"Errore durante il salvataggio: {ex.Message}";
        }
    }

    private void ClearStartupEmailPassword_Click(object sender, RoutedEventArgs e)
    {
        if (_startupEmailConfigStore is null)
        {
            return;
        }

        try
        {
            _startupEmailConfigStore.ClearPassword();
            StartupEmailPasswordBox.Clear();
            RefreshStartupEmailUiState();
            StartupEmailStatusText.Text += " • Password rimossa.";
        }
        catch (Exception ex)
        {
            StartupEmailStatusText.Text = $"Errore nella rimozione della password: {ex.Message}";
        }
    }

    private async void SendStartupEmailTest_Click(object sender, RoutedEventArgs e)
    {
        if (_startupEmailService is null)
        {
            return;
        }

        SendStartupEmailTestButton.IsEnabled = false;
        StartupEmailStatusText.Text = "Invio dell'email di prova in corso...";
        try
        {
            StartupEmailSendResult result = await _startupEmailService.SendTestEmailAsync();
            if (result.IsSuccess)
            {
                ClearError();
                StartupEmailStatusText.Text = result.Message;
            }
            else
            {
                SetError(result.Message, isBgStatus: false);
            }
        }
        finally
        {
            SendStartupEmailTestButton.IsEnabled = true;
        }
    }

    private void SendErrorToChat_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(_lastError))
        {
            SendErrorToChatRequested?.Invoke(this, ("Frontend e Dashboard", _lastError));
        }
    }

    private void SetError(string message, bool isBgStatus)
    {
        _lastError = message;
        if (isBgStatus)
        {
            BgServicesStatusText.Text = message;
        }
        else
        {
            StartupEmailStatusText.Text = message;
        }

        SendErrorToChatButton.Visibility = Visibility.Visible;
    }

    private void ClearError()
    {
        _lastError = null;
        SendErrorToChatButton.Visibility = Visibility.Collapsed;
    }

    private static string FormatServiceStateLabel(BackgroundServiceState state) => state switch
    {
        BackgroundServiceState.Running => "Attivo",
        BackgroundServiceState.Starting => "Avvio...",
        BackgroundServiceState.Restarting => "Riavvio...",
        BackgroundServiceState.Crashed => "Errore",
        BackgroundServiceState.StoppedByKillSwitch => "Fermo (stop emergenza)",
        BackgroundServiceState.Stopped => "Fermo",
        _ => "Spento"
    };
}

