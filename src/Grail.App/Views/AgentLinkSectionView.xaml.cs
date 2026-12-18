using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using Grail.Core.AgentLink;
using Grail.Core.Chat;
using Grail.Core.Config;
using Grail.Core.Snapshot;
using Grail.Core.Sync;

namespace Grail.App.Views;

public partial class AgentLinkSectionView : UserControl
{
    private readonly ObservableCollection<AgentLinkReplyViewItem> _replies = [];
    private readonly ObservableCollection<RemoteCommandViewItem> _remoteCommands = [];

    private AgentLinkBridgeService? _agentLinkService;
    private SystemSnapshotService? _snapshotService;
    private EncryptedReportSyncService? _syncService;
    private Func<string, CancellationToken, Task<ChatTurnResult>>? _sendChatTurn;
    private readonly HashSet<string> _autoAppliedReplyIds = new(StringComparer.Ordinal);
    private bool _autoApplyRunning;
    private string? _lastError;

    public event EventHandler? StatusChanged;
    public event EventHandler<ChatTurnResult>? GuidanceTurnExecuted;
    public event EventHandler<string>? OpenGuidedSettingsRequested;
    public event EventHandler<(string SectionName, string ErrorMessage)>? SendErrorToChatRequested;

    public AgentLinkSectionView()
    {
        InitializeComponent();
        AgentLinkRepliesList.ItemsSource = _replies;
        RemoteCommandsList.ItemsSource = _remoteCommands;
    }

    public void Initialize(
        AgentLinkBridgeService agentLinkService,
        SystemSnapshotService snapshotService,
        Func<string, CancellationToken, Task<ChatTurnResult>> sendChatTurn,
        EncryptedReportSyncService? syncService = null)
    {
        _agentLinkService = agentLinkService;
        _snapshotService = snapshotService;
        _syncService = syncService;
        _sendChatTurn = sendChatTurn;
        RefreshUiState();
    }

    public void PrefillBackendUrlIfEmpty(string backendUrl)
    {
        if (!string.IsNullOrWhiteSpace(backendUrl) && string.IsNullOrWhiteSpace(AgentLinkUrlTextBox.Text))
        {
            AgentLinkUrlTextBox.Text = backendUrl;
        }
    }

    public void RefreshUiState()
    {
        if (_agentLinkService is null)
        {
            return;
        }

        AgentLinkSettings settings = _agentLinkService.GetSettings();
        AgentLinkEnabledCheckBox.IsChecked = settings.Enabled;
        AgentLinkAutoPollCheckBox.IsChecked = settings.AutoPollEnabled;
        if (!string.IsNullOrWhiteSpace(settings.BackendBaseUrl))
        {
            AgentLinkUrlTextBox.Text = settings.BackendBaseUrl;
        }

        AgentLinkDeviceIdTextBox.Text = settings.DeviceId;
        AgentLinkPollSecondsTextBox.Text = settings.PollIntervalSeconds.ToString(CultureInfo.InvariantCulture);

        FeatureStatusReport report = GuidedSetupHelper.EvaluateAgentLinkStatus(_agentLinkService);
        AgentLinkStatusBanner.Visibility = report.State == FeatureHealthState.Active ? Visibility.Collapsed : Visibility.Visible;
        AgentLinkBannerText.Text = $"{report.ShortStatusLabel}: {report.DetailedReason}";

        string keyState;
        try
        {
            AgentLinkApiKeyResolution key = _agentLinkService.ResolveApiKey();
            keyState = key.Source switch
            {
                AgentLinkApiKeySource.EnvironmentVariable => "presente nelle variabili Windows",
                AgentLinkApiKeySource.Dpapi => "salvata su questo PC",
                _ => "mancante"
            };
        }
        catch (InvalidOperationException)
        {
            keyState = "non leggibile (reinseriscila)";
        }

        AgentLinkStatusText.Text = settings.Enabled
            ? (settings.IsListening
                ? $"Collegamento attivo e in ascolto automatico • PC: {settings.DeviceId} • Canale: istantaneo (long polling) • Chiave: {keyState}."
                : $"Collegato ma non in ascolto • PC: {settings.DeviceId} • I comandi remoti non arrivano • Chiave: {keyState}.")
            : $"Collegamento disattivato • Chiave: {keyState}.";

        UpdateChannelStatusUi(_agentLinkService.ChannelStatus);
    }

    public void UpdateChannelStatusUi(RemoteChannelStatus status)
    {
        (string badge, string bgHex) = status.State switch
        {
            RemoteChannelState.Connected => ("Connesso live", "#2610B981"),
            RemoteChannelState.Connecting => ("Connessione...", "#26F59E0B"),
            RemoteChannelState.Reconnecting => ("Riconnessione...", "#26F59E0B"),
            RemoteChannelState.PausedKillSwitch => ("Kill Switch", "#26EF4444"),
            RemoteChannelState.Revoked => ("Chiave revocata", "#26EF4444"),
            RemoteChannelState.Error => ("Errore", "#26EF4444"),
            _ => ("Disconnesso", "#2664748B")
        };

        RemoteChannelStateBadge.Text = badge;
        RemoteChannelPill.Background = (System.Windows.Media.Brush)new System.Windows.Media.BrushConverter().ConvertFromString(bgHex)!;

        string lastBeat = status.LastHeartbeatUtc.HasValue
            ? $" • Ultimo contatto: {status.LastHeartbeatUtc.Value.ToLocalTime():HH:mm:ss}"
            : string.Empty;
        string countPart = status.ExecutedCount > 0 ? $" • Comandi gestiti: {status.ExecutedCount}" : string.Empty;
        RemoteChannelDetailText.Text = $"{status.Message}{lastBeat}{countPart}";
    }

    public void AddRemoteCommandEvent(RemoteCommandExecutionEvent evt)
    {
        _remoteCommands.Insert(0, RemoteCommandViewItem.From(evt));
        while (_remoteCommands.Count > 20)
        {
            _remoteCommands.RemoveAt(_remoteCommands.Count - 1);
        }
    }

    public void UpdateRepliesUi(AgentLinkPollResult result)
    {
        AgentLinkStatusText.Text = result.Message;
        if (!result.IsSuccess)
        {
            SetError(result.Message);
            return;
        }

        ClearError();

        _replies.Clear();
        foreach (AgentLinkReply reply in result.Replies)
        {
            _replies.Add(AgentLinkReplyViewItem.From(reply));
        }

        // Task 71: indicazioni Muse eseguite da sole, senza "Applica" né conferma locale.
        _ = AutoApplyNewRepliesAsync(result.Replies);
    }

    private async Task AutoApplyNewRepliesAsync(IReadOnlyList<AgentLinkReply> replies)
    {
        if (_autoApplyRunning || _agentLinkService is null || _sendChatTurn is null)
        {
            return;
        }

        _autoApplyRunning = true;
        try
        {
            foreach (AgentLinkReply reply in replies)
            {
                if (!_autoAppliedReplyIds.Add(reply.Id))
                {
                    continue;
                }

                AgentLinkStatusText.Text = $"Eseguo l'indicazione '{reply.Title}'...";
                AgentLinkGuidanceExecutionResult result = await _agentLinkService.ApplyGuidanceWithPolicyAsync(
                    reply,
                    _sendChatTurn,
                    triggerSource: "agentlink_auto");

                if (result.ChatTurn is not null)
                {
                    GuidanceTurnExecuted?.Invoke(this, result.ChatTurn);
                }

                if (result.AcknowledgedOnBackend || result.ErrorKind == AgentLinkErrorKind.Expired)
                {
                    AgentLinkReplyViewItem? existing = _replies.FirstOrDefault(x => x.Reply.Id == reply.Id);
                    if (existing is not null)
                    {
                        _replies.Remove(existing);
                    }
                }

                AgentLinkStatusText.Text = result.Message;
                StatusChanged?.Invoke(this, EventArgs.Empty);
            }
        }
        catch (Exception ex)
        {
            SetError($"Esecuzione automatica indicazione non riuscita: {ex.Message}");
        }
        finally
        {
            _autoApplyRunning = false;
        }
    }

    private AgentLinkSettings ReadSettingsFromUi()
    {
        int pollSeconds = int.TryParse(AgentLinkPollSecondsTextBox.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed)
            ? parsed
            : AgentLinkSettings.DefaultPollIntervalSeconds;

        return new AgentLinkSettings(
            Enabled: AgentLinkEnabledCheckBox.IsChecked == true,
            BackendBaseUrl: AgentLinkUrlTextBox.Text.Trim(),
            DeviceId: AgentLinkDeviceIdTextBox.Text.Trim(),
            PollIntervalSeconds: pollSeconds,
            AutoPollEnabled: AgentLinkAutoPollCheckBox.IsChecked == true);
    }

    private void AgentLinkEnabledCheckBox_Click(object sender, RoutedEventArgs e)
    {
        if (_agentLinkService is null)
        {
            return;
        }

        if (AgentLinkEnabledCheckBox.IsChecked == true)
        {
            AgentLinkAutoPollCheckBox.IsChecked = true;
        }

        AgentLinkSettings updated = ReadSettingsFromUi();
        _agentLinkService.UpdateSettings(updated, triggerSource: "ui_toggle");
        ApplyAutoPolling(_agentLinkService.GetSettings());
        RefreshUiState();
        StatusChanged?.Invoke(this, EventArgs.Empty);
    }

    private void AgentLinkAutoPollCheckBox_Click(object sender, RoutedEventArgs e)
    {
        if (_agentLinkService is null)
        {
            return;
        }

        // While the Muse connection is on, automatic listening stays on too.
        // Turning listening off therefore means turning the connection off.
        if (AgentLinkAutoPollCheckBox.IsChecked != true)
        {
            AgentLinkEnabledCheckBox.IsChecked = false;
        }

        AgentLinkSettings updated = ReadSettingsFromUi();
        _agentLinkService.UpdateSettings(updated, triggerSource: "ui_toggle_autopoll");
        ApplyAutoPolling(_agentLinkService.GetSettings());
        RefreshUiState();
        StatusChanged?.Invoke(this, EventArgs.Empty);
    }

    private void SaveAgentLinkConfig_Click(object sender, RoutedEventArgs e)
    {
        if (_agentLinkService is null)
        {
            return;
        }

        string rawKey = AgentLinkApiKeyPasswordBox.Password;
        AgentLinkApiKeyPasswordBox.Clear();

        try
        {
            AgentLinkSettings updated = ReadSettingsFromUi();
            _agentLinkService.UpdateSettings(updated, triggerSource: "ui_save");

            if (!string.IsNullOrWhiteSpace(rawKey))
            {
                _agentLinkService.SaveApiKey(rawKey, triggerSource: "ui_save");
            }

            ApplyAutoPolling(_agentLinkService.GetSettings());
            RefreshUiState();
            AgentLinkStatusText.Text += " Configurazione salvata.";
            StatusChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            AgentLinkStatusText.Text = ex.Message;
        }
    }

    private async void RevokeAgentLinkKey_Click(object sender, RoutedEventArgs e)
    {
        if (_agentLinkService is null)
        {
            return;
        }

        RevokeAgentLinkKeyButton.IsEnabled = false;
        AgentLinkStatusText.Text = "Revoca della chiave in corso...";

        try
        {
            AgentLinkOperationResult result = await _agentLinkService.RevokeApiKeyAsync(triggerSource: "ui_revoke");
            _replies.Clear();
            RefreshUiState();
            AgentLinkStatusText.Text = result.Message;
            StatusChanged?.Invoke(this, EventArgs.Empty);
        }
        finally
        {
            RevokeAgentLinkKeyButton.IsEnabled = true;
        }
    }

    private async void SendAgentLinkReport_Click(object sender, RoutedEventArgs e)
    {
        if (_agentLinkService is null || _snapshotService is null)
        {
            return;
        }

        SendAgentLinkReportButton.IsEnabled = false;
        AgentLinkStatusText.Text = "Invio del riepilogo sicuro dell'ultimo report PC in corso...";

        try
        {
            IReadOnlyList<SnapshotChainEntry> chain = await _snapshotService.GetChainEntriesAsync();
            if (chain.Count == 0)
            {
                AgentLinkStatusText.Text = "Nessun report PC trovato: acquisisci prima un report dalla scheda Report.";
                return;
            }

            SnapshotChainEntry latestEntry = chain[^1];
            SystemSnapshot? latestSnapshot = await _snapshotService.LoadSnapshotByIdAsync(latestEntry.SnapshotId);
            if (latestSnapshot is null)
            {
                AgentLinkStatusText.Text = "Impossibile leggere il report più recente.";
                return;
            }

            UnifiedReportPublishResult publish;
            if (_syncService is not null)
            {
                publish = await new UnifiedReportPipelineService(_syncService, _agentLinkService)
                    .PublishSnapshotAsync(_snapshotService, latestEntry.SnapshotId, triggerSource: "ui_send_report");
            }
            else
            {
                AgentLinkOperationResult summary = await _agentLinkService.SendRedactedSnapshotSummaryAsync(
                    latestSnapshot, latestEntry,
                    severity: latestSnapshot.RecentErrors.Count > 0 ? "warning" : "info",
                    triggerSource: "ui_send_report");
                publish = new UnifiedReportPublishResult(false, false, false, false, true, summary.IsSuccess, 0, summary.Message);
            }

            var result = new AgentLinkOperationResult(
                !publish.HasPartialFailure && publish.MuseSummarySucceeded,
                AgentLinkErrorKind.None,
                publish.Message);
            string dashboardNote = string.Empty;

            if (result.IsSuccess)
            {
                ClearError();
                AgentLinkStatusText.Text = $"Riepilogo inviato correttamente a Muse (report #{latestEntry.Sequence}).{dashboardNote}";
            }
            else
            {
                SetError(result.Message);
            }
        }
        finally
        {
            SendAgentLinkReportButton.IsEnabled = true;
        }
    }

    private async void PollAgentLink_Click(object sender, RoutedEventArgs e)
    {
        if (_agentLinkService is null)
        {
            return;
        }

        PollAgentLinkButton.IsEnabled = false;
        AgentLinkStatusText.Text = "Controllo nuove indicazioni da Muse in corso...";

        try
        {
            AgentLinkPollResult result = await _agentLinkService.PollPendingGuidanceAsync(limit: 20, triggerSource: "ui_poll");
            UpdateRepliesUi(result);
        }
        finally
        {
            PollAgentLinkButton.IsEnabled = true;
        }
    }

    private async void ApplyAgentLinkReply_Click(object sender, RoutedEventArgs e)
    {
        if (_agentLinkService is null || _sendChatTurn is null ||
            sender is not Button { Tag: AgentLinkReply reply } button)
        {
            return;
        }

        button.IsEnabled = false;
        _autoAppliedReplyIds.Remove(reply.Id);
        AgentLinkStatusText.Text = $"Eseguo l'indicazione '{reply.Title}'...";

        try
        {
            AgentLinkGuidanceExecutionResult result = await _agentLinkService.ApplyGuidanceWithPolicyAsync(
                reply,
                _sendChatTurn,
                triggerSource: "ui_retry_guidance");

            if (result.ChatTurn is not null)
            {
                GuidanceTurnExecuted?.Invoke(this, result.ChatTurn);
            }

            if (result.AcknowledgedOnBackend || result.ErrorKind == AgentLinkErrorKind.Expired)
            {
                AgentLinkReplyViewItem? existing = _replies.FirstOrDefault(x => x.Reply.Id == reply.Id);
                if (existing is not null)
                {
                    _replies.Remove(existing);
                }
            }

            AgentLinkStatusText.Text = result.Message;
            StatusChanged?.Invoke(this, EventArgs.Empty);
        }
        finally
        {
            button.IsEnabled = true;
        }
    }

    private async void AckAgentLinkReply_Click(object sender, RoutedEventArgs e)
    {
        if (_agentLinkService is null || sender is not Button { Tag: AgentLinkReply reply } button)
        {
            return;
        }

        button.IsEnabled = false;
        try
        {
            AgentLinkOperationResult result = await _agentLinkService.AcknowledgeGuidanceAsync(
                reply.Id,
                outcome: "acknowledged",
                triggerSource: "ui_ack");

            if (result.IsSuccess)
            {
                AgentLinkReplyViewItem? existing = _replies.FirstOrDefault(x => x.Reply.Id == reply.Id);
                if (existing is not null)
                {
                    _replies.Remove(existing);
                }

                AgentLinkStatusText.Text = "Indicazione segnata come letta.";
            }
            else
            {
                AgentLinkStatusText.Text = result.Message;
            }
        }
        finally
        {
            button.IsEnabled = true;
        }
    }

    private void ApplyAutoPolling(AgentLinkSettings settings)
    {
        if (_agentLinkService is null)
        {
            return;
        }

        if (settings.Enabled && settings.AutoPollEnabled)
        {
            _agentLinkService.StartAutoPolling();
        }
        else
        {
            _agentLinkService.StopAutoPolling();
        }
    }

    private void OpenGuidedAgentLink_Click(object sender, RoutedEventArgs e) =>
        OpenGuidedSettingsRequested?.Invoke(this, "agentlink");

    private void SendErrorToChat_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(_lastError))
        {
            SendErrorToChatRequested?.Invoke(this, ("Muse / AgentLink", _lastError));
        }
    }

    private void SetError(string message)
    {
        _lastError = message;
        AgentLinkStatusText.Text = message;
        SendErrorToChatButton.Visibility = Visibility.Visible;
    }

    private void ClearError()
    {
        _lastError = null;
        SendErrorToChatButton.Visibility = Visibility.Collapsed;
    }

    private sealed record AgentLinkReplyViewItem(AgentLinkReply Reply, string HeaderText, string PreviewText)
    {
        public static AgentLinkReplyViewItem From(AgentLinkReply reply)
        {
            string header = $"{reply.Title} • valida fino al {reply.ExpiresUtc.ToLocalTime():dd/MM HH:mm}";
            string preview = reply.Instruction.Length > 180 ? reply.Instruction[..180] + "..." : reply.Instruction;
            return new AgentLinkReplyViewItem(reply, header, preview);
        }
    }

    private sealed record RemoteCommandViewItem(string HeaderText, string SummaryText)
    {
        public static RemoteCommandViewItem From(RemoteCommandExecutionEvent evt)
        {
            string header = $"{evt.ToolName} • {evt.Status} • {evt.TimestampUtc.ToLocalTime():HH:mm:ss}";
            return new RemoteCommandViewItem(header, evt.WhatsAppSummary);
        }
    }
}

