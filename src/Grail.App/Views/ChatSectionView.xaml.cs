using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Grail.Core.Agent;
using Grail.Core.Antigravity;
using Grail.Core.Brain;
using Grail.Core.Chat;
using Grail.Core.Config;
using Grail.Core.Gemini;
using Grail.Core.Snapshot;
using Grail.Core.Storage;
using Grail.Core.Sync;
using Grail.Core.Voice;

namespace Grail.App.Views;

public partial class ChatSectionView : UserControl
{
    private readonly ObservableCollection<ChatSessionViewItem> _sessions = [];
    private readonly ObservableCollection<ChatMessageViewItem> _messages = [];

    private GeminiApiKeyStore? _keyStore;
    private GroqApiKeyStore? _groqKeyStore;
    private BrainConfigStore? _brainConfigStore;
    private ChatService? _chatService;
    private VoiceSessionService? _voiceService;
    private SystemSnapshotService? _snapshotService;
    private EncryptedReportSyncService? _syncService;
    private AntigravityCliService? _antigravityCliService;
    private string _activeConversationId = string.Empty;
    private bool _suppressSessionSelection;
    private bool _suppressProviderSelection;

    public event EventHandler? StatusChanged;
    public event EventHandler? ConversationChanged;
    public event EventHandler<string>? OpenGuidedSettingsRequested;
    public event EventHandler? VoiceToggleRequested;
    public event EventHandler? VoiceMuteRequested;
    public event EventHandler? VoiceChatModeToggleRequested;
    public event EventHandler<string>? AssistantReplyReceived;

    public string ActiveConversationId => _activeConversationId;

    public ChatSectionView()
    {
        InitializeComponent();
        SessionsList.ItemsSource = _sessions;
        MessagesList.ItemsSource = _messages;
    }

    public void Initialize(
        GeminiApiKeyStore keyStore,
        GroqApiKeyStore groqKeyStore,
        ChatService chatService,
        VoiceSessionService voiceService,
        SystemSnapshotService snapshotService,
        EncryptedReportSyncService syncService,
        AntigravityCliService? antigravityCliService = null,
        BrainConfigStore? brainConfigStore = null)
    {
        if (_antigravityCliService is not null)
        {
            _antigravityCliService.ProgressChanged -= AntigravityCliService_ProgressChanged;
        }

        if (_chatService is not null)
        {
            _chatService.BrainSelectionChanged -= ChatService_BrainSelectionChanged;
            _chatService.AgentProgressChanged -= ChatService_AgentProgressChanged;
        }

        _keyStore = keyStore;
        _groqKeyStore = groqKeyStore;
        _brainConfigStore = brainConfigStore;
        _chatService = chatService;
        _voiceService = voiceService;
        _snapshotService = snapshotService;
        _syncService = syncService;
        _antigravityCliService = antigravityCliService;

        if (_antigravityCliService is not null)
        {
            _antigravityCliService.ProgressChanged += AntigravityCliService_ProgressChanged;
        }

        _chatService.BrainSelectionChanged += ChatService_BrainSelectionChanged;
        _chatService.AgentProgressChanged += ChatService_AgentProgressChanged;
        PlanModeCheckBox.IsChecked = _chatService.IsManualPlanMode;

        bool isKeyConfigured = RefreshKeyStatus();
        GeminiConfigExpander.IsExpanded = !isKeyConfigured;
        LoadActiveConversationAndSessions();
    }

    private void ChatService_BrainSelectionChanged(object? sender, BrainSettings settings) =>
        Dispatcher.BeginInvoke(() => SyncProviderCombo(settings.ActiveProviderMode));

    private void ChatService_AgentProgressChanged(object? sender, AgentRunSnapshot snapshot) =>
        Dispatcher.BeginInvoke(() =>
        {
            if (string.Equals(snapshot.ConversationId, _activeConversationId, StringComparison.Ordinal))
            {
                AgentTimeline.UpdateSnapshot(snapshot);
            }
        });

    private void PlanModeCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        if (_chatService is null) return;
        _chatService.IsManualPlanMode = PlanModeCheckBox.IsChecked == true;
        ChatStatusText.Text = _chatService.IsManualPlanMode
            ? "Modalità piano attiva: prima solo analisi e piano da approvare."
            : "Modalità piano manuale disattivata.";
    }

    private void AgentTimeline_CancelSubagentRequested(object? sender, string subagentId) =>
        _chatService?.CancelSubagent(subagentId);

    private void AgentTimeline_CancelRunRequested(object? sender, EventArgs e)
    {
        if (_chatService is not null && _chatService.CancelActiveRun())
        {
            ChatStatusText.Text = "Annullamento del lavoro in corso...";
        }
    }

    private async void AgentTimeline_ApprovePlanRequested(object? sender, string planId)
    {
        if (_chatService is null || string.IsNullOrWhiteSpace(_activeConversationId)) return;
        await ExecutePlanActionAsync(() => _chatService.ApprovePendingPlanAsync(_activeConversationId, planId), "Esecuzione del piano approvato...");
    }

    private async void AgentTimeline_ModifyPlanRequested(object? sender, (string PlanId, string Feedback) args)
    {
        if (_chatService is null || string.IsNullOrWhiteSpace(_activeConversationId)) return;
        await ExecutePlanActionAsync(() => _chatService.ModifyPendingPlanAsync(_activeConversationId, args.Feedback, args.PlanId), "Aggiornamento del piano in sola lettura...");
    }

    private void AgentTimeline_CancelPlanRequested(object? sender, string planId)
    {
        if (_chatService is null || string.IsNullOrWhiteSpace(_activeConversationId)) return;
        if (_chatService.CancelPendingPlan(_activeConversationId, planId))
        {
            ChatStatusText.Text = "Piano annullato. Nessuna modifica eseguita.";
        }
    }

    private async void AgentTimeline_UndoLastRequested(object? sender, string? runId)
    {
        if (_chatService is null) return;
        SetInputEnabled(false);
        ChatStatusText.Text = "Ripristino dell'ultima azione in corso...";
        try
        {
            AgentUndoResult result = await _chatService.UndoLatestAgentActionAsync(runId);
            ChatStatusText.Text = result.Message;
            StatusChanged?.Invoke(this, EventArgs.Empty);
        }
        finally
        {
            SetInputEnabled(true);
        }
    }

    private async Task ExecutePlanActionAsync(Func<Task<ChatTurnResult>> action, string busyCaption)
    {
        SetInputEnabled(false);
        ChatResponseSkeleton.Caption = busyCaption;
        ChatResponseSkeleton.Visibility = Visibility.Visible;
        ChatStatusText.Text = busyCaption;
        try
        {
            ChatTurnResult turn = await action();
            _messages.Add(ChatMessageViewItem.From(turn.UserMessage));
            if (turn.AssistantMessage is not null)
            {
                _messages.Add(ChatMessageViewItem.From(turn.AssistantMessage));
            }

            if (turn.AgentRun is not null)
            {
                AgentTimeline.UpdateSnapshot(turn.AgentRun);
            }

            RefreshSessionsList(_activeConversationId);
            ScrollToLatestMessage();
            ChatStatusText.Text = turn.ApiResult.Message;
            ConversationChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            ChatStatusText.Text = ex.Message;
        }
        finally
        {
            ChatResponseSkeleton.Visibility = Visibility.Collapsed;
            SetInputEnabled(true);
            RefreshKeyStatus();
            StatusChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private void SyncProviderCombo(AiProviderMode mode)
    {
        _suppressProviderSelection = true;
        try
        {
            string tag = mode.ToString();
            foreach (object? item in ProviderModeComboBox.Items)
            {
                if (item is ComboBoxItem cbi && string.Equals(cbi.Tag as string, tag, StringComparison.Ordinal))
                {
                    ProviderModeComboBox.SelectedItem = cbi;
                    break;
                }
            }
        }
        finally
        {
            _suppressProviderSelection = false;
        }
    }

    private void ProviderModeComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressProviderSelection || _chatService is null)
        {
            return;
        }

        if (ProviderModeComboBox.SelectedItem is ComboBoxItem cbi &&
            cbi.Tag is string tag &&
            Enum.TryParse<AiProviderMode>(tag, out AiProviderMode mode))
        {
            BrainSettings updated = _chatService.SetBrainSelection(mode, _chatService.GetBrainSettings().SelectedModelOverride);
            string label = mode == AiProviderMode.Auto ? "Auto (Gemini → Groq → OpenRouter)" : mode.ToString();
            ChatStatusText.Text = $"Provider attivo aggiornato al volo: {label}.";
            RefreshKeyStatus();
            StatusChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public bool RefreshKeyStatus()
    {
        if (_keyStore is null)
        {
            return false;
        }

        BrainSettings brain = _chatService?.GetBrainSettings() ?? BrainSettings.Default;
        SyncProviderCombo(brain.ActiveProviderMode);

        FeatureStatusReport overall = GuidedSetupHelper.EvaluateGrailChatStatus(_keyStore, _groqKeyStore, _brainConfigStore);
        string overrideHint = string.IsNullOrWhiteSpace(brain.SelectedModelOverride)
            ? string.Empty
            : $" • Modello forzato: {brain.SelectedModelOverride}";
        ModelText.Text = $"{overall.DetailedReason}{overrideHint}";

        try
        {
            ApiKeyResolution resolution = _keyStore.ResolveApiKey();
            string geminiSource = resolution.Source switch
            {
                ApiKeySource.EnvironmentVariable => "Gemini: variabili Windows",
                ApiKeySource.Dpapi => "Gemini: salvata su questo PC",
                _ => "Gemini: non configurata"
            };
            KeySourceText.Text = $"{overall.ShortStatusLabel} • {geminiSource}";
            return overall.State == FeatureHealthState.Active;
        }
        catch (InvalidOperationException ex)
        {
            KeySourceText.Text = "Chiave Gemini non leggibile: reinseriscila e salvala di nuovo";
            ConfigStatusText.Text = ex.Message;
            return overall.State == FeatureHealthState.Active;
        }
    }

    public void SetChatStatus(string message)
    {
        ChatStatusText.Text = message;
    }

    public void SetInputEnabled(bool enabled)
    {
        bool allow = enabled && (_chatService is null || !_chatService.KillSwitch.IsEngaged);
        SendButton.IsEnabled = allow;
        NewChatButton.IsEnabled = allow;
        MessageInputBox.IsEnabled = allow;
        TestConnectionButton.IsEnabled = allow;
        VoiceToggleButton.IsEnabled = _chatService is null || !_chatService.KillSwitch.IsEngaged;
        ChatMicButton.IsEnabled = VoiceToggleButton.IsEnabled;
        ChatMuteButton.IsEnabled = VoiceToggleButton.IsEnabled;
    }

    public void UpdateVoiceReadyVisuals(VoiceReadySnapshot snapshot)
    {
        bool killBlocked = snapshot.State == VoiceReadyState.BlockedByKillSwitch;
        VoiceToggleButton.IsEnabled = !killBlocked;
        ChatMicButton.IsEnabled = !killBlocked;
        ChatMuteButton.IsEnabled = !killBlocked;

        MicIndicatorText.Text = snapshot.BadgeText;
        switch (snapshot.State)
        {
            case VoiceReadyState.CommandListening:
                MicIndicatorBorder.Background = UiStatusPalette.RedBg;
                MicIndicatorBorder.BorderBrush = UiStatusPalette.RedBorder;
                MicIndicatorDot.Fill = UiStatusPalette.RedDot;
                MicIndicatorText.Foreground = UiStatusPalette.RedText;
                VoiceToggleButton.Content = "Ferma voce";
                VoiceToggleButton.Icon = new Wpf.Ui.Controls.SymbolIcon(Wpf.Ui.Controls.SymbolRegular.Mic20);
                ChatMicButton.Appearance = Wpf.Ui.Controls.ControlAppearance.Danger;
                ChatMicButton.Icon = new Wpf.Ui.Controls.SymbolIcon(Wpf.Ui.Controls.SymbolRegular.Stop20);
                ChatMicButton.ToolTip = "In ascolto — clicca per fermare (Ctrl+Alt+V)";
                break;
            case VoiceReadyState.Speaking:
                MicIndicatorBorder.Background = UiStatusPalette.GreenBg;
                MicIndicatorBorder.BorderBrush = UiStatusPalette.GreenBorder;
                MicIndicatorDot.Fill = UiStatusPalette.GreenDot;
                MicIndicatorText.Foreground = UiStatusPalette.GreenText;
                VoiceToggleButton.Content = "Ferma voce";
                VoiceToggleButton.Icon = new Wpf.Ui.Controls.SymbolIcon(Wpf.Ui.Controls.SymbolRegular.Speaker220);
                ChatMicButton.Appearance = Wpf.Ui.Controls.ControlAppearance.Success;
                ChatMicButton.Icon = new Wpf.Ui.Controls.SymbolIcon(Wpf.Ui.Controls.SymbolRegular.Speaker220);
                ChatMicButton.ToolTip = "Sta parlando — clicca per fermare (Ctrl+Alt+V)";
                break;
            case VoiceReadyState.WakeListening:
            case VoiceReadyState.Processing:
                MicIndicatorBorder.Background = UiStatusPalette.AmberBg;
                MicIndicatorBorder.BorderBrush = UiStatusPalette.AmberBorder;
                MicIndicatorDot.Fill = UiStatusPalette.AmberDot;
                MicIndicatorText.Foreground = UiStatusPalette.AmberText;
                VoiceToggleButton.Content = snapshot.State == VoiceReadyState.Processing ? "Ferma voce" : "Parla ora";
                VoiceToggleButton.Icon = new Wpf.Ui.Controls.SymbolIcon(Wpf.Ui.Controls.SymbolRegular.Mic20);
                ChatMicButton.Appearance = Wpf.Ui.Controls.ControlAppearance.Caution;
                ChatMicButton.Icon = new Wpf.Ui.Controls.SymbolIcon(Wpf.Ui.Controls.SymbolRegular.Mic20);
                ChatMicButton.ToolTip = $"{snapshot.StatusMessage} (Ctrl+Alt+V)";
                break;
            case VoiceReadyState.Muted:
                MicIndicatorBorder.Background = UiStatusPalette.GrayBg;
                MicIndicatorBorder.BorderBrush = UiStatusPalette.GrayBorder;
                MicIndicatorDot.Fill = UiStatusPalette.GrayDot;
                MicIndicatorText.Foreground = UiStatusPalette.GrayText;
                VoiceToggleButton.Content = "Avvia voce";
                VoiceToggleButton.Icon = new Wpf.Ui.Controls.SymbolIcon(Wpf.Ui.Controls.SymbolRegular.MicOff20);
                ChatMicButton.Appearance = Wpf.Ui.Controls.ControlAppearance.Secondary;
                ChatMicButton.Icon = new Wpf.Ui.Controls.SymbolIcon(Wpf.Ui.Controls.SymbolRegular.MicOff20);
                ChatMicButton.ToolTip = "Microfono in muto — clicca per riattivare (Ctrl+Alt+V)";
                break;
            default:
                MicIndicatorBorder.Background = UiStatusPalette.GrayBg;
                MicIndicatorBorder.BorderBrush = UiStatusPalette.GrayBorder;
                MicIndicatorDot.Fill = UiStatusPalette.GrayDot;
                MicIndicatorText.Foreground = UiStatusPalette.GrayText;
                VoiceToggleButton.Content = "Avvia voce";
                VoiceToggleButton.Icon = new Wpf.Ui.Controls.SymbolIcon(Wpf.Ui.Controls.SymbolRegular.Mic20);
                ChatMicButton.Appearance = Wpf.Ui.Controls.ControlAppearance.Secondary;
                ChatMicButton.Icon = new Wpf.Ui.Controls.SymbolIcon(Wpf.Ui.Controls.SymbolRegular.Mic20);
                ChatMicButton.ToolTip = "Avvia voicechat locale (Ctrl+Alt+V)";
                break;
        }

        ChatMuteButton.Visibility = snapshot.IsMicrophoneHardwareActive || snapshot.IsMuted
            ? Visibility.Visible
            : Visibility.Collapsed;
        ChatMuteButton.Icon = new Wpf.Ui.Controls.SymbolIcon(
            snapshot.IsMuted ? Wpf.Ui.Controls.SymbolRegular.Mic20 : Wpf.Ui.Controls.SymbolRegular.MicOff20);
        ChatMuteButton.ToolTip = snapshot.IsMuted ? "Riattiva microfono" : "Muta microfono";

        VoiceChatModeButton.Content = snapshot.IsVoiceChatModeEnabled ? "Voce + testo" : "Solo testo";
        VoiceChatModeButton.Icon = new Wpf.Ui.Controls.SymbolIcon(
            snapshot.IsVoiceChatModeEnabled ? Wpf.Ui.Controls.SymbolRegular.Speaker220 : Wpf.Ui.Controls.SymbolRegular.SpeakerMute20);

        if (snapshot.State is VoiceReadyState.Off or VoiceReadyState.WakeListening)
        {
            VoiceTranscriptBanner.Visibility = Visibility.Collapsed;
        }
    }

    public void ShowVoiceTranscriptPreview(string transcript)
    {
        if (string.IsNullOrWhiteSpace(transcript))
        {
            VoiceTranscriptBanner.Visibility = Visibility.Collapsed;
            return;
        }

        VoiceTranscriptText.Text = $"Hai detto: \"{transcript}\"";
        VoiceTranscriptBanner.Visibility = Visibility.Visible;
    }

    public async Task<string?> SendVoiceCommandAsync(string transcript, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(transcript) || _chatService is null)
        {
            return null;
        }

        ShowVoiceTranscriptPreview(transcript);
        ChatTurnResult? turn = await SendTextMessageCoreAsync(transcript, emitReplyEvent: false, triggerSource: "voice", cancellationToken);
        return turn?.AssistantMessage?.Content;
    }

    public void UpdateVoiceVisuals(VoiceStateSnapshot snapshot)
    {
        if (snapshot.IsMicrophoneActive)
        {
            MicIndicatorBorder.Background = UiStatusPalette.RedBg;
            MicIndicatorBorder.BorderBrush = UiStatusPalette.RedBorder;
            MicIndicatorDot.Fill = UiStatusPalette.RedDot;
            MicIndicatorText.Text = "MICROFONO ATTIVO";
            MicIndicatorText.Foreground = UiStatusPalette.RedText;
            VoiceToggleButton.Content = "Ferma voce";
        }
        else if (snapshot.State == VoiceSessionState.Connecting)
        {
            MicIndicatorBorder.Background = UiStatusPalette.AmberBg;
            MicIndicatorBorder.BorderBrush = UiStatusPalette.AmberBorder;
            MicIndicatorDot.Fill = UiStatusPalette.AmberDot;
            MicIndicatorText.Text = "Connessione voce...";
            MicIndicatorText.Foreground = UiStatusPalette.AmberText;
            VoiceToggleButton.Content = "Annulla voce";
        }
        else
        {
            MicIndicatorBorder.Background = UiStatusPalette.GrayBg;
            MicIndicatorBorder.BorderBrush = UiStatusPalette.GrayBorder;
            MicIndicatorDot.Fill = UiStatusPalette.GrayDot;
            MicIndicatorText.Text = "Microfono spento";
            MicIndicatorText.Foreground = UiStatusPalette.GrayText;
            VoiceToggleButton.Content = "Avvia voce";
        }

        if (!string.IsNullOrWhiteSpace(snapshot.StatusMessage))
        {
            ChatStatusText.Text = snapshot.StatusMessage;
        }
    }

    public void AppendExternalTurn(ChatTurnResult turn)
    {
        _messages.Add(ChatMessageViewItem.From(turn.UserMessage));
        if (turn.AssistantMessage is not null)
        {
            _messages.Add(ChatMessageViewItem.From(turn.AssistantMessage));
        }

        RefreshSessionsList(_activeConversationId);
        ScrollToLatestMessage();
    }

    public async Task AskErrorExplanationAsync(string prompt)
    {
        if (string.IsNullOrWhiteSpace(prompt))
        {
            return;
        }

        MessageInputBox.Text = prompt;
        if (_chatService is null || _chatService.KillSwitch.IsEngaged || !SendButton.IsEnabled)
        {
            ChatStatusText.Text = "Errore preparato nella casella di testo: premi Invia quando sei pronto.";
            MessageInputBox.Focus();
            return;
        }

        await SendTextMessageAsync(prompt);
    }

    private void OpenGuidedGeminiSetup_Click(object sender, RoutedEventArgs e) =>
        OpenGuidedSettingsRequested?.Invoke(this, "gemini");

    private void LoadActiveConversationAndSessions()
    {
        if (_chatService is null)
        {
            return;
        }

        ChatConversation active = _chatService.EnsureActiveConversation();
        _activeConversationId = active.Id;
        RefreshSessionsList(_activeConversationId);
        ReloadMessages();
    }

    private void RefreshSessionsList(string? selectConversationId = null)
    {
        if (_chatService is null)
        {
            return;
        }

        _suppressSessionSelection = true;
        try
        {
            _sessions.Clear();
            foreach (ChatConversation conv in _chatService.GetConversations(50))
            {
                _sessions.Add(ChatSessionViewItem.From(conv));
            }

            string targetId = selectConversationId ?? _activeConversationId;
            ChatSessionViewItem? selected = _sessions.FirstOrDefault(s => s.Id == targetId);
            if (selected is not null)
            {
                SessionsList.SelectedItem = selected;
            }
        }
        finally
        {
            _suppressSessionSelection = false;
        }
    }

    private void ReloadMessages()
    {
        if (_chatService is null || string.IsNullOrWhiteSpace(_activeConversationId))
        {
            return;
        }

        _messages.Clear();
        foreach (ChatMessage msg in _chatService.GetMessages(_activeConversationId))
        {
            _messages.Add(ChatMessageViewItem.From(msg));
        }

        ScrollToLatestMessage();
    }

    private void ScrollToLatestMessage()
    {
        if (_messages.Count > 0)
        {
            MessagesList.ScrollIntoView(_messages[^1]);
        }
    }

    private void SessionsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressSessionSelection || SessionsList.SelectedItem is not ChatSessionViewItem selected)
        {
            return;
        }

        if (string.Equals(_activeConversationId, selected.Id, StringComparison.Ordinal))
        {
            return;
        }

        _activeConversationId = selected.Id;
        ReloadMessages();
        AgentTimeline.Hide();
        ChatStatusText.Text = $"Sessione aperta: {selected.Title}";
        ConversationChanged?.Invoke(this, EventArgs.Empty);
    }

    private void NewChat_Click(object sender, RoutedEventArgs e)
    {
        if (_chatService is null)
        {
            return;
        }

        ChatConversation conversation = _chatService.StartNewConversation();
        _activeConversationId = conversation.Id;
        _messages.Clear();
        AgentTimeline.Hide();
        RefreshSessionsList(_activeConversationId);
        ChatStatusText.Text = "Nuova conversazione avviata.";
        ConversationChanged?.Invoke(this, EventArgs.Empty);
        MessageInputBox.Focus();
    }

    private void SaveKey_Click(object sender, RoutedEventArgs e)
    {
        if (_keyStore is null)
        {
            return;
        }

        string rawKey = ApiKeyPasswordBox.Password;
        ApiKeyPasswordBox.Clear();

        if (string.IsNullOrWhiteSpace(rawKey))
        {
            ConfigStatusText.Text = "Inserisci prima una chiave API valida.";
            return;
        }

        _keyStore.SaveToDpapi(rawKey);
        RefreshKeyStatus();
        ConfigStatusText.Text = "Chiave salvata in modo sicuro sul tuo account Windows.";
        StatusChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ClearKey_Click(object sender, RoutedEventArgs e)
    {
        if (_keyStore is null)
        {
            return;
        }

        _keyStore.ClearDpapi();
        RefreshKeyStatus();
        ConfigStatusText.Text = "Chiave rimossa da questo PC.";
        StatusChanged?.Invoke(this, EventArgs.Empty);
    }

    private async void TestConnection_Click(object sender, RoutedEventArgs e)
    {
        if (_chatService is null)
        {
            return;
        }

        TestConnectionButton.IsEnabled = false;
        ConfigStatusText.Text = "Verifica della connessione a Gemini in corso...";

        try
        {
            GeminiConnectionResult result = await _chatService.TestConnectionAsync();
            ConfigStatusText.Text = string.IsNullOrWhiteSpace(result.ReplyPreview)
                ? result.Message
                : $"{result.Message} Risposta: {result.ReplyPreview}";
        }
        finally
        {
            TestConnectionButton.IsEnabled = !_chatService.KillSwitch.IsEngaged;
            RefreshKeyStatus();
            StatusChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private async void VoiceToggle_Click(object sender, RoutedEventArgs e)
    {
        if (VoiceToggleRequested is not null)
        {
            VoiceToggleRequested.Invoke(this, EventArgs.Empty);
            return;
        }

        if (_voiceService is null || _chatService is null)
        {
            return;
        }

        VoiceToggleButton.IsEnabled = false;
        try
        {
            if (_voiceService.State is VoiceSessionState.Connecting or VoiceSessionState.Listening)
            {
                await _voiceService.StopSessionAsync("UserStopped");
            }
            else
            {
                VoiceSessionStartResult result = await _voiceService.StartSessionAsync();
                ChatStatusText.Text = result.Message;
            }
        }
        finally
        {
            VoiceToggleButton.IsEnabled = !_chatService.KillSwitch.IsEngaged;
        }
    }

    private void VoiceMute_Click(object sender, RoutedEventArgs e) =>
        VoiceMuteRequested?.Invoke(this, EventArgs.Empty);

    private void VoiceChatModeToggle_Click(object sender, RoutedEventArgs e) =>
        VoiceChatModeToggleRequested?.Invoke(this, EventArgs.Empty);

    private async void Snapshot_Click(object sender, RoutedEventArgs e)
    {
        if (_snapshotService is null || _syncService is null)
        {
            return;
        }

        SnapshotButton.IsEnabled = false;
        ChatStatusText.Text = "Creazione del report dello stato del PC in corso...";

        try
        {
            SnapshotGenerationResult result = await _snapshotService.CaptureAndSaveAsync(triggerSource: "manual_ui");
            if (result.IsSuccess)
            {
                ChatStatusText.Text =
                    $"Report PC creato ({result.FileName}): {result.DriversCount} driver, {result.AppsCount} app, " +
                    $"{result.ServicesCount} servizi, {result.DisksCount} dischi, {result.RecentErrorsCount} errori recenti.";

                if (_syncService.GetSettings().Enabled)
                {
                    SyncUploadOperationResult syncResult = await _syncService.EnqueueAndSyncSnapshotAsync(
                        _snapshotService,
                        snapshotId: result.SnapshotId,
                        triggerSource: "snapshot_ui");
                    ChatStatusText.Text += syncResult.IsSuccess
                        ? $" Salvataggio su GitHub riuscito ({syncResult.UploadedCount} inviati)."
                        : $" Salvataggio su GitHub in attesa ({syncResult.PendingCount} in coda).";
                }

                StatusChanged?.Invoke(this, EventArgs.Empty);
            }
            else
            {
                ChatStatusText.Text = result.ErrorMessage ?? "Errore durante la creazione del report PC.";
            }
        }
        finally
        {
            SnapshotButton.IsEnabled = true;
        }
    }

    private async void SnapshotDiff_Click(object sender, RoutedEventArgs e)
    {
        if (_snapshotService is null)
        {
            return;
        }

        SnapshotDiffButton.IsEnabled = false;
        ChatStatusText.Text = "Controllo integrità e confronto tra gli ultimi report in corso...";

        try
        {
            SnapshotChainVerificationResult chain = await _snapshotService.VerifyChainAsync(triggerSource: "manual_ui");
            string chainStatus = chain.IsValid
                ? $"Report integri ({chain.VerifiedEntries}/{chain.TotalEntries})"
                : $"Attenzione: rilevate {chain.Issues.Count} anomalie su {chain.TotalEntries} report";

            if (chain.TotalEntries < 2)
            {
                ChatStatusText.Text = $"{chainStatus}. Crea almeno 2 report PC per confrontare le modifiche.";
                return;
            }

            SnapshotDiffOperationResult diffResult = await _snapshotService.CompareLatestAsync(triggerSource: "manual_ui");
            if (diffResult.IsSuccess && diffResult.Diff is not null)
            {
                string summary = string.Join(" | ", diffResult.Diff.Highlights.Take(4));
                ChatStatusText.Text = $"{chainStatus} • Modifiche ({diffResult.Diff.TotalChangesCount}): {summary}";
            }
            else
            {
                ChatStatusText.Text = $"{chainStatus} • Confronto non disponibile: {diffResult.ErrorMessage}";
            }
        }
        finally
        {
            SnapshotDiffButton.IsEnabled = true;
        }
    }

    private void MessageInputBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Shift) == 0)
        {
            e.Handled = true;
            if (SendButton.IsEnabled)
            {
                SendMessage_Click(sender, e);
            }
        }
    }

    private async void SendMessage_Click(object sender, RoutedEventArgs e)
    {
        string text = MessageInputBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        await SendTextMessageAsync(text);
    }

    private Task SendTextMessageAsync(string text) =>
        SendTextMessageCoreAsync(text, emitReplyEvent: true, triggerSource: "chat", CancellationToken.None);

    private async Task<ChatTurnResult?> SendTextMessageCoreAsync(string text, bool emitReplyEvent, string triggerSource, CancellationToken cancellationToken)
    {
        if (_chatService is null)
        {
            return null;
        }

        SetInputEnabled(false);
        MessageInputBox.Clear();
        ChatResponseSkeleton.Caption = "Grail sta preparando la risposta...";
        ChatResponseSkeleton.Visibility = Visibility.Visible;
        ChatStatusText.Text = "Richiesta inviata a Grail Chat...";

        try
        {
            ChatTurnResult turn = await _chatService.SendMessageAsync(
                _activeConversationId,
                text,
                new ChatSendOptions(TriggerSource: triggerSource),
                cancellationToken);
            _messages.Add(ChatMessageViewItem.From(turn.UserMessage));
            if (turn.AssistantMessage is not null)
            {
                _messages.Add(ChatMessageViewItem.From(turn.AssistantMessage));
            }

            if (turn.AgentRun is not null)
            {
                AgentTimeline.UpdateSnapshot(turn.AgentRun);
            }

            RefreshSessionsList(_activeConversationId);
            ScrollToLatestMessage();
            ChatStatusText.Text = string.IsNullOrWhiteSpace(turn.MemoryNotice)
                ? turn.ApiResult.Message
                : $"{turn.ApiResult.Message} • {turn.MemoryNotice}";
            ConversationChanged?.Invoke(this, EventArgs.Empty);
            if (emitReplyEvent && turn.AssistantMessage is not null && !string.IsNullOrWhiteSpace(turn.AssistantMessage.Content))
            {
                AssistantReplyReceived?.Invoke(this, turn.AssistantMessage.Content);
            }

            return turn;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            ChatStatusText.Text = ex.Message;
            return null;
        }
        finally
        {
            AgyProgressBanner.Visibility = Visibility.Collapsed;
            AgyProgressOutputBox.Clear();
            AgyProgressOutputBox.Visibility = Visibility.Collapsed;
            ChatResponseSkeleton.Visibility = Visibility.Collapsed;
            SetInputEnabled(true);
            RefreshKeyStatus();
            StatusChanged?.Invoke(this, EventArgs.Empty);
            if (MessageInputBox.IsEnabled)
            {
                MessageInputBox.Focus();
            }
        }
    }

    private void AntigravityCliService_ProgressChanged(object? sender, AntigravityProgressUpdate update)
    {
        Dispatcher.BeginInvoke(() => ApplyAgyProgress(update));
    }

    private void ApplyAgyProgress(AntigravityProgressUpdate update)
    {
        // Only reflect progress in chat while a chat turn is waiting for a reply.
        if (ChatResponseSkeleton.Visibility != Visibility.Visible && AgyProgressBanner.Visibility != Visibility.Visible)
        {
            return;
        }

        if (update.IsRunning)
        {
            if (string.Equals(update.Phase, "starting", StringComparison.Ordinal))
            {
                AgyProgressOutputBox.Clear();
                AgyProgressOutputBox.Visibility = Visibility.Collapsed;
                CancelAgyButton.IsEnabled = true;
                CancelAgyButton.Content = "Annulla AGY";
            }

            AgyProgressStatusText.Text = update.Message;
            AgyProgressBanner.Visibility = Visibility.Visible;
            ChatResponseSkeleton.Caption = update.Message;
            ChatStatusText.Text = update.Message;

            if (!string.IsNullOrEmpty(update.OutputChunk))
            {
                AgyProgressOutputBox.AppendText(update.OutputChunk);
                if (AgyProgressOutputBox.Text.Length > 4000)
                {
                    AgyProgressOutputBox.Text = AgyProgressOutputBox.Text[^4000..];
                }

                AgyProgressOutputBox.Visibility = Visibility.Visible;
                AgyProgressOutputBox.ScrollToEnd();
            }

            return;
        }

        if (string.Equals(update.Phase, "awaiting_confirmation", StringComparison.Ordinal))
        {
            ChatResponseSkeleton.Caption = update.Message;
            ChatStatusText.Text = update.Message;
            return;
        }

        AgyProgressBanner.Visibility = Visibility.Collapsed;
        CancelAgyButton.IsEnabled = false;
        ChatStatusText.Text = update.Message;
        if (ChatResponseSkeleton.Visibility == Visibility.Visible)
        {
            ChatResponseSkeleton.Caption = "Grail sta preparando la risposta finale...";
        }
    }

    private void CancelAgy_Click(object sender, RoutedEventArgs e)
    {
        if (_antigravityCliService is null)
        {
            return;
        }

        CancelAgyButton.IsEnabled = false;
        CancelAgyButton.Content = "Annullamento...";
        AgyProgressStatusText.Text = "Annullamento di AGY in corso...";
        ChatStatusText.Text = "Annullamento di AGY in corso...";
        _antigravityCliService.CancelActiveRun();
    }

    private sealed record ChatSessionViewItem(string Id, string Title, string UpdatedLabel)
    {
        public static ChatSessionViewItem From(ChatConversation conversation) => new(
            Id: conversation.Id,
            Title: string.IsNullOrWhiteSpace(conversation.Title) ? "Nuova chat" : conversation.Title,
            UpdatedLabel: conversation.UpdatedUtc.ToLocalTime().ToString("dd/MM/yyyy HH:mm"));
    }

    internal sealed record ChatMessageViewItem(
        string RoleLabel,
        string TimestampText,
        string Content,
        string ModelBadgeText,
        Visibility ModelBadgeVisibility,
        string FallbackReasonText,
        Visibility FallbackReasonVisibility,
        bool RenderMarkdown)
    {
        public static ChatMessageViewItem From(ChatMessage message)
        {
            bool isUser = string.Equals(message.Role, "user", StringComparison.OrdinalIgnoreCase);
            string badge = isUser ? string.Empty : FormatModelBadge(message.Model);
            string fallback = isUser || string.IsNullOrWhiteSpace(message.FallbackReason)
                ? string.Empty
                : $"({message.FallbackReason.Trim()})";
            return new ChatMessageViewItem(
                RoleLabel: isUser ? "Tu" : "Grail",
                TimestampText: message.CreatedUtc.ToLocalTime().ToString("HH:mm:ss"),
                Content: message.Content,
                ModelBadgeText: badge,
                ModelBadgeVisibility: string.IsNullOrWhiteSpace(badge) ? Visibility.Collapsed : Visibility.Visible,
                FallbackReasonText: fallback,
                FallbackReasonVisibility: string.IsNullOrWhiteSpace(fallback) ? Visibility.Collapsed : Visibility.Visible,
                RenderMarkdown: !isUser);
        }

        private static string FormatModelBadge(string? model)
        {
            if (string.IsNullOrWhiteSpace(model))
            {
                return "Grail AI";
            }

            string trimmed = model.Trim();
            if (trimmed.Contains(" · ", StringComparison.Ordinal) ||
                trimmed.StartsWith("Groq", StringComparison.OrdinalIgnoreCase))
            {
                return trimmed;
            }

            return $"Gemini · {trimmed}";
        }
    }
}

