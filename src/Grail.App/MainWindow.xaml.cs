using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Net.Http;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Grail.App.Native;
using Grail.Core.Antigravity;
using Grail.Core.AgentLink;
using Grail.Core.Background;
using Grail.Core.Chat;
using Grail.Core.Config;
using Grail.Core.Elevated;
using Grail.Core.Gemini;
using Grail.Core.Notifications;
using Grail.Core.Policy;
using Grail.Core.Settings;
using Grail.Core.Snapshot;
using Grail.Core.Storage;
using Grail.Core.Sync;
using Grail.Core.Tools;
using Grail.Core.UiAutomation;
using Grail.Core.Voice;
using Grail.Tools;
using Grail.Tools.Audio;
using Grail.Tools.Background;
using Grail.Tools.Elevated;
using Grail.Tools.Notifications;
using Grail.Tools.Security;
using Grail.Tools.Settings;
using Grail.Tools.Snapshot;
using Grail.Tools.System;
using Grail.Tools.UiAutomation;

namespace Grail.App;

public partial class MainWindow : Window
{
    private static readonly HttpClient SharedHttpClient = new()
    {
        Timeout = TimeSpan.FromSeconds(30)
    };

    private static readonly SolidColorBrush KillSwitchReadyBrush = new(Color.FromRgb(0xB7, 0x1C, 0x1C));
    private static readonly SolidColorBrush KillSwitchEngagedBrush = new(Color.FromRgb(0x2E, 0x7D, 0x32));
    private static readonly SolidColorBrush MicOffBgBrush = new(Color.FromRgb(0xEE, 0xEE, 0xEE));
    private static readonly SolidColorBrush MicOffBorderBrush = new(Color.FromRgb(0xCC, 0xCC, 0xCC));
    private static readonly SolidColorBrush MicOffDotBrush = new(Color.FromRgb(0x9E, 0x9E, 0x9E));
    private static readonly SolidColorBrush MicOffTextBrush = new(Color.FromRgb(0x55, 0x55, 0x55));
    private static readonly SolidColorBrush MicConnBgBrush = new(Color.FromRgb(0xFF, 0xF8, 0xE1));
    private static readonly SolidColorBrush MicConnBorderBrush = new(Color.FromRgb(0xF9, 0xA8, 0x25));
    private static readonly SolidColorBrush MicConnTextBrush = new(Color.FromRgb(0x8D, 0x6E, 0x00));
    private static readonly SolidColorBrush MicOnBgBrush = new(Color.FromRgb(0xFF, 0xEB, 0xEE));
    private static readonly SolidColorBrush MicOnBorderBrush = new(Color.FromRgb(0xC6, 0x28, 0x28));
    private static readonly SolidColorBrush MicOnDotBrush = new(Color.FromRgb(0xD3, 0x2F, 0x2F));
    private static readonly SolidColorBrush MicOnTextBrush = new(Color.FromRgb(0xB7, 0x1C, 0x1C));
    private static readonly SolidColorBrush StatusGreenBgBrush = new(Color.FromRgb(0xE8, 0xF5, 0xE9));
    private static readonly SolidColorBrush StatusGreenBorderBrush = new(Color.FromRgb(0xA5, 0xD6, 0xA7));
    private static readonly SolidColorBrush StatusGreenDotBrush = new(Color.FromRgb(0x2E, 0x7D, 0x32));
    private static readonly SolidColorBrush StatusGreenTextBrush = new(Color.FromRgb(0x1B, 0x5E, 0x20));
    private static readonly SolidColorBrush StatusRedBgBrush = new(Color.FromRgb(0xFF, 0xEB, 0xEE));
    private static readonly SolidColorBrush StatusRedBorderBrush = new(Color.FromRgb(0xEF, 0x9A, 0x9A));
    private static readonly SolidColorBrush StatusRedDotBrush = new(Color.FromRgb(0xC6, 0x28, 0x28));
    private static readonly SolidColorBrush StatusRedTextBrush = new(Color.FromRgb(0xB7, 0x1C, 0x1C));
    private static readonly SolidColorBrush StatusAmberBgBrush = new(Color.FromRgb(0xFF, 0xF8, 0xE1));
    private static readonly SolidColorBrush StatusAmberBorderBrush = new(Color.FromRgb(0xFF, 0xE0, 0x82));
    private static readonly SolidColorBrush StatusAmberDotBrush = new(Color.FromRgb(0xF9, 0xA8, 0x25));
    private static readonly SolidColorBrush StatusAmberTextBrush = new(Color.FromRgb(0x8D, 0x6E, 0x00));
    private static readonly SolidColorBrush StatusGrayBgBrush = new(Color.FromRgb(0xEE, 0xEE, 0xEE));
    private static readonly SolidColorBrush StatusGrayBorderBrush = new(Color.FromRgb(0xCC, 0xCC, 0xCC));
    private static readonly SolidColorBrush StatusGrayTextBrush = new(Color.FromRgb(0x44, 0x44, 0x44));

    private readonly GeminiApiKeyStore _keyStore;
    private readonly ChatService _chatService;
    private readonly VoiceSessionService _voiceService;
    private readonly SystemSnapshotService _snapshotService;
    private readonly ReportSyncConfigStore _syncConfigStore;
    private readonly EncryptedReportSyncService _syncService;
    private readonly AntigravityCliService _antigravityCliService;
    private readonly ReversibleSettingsService _settingsService;
    private readonly ElevatedHelperClientService _elevatedHelperService;
    private readonly UiAutomationService _uiAutomationService;
    private readonly AgentLinkBridgeService _agentLinkService;
    private readonly ProcessTreeBackgroundLauncher _backgroundLauncher;
    private readonly BackgroundServicesSupervisor _backgroundSupervisor;
    private readonly StartupEmailConfigStore _startupEmailConfigStore;
    private readonly StartupEmailNotificationService _startupEmailService;
    private readonly bool _startedWithWindows;
    private readonly WindowsStartupManager _startupManager;
    private readonly GlobalHotkeyManager _hotkeyManager = new();
    private readonly SharedKillSwitchState _sharedKillSwitch = new();
    private readonly TrayIconController _trayIcon;
    private readonly ObservableCollection<ChatMessageViewItem> _messages = [];
    private readonly ObservableCollection<AgentLinkReplyViewItem> _agentLinkReplies = [];
    private string _activeConversationId = string.Empty;
    private HwndSource? _hwndSource;
    private bool _isExplicitExit;

    public MainWindow(bool startedWithWindows = false)
    {
        _startedWithWindows = startedWithWindows;
        InitializeComponent();
        var dpapiProtector = new DpapiByteProtector();
        _keyStore = new GeminiApiKeyStore(dpapiProtector);
        var geminiClient = new GeminiClient(SharedHttpClient);
        var chatStore = new SqliteChatStore();
        _snapshotService = new SystemSnapshotService(new WindowsSystemSnapshotCollector(), chatStore);
        _syncConfigStore = new ReportSyncConfigStore(dpapiProtector);
        _syncService = new EncryptedReportSyncService(
            _syncConfigStore,
            new OfflineSyncQueueStore(),
            new GitHubContentsSyncTransport(SharedHttpClient),
            chatStore);
        var killSwitch = new KillSwitch();
        if (_sharedKillSwitch.IsEngaged())
        {
            killSwitch.Engage();
        }

        killSwitch.StateChanged += (_, engaged) => _sharedKillSwitch.SetEngaged(engaged);
        var policyEngine = new PolicyEngine(killSwitch, new WpfConfirmationHandler(this));
        _antigravityCliService = new AntigravityCliService(
            new AntigravityCliConfigStore(),
            new ProcessTreeAntigravityRunner(_sharedKillSwitch),
            policyEngine,
            chatStore,
            sharedKillSwitch: _sharedKillSwitch,
            activeApiKeyProvider: () => _keyStore.ResolveApiKey().ApiKey);
        _settingsService = new ReversibleSettingsService(
            new HkcuDwordRegistryBackend(),
            policyEngine,
            chatStore,
            _sharedKillSwitch);
        _elevatedHelperService = new ElevatedHelperClientService(
            new NamedPipeElevatedHelperTransport(),
            policyEngine,
            chatStore,
            _sharedKillSwitch);
        _uiAutomationService = new UiAutomationService(
            new WindowsUiAutomationBackend(),
            policyEngine,
            chatStore,
            sharedKillSwitch: _sharedKillSwitch,
            activeApiKeyProvider: () => _keyStore.ResolveApiKey().ApiKey);
        ToolRegistry toolRegistry = ToolsCatalog.CreateDefaultRegistry(_snapshotService, _antigravityCliService, _settingsService, _elevatedHelperService, _uiAutomationService);
_agentLinkService = new AgentLinkBridgeService(
            new AgentLinkConfigStore(dpapiProtector),
            new HttpAgentLinkTransport(SharedHttpClient),
            policyEngine,
            chatStore,
            activeSecretsProvider: CollectActiveLocalSecrets);
        _agentLinkService.RepliesPolled += (_, pollResult) =>
            Dispatcher.BeginInvoke(() => UpdateAgentLinkRepliesUi(pollResult));
        _chatService = new ChatService(
            _keyStore,
            geminiClient,
            chatStore,
            toolRegistry,
            policyEngine: policyEngine);
        _voiceService = new VoiceSessionService(
            _keyStore,
            chatStore,
            policyEngine,
            toolRegistry,
            new WindowsMicrophoneInput(),
            new WindowsPcmAudioOutput());
        _voiceService.StateChanged += (_, snapshot) =>
            Dispatcher.BeginInvoke(() => UpdateVoiceVisuals(snapshot));

        _backgroundLauncher = new ProcessTreeBackgroundLauncher();
        _backgroundSupervisor = new BackgroundServicesSupervisor(
            new BackgroundServicesConfigStore(),
            _backgroundLauncher,
            new LocalBackgroundLaunchSpecResolver(),
            new HttpBackgroundHealthProbe(SharedHttpClient),
            killSwitch,
            chatStore,
            _sharedKillSwitch);
        _backgroundSupervisor.StateChanged += (_, bgSnapshot) =>
            Dispatcher.BeginInvoke(() => UpdateBackgroundServicesVisuals(bgSnapshot));

        _startupEmailConfigStore = new StartupEmailConfigStore(dpapiProtector);
        _startupEmailService = new StartupEmailNotificationService(
            _startupEmailConfigStore,
            new SmtpStartupEmailTransport(),
            killSwitch,
            chatStore,
            _sharedKillSwitch);

        _startupManager = new WindowsStartupManager(
            onAudit: (decision, reason) =>
                _chatService.RecordPolicyEvent("windows_startup", ToolRiskLevel.ReversibleWrite, decision, reason));

        _hotkeyManager.ToggleWindowRequested += (_, _) => Dispatcher.Invoke(ToggleWindowVisibility);
        _hotkeyManager.KillSwitchRequested += (_, _) => Dispatcher.Invoke(ToggleKillSwitch);

        _trayIcon = new TrayIconController(
            onToggleWindow: () => Dispatcher.Invoke(ToggleWindowVisibility),
            onToggleKillSwitch: () => Dispatcher.Invoke(ToggleKillSwitch),
            onExit: () => Dispatcher.Invoke(ExitApplication));

        MessagesList.ItemsSource = _messages;
        AgentLinkRepliesList.ItemsSource = _agentLinkReplies;
        StartupCheckBox.IsChecked = _startupManager.IsEnabled();

        bool isKeyConfigured = RefreshStatus();
        RefreshSyncUiState();
        RefreshAntigravityUiState();
        RefreshAgentLinkUiState();
        RefreshBackgroundServicesUiState();
        RefreshStartupEmailUiState();
        SettingsComboBox.ItemsSource = ReversibleSettingsCatalog.All;
        ElevatedServiceComboBox.ItemsSource = ElevatedHelperCatalog.Services;
        ElevatedServiceComboBox.SelectedIndex = 0;
        SettingsComboBox.SelectedIndex = 0;
        _agentLinkService.StartAutoPolling();
        _ = StartBackgroundServicesIfEnabledAsync();
        if (_startedWithWindows)
        {
            _ = NotifyStartupEmailOnBootAsync();
        }
        ConfigExpander.IsExpanded = !isKeyConfigured;
        UpdateKillSwitchVisuals();
        UpdateBackgroundServicesVisuals(_backgroundSupervisor.GetSnapshot());
        LoadActiveConversation();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        nint handle = new WindowInteropHelper(this).Handle;
        _hwndSource = HwndSource.FromHwnd(handle);
        _hwndSource?.AddHook(WndProcHook);

        HotkeyRegistrationSummary reg = _hotkeyManager.Register(handle);
        if (!reg.ToggleWindowRegistered || !reg.KillSwitchRegistered)
        {
            HotkeysInfoText.Text =
                $"Hotkey globali parziali (conflitto con altra app): Apri/Nascondi={(reg.ToggleWindowRegistered ? "OK" : "occupata")}, Kill Switch={(reg.KillSwitchRegistered ? "OK" : "occupata")}.";
        }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_isExplicitExit)
        {
            e.Cancel = true;
            Hide();
            return;
        }

        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        _hwndSource?.RemoveHook(WndProcHook);
        _hotkeyManager.Dispose();
        _trayIcon.Dispose();
        try
        {
            _voiceService.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(2));
        }
        catch
        {
            // Ignore shutdown teardown timeout.
        }

        try
        {
            _agentLinkService.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(2));
        }
        catch
        {
            // Ignore shutdown teardown timeout.
        }

        try
        {
            _backgroundSupervisor.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(5));
        }
        catch
        {
            // Ignore shutdown teardown timeout.
        }

        _backgroundLauncher.Dispose();

        base.OnClosed(e);
    }

    private nint WndProcHook(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (_hotkeyManager.TryHandleMessage(msg, wParam))
        {
            handled = true;
        }

        return 0;
    }

    private void ToggleWindowVisibility()
    {
        if (IsVisible && WindowState != WindowState.Minimized)
        {
            Hide();
            return;
        }

        Show();
        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        Activate();
    }

    private void ExitApplication()
    {
        _isExplicitExit = true;
        Close();
        Application.Current.Shutdown();
    }

    private bool RefreshStatus()
    {
        ModelText.Text = $"Modello attivo: {_keyStore.ResolveModel()}";

        try
        {
            ApiKeyResolution resolution = _keyStore.ResolveApiKey();
            KeySourceText.Text = resolution.Source switch
            {
                ApiKeySource.EnvironmentVariable => $"Origine chiave: Variabile d'ambiente ({GeminiApiKeyStore.ApiKeyEnvVar})",
                ApiKeySource.Dpapi => "Origine chiave: DPAPI utente corrente (%LOCALAPPDATA%\\Grail)",
                _ => "Origine chiave: Non configurata"
            };
            return resolution.IsConfigured;
        }
        catch (InvalidOperationException ex)
        {
            KeySourceText.Text = "Origine chiave: Errore DPAPI";
            ConfigStatusText.Text = ex.Message;
            return false;
        }
    }

    private void LoadActiveConversation()
    {
        ChatConversation conversation = _chatService.EnsureActiveConversation();
        _activeConversationId = conversation.Id;
        ReloadMessages();
    }

    private void ReloadMessages()
    {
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

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape &&
            (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) == (ModifierKeys.Control | ModifierKeys.Shift))
        {
            e.Handled = true;
            if (_chatService.EngageKillSwitch())
            {
                UpdateKillSwitchVisuals();
                ChatStatusText.Text = "Kill switch attivato (Ctrl+Shift+Esc): agente bloccato.";
            }
        }
    }

    private void KillSwitch_Click(object sender, RoutedEventArgs e) => ToggleKillSwitch();

    private void ToggleKillSwitch()
    {
        if (_chatService.KillSwitch.IsEngaged)
        {
            _chatService.ResetKillSwitch();
            ChatStatusText.Text = "Agente ripristinato. Pronto.";
        }
        else
        {
            _chatService.EngageKillSwitch();
            ChatStatusText.Text = "Kill switch attivato: operazioni interrotte e strumenti bloccati.";
        }

        UpdateKillSwitchVisuals();
    }

    private void UpdateKillSwitchVisuals()
    {
        bool engaged = _chatService.KillSwitch.IsEngaged;
        KillSwitchButton.Content = engaged ? "Ripristina Agente" : "Kill Switch (STOP)";
        KillSwitchButton.Background = engaged ? KillSwitchEngagedBrush : KillSwitchReadyBrush;
        _trayIcon.UpdateKillSwitchState(engaged);
        SetChatInputEnabled(!engaged);
        UpdateAppStatusPill(engaged);
    }

    private async void VoiceToggle_Click(object sender, RoutedEventArgs e)
    {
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

    private void UpdateVoiceVisuals(VoiceStateSnapshot snapshot)
    {
        if (snapshot.IsMicrophoneActive)
        {
            MicIndicatorBorder.Background = MicOnBgBrush;
            MicIndicatorBorder.BorderBrush = MicOnBorderBrush;
            MicIndicatorDot.Fill = MicOnDotBrush;
            MicIndicatorText.Text = "MICROFONO ATTIVO";
            MicIndicatorText.Foreground = MicOnTextBrush;
            VoiceToggleButton.Content = "Ferma Voce";
        }
        else if (snapshot.State == VoiceSessionState.Connecting)
        {
            MicIndicatorBorder.Background = MicConnBgBrush;
            MicIndicatorBorder.BorderBrush = MicConnBorderBrush;
            MicIndicatorDot.Fill = MicConnBorderBrush;
            MicIndicatorText.Text = "Connessione voce...";
            MicIndicatorText.Foreground = MicConnTextBrush;
            VoiceToggleButton.Content = "Annulla Voce";
        }
        else
        {
            MicIndicatorBorder.Background = MicOffBgBrush;
            MicIndicatorBorder.BorderBrush = MicOffBorderBrush;
            MicIndicatorDot.Fill = MicOffDotBrush;
            MicIndicatorText.Text = "Microfono spento";
            MicIndicatorText.Foreground = MicOffTextBrush;
            VoiceToggleButton.Content = "Avvia Voce";
        }

        _trayIcon.UpdateMicrophoneState(snapshot.IsMicrophoneActive);
        if (!string.IsNullOrWhiteSpace(snapshot.StatusMessage))
        {
            ChatStatusText.Text = snapshot.StatusMessage;
        }
    }

    private void StartupCheckBox_Click(object sender, RoutedEventArgs e)
    {
        bool requested = StartupCheckBox.IsChecked == true;
        try
        {
            bool startMinimized = _backgroundSupervisor.CurrentSettings.StartAppMinimized;
            bool changed = _startupManager.SetEnabled(requested, startMinimized: startMinimized);
            if (changed)
            {
                ConfigStatusText.Text = requested
                    ? $"Avvio automatico con Windows attivato (chiave Run utente HKCU{(startMinimized ? ", in tray --background" : string.Empty)})."
                    : "Avvio automatico con Windows disattivato (registrato in audit).";
            }
        }
        catch (Exception ex)
        {
            StartupCheckBox.IsChecked = _startupManager.IsEnabled();
            ConfigStatusText.Text = $"Impossibile aggiornare l'avvio automatico: {ex.Message}";
        }
    }

    private void SaveDpapi_Click(object sender, RoutedEventArgs e)
    {
        string rawKey = ApiKeyPasswordBox.Password;
        ApiKeyPasswordBox.Clear();

        if (string.IsNullOrWhiteSpace(rawKey))
        {
            ConfigStatusText.Text = "Inserisci una chiave API valida prima di salvare in DPAPI.";
            return;
        }

        _keyStore.SaveToDpapi(rawKey);
        RefreshStatus();
        ConfigStatusText.Text = "Chiave salvata in DPAPI per l'utente corrente (fuori dal repository).";
    }

    private void ClearDpapi_Click(object sender, RoutedEventArgs e)
    {
        _keyStore.ClearDpapi();
        RefreshStatus();
        ConfigStatusText.Text = "Eventuale chiave salvata in DPAPI rimossa.";
    }

    private async void TestConnection_Click(object sender, RoutedEventArgs e)
    {
        TestConnectionButton.IsEnabled = false;
        ConfigStatusText.Text = "Test di connessione free tier in corso...";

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
            RefreshStatus();
        }
    }

    private void NewChat_Click(object sender, RoutedEventArgs e)
    {
        ChatConversation conversation = _chatService.StartNewConversation();
        _activeConversationId = conversation.Id;
        _messages.Clear();
        ChatStatusText.Text = "Nuova conversazione avviata.";
        MessageInputBox.Focus();
    }

    private async void Snapshot_Click(object sender, RoutedEventArgs e)
    {
        SnapshotButton.IsEnabled = false;
        ChatStatusText.Text = "Generazione snapshot PC in corso (sola lettura, dati sensibili redatti)...";

        try
        {
            SnapshotGenerationResult result = await _snapshotService.CaptureAndSaveAsync(triggerSource: "manual_ui");
            if (result.IsSuccess)
            {
                string hashShort = string.IsNullOrWhiteSpace(result.ChainHash)
                    ? string.Empty
                    : $", chain #{result.ChainSequence} ({result.ChainHash[..Math.Min(12, result.ChainHash.Length)]})";
                ChatStatusText.Text =
                    $"Snapshot v{result.SchemaVersion} salvato ({result.FileName}, {result.FileSizeBytes} B{hashShort}): " +
                    $"{result.DriversCount} driver, {result.AppsCount} app, {result.ServicesCount} servizi, " +
                    $"{result.NetworkInterfacesCount} reti, {result.DisksCount} dischi, {result.RecentErrorsCount} errori " +
                    $"({result.RedactionsApplied} redazioni applicate).";

                if (_syncService.GetSettings().Enabled)
                {
                    SyncUploadOperationResult syncResult = await _syncService.EnqueueAndSyncSnapshotAsync(
                        _snapshotService,
                        snapshotId: result.SnapshotId,
                        triggerSource: "snapshot_ui");
                    SyncStatusText.Text = syncResult.IsSuccess
                        ? $"Sync cifrata completata ({syncResult.UploadedCount} caricati, coda: {syncResult.PendingCount})."
                        : $"Sync cifrata rimandata in coda ({syncResult.PendingCount} in attesa): {syncResult.ErrorMessage}";
                }
            }
            else
            {
                ChatStatusText.Text = result.ErrorMessage ?? "Errore durante la generazione dello snapshot.";
            }
        }
        finally
        {
            SnapshotButton.IsEnabled = true;
        }
    }

    private async void SnapshotDiff_Click(object sender, RoutedEventArgs e)
    {
        SnapshotDiffButton.IsEnabled = false;
        ChatStatusText.Text = "Verifica catena hash SHA-256 e diff ultimi snapshot in corso...";

        try
        {
            SnapshotChainVerificationResult chain = await _snapshotService.VerifyChainAsync(triggerSource: "manual_ui");
            string chainStatus = chain.IsValid
                ? $"Catena integra ({chain.VerifiedEntries}/{chain.TotalEntries})"
                : $"CATENA COMPROMESSA ({chain.Issues.Count} anomalie su {chain.TotalEntries} report)";

            if (chain.TotalEntries < 2)
            {
                ChatStatusText.Text = $"{chainStatus}. Servono almeno 2 snapshot per il diff.";
                return;
            }

            SnapshotDiffOperationResult diffResult = await _snapshotService.CompareLatestAsync(triggerSource: "manual_ui");
            if (diffResult.IsSuccess && diffResult.Diff is not null)
            {
                string summary = string.Join(" | ", diffResult.Diff.Highlights.Take(4));
                ChatStatusText.Text = $"{chainStatus} • Diff ({diffResult.Diff.TotalChangesCount} cambi): {summary}";
            }
            else
            {
                ChatStatusText.Text = $"{chainStatus} • Diff non disponibile: {diffResult.ErrorMessage}";
            }
        }
        finally
        {
            SnapshotDiffButton.IsEnabled = true;
        }
    }

    private void RefreshSyncUiState()
    {
        ReportSyncSettings settings = _syncService.GetSettings();
        SyncEnabledCheckBox.IsChecked = settings.Enabled;
        SyncOwnerTextBox.Text = settings.Owner;
        SyncRepoTextBox.Text = settings.Repository;
        SyncBranchTextBox.Text = string.IsNullOrWhiteSpace(settings.Branch) ? "main" : settings.Branch;

        string tokenState = _syncService.HasGitHubToken() ? "presente (DPAPI)" : "assente";
        string kekState = _syncService.HasRecoveryKek() ? "impostata (DPAPI + recovery passphrase)" : "assente";
        SyncStatusText.Text = settings.Enabled
            ? $"Sync opt-in ATTIVA • Repo: {settings.Owner}/{settings.Repository} ({settings.Branch}) • Token: {tokenState} • Chiave: {kekState}."
            : $"Sync cifrata DISATTIVA (opt-in) • Token: {tokenState} • Chiave: {kekState}.";
    }

    private void SyncEnabledCheckBox_Click(object sender, RoutedEventArgs e)
    {
        bool enabled = SyncEnabledCheckBox.IsChecked == true;
        var updated = new ReportSyncSettings(
            Enabled: enabled,
            Owner: SyncOwnerTextBox.Text.Trim(),
            Repository: SyncRepoTextBox.Text.Trim(),
            Branch: string.IsNullOrWhiteSpace(SyncBranchTextBox.Text) ? "main" : SyncBranchTextBox.Text.Trim());
        _syncService.UpdateSettings(updated, triggerSource: "ui_toggle");
        RefreshSyncUiState();
    }

    private void SaveSyncConfig_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var settings = new ReportSyncSettings(
                Enabled: SyncEnabledCheckBox.IsChecked == true,
                Owner: SyncOwnerTextBox.Text.Trim(),
                Repository: SyncRepoTextBox.Text.Trim(),
                Branch: string.IsNullOrWhiteSpace(SyncBranchTextBox.Text) ? "main" : SyncBranchTextBox.Text.Trim());
            _syncService.UpdateSettings(settings, triggerSource: "ui_save");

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

            RefreshSyncUiState();
            SyncStatusText.Text = "Configurazione sync cifrata salvata (segreti protetti in DPAPI).";
        }
        catch (Exception ex)
        {
            SyncStatusText.Text = $"Errore salvataggio configurazione sync: {ex.Message}";
        }
    }

    private void ClearSyncToken_Click(object sender, RoutedEventArgs e)
    {
        _syncService.ClearGitHubToken(triggerSource: "ui_clear");
        SyncTokenPasswordBox.Clear();
        RefreshSyncUiState();
        SyncStatusText.Text = "Token GitHub rimosso da DPAPI.";
    }

    private async void SyncNow_Click(object sender, RoutedEventArgs e)
    {
        SyncNowButton.IsEnabled = false;
        SyncStatusText.Text = "Sincronizzazione cifrata in corso...";
        try
        {
            IReadOnlyList<PendingSyncItem> pending = await _syncService.GetPendingItemsAsync();
            SyncUploadOperationResult result = pending.Count > 0
                ? await _syncService.FlushQueueAsync(triggerSource: "ui_manual")
                : await _syncService.EnqueueAndSyncSnapshotAsync(_snapshotService, triggerSource: "ui_manual");

            SyncStatusText.Text = result.IsSuccess
                ? $"Sync completata: {result.UploadedCount} report cifrati caricati, {result.PendingCount} in coda."
                : $"Sync incompleta ({result.PendingCount} in coda): {result.ErrorMessage}";
        }
        finally
        {
            SyncNowButton.IsEnabled = true;
        }
    }

    private async void RestoreVerify_Click(object sender, RoutedEventArgs e)
    {
        string passphrase = SyncPassphrasePasswordBox.Password;
        if (string.IsNullOrWhiteSpace(passphrase))
        {
            SyncStatusText.Text = "Inserisci la passphrase di recovery nel campo dedicato per verificare/ripristinare l'ultimo report remoto.";
            return;
        }

        RestoreVerifyButton.IsEnabled = false;
        SyncStatusText.Text = "Download e verifica crittografica (AES-GCM + hash chain) dell'ultimo report remoto...";
        try
        {
            ReportRestoreResult result = await _syncService.RestoreAndVerifyLatestAsync(
                recoveryPassphrase: passphrase,
                triggerSource: "ui_restore_verify");
            SyncPassphrasePasswordBox.Clear();

            if (result.IsSuccess && result.Snapshot is not null && result.Manifest is not null)
            {
                string shortHash = result.Manifest.ChainHash.Length > 12
                    ? result.Manifest.ChainHash[..12]
                    : result.Manifest.ChainHash;
                SyncStatusText.Text =
                    $"Verifica OK (in memoria, nulla scritto in chiaro): seq #{result.Manifest.Sequence}, " +
                    $"chain {shortHash}, {result.Snapshot.InstalledApps.Count} app, {result.Snapshot.Services.Count} servizi, " +
                    $"{result.Snapshot.Disks.Count} dischi (formato v{result.Manifest.FormatVersion}).";
            }
            else
            {
                SyncStatusText.Text = $"Verifica/Restore fallito ({result.ErrorKind}): {result.ErrorMessage}";
            }
        }
        finally
        {
            RestoreVerifyButton.IsEnabled = true;
        }
    }

    private IEnumerable<string?> CollectActiveLocalSecrets()
    {
        var secrets = new List<string?>();
        try
        {
            ApiKeyResolution gemini = _keyStore.ResolveApiKey();
            if (gemini.IsConfigured)
            {
                secrets.Add(gemini.ApiKey);
            }
        }
        catch
        {
            // Ignore DPAPI read errors while gathering extra secrets.
        }

        try
        {
            string? githubToken = _syncConfigStore.ResolveGitHubToken();
            if (!string.IsNullOrWhiteSpace(githubToken))
            {
                secrets.Add(githubToken);
            }
        }
        catch
        {
            // Ignore DPAPI read errors.
        }

        return secrets;
    }

    private void RefreshAgentLinkUiState()
    {
        AgentLinkSettings settings = _agentLinkService.GetSettings();
        AgentLinkEnabledCheckBox.IsChecked = settings.Enabled;
        AgentLinkAutoPollCheckBox.IsChecked = settings.AutoPollEnabled;
        AgentLinkUrlTextBox.Text = settings.BackendBaseUrl;
        AgentLinkDeviceIdTextBox.Text = settings.DeviceId;
        AgentLinkPollSecondsTextBox.Text = settings.PollIntervalSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture);

        string keyState;
        try
        {
            AgentLinkApiKeyResolution key = _agentLinkService.ResolveApiKey();
            keyState = key.Source switch
            {
                AgentLinkApiKeySource.EnvironmentVariable => $"env ({AgentLinkConfigStore.ApiKeyEnvVar})",
                AgentLinkApiKeySource.Dpapi => "presente (DPAPI)",
                _ => "assente"
            };
        }
        catch (InvalidOperationException)
        {
            keyState = "errore DPAPI";
        }

        AgentLinkStatusText.Text = settings.Enabled
            ? $"Ponte AgentLink ATTIVO (opt-in) • Device: {settings.DeviceId} • Poll: {(settings.AutoPollEnabled ? $"auto {settings.PollIntervalSeconds}s" : "manuale")} • Chiave: {keyState}."
            : $"Ponte AgentLink DISATTIVO (opt-in) • Chiave: {keyState}.";
    }

    private AgentLinkSettings ReadAgentLinkSettingsFromUi()
    {
        int pollSeconds = int.TryParse(AgentLinkPollSecondsTextBox.Text.Trim(), out int parsed)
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
        AgentLinkSettings updated = ReadAgentLinkSettingsFromUi();
        _agentLinkService.UpdateSettings(updated, triggerSource: "ui_toggle");
        if (updated.Enabled && updated.AutoPollEnabled)
        {
            _agentLinkService.StartAutoPolling();
        }
        else
        {
            _agentLinkService.StopAutoPolling();
        }

        RefreshAgentLinkUiState();
    }

    private void AgentLinkAutoPollCheckBox_Click(object sender, RoutedEventArgs e)
    {
        AgentLinkSettings updated = ReadAgentLinkSettingsFromUi();
        _agentLinkService.UpdateSettings(updated, triggerSource: "ui_toggle_autopoll");
        if (updated.Enabled && updated.AutoPollEnabled)
        {
            _agentLinkService.StartAutoPolling();
        }
        else
        {
            _agentLinkService.StopAutoPolling();
        }

        RefreshAgentLinkUiState();
    }

    private void SaveAgentLinkConfig_Click(object sender, RoutedEventArgs e)
    {
        string rawKey = AgentLinkApiKeyPasswordBox.Password;
        AgentLinkApiKeyPasswordBox.Clear();

        try
        {
            AgentLinkSettings updated = ReadAgentLinkSettingsFromUi();
            _agentLinkService.UpdateSettings(updated, triggerSource: "ui_save");

            if (!string.IsNullOrWhiteSpace(rawKey))
            {
                _agentLinkService.SaveApiKey(rawKey, triggerSource: "ui_save");
            }

            if (updated.Enabled && updated.AutoPollEnabled)
            {
                _agentLinkService.StartAutoPolling();
            }
            else
            {
                _agentLinkService.StopAutoPolling();
            }

            RefreshAgentLinkUiState();
            AgentLinkStatusText.Text += " Configurazione salvata.";
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            AgentLinkStatusText.Text = ex.Message;
        }
    }

    private async void RevokeAgentLinkKey_Click(object sender, RoutedEventArgs e)
    {
        RevokeAgentLinkKeyButton.IsEnabled = false;
        AgentLinkStatusText.Text = "Revoca chiave AgentLink in corso...";

        try
        {
            AgentLinkOperationResult result = await _agentLinkService.RevokeApiKeyAsync(triggerSource: "ui_revoke");
            _agentLinkReplies.Clear();
            RefreshAgentLinkUiState();
            AgentLinkStatusText.Text = result.Message;
        }
        finally
        {
            RevokeAgentLinkKeyButton.IsEnabled = true;
        }
    }

    private async void SendAgentLinkReport_Click(object sender, RoutedEventArgs e)
    {
        SendAgentLinkReportButton.IsEnabled = false;
        AgentLinkStatusText.Text = "Invio riepilogo redatto dell'ultimo snapshot via AgentLink...";

        try
        {
            IReadOnlyList<SnapshotChainEntry> chain = await _snapshotService.GetChainEntriesAsync();
            if (chain.Count == 0)
            {
                AgentLinkStatusText.Text = "Nessuno snapshot locale disponibile: genera prima uno Snapshot PC.";
                return;
            }

            SnapshotChainEntry latestEntry = chain[^1];
            SystemSnapshot? latestSnapshot = await _snapshotService.LoadSnapshotByIdAsync(latestEntry.SnapshotId);
            if (latestSnapshot is null)
            {
                AgentLinkStatusText.Text = "Impossibile leggere lo snapshot locale più recente.";
                return;
            }

            AgentLinkOperationResult result = await _agentLinkService.SendRedactedSnapshotSummaryAsync(
                latestSnapshot,
                latestEntry,
                severity: latestSnapshot.RecentErrors.Count > 0 ? "warning" : "info",
                triggerSource: "ui_send_report");

            AgentLinkStatusText.Text = result.IsSuccess
                ? $"Riepilogo redatto inviato ad AgentLink (id={result.ResourceId ?? "ok"}, seq #{latestEntry.Sequence})."
                : result.Message;
        }
        finally
        {
            SendAgentLinkReportButton.IsEnabled = true;
        }
    }

    private async void PollAgentLink_Click(object sender, RoutedEventArgs e)
    {
        PollAgentLinkButton.IsEnabled = false;
        AgentLinkStatusText.Text = "Polling indicazioni AgentLink in uscita...";

        try
        {
            AgentLinkPollResult result = await _agentLinkService.PollPendingGuidanceAsync(limit: 20, triggerSource: "ui_poll");
            UpdateAgentLinkRepliesUi(result);
        }
        finally
        {
            PollAgentLinkButton.IsEnabled = true;
        }
    }

    private void UpdateAgentLinkRepliesUi(AgentLinkPollResult result)
    {
        AgentLinkStatusText.Text = result.Message;
        if (!result.IsSuccess)
        {
            return;
        }

        _agentLinkReplies.Clear();
        foreach (AgentLinkReply reply in result.Replies)
        {
            _agentLinkReplies.Add(AgentLinkReplyViewItem.From(reply));
        }
    }

    private async void ApplyAgentLinkReply_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Button { Tag: AgentLinkReply reply } button)
        {
            return;
        }

        button.IsEnabled = false;
        AgentLinkStatusText.Text = $"Valutazione Policy Engine per indicazione '{reply.Title}'...";

        try
        {
            AgentLinkGuidanceExecutionResult result = await _agentLinkService.ApplyGuidanceWithPolicyAsync(
                reply,
                (untrustedPrompt, ct) => _chatService.SendMessageAsync(_activeConversationId, untrustedPrompt, ct),
                triggerSource: "ui_apply_guidance");

            if (result.ChatTurn is not null)
            {
                _messages.Add(ChatMessageViewItem.From(result.ChatTurn.UserMessage));
                if (result.ChatTurn.AssistantMessage is not null)
                {
                    _messages.Add(ChatMessageViewItem.From(result.ChatTurn.AssistantMessage));
                }

                ScrollToLatestMessage();
            }

            if (result.AcknowledgedOnBackend || result.ErrorKind == AgentLinkErrorKind.Expired)
            {
                AgentLinkReplyViewItem? existing = _agentLinkReplies.FirstOrDefault(x => x.Reply.Id == reply.Id);
                if (existing is not null)
                {
                    _agentLinkReplies.Remove(existing);
                }
            }

            AgentLinkStatusText.Text = result.Message;
        }
        finally
        {
            button.IsEnabled = true;
            UpdateKillSwitchVisuals();
        }
    }

    private async void AckAgentLinkReply_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Button { Tag: AgentLinkReply reply } button)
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
                AgentLinkReplyViewItem? existing = _agentLinkReplies.FirstOrDefault(x => x.Reply.Id == reply.Id);
                if (existing is not null)
                {
                    _agentLinkReplies.Remove(existing);
                }

                AgentLinkStatusText.Text = $"Indicazione {reply.Id} confermata (acknowledged).";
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

        SetChatInputEnabled(false);
        MessageInputBox.Clear();
        ChatStatusText.Text = "Invio in corso...";

        try
        {
            ChatTurnResult turn = await _chatService.SendMessageAsync(_activeConversationId, text);
            _messages.Add(ChatMessageViewItem.From(turn.UserMessage));
            if (turn.AssistantMessage is not null)
            {
                _messages.Add(ChatMessageViewItem.From(turn.AssistantMessage));
            }

            ScrollToLatestMessage();
            ChatStatusText.Text = turn.ApiResult.Message;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            ChatStatusText.Text = ex.Message;
        }
        finally
        {
            UpdateKillSwitchVisuals();
            RefreshStatus();
            if (MessageInputBox.IsEnabled)
            {
                MessageInputBox.Focus();
            }
        }
    }

    private void RefreshAntigravityUiState()
    {
        AntigravityCliSettings settings = _antigravityCliService.LoadSettings();
        AgyEnabledCheckBox.IsChecked = settings.Enabled;
        AgyExecutableTextBox.Text = settings.ExecutablePath;
        AgyTimeoutTextBox.Text = settings.DefaultTimeoutSeconds.ToString();
        AgyWorkspacesTextBox.Text = string.Join(Environment.NewLine, settings.EffectiveAllowedWorkspaces);
        AgyStatusText.Text = settings.Enabled
            ? $"Antigravity CLI attiva (allowlist: {settings.EffectiveAllowedWorkspaces.Count} workspace, timeout {settings.DefaultTimeoutSeconds}s)."
            : "Antigravity CLI (agy) disattivata (opt-in).";
    }

    private void SaveAgyConfig_Click(object sender, RoutedEventArgs e)
    {
        int timeout = int.TryParse(AgyTimeoutTextBox.Text.Trim(), out int parsed)
            ? parsed
            : AntigravityCliDefaults.DefaultTimeoutSeconds;

        string[] workspaces = AgyWorkspacesTextBox.Text
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        AntigravityCliSettings saved = _antigravityCliService.SaveSettings(new AntigravityCliSettings(
            Enabled: AgyEnabledCheckBox.IsChecked == true,
            ExecutablePath: AgyExecutableTextBox.Text.Trim(),
            AllowedWorkspaces: workspaces,
            DefaultTimeoutSeconds: timeout));

        RefreshAntigravityUiState();
        AgyStatusText.Text = saved.Enabled
            ? $"Configurazione agy salvata ({saved.EffectiveAllowedWorkspaces.Count} workspace in allowlist, timeout {saved.DefaultTimeoutSeconds}s)."
            : "Configurazione agy salvata (disattivata).";
    }

    private async void RunAgyTask_Click(object sender, RoutedEventArgs e)
    {
        string prompt = AgyPromptTextBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(prompt))
        {
            AgyStatusText.Text = "Inserisci un prompt per Antigravity CLI.";
            return;
        }

        AntigravityCliSettings settings = _antigravityCliService.LoadSettings();
        string workspace = settings.EffectiveAllowedWorkspaces.FirstOrDefault() ?? string.Empty;
        string modeText = (AgyModeComboBox.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Content?.ToString() ?? "code";
        AntigravityTaskMode mode = string.Equals(modeText, "ask", StringComparison.OrdinalIgnoreCase)
            ? AntigravityTaskMode.Ask
            : AntigravityTaskMode.Code;

        RunAgyTaskButton.IsEnabled = false;
        AgyStatusText.Text = "Avvio Antigravity CLI in attesa di conferma locale...";
        try
        {
            AntigravityCliResult result = await _antigravityCliService.RunTaskAsync(
                new AntigravityCliRequest(
                    Prompt: prompt,
                    WorkspacePath: workspace,
                    Mode: mode,
                    TriggerSource: "ui"));

            if (result.IsSuccess)
            {
                string preview = string.IsNullOrWhiteSpace(result.Output) ? "(nessun output)" : result.Output;
                AgyStatusText.Text = $"OK ({result.WorkspaceName}, {result.DurationMs} ms{(result.WasTruncated ? ", troncato" : "")}): {preview}";
            }
            else
            {
                AgyStatusText.Text = $"Bloccato/Errore ({result.Outcome}): {result.ErrorMessage}";
            }
        }
        finally
        {
            RunAgyTaskButton.IsEnabled = !_chatService.KillSwitch.IsEngaged;
        }
    }

    private void SetChatInputEnabled(bool enabled)
    {
        bool allow = enabled && !_chatService.KillSwitch.IsEngaged;
        SendButton.IsEnabled = allow;
        NewChatButton.IsEnabled = allow;
        MessageInputBox.IsEnabled = allow;
        TestConnectionButton.IsEnabled = allow;
        VoiceToggleButton.IsEnabled = !_chatService.KillSwitch.IsEngaged;
        RunAgyTaskButton.IsEnabled = !_chatService.KillSwitch.IsEngaged;
        ApplySettingButton.IsEnabled = !_chatService.KillSwitch.IsEngaged;
        UndoSettingButton.IsEnabled = !_chatService.KillSwitch.IsEngaged;
    }

    private void SettingsComboBox_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (SettingsComboBox.SelectedItem is not ReversibleSettingDefinition def)
        {
            return;
        }

        SettingValueComboBox.ItemsSource = def.Options.Select(o => o.Label).ToList();
        SettingValueComboBox.SelectedIndex = 0;
        SettingCurrentState? state = _settingsService.GetCurrentStates().FirstOrDefault(s => s.Definition.Id == def.Id);
        SettingsStatusText.Text = $"{def.DisplayName}: valore attuale '{state?.EffectiveLabel ?? "?"}'.";
    }

    private async void ApplySetting_Click(object sender, RoutedEventArgs e)
    {
        if (SettingsComboBox.SelectedItem is not ReversibleSettingDefinition def ||
            SettingValueComboBox.SelectedItem is not string label)
        {
            return;
        }

        ApplySettingButton.IsEnabled = false;
        try
        {
            SettingsOperationResult result = await _settingsService.ApplyAsync(def.Id, label, "ui");
            SettingsStatusText.Text = $"{result.Outcome}: {result.Message}";
        }
        finally
        {
            ApplySettingButton.IsEnabled = !_chatService.KillSwitch.IsEngaged;
        }
    }

    private async void UndoSetting_Click(object sender, RoutedEventArgs e)
    {
        UndoSettingButton.IsEnabled = false;
        try
        {
            SettingsOperationResult result = await _settingsService.UndoAsync(changeId: null, "ui");
            SettingsStatusText.Text = $"{result.Outcome}: {result.Message}";
        }
        finally
        {
            UndoSettingButton.IsEnabled = !_chatService.KillSwitch.IsEngaged;
        }
    }


    private async void ElevatedStatus_Click(object sender, RoutedEventArgs e) =>
        await RunElevatedUiAsync(ElevatedOperation.GetServiceStatus).ConfigureAwait(true);

    private async void ElevatedRestart_Click(object sender, RoutedEventArgs e) =>
        await RunElevatedUiAsync(ElevatedOperation.RestartService).ConfigureAwait(true);

    private async void ElevatedFlushDns_Click(object sender, RoutedEventArgs e) =>
        await RunElevatedUiAsync(ElevatedOperation.FlushDnsCache).ConfigureAwait(true);

    private async Task RunElevatedUiAsync(ElevatedOperation operation)
    {
        string? serviceId = ElevatedServiceComboBox.SelectedItem is ElevatedServiceDefinition def ? def.Id : null;
        ElevatedStatusButton.IsEnabled = false;
        ElevatedRestartButton.IsEnabled = false;
        ElevatedFlushDnsButton.IsEnabled = false;
        try
        {
            ElevatedOperationResult result = await _elevatedHelperService
                .ExecuteAsync(operation.ToString(), serviceId, "ui")
                .ConfigureAwait(true);
            ElevatedStatusText.Text = $"{result.Outcome}: {result.Message}";
        }
        finally
        {
            bool enabled = !_chatService.KillSwitch.IsEngaged;
            ElevatedStatusButton.IsEnabled = enabled;
            ElevatedRestartButton.IsEnabled = enabled;
            ElevatedFlushDnsButton.IsEnabled = enabled;
        }
    }

    private void UiRefreshWindows_Click(object sender, RoutedEventArgs e)
    {
        UiListWindowsResult result = _uiAutomationService.ListWindows(maxWindows: 30, triggerSource: "ui");
        if (!result.IsSuccess)
        {
            UiAutomationStatusText.Text = $"{result.Outcome}: {result.Message}";
            return;
        }

        List<UiWindowComboItem> items = result.Windows
            .Select(w => new UiWindowComboItem(w.WindowHandle, $"[{w.ProcessName}] {w.Title}"))
            .ToList();
        UiWindowsComboBox.ItemsSource = items;
        if (items.Count > 0)
        {
            UiWindowsComboBox.SelectedIndex = 0;
        }

        UiAutomationStatusText.Text = $"{result.Message}{(result.WasTruncated ? " (troncato)" : string.Empty)}";
    }

    private void UiInspectControls_Click(object sender, RoutedEventArgs e)
    {
        if (UiWindowsComboBox.SelectedItem is not UiWindowComboItem selected)
        {
            UiAutomationStatusText.Text = "Seleziona prima una finestra con 'Aggiorna finestre'.";
            return;
        }

        UiControlTreeResult result = _uiAutomationService.GetWindowControls(selected.WindowHandle, maxDepth: 3, maxNodes: 40, triggerSource: "ui");
        if (!result.IsSuccess)
        {
            UiAutomationStatusText.Text = $"{result.Outcome}: {result.Message}";
            return;
        }

        string sample = string.Join(", ", result.Controls.Take(6).Select(c =>
            string.IsNullOrEmpty(c.AutomationId)
                ? $"{c.ControlType}:{c.Name}"
                : $"{c.ControlType}#{c.AutomationId}"));
        UiAutomationStatusText.Text = $"{result.Message}{(result.WasTruncated ? " (troncato)" : string.Empty)} — {sample}";
    }

    private async Task StartBackgroundServicesIfEnabledAsync()
    {
        try
        {
            BackgroundSupervisorSnapshot snapshot = await _backgroundSupervisor.StartIfEnabledAsync();
            await Dispatcher.InvokeAsync(() => UpdateBackgroundServicesVisuals(snapshot));
        }
        catch
        {
            // Startup errors are already reflected in slot state and metadata audit.
        }
    }

    private void RefreshBackgroundServicesUiState()
    {
        BackgroundServicesSettings s = _backgroundSupervisor.CurrentSettings;
        BgEnabledCheckBox.IsChecked = s.Enabled;
        BgBackendEnabledCheckBox.IsChecked = s.BackendEnabled;
        BgFrontendEnabledCheckBox.IsChecked = s.FrontendEnabled;
        BgBackendPortTextBox.Text = s.BackendPort.ToString(CultureInfo.InvariantCulture);
        BgFrontendPortTextBox.Text = s.FrontendPort.ToString(CultureInfo.InvariantCulture);
        BgStartMinimizedCheckBox.IsChecked = s.StartAppMinimized;
    }

    private async void SaveBgConfig_Click(object sender, RoutedEventArgs e)
    {
        if (!int.TryParse(BgBackendPortTextBox.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int backendPort) ||
            !int.TryParse(BgFrontendPortTextBox.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int frontendPort))
        {
            BgServicesStatusText.Text = "Inserisci porte numeriche valide (1024..65535).";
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

            UpdateBackgroundServicesVisuals(snapshot);
        }
        catch (Exception ex)
        {
            BgServicesStatusText.Text = $"Errore salvataggio servizi background: {ex.Message}";
        }
        finally
        {
            SaveBgConfigButton.IsEnabled = true;
        }
    }

    private async void StartBgServices_Click(object sender, RoutedEventArgs e)
    {
        if (!_backgroundSupervisor.CurrentSettings.Enabled)
        {
            BgServicesStatusText.Text = "Attiva prima la spunta opt-in nella sezione 'Servizi in Background' e clicca 'Salva e Applica'.";
            BackgroundServicesExpander.IsExpanded = true;
            return;
        }

        StartBgServicesButton.IsEnabled = false;
        RestartBgServicesTopButton.IsEnabled = false;
        try
        {
            BackgroundSupervisorSnapshot snapshot = await _backgroundSupervisor.StartAllAsync();
            UpdateBackgroundServicesVisuals(snapshot);
        }
        finally
        {
            StartBgServicesButton.IsEnabled = true;
            RestartBgServicesTopButton.IsEnabled = true;
        }
    }

    private async void StopBgServices_Click(object sender, RoutedEventArgs e)
    {
        StopBgServicesButton.IsEnabled = false;
        try
        {
            BackgroundSupervisorSnapshot snapshot = await _backgroundSupervisor.StopAllAsync("user_stopped");
            UpdateBackgroundServicesVisuals(snapshot);
        }
        finally
        {
            StopBgServicesButton.IsEnabled = true;
        }
    }

    private void OpenDashboard_Click(object sender, RoutedEventArgs e)
    {
        BackgroundSupervisorSnapshot snapshot = _backgroundSupervisor.GetSnapshot();
        Uri? targetUri = null;

        if (snapshot.Frontend.State == BackgroundServiceState.Running)
        {
            string localUrl = _backgroundSupervisor.CurrentSettings.GetFrontendLocalUrl();
            if (Uri.TryCreate(localUrl, UriKind.Absolute, out Uri? localUri) &&
                localUri.IsLoopback &&
                localUri.Scheme == Uri.UriSchemeHttp)
            {
                targetUri = localUri;
            }
        }

        if (targetUri is null)
        {
            StartupEmailSettings emailSettings = _startupEmailConfigStore.LoadSettings();
            if (StartupEmailNotificationService.TryNormalizeDashboardUrl(emailSettings.DashboardUrl, out string remoteUrl, out _) &&
                Uri.TryCreate(remoteUrl, UriKind.Absolute, out Uri? remoteUri) &&
                remoteUri.Scheme == Uri.UriSchemeHttps)
            {
                targetUri = remoteUri;
            }
        }

        if (targetUri is null)
        {
            string fallbackUrl = _backgroundSupervisor.CurrentSettings.GetFrontendLocalUrl();
            if (Uri.TryCreate(fallbackUrl, UriKind.Absolute, out Uri? fallbackUri) &&
                fallbackUri.IsLoopback &&
                fallbackUri.Scheme == Uri.UriSchemeHttp)
            {
                targetUri = fallbackUri;
            }
        }

        if (targetUri is null)
        {
            BgServicesStatusText.Text = "URL dashboard non valido.";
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
            BgServicesStatusText.Text = $"Impossibile aprire il browser su {targetUri.AbsoluteUri}: {ex.Message}";
        }
    }

    private async Task NotifyStartupEmailOnBootAsync()
    {
        try
        {
            StartupEmailSendResult result = await _startupEmailService.NotifyOnAppStartupAsync(
                isAutoStartWithWindows: _startedWithWindows);
            await Dispatcher.InvokeAsync(() =>
            {
                if (result.Outcome is not (StartupEmailOutcome.SkippedDisabled or StartupEmailOutcome.SkippedNotAutoStart))
                {
                    StartupEmailStatusText.Text = result.Message;
                }
            });
        }
        catch
        {
            // Startup email errors must never crash app startup.
        }
    }

    private void RefreshStartupEmailUiState()
    {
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
            StartupEmailPasswordSource.EnvironmentVariable => $"Password SMTP: variabile d'ambiente ({StartupEmailConfigStore.SmtpPasswordEnvVar})",
            StartupEmailPasswordSource.Dpapi => "Password SMTP: cifrata in DPAPI (utente corrente)",
            _ => "Password SMTP: non configurata"
        };

        StartupEmailStatusText.Text =
            $"Opt-in: {(settings.Enabled ? "ATTIVO (solo avvio automatico con Windows)" : "disattivo")} • {passwordLabel}.";
    }

    private void SaveStartupEmailConfig_Click(object sender, RoutedEventArgs e)
    {
        if (!int.TryParse(StartupEmailSmtpPortTextBox.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int smtpPort))
        {
            StartupEmailStatusText.Text = "Inserisci una porta SMTP numerica valida (es. 587).";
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
                StartupEmailStatusText.Text = error ?? "Impostazioni email non valide.";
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
            StartupEmailStatusText.Text = $"Errore salvataggio impostazioni email: {ex.Message}";
        }
    }

    private void ClearStartupEmailPassword_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            _startupEmailConfigStore.ClearPassword();
            StartupEmailPasswordBox.Clear();
            RefreshStartupEmailUiState();
            StartupEmailStatusText.Text += " • Password DPAPI rimossa.";
        }
        catch (Exception ex)
        {
            StartupEmailStatusText.Text = $"Errore rimozione password DPAPI: {ex.Message}";
        }
    }

    private async void SendStartupEmailTest_Click(object sender, RoutedEventArgs e)
    {
        SendStartupEmailTestButton.IsEnabled = false;
        StartupEmailStatusText.Text = "Invio email di test in corso (SMTP TLS)...";
        try
        {
            StartupEmailSendResult result = await _startupEmailService.SendTestEmailAsync();
            StartupEmailStatusText.Text = result.Message;
        }
        finally
        {
            SendStartupEmailTestButton.IsEnabled = true;
        }
    }

    private void UpdateAppStatusPill(bool killSwitchEngaged)
    {
        if (killSwitchEngaged)
        {
            AppStatusPill.Background = StatusRedBgBrush;
            AppStatusPill.BorderBrush = StatusRedBorderBrush;
            AppStatusDot.Fill = StatusRedDotBrush;
            AppStatusText.Text = "App: Kill Switch";
            AppStatusText.Foreground = StatusRedTextBrush;
        }
        else
        {
            AppStatusPill.Background = StatusGreenBgBrush;
            AppStatusPill.BorderBrush = StatusGreenBorderBrush;
            AppStatusDot.Fill = StatusGreenDotBrush;
            AppStatusText.Text = "App: Attiva";
            AppStatusText.Foreground = StatusGreenTextBrush;
        }
    }

    private void UpdateBackgroundServicesVisuals(BackgroundSupervisorSnapshot snapshot)
    {
        ApplyServicePill(
            BackendStatusPill,
            BackendStatusDot,
            BackendStatusText,
            "Backend",
            snapshot.Backend);

        ApplyServicePill(
            FrontendStatusPill,
            FrontendStatusDot,
            FrontendStatusText,
            "Frontend",
            snapshot.Frontend);

        _trayIcon.UpdateBackgroundServicesState(snapshot);

        BgServicesStatusText.Text =
            $"Opt-in: {(snapshot.OptInEnabled ? "ATTIVO" : "disattivo")} • " +
            $"Backend (:{snapshot.Backend.Port}): {FormatServiceStateLabel(snapshot.Backend.State)} ({snapshot.Backend.Summary}, riavvii: {snapshot.Backend.RestartCount}) • " +
            $"Frontend (:{snapshot.Frontend.Port}): {FormatServiceStateLabel(snapshot.Frontend.State)} ({snapshot.Frontend.Summary}, riavvii: {snapshot.Frontend.RestartCount}).";
    }

    private static void ApplyServicePill(
        System.Windows.Controls.Border pill,
        System.Windows.Shapes.Ellipse dot,
        System.Windows.Controls.TextBlock label,
        string name,
        BackgroundServiceStatus status)
    {
        string shortState = FormatServiceStateLabel(status.State);
        label.Text = $"{name} :{status.Port} ({shortState})";
        pill.ToolTip =
            $"{name} — {status.LocalUrl}\n" +
            $"Stato: {shortState}\n" +
            $"PID: {(status.ProcessId?.ToString(CultureInfo.InvariantCulture) ?? "n/a")} • Riavvii: {status.RestartCount}\n" +
            $"{status.Summary}";

        switch (status.State)
        {
            case BackgroundServiceState.Running:
                pill.Background = StatusGreenBgBrush;
                pill.BorderBrush = StatusGreenBorderBrush;
                dot.Fill = StatusGreenDotBrush;
                label.Foreground = StatusGreenTextBrush;
                break;
            case BackgroundServiceState.Starting:
            case BackgroundServiceState.Restarting:
                pill.Background = StatusAmberBgBrush;
                pill.BorderBrush = StatusAmberBorderBrush;
                dot.Fill = StatusAmberDotBrush;
                label.Foreground = StatusAmberTextBrush;
                break;
            case BackgroundServiceState.Crashed:
            case BackgroundServiceState.StoppedByKillSwitch:
                pill.Background = StatusRedBgBrush;
                pill.BorderBrush = StatusRedBorderBrush;
                dot.Fill = StatusRedDotBrush;
                label.Foreground = StatusRedTextBrush;
                break;
            default:
                pill.Background = StatusGrayBgBrush;
                pill.BorderBrush = StatusGrayBorderBrush;
                dot.Fill = StatusRedDotBrush;
                label.Foreground = StatusGrayTextBrush;
                break;
        }
    }

    private static string FormatServiceStateLabel(BackgroundServiceState state) => state switch
    {
        BackgroundServiceState.Running => "Attivo",
        BackgroundServiceState.Starting => "Avvio...",
        BackgroundServiceState.Restarting => "Riavvio...",
        BackgroundServiceState.Crashed => "Errore",
        BackgroundServiceState.StoppedByKillSwitch => "Kill Switch",
        BackgroundServiceState.Stopped => "Fermo",
        _ => "Off"
    };

    private sealed record UiWindowComboItem(long WindowHandle, string DisplayLabel);

    private sealed class WpfConfirmationHandler(Window owner) : IActionConfirmationHandler
    {
        public async Task<bool> ConfirmAsync(ToolConfirmationRequest request, CancellationToken cancellationToken = default)
        {
            return await owner.Dispatcher.InvokeAsync(() =>
            {
                string riskLabel = request.RiskLevel == ToolRiskLevel.DestructiveOrAdmin
                    ? "ALTO RISCHIO (Distruttiva / Admin)"
                    : "Scrittura reversibile";
                string prompt =
                    $"L'agente richiede di eseguire un'azione rischiosa:\n\n" +
                    $"Strumento: {request.ToolName}\n" +
                    $"Livello: {riskLabel}\n" +
                    $"Descrizione: {request.Description}\n" +
                    $"Parametri: {request.ArgumentsPreview}\n\n" +
                    $"Vuoi autorizzare questa operazione?";

                MessageBoxResult choice = MessageBox.Show(
                    owner,
                    prompt,
                    "Grail — Conferma Azione",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning,
                    MessageBoxResult.No);

                return choice == MessageBoxResult.Yes;
            });
        }
    }

    private sealed record ChatMessageViewItem(string RoleLabel, string TimestampText, string Content)
    {
        public static ChatMessageViewItem From(ChatMessage message) => new(
            RoleLabel: message.Role == "user" ? "Tu" : $"Gemini ({message.Model ?? "model"})",
            TimestampText: message.CreatedUtc.ToLocalTime().ToString("HH:mm:ss"),
            Content: message.Content);
    }

    private sealed record AgentLinkReplyViewItem(AgentLinkReply Reply, string HeaderText, string PreviewText)
    {
        public static AgentLinkReplyViewItem From(AgentLinkReply reply)
        {
            string confirmBadge = reply.IsHighRiskOrRequiresConfirmation ? " [conferma locale obbligatoria]" : string.Empty;
            string header = $"[{reply.Kind}] {reply.Title}{confirmBadge} • scade {reply.ExpiresUtc.ToLocalTime():dd/MM HH:mm}";
            string preview = reply.Instruction.Length > 180 ? reply.Instruction[..180] + "..." : reply.Instruction;
            return new AgentLinkReplyViewItem(reply, header, preview);
        }
    }
}
