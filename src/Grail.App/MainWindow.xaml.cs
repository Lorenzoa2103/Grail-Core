using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using Grail.App.Native;
using Grail.App.Views;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;
using Grail.Core.Agent;
using Grail.Core.AgentLink;
using Grail.Core.Antigravity;
using Grail.Core.Autonomy;
using Grail.Core.Brain;
using Grail.Core.BrowserCopilot;
using Grail.Core.DelegatedWorker;
using Grail.Core.Chat;
using Grail.Core.Config;
using Grail.Core.Elevated;
using Grail.Core.FileNavigation;
using Grail.Core.Files;
using Grail.Core.Gemini;
using Grail.Core.Groq;
using Grail.Core.Integrations;
using Grail.Core.Maintenance;
using Grail.Core.Mcp;
using Grail.Core.Memory;
using Grail.Core.Observer;
using Grail.Core.OsCopilot;
using Grail.Core.Perception;
using Grail.Core.Policy;
using Grail.Core.Power;
using Grail.Core.Presence;
using Grail.Core.Remote;
using Grail.Core.Settings;
using Grail.Core.Skills;
using Grail.Core.Snapshot;
using Grail.Core.Storage;
using Grail.Core.Sync;
using Grail.Core.Tools;
using Grail.Core.UiAutomation;
using Grail.Core.Vision;
using Grail.Core.Voice;
using Grail.Core.Web;
using Grail.Tools;
using Grail.Tools.Actions;
using Grail.Tools.Audio;
using Grail.Tools.BrowserCopilot;
using Grail.Tools.DelegatedWorker;
using Grail.Tools.Maintenance;
using Grail.Tools.Observer;
using Grail.Tools.OsCopilot;
using Grail.Tools.Perception;
using Grail.Tools.Elevated;
using Grail.Tools.FileNavigation;
using Grail.Tools.Integrations;
using Grail.Tools.Security;
using Grail.Tools.Settings;
using Grail.Tools.Web;
using Grail.Tools.Snapshot;
using Grail.Tools.System;
using Grail.Tools.UiAutomation;
using Grail.Tools.Vision;
using Grail.Tools.Voice;

namespace Grail.App;

public partial class MainWindow : FluentWindow
{
    private static readonly HttpClient SharedHttpClient = new()
    {
        Timeout = TimeSpan.FromSeconds(30)
    };

    private readonly GeminiApiKeyStore _keyStore;
    private readonly GroqApiKeyStore _groqKeyStore;
    private readonly BrainConfigStore _brainConfigStore;
    private readonly MemoryService _memoryService;
    private readonly SkillService _skillService;
    private readonly McpClientService _mcpClientService;
    private readonly ChatService _chatService;
    private readonly VoiceSessionService _voiceService;
    private readonly VoiceReadyCoordinator _voiceReadyCoordinator;
    private readonly CopilotEyesCoordinator _copilotEyesCoordinator;
    private readonly BrowserCopilotService _browserCopilotService;
    private readonly OsCopilotService _osCopilotService;
    private readonly DelegatedWorkerService _delegatedWorkerService;
    private readonly SystemSnapshotService _snapshotService;
    private readonly ReportSyncConfigStore _syncConfigStore;
    private readonly EncryptedReportSyncService _syncService;
    private readonly PeriodicReportBackupScheduler _backupScheduler;
    private readonly BackgroundObserverService _observerService;
    private readonly PerceptionService _perceptionService;
    private readonly SafeAutonomyService _safeAutonomyService;
    private readonly AntigravityCliService _antigravityCliService;
    private readonly ReversibleSettingsService _settingsService;
    private readonly ElevatedHelperClientService _elevatedHelperService;
    private readonly UiAutomationService _uiAutomationService;
    private readonly FileNavigationService _fileNavigationService;
    private readonly SystemPowerService _powerService;
    private readonly AgentLinkBridgeService _agentLinkService;
    private readonly TailscaleService _tailscaleService = new();
    private readonly RustDeskService _rustDeskService;
    private readonly EmailCalendarService _emailCalendarService;
    private readonly TailscaleDirectServer _tailscaleDirectServer;
    private readonly TailscaleRouteCoordinator _tailscaleRouteCoordinator;
    private readonly Pc2ScreenProjectionService _pc2ScreenService;
    private readonly OnlineEndpointsConfigStore _onlineEndpointsStore;
    private readonly OnlineBackendHealthChecker _onlineBackendHealthChecker;
    private readonly DispatcherTimer _onlineHealthTimer;
    private readonly WindowsStartupManager _startupManager;
    private readonly GlobalHotkeyManager _hotkeyManager = new();
    private readonly SharedKillSwitchState _sharedKillSwitch = new();
    private readonly TrayIconController _trayIcon;
    private readonly PresenceConfigStore _presenceStore;
    private readonly FloatingWidgetWindow _floatingWidget;
    private readonly OllamaService _ollamaService;
    private readonly FirstRunConfigStore _firstRunStore = new();

    private HwndSource? _hwndSource;
    private bool _isExplicitExit;
    private bool _rootPaneAutoCollapsed;
    private bool _suppressRootPaneTracking;

    public MainWindow()
    {
        InitializeComponent();
        SystemThemeWatcher.Watch(this, WindowBackdropType.Mica, true);

        var dpapiProtector = new DpapiByteProtector();
        _keyStore = new GeminiApiKeyStore(dpapiProtector);
        _groqKeyStore = new GroqApiKeyStore(dpapiProtector);
        _brainConfigStore = new BrainConfigStore(dpapiProtector);
        var geminiClient = new GeminiClient(SharedHttpClient);
        var groqClient = new GroqClient(SharedHttpClient);
        var openAiClient = new OpenAiCompatibleClient(SharedHttpClient);
        var chatStore = new SqliteChatStore();
        _memoryService = new MemoryService(auditSink: chatStore, extraSecretsProvider: CollectActiveLocalSecrets);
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

        killSwitch.StateChanged += (_, engaged) =>
        {
            _sharedKillSwitch.SetEngaged(engaged);
            if (engaged)
            {
                _ = _delegatedWorkerService?.StopN8nAsync();
            }
        };

        _backupScheduler = new PeriodicReportBackupScheduler(
            _syncService,
            _snapshotService,
            killSwitch,
            _sharedKillSwitch);
        _backupScheduler.BackupCompleted += (_, result) =>
            Dispatcher.BeginInvoke(() =>
            {
                GitHubSyncView.OnPeriodicBackupCompleted(result);
                ReportView.RefreshUiState();
                RefreshAllTopBarStatuses();
            });

        var fileNavConfigStore = new FileNavigationConfigStore();
        _safeAutonomyService = new SafeAutonomyService(
            new AutonomyStore(),
            fileNavConfigStore,
            killSwitch,
            sharedKillSwitch: _sharedKillSwitch,
            auditSink: chatStore,
            extraSecretsProvider: CollectActiveLocalSecrets);

        var policyEngine = new PolicyEngine(killSwitch, new WpfConfirmationHandler(this), _safeAutonomyService);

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

        var uiBackend = new WindowsUiAutomationBackend();
        _uiAutomationService = new UiAutomationService(
            uiBackend,
            policyEngine,
            chatStore,
            sharedKillSwitch: _sharedKillSwitch,
            activeApiKeyProvider: () => _keyStore.ResolveApiKey().ApiKey);

        _fileNavigationService = new FileNavigationService(
            fileNavConfigStore,
            killSwitch,
            new WindowsExplorerLauncher(),
            chatStore,
            _sharedKillSwitch,
            activeSecretProvider: () => _keyStore.ResolveApiKey().ApiKey);

        var quarantineStore = new FileQuarantineStore(killSwitch, sharedKillSwitch: _sharedKillSwitch);
        var fileOperationsService = new FileOperationsService(
            fileNavConfigStore,
            quarantineStore,
            killSwitch,
            chatStore,
            _sharedKillSwitch,
            activeSecretProvider: () => _keyStore.ResolveApiKey().ApiKey,
            canWriteFolder: _safeAutonomyService.CanWriteToPath);

        var webService = new WebService(
            SharedHttpClient,
            killSwitch,
            new WindowsBrowserLauncher(),
            chatStore,
            _sharedKillSwitch);

        var screenVisionService = new ScreenVisionService(
            uiBackend,
            killSwitch,
            brainSettingsProvider: () => _brainConfigStore.LoadSettings(),
            visionAnalyzer: async (pngBytes, prompt, ct) =>
            {
                string? apiKey = _keyStore.ResolveApiKey().ApiKey;
                GeminiChatResult res = await geminiClient.AnalyzeImageAsync(apiKey, pngBytes, "image/png", prompt, cancellationToken: ct).ConfigureAwait(false);
                return res.IsSuccess ? res.ReplyText : null;
            },
            auditSink: chatStore,
            sharedKillSwitch: _sharedKillSwitch,
            sensitiveScreenChecker: () => _copilotEyesCoordinator?.CheckCurrentSensitivity() ?? SensitiveScreenDetection.None);
        screenVisionService.LookingStateChanged += (_, isLooking) =>
            Dispatcher.BeginInvoke(() => TopStatusBar.SetVisionLookingState(isLooking));

        _copilotEyesCoordinator = new CopilotEyesCoordinator(
            new CopilotEyesConfigStore(),
            new WindowsCopilotScreenProbe(uiBackend),
            killSwitch,
            screenVisionService: screenVisionService,
            brainSettingsProvider: () => _brainConfigStore.LoadSettings(),
            sharedKillSwitch: _sharedKillSwitch,
            auditSink: chatStore,
            extraSecretsProvider: CollectActiveLocalSecrets);
        _copilotEyesCoordinator.StateChanged += (_, snapshot) =>
            Dispatcher.BeginInvoke(() => ApplyCopilotEyesSnapshot(snapshot));

        var maintenanceService = new MaintenanceService(
            new WindowsMaintenanceProbe(),
            fileNavConfigStore,
            quarantineStore,
            killSwitch,
            chatStore,
            _sharedKillSwitch);

        _powerService = new SystemPowerService(
            new WindowsSystemPowerBackend(),
            killSwitch,
            chatStore,
            _sharedKillSwitch,
            prepareForSleepAsync: PrepareForSleepAsync,
            notifyResumedAsync: NotifyResumedAsync);

        _mcpClientService = new McpClientService(new McpClientConfigStore(), killSwitch, _sharedKillSwitch, auditSink: chatStore);

        _browserCopilotService = new BrowserCopilotService(
            new BrowserCopilotConfigStore(),
            _mcpClientService,
            new WindowsBrowserCopilotEnvironmentProbe(),
            policyEngine,
            killSwitch,
            sharedKillSwitch: _sharedKillSwitch,
            fileNavConfigStore: fileNavConfigStore,
            memoryService: _memoryService,
            copilotEyesCoordinator: _copilotEyesCoordinator,
            auditSink: chatStore,
            extraSecretsProvider: CollectActiveLocalSecrets);
        _browserCopilotService.StatusChanged += (_, snapshot) =>
            Dispatcher.BeginInvoke(() => ApplyBrowserCopilotSnapshot(snapshot));

        var agentConfigStore = new AgentConfigStore();
        var agentUndoService = new AgentUndoService(killSwitch, _settingsService, auditSink: chatStore);

        _osCopilotService = new OsCopilotService(
            new WindowsOsMediaBackend(),
            new WindowsOsWindowBackend(),
            new WindowsOsFileOpenerBackend(),
            _fileNavigationService,
            fileOperationsService,
            fileNavConfigStore,
            policyEngine,
            killSwitch,
            undoService: agentUndoService,
            safeAutonomyService: _safeAutonomyService,
            sharedKillSwitch: _sharedKillSwitch,
            auditSink: chatStore,
            extraSecretsProvider: CollectActiveLocalSecrets);

        _delegatedWorkerService = new DelegatedWorkerService(
            new DelegatedWorkerConfigStore(),
            new DelegatedWorkerSecretStore(dpapiProtector),
            new WindowsN8nRuntimeManager(),
            SharedHttpClient,
            policyEngine,
            killSwitch,
            sharedKillSwitch: _sharedKillSwitch,
            auditSink: chatStore,
            extraSecretsProvider: CollectActiveLocalSecrets);

        _rustDeskService = new RustDeskService(
            new RustDeskConfigStore(dpapiProtector),
            killSwitch,
            auditStore: chatStore);

        var emailCalendarConfigStore = new EmailCalendarConfigStore();
        var emailCalendarSecretStore = new EmailCalendarSecretStore(dpapiProtector);
        _emailCalendarService = new EmailCalendarService(
            emailCalendarConfigStore,
            emailCalendarSecretStore,
            new MailKitEmailProvider(emailCalendarConfigStore, emailCalendarSecretStore),
            new IcalCalendarProvider(emailCalendarConfigStore, emailCalendarSecretStore, SharedHttpClient),
            killSwitchActive: () => killSwitch.IsEngaged || _sharedKillSwitch.IsEngaged());

        ToolRegistry toolRegistry = ToolsCatalog.CreateDefaultRegistry(
            _snapshotService,
            _antigravityCliService,
            _settingsService,
            _elevatedHelperService,
            _uiAutomationService,
            _fileNavigationService,
            _powerService,
            fileOperationsService,
            webService,
            screenVisionService,
            maintenanceService,
            _copilotEyesCoordinator,
            _browserCopilotService,
            _osCopilotService,
            _delegatedWorkerService,
            _rustDeskService,
            _emailCalendarService);

        var remoteCommandExecutor = new RemoteCommandExecutor(
            toolRegistry,
            policyEngine,
            chatStore,
            autonomyHook: _safeAutonomyService,
            activeSecretsProvider: CollectActiveLocalSecrets,
            remoteChatHandler: HandlePc2RemoteChatAsync);

        _agentLinkService = new AgentLinkBridgeService(
            new AgentLinkConfigStore(dpapiProtector),
            new HttpAgentLinkTransport(SharedHttpClient),
            policyEngine,
            chatStore,
            activeSecretsProvider: CollectActiveLocalSecrets,
            remoteSuspendHandler: async (reply, ct) =>
            {
                // Maintainer terminology: "ibernazione" = suspend (PC sleeps), "standby/sospensione" = lock screen.
                string instruction = reply.Instruction?.Trim() ?? string.Empty;
                PowerAction action =
                    instruction.Contains("lock", StringComparison.OrdinalIgnoreCase)
                        ? PowerAction.Lock
                        : PowerAction.Suspend;
                PowerActionResult res = await _powerService
                    .ExecuteAsync(action, triggerSource: "agentlink", ct)
                    .ConfigureAwait(false);
                return res.IsSuccess;
            },
            remoteCommandExecutor: remoteCommandExecutor);
        _backupScheduler.AttachAgentLinkBridge(_agentLinkService);
        _agentLinkService.RepliesPolled += (_, pollResult) =>
            Dispatcher.BeginInvoke(() => AgentLinkView.UpdateRepliesUi(pollResult));
        _agentLinkService.ChannelStatusChanged += (_, status) =>
            Dispatcher.BeginInvoke(() =>
            {
                AgentLinkView.UpdateChannelStatusUi(status);
                UpdateAgentLinkTopBarStatus();
            });
        _agentLinkService.RemoteCommandExecuted += (_, evt) =>
            Dispatcher.BeginInvoke(() =>
            {
                AgentLinkView.AddRemoteCommandEvent(evt);
                if (string.Equals(evt.ToolName, RemoteCommandExecutor.Pc2KillSwitchCommandName, StringComparison.OrdinalIgnoreCase))
                {
                    UpdateKillSwitchVisuals();
                }
            });

        _pc2ScreenService = new Pc2ScreenProjectionService(
            uiBackend,
            sensitivityChecker: () => _copilotEyesCoordinator.CheckCurrentSensitivity(),
            activeWindowTitleProvider: () => _copilotEyesCoordinator.CurrentSnapshot.RedactedWindowTitle,
            frameUploader: async (payload, ct) =>
            {
                if (_tailscaleDirectServer is not null && _tailscaleDirectServer.IsRunning && _tailscaleDirectServer.IsScreenLeaseActive())
                {
                    _tailscaleDirectServer.StoreDirectScreenFrame(payload);
                    return new AgentLinkOperationResult(true, AgentLinkErrorKind.None, "Direct frame stored in RAM.");
                }

                return await _agentLinkService.UploadPc2ScreenFrameAsync(payload, ct).ConfigureAwait(false);
            },
            credentialsProvider: () => (_agentLinkService.GetSettings().DeviceId, _agentLinkService.ResolveApiKey().ApiKey),
            killSwitch: killSwitch,
            auditStore: chatStore);
        _agentLinkService.ScreenLeaseActiveChanged += (_, active) => _pc2ScreenService.SetViewerLeaseActive(active || (_tailscaleDirectServer?.IsScreenLeaseActive() ?? false));
        _pc2ScreenService.StatusChanged += (_, status) =>
            Dispatcher.BeginInvoke(() => FrontendView.UpdateScreenProjectionStatus(status));

        _tailscaleDirectServer = new TailscaleDirectServer(
            remoteCommandExecutor,
            credentialsProvider: () => (_agentLinkService.GetSettings().DeviceId, _agentLinkService.ResolveApiKey().ApiKey),
            telemetryProvider: () => BuildPc2TelemetryPayload(_agentLinkService.GetSettings()),
            allowedOriginsProvider: () =>
            {
                OnlineEndpointsSettings? eps = _onlineEndpointsStore?.LoadSettings();
                return string.IsNullOrWhiteSpace(eps?.DashboardUrl) ? Array.Empty<string>() : [eps.DashboardUrl];
            },
            screenLeaseChanged: active => _pc2ScreenService.SetViewerLeaseActive(active),
            killSwitch: killSwitch,
            auditStore: chatStore);

        _tailscaleRouteCoordinator = new TailscaleRouteCoordinator(
            _tailscaleService,
            _tailscaleDirectServer,
            new TailscaleDirectConfigStore(),
            isRenderPollingEnabled: () =>
            {
                AgentLinkSettings s = _agentLinkService.GetSettings();
                return s.Enabled && s.AutoPollEnabled && s.HasValidBaseUrl;
            },
            startRenderPolling: () => _agentLinkService.StartAutoPolling(),
            stopRenderPolling: () => _agentLinkService.StopAutoPolling(),
            killSwitch: killSwitch,
            onDirectModeChanged: direct =>
            {
                _pc2ScreenService.SetFastDirectMode(direct);
                if (!direct)
                {
                    _tailscaleDirectServer.ClearDirectScreenFrame();
                }
            },
            auditStore: chatStore);
        _tailscaleRouteCoordinator.StatusChanged += (_, _) => _ = PushPc2TelemetryAsync();
        _rustDeskService.StatusChanged += (_, _) => _ = PushPc2TelemetryAsync();

        _skillService = new SkillService(auditSink: chatStore, extraSecretsProvider: CollectActiveLocalSecrets);
        _skillService.EnsureBuiltInSkills();

        _presenceStore = new PresenceConfigStore();

        _trayIcon = new TrayIconController(
            onToggleWindow: () => Dispatcher.Invoke(ToggleWindowVisibility),
            onToggleKillSwitch: () => Dispatcher.Invoke(ToggleKillSwitch),
            onExit: () => Dispatcher.Invoke(ExitApplication),
            onToggleWidget: () => Dispatcher.Invoke(ToggleFloatingWidget),
            onRunObserverNow: () => _ = _observerService!.RunCheckOnceAsync("tray", forceIfDisabled: true),
            onOpenObserverSettings: () => Dispatcher.Invoke(() =>
            {
                ShowMainWindow();
                OpenGuidedSettingsStep("observer");
            }),
            onToggleVoice: () => Dispatcher.Invoke(() => _voiceReadyCoordinator?.ToggleVoiceChat()),
            onToggleCopilotEyes: () => Dispatcher.Invoke(() =>
                _copilotEyesCoordinator?.SetEnabled(!_copilotEyesCoordinator.Settings.Enabled)));

        var trayNotifier = new TrayObserverNotifier(this, _trayIcon, () => _voiceReadyCoordinator);
        _perceptionService = new PerceptionService(
            new PerceptionStore(),
            new WindowsPerceptionProbe(_emailCalendarService.CalendarProvider),
            killSwitch,
            sharedKillSwitch: _sharedKillSwitch,
            allowedFoldersProvider: () => _fileNavigationService.GetSettings().AllowedFolders,
            windowsNotifier: trayNotifier,
            agentLinkSender: async (title, summary, kind, severity, triggerSource, ct) =>
            {
                AgentLinkOperationResult res = await _agentLinkService.SendRedactedReportSummaryAsync(
                    title: title,
                    summary: summary,
                    kind: kind,
                    severity: severity,
                    triggerSource: triggerSource,
                    cancellationToken: ct).ConfigureAwait(false);
                return res.IsSuccess;
            },
            auditSink: chatStore,
            extraSecretsProvider: CollectActiveLocalSecrets,
            observerSummaryProvider: () => _observerService?.GetState().LastSummary);

        _chatService = new ChatService(
            _keyStore,
            geminiClient,
            chatStore,
            toolRegistry,
            policyEngine: policyEngine,
            groqKeyStore: _groqKeyStore,
            groqClient: groqClient,
            brainConfigStore: _brainConfigStore,
            openAiClient: openAiClient,
            memoryService: _memoryService,
            agentConfigStore: agentConfigStore,
            undoService: agentUndoService,
            sharedKillSwitch: _sharedKillSwitch,
            maintenanceService: maintenanceService,
            skillService: _skillService,
            mcpClientService: _mcpClientService,
            perceptionService: _perceptionService,
            safeAutonomyService: _safeAutonomyService,
            copilotEyesCoordinator: _copilotEyesCoordinator,
            browserCopilotService: _browserCopilotService,
            osCopilotService: _osCopilotService);

        _observerService = new BackgroundObserverService(
            new ObserverStore(),
            new WindowsObserverProbe(),
            killSwitch,
            sharedKillSwitch: _sharedKillSwitch,
            windowsNotifier: trayNotifier,
            agentLinkSender: async (title, summary, severity, triggerSource, ct) =>
            {
                AgentLinkOperationResult res = await _agentLinkService.SendRedactedReportSummaryAsync(
                    title: title,
                    summary: summary,
                    kind: ObserverDefaults.AgentLinkReportKind,
                    severity: severity,
                    triggerSource: triggerSource,
                    cancellationToken: ct).ConfigureAwait(false);
                return res.IsSuccess;
            },
            auditSink: chatStore,
            perceptionBusRouter: _perceptionService.PublishObserverAlertAsync);

        _voiceService = new VoiceSessionService(
            _keyStore,
            chatStore,
            policyEngine,
            toolRegistry,
            new WindowsMicrophoneInput(),
            new WindowsPcmAudioOutput());

        var voiceReadyStore = new VoiceReadyConfigStore();
        VoiceReadySettings initialVoiceSettings = voiceReadyStore.Load();
        var wakeEngine = new CompositeWakeWordEngine(
            [
                new OpenWakeWordProcessEngine(initialVoiceSettings.OpenWakeWordPythonPath, initialVoiceSettings.OpenWakeWordModelPath),
                new WindowsSapiWakeWordEngine(initialVoiceSettings.WakeWordPhrase)
            ],
            initialVoiceSettings.PreferredEngine);
        _voiceReadyCoordinator = new VoiceReadyCoordinator(
            voiceReadyStore,
            new WindowsMicrophoneInput(),
            wakeEngine,
            new WindowsSapiTranscriber(),
            new CompositeTextToSpeech(new PiperTextToSpeech(), new WindowsSapiTextToSpeech()),
            killSwitch,
            commandExecutor: (transcript, ct) => Dispatcher.InvokeAsync(() => ChatView.SendVoiceCommandAsync(transcript, ct)).Task.Unwrap(),
            sharedKillSwitch: _sharedKillSwitch,
            auditSink: chatStore,
            isWindowClosedOrHidden: () => Dispatcher.Invoke(() => !IsVisible || WindowState == WindowState.Minimized),
            toastNotifier: (title, message, isError) => Dispatcher.BeginInvoke(() => _trayIcon.ShowBalloonNotification(title, message, isError)));

        _voiceReadyCoordinator.StateChanged += (_, snapshot) =>
            Dispatcher.BeginInvoke(() => ApplyVoiceReadySnapshot(snapshot));
        _voiceReadyCoordinator.TranscriptReady += (_, transcript) =>
            Dispatcher.BeginInvoke(() => ChatView.ShowVoiceTranscriptPreview(transcript));

        _voiceService.StateChanged += (_, snapshot) =>
            Dispatcher.BeginInvoke(() =>
            {
                bool liveActive = snapshot.State is VoiceSessionState.Connecting or VoiceSessionState.Listening;
                _voiceReadyCoordinator.SetPausedForExternalLiveSession(liveActive);
                ChatView.UpdateVoiceVisuals(snapshot);
                _trayIcon.UpdateMicrophoneState(snapshot.IsMicrophoneActive || _voiceReadyCoordinator.CurrentSnapshot.IsMicrophoneHardwareActive);
            });

        _onlineEndpointsStore = new OnlineEndpointsConfigStore();
        _onlineBackendHealthChecker = new OnlineBackendHealthChecker(SharedHttpClient);
        _onlineHealthTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(60)
        };
        _onlineHealthTimer.Tick += (_, _) =>
        {
            _ = CheckOnlineBackendHealthAsync();
            _ = PushPc2TelemetryAsync();
        };

        _startupManager = new WindowsStartupManager(
            onAudit: (decision, reason) =>
                _chatService.RecordPolicyEvent("windows_startup", ToolRiskLevel.ReversibleWrite, decision, reason));

        _hotkeyManager.ToggleWindowRequested += (_, _) => Dispatcher.Invoke(ToggleWindowVisibility);
        _hotkeyManager.KillSwitchRequested += (_, _) => Dispatcher.Invoke(ToggleKillSwitch);
        _hotkeyManager.ToggleVoiceRequested += (_, _) => Dispatcher.Invoke(() => _voiceReadyCoordinator.ToggleVoiceChat());

        // Collega gli eventi della Topbar e dei controlli di sezione
        TopStatusBar.KillSwitchToggleRequested += (_, _) => ToggleKillSwitch();
        TopStatusBar.HelpGuideRequested += (_, _) => OpenGuideWindow();
        TopStatusBar.SettingsMenuRequested += (_, anchor) => ToggleOriginAwareSettingsMenu(anchor);
        TopStatusBar.VoiceSettingsRequested += (_, _) => OpenGuidedSettingsStep("voice");
        TopStatusBar.CopilotEyesSettingsRequested += (_, _) => OpenGuidedSettingsStep("eyes");
        TopStatusBar.BrowserCopilotSettingsRequested += (_, _) => OpenGuidedSettingsStep("browser");

        ChatView.Initialize(_keyStore, _groqKeyStore, _chatService, _voiceService, _antigravityCliService, _brainConfigStore);
        ChatView.StatusChanged += (_, _) => RefreshAllStatusesAndViews();
        ChatView.ConversationChanged += (_, _) => _floatingWidget?.RefreshIfExpanded();
        ChatView.OpenGuidedSettingsRequested += (_, step) => OpenGuidedSettingsStep(step);
        ChatView.OpenSectionRequested += (_, section) => SelectSection(section);
        ChatView.CaptureReportRequested += (_, _) =>
        {
            SelectSection("report");
            ReportView.StartCaptureReport();
        };
        ChatView.VoiceToggleRequested += (_, _) => _voiceReadyCoordinator.ToggleVoiceChat();
        ChatView.VoiceMuteRequested += (_, _) => _voiceReadyCoordinator.ToggleMute();
        ChatView.VoiceChatModeToggleRequested += (_, _) => _voiceReadyCoordinator.SetVoiceChatMode(!_voiceReadyCoordinator.Settings.VoiceChatModeEnabled);
        ChatView.AssistantReplyReceived += (_, reply) => _ = _voiceReadyCoordinator.HandleChatReplyAsync(reply);

        ReportView.Initialize(_snapshotService, _syncService, _agentLinkService);
        ReportView.StatusChanged += (_, _) => RefreshAllStatusesAndViews();
        ReportView.OpenGuidedSettingsRequested += (_, step) => OpenGuidedSettingsStep(step);
        ReportView.SendErrorToChatRequested += (_, err) => _ = SendErrorToChatAsync(err.SectionName, err.ErrorMessage);
        ReportView.BackToGitHubRequested += (_, _) => SelectSection("github");

        GitHubSyncView.Initialize(_syncService, _snapshotService, _backupScheduler);
        GitHubSyncView.StatusChanged += (_, _) => RefreshAllStatusesAndViews();
        GitHubSyncView.OpenGuidedSettingsRequested += (_, step) => OpenGuidedSettingsStep(step);
        GitHubSyncView.OpenReportSectionRequested += (_, _) =>
        {
            SelectSection("report");
            ReportView.SetBackToGitHubVisible(true);
        };
        GitHubSyncView.SendErrorToChatRequested += (_, err) => _ = SendErrorToChatAsync(err.SectionName, err.ErrorMessage);

        AgyView.Initialize(_antigravityCliService, killSwitch);
        AgyView.StatusChanged += (_, _) => RefreshAllStatusesAndViews();
        AgyView.OpenGuidedSettingsRequested += (_, step) => OpenGuidedSettingsStep(step);
        AgyView.SendErrorToChatRequested += (_, err) => _ = SendErrorToChatAsync(err.SectionName, err.ErrorMessage);

        AgentLinkView.Initialize(
            _agentLinkService,
            _snapshotService,
            (untrustedPrompt, ct) => _chatService.SendMessageAsync(ChatView.ActiveConversationId, untrustedPrompt, ct),
            _syncService);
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
            killSwitch,
            _osCopilotService);

        RustDeskView.Initialize(_rustDeskService);
        RustDeskView.StatusChanged += (_, _) => RefreshAllStatusesAndViews(syncSectionViews: false);
        RustDeskView.OpenGuidedSettingsRequested += (_, step) => OpenGuidedSettingsStep(step);

        FrontendView.Initialize(
            _onlineEndpointsStore,
            _agentLinkService,
            CheckOnlineBackendHealthAsync,
            _pc2ScreenService,
            _tailscaleService);
        FrontendView.OnlineEndpointsChanged += (_, _) =>
        {
            RefreshAllStatusesAndViews(syncSectionViews: true);
            BriefingView.RefreshUi();
            _ = CheckOnlineBackendHealthAsync();
            _ = PushPc2TelemetryAsync();
        };
        FrontendView.Pc2StateChanged += (_, _) => _ = PushPc2TelemetryAsync();
        FrontendView.SendErrorToChatRequested += (_, err) => _ = SendErrorToChatAsync(err.SectionName, err.ErrorMessage);

        _safeAutonomyService.AttachHandlers(
            setObserverEnabled: enabled =>
            {
                ObserverSettings current = _observerService.GetSettings();
                _observerService.UpdateSettings(current with { Enabled = enabled }, "chat");
                return true;
            },
            setSilenceUntil: (enabled, untilUtc) =>
            {
                PerceptionSettings current = _perceptionService.GetSettings();
                if (!enabled)
                {
                    _perceptionService.UpdateSettings(current with { QuietHoursEnabled = false }, "chat");
                    return true;
                }

                DateTimeOffset nowLocal = DateTimeOffset.Now;
                DateTimeOffset endLocal = (untilUtc ?? nowLocal.AddHours(10)).ToLocalTime();
                _perceptionService.UpdateSettings(current with
                {
                    QuietHoursEnabled = true,
                    QuietStartHour = nowLocal.Hour,
                    QuietStartMinute = nowLocal.Minute,
                    QuietEndHour = endLocal.Hour,
                    QuietEndMinute = endLocal.Minute
                }, "chat");
                return true;
            },
            addAllowedFolder: folderPath =>
            {
                _fileNavigationService.AddAllowedFolder(folderPath);
                return true;
            },
            diagnosticsProbe: CollectDiagnosticsSnapshotAsync);

        _ollamaService = new OllamaService(_brainConfigStore, killSwitch, _sharedKillSwitch);
        GuidedSettingsView.Initialize(
            _keyStore,
            _groqKeyStore,
            _chatService,
            _syncService,
            _backupScheduler,
            _antigravityCliService,
            _agentLinkService,
            _onlineEndpointsStore,
            _fileNavigationService,
            new WindowsWakeOnLanInspector(),
            _observerService,
            _presenceStore,
            _brainConfigStore,
            _memoryService,
            _skillService,
            _mcpClientService,
            _perceptionService,
            _safeAutonomyService,
            _voiceReadyCoordinator,
            _voiceService,
            _copilotEyesCoordinator,
            _browserCopilotService,
            _delegatedWorkerService,
            _rustDeskService,
            _tailscaleService,
            _tailscaleRouteCoordinator,
            _ollamaService,
            _firstRunStore,
            _emailCalendarService);
        BriefingView.Initialize(_perceptionService, _emailCalendarService);
        BriefingView.OpenIntegrationsRequested += (_, _) =>
        {
            SelectSection("settings");
            GuidedSettingsView.OpenStep("integrations");
        };
        GuidedSettingsView.OpenMainSectionRequested += (_, section) => SelectSection(section);
        GuidedSettingsView.OpenOnboardingRequested += (_, _) => ShowFirstRunWizard(force: true);
        GuidedSettingsView.SettingsChanged += (_, _) =>
        {
            ApplyPresenceSettings();
            SyncOnlineHealthTimer();
            RefreshAllStatusesAndViews(syncSectionViews: true);
            _ = CheckOnlineBackendHealthAsync();
        };
        GuidedSettingsView.SendErrorToChatRequested += (_, err) => _ = SendErrorToChatAsync(err.SectionName, err.ErrorMessage);

        // Precompila URL backend online se AgentLink è ancora vuoto
        string resolvedOnlineBackend = _onlineEndpointsStore.ResolveBackendUrl(_agentLinkService.GetSettings().BackendBaseUrl);
        AgentLinkView.PrefillBackendUrlIfEmpty(resolvedOnlineBackend);
        GuidedSettingsView.PrefillBackendUrlIfEmpty(resolvedOnlineBackend);

        // Sezione iniziale: Grail Chat aperta di default
        SelectSection("chat");

        // fix-4: ascolto Muse sempre attivo all'avvio da configurazione salvata,
        // anche con Tailscale diretto attivo. Prima il reconcile spegneva il
        // polling Render e lo stato restava arancione finché l'utente non
        // disattivava e riattivava il collegamento a mano.
        _agentLinkService.StartAutoPolling();
        if (_tailscaleRouteCoordinator.GetSettings().Enabled)
        {
            _ = _tailscaleRouteCoordinator.ReconcileAsync();
        }
        if (_rustDeskService.GetSettings().Enabled)
        {
            _ = _rustDeskService.CheckStatusAsync();
        }
        _backupScheduler.RefreshSchedule();
        _observerService.Start(runInitialCheck: true, initialDelay: TimeSpan.FromSeconds(5));
        _perceptionService.Start();
        SyncOnlineHealthTimer();
        _ = _powerService.NotifyResumedIfWasSleepingAsync();

        // Widget volante JARVIS (orbe + mini-chat collegata alla stessa Grail Chat)
        _floatingWidget = new FloatingWidgetWindow(_chatService, () => ChatView.ActiveConversationId);
        _floatingWidget.PositionChanged += (_, pos) =>
        {
            try
            {
                PresenceSettings current = _presenceStore.LoadSettings();
                _presenceStore.SaveSettings(current with { WidgetLeft = pos.Left, WidgetTop = pos.Top });
            }
            catch
            {
                // Ignore transient position persistence errors.
            }
        };
        _floatingWidget.OpenFullWindowRequested += (_, _) =>
        {
            ShowMainWindow();
            SelectSection("chat");
        };
        _floatingWidget.HideWidgetRequested += (_, _) => SetFloatingWidgetEnabled(false);
        _floatingWidget.VoiceToggleRequested += (_, _) => _voiceReadyCoordinator.ToggleVoiceChat();
        _floatingWidget.ConversationSelected += (_, convId) => ChatView.SelectConversation(convId);
        _floatingWidget.NewConversationRequested += (_, _) => ChatView.CreateNewConversation();
        _floatingWidget.OpenSectionRequested += (_, section) =>
        {
            ShowMainWindow();
            SelectSection(section);
        };
        _floatingWidget.CaptureReportRequested += (_, _) =>
        {
            ShowMainWindow();
            SelectSection("report");
            ReportView.StartCaptureReport();
        };
        _floatingWidget.TurnCompleted += (_, turn) =>
        {
            ChatView.AppendExternalTurn(turn);
            RefreshAllStatusesAndViews();
            if (turn.AssistantMessage is not null && !string.IsNullOrWhiteSpace(turn.AssistantMessage.Content))
            {
                _ = _voiceReadyCoordinator.HandleChatReplyAsync(turn.AssistantMessage.Content);
            }
        };

        UpdateKillSwitchVisuals();
        ApplyPresenceSettings();
        RefreshAllTopBarStatuses();
        ApplyVoiceReadySnapshot(_voiceReadyCoordinator.InitializeIfEnabled());
        ApplyCopilotEyesSnapshot(_copilotEyesCoordinator.InitializeIfEnabled());
        ApplyBrowserCopilotSnapshot(_browserCopilotService.GetStatusSnapshot());
        _ = CheckOnlineBackendHealthAsync();
        _ = InitializePc2StatusAsync();
        _ = _delegatedWorkerService.AutoStartIfConfiguredAsync();

        if (System.Windows.Application.Current is not null)
        {
            System.Windows.Application.Current.SessionEnding += (_, _) => { _isExplicitExit = true; };
        }
        ContentRendered += (_, _) => ShowFirstRunWizard(force: false);
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        nint handle = new WindowInteropHelper(this).Handle;
        _hwndSource = HwndSource.FromHwnd(handle);
        _hwndSource?.AddHook(WndProcHook);

        HotkeyRegistrationSummary reg = _hotkeyManager.Register(handle);
        if (!reg.ToggleWindowRegistered || !reg.KillSwitchRegistered || !reg.ToggleVoiceRegistered)
        {
            WindowsSettingsView.SetHotkeysInfo(
                $"Scorciatoie globali parziali (in conflitto con un'altra app): " +
                $"Apri/Nascondi={(reg.ToggleWindowRegistered ? "OK" : "occupata")}, " +
                $"Stop emergenza={(reg.KillSwitchRegistered ? "OK" : "occupata")}, " +
                $"Voce={(reg.ToggleVoiceRegistered ? "OK" : "occupata")}.");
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
        _onlineHealthTimer.Stop();
        _hwndSource?.RemoveHook(WndProcHook);
        _hotkeyManager.Dispose();
        _floatingWidget.ForceClose();
        _trayIcon.Dispose();

        DisposeAllServicesCleanly();

        base.OnClosed(e);
    }

    private void SyncOnlineHealthTimer()
    {
        bool needsOnline = _agentLinkService.GetSettings().Enabled ||
            !string.IsNullOrWhiteSpace(_onlineEndpointsStore.ResolveDashboardUrl());
        if (needsOnline && !_onlineHealthTimer.IsEnabled)
        {
            _onlineHealthTimer.Start();
        }
        else if (!needsOnline && _onlineHealthTimer.IsEnabled)
        {
            _onlineHealthTimer.Stop();
        }
    }

    private void ShowFirstRunWizard(bool force)
    {
        if (!force)
        {
            if (!IsVisible || _firstRunStore.Load().Completed)
            {
                return;
            }

            FeatureStatusReport chat = GuidedSetupHelper.EvaluateGrailChatStatus(_keyStore, _groqKeyStore, _brainConfigStore);
            if (chat.State == FeatureHealthState.Active)
            {
                FirstRunState cur = _firstRunStore.Load();
                _firstRunStore.Save(cur with { Completed = true, CompletedUtc = DateTimeOffset.UtcNow });
                return;
            }
        }

        try
        {
            var wizard = new FirstRunWizardWindow(_keyStore, _groqKeyStore, _ollamaService, _firstRunStore)
            {
                Owner = IsVisible ? this : null
            };
            wizard.ShowDialog();
            if (wizard.SettingsUpdated)
            {
                RefreshAllStatusesAndViews(syncSectionViews: true);
            }
            if (wizard.ShouldOpenDependencies)
            {
                OpenGuidedSettingsStep("deps");
            }
        }
        catch (Exception ex)
        {
            App.LogCrash(ex);
        }
    }

    private void DisposeAllServicesCleanly()
    {
        IAsyncDisposable[] asyncServices =
        [
            _observerService,
            _perceptionService,
            _backupScheduler,
            _copilotEyesCoordinator,
            _voiceReadyCoordinator,
            _voiceService,
            _agentLinkService,
            _pc2ScreenService,
            _delegatedWorkerService,
            _tailscaleRouteCoordinator,
            _rustDeskService,
            _mcpClientService
        ];

        try
        {
            // Run teardown off the WPF UI thread in parallel with a bounded timeout so no service
            // deadlocks on SynchronizationContext or leaves orphan child processes (node/python/kestrel).
            Task shutdownTask = Task.Run(async () =>
            {
                var tasks = asyncServices.Select(async svc =>
                {
                    try { await svc.DisposeAsync().ConfigureAwait(false); } catch { }
                }).ToList();
                tasks.Add(Task.Run(async () =>
                {
                    try { await _browserCopilotService.DisconnectAsync().ConfigureAwait(false); } catch { }
                }));
                await Task.WhenAll(tasks).ConfigureAwait(false);
            });
            shutdownTask.Wait(TimeSpan.FromSeconds(5));
        }
        catch
        {
            // Ignore shutdown teardown timeout.
        }

        try { _browserCopilotService.Dispose(); } catch { }
    }

    private nint WndProcHook(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        const int WmPowerBroadcast = 0x0218;
        const nint PbtApmResumeSuspend = 0x0007;
        const nint PbtApmResumeAutomatic = 0x0012;

        if (_hotkeyManager.TryHandleMessage(msg, wParam))
        {
            handled = true;
        }
        else if (msg == WmPowerBroadcast && (wParam == PbtApmResumeSuspend || wParam == PbtApmResumeAutomatic))
        {
            _ = _powerService.NotifyResumedAsync("power_resume");
        }

        return 0;
    }

    private async Task<PreSuspendReportResult> PrepareForSleepAsync(PowerAction action, string triggerSource, CancellationToken cancellationToken)
    {
        string prepTrigger = $"pre_{SystemPowerService.ToActionName(action)}";
        bool snapshotSaved = false;
        bool reportSynced = false;
        bool backendNotified = false;
        string? snapshotId = null;

        try
        {
            SnapshotGenerationResult snap = await _snapshotService
                .CaptureAndSaveAsync(triggerSource: prepTrigger, cancellationToken: cancellationToken)
                .ConfigureAwait(false);
            snapshotSaved = snap.IsSuccess;
            snapshotId = snap.SnapshotId;
        }
        catch
        {
            snapshotSaved = false;
        }

        if (snapshotSaved && _syncService.GetSettings().Enabled)
        {
            try
            {
                SyncUploadOperationResult sync = await _syncService
                    .EnqueueAndSyncSnapshotAsync(_snapshotService, snapshotId: snapshotId, triggerSource: prepTrigger, cancellationToken: cancellationToken)
                    .ConfigureAwait(false);
                reportSynced = sync.IsSuccess;
            }
            catch
            {
                reportSynced = false;
            }
        }

        if (_agentLinkService.GetSettings().Enabled)
        {
            if (snapshotSaved)
            {
                try
                {
                    BackendReportEncryptionResult backendEnc = await _syncService
                        .TryEncryptSnapshotForBackendAsync(_snapshotService, snapshotId, cancellationToken)
                        .ConfigureAwait(false);
                    if (backendEnc.IsReady && backendEnc.Envelope is not null)
                    {
                        await _agentLinkService
                            .SendEncryptedReportAsync(backendEnc.Envelope, triggerSource: prepTrigger, cancellationToken: cancellationToken)
                            .ConfigureAwait(false);
                    }
                }
                catch
                {
                    // Best-effort dashboard upload before sleep.
                }
            }

            try
            {
                string stateLabel = action == PowerAction.Hibernate ? "hibernate" : "standby";
                int? seq = null;
                string? chainPrefix = null;
                IReadOnlyList<SnapshotChainEntry> chain = await _snapshotService
                    .GetChainEntriesAsync(cancellationToken)
                    .ConfigureAwait(false);
                if (chain.Count > 0)
                {
                    seq = chain[^1].Sequence;
                    chainPrefix = chain[^1].ChainHash.Length > 16 ? chain[^1].ChainHash[..16] : chain[^1].ChainHash;
                }

                string summary =
                    $"Transizione intenzionale in {stateLabel} (origine: {triggerSource}). " +
                    $"Snapshot: {(snapshotSaved ? "salvato" : "non salvato")}, sync cifrata: {(reportSynced ? "inviata" : "non attiva o in coda")}.";
                AgentLinkOperationResult notify = await _agentLinkService
                    .SendRedactedReportSummaryAsync(
                        title: action == PowerAction.Hibernate ? "PC in ibernazione" : "PC in standby",
                        summary: summary,
                        kind: "power_state",
                        severity: "info",
                        reportSequence: seq,
                        chainHash: chainPrefix,
                        triggerSource: prepTrigger,
                        cancellationToken: cancellationToken)
                    .ConfigureAwait(false);
                backendNotified = notify.IsSuccess;
            }
            catch
            {
                backendNotified = false;
            }
        }

        return new PreSuspendReportResult(snapshotSaved, reportSynced, backendNotified, snapshotId);
    }

    private async Task<bool> NotifyResumedAsync(PowerStateRecord? previousState, CancellationToken cancellationToken)
    {
        bool notified = false;
        if (_agentLinkService.GetSettings().Enabled)
        {
            try
            {
                string summary = previousState is not null
                    ? $"PC tornato online dopo {previousState.State} (registrato {previousState.TimestampUtc:O}, origine: {previousState.TriggerSource})."
                    : "PC tornato online dopo risveglio di sistema.";
                AgentLinkOperationResult res = await _agentLinkService
                    .SendRedactedReportSummaryAsync(
                        title: "PC tornato online",
                        summary: summary,
                        kind: "power_state",
                        severity: "info",
                        triggerSource: "power_resume",
                        cancellationToken: cancellationToken)
                    .ConfigureAwait(false);
                notified = res.IsSuccess;
            }
            catch
            {
                notified = false;
            }
        }

        await Dispatcher.BeginInvoke(() =>
        {
            RefreshAllTopBarStatuses();
            _ = CheckOnlineBackendHealthAsync();
        });

        return notified;
    }

    private void ToggleWindowVisibility()
    {
        if (IsVisible && WindowState != WindowState.Minimized)
        {
            Hide();
            return;
        }

        ShowMainWindow();
    }

    private void ShowMainWindow()
    {
        _floatingWidget?.CollapseIfExpanded();
        Show();
        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        Activate();
    }

    private void ApplyPresenceSettings()
    {
        PresenceSettings settings = _presenceStore.LoadSettings();
        _floatingWidget.ApplySettings(settings);
        _trayIcon.UpdateWidgetState(settings.WidgetEnabled);
    }

    private void ToggleFloatingWidget()
    {
        PresenceSettings current = _presenceStore.LoadSettings();
        SetFloatingWidgetEnabled(!current.WidgetEnabled);
    }

    private void SetFloatingWidgetEnabled(bool enabled)
    {
        PresenceSettings current = _presenceStore.LoadSettings();
        PresenceSettings saved = _presenceStore.SaveSettings(current with { WidgetEnabled = enabled });
        _floatingWidget.ApplySettings(saved);
        _trayIcon.UpdateWidgetState(saved.WidgetEnabled);
        if (GuidedSettingsView.Visibility == Visibility.Visible)
        {
            GuidedSettingsView.RefreshAllFields();
        }

        UpdateSidebarStatuses();
    }

    private void ExitApplication()
    {
        _isExplicitExit = true;
        Close();
        Application.Current.Shutdown();
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && SettingsOriginOverlay.Visibility == Visibility.Visible)
        {
            e.Handled = true;
            CloseOriginAwareSettingsMenu();
            return;
        }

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

    private void RootNavigation_Navigating(NavigationView sender, NavigatingCancelEventArgs args)
    {
        args.Cancel = true;
    }

    private void RootNavigation_PaneChanged(NavigationView sender, RoutedEventArgs args)
    {
        if (!_suppressRootPaneTracking)
        {
            _rootPaneAutoCollapsed = !sender.IsPaneOpen;
        }
    }

    private void MainWindow_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        bool shouldCollapse = e.NewSize.Width < 960;
        if (shouldCollapse == _rootPaneAutoCollapsed)
        {
            return;
        }

        if (shouldCollapse || e.NewSize.Width >= 1060)
        {
            _rootPaneAutoCollapsed = shouldCollapse;
            _suppressRootPaneTracking = true;
            RootNavigation.IsPaneOpen = !shouldCollapse;
            _suppressRootPaneTracking = false;
        }
    }

    private void NavItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string sectionKey })
        {
            CloseOriginAwareSettingsMenu(immediate: true);
            SelectSection(sectionKey);
        }
    }

    private void NavSettingsItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement anchor)
        {
            ToggleOriginAwareSettingsMenu(anchor);
        }
    }

    private void ToggleOriginAwareSettingsMenu(FrameworkElement anchor)
    {
        if (SettingsOriginOverlay.Visibility == Visibility.Visible)
        {
            CloseOriginAwareSettingsMenu();
            return;
        }

        OpenOriginAwareSettingsMenu(anchor);
    }

    private void OpenOriginAwareSettingsMenu(FrameworkElement anchor)
    {
        UpdateThemeSelectorButtons();
        SettingsOriginOverlay.Visibility = Visibility.Visible;
        SettingsMenuCard.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));

        double hostWidth = Math.Max(RootHostGrid.ActualWidth, Width);
        double hostHeight = Math.Max(RootHostGrid.ActualHeight, Height);
        double cardWidth = Math.Min(292, Math.Max(220, hostWidth - 24));
        SettingsMenuCard.Width = cardWidth;
        SettingsMenuCard.MaxHeight = Math.Max(280, hostHeight - 64);
        double cardHeight = Math.Min(SettingsMenuCard.MaxHeight, Math.Max(SettingsMenuCard.DesiredSize.Height, 290));

        Point origin = anchor.TransformToAncestor(RootHostGrid).Transform(new Point(0, 0));
        bool fromRight = origin.X > hostWidth * 0.5;
        bool fromBottom = origin.Y > hostHeight * 0.5;

        double left = fromRight
            ? origin.X + anchor.ActualWidth - cardWidth
            : origin.X;
        double top = fromBottom
            ? origin.Y - cardHeight - 8
            : origin.Y + anchor.ActualHeight + 8;

        left = Math.Clamp(left, 12, Math.Max(12, hostWidth - cardWidth - 12));
        top = Math.Clamp(top, 40, Math.Max(40, hostHeight - cardHeight - 12));

        Canvas.SetLeft(SettingsMenuCard, left);
        Canvas.SetTop(SettingsMenuCard, top);

        // Origin-aware pivot: animation scales out from the exact corner near the invoking button.
        SettingsMenuCard.RenderTransformOrigin = new Point(fromRight ? 1.0 : 0.0, fromBottom ? 1.0 : 0.0);

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var scaleDuration = TimeSpan.FromMilliseconds(210);
        var fadeDuration = TimeSpan.FromMilliseconds(170);

        SettingsMenuScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.84, 1.0, scaleDuration) { EasingFunction = ease });
        SettingsMenuScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.84, 1.0, scaleDuration) { EasingFunction = ease });
        SettingsMenuTranslate.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(fromBottom ? 10 : -10, 0, scaleDuration) { EasingFunction = ease });
        SettingsMenuCard.BeginAnimation(OpacityProperty, new DoubleAnimation(0.0, 1.0, fadeDuration) { EasingFunction = ease });
    }

    private void CloseOriginAwareSettingsMenu(bool immediate = false)
    {
        if (SettingsOriginOverlay.Visibility != Visibility.Visible)
        {
            return;
        }

        if (immediate)
        {
            SettingsOriginOverlay.Visibility = Visibility.Collapsed;
            return;
        }

        var ease = new CubicEase { EasingMode = EasingMode.EaseIn };
        var duration = TimeSpan.FromMilliseconds(130);
        var fade = new DoubleAnimation(1.0, 0.0, duration) { EasingFunction = ease };
        fade.Completed += (_, _) => SettingsOriginOverlay.Visibility = Visibility.Collapsed;

        SettingsMenuScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1.0, 0.90, duration) { EasingFunction = ease });
        SettingsMenuScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1.0, 0.90, duration) { EasingFunction = ease });
        SettingsMenuCard.BeginAnimation(OpacityProperty, fade);
    }

    private void SettingsOriginOverlay_MouseDown(object sender, MouseButtonEventArgs e) =>
        CloseOriginAwareSettingsMenu();

    private void SettingsMenuCard_MouseDown(object sender, MouseButtonEventArgs e) =>
        e.Handled = true;

    private void OriginMenuStep_Click(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button { Tag: string stepKey })
        {
            CloseOriginAwareSettingsMenu(immediate: true);
            OpenGuidedSettingsStep(stepKey);
        }
    }

    private void OriginMenuOpenAll_Click(object sender, RoutedEventArgs e)
    {
        CloseOriginAwareSettingsMenu(immediate: true);
        SelectSection("settings");
    }

    private void ThemeSystem_Click(object sender, RoutedEventArgs e)
    {
        App.ApplyThemePreference(App.ThemePreference.System);
        UpdateThemeSelectorButtons();
    }

    private void ThemeLight_Click(object sender, RoutedEventArgs e)
    {
        App.ApplyThemePreference(App.ThemePreference.Light);
        UpdateThemeSelectorButtons();
    }

    private void ThemeDark_Click(object sender, RoutedEventArgs e)
    {
        App.ApplyThemePreference(App.ThemePreference.Dark);
        UpdateThemeSelectorButtons();
    }

    private void UpdateThemeSelectorButtons()
    {
        ThemeSystemButton.Appearance = App.CurrentThemePreference == App.ThemePreference.System ? ControlAppearance.Primary : ControlAppearance.Secondary;
        ThemeLightButton.Appearance = App.CurrentThemePreference == App.ThemePreference.Light ? ControlAppearance.Primary : ControlAppearance.Secondary;
        ThemeDarkButton.Appearance = App.CurrentThemePreference == App.ThemePreference.Dark ? ControlAppearance.Primary : ControlAppearance.Secondary;
    }

    private void SelectSection(string sectionKey)
    {
        // The Report back button is contextual: only the Backup GitHub path turns it
        // on, after this selection. Every other navigation starts without it.
        ReportView.SetBackToGitHubVisible(false);
        ChatView.Visibility = sectionKey == "chat" ? Visibility.Visible : Visibility.Collapsed;
        ReportView.Visibility = sectionKey == "report" ? Visibility.Visible : Visibility.Collapsed;
        BriefingView.Visibility = sectionKey == "briefing" ? Visibility.Visible : Visibility.Collapsed;
        GitHubSyncView.Visibility = sectionKey == "github" ? Visibility.Visible : Visibility.Collapsed;
        AgyView.Visibility = sectionKey == "agy" ? Visibility.Visible : Visibility.Collapsed;
        AgentLinkView.Visibility = sectionKey == "agentlink" ? Visibility.Visible : Visibility.Collapsed;
        RustDeskView.Visibility = sectionKey == "rustdesk" ? Visibility.Visible : Visibility.Collapsed;
        WindowsSettingsView.Visibility = sectionKey == "windows" ? Visibility.Visible : Visibility.Collapsed;
        FrontendView.Visibility = sectionKey == "frontend" ? Visibility.Visible : Visibility.Collapsed;
        GuidedSettingsView.Visibility = sectionKey == "settings" ? Visibility.Visible : Visibility.Collapsed;

        NavChatItem.IsActive = sectionKey == "chat";
        NavReportItem.IsActive = sectionKey == "report";
        NavBriefingItem.IsActive = sectionKey == "briefing";
        NavGitHubItem.IsActive = sectionKey == "github";
        NavAgyItem.IsActive = sectionKey == "agy";
        NavAgentLinkItem.IsActive = sectionKey == "agentlink";
        NavRustDeskItem.IsActive = sectionKey == "rustdesk";
        NavWindowsItem.IsActive = sectionKey == "windows";
        NavFrontendItem.IsActive = sectionKey == "frontend";
        NavSettingsItem.IsActive = sectionKey == "settings";

        if (sectionKey is "briefing" or "github" or "agy" or "agentlink" or "rustdesk")
        {
            NavToolsGroup.IsExpanded = true;
        }

        AnimateSectionEntrance();

        if (sectionKey == "settings")
        {
            GuidedSettingsView.RefreshAllFields(prefillDetectedValues: true);
        }
        else if (sectionKey == "briefing")
        {
            BriefingView.RefreshUi();
        }
        else if (sectionKey == "report")
        {
            ReportView.RefreshUiState();
        }
        else if (sectionKey == "rustdesk")
        {
            RustDeskView.RefreshUiState();
            _ = _rustDeskService.CheckStatusAsync();
        }
    }

    private void AnimateSectionEntrance()
    {
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        SectionSlideTransform.BeginAnimation(
            TranslateTransform.YProperty,
            new DoubleAnimation(10, 0, TimeSpan.FromMilliseconds(210)) { EasingFunction = ease });
        SectionContentHost.BeginAnimation(
            OpacityProperty,
            new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(180)) { EasingFunction = ease });
    }

    private void OpenGuidedSettingsStep(string stepKey)
    {
        SelectSection("settings");
        GuidedSettingsView.OpenStep(stepKey);
    }

    private async Task<DiagnosticsSnapshotInput> CollectDiagnosticsSnapshotAsync(CancellationToken cancellationToken)
    {
        bool hasGemini = _keyStore.ResolveApiKey().IsConfigured;
        bool hasGroq = _groqKeyStore.ResolveApiKey().IsConfigured;
        BrainSettings brain = _brainConfigStore.LoadSettings();
        bool hasOpenRouter = _brainConfigStore.ResolveOpenRouterApiKey().IsConfigured;
        bool hasCustom = _brainConfigStore.ResolveCustomApiKey().IsConfigured;
        bool isLocalOllama = brain.CustomProvider is { Enabled: true } cp &&
                             cp.BaseUrl.Contains("localhost", StringComparison.OrdinalIgnoreCase);

        string backendUrl = _onlineEndpointsStore.ResolveBackendUrl(_agentLinkService.GetSettings().BackendBaseUrl);
        bool backendConfigured = !string.IsNullOrWhiteSpace(backendUrl);
        bool? backendReachable = null;
        string backendNote = "Non configurato";
        if (backendConfigured)
        {
            try
            {
                OnlineBackendHealthResult health = await _onlineBackendHealthChecker.CheckHealthAsync(backendUrl, cancellationToken).ConfigureAwait(false);
                backendReachable = health.IsReachable;
                backendNote = health.Summary;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                backendReachable = false;
                backendNote = ex.GetType().Name;
            }
        }

        string dashboardUrl = _onlineEndpointsStore.ResolveDashboardUrl();
        bool dashboardConfigured = !string.IsNullOrWhiteSpace(dashboardUrl);

        McpClientConfig mcpCfg = _mcpClientService.GetConfig();
        IReadOnlyList<McpServerStatus> mcpStatuses = _mcpClientService.GetServerStatuses();

        IReadOnlyList<FolderRuleView> folders = _safeAutonomyService.GetAllFolderRules();
        int activeLeases = _safeAutonomyService.GetLeases(includeInactive: false).Count;

        double? freeGb = null;
        double? freePct = null;
        string? driveName = null;
        try
        {
            string? root = System.IO.Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows));
            if (!string.IsNullOrWhiteSpace(root))
            {
                var drive = new DriveInfo(root);
                if (drive.IsReady && drive.TotalSize > 0)
                {
                    driveName = drive.Name;
                    freeGb = Math.Round(drive.AvailableFreeSpace / (1024d * 1024d * 1024d), 1);
                    freePct = Math.Round(drive.AvailableFreeSpace * 100d / drive.TotalSize, 1);
                }
            }
        }
        catch
        {
            // Ignore drive access errors.
        }

        return new DiagnosticsSnapshotInput(
            HasGeminiKey: hasGemini,
            HasGroqKey: hasGroq,
            HasOpenRouterKey: hasOpenRouter,
            HasCustomKey: hasCustom,
            IsCustomLocalOllama: isLocalOllama,
            ActiveProviderLabel: brain.ActiveProviderMode.ToString(),
            BackendConfigured: backendConfigured,
            BackendReachable: backendReachable,
            BackendStatusNote: backendNote,
            DashboardConfigured: dashboardConfigured,
            DashboardStatusNote: dashboardConfigured ? "Indirizzo dashboard configurato." : "Non configurata",
            McpEnabled: mcpCfg.ClientEnabled,
            McpApprovedServers: mcpStatuses.Count(s => s.UserApproved),
            McpConnectedServers: mcpStatuses.Count(s => s.IsConnected),
            McpAllowlistCount: mcpCfg.SafeAllowedCommands.Count,
            VoiceSupported: OperatingSystem.IsWindows(),
            VoiceReady: OperatingSystem.IsWindows() && (hasGemini || _voiceReadyCoordinator.GetTranscriberStatus().IsAvailable),
            VoiceStatusNote: _voiceReadyCoordinator.CurrentSnapshot.StatusMessage,
            AuthorizedFoldersCount: folders.Count,
            MissingAuthorizedFoldersCount: folders.Count(f => !f.ExistsOnDisk),
            WritableFoldersCount: folders.Count(f => f.Level != FolderAccessLevel.ReadOnly),
            ActiveLeasesCount: activeLeases,
            KillSwitchActive: _chatService.KillSwitch.IsEngaged || _sharedKillSwitch.IsEngaged(),
            SystemDriveFreeGb: freeGb,
            SystemDriveFreePercent: freePct,
            SystemDriveName: driveName,
            ObserverEnabled: _observerService.GetSettings().Enabled,
            PerceptionEnabled: _perceptionService.GetSettings().Enabled);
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
            ReportView.RefreshUiState();
            GitHubSyncView.RefreshUiState();
            AgyView.RefreshUiState();
            AgentLinkView.RefreshUiState();
            RustDeskView.RefreshUiState();
            FrontendView.RefreshUiState();
        }

        RefreshAllTopBarStatuses();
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
        UpdateAppTopBarStatus(engaged);
        _trayIcon.UpdateKillSwitchState(engaged);
        _floatingWidget?.UpdateKillSwitchState(engaged);
        ChatView.SetInputEnabled(!engaged);
        ReportView.SetActionsEnabled(!engaged);
        AgyView.SetExecutionEnabled(!engaged);
        RustDeskView.SetActionsEnabled(!engaged);
        WindowsSettingsView.SetActionsEnabled(!engaged);
    }

    private void UpdateAppTopBarStatus(bool killSwitchEngaged)
    {
        if (killSwitchEngaged)
        {
            TopStatusBar.SetAppStatus(
                StatusDotTone.Red,
                "App Grail: ferma (Stop emergenza attivo).\nRipristina Grail per riprendere le operazioni.");
        }
        else
        {
            TopStatusBar.SetAppStatus(
                StatusDotTone.Green,
                "App Grail: attiva in background.\nUnico componente in esecuzione sul PC (modalità solo-online).");
        }
    }

    private void RefreshAllTopBarStatuses()
    {
        UpdateAppTopBarStatus(_chatService.KillSwitch.IsEngaged);
        UpdateGeminiTopBarStatus();
        UpdateGitHubSyncTopBarStatus();
        UpdateAgyTopBarStatus();
        UpdateAgentLinkTopBarStatus();
        UpdateSidebarStatuses();
    }

    private void UpdateSidebarStatuses()
    {
        FeatureStatusReport chat = GuidedSetupHelper.EvaluateGrailChatStatus(_keyStore, _groqKeyStore, _brainConfigStore);
        FeatureStatusReport github = GuidedSetupHelper.EvaluateGitHubSyncStatus(_syncService);
        FeatureStatusReport agy = GuidedSetupHelper.EvaluateAgyStatus(_antigravityCliService);
        FeatureStatusReport agentLink = GuidedSetupHelper.EvaluateAgentLinkStatus(_agentLinkService);
        FeatureStatusReport frontend = GuidedSetupHelper.EvaluateOnlineDashboardStatus(_onlineEndpointsStore);
        FeatureStatusReport files = GuidedSetupHelper.EvaluateFileNavigationStatus(_fileNavigationService);

        ApplyNavItemTooltip(NavChatItem, "Grail Chat", chat);
        NavReportItem.ToolTip = github.State == FeatureHealthState.Active
            ? "Report — Backup automatico su GitHub attivo."
            : "Report — Acquisisci il report del PC e controlla le modifiche.";
        ApplyNavItemTooltip(NavGitHubItem, "Backup GitHub", github);
        ApplyNavItemTooltip(NavAgyItem, "AGY (Codice)", agy);
        ApplyNavItemTooltip(NavAgentLinkItem, "Muse", agentLink);
        RustDeskSettings rdSettings = _rustDeskService.GetSettings();
        RustDeskStatusSnapshot? rdSnap = _rustDeskService.LastKnownStatus;
        NavRustDeskItem.ToolTip = rdSnap is { IsRunning: true }
            ? $"RustDesk: Attivo{(string.IsNullOrWhiteSpace(rdSnap.DeviceId) ? string.Empty : $" (ID {rdSnap.DeviceId})")}."
            : rdSettings.Enabled
                ? "RustDesk: Abilitato — clicca per gestire controllo desktop e impostazioni."
                : "RustDesk: Fermo (0 RAM/CPU) — clicca per attivare il controllo desktop remoto.";
        ApplyNavItemTooltip(NavFrontendItem, "Dashboard Web", frontend);

        MenuGeminiDot.Fill = MapHealthDot(chat.State);
        MenuGitHubDot.Fill = MapHealthDot(github.State);
        MenuAgyDot.Fill = MapHealthDot(agy.State);
        MenuAgentLinkDot.Fill = MapHealthDot(agentLink.State);
        MenuFilesDot.Fill = MapHealthDot(files.State);
        ObserverSettings obs = _observerService.GetSettings();
        MenuObserverDot.Fill = MapHealthDot(obs.Enabled ? FeatureHealthState.Active : FeatureHealthState.Disabled);
        _trayIcon.UpdateObserverState(obs.Enabled);

        PresenceSettings presence = _presenceStore.LoadSettings();
        MenuPresenceDot.Fill = MapHealthDot(presence.WidgetEnabled ? FeatureHealthState.Active : FeatureHealthState.Disabled);
        _trayIcon.UpdateWidgetState(presence.WidgetEnabled);

        MemorySettings memory = _memoryService.GetSettings();
        MenuMemoryDot.Fill = MapHealthDot(memory.Enabled ? FeatureHealthState.Active : FeatureHealthState.Disabled);
    }

    private static void ApplyNavItemTooltip(NavigationViewItem item, string title, FeatureStatusReport report)
    {
        item.ToolTip = $"{title}: {report.ShortStatusLabel} — {report.DetailedReason}";
    }

    private static SolidColorBrush MapHealthDot(FeatureHealthState state) => state switch
    {
        FeatureHealthState.Active => UiStatusPalette.GreenDot,
        FeatureHealthState.Misconfigured => UiStatusPalette.AmberDot,
        FeatureHealthState.NotConfigured => UiStatusPalette.RedDot,
        _ => UiStatusPalette.GrayDot
    };

    private void UpdateGeminiTopBarStatus()
    {
        FeatureStatusReport status = GuidedSetupHelper.EvaluateGrailChatStatus(_keyStore, _groqKeyStore, _brainConfigStore);
        StatusDotTone tone = status.State switch
        {
            FeatureHealthState.Active => StatusDotTone.Green,
            FeatureHealthState.Misconfigured => StatusDotTone.Amber,
            _ => StatusDotTone.Red
        };

        TopStatusBar.SetGeminiStatus(
            tone,
            $"Grail Chat (Modelli AI): {status.ShortStatusLabel}.\n{status.DetailedReason}");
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
                "Sync GitHub: disattivato.\nAbilitalo in Impostazioni → Backup GitHub per salvare copie cifrate.");
        }
        else
        {
            TopStatusBar.SetGitHubSyncStatus(
                StatusDotTone.Red,
                "Sync GitHub: configurazione incompleta.\nControlla repository, token e frase segreta in Impostazioni → Backup GitHub.");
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
            RemoteChannelStatus ch = _agentLinkService.ChannelStatus;
            if (ch.State == RemoteChannelState.Revoked)
            {
                TopStatusBar.SetAgentLinkStatus(
                    StatusDotTone.Red,
                    $"AgentLink / Muse: chiave revocata.\n{ch.Message}");
            }
            else if (ch.State == RemoteChannelState.PausedKillSwitch)
            {
                TopStatusBar.SetAgentLinkStatus(
                    StatusDotTone.Red,
                    "AgentLink / Muse: in pausa (Kill Switch attivo).");
            }
            else if (settings.AutoPollEnabled)
            {
                StatusDotTone tone = ch.State switch
                {
                    RemoteChannelState.Connected => StatusDotTone.Green,
                    RemoteChannelState.Connecting or RemoteChannelState.Reconnecting => StatusDotTone.Amber,
                    RemoteChannelState.PausedKillSwitch or RemoteChannelState.Revoked or RemoteChannelState.Error => StatusDotTone.Red,
                    _ => StatusDotTone.Amber
                };
                string liveLabel = ch.State switch
                {
                    RemoteChannelState.Connected => "canale istantaneo connesso e in ascolto",
                    RemoteChannelState.Connecting => "connessione canale istantaneo...",
                    RemoteChannelState.Reconnecting => $"riconnessione tra {ch.NextRetrySeconds ?? 1}s",
                    RemoteChannelState.Error => "errore canale istantaneo, non in ascolto",
                    _ => "collegato ma non in ascolto"
                };
                TopStatusBar.SetAgentLinkStatus(
                    tone,
                    $"AgentLink / Muse: {liveLabel}.\nServer: {settings.BackendBaseUrl}");
            }
            else
            {
                TopStatusBar.SetAgentLinkStatus(
                    StatusDotTone.Amber,
                    $"AgentLink / Muse: collegato ma non in ascolto.\nAttiva il collegamento per ricevere comandi remoti.\nServer: {settings.BackendBaseUrl}");
            }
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

    private async Task<OnlineBackendHealthResult> CheckOnlineBackendHealthAsync()
    {
        string targetUrl = _onlineEndpointsStore.ResolveBackendUrl(_agentLinkService.GetSettings().BackendBaseUrl);

        if (_chatService.KillSwitch.IsEngaged)
        {
            var paused = new OnlineBackendHealthResult(
                IsReachable: false,
                TargetUrl: targetUrl,
                HttpStatusCode: null,
                Summary: "Controllo backend online in pausa (Stop emergenza attivo).");
            TopStatusBar.SetBackendStatus(StatusDotTone.Red, paused.Summary);
            _trayIcon.UpdateOnlineBackendState(false);
            return paused;
        }

        TopStatusBar.SetBackendStatus(
            StatusDotTone.Amber,
            $"Backend online: controllo connessione verso {targetUrl}...");
        _trayIcon.UpdateOnlineBackendState(null);

        OnlineBackendHealthResult result = await _onlineBackendHealthChecker.CheckHealthAsync(targetUrl);
        await Dispatcher.InvokeAsync(() =>
        {
            TopStatusBar.SetBackendStatus(
                result.IsReachable ? StatusDotTone.Green : StatusDotTone.Red,
                result.Summary);
            _trayIcon.UpdateOnlineBackendState(result.IsReachable);
            FrontendView.UpdateBackendHealthStatus(result);
        });

        return result;
    }

    private IEnumerable<string?> CollectActiveLocalSecrets()
    {
        var secrets = new List<string?>();
        try
        {
            string? rdPwd = _rustDeskService?.LoadPermanentPasswordForLocalCopy();
            if (!string.IsNullOrEmpty(rdPwd))
            {
                secrets.Add(rdPwd);
            }
        }
        catch
        {
            // Ignore read errors while gathering extra secrets.
        }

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
            ApiKeyResolution groq = _groqKeyStore.ResolveApiKey();
            if (groq.IsConfigured)
            {
                secrets.Add(groq.ApiKey);
            }
        }
        catch
        {
            // Ignore read errors.
        }

        try
        {
            ApiKeyResolution openRouter = _brainConfigStore.ResolveOpenRouterApiKey();
            if (openRouter.IsConfigured)
            {
                secrets.Add(openRouter.ApiKey);
            }
        }
        catch
        {
            // Ignore read errors.
        }

        try
        {
            ApiKeyResolution custom = _brainConfigStore.ResolveCustomApiKey();
            if (custom.IsConfigured)
            {
                secrets.Add(custom.ApiKey);
            }
        }
        catch
        {
            // Ignore read errors.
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

        try
        {
            secrets.AddRange(_delegatedWorkerService.CollectLocalSecrets());
        }
        catch
        {
            // Ignore read errors.
        }

        try
        {
            if (_emailCalendarService is not null)
            {
                secrets.AddRange(_emailCalendarService.CollectSecrets());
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

                Window? activeOwner = owner.IsVisible
                    ? owner
                    : Application.Current?.Windows.OfType<Window>().FirstOrDefault(w => w.IsVisible && w.IsActive)
                      ?? Application.Current?.Windows.OfType<Window>().FirstOrDefault(w => w.IsVisible);

                System.Windows.MessageBoxResult choice = activeOwner is not null
                    ? System.Windows.MessageBox.Show(
                        activeOwner,
                        prompt,
                        "Grail — Conferma richiesta",
                        System.Windows.MessageBoxButton.YesNo,
                        System.Windows.MessageBoxImage.Warning,
                        System.Windows.MessageBoxResult.No)
                    : System.Windows.MessageBox.Show(
                        prompt,
                        "Grail — Conferma richiesta",
                        System.Windows.MessageBoxButton.YesNo,
                        System.Windows.MessageBoxImage.Warning,
                        System.Windows.MessageBoxResult.No);

                return choice == System.Windows.MessageBoxResult.Yes;
            });
        }
    }

    private void ApplyVoiceReadySnapshot(VoiceReadySnapshot snapshot)
    {
        TopStatusBar.SetVoiceReadyState(snapshot);
        ChatView.UpdateVoiceReadyVisuals(snapshot);
        _floatingWidget?.UpdateVoiceReadyVisuals(snapshot);
        GuidedSettingsView.UpdateVoiceReadySnapshot(snapshot);
        bool isVoiceActive = snapshot.State is VoiceReadyState.CommandListening or VoiceReadyState.Processing or VoiceReadyState.Speaking;
        _trayIcon.UpdateVoiceReadyState(
            snapshot.IsMicrophoneHardwareActive || _voiceService.IsMicrophoneActive,
            isVoiceActive,
            snapshot.BadgeText);
    }

    private void ApplyCopilotEyesSnapshot(CopilotEyesSnapshot snapshot)
    {
        TopStatusBar.SetCopilotEyesState(snapshot);
        _floatingWidget?.UpdateCopilotEyesVisuals(snapshot);
        GuidedSettingsView.UpdateCopilotEyesSnapshot(snapshot);
        _trayIcon.UpdateCopilotEyesState(snapshot.IsMonitoringEnabled, snapshot.BadgeText);
    }

    private void ApplyBrowserCopilotSnapshot(BrowserCopilotStatusSnapshot snapshot)
    {
        TopStatusBar.SetBrowserCopilotState(snapshot);
        GuidedSettingsView.UpdateBrowserCopilotSnapshot(snapshot);
    }

    private async Task<Pc2RemoteChatReply> HandlePc2RemoteChatAsync(string message, CancellationToken cancellationToken)
    {
        string conversationId = await Dispatcher.InvokeAsync(() => ChatView.ActiveConversationId);
        ChatTurnResult turn = await _chatService
            .SendMessageAsync(conversationId, message, cancellationToken)
            .ConfigureAwait(false);

        await Dispatcher.InvokeAsync(() =>
        {
            ChatView.AppendExternalTurn(turn);
            RefreshAllStatusesAndViews();
        });

        string replyText = turn.AssistantMessage?.Content
            ?? turn.ApiResult.ReplyText
            ?? turn.ApiResult.Message
            ?? "Nessuna risposta ricevuta.";
        int toolsCount = turn.AgentRun?.Steps.Count(s => !string.IsNullOrWhiteSpace(s.ToolName)) ?? 0;

        return new Pc2RemoteChatReply(
            IsSuccess: turn.ApiResult.IsSuccess,
            ReplyText: replyText,
            ModelUsed: turn.ApiResult.Model,
            ErrorCode: turn.ApiResult.IsSuccess ? null : turn.ApiResult.ErrorKind.ToString(),
            ToolsExecutedCount: toolsCount);
    }

    private async Task InitializePc2StatusAsync()
    {
        try
        {
            TailscaleStatusSnapshot ts = await _tailscaleService.CheckStatusAsync().ConfigureAwait(false);
            await Dispatcher.InvokeAsync(() => FrontendView.UpdateTailscaleStatus(ts));
        }
        catch
        {
            // Non-blocking startup check.
        }

        await PushPc2TelemetryAsync().ConfigureAwait(false);
    }

    private Pc2TelemetryPayload BuildPc2TelemetryPayload(AgentLinkSettings linkSettings)
    {
        ObserverSettings obsSettings = _observerService.GetSettings();
        ObserverRunResult? obsLast = _observerService.LastResult;
        PerceptionSettings percSettings = _perceptionService.GetSettings();
        int pendingReminders = _perceptionService.GetReminders(includeCompleted: false).Count;
        CopilotEyesSnapshot eyes = _copilotEyesCoordinator.CurrentSnapshot;
        Pc2ScreenProjectionStatus screen = _pc2ScreenService.Status;
        TailscaleStatusSnapshot? ts = _tailscaleService.LastKnownStatus;
        RustDeskStatusSnapshot? rd = _rustDeskService?.LastKnownStatus;
        RemoteRouteStatusSnapshot? route = _tailscaleRouteCoordinator?.Status;

        string eyesState = eyes.State switch
        {
            CopilotEyesState.Watching => "watching",
            CopilotEyesState.PausedPrivacy => "paused_privacy",
            CopilotEyesState.BlockedByKillSwitch => "blocked_killswitch",
            _ => "off"
        };

        string obsSummary = !obsSettings.Enabled
            ? "Osservatore spento."
            : (obsLast is null
                ? "Osservatore attivo, primo controllo in attesa."
                : (obsLast.FindingsCount == 0
                    ? "Tutto regolare nell'ultimo controllo."
                    : $"{obsLast.FindingsCount} segnalazioni nell'ultimo controllo."));

        string percSummary = !percSettings.Enabled
            ? "Percezione e proattività spente."
            : (pendingReminders == 0
                ? "Attiva, nessun promemoria in sospeso."
                : $"Attiva con {pendingReminders} promemoria in sospeso.");

        return new Pc2TelemetryPayload(
            DeviceId: linkSettings.DeviceId,
            ObserverEnabled: obsSettings.Enabled,
            ObserverLastCheckUtc: obsLast?.CompletedUtc,
            ObserverAlertsCount: obsLast?.FindingsCount ?? 0,
            ObserverSummary: obsSummary,
            PerceptionEnabled: percSettings.Enabled,
            PerceptionRemindersCount: pendingReminders,
            PerceptionSummary: percSummary,
            EyesState: eyesState,
            EyesPrivacyReason: eyes.State == CopilotEyesState.PausedPrivacy ? eyes.StatusMessage : null,
            ScreenProjectionEnabled: screen.Enabled,
            ScreenProjectionActive: screen.State == Pc2ScreenProjectionState.Streaming,
            KillSwitchEngaged: _chatService.KillSwitch.IsEngaged,
            TailscaleInstalled: ts?.IsInstalled ?? false,
            TailscaleConnected: ts?.IsConnected ?? false,
            TailscaleState: ts?.BackendState ?? "Unknown",
            TailscaleSummary: route is not null && route.TailscaleDirectEnabled ? route.Summary : ts?.Summary ?? "Stato Tailscale non ancora verificato.",
            UpdatedUtc: DateTimeOffset.UtcNow,
            RustDeskInstalled: rd?.IsInstalled ?? false,
            RustDeskRunning: rd?.IsRunning ?? false,
            RustDeskState: rd?.State.ToString(),
            RustDeskId: rd?.DeviceId,
            RustDeskServerMode: rd?.ServerMode,
            RustDeskSummary: rd?.Summary,
            RemoteRouteActive: route?.RouteCode,
            TailscaleDirectActive: route?.DirectServerRunning ?? false,
            TailscaleDirectUrl: route?.DirectDnsUrl,
            TailscaleDnsName: route?.TailscaleDnsName ?? ts?.DeviceDnsName);
    }

    private async Task PushPc2TelemetryAsync()
    {
        try
        {
            AgentLinkSettings linkSettings = _agentLinkService.GetSettings();
            if (!linkSettings.Enabled || !linkSettings.HasValidBaseUrl)
            {
                return;
            }

            Pc2TelemetryPayload payload = BuildPc2TelemetryPayload(linkSettings);
            await _agentLinkService.SendPc2TelemetryAsync(payload).ConfigureAwait(false);
        }
        catch
        {
            // Non-blocking background telemetry push.
        }
    }

    private sealed class TrayObserverNotifier(
        Window owner,
        TrayIconController trayIcon,
        Func<VoiceReadyCoordinator?> coordinatorProvider) : IObserverNotifier
    {
        public void ShowNotification(string title, string message, bool isError)
        {
            VoiceReadyCoordinator? coordinator = coordinatorProvider();
            if (coordinator is not null)
            {
                _ = coordinator.RouteNotificationAsync(title, message, isBackgroundActivity: true, isError: isError);
                return;
            }

            owner.Dispatcher.Invoke(() => trayIcon.ShowBalloonNotification(title, message, isError));
        }
    }
}
