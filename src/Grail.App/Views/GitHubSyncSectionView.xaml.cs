using System.Windows;
using System.Windows.Controls;
using Grail.Core.Snapshot;
using Grail.Core.Sync;

namespace Grail.App.Views;

public partial class GitHubSyncSectionView : UserControl
{
    private static readonly BackupIntervalOption[] IntervalOptions =
    [
        new(1, "Ogni ora"),
        new(6, "Ogni 6 ore"),
        new(12, "Ogni 12 ore"),
        new(24, "Ogni 24 ore (consigliato)"),
        new(168, "Ogni 7 giorni")
    ];

    private EncryptedReportSyncService? _syncService;
    private SystemSnapshotService? _snapshotService;
    private PeriodicReportBackupScheduler? _backupScheduler;
    private bool _suppressIntervalChange;
    private string? _lastError;

    public event EventHandler? StatusChanged;
    public event EventHandler<string>? OpenGuidedSettingsRequested;
    public event EventHandler<(string SectionName, string ErrorMessage)>? SendErrorToChatRequested;

    public GitHubSyncSectionView()
    {
        InitializeComponent();
        AutoBackupIntervalComboBox.ItemsSource = IntervalOptions;
        AutoBackupIntervalComboBox.SelectedIndex = 3; // 24 ore
    }

    public void Initialize(
        EncryptedReportSyncService syncService,
        SystemSnapshotService snapshotService,
        PeriodicReportBackupScheduler backupScheduler)
    {
        _syncService = syncService;
        _snapshotService = snapshotService;
        _backupScheduler = backupScheduler;
        RefreshUiState();
    }

    public void OnPeriodicBackupCompleted(PeriodicBackupRunResult result)
    {
        string timeText = result.CompletedUtc?.ToLocalTime().ToString("HH:mm:ss") ?? DateTime.Now.ToString("HH:mm:ss");
        AutoBackupStatusText.Text = $"Ultimo backup automatico ({timeText}): {result.Message}";
        SyncStatusText.Text = result.Message;
        StatusChanged?.Invoke(this, EventArgs.Empty);
    }

    public void RefreshUiState()
    {
        if (_syncService is null)
        {
            return;
        }

        ReportSyncSettings settings = _syncService.GetSettings();
        SyncEnabledCheckBox.IsChecked = settings.Enabled;
        SyncOwnerTextBox.Text = settings.Owner;
        SyncRepoTextBox.Text = settings.Repository;
        SyncBranchTextBox.Text = string.IsNullOrWhiteSpace(settings.Branch) ? "main" : settings.Branch;
        AutoBackupEnabledCheckBox.IsChecked = settings.AutoBackupEnabled;

        _suppressIntervalChange = true;
        try
        {
            int hours = ReportSyncSettings.NormalizeAutoBackupIntervalHours(settings.AutoBackupIntervalHours);
            BackupIntervalOption match = IntervalOptions.FirstOrDefault(o => o.Hours == hours) ?? IntervalOptions[3];
            AutoBackupIntervalComboBox.SelectedItem = match;
        }
        finally
        {
            _suppressIntervalChange = false;
        }

        bool hasToken = _syncService.HasGitHubToken();
        bool hasKek = _syncService.HasRecoveryKek();
        bool isConnected = settings.Enabled && settings.HasRepositoryTarget && hasToken && hasKek;

        if (isConnected)
        {
            ConnectionBanner.Background = UiStatusPalette.GreenBg;
            ConnectionBanner.BorderBrush = UiStatusPalette.GreenBorder;
            ConnectionIconText.Text = "✓";
            ConnectionIconText.Foreground = UiStatusPalette.GreenDot;
            ConnectionTitleText.Text = "Repository GitHub connesso con successo";
            ConnectionTitleText.Foreground = UiStatusPalette.GreenText;
            ConnectionSubtitleText.Text = $"Destinazione: {settings.Owner}/{settings.Repository} (branch {settings.Branch}). I report vengono cifrati prima dell'invio.";
            ConnectionSubtitleText.Foreground = UiStatusPalette.GreenText;
            OpenGuidedGitHubButton.Visibility = Visibility.Collapsed;
        }
        else if (!settings.Enabled)
        {
            ConnectionBanner.Background = UiStatusPalette.GrayBg;
            ConnectionBanner.BorderBrush = UiStatusPalette.GrayBorder;
            ConnectionIconText.Text = "○";
            ConnectionIconText.Foreground = UiStatusPalette.GrayDot;
            ConnectionTitleText.Text = "Sincronizzazione GitHub disattivata";
            ConnectionTitleText.Foreground = UiStatusPalette.GrayText;
            ConnectionSubtitleText.Text = "Attiva la casella qui sotto oppure usa la configurazione guidata.";
            ConnectionSubtitleText.Foreground = UiStatusPalette.GrayText;
            OpenGuidedGitHubButton.Visibility = Visibility.Visible;
        }
        else
        {
            var missing = new List<string>();
            if (!settings.HasRepositoryTarget)
            {
                missing.Add("nome utente e repository");
            }

            if (!hasToken)
            {
                missing.Add("token GitHub");
            }

            if (!hasKek)
            {
                missing.Add("frase segreta di recupero");
            }

            ConnectionBanner.Background = UiStatusPalette.AmberBg;
            ConnectionBanner.BorderBrush = UiStatusPalette.AmberBorder;
            ConnectionIconText.Text = "!";
            ConnectionIconText.Foreground = UiStatusPalette.AmberDot;
            ConnectionTitleText.Text = "Configurazione GitHub incompleta";
            ConnectionTitleText.Foreground = UiStatusPalette.AmberText;
            ConnectionSubtitleText.Text = $"Configurata male — mancano ancora: {string.Join(", ", missing)}.";
            ConnectionSubtitleText.Foreground = UiStatusPalette.AmberText;
            OpenGuidedGitHubButton.Visibility = Visibility.Visible;
        }

        string selectedIntervalLabel = (AutoBackupIntervalComboBox.SelectedItem as BackupIntervalOption)?.Label ?? "Ogni 24 ore";
        AutoBackupStatusText.Text = settings.Enabled && settings.AutoBackupEnabled
            ? $"Backup automatici attivi: {selectedIntervalLabel}."
            : "Backup automatici disattivati.";

        string tokenState = hasToken ? "salvato" : "mancante";
        string passphraseState = hasKek ? "impostata" : "mancante";
        SyncStatusText.Text = settings.Enabled
            ? $"Stato: attivo • Token GitHub: {tokenState} • Frase segreta: {passphraseState}."
            : $"Stato: disattivato • Token GitHub: {tokenState} • Frase segreta: {passphraseState}.";
    }

    private ReportSyncSettings ReadSettingsFromUi()
    {
        int intervalHours = (AutoBackupIntervalComboBox.SelectedItem as BackupIntervalOption)?.Hours
            ?? ReportSyncSettings.DefaultAutoBackupIntervalHours;

        return new ReportSyncSettings(
            Enabled: SyncEnabledCheckBox.IsChecked == true,
            Owner: SyncOwnerTextBox.Text.Trim(),
            Repository: SyncRepoTextBox.Text.Trim(),
            Branch: string.IsNullOrWhiteSpace(SyncBranchTextBox.Text) ? "main" : SyncBranchTextBox.Text.Trim(),
            AutoBackupEnabled: AutoBackupEnabledCheckBox.IsChecked == true,
            AutoBackupIntervalHours: intervalHours);
    }

    private void SyncEnabledCheckBox_Click(object sender, RoutedEventArgs e)
    {
        if (_syncService is null)
        {
            return;
        }

        _syncService.UpdateSettings(ReadSettingsFromUi(), triggerSource: "ui_toggle");
        _backupScheduler?.RefreshSchedule();
        RefreshUiState();
        StatusChanged?.Invoke(this, EventArgs.Empty);
    }

    private void AutoBackupSettingsChanged_Click(object sender, RoutedEventArgs e)
    {
        if (_syncService is null)
        {
            return;
        }

        _syncService.UpdateSettings(ReadSettingsFromUi(), triggerSource: "ui_auto_backup_toggle");
        _backupScheduler?.RefreshSchedule();
        RefreshUiState();
        StatusChanged?.Invoke(this, EventArgs.Empty);
    }

    private void AutoBackupIntervalComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressIntervalChange || _syncService is null)
        {
            return;
        }

        _syncService.UpdateSettings(ReadSettingsFromUi(), triggerSource: "ui_auto_backup_interval");
        _backupScheduler?.RefreshSchedule();
        RefreshUiState();
        StatusChanged?.Invoke(this, EventArgs.Empty);
    }

    private void SaveSyncConfig_Click(object sender, RoutedEventArgs e)
    {
        if (_syncService is null)
        {
            return;
        }

        try
        {
            _syncService.UpdateSettings(ReadSettingsFromUi(), triggerSource: "ui_save");

            string token = SyncTokenPasswordBox.Password.Trim();
            if (!string.IsNullOrEmpty(token))
            {
                _syncService.SaveGitHubToken(token, triggerSource: "ui_save");
                SyncTokenPasswordBox.Clear();
            }

            string passphrase = SyncPassphrasePasswordBox.Password;
            if (!string.IsNullOrWhiteSpace(passphrase))
            {
                _syncService.SetRecoveryPassphrase(passphrase, triggerSource: "ui_save");
                SyncPassphrasePasswordBox.Clear();
            }

            _backupScheduler?.RefreshSchedule();
            RefreshUiState();
            SyncStatusText.Text = "Configurazione salvata in modo sicuro.";
            ClearError();
            StatusChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            SetError($"Errore durante il salvataggio: {ex.Message}");
        }
    }

    private void ClearSyncToken_Click(object sender, RoutedEventArgs e)
    {
        if (_syncService is null)
        {
            return;
        }

        _syncService.ClearGitHubToken(triggerSource: "ui_clear");
        SyncTokenPasswordBox.Clear();
        _backupScheduler?.RefreshSchedule();
        RefreshUiState();
        SyncStatusText.Text = "Token GitHub rimosso da questo PC.";
        StatusChanged?.Invoke(this, EventArgs.Empty);
    }

    private async void SyncNow_Click(object sender, RoutedEventArgs e)
    {
        if (_syncService is null || _snapshotService is null)
        {
            return;
        }

        SyncNowButton.IsEnabled = false;
        SyncStatusText.Text = "Sincronizzazione protetta in corso...";
        try
        {
            IReadOnlyList<PendingSyncItem> pending = await _syncService.GetPendingItemsAsync();
            SyncUploadOperationResult result = pending.Count > 0
                ? await _syncService.FlushQueueAsync(triggerSource: "ui_manual")
                : await _syncService.EnqueueAndSyncSnapshotAsync(_snapshotService, triggerSource: "ui_manual");

            if (result.IsSuccess)
            {
                ClearError();
                SyncStatusText.Text = $"Sincronizzazione completata: {result.UploadedCount} report inviati, {result.PendingCount} in attesa.";
            }
            else
            {
                SetError($"Sincronizzazione non completata ({result.PendingCount} in attesa): {result.ErrorMessage}");
            }
            StatusChanged?.Invoke(this, EventArgs.Empty);
        }
        finally
        {
            SyncNowButton.IsEnabled = true;
        }
    }

    private async void RestoreVerify_Click(object sender, RoutedEventArgs e)
    {
        if (_syncService is null)
        {
            return;
        }

        string passphrase = SyncPassphrasePasswordBox.Password;
        if (string.IsNullOrWhiteSpace(passphrase))
        {
            SyncStatusText.Text = "Inserisci prima la tua frase segreta di recupero nel campo dedicato, poi premi Verifica / Ripristina ultimo.";
            return;
        }

        RestoreVerifyButton.IsEnabled = false;
        SyncStatusText.Text = "Download e verifica dell'ultimo report da GitHub in corso...";
        try
        {
            ReportRestoreResult result = await _syncService.RestoreAndVerifyLatestAsync(
                recoveryPassphrase: passphrase,
                triggerSource: "ui_restore_verify");
            SyncPassphrasePasswordBox.Clear();

            if (result.IsSuccess && result.Snapshot is not null && result.Manifest is not null)
            {
                ClearError();
                SyncStatusText.Text =
                    $"Verifica riuscita: report #{result.Manifest.Sequence} integro e leggibile " +
                    $"({result.Snapshot.InstalledApps.Count} app, {result.Snapshot.Services.Count} servizi, {result.Snapshot.Disks.Count} dischi).";
            }
            else
            {
                SetError($"Verifica non riuscita: {result.ErrorMessage}");
            }
        }
        finally
        {
            RestoreVerifyButton.IsEnabled = true;
        }
    }

    private async void CreateSnapshot_Click(object sender, RoutedEventArgs e)
    {
        if (_snapshotService is null)
        {
            return;
        }

        CreateSnapshotButton.IsEnabled = false;
        SyncStatusText.Text = "Creazione del nuovo report PC in corso...";
        try
        {
            SnapshotGenerationResult result = await _snapshotService.CaptureAndSaveAsync(triggerSource: "sync_panel_ui");
            SyncStatusText.Text = result.IsSuccess
                ? $"Nuovo report PC creato ({result.FileName}): {result.AppsCount} app, {result.ServicesCount} servizi, {result.DisksCount} dischi."
                : result.ErrorMessage ?? "Errore durante la creazione del report PC.";
        }
        finally
        {
            CreateSnapshotButton.IsEnabled = true;
        }
    }

    private async void CheckDiff_Click(object sender, RoutedEventArgs e)
    {
        if (_snapshotService is null)
        {
            return;
        }

        CheckDiffButton.IsEnabled = false;
        SyncStatusText.Text = "Controllo integrità e modifiche in corso...";
        try
        {
            SnapshotChainVerificationResult chain = await _snapshotService.VerifyChainAsync(triggerSource: "sync_panel_ui");
            string chainStatus = chain.IsValid
                ? $"Report integri ({chain.VerifiedEntries}/{chain.TotalEntries})"
                : $"Attenzione: {chain.Issues.Count} anomalie su {chain.TotalEntries} report";

            if (chain.TotalEntries < 2)
            {
                SyncStatusText.Text = $"{chainStatus}. Servono almeno 2 report per vedere cosa è cambiato.";
                return;
            }

            SnapshotDiffOperationResult diff = await _snapshotService.CompareLatestAsync(triggerSource: "sync_panel_ui");
            SyncStatusText.Text = diff.IsSuccess && diff.Diff is not null
                ? $"{chainStatus} • Modifiche rilevate ({diff.Diff.TotalChangesCount}): {string.Join(" | ", diff.Diff.Highlights.Take(4))}"
                : $"{chainStatus} • Confronto non disponibile: {diff.ErrorMessage}";
        }
        finally
        {
            CheckDiffButton.IsEnabled = true;
        }
    }

    private void OpenGuidedGitHub_Click(object sender, RoutedEventArgs e) =>
        OpenGuidedSettingsRequested?.Invoke(this, "github");

    private void SendErrorToChat_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(_lastError))
        {
            SendErrorToChatRequested?.Invoke(this, ("Report GitHub", _lastError));
        }
    }

    private void SetError(string message)
    {
        _lastError = message;
        SyncStatusText.Text = message;
        SendErrorToChatButton.Visibility = Visibility.Visible;
    }

    private void ClearError()
    {
        _lastError = null;
        SendErrorToChatButton.Visibility = Visibility.Collapsed;
    }

    private sealed record BackupIntervalOption(int Hours, string Label);
}

