using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using Grail.Core.AgentLink;
using Grail.Core.Config;
using Grail.Core.Snapshot;
using Grail.Core.Sync;

namespace Grail.App.Views;

public partial class ReportSectionView : UserControl
{
    private SystemSnapshotService? _snapshotService;
    private EncryptedReportSyncService? _syncService;
    private AgentLinkBridgeService? _agentLinkService;
    private bool _actionsEnabled = true;
    private bool _isBusy;
    private string? _lastError;

    public event EventHandler? StatusChanged;
    public event EventHandler? BackToGitHubRequested;
    public event EventHandler<string>? OpenGuidedSettingsRequested;
    public event EventHandler<(string SectionName, string ErrorMessage)>? SendErrorToChatRequested;

    public ReportSectionView()
    {
        InitializeComponent();
    }

    public void Initialize(
        SystemSnapshotService snapshotService,
        EncryptedReportSyncService syncService,
        AgentLinkBridgeService agentLinkService)
    {
        _snapshotService = snapshotService;
        _syncService = syncService;
        _agentLinkService = agentLinkService;
        RefreshUiState();
    }

    /// <summary>
    /// Shows the contextual back button only when this tab was opened from
    /// Strumenti / Backup GitHub, so the user can return where they came from.
    /// Direct navigation from the sidebar keeps the tab clean.
    /// </summary>
    public void SetBackToGitHubVisible(bool visible) =>
        BackToGitHubButton.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;

    private void BackToGitHub_Click(object sender, RoutedEventArgs e) =>
        BackToGitHubRequested?.Invoke(this, EventArgs.Empty);

    public void SetActionsEnabled(bool enabled)
    {
        _actionsEnabled = enabled;
        CaptureReportButton.IsEnabled = _actionsEnabled && !_isBusy;
    }

    public void RefreshUiState()
    {
        if (_syncService is not null)
        {
            FeatureStatusReport gh = GuidedSetupHelper.EvaluateGitHubSyncStatus(_syncService);
            GitHubStatusDot.Fill = MapDot(gh.State);
            if (gh.State == FeatureHealthState.Active)
            {
                ReportSyncSettings s = _syncService.GetSettings();
                GitHubStatusText.Text = $"Attivo ({s.Owner}/{s.Repository})";
                ActionSublineText.Text = "Alla fine dell'acquisizione il report verrà cifrato e inviato in automatico su GitHub.";
                ConfigureGitHubButton.Content = "Impostazioni";
            }
            else if (gh.State == FeatureHealthState.Misconfigured)
            {
                GitHubStatusText.Text = "Configurazione incompleta";
                ActionSublineText.Text = "Il report verrà salvato solo su questo PC finché non completi il backup GitHub.";
                ConfigureGitHubButton.Content = "Completa";
            }
            else
            {
                GitHubStatusText.Text = "Disattivato (salva solo sul PC)";
                ActionSublineText.Text = "Il report verrà salvato su questo PC. Se attivi GitHub verrà inviato in automatico.";
                ConfigureGitHubButton.Content = "Configura";
            }
        }

        if (_agentLinkService is not null)
        {
            FeatureStatusReport muse = GuidedSetupHelper.EvaluateAgentLinkStatus(_agentLinkService);
            MuseStatusDot.Fill = MapDot(muse.State);
            if (muse.State == FeatureHealthState.Active)
            {
                MuseStatusText.Text = _syncService?.HasRecoveryKek() == true
                    ? "Collegato (Dashboard Web + Muse pronti)"
                    : "Collegato (manca frase segreta per Dashboard Web)";
                MuseOptionHintText.Text = "Se attivo, invia a Muse un riepilogo privo di dati sensibili (notifica WhatsApp a ogni report, anche tutto ok).";
                ConfigureMuseButton.Content = "Impostazioni";
            }
            else if (muse.State == FeatureHealthState.Misconfigured)
            {
                MuseStatusText.Text = "Configurazione incompleta";
                MuseOptionHintText.Text = "Completa il collegamento Muse per abilitare l'invio del riepilogo.";
                ConfigureMuseButton.Content = "Completa";
            }
            else
            {
                MuseStatusText.Text = "Non collegato";
                MuseOptionHintText.Text = "Muse non è ancora collegato: se attivi l'opzione, configura prima il collegamento.";
                ConfigureMuseButton.Content = "Configura";
            }
        }

        _ = LoadLatestSummaryAsync();
    }

    private async Task LoadLatestSummaryAsync()
    {
        if (_snapshotService is null)
        {
            return;
        }

        try
        {
            IReadOnlyList<SnapshotChainEntry> chain = await _snapshotService.GetChainEntriesAsync();
            if (chain.Count == 0)
            {
                LatestCountsPanel.Visibility = Visibility.Collapsed;
                DiffSummaryPanel.Visibility = Visibility.Collapsed;
                IntegrityBadge.Background = UiStatusPalette.GrayBg;
                IntegrityBadge.BorderBrush = UiStatusPalette.GrayBorder;
                IntegrityBadgeText.Foreground = UiStatusPalette.GrayText;
                IntegrityBadgeText.Text = "Nessun report";
                LatestReportMetaText.Text = "Non hai ancora acquisito alcun report. Premi Acquisisci report per iniziare.";
                return;
            }

            SnapshotChainEntry latest = chain[^1];
            string localTime = latest.CapturedUtc.ToLocalTime().ToString("dd/MM/yyyy 'alle' HH:mm", CultureInfo.InvariantCulture);
            LatestReportMetaText.Text = $"Report #{latest.Sequence} acquisito il {localTime} • Totale salvati: {chain.Count}.";

            SystemSnapshot? snapshot = await _snapshotService.LoadSnapshotByIdAsync(latest.SnapshotId);
            if (snapshot is not null)
            {
                ApplyCounts(
                    snapshot.InstalledApps.Count,
                    snapshot.Drivers.Count,
                    snapshot.Services.Count,
                    snapshot.Disks.Count,
                    snapshot.RecentErrors.Count);
            }

            IntegrityBadge.Background = UiStatusPalette.GreenBg;
            IntegrityBadge.BorderBrush = UiStatusPalette.GreenBorder;
            IntegrityBadgeText.Foreground = UiStatusPalette.GreenText;
            IntegrityBadgeText.Text = $"Firmato ({chain.Count})";
        }
        catch
        {
            // Non bloccare la UI in apertura se la lettura locale fallisce temporaneamente.
        }
    }

    public void StartCaptureReport()
    {
        if (CaptureReportButton.IsEnabled)
        {
            CaptureReport_Click(this, new RoutedEventArgs());
        }
    }

    private async void CaptureReport_Click(object sender, RoutedEventArgs e)
    {
        if (_snapshotService is null || _syncService is null || _agentLinkService is null || _isBusy || !_actionsEnabled)
        {
            return;
        }

        _isBusy = true;
        CaptureReportButton.IsEnabled = false;
        ClearError();
        ShowBanner("Raccolta dello stato del PC in corso...", isWarning: false, isSuccess: false);
        ActionHeadlineText.Text = "Acquisizione report in corso...";

        try
        {
            SnapshotGenerationResult result = await _snapshotService.CaptureAndSaveAsync(triggerSource: "report_view");
            if (!result.IsSuccess)
            {
                string err = result.ErrorMessage ?? "Impossibile acquisire il report del PC.";
                SetError(err);
                ActionHeadlineText.Text = "Acquisizione non riuscita";
                return;
            }

            ApplyCounts(
                result.AppsCount,
                result.DriversCount,
                result.ServicesCount,
                result.DisksCount,
                result.RecentErrorsCount);

            var notes = new List<string>
            {
                $"Report acquisito ({result.AppsCount} app, {result.DriversCount} driver, {result.ServicesCount} servizi, {result.DisksCount} dischi, {result.RecentErrorsCount} errori recenti)."
            };
            bool hasWarning = false;

            // Verifica integrità e differenze rispetto al report precedente
            SnapshotChainVerificationResult chain = await _snapshotService.VerifyChainAsync(triggerSource: "report_view");
            if (chain.IsValid)
            {
                IntegrityBadge.Background = UiStatusPalette.GreenBg;
                IntegrityBadge.BorderBrush = UiStatusPalette.GreenBorder;
                IntegrityBadgeText.Foreground = UiStatusPalette.GreenText;
                IntegrityBadgeText.Text = $"Integro ({chain.VerifiedEntries}/{chain.TotalEntries})";
            }
            else
            {
                IntegrityBadge.Background = UiStatusPalette.AmberBg;
                IntegrityBadge.BorderBrush = UiStatusPalette.AmberBorder;
                IntegrityBadgeText.Foreground = UiStatusPalette.AmberText;
                IntegrityBadgeText.Text = $"{chain.Issues.Count} anomalie";
                hasWarning = true;
            }

            if (chain.TotalEntries >= 2)
            {
                SnapshotDiffOperationResult diff = await _snapshotService.CompareLatestAsync(triggerSource: "report_view");
                if (diff.IsSuccess && diff.Diff is not null)
                {
                    DiffSummaryPanel.Visibility = Visibility.Visible;
                    DiffSummaryText.Text = diff.Diff.TotalChangesCount == 0
                        ? "Nessuna modifica rilevante rispetto al report precedente."
                        : $"{diff.Diff.TotalChangesCount} modifiche rilevate: {string.Join(" • ", diff.Diff.Highlights.Take(5))}";
                }
            }
            else
            {
                DiffSummaryPanel.Visibility = Visibility.Visible;
                DiffSummaryText.Text = "È il primo report salvato: dal prossimo potrai vedere cosa è cambiato.";
            }

            // Invio automatico su GitHub se configurato
            ReportSyncSettings syncSettings = _syncService.GetSettings();
            if (syncSettings.Enabled)
            {
                SyncUploadOperationResult syncResult = await _syncService.EnqueueAndSyncSnapshotAsync(
                    _snapshotService,
                    snapshotId: result.SnapshotId,
                    triggerSource: "report_view");
                if (syncResult.IsSuccess)
                {
                    notes.Add($"Inviato automaticamente su GitHub ({syncResult.UploadedCount}).");
                }
                else
                {
                    notes.Add($"Backup GitHub in attesa ({syncResult.PendingCount} in coda): {syncResult.ErrorMessage}");
                    hasWarning = true;
                }
            }

            FeatureStatusReport museStatus = GuidedSetupHelper.EvaluateAgentLinkStatus(_agentLinkService);

            // Invio automatico del report cifrato al backend Render per la Dashboard Web (POST /api/reports)
            if (museStatus.State == FeatureHealthState.Active)
            {
                BackendReportEncryptionResult backendEncryption = await _syncService
                    .TryEncryptSnapshotForBackendAsync(_snapshotService, result.SnapshotId);
                if (backendEncryption.IsReady && backendEncryption.Envelope is not null)
                {
                    AgentLinkOperationResult dashboardRes = await _agentLinkService
                        .SendEncryptedReportAsync(backendEncryption.Envelope, triggerSource: "report_view");
                    if (dashboardRes.IsSuccess)
                    {
                        notes.Add("Inviato alla Dashboard Web (cifrato).");
                    }
                    else
                    {
                        notes.Add($"Invio alla Dashboard Web non riuscito: {dashboardRes.Message}");
                        hasWarning = true;
                    }
                }
                else if (string.Equals(backendEncryption.ErrorCode, "missing_recovery_passphrase", StringComparison.Ordinal))
                {
                    notes.Add("Dashboard Web: imposta la frase segreta di recupero in Backup GitHub per inviare il report cifrato online.");
                    hasWarning = true;
                }
            }

            // Invio opzionale del riepilogo sicuro a Muse
            if (SendSummaryToMuseToggle.IsChecked == true)
            {
                if (museStatus.State != FeatureHealthState.Active)
                {
                    notes.Add("Riepilogo a Muse non inviato: completa prima il collegamento nelle Impostazioni.");
                    hasWarning = true;
                }
                else
                {
                    IReadOnlyList<SnapshotChainEntry> entries = await _snapshotService.GetChainEntriesAsync();
                    SnapshotChainEntry? latestEntry = entries.Count > 0 ? entries[^1] : null;
                    SystemSnapshot? latestSnapshot = latestEntry is not null
                        ? await _snapshotService.LoadSnapshotByIdAsync(latestEntry.SnapshotId)
                        : null;

                    if (latestEntry is not null && latestSnapshot is not null)
                    {
                        AgentLinkOperationResult museRes = await _agentLinkService.SendRedactedSnapshotSummaryAsync(
                            latestSnapshot,
                            latestEntry,
                            severity: latestSnapshot.RecentErrors.Count > 0 ? "warning" : "info",
                            triggerSource: "report_view");
                        if (museRes.IsSuccess)
                        {
                            notes.Add("Riepilogo sicuro inviato a Muse.");
                        }
                        else
                        {
                            notes.Add($"Invio a Muse non riuscito: {museRes.Message}");
                            hasWarning = true;
                        }
                    }
                }
            }

            string finalMessage = string.Join(" ", notes);
            ActionHeadlineText.Text = hasWarning ? "Report salvato con un avviso" : "Report acquisito correttamente";
            if (hasWarning)
            {
                SetError(finalMessage);
            }
            else
            {
                ShowBanner(finalMessage, isWarning: false, isSuccess: true);
            }

            await LoadLatestSummaryAsync();
            StatusChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            SetError($"Errore imprevisto durante l'acquisizione: {ex.Message}");
            ActionHeadlineText.Text = "Acquisizione non riuscita";
        }
        finally
        {
            _isBusy = false;
            CaptureReportButton.IsEnabled = _actionsEnabled;
        }
    }

    private void ApplyCounts(int apps, int drivers, int services, int disks, int errors)
    {
        CountAppsText.Text = apps.ToString(CultureInfo.InvariantCulture);
        CountDriversText.Text = drivers.ToString(CultureInfo.InvariantCulture);
        CountServicesText.Text = services.ToString(CultureInfo.InvariantCulture);
        CountDisksText.Text = disks.ToString(CultureInfo.InvariantCulture);
        CountErrorsText.Text = errors.ToString(CultureInfo.InvariantCulture);
        LatestCountsPanel.Visibility = Visibility.Visible;
    }

    private void OpenGitHubSettings_Click(object sender, RoutedEventArgs e) =>
        OpenGuidedSettingsRequested?.Invoke(this, "github");

    private void OpenMuseSettings_Click(object sender, RoutedEventArgs e) =>
        OpenGuidedSettingsRequested?.Invoke(this, "agentlink");

    private void SendErrorToChat_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(_lastError))
        {
            SendErrorToChatRequested?.Invoke(this, ("Report", _lastError));
        }
    }

    private void SetError(string message)
    {
        _lastError = message;
        SendErrorToChatButton.Visibility = Visibility.Visible;
        ShowBanner(message, isWarning: true, isSuccess: false);
    }

    private void ClearError()
    {
        _lastError = null;
        SendErrorToChatButton.Visibility = Visibility.Collapsed;
    }

    private void ShowBanner(string message, bool isWarning, bool isSuccess)
    {
        StatusBanner.Visibility = Visibility.Visible;
        StatusBannerText.Text = message;
        if (isSuccess)
        {
            StatusBanner.Background = UiStatusPalette.GreenBg;
            StatusBanner.BorderBrush = UiStatusPalette.GreenBorder;
            StatusBannerText.Foreground = UiStatusPalette.GreenText;
        }
        else if (isWarning)
        {
            StatusBanner.Background = UiStatusPalette.AmberBg;
            StatusBanner.BorderBrush = UiStatusPalette.AmberBorder;
            StatusBannerText.Foreground = UiStatusPalette.AmberText;
        }
        else
        {
            StatusBanner.Background = UiStatusPalette.GrayBg;
            StatusBanner.BorderBrush = UiStatusPalette.GrayBorder;
            StatusBannerText.Foreground = UiStatusPalette.GrayText;
        }
    }

    private static System.Windows.Media.SolidColorBrush MapDot(FeatureHealthState state) => state switch
    {
        FeatureHealthState.Active => UiStatusPalette.GreenDot,
        FeatureHealthState.Misconfigured => UiStatusPalette.AmberDot,
        FeatureHealthState.NotConfigured => UiStatusPalette.RedDot,
        _ => UiStatusPalette.GrayDot
    };
}
