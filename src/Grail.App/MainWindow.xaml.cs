using System.ComponentModel;
using System.Globalization;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using Grail.App.Native;
using Grail.App.Views;
using Grail.Core.AgentLink;
using Grail.Core.Antigravity;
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

    private readonly GeminiApiKeyStore _keyStore;
    private readonly ChatService _chatService;
    private readonly VoiceSessionService _voiceService;
    private readonly SystemSnapshotService _snapshotService;
    private readonly ReportSyncConfigStore _syncConfigStore;
    private readonly EncryptedReportSyncService _syncService;
    private readonly PeriodicReportBackupScheduler _backupScheduler;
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

        _backupScheduler = new PeriodicReportBackupScheduler(
            _syncService,
            _snapshotService,
            killSwitch,
            _sharedKillSwitch);
        _backupScheduler.BackupCompleted += (_, result) =>
            Dispatcher.BeginInvoke(() =>
            {
                GitHubSyncView.OnPeriodicBackupCompleted(result);
                RefreshAllTopBarStatuses();
            });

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

        ToolRegistry toolRegistry = ToolsCatalog.CreateDefaultRegistry(
            _snapshotService,
            _antigravityCliService,
            _settingsService,
            _elevatedHelperService,
            _uiAutomationService);

        _agentLinkService = new AgentLinkBridgeService(
            new AgentLinkConfigStore(dpapiProtector),
            new HttpAgentLinkTransport(SharedHttpClient),
            policyEngine,
            chatStore,
            activeSecretsProvider: CollectActiveLocalSecrets);
        _agentLinkService.RepliesPolled += (_, pollResult) =>
            Dispatcher.BeginInvoke(() => AgentLinkView.UpdateRepliesUi(pollResult));

        _chatService = new ChatService(
            _keyStore,
            geminiClient,
            chatStore,
            toolRegistry,
            policyEngine: policyEngine);

        _trayIcon = new TrayIconController(
            onToggleWindow: () => Dispatcher.Invoke(ToggleWindowVisibility),
            onToggleKillSwitch: () => Dispatcher.Invoke(ToggleKillSwitch),
            onExit: () => Dispatcher.Invoke(ExitApplication));

        _voiceService = new VoiceSessionService(
            _keyStore,
            chatStore,
            policyEngine,
            toolRegistry,
            new WindowsMicrophoneInput(),
            new WindowsPcmAudioOutput());
        _voiceService.StateChanged += (_, snapshot) =>
            Dispatcher.BeginInvoke(() =>
            {
                ChatView.UpdateVoiceVisuals(snapshot);
                _trayIcon.UpdateMicrophoneState(snapshot.IsMicrophoneActive);
            });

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

        // Collega gli eventi della Topbar e dei controlli di sezione
        TopStatusBar.KillSwitchToggleRequested += (_, _) => ToggleKillSwitch();
        TopStatusBar.HelpGuideRequested += (_, _) => OpenGuideWindow();

        ChatView.Initialize(_keyStore, _chatService, _voiceService, _snapshotService, _syncService);
        ChatView.StatusChanged += (_, _) => RefreshAllStatusesAndViews();
        ChatView.OpenGuidedSettingsRequested += (_, step) => OpenGuidedSettingsStep(step);

        GitHubSyncView.Initialize(_syncService, _snapshotService, _backupScheduler);
        GitHubSyncView.StatusChanged += (_, _) => RefreshAllStatusesAndViews();
        GitHubSyncView.OpenGuidedSettingsRequested += (_, step) => OpenGuidedSettingsStep(step);
        GitHubSyncView.SendErrorToChatRequested += (_, err) => _ = SendErrorToChatAsync(err.SectionName, err.ErrorMessage);

        AgyView.Initialize(_antigravityCliService, killSwitch);
        AgyView.StatusChanged += (_, _) => RefreshAllStatusesAndViews();
        AgyView.OpenGuidedSettingsRequested += (_, step) => OpenGuidedSettingsStep(step);
        AgyView.SendErrorToChatRequested += (_, err) => _ = SendErrorToChatAsync(err.SectionName, err.ErrorMessage);

        AgentLinkView.Initialize(
            _agentLinkService,
            _snapshotService,
            (untrustedPrompt, ct) => _chatService.SendMessageAsync(ChatView.ActiveConversationId, untrustedPrompt, ct));
        AgentLinkView.StatusChanged += (_, _) =>
        {
            UpdateKillSwitchVisuals();
            RefreshAllStatusesAndViews();
        };
        AgentLinkView.GuidanceTurnExecuted += (_, turn) => ChatView.AppendExternalTurn(turn);
        AgentLinkView.OpenGuidedSettingsRequested += (_, step) => OpenGuidedSettingsStep(step);
        AgentLinkView.SendErrorToChatRequested += (_, err) => _ = SendErrorToChatAsync(err.SectionName, err.ErrorMessage);

        WindowsSettingsView.Initialize(
            _settingsService,
            _elevatedHelperService,
            _uiAutomationService,
            _startupManager,
            _backgroundSupervisor,
            killSwitch);

        FrontendView.Initialize(
            _backgroundSupervisor,
            _startupEmailConfigStore,
            _startupEmailService,
            _startupManager);
        FrontendView.BackgroundStateUpdated += (_, bgSnapshot) => UpdateBackgroundServicesVisuals(bgSnapshot);
        FrontendView.SendErrorToChatRequested += (_, err) => _ = SendErrorToChatAsync(err.SectionName, err.ErrorMessage);

        GuidedSettingsView.Initialize(
            _keyStore,
            _chatService,
            _syncService,
            _backupScheduler,
            _antigravityCliService,
            _agentLinkService,
            _backgroundSupervisor);
        GuidedSettingsView.SettingsChanged += (_, _) => RefreshAllStatusesAndViews(syncSectionViews: true);
        GuidedSettingsView.SendErrorToChatRequested += (_, err) => _ = SendErrorToChatAsync(err.SectionName, err.ErrorMessage);

        // Sezione iniziale: Chat Gemini aperta di default
        SelectSection("chat");

        // Avvio servizi automatici opzionali
        _agentLinkService.StartAutoPolling();
        _backupScheduler.RefreshSchedule();
        _ = StartBackgroundServicesIfEnabledAsync();
        if (_startedWithWindows)
        {
            _ = NotifyStartupEmailOnBootAsync();
        }

        UpdateKillSwitchVisuals();
        UpdateBackgroundServicesVisuals(_backgroundSupervisor.GetSnapshot());
        RefreshAllTopBarStatuses();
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
            WindowsSettingsView.SetHotkeysInfo(
                $"Scorciatoie globali parziali (in conflitto con un'altra app): " +
                $"Apri/Nascondi={(reg.ToggleWindowRegistered ? "OK" : "occupata")}, " +
                $"Stop emergenza={(reg.KillSwitchRegistered ? "OK" : "occupata")}.");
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

        DisposeAsyncBestEffort(_backupScheduler, TimeSpan.FromSeconds(2));
        DisposeAsyncBestEffort(_voiceService, TimeSpan.FromSeconds(2));
        DisposeAsyncBestEffort(_agentLinkService, TimeSpan.FromSeconds(2));
        DisposeAsyncBestEffort(_backgroundSupervisor, TimeSpan.FromSeconds(5));
        _backgroundLauncher.Dispose();

        base.OnClosed(e);
    }

    private static void DisposeAsyncBestEffort(IAsyncDisposable disposable, TimeSpan timeout)
    {
        try
        {
            disposable.DisposeAsync().AsTask().Wait(timeout);
        }
        catch
        {
            // Ignore shutdown teardown timeout.
        }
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

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape &&
            (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) == (ModifierKeys.Control | ModifierKeys.Shift))
        {
            e.Handled = true;
            if (_chatService.EngageKillSwitch())
            {
                UpdateKillSwitchVisuals();
                ChatView.SetChatStatus("Stop emergenza attivato (Ctrl+Shift+Esc): Grail è fermo.");
            }
        }
    }

    private void NavSection_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string sectionKey })
        {
            SelectSection(sectionKey);
        }
    }

    private void SelectSection(string sectionKey)
    {
        ChatView.Visibility = sectionKey == "chat" ? Visibility.Visible : Visibility.Collapsed;
        GitHubSyncView.Visibility = sectionKey == "github" ? Visibility.Visible : Visibility.Collapsed;
        AgyView.Visibility = sectionKey == "agy" ? Visibility.Visible : Visibility.Collapsed;
        AgentLinkView.Visibility = sectionKey == "agentlink" ? Visibility.Visible : Visibility.Collapsed;
        WindowsSettingsView.Visibility = sectionKey == "windows" ? Visibility.Visible : Visibility.Collapsed;
        FrontendView.Visibility = sectionKey == "frontend" ? Visibility.Visible : Visibility.Collapsed;
        GuidedSettingsView.Visibility = sectionKey == "settings" ? Visibility.Visible : Visibility.Collapsed;

        ApplyNavButtonState(NavChatButton, sectionKey == "chat");
        ApplyNavButtonState(NavGitHubButton, sectionKey == "github");
        ApplyNavButtonState(NavAgyButton, sectionKey == "agy");
        ApplyNavButtonState(NavAgentLinkButton, sectionKey == "agentlink");
        ApplyNavButtonState(NavWindowsButton, sectionKey == "windows");
        ApplyNavButtonState(NavFrontendButton, sectionKey == "frontend");
        ApplyNavButtonState(NavSettingsButton, sectionKey == "settings");

        if (sectionKey == "settings")
        {
            GuidedSettingsView.RefreshAllFields(prefillDetectedValues: true);
        }
    }

    private void OpenGuidedSettingsStep(string stepKey)
    {
        SelectSection("settings");
        GuidedSettingsView.OpenStep(stepKey);
    }

    private async Task SendErrorToChatAsync(string sectionName, string errorMessage)
    {
        string prompt = GuidedSetupHelper.BuildExplainErrorPrompt(
            sectionName,
            errorMessage,
            CollectActiveLocalSecrets());
        SelectSection("chat");
        await ChatView.AskErrorExplanationAsync(prompt);
    }

    private void RefreshAllStatusesAndViews(bool syncSectionViews = false)
    {
        if (syncSectionViews)
        {
            ChatView.RefreshKeyStatus();
            GitHubSyncView.RefreshUiState();
            AgyView.RefreshUiState();
            AgentLinkView.RefreshUiState();
        }

        RefreshAllTopBarStatuses();
    }

    private static void ApplyNavButtonState(Button button, bool isActive)
    {
        button.Background = isActive ? UiStatusPalette.NavActiveBg : Brushes.Transparent;
        button.BorderBrush = isActive ? UiStatusPalette.NavActiveBorder : Brushes.Transparent;
        button.Foreground = isActive ? UiStatusPalette.NavActiveText : UiStatusPalette.NavInactiveText;
        button.FontWeight = isActive ? FontWeights.SemiBold : FontWeights.Medium;
    }

    private void OpenGuideWindow()
    {
        var guide = new GuideWindow { Owner = this };
        guide.ShowDialog();
    }

    private void ToggleKillSwitch()
    {
        if (_chatService.KillSwitch.IsEngaged)
        {
            _chatService.ResetKillSwitch();
            ChatView.SetChatStatus("Grail ripristinato. Pronto.");
        }
        else
        {
            _chatService.EngageKillSwitch();
            ChatView.SetChatStatus("Stop emergenza attivo: tutte le operazioni sono state interrotte.");
        }

        UpdateKillSwitchVisuals();
    }

    private void UpdateKillSwitchVisuals()
    {
        bool engaged = _chatService.KillSwitch.IsEngaged;
        TopStatusBar.SetKillSwitchState(engaged);
        _trayIcon.UpdateKillSwitchState(engaged);
        ChatView.SetInputEnabled(!engaged);
        AgyView.SetExecutionEnabled(!engaged);
        WindowsSettingsView.SetActionsEnabled(!engaged);
    }

    private void RefreshAllTopBarStatuses()
    {
        UpdateGeminiTopBarStatus();
        UpdateGitHubSyncTopBarStatus();
        UpdateAgyTopBarStatus();
        UpdateAgentLinkTopBarStatus();
        UpdateSidebarStatuses(_backgroundSupervisor.GetSnapshot());
    }

    private void UpdateSidebarStatuses(BackgroundSupervisorSnapshot bgSnapshot)
    {
        ApplySidebarItemStatus(NavChatButton, NavChatDot, NavChatSub, GuidedSetupHelper.EvaluateGeminiStatus(_keyStore));
        ApplySidebarItemStatus(NavGitHubButton, NavGitHubDot, NavGitHubSub, GuidedSetupHelper.EvaluateGitHubSyncStatus(_syncService));
        ApplySidebarItemStatus(NavAgyButton, NavAgyDot, NavAgySub, GuidedSetupHelper.EvaluateAgyStatus(_antigravityCliService));
        ApplySidebarItemStatus(NavAgentLinkButton, NavAgentLinkDot, NavAgentLinkSub, GuidedSetupHelper.EvaluateAgentLinkStatus(_agentLinkService));
        ApplySidebarItemStatus(NavFrontendButton, NavFrontendDot, NavFrontendSub, GuidedSetupHelper.EvaluateFrontendStatus(bgSnapshot));
    }

    private static void ApplySidebarItemStatus(Button button, Ellipse dot, TextBlock subLabel, FeatureStatusReport report)
    {
        subLabel.Text = report.ShortStatusLabel;
        button.ToolTip = $"{report.ShortStatusLabel} — {report.DetailedReason}";
        dot.Fill = report.State switch
        {
            FeatureHealthState.Active => UiStatusPalette.GreenDot,
            FeatureHealthState.Misconfigured => UiStatusPalette.AmberDot,
            FeatureHealthState.NotConfigured => UiStatusPalette.RedDot,
            _ => UiStatusPalette.GrayDot
        };
    }

    private void UpdateGeminiTopBarStatus()
    {
        try
        {
            ApiKeyResolution resolution = _keyStore.ResolveApiKey();
            string model = _keyStore.ResolveModel();
            if (resolution.IsConfigured)
            {
                TopStatusBar.SetGeminiStatus(
                    StatusDotTone.Green,
                    $"Gemini API: pronto.\nModello attivo: {model}.");
            }
            else
            {
                TopStatusBar.SetGeminiStatus(
                    StatusDotTone.Red,
                    "Gemini API: non configurato.\nInserisci la tua chiave API nella sezione Chat Gemini.");
            }
        }
        catch (InvalidOperationException)
        {
            TopStatusBar.SetGeminiStatus(
                StatusDotTone.Red,
                "Gemini API: chiave non leggibile.\nReinserisci la chiave nella sezione Chat Gemini.");
        }
    }

    private void UpdateGitHubSyncTopBarStatus()
    {
        ReportSyncSettings settings = _syncService.GetSettings();
        bool hasToken = _syncService.HasGitHubToken();
        bool hasKek = _syncService.HasRecoveryKek();

        if (settings.Enabled && settings.HasRepositoryTarget && hasToken && hasKek)
        {
            string autoLabel = settings.AutoBackupEnabled
                ? $"Backup automatici attivi ogni {settings.AutoBackupIntervalHours} ore."
                : "Backup automatici disattivati (puoi sincronizzare a mano).";
            TopStatusBar.SetGitHubSyncStatus(
                StatusDotTone.Green,
                $"Sync GitHub: connesso ({settings.Owner}/{settings.Repository}).\n{autoLabel}");
        }
        else if (!settings.Enabled)
        {
            TopStatusBar.SetGitHubSyncStatus(
                StatusDotTone.Red,
                "Sync GitHub: disattivato.\nAbilitalo nella scheda Report GitHub per salvare copie cifrate.");
        }
        else
        {
            TopStatusBar.SetGitHubSyncStatus(
                StatusDotTone.Red,
                "Sync GitHub: configurazione incompleta.\nControlla repository, token e frase segreta nella scheda Report GitHub.");
        }
    }

    private void UpdateAgyTopBarStatus()
    {
        AntigravityCliSettings settings = _antigravityCliService.LoadSettings();
        bool ready = settings.Enabled &&
                     !string.IsNullOrWhiteSpace(settings.ExecutablePath) &&
                     settings.EffectiveAllowedWorkspaces.Count > 0;

        if (ready)
        {
            TopStatusBar.SetAgyStatus(
                StatusDotTone.Green,
                $"AGY CLI: pronto ({settings.EffectiveAllowedWorkspaces.Count} cartelle autorizzate).\nChiede sempre conferma prima di avviarsi.");
        }
        else if (!settings.Enabled)
        {
            TopStatusBar.SetAgyStatus(
                StatusDotTone.Red,
                "AGY CLI: disattivato.\nAbilitalo nella scheda AGY per chiedere codice o domande.");
        }
        else
        {
            TopStatusBar.SetAgyStatus(
                StatusDotTone.Red,
                "AGY CLI: configurazione incompleta.\nIndica il percorso di agy.exe e almeno una cartella autorizzata.");
        }
    }

    private void UpdateAgentLinkTopBarStatus()
    {
        AgentLinkSettings settings = _agentLinkService.GetSettings();
        bool hasKey = false;
        try
        {
            hasKey = _agentLinkService.ResolveApiKey().IsConfigured;
        }
        catch (InvalidOperationException)
        {
            hasKey = false;
        }

        bool ready = settings.Enabled && !string.IsNullOrWhiteSpace(settings.BackendBaseUrl) && hasKey;
        if (ready)
        {
            string mode = settings.AutoPollEnabled
                ? $"controllo automatico ogni {settings.PollIntervalSeconds}s"
                : "controllo manuale";
            TopStatusBar.SetAgentLinkStatus(
                StatusDotTone.Green,
                $"AgentLink / Muse: attivo ({mode}).\nServer: {settings.BackendBaseUrl}");
        }
        else if (!settings.Enabled)
        {
            TopStatusBar.SetAgentLinkStatus(
                StatusDotTone.Red,
                "AgentLink / Muse: disattivato.\nAbilitalo nella scheda Muse / AgentLink.");
        }
        else
        {
            TopStatusBar.SetAgentLinkStatus(
                StatusDotTone.Red,
                "AgentLink / Muse: configurazione incompleta.\nControlla indirizzo server e chiave di accesso.");
        }
    }

    private void UpdateBackgroundServicesVisuals(BackgroundSupervisorSnapshot snapshot)
    {
        TopStatusBar.SetFrontendStatus(
            MapServiceTone(snapshot.Frontend.State),
            BuildServiceTooltip("Frontend (Dashboard)", snapshot.Frontend));

        TopStatusBar.SetBackendStatus(
            MapServiceTone(snapshot.Backend.State),
            BuildServiceTooltip("Backend", snapshot.Backend));

        _trayIcon.UpdateBackgroundServicesState(snapshot);
        FrontendView.UpdateBackgroundStatus(snapshot);
        UpdateSidebarStatuses(snapshot);

        if (snapshot.Backend.State is BackgroundServiceState.Running or BackgroundServiceState.Starting &&
            !string.IsNullOrWhiteSpace(snapshot.Backend.LocalUrl))
        {
            AgentLinkView.PrefillBackendUrlIfEmpty(snapshot.Backend.LocalUrl);
            GuidedSettingsView.PrefillBackendUrlIfEmpty(snapshot.Backend.LocalUrl);
        }
    }

    private static StatusDotTone MapServiceTone(BackgroundServiceState state) => state switch
    {
        BackgroundServiceState.Running => StatusDotTone.Green,
        BackgroundServiceState.Starting or BackgroundServiceState.Restarting => StatusDotTone.Amber,
        _ => StatusDotTone.Red
    };

    private static string BuildServiceTooltip(string name, BackgroundServiceStatus status)
    {
        string stateLabel = status.State switch
        {
            BackgroundServiceState.Running => "Attivo",
            BackgroundServiceState.Starting => "Avvio in corso...",
            BackgroundServiceState.Restarting => "Riavvio automatico...",
            BackgroundServiceState.Crashed => "Errore",
            BackgroundServiceState.StoppedByKillSwitch => "Fermo (stop emergenza)",
            BackgroundServiceState.Stopped => "Fermo",
            _ => "Spento"
        };

        return $"{name}: {stateLabel}\nIndirizzo locale: {status.LocalUrl}\nRiavvii automatici: {status.RestartCount.ToString(CultureInfo.InvariantCulture)}";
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
                    FrontendView.SetStartupEmailStatus(result.Message);
                }
            });
        }
        catch
        {
            // Startup email errors must never crash app startup.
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
            // Ignore read errors while gathering extra secrets.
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
            // Ignore read errors.
        }

        return secrets;
    }

    private sealed class WpfConfirmationHandler(Window owner) : IActionConfirmationHandler
    {
        public async Task<bool> ConfirmAsync(ToolConfirmationRequest request, CancellationToken cancellationToken = default)
        {
            return await owner.Dispatcher.InvokeAsync(() =>
            {
                string riskLabel = request.RiskLevel == ToolRiskLevel.DestructiveOrAdmin
                    ? "Azione sensibile o di sistema"
                    : "Modifica reversibile";
                string prompt =
                    $"Grail chiede il tuo permesso per eseguire questa operazione:\n\n" +
                    $"Operazione: {request.ToolName}\n" +
                    $"Tipo: {riskLabel}\n" +
                    $"Descrizione: {request.Description}\n" +
                    $"Dettagli: {request.ArgumentsPreview}\n\n" +
                    $"Vuoi autorizzare questa operazione?";

                MessageBoxResult choice = MessageBox.Show(
                    owner,
                    prompt,
                    "Grail — Conferma richiesta",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning,
                    MessageBoxResult.No);

                return choice == MessageBoxResult.Yes;
            });
        }
    }
}
