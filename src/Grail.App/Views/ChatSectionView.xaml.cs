using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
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
    private readonly ObservableCollection<SlashCommandItem> _slashSuggestions = [];

    private GeminiApiKeyStore? _keyStore;
    private GroqApiKeyStore? _groqKeyStore;
    private BrainConfigStore? _brainConfigStore;
    private ChatService? _chatService;
    private VoiceSessionService? _voiceService;
    private bool _sessionsUserCollapsed;
    private bool _sessionsAutoCollapsed;
    private AntigravityCliService? _antigravityCliService;
    private string _activeConversationId = string.Empty;
    private bool _suppressSessionSelection;
    private bool _suppressProviderSelection;

    public event EventHandler? StatusChanged;
    public event EventHandler? ConversationChanged;
    public event EventHandler<string>? OpenGuidedSettingsRequested;
    public event EventHandler<string>? OpenSectionRequested;
    public event EventHandler? CaptureReportRequested;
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
        SlashCommandList.ItemsSource = _slashSuggestions;
    }

    public void Initialize(
        GeminiApiKeyStore keyStore,
        GroqApiKeyStore groqKeyStore,
        ChatService chatService,
        VoiceSessionService voiceService,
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
            if (string.Equals(snapshot.ConversationId, _activeConversationId, StringComparison.Ordinal) &&
                !(_chatService?.IsAgentRunDismissed(snapshot.RunId) == true &&
                  snapshot.Status is not AgentRunStatus.Running and not AgentRunStatus.AwaitingPlanApproval))
            {
                AgentTimeline.UpdateSnapshot(snapshot);
            }
        });

    private void AgentTimeline_RunDismissed(object? sender, string runId) =>
        _chatService?.DismissAgentRun(runId);

    private void PlanModeCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        if (_chatService is null) return;
        _chatService.IsManualPlanMode = PlanModeCheckBox.IsChecked == true;
        ChatStatusText.Text = _chatService.IsManualPlanMode
            ? "Plan mode attivo: prima solo analisi e piano da approvare."
            : "Plan mode manuale disattivato.";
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
        bool voiceAllowed = _chatService is null || !_chatService.KillSwitch.IsEngaged;
        ChatMicButton.IsEnabled = voiceAllowed;
        ChatMuteButton.IsEnabled = voiceAllowed;
    }

    public void UpdateVoiceReadyVisuals(VoiceReadySnapshot snapshot)
    {
        bool killBlocked = snapshot.State == VoiceReadyState.BlockedByKillSwitch;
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
                ChatMicButton.Appearance = Wpf.Ui.Controls.ControlAppearance.Danger;
                ChatMicButton.Icon = new Wpf.Ui.Controls.SymbolIcon(Wpf.Ui.Controls.SymbolRegular.Stop20);
                ChatMicButton.ToolTip = "In ascolto — clicca per fermare (Ctrl+Alt+V)";
                break;
            case VoiceReadyState.Speaking:
                MicIndicatorBorder.Background = UiStatusPalette.GreenBg;
                MicIndicatorBorder.BorderBrush = UiStatusPalette.GreenBorder;
                MicIndicatorDot.Fill = UiStatusPalette.GreenDot;
                MicIndicatorText.Foreground = UiStatusPalette.GreenText;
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
                ChatMicButton.Appearance = Wpf.Ui.Controls.ControlAppearance.Caution;
                ChatMicButton.Icon = new Wpf.Ui.Controls.SymbolIcon(Wpf.Ui.Controls.SymbolRegular.Mic20);
                ChatMicButton.ToolTip = $"{snapshot.StatusMessage} (Ctrl+Alt+V)";
                break;
            case VoiceReadyState.Muted:
                MicIndicatorBorder.Background = UiStatusPalette.GrayBg;
                MicIndicatorBorder.BorderBrush = UiStatusPalette.GrayBorder;
                MicIndicatorDot.Fill = UiStatusPalette.GrayDot;
                MicIndicatorText.Foreground = UiStatusPalette.GrayText;
                ChatMicButton.Appearance = Wpf.Ui.Controls.ControlAppearance.Secondary;
                ChatMicButton.Icon = new Wpf.Ui.Controls.SymbolIcon(Wpf.Ui.Controls.SymbolRegular.MicOff20);
                ChatMicButton.ToolTip = "Microfono in muto — clicca per riattivare (Ctrl+Alt+V)";
                break;
            default:
                MicIndicatorBorder.Background = UiStatusPalette.GrayBg;
                MicIndicatorBorder.BorderBrush = UiStatusPalette.GrayBorder;
                MicIndicatorDot.Fill = UiStatusPalette.GrayDot;
                MicIndicatorText.Foreground = UiStatusPalette.GrayText;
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
            ChatMicButton.ToolTip = "Ferma voce (Ctrl+Alt+V)";
        }
        else if (snapshot.State == VoiceSessionState.Connecting)
        {
            MicIndicatorBorder.Background = UiStatusPalette.AmberBg;
            MicIndicatorBorder.BorderBrush = UiStatusPalette.AmberBorder;
            MicIndicatorDot.Fill = UiStatusPalette.AmberDot;
            MicIndicatorText.Text = "Connessione voce...";
            MicIndicatorText.Foreground = UiStatusPalette.AmberText;
            ChatMicButton.ToolTip = "Annulla voce (Ctrl+Alt+V)";
        }
        else
        {
            MicIndicatorBorder.Background = UiStatusPalette.GrayBg;
            MicIndicatorBorder.BorderBrush = UiStatusPalette.GrayBorder;
            MicIndicatorDot.Fill = UiStatusPalette.GrayDot;
            MicIndicatorText.Text = "Microfono spento";
            MicIndicatorText.Foreground = UiStatusPalette.GrayText;
            ChatMicButton.ToolTip = "Avvia voce (Ctrl+Alt+V)";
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

    public void SelectConversation(string conversationId)
    {
        if (_chatService is null || string.IsNullOrWhiteSpace(conversationId))
        {
            return;
        }

        if (string.Equals(_activeConversationId, conversationId, StringComparison.Ordinal))
        {
            RefreshSessionsList(_activeConversationId);
            return;
        }

        ChatConversation? conv = _chatService.GetConversation(conversationId);
        if (conv is null)
        {
            return;
        }

        _activeConversationId = conv.Id;
        RefreshSessionsList(_activeConversationId);
        ReloadMessages();
        AgentTimeline.Hide();
        ChatStatusText.Text = $"Sessione aperta: {conv.Title}";
        ConversationChanged?.Invoke(this, EventArgs.Empty);
    }

    public void CreateNewConversation() => NewChat_Click(this, new RoutedEventArgs());

    private void RenameSession_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is FrameworkElement { Tag: string id })
        {
            BeginInlineRename(id);
        }
    }

    private void SessionTitle_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2 && sender is FrameworkElement { Tag: string id })
        {
            e.Handled = true;
            BeginInlineRename(id);
        }
    }

    private void BeginInlineRename(string conversationId)
    {
        foreach (ChatSessionViewItem item in _sessions)
        {
            item.IsEditing = string.Equals(item.Id, conversationId, StringComparison.Ordinal);
            if (item.IsEditing)
            {
                item.EditTitle = item.Title;
            }
        }
    }

    private void SessionRenameBox_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is TextBox tb && tb.IsVisible)
        {
            Dispatcher.BeginInvoke(() =>
            {
                tb.Focus();
                tb.SelectAll();
            }, System.Windows.Threading.DispatcherPriority.Input);
        }
    }

    private void SessionRenameBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not TextBox tb || tb.Tag is not string id)
        {
            return;
        }

        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            CommitInlineRename(id, tb.Text);
        }
        else if (e.Key == Key.Escape)
        {
            e.Handled = true;
            CancelInlineRename(id);
        }
    }

    private void SessionRenameBox_LostFocus(object sender, RoutedEventArgs e)
    {
        if (sender is TextBox tb && tb.Tag is string id)
        {
            CommitInlineRename(id, tb.Text);
        }
    }

    private void CommitInlineRename(string conversationId, string candidateTitle)
    {
        ChatSessionViewItem? item = _sessions.FirstOrDefault(s => s.Id == conversationId);
        if (item is null || !item.IsEditing)
        {
            return;
        }

        item.IsEditing = false;
        string clean = candidateTitle.Trim();
        if (string.IsNullOrWhiteSpace(clean) || string.Equals(clean, item.Title, StringComparison.Ordinal))
        {
            return;
        }

        if (_chatService?.RenameConversation(conversationId, clean) == true)
        {
            item.Title = clean;
            ChatStatusText.Text = $"Sessione rinominata in \"{clean}\".";
            ConversationChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private void CancelInlineRename(string conversationId)
    {
        ChatSessionViewItem? item = _sessions.FirstOrDefault(s => s.Id == conversationId);
        if (item is not null)
        {
            item.EditTitle = item.Title;
            item.IsEditing = false;
        }
    }

    private void DeleteSession_HoldConfirmed(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (_chatService is null || sender is not FrameworkElement { Tag: string id } || string.IsNullOrWhiteSpace(id))
        {
            return;
        }

        bool wasActive = string.Equals(_activeConversationId, id, StringComparison.Ordinal);
        if (!_chatService.DeleteConversation(id))
        {
            return;
        }

        if (wasActive)
        {
            ChatConversation next = _chatService.EnsureActiveConversation();
            _activeConversationId = next.Id;
            AgentTimeline.Hide();
            ReloadMessages();
        }

        RefreshSessionsList(_activeConversationId);
        ChatStatusText.Text = "Conversazione eliminata.";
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

        ChatMicButton.IsEnabled = false;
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
            ChatMicButton.IsEnabled = !_chatService.KillSwitch.IsEngaged;
        }
    }

    private void ChatSectionView_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        bool shouldAutoCollapse = e.NewSize.Width < 680;
        if (shouldAutoCollapse == _sessionsAutoCollapsed)
        {
            return;
        }

        _sessionsAutoCollapsed = shouldAutoCollapse;
        ApplySessionsPaneVisibility();
    }

    private void ToggleSessions_Click(object sender, RoutedEventArgs e)
    {
        bool currentlyVisible = SessionsPane.Visibility == Visibility.Visible;
        _sessionsUserCollapsed = currentlyVisible;
        _sessionsAutoCollapsed = false;
        ApplySessionsPaneVisibility();
    }

    private void ApplySessionsPaneVisibility()
    {
        bool show = !_sessionsUserCollapsed && !_sessionsAutoCollapsed;
        SessionsPane.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        ToggleSessionsButton.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
        SessionsColumn.MinWidth = show ? 170 : 0;
        SessionsColumn.Width = show ? new GridLength(240) : new GridLength(0);
        SessionsSpacerColumn.Width = show ? new GridLength(12) : new GridLength(0);
    }

    private void VoiceMute_Click(object sender, RoutedEventArgs e) =>
        VoiceMuteRequested?.Invoke(this, EventArgs.Empty);

    private void VoiceChatModeToggle_Click(object sender, RoutedEventArgs e) =>
        VoiceChatModeToggleRequested?.Invoke(this, EventArgs.Empty);

    private void MessageInputBox_TextChanged(object sender, TextChangedEventArgs e) =>
        UpdateSlashPopup();

    private void UpdateSlashPopup()
    {
        if (_chatService is null)
        {
            SlashCommandPopup.IsOpen = false;
            return;
        }

        string text = MessageInputBox.Text;
        IReadOnlyList<SlashCommandItem> matches = SlashCommandCatalog.Filter(_chatService.GetAvailableSlashCommands(), text);
        _slashSuggestions.Clear();
        foreach (SlashCommandItem item in matches)
        {
            _slashSuggestions.Add(item);
        }

        if (_slashSuggestions.Count > 0)
        {
            SlashCommandList.SelectedIndex = 0;
            SlashCommandPopup.IsOpen = true;
        }
        else
        {
            SlashCommandPopup.IsOpen = false;
        }
    }

    private void SlashCommandList_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (SlashCommandList.SelectedItem is SlashCommandItem item)
        {
            ApplySlashSuggestion(item, executeIfNoArgs: true);
        }
    }

    private void ApplySlashSuggestion(SlashCommandItem item, bool executeIfNoArgs)
    {
        SlashCommandPopup.IsOpen = false;
        if (item.AcceptsArguments || !executeIfNoArgs)
        {
            MessageInputBox.Text = item.Command + " ";
            MessageInputBox.CaretIndex = MessageInputBox.Text.Length;
            MessageInputBox.Focus();
        }
        else
        {
            MessageInputBox.Text = item.Command;
            if (SendButton.IsEnabled)
            {
                SendMessage_Click(this, new RoutedEventArgs());
            }
        }
    }

    private void MessageInputBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (SlashCommandPopup.IsOpen && _slashSuggestions.Count > 0)
        {
            if (e.Key == Key.Down)
            {
                e.Handled = true;
                SlashCommandList.SelectedIndex = (SlashCommandList.SelectedIndex + 1) % _slashSuggestions.Count;
                SlashCommandList.ScrollIntoView(SlashCommandList.SelectedItem);
                return;
            }

            if (e.Key == Key.Up)
            {
                e.Handled = true;
                SlashCommandList.SelectedIndex = (SlashCommandList.SelectedIndex - 1 + _slashSuggestions.Count) % _slashSuggestions.Count;
                SlashCommandList.ScrollIntoView(SlashCommandList.SelectedItem);
                return;
            }

            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                SlashCommandPopup.IsOpen = false;
                return;
            }

            if (e.Key == Key.Tab)
            {
                e.Handled = true;
                if (SlashCommandList.SelectedItem is SlashCommandItem tabItem)
                {
                    ApplySlashSuggestion(tabItem, executeIfNoArgs: false);
                }

                return;
            }

            if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Shift) == 0)
            {
                e.Handled = true;
                if (SlashCommandList.SelectedItem is SlashCommandItem enterItem)
                {
                    ApplySlashSuggestion(enterItem, executeIfNoArgs: true);
                }

                return;
            }
        }

        if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Shift) == 0)
        {
            e.Handled = true;
            if (SendButton.IsEnabled)
            {
                SendMessage_Click(sender, e);
            }
        }
    }

    private async Task<bool> TryExecuteSlashCommandAsync(string text)
    {
        if (_chatService is null)
        {
            return false;
        }

        IReadOnlyList<SlashCommandItem> catalog = _chatService.GetAvailableSlashCommands();
        if (!SlashCommandCatalog.TryParse(text, catalog, out SlashCommandItem? command, out string args) || command is null)
        {
            return false;
        }

        SlashCommandPopup.IsOpen = false;

        switch (command.Kind)
        {
            case SlashCommandKind.BuiltInAction:
                MessageInputBox.Clear();
                switch (command.Target)
                {
                    case "report":
                        ChatStatusText.Text = "Apertura scheda Report e avvio acquisizione...";
                        CaptureReportRequested?.Invoke(this, EventArgs.Empty);
                        return true;
                    case "plan":
                        PlanModeCheckBox.IsChecked = PlanModeCheckBox.IsChecked != true;
                        return true;
                    case "new":
                        CreateNewConversation();
                        return true;
                    case "rename":
                        if (string.IsNullOrWhiteSpace(args))
                        {
                            BeginInlineRename(_activeConversationId);
                            ChatStatusText.Text = "Scrivi il nuovo titolo della sessione e premi Invio.";
                        }
                        else if (_chatService.RenameConversation(_activeConversationId, args))
                        {
                            RefreshSessionsList(_activeConversationId);
                            ChatStatusText.Text = $"Sessione rinominata in \"{args.Trim()}\".";
                            ConversationChanged?.Invoke(this, EventArgs.Empty);
                        }

                        return true;
                    case "help":
                        string helpMd = SlashCommandCatalog.BuildHelpMarkdown(catalog);
                        _messages.Add(new ChatMessageViewItem(
                            RoleLabel: "Grail",
                            TimestampText: DateTimeOffset.Now.ToString("HH:mm:ss"),
                            Content: helpMd,
                            ModelBadgeText: "Grail · Comandi",
                            ModelBadgeVisibility: Visibility.Visible,
                            FallbackReasonText: string.Empty,
                            FallbackReasonVisibility: Visibility.Collapsed,
                            RenderMarkdown: true));
                        ScrollToLatestMessage();
                        ChatStatusText.Text = "Elenco comandi rapidi mostrato.";
                        return true;
                }

                break;

            case SlashCommandKind.Navigation:
                if (command.Target == "agy" && !string.IsNullOrWhiteSpace(args))
                {
                    await SendTextMessageCoreAsync($"Usa AGY CLI per: {args}", emitReplyEvent: true, triggerSource: "slash", CancellationToken.None);
                    return true;
                }

                MessageInputBox.Clear();
                if (!string.IsNullOrWhiteSpace(command.Target))
                {
                    OpenSectionRequested?.Invoke(this, command.Target);
                    ChatStatusText.Text = $"Sezione aperta: {command.Command}.";
                    return true;
                }

                break;

            case SlashCommandKind.PromptTemplate:
                string mapped = command.Command.Equals("/away", StringComparison.OrdinalIgnoreCase) &&
                                args.Equals("off", StringComparison.OrdinalIgnoreCase)
                    ? "disattiva modalità assenza"
                    : (command.Target ?? text);
                await SendTextMessageCoreAsync(mapped, emitReplyEvent: true, triggerSource: "slash", CancellationToken.None);
                return true;

            case SlashCommandKind.Skill:
                string skillPrompt = string.IsNullOrWhiteSpace(args)
                    ? $"Usa la skill '{command.Target}' e spiegami come procedere."
                    : $"Usa la skill '{command.Target}': {args}";
                await SendTextMessageCoreAsync(skillPrompt, emitReplyEvent: true, triggerSource: "slash", CancellationToken.None);
                return true;
        }

        // Maintenance commands (/health, /disk, /clean) are handled natively zero-LLM by ChatService.
        return false;
    }

    private async void SendMessage_Click(object sender, RoutedEventArgs e)
    {
        string text = MessageInputBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        if (await TryExecuteSlashCommandAsync(text))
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

    private sealed class ChatSessionViewItem : INotifyPropertyChanged
    {
        private string _title;
        private string _editTitle;
        private bool _isEditing;

        public string Id { get; }
        public string PreviewLabel { get; }
        public string UpdatedLabel { get; }

        public string Title
        {
            get => _title;
            set
            {
                if (_title != value)
                {
                    _title = value;
                    OnPropertyChanged();
                }
            }
        }

        public string EditTitle
        {
            get => _editTitle;
            set
            {
                if (_editTitle != value)
                {
                    _editTitle = value;
                    OnPropertyChanged();
                }
            }
        }

        public bool IsEditing
        {
            get => _isEditing;
            set
            {
                if (_isEditing != value)
                {
                    _isEditing = value;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(TitleVisibility));
                    OnPropertyChanged(nameof(EditVisibility));
                }
            }
        }

        public Visibility TitleVisibility => _isEditing ? Visibility.Collapsed : Visibility.Visible;
        public Visibility EditVisibility => _isEditing ? Visibility.Visible : Visibility.Collapsed;

        public event PropertyChangedEventHandler? PropertyChanged;

        private ChatSessionViewItem(string id, string title, string previewLabel, string updatedLabel)
        {
            Id = id;
            _title = title;
            _editTitle = title;
            PreviewLabel = previewLabel;
            UpdatedLabel = updatedLabel;
        }

        public static ChatSessionViewItem From(ChatConversation conversation)
        {
            string title = string.IsNullOrWhiteSpace(conversation.Title) ? "Nuova chat" : conversation.Title;
            string preview;
            if (conversation.MessageCount <= 0 || string.IsNullOrWhiteSpace(conversation.LastMessagePreview))
            {
                preview = "Nessun messaggio";
            }
            else
            {
                string oneLine = string.Join(
                    ' ',
                    conversation.LastMessagePreview.Split(['\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
                oneLine = oneLine.Replace("**", string.Empty, StringComparison.Ordinal).Replace("`", string.Empty, StringComparison.Ordinal);
                if (oneLine.Length > 52)
                {
                    oneLine = oneLine[..51].TrimEnd() + "…";
                }

                preview = $"{conversation.MessageCount} msg · {oneLine}";
            }

            return new ChatSessionViewItem(
                id: conversation.Id,
                title: title,
                previewLabel: preview,
                updatedLabel: conversation.UpdatedUtc.ToLocalTime().ToString("dd/MM/yyyy HH:mm"));
        }

        private void OnPropertyChanged([CallerMemberName] string? name = null) =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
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

