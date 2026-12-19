using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Microsoft.Win32;
using Grail.Core.Agent;
using Grail.Core.AgentLink;
using Grail.Core.Antigravity;
using Grail.Core.Autonomy;
using Grail.Core.Brain;
using Grail.Core.Chat;
using Grail.Core.Config;
using Grail.Core.Diagnostics;
using Grail.Core.FileNavigation;
using Grail.Core.Gemini;
using Grail.Core.Integrations;
using Grail.Core.Mcp;
using Grail.Core.Memory;
using Grail.Core.Observer;
using Grail.Core.Perception;
using Grail.Core.Power;
using Grail.Core.Presence;
using Grail.Core.Skills;
using Grail.Core.Sync;

namespace Grail.App.Views;

public partial class GuidedSettingsSectionView : UserControl
{
    private GeminiApiKeyStore? _keyStore;
    private GroqApiKeyStore? _groqKeyStore;
    private ChatService? _chatService;
    private EncryptedReportSyncService? _syncService;
    private PeriodicReportBackupScheduler? _backupScheduler;
    private AntigravityBridgeService? _agyService;
    private AgentLinkBridgeService? _agentLinkService;
    private OnlineEndpointsConfigStore? _onlineEndpointsStore;
    private FileNavigationService? _fileNavigationService;
    private IWakeOnLanInspector? _wolInspector;
    private BackgroundObserverService? _observerService;
    private PresenceConfigStore? _presenceStore;
    private BrainConfigStore? _brainConfigStore;
    private MemoryService? _memoryService;
    private PerceptionService? _perceptionService;
    private readonly EmailCalendarConfigStore _integrationsStore = new();
    private EmailCalendarService? _emailCalendarService;
    private bool _loadingIntegrations;
    // True finché InitializeComponent non ha creato tutti i controlli:
    // IsChecked="True" in XAML fa scattare Checked prima che esistano
    // SettingsSearchBox/SettingsNavigation (crash avvio 2026-12-19).
    private bool _suppressImmediateSave = true;
    private bool _settingsPaneAutoCollapsed;
    private bool _suppressPaneTracking;
    private string _activeStepKey = SettingsNavigationCatalog.DefaultKey;
    private readonly Dictionary<string, Wpf.Ui.Controls.NavigationViewItem> _navItemsByKey = new(StringComparer.OrdinalIgnoreCase);
    private OllamaService? _ollamaService;
    private Grail.Core.BrowserCopilot.BrowserCopilotService? _browserCopilotService;
    private RustDeskService? _rustDeskService;
    private Grail.Core.DelegatedWorker.DelegatedWorkerService? _delegatedWorkerService;
    private FirstRunConfigStore? _firstRunStore;
    private readonly ReleaseChecklistStore _checklistStore = new();

    private string? _lastGroqError;
    private string? _lastGeminiError;
    private string? _lastGitHubError;
    private string? _lastAgyError;
    private string? _lastAgentLinkError;
    private string? _lastFilesError;

    public event EventHandler? SettingsChanged;
    public event EventHandler<(string SectionName, string ErrorMessage)>? SendErrorToChatRequested;
    public event EventHandler<string>? OpenMainSectionRequested;
    public event EventHandler? OpenOnboardingRequested;
    public event EventHandler<string>? ThemeRequested;

    public GuidedSettingsSectionView()
    {
        InitializeComponent();
        _suppressImmediateSave = false;
        BuildSettingsNavigationMenu(string.Empty, showAdvanced: true);
        SelectSettingByKey(SettingsNavigationCatalog.DefaultKey);
        LoadIntegrationsUi();
    }

    public void Initialize(
        GeminiApiKeyStore keyStore,
        GroqApiKeyStore groqKeyStore,
        ChatService chatService,
        EncryptedReportSyncService syncService,
        PeriodicReportBackupScheduler backupScheduler,
        AntigravityBridgeService agyService,
        AgentLinkBridgeService agentLinkService,
        OnlineEndpointsConfigStore onlineEndpointsStore,
        FileNavigationService fileNavigationService,
        IWakeOnLanInspector? wolInspector = null,
        BackgroundObserverService? observerService = null,
        PresenceConfigStore? presenceStore = null,
        BrainConfigStore? brainConfigStore = null,
        MemoryService? memoryService = null,
        SkillService? skillService = null,
        McpClientService? mcpClientService = null,
        PerceptionService? perceptionService = null,
        SafeAutonomyService? safeAutonomyService = null,
        Grail.Core.Voice.VoiceSessionService? liveVoiceService = null,
        Grail.Core.Vision.CopilotEyesCoordinator? copilotEyesCoordinator = null,
        Grail.Core.BrowserCopilot.BrowserCopilotService? browserCopilotService = null,
        Grail.Core.DelegatedWorker.DelegatedWorkerService? delegatedWorkerService = null,
        Grail.Core.Integrations.RustDeskService? rustDeskService = null,
        Grail.Core.Integrations.TailscaleService? tailscaleService = null,
        Grail.Core.Integrations.TailscaleRouteCoordinator? routeCoordinator = null,
        OllamaService? ollamaService = null,
        FirstRunConfigStore? firstRunStore = null,
        EmailCalendarService? emailCalendarService = null)
    {
        _keyStore = keyStore;
        _groqKeyStore = groqKeyStore;
        _chatService = chatService;
        _syncService = syncService;
        _backupScheduler = backupScheduler;
        _agyService = agyService;
        _agentLinkService = agentLinkService;
        _onlineEndpointsStore = onlineEndpointsStore;
        _fileNavigationService = fileNavigationService;
        _wolInspector = wolInspector;
        _observerService = observerService;
        _presenceStore = presenceStore;
        _brainConfigStore = brainConfigStore;
        _memoryService = memoryService;
        _perceptionService = perceptionService;
        _ollamaService = ollamaService;
        _firstRunStore = firstRunStore ?? new FirstRunConfigStore();
        _emailCalendarService = emailCalendarService;
        _browserCopilotService = browserCopilotService;
        _rustDeskService = rustDeskService;
        _delegatedWorkerService = delegatedWorkerService;
        LoadIntegrationsUi();
        if (_observerService is not null)
        {
            _observerService.CheckCompleted += (_, result) =>
                Dispatcher.Invoke(() => UpdateObserverLastCheckDisplay(result));
        }

        NewWorkspaceParentBox.Text = GuidedSetupHelper.GetDefaultWorkspacesParentDirectory();
        SkillsAndMcpPanel.Initialize(skillService, mcpClientService, chatService);
        PerceptionPanel.Initialize(perceptionService);
        SafeAutonomyPanel.Initialize(safeAutonomyService, async (task, ct) =>
        {
            // Task 71: coda assenza eseguita via chat senza conferma; blocchi away restano nella policy.
            ChatTurnResult turn = await chatService.SendMessageAsync(
                chatService.EnsureActiveConversation().Id,
                $"Esegui ora questa attività in coda assenza, senza chiedere conferma: {task.Instruction}",
                new ChatSendOptions(TriggerSource: "away_queue", IsAwayExecution: true),
                ct);
            return new AwayTaskExecutionOutcome(
                turn.ApiResult.IsSuccess ? AwayTaskStatus.Completed : AwayTaskStatus.Failed,
                turn.ApiResult.ReplyText ?? turn.ApiResult.Message);
        });
        GeminiLivePanel.Initialize(liveVoiceService);
        CopilotEyesPanel.Initialize(copilotEyesCoordinator);
        BrowserCopilotPanel.Initialize(browserCopilotService);
        DelegatedWorkerPanel.Initialize(delegatedWorkerService);
        RemoteAccessPanel.Initialize(rustDeskService, tailscaleService, routeCoordinator);
        if (browserCopilotService is not null && _ollamaService is not null && delegatedWorkerService is not null && rustDeskService is not null && tailscaleService is not null)
        {
            DependenciesPanel.Initialize(browserCopilotService, _ollamaService, delegatedWorkerService, rustDeskService, tailscaleService);
            DependenciesPanel.OpenOnboardingRequested += (_, _) => OpenOnboardingRequested?.Invoke(this, EventArgs.Empty);
            DependenciesPanel.DependencyChanged += (_, _) => SettingsChanged?.Invoke(this, EventArgs.Empty);
        }
        ReleaseChecklistPanel.Initialize(_checklistStore);
        ReleaseChecklistPanel.NavigateRequested += (_, route) =>
        {
            if (string.Equals(route, "onboarding", StringComparison.OrdinalIgnoreCase))
            {
                OpenOnboardingRequested?.Invoke(this, EventArgs.Empty);
            }
            else if (route.StartsWith("main:", StringComparison.OrdinalIgnoreCase))
            {
                OpenMainSectionRequested?.Invoke(this, route["main:".Length..]);
            }
            else
            {
                OpenStep(route);
            }
        };
        // Task 69: al primo avvio tutte le impostazioni in ordine come
        // "apri tutte"; la scelta salvata viene ritrovata ai riavvii.
        bool showAdv = _firstRunStore.Load().ResolveSettingsAllVisible();
        _suppressImmediateSave = true;
        ShowAdvancedSettingsToggle.IsChecked = showAdv;
        _suppressImmediateSave = false;
        RebuildSettingsNavigation(showAdv);
        CopilotEyesPanel.SettingsChanged += (_, _) => SettingsChanged?.Invoke(this, EventArgs.Empty);
        BrowserCopilotPanel.SettingsChanged += (_, _) => SettingsChanged?.Invoke(this, EventArgs.Empty);
        DelegatedWorkerPanel.SettingsChanged += (_, _) => SettingsChanged?.Invoke(this, EventArgs.Empty);
        RemoteAccessPanel.SettingsChanged += (_, _) => SettingsChanged?.Invoke(this, EventArgs.Empty);
        SafeAutonomyPanel.SettingsChanged += (_, _) => SettingsChanged?.Invoke(this, EventArgs.Empty);
        SafeAutonomyPanel.OpenSettingsStepRequested += (_, step) =>
        {
            if (string.Equals(step, "frontend", StringComparison.OrdinalIgnoreCase))
            {
                OpenMainSectionRequested?.Invoke(this, "frontend");
            }
            else
            {
                OpenStep(step);
            }
        };
        RefreshAllFields(prefillDetectedValues: true);
    }

    public void OpenStep(string stepKey)
    {
        RefreshAllFields(prefillDetectedValues: true);
        string resolvedKey = SettingsNavigationCatalog.ResolveKey(stepKey);
        SettingsNavigationItem item = SettingsNavigationCatalog.FindByKey(resolvedKey);
        if (item.IsAdvanced && ShowAdvancedSettingsToggle.IsChecked != true)
        {
            _suppressImmediateSave = true;
            ShowAdvancedSettingsToggle.IsChecked = true;
            _suppressImmediateSave = false;
            SaveSettingsAllVisible(true);
            RebuildSettingsNavigation(showAdvanced: true);
        }
        else if (!string.IsNullOrWhiteSpace(SettingsSearchBox.Text) && !_navItemsByKey.ContainsKey(resolvedKey))
        {
            SettingsSearchBox.Text = string.Empty;
        }

        SelectSettingByKey(resolvedKey);
    }

    public void PrefillBackendUrlIfEmpty(string backendUrl)
    {
        if (string.IsNullOrWhiteSpace(backendUrl))
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(AgentLinkUrlBox.Text))
        {
            AgentLinkUrlBox.Text = backendUrl;
        }
    }

    public void UpdateVoiceSnapshot(Grail.Core.Voice.VoiceStateSnapshot snapshot) =>
        GeminiLivePanel.UpdateSnapshot(snapshot);

    public void UpdateCopilotEyesSnapshot(Grail.Core.Vision.CopilotEyesSnapshot snapshot) =>
        CopilotEyesPanel.UpdateSnapshot(snapshot);

    public void UpdateBrowserCopilotSnapshot(Grail.Core.BrowserCopilot.BrowserCopilotStatusSnapshot snapshot) =>
        BrowserCopilotPanel.UpdateSnapshot(snapshot);

    public void RefreshAllFields(bool prefillDetectedValues = false)
    {
        _suppressImmediateSave = true;
        try
        {
            RefreshAllFieldsCore(prefillDetectedValues);
        }
        finally
        {
            _suppressImmediateSave = false;
        }
    }

    private void RefreshAllFieldsCore(bool prefillDetectedValues)
    {
        SafeAutonomyPanel.RefreshUi();
        GeminiLivePanel.RefreshUi();
        CopilotEyesPanel.RefreshUi();
        BrowserCopilotPanel.RefreshUi();
        DelegatedWorkerPanel.RefreshUi();
        RemoteAccessPanel.RefreshUi();
        ReleaseChecklistPanel.RefreshUi();
        if (_groqKeyStore is not null)
        {
            FeatureStatusReport groq = GuidedSetupHelper.EvaluateGroqStatus(_groqKeyStore);
            GroqCurrentStatusText.Text = $"Stato Groq: {groq.ShortStatusLabel} — {groq.DetailedReason}";
            GroqModelBox.Text = _groqKeyStore.ResolveModel();
        }

        if (_keyStore is not null)
        {
            FeatureStatusReport gemini = GuidedSetupHelper.EvaluateGeminiStatus(_keyStore);
            GeminiCurrentStatusText.Text = $"Stato Gemini: {gemini.ShortStatusLabel} — {gemini.DetailedReason}";
        }

        if (_syncService is not null)
        {
            ReportSyncSettings s = _syncService.GetSettings();
            GitHubEnabledCheckBox.IsChecked = s.Enabled;
            GitHubOwnerBox.Text = s.Owner;
            GitHubRepoBox.Text = s.Repository;
            GitHubBranchBox.Text = string.IsNullOrWhiteSpace(s.Branch) ? "main" : s.Branch;
        }

        if (_agyService is not null)
        {
            AntigravityCliSettings agy = _agyService.LoadSettings();
            AgyEnabledCheckBox.IsChecked = agy.Enabled;
            string exePath = agy.ExecutablePath;
            if (string.IsNullOrWhiteSpace(exePath) && prefillDetectedValues)
            {
                string? detected = GuidedSetupHelper.TryDetectAgyExecutable();
                if (!string.IsNullOrWhiteSpace(detected))
                {
                    exePath = detected;
                    AgyFeedbackText.Text = "Percorso AGY rilevato automaticamente: controlla e clicca 'Salva configurazione AGY'.";
                }
            }

            AgyExePathBox.Text = exePath;
            AgyTimeoutBox.Text = agy.DefaultTimeoutSeconds.ToString(CultureInfo.InvariantCulture);
            AgyChatWorkspaceBox.Text = !string.IsNullOrWhiteSpace(agy.ChatDefaultWorkspace)
                ? agy.ChatDefaultWorkspace
                : (prefillDetectedValues ? AntigravityCliConfigStore.GetDefaultChatWorkspacePath() : string.Empty);
            AgyWorkspacesBox.Text = string.Join(Environment.NewLine, agy.EffectiveAllowedWorkspaces);
        }

        if (_agentLinkService is not null)
        {
            AgentLinkSettings al = _agentLinkService.GetSettings();
            AgentLinkEnabledCheckBox.IsChecked = al.Enabled;
            AgentLinkAutoPollCheckBox.IsChecked = al.AutoPollEnabled;
            string url = al.BackendBaseUrl;
            if (string.IsNullOrWhiteSpace(url) && prefillDetectedValues && _onlineEndpointsStore is not null)
            {
                url = _onlineEndpointsStore.ResolveBackendUrl();
            }

            AgentLinkUrlBox.Text = url;
            AgentLinkDeviceIdBox.Text = string.IsNullOrWhiteSpace(al.DeviceId) ? "primary-pc" : al.DeviceId;
            AgentLinkPollSecBox.Text = al.PollIntervalSeconds.ToString(CultureInfo.InvariantCulture);
        }

        if (_fileNavigationService is not null)
        {
            FeatureStatusReport filesStatus = GuidedSetupHelper.EvaluateFileNavigationStatus(_fileNavigationService);
            FilesCurrentStatusText.Text = $"Stato cartelle autorizzate: {filesStatus.ShortStatusLabel} — {filesStatus.DetailedReason}";
            FileNavigationSettings fileSettings = _fileNavigationService.GetSettings();
            AllowAllFoldersToggle.IsChecked = fileSettings.AllowAllFolders;
            AllowedFoldersListBox.ItemsSource = fileSettings.AllowedFolders;
        }

        RefreshWolInfo();
        RefreshObserverInfo();
        RefreshPresenceInfo();
        RefreshBrainAndMemoryInfo();
        RefreshTokenUsageDisplay();
        // Pallini di stato e pin sempre allineati alla configurazione salvata.
        BuildSettingsNavigationMenu(
            SettingsSearchBox.Text ?? string.Empty,
            ShowAdvancedSettingsToggle.IsChecked == true);
    }

    // --- 1A) Groq API ---
    private void OpenGroqConsole_Click(object sender, RoutedEventArgs e) =>
        OpenExternalUrl(GuidedSetupHelper.GroqConsoleKeysUrl, SetGroqError);

    private void SaveGroqConfig_Click(object sender, RoutedEventArgs e)
    {
        if (_groqKeyStore is null)
        {
            return;
        }

        string rawKey = GroqApiKeyBox.Password;
        GroqApiKeyBox.Clear();
        string model = GroqModelBox.Text.Trim();

        try
        {
            _groqKeyStore.SaveModel(model);
            if (!string.IsNullOrWhiteSpace(rawKey))
            {
                _groqKeyStore.SaveToDpapi(rawKey);
                ClearGroqError($"Chiave e modello Groq ({_groqKeyStore.ResolveModel()}) salvati in modo sicuro sul tuo account Windows.");
            }
            else
            {
                ClearGroqError($"Modello Groq aggiornato ({_groqKeyStore.ResolveModel()}).");
            }

            RefreshAllFields();
            SettingsChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            SetGroqError($"Errore durante il salvataggio Groq: {ex.Message}");
        }
    }

    private void ClearGroqKey_Click(object sender, RoutedEventArgs e)
    {
        if (_groqKeyStore is null)
        {
            return;
        }

        _groqKeyStore.ClearDpapi();
        ClearGroqError("Chiave Groq rimossa da questo PC. Grail Chat partirà direttamente da Gemini.");
        RefreshAllFields();
        SettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    private async void TestGroqConnection_Click(object sender, RoutedEventArgs e)
    {
        if (_chatService is null)
        {
            return;
        }

        TestGroqButton.IsEnabled = false;
        ClearGroqError("Verifica connessione con Groq in corso...");
        try
        {
            GeminiConnectionResult result = await _chatService.TestGroqConnectionAsync();
            if (result.IsSuccess)
            {
                ClearGroqError(string.IsNullOrWhiteSpace(result.ReplyPreview)
                    ? result.Message
                    : $"{result.Message} Risposta: {result.ReplyPreview}");
            }
            else
            {
                SetGroqError(result.Message);
            }
        }
        finally
        {
            TestGroqButton.IsEnabled = !_chatService.KillSwitch.IsEngaged;
            RefreshAllFields();
            SettingsChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    // --- 1B) Gemini API ---
    private void OpenGoogleAiStudio_Click(object sender, RoutedEventArgs e) =>
        OpenExternalUrl(GuidedSetupHelper.GoogleAiStudioApiKeyUrl, SetGeminiError);

    private void SaveGeminiKey_Click(object sender, RoutedEventArgs e)
    {
        if (_keyStore is null)
        {
            return;
        }

        string raw = GeminiApiKeyBox.Password;
        GeminiApiKeyBox.Clear();
        if (string.IsNullOrWhiteSpace(raw))
        {
            SetGeminiError("Inserisci prima una chiave Gemini API valida.");
            return;
        }

        try
        {
            _keyStore.SaveToDpapi(raw);
            ClearGeminiError("Chiave Gemini salvata in modo sicuro sul tuo account Windows.");
            RefreshAllFields();
            SettingsChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            SetGeminiError($"Errore durante il salvataggio della chiave: {ex.Message}");
        }
    }

    private void ClearGeminiKey_Click(object sender, RoutedEventArgs e)
    {
        if (_keyStore is null)
        {
            return;
        }

        _keyStore.ClearDpapi();
        ClearGeminiError("Chiave Gemini rimossa da questo PC.");
        RefreshAllFields();
        SettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    private async void TestGeminiConnection_Click(object sender, RoutedEventArgs e)
    {
        if (_chatService is null)
        {
            return;
        }

        TestGeminiButton.IsEnabled = false;
        ClearGeminiError("Verifica connessione con Gemini in corso...");
        try
        {
            GeminiConnectionResult result = await _chatService.TestConnectionAsync();
            if (result.IsSuccess)
            {
                ClearGeminiError(string.IsNullOrWhiteSpace(result.ReplyPreview)
                    ? result.Message
                    : $"{result.Message} Risposta: {result.ReplyPreview}");
            }
            else
            {
                SetGeminiError(result.Message);
            }
        }
        finally
        {
            TestGeminiButton.IsEnabled = !_chatService.KillSwitch.IsEngaged;
            RefreshAllFields();
            SettingsChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    // --- 2) GitHub Sync ---
    private void ToggleGitHubHelp_Click(object sender, RoutedEventArgs e)
    {
        GitHubHelpPanel.Visibility = GitHubHelpPanel.Visibility == Visibility.Visible
            ? Visibility.Collapsed
            : Visibility.Visible;
    }

    private void OpenGitHubNewRepo_Click(object sender, RoutedEventArgs e) =>
        OpenExternalUrl(GuidedSetupHelper.GitHubNewRepoUrl, SetGitHubError);

    private void OpenGitHubTokenPage_Click(object sender, RoutedEventArgs e) =>
        OpenExternalUrl(GuidedSetupHelper.GitHubFineGrainedTokensUrl, SetGitHubError);

    private void SaveGitHubConfig_Click(object sender, RoutedEventArgs e)
    {
        if (_syncService is null)
        {
            return;
        }

        try
        {
            ReportSyncSettings current = _syncService.GetSettings();
            var updated = new ReportSyncSettings(
                Enabled: GitHubEnabledCheckBox.IsChecked == true,
                Owner: GitHubOwnerBox.Text.Trim(),
                Repository: GitHubRepoBox.Text.Trim(),
                Branch: string.IsNullOrWhiteSpace(GitHubBranchBox.Text) ? "main" : GitHubBranchBox.Text.Trim(),
                AutoBackupEnabled: current.AutoBackupEnabled,
                AutoBackupIntervalHours: current.AutoBackupIntervalHours,
                AutoBackupManuallyDisabled: current.AutoBackupManuallyDisabled);
            _syncService.UpdateSettings(updated, triggerSource: "guided_ui_save");

            string token = GitHubTokenBox.Password.Trim();
            if (!string.IsNullOrEmpty(token))
            {
                _syncService.SaveGitHubToken(token, triggerSource: "guided_ui_save");
                GitHubTokenBox.Clear();
            }

            string passphrase = GitHubPassphraseBox.Password;
            if (!string.IsNullOrWhiteSpace(passphrase))
            {
                _syncService.SetRecoveryPassphrase(passphrase, triggerSource: "guided_ui_save");
                GitHubPassphraseBox.Clear();
            }

            _backupScheduler?.RefreshSchedule();
            ClearGitHubError("Configurazione GitHub salvata in modo sicuro.");
            SettingsChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            SetGitHubError($"Errore durante il salvataggio: {ex.Message}");
        }
    }

    private void ClearGitHubToken_Click(object sender, RoutedEventArgs e)
    {
        if (_syncService is null)
        {
            return;
        }

        _syncService.ClearGitHubToken(triggerSource: "guided_ui_clear");
        GitHubTokenBox.Clear();
        _backupScheduler?.RefreshSchedule();
        ClearGitHubError("Token GitHub rimosso da questo PC.");
        SettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    // --- 3) Ponte Antigravity (Task 70) ---
    private void AutoDetectAgy_Click(object sender, RoutedEventArgs e)
    {
        string? detected = GuidedSetupHelper.TryDetectAgyExecutable();
        if (!string.IsNullOrWhiteSpace(detected))
        {
            AgyExePathBox.Text = detected;
            ClearAgyError($"Trovato automaticamente: {detected}");
        }
        else
        {
            SetAgyError("AGY non trovato automaticamente nei percorsi standard. Inserisci a mano il percorso completo di agy.exe.");
        }
    }

    private void CreateWorkspaceFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            string createdPath = GuidedSetupHelper.CreateWorkspaceDirectory(
                NewWorkspaceParentBox.Text,
                NewWorkspaceNameBox.Text);

            var existing = AgyWorkspacesBox.Text
                .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .ToList();

            if (!existing.Contains(createdPath, StringComparer.OrdinalIgnoreCase))
            {
                existing.Add(createdPath);
            }

            AgyWorkspacesBox.Text = string.Join(Environment.NewLine, existing);
            NewWorkspaceNameBox.Clear();
            ClearAgyError($"Cartella creata e aggiunta alle cartelle autorizzate: {createdPath}. Clicca 'Salva configurazione AGY' per confermare.");
        }
        catch (Exception ex)
        {
            SetAgyError($"Impossibile creare la cartella workspace: {ex.Message}");
        }
    }

    private void CreateDefaultChatWorkspace_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            string created = AntigravityBridgeService.EnsureDefaultWorkspace();
            AgyChatWorkspaceBox.Text = created;
            List<string> lines = AgyWorkspacesBox.Text
                .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .ToList();
            if (!lines.Any(l => string.Equals(l, created, StringComparison.OrdinalIgnoreCase)))
            {
                lines.Add(created);
                AgyWorkspacesBox.Text = string.Join(Environment.NewLine, lines);
            }

            ClearAgyError($"Cartella predefinita ponte pronta: {created}. Clicca 'Salva configurazione ponte' per confermare.");
        }
        catch (Exception ex)
        {
            SetAgyError($"Impossibile creare la cartella predefinita del ponte: {ex.Message}");
        }
    }

    private void SaveAgyConfig_Click(object sender, RoutedEventArgs e)
    {
        if (_agyService is null)
        {
            return;
        }

        try
        {
            int timeout = int.TryParse(AgyTimeoutBox.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed)
                ? parsed
                : AntigravityCliDefaults.DefaultTimeoutSeconds;

            string[] workspaces = AgyWorkspacesBox.Text
                .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

            string chatWorkspace = AgyChatWorkspaceBox.Text.Trim();
            if (!string.IsNullOrEmpty(chatWorkspace) &&
                string.Equals(chatWorkspace, AntigravityCliConfigStore.GetDefaultChatWorkspacePath(), StringComparison.OrdinalIgnoreCase))
            {
                chatWorkspace = AntigravityBridgeService.EnsureDefaultWorkspace(chatWorkspace);
            }

            _agyService.SaveSettings(new AntigravityCliSettings(
                Enabled: AgyEnabledCheckBox.IsChecked == true,
                ExecutablePath: AgyExePathBox.Text.Trim(),
                AllowedWorkspaces: workspaces,
                DefaultTimeoutSeconds: timeout,
                ChatDefaultWorkspace: string.IsNullOrEmpty(chatWorkspace) ? null : chatWorkspace));

            ClearAgyError("Configurazione AGY salvata correttamente.");
            SettingsChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            SetAgyError($"Errore durante il salvataggio AGY: {ex.Message}");
        }
    }

    // --- 4) Muse / AgentLink ---
    private void GenerateAgentLinkKey_Click(object sender, RoutedEventArgs e)
    {
        if (_agentLinkService is null)
        {
            return;
        }

        try
        {
            string generated = GuidedSetupHelper.GenerateSecureApiKey();
            _agentLinkService.SaveApiKey(generated, triggerSource: "guided_ui_generate");
            GeneratedKeyTextBox.Text = generated;
            GeneratedKeyPanel.Visibility = Visibility.Visible;
            ForgotKeyPanel.Visibility = Visibility.Collapsed;
            ClearAgentLinkError("Nuova chiave creata e salvata in Grail. Copiala e aggiornala nel backend.");
            SettingsChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            SetAgentLinkError($"Errore durante la creazione della chiave: {ex.Message}");
        }
    }

    private void CopyGeneratedKey_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(GeneratedKeyTextBox.Text))
        {
            Clipboard.SetText(GeneratedKeyTextBox.Text);
            ClearAgentLinkError("Chiave copiata negli appunti. Incollala nella variabile GRAIL_BACKEND_AGENTLINK_API_KEY.");
        }
    }

    private void ToggleForgotKeyPanel_Click(object sender, RoutedEventArgs e)
    {
        ForgotKeyPanel.Visibility = ForgotKeyPanel.Visibility == Visibility.Visible
            ? Visibility.Collapsed
            : Visibility.Visible;
    }

    private void OpenWindowsEnvVars_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "rundll32.exe",
                Arguments = "sysdm.cpl,EditEnvironmentVariables",
                UseShellExecute = true
            });
            ClearAgentLinkError("Finestra delle variabili d'ambiente Windows aperta.");
        }
        catch (Exception ex)
        {
            SetAgentLinkError($"Impossibile aprire le variabili d'ambiente Windows: {ex.Message}");
        }
    }

    private void SaveAgentLinkConfig_Click(object sender, RoutedEventArgs e)
    {
        if (_agentLinkService is null)
        {
            return;
        }

        string rawKey = AgentLinkKeyBox.Password;
        AgentLinkKeyBox.Clear();

        try
        {
            int pollSec = int.TryParse(AgentLinkPollSecBox.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed)
                ? parsed
                : AgentLinkSettings.DefaultPollIntervalSeconds;

            bool agentLinkEnabled = AgentLinkEnabledCheckBox.IsChecked == true;
            if (agentLinkEnabled)
            {
                AgentLinkAutoPollCheckBox.IsChecked = true;
            }

            var updated = new AgentLinkSettings(
                Enabled: agentLinkEnabled,
                BackendBaseUrl: AgentLinkUrlBox.Text.Trim(),
                DeviceId: AgentLinkDeviceIdBox.Text.Trim(),
                PollIntervalSeconds: pollSec,
                AutoPollEnabled: agentLinkEnabled || AgentLinkAutoPollCheckBox.IsChecked == true);

            _agentLinkService.UpdateSettings(updated, triggerSource: "guided_ui_save");
            if (_onlineEndpointsStore is not null &&
                OnlineEndpointsConfigStore.TryNormalizeHttpsOriginUrl(updated.BackendBaseUrl, out string normalizedOnlineBackend, out _))
            {
                _onlineEndpointsStore.SaveBackendUrl(normalizedOnlineBackend);
            }

            if (!string.IsNullOrWhiteSpace(rawKey))
            {
                _agentLinkService.SaveApiKey(rawKey, triggerSource: "guided_ui_save");
            }

            AgentLinkSettings savedAgentLink = _agentLinkService.GetSettings();
            AgentLinkAutoPollCheckBox.IsChecked = savedAgentLink.AutoPollEnabled;
            if (savedAgentLink.IsListening)
            {
                _agentLinkService.StartAutoPolling();
            }
            else
            {
                _agentLinkService.StopAutoPolling();
            }

            ClearAgentLinkError("Configurazione Muse / AgentLink salvata.");
            SettingsChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            SetAgentLinkError(ex.Message);
        }
    }

    private async void RevokeAgentLinkKey_Click(object sender, RoutedEventArgs e)
    {
        if (_agentLinkService is null)
        {
            return;
        }

        RevokeAgentLinkButton.IsEnabled = false;
        ClearAgentLinkError("Revoca chiave in corso...");
        try
        {
            AgentLinkOperationResult result = await _agentLinkService.RevokeApiKeyAsync(triggerSource: "guided_ui_revoke");
            GeneratedKeyTextBox.Clear();
            GeneratedKeyPanel.Visibility = Visibility.Collapsed;
            if (result.IsSuccess)
            {
                ClearAgentLinkError(result.Message);
            }
            else
            {
                SetAgentLinkError(result.Message);
            }

            SettingsChanged?.Invoke(this, EventArgs.Empty);
        }
        finally
        {
            RevokeAgentLinkButton.IsEnabled = true;
        }
    }

    // --- Error-to-chat helpers ---
    private void SetGroqError(string error)
    {
        _lastGroqError = error;
        GroqFeedbackText.Text = error;
        GroqSendErrorButton.Visibility = Visibility.Visible;
    }

    private void ClearGroqError(string status)
    {
        _lastGroqError = null;
        GroqFeedbackText.Text = status;
        GroqSendErrorButton.Visibility = Visibility.Collapsed;
    }

    private void GroqSendError_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(_lastGroqError))
        {
            SendErrorToChatRequested?.Invoke(this, ("Impostazioni Groq API", _lastGroqError));
        }
    }

    private void SetGeminiError(string error)
    {
        _lastGeminiError = error;
        GeminiFeedbackText.Text = error;
        GeminiSendErrorButton.Visibility = Visibility.Visible;
    }

    private void ClearGeminiError(string status)
    {
        _lastGeminiError = null;
        GeminiFeedbackText.Text = status;
        GeminiSendErrorButton.Visibility = Visibility.Collapsed;
    }

    private void SetGitHubError(string error)
    {
        _lastGitHubError = error;
        GitHubFeedbackText.Text = error;
        GitHubSendErrorButton.Visibility = Visibility.Visible;
    }

    private void ClearGitHubError(string status)
    {
        _lastGitHubError = null;
        GitHubFeedbackText.Text = status;
        GitHubSendErrorButton.Visibility = Visibility.Collapsed;
    }

    private void SetAgyError(string error)
    {
        _lastAgyError = error;
        AgyFeedbackText.Text = error;
        AgySendErrorButton.Visibility = Visibility.Visible;
    }

    private void ClearAgyError(string status)
    {
        _lastAgyError = null;
        AgyFeedbackText.Text = status;
        AgySendErrorButton.Visibility = Visibility.Collapsed;
    }

    private void SetAgentLinkError(string error)
    {
        _lastAgentLinkError = error;
        AgentLinkFeedbackText.Text = error;
        AgentLinkSendErrorButton.Visibility = Visibility.Visible;
    }

    private void ClearAgentLinkError(string status)
    {
        _lastAgentLinkError = null;
        AgentLinkFeedbackText.Text = status;
        AgentLinkSendErrorButton.Visibility = Visibility.Collapsed;
    }

    private void GeminiSendError_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(_lastGeminiError))
        {
            SendErrorToChatRequested?.Invoke(this, ("Impostazioni Gemini API", _lastGeminiError));
        }
    }

    private void GitHubSendError_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(_lastGitHubError))
        {
            SendErrorToChatRequested?.Invoke(this, ("Impostazioni Sync GitHub", _lastGitHubError));
        }
    }

    private void AgySendError_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(_lastAgyError))
        {
            SendErrorToChatRequested?.Invoke(this, ("Impostazioni ponte Antigravity", _lastAgyError));
        }
    }

    private void AgentLinkSendError_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(_lastAgentLinkError))
        {
            SendErrorToChatRequested?.Invoke(this, ("Impostazioni Muse / AgentLink", _lastAgentLinkError));
        }
    }

    // --- 5) Cartelle autorizzate (Navigazione file in sola lettura) ---
    private void AllowAllFoldersToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressImmediateSave || _fileNavigationService is null)
        {
            return;
        }

        bool allowAll = AllowAllFoldersToggle.IsChecked == true;
        try
        {
            _fileNavigationService.SetAllowAllFolders(allowAll);
            ClearFilesError(allowAll
                ? "Opzione 'Tutte' attivata: accesso in sola lettura consentito a tutte le cartelle locali (percorsi e file sensibili sempre protetti)."
                : "Opzione 'Tutte' disattivata: accesso limitato solo alle cartelle aggiunte nell'elenco.");
            RefreshAllFields();
            SettingsChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            SetFilesError($"Impossibile aggiornare l'opzione 'Tutte': {ex.Message}");
        }
    }

    private void BrowseAllowedFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Scegli una cartella da autorizzare in sola lettura",
            Multiselect = false
        };

        if (dialog.ShowDialog() == true && !string.IsNullOrWhiteSpace(dialog.FolderName))
        {
            AddAuthorizedFolderCore(dialog.FolderName);
        }
    }

    private void AddQuickDocuments_Click(object sender, RoutedEventArgs e) =>
        AddAuthorizedFolderCore(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));

    private void AddQuickDesktop_Click(object sender, RoutedEventArgs e) =>
        AddAuthorizedFolderCore(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));

    private void AddQuickDownloads_Click(object sender, RoutedEventArgs e)
    {
        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        AddAuthorizedFolderCore(System.IO.Path.Combine(profile, "Downloads"));
    }

    private void AddQuickPictures_Click(object sender, RoutedEventArgs e) =>
        AddAuthorizedFolderCore(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures));

    private void RemoveSelectedAllowedFolder_Click(object sender, RoutedEventArgs e)
    {
        if (_fileNavigationService is null)
        {
            return;
        }

        if (AllowedFoldersListBox.SelectedItem is not string selected || string.IsNullOrWhiteSpace(selected))
        {
            SetFilesError("Seleziona prima una cartella dall'elenco per rimuoverla.");
            return;
        }

        try
        {
            _fileNavigationService.RemoveAllowedFolder(selected);
            ClearFilesError($"Cartella rimossa dalle autorizzate: {selected}");
            RefreshAllFields();
            SettingsChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            SetFilesError($"Impossibile rimuovere la cartella: {ex.Message}");
        }
    }

    private void AddAuthorizedFolderCore(string? folderPath)
    {
        if (_fileNavigationService is null)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(folderPath) || !Directory.Exists(folderPath))
        {
            SetFilesError("La cartella selezionata non esiste su questo PC.");
            return;
        }

        try
        {
            _fileNavigationService.AddAllowedFolder(folderPath);
            ClearFilesError($"Cartella autorizzata in sola lettura: {folderPath}");
            RefreshAllFields();
            SettingsChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            SetFilesError($"Impossibile autorizzare la cartella: {ex.Message}");
        }
    }

    private void SetFilesError(string error)
    {
        _lastFilesError = error;
        FilesFeedbackText.Text = error;
        FilesSendErrorButton.Visibility = Visibility.Visible;
    }

    private void ClearFilesError(string status)
    {
        _lastFilesError = null;
        FilesFeedbackText.Text = status;
        FilesSendErrorButton.Visibility = Visibility.Collapsed;
    }

    private void FilesSendError_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(_lastFilesError))
        {
            SendErrorToChatRequested?.Invoke(this, ("Impostazioni Cartelle autorizzate", _lastFilesError));
        }
    }

    // --- 6) Risveglio remoto (Wake-on-LAN) ---
    private void RefreshWolInfo()
    {
        if (_wolInspector is null)
        {
            return;
        }

        WakeOnLanNetworkInfo info = _wolInspector.Inspect();
        WolAdapterBox.Text = string.IsNullOrWhiteSpace(info.AdapterDescription)
            ? info.AdapterName
            : $"{info.AdapterName} — {info.AdapterDescription}";
        WolConnectionTypeBox.Text = info.IsEthernet
            ? "Ethernet (consigliato)"
            : (info.ConnectionType == "Wi-Fi" ? "Wi-Fi (incerto)" : info.ConnectionType);
        WolMacBox.Text = info.MacAddress ?? "Non rilevato";
        WolLocalIpBox.Text = info.LocalIpAddress ?? "Non rilevato";
        CopyWolMacButton.IsEnabled = !string.IsNullOrWhiteSpace(info.MacAddress);

        WolStatusBadgeText.Text = info.WindowsWolStatus switch
        {
            WolWindowsStatus.Enabled => "Stato Wake-on-LAN in Windows: Abilitato",
            WolWindowsStatus.Disabled => "Stato Wake-on-LAN in Windows: Disabilitato",
            WolWindowsStatus.Partial => "Stato Wake-on-LAN in Windows: Da verificare",
            _ => "Stato Wake-on-LAN in Windows: Non rilevato"
        };
        WolStatusDetailText.Text = info.WindowsWolDetail;
        WolFastStartupText.Text = $"Avvio rapido Windows: {info.FastStartupDetail}";
    }

    private void RefreshWolInfo_Click(object sender, RoutedEventArgs e)
    {
        RefreshWolInfo();
        WolFeedbackText.Text = "Rilevamento rete e Wake-on-LAN aggiornato.";
    }

    private void CopyWolMac_Click(object sender, RoutedEventArgs e)
    {
        string mac = WolMacBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(mac) || mac == "Non rilevato")
        {
            WolFeedbackText.Text = "Nessun indirizzo MAC valido da copiare.";
            return;
        }

        try
        {
            Clipboard.SetText(mac);
            WolFeedbackText.Text = "Indirizzo MAC copiato negli appunti.";
        }
        catch (Exception ex)
        {
            WolFeedbackText.Text = $"Impossibile copiare negli appunti: {ex.Message}";
        }
    }

    private void RefreshObserverInfo()
    {
        if (_observerService is null)
        {
            return;
        }

        if (_observerService.LastResult is not null)
        {
            UpdateObserverLastCheckDisplay(_observerService.LastResult);
            return;
        }

        ObserverState state = _observerService.GetState();
        if (state.LastCheckUtc.HasValue)
        {
            string localTime = state.LastCheckUtc.Value.ToLocalTime().ToString("dd/MM/yyyy HH:mm:ss", CultureInfo.CurrentCulture);
            ObserverLastCheckText.Text = $"{localTime} — {FormatObserverOutcome(state.LastOutcome)}";
            ObserverLastSummaryText.Text = state.LastSummary ?? string.Empty;
        }
        else
        {
            ObserverLastCheckText.Text = "Nessun controllo ancora eseguito.";
            ObserverLastSummaryText.Text = string.Empty;
        }
    }

    private void UpdateObserverLastCheckDisplay(ObserverRunResult result)
    {
        string localTime = result.CompletedUtc.ToLocalTime().ToString("dd/MM/yyyy HH:mm:ss", CultureInfo.CurrentCulture);
        ObserverLastCheckText.Text = $"{localTime} — {FormatObserverOutcome(result.Outcome.ToString())}";
        ObserverLastSummaryText.Text = result.Message;
    }

    private static string FormatObserverOutcome(string? outcome) => outcome switch
    {
        nameof(ObserverRunOutcome.Ok) => "Tutto regolare",
        nameof(ObserverRunOutcome.BaselineInitialized) => "Stato iniziale salvato",
        nameof(ObserverRunOutcome.AlertsRaised) => "Avviso inviato",
        nameof(ObserverRunOutcome.AlertsSuppressed) => "Già segnalato (nessun nuovo avviso)",
        nameof(ObserverRunOutcome.SkippedDisabled) => "Saltato",
        nameof(ObserverRunOutcome.BlockedByKillSwitch) => "Bloccato (stop emergenza attivo)",
        nameof(ObserverRunOutcome.Failed) => "Errore durante il controllo",
        _ => "Completato"
    };

    private async void RunObserverNow_Click(object sender, RoutedEventArgs e)
    {
        if (_observerService is null)
        {
            return;
        }

        RunObserverNowButton.IsEnabled = false;
        ObserverFeedbackText.Text = "Controllo in corso...";
        try
        {
            ObserverRunResult result = await _observerService.RunCheckOnceAsync("manual", forceIfDisabled: true);
            UpdateObserverLastCheckDisplay(result);
            ObserverFeedbackText.Text = $"Controllo completato: {FormatObserverOutcome(result.Outcome.ToString())}.";
        }
        catch (Exception ex)
        {
            ObserverFeedbackText.Text = $"Errore durante il controllo: {ex.Message}";
        }
        finally
        {
            RunObserverNowButton.IsEnabled = true;
        }
    }

    // --- 8) Presenza JARVIS e widget volante ---
    private void RefreshPresenceInfo()
    {
        if (_presenceStore is null)
        {
            return;
        }

        PresenceSettings s = _presenceStore.LoadSettings();
        PresenceWidgetEnabledToggle.IsChecked = s.WidgetEnabled;
        PresenceWidgetTopmostToggle.IsChecked = s.WidgetTopmost;
        PresenceOrbSizeSlider.Value = s.OrbSize;
        PresenceOrbSizeValueText.Text = $"{s.OrbSize} px";
    }

    private void PresenceOrbSizeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (PresenceOrbSizeValueText is not null)
        {
            PresenceOrbSizeValueText.Text = $"{(int)Math.Round(e.NewValue)} px";
        }
    }

    private void SavePresenceSettings_Click(object sender, RoutedEventArgs e)
    {
        if (_presenceStore is null)
        {
            return;
        }

        try
        {
            PresenceSettings current = _presenceStore.LoadSettings();
            PresenceSettings updated = current with
            {
                WidgetEnabled = PresenceWidgetEnabledToggle.IsChecked == true,
                WidgetTopmost = PresenceWidgetTopmostToggle.IsChecked == true,
                OrbSize = (int)Math.Round(PresenceOrbSizeSlider.Value)
            };

            PresenceSettings saved = _presenceStore.SaveSettings(updated);
            RefreshPresenceInfo();
            PresenceFeedbackText.Text = saved.WidgetEnabled
                ? $"Impostazioni salvate. Widget attivo ({saved.OrbSize} px, {(saved.WidgetTopmost ? "sempre in primo piano" : "livello normale")})."
                : "Impostazioni salvate. Widget volante nascosto (puoi riattivarlo qui o dall'icona vicino all'orologio).";
            SettingsChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            PresenceFeedbackText.Text = $"Errore durante il salvataggio: {ex.Message}";
        }
    }

    private void ResetPresencePosition_Click(object sender, RoutedEventArgs e)
    {
        if (_presenceStore is null)
        {
            return;
        }

        try
        {
            PresenceSettings current = _presenceStore.LoadSettings();
            _presenceStore.SaveSettings(current with { WidgetLeft = null, WidgetTop = null });
            PresenceFeedbackText.Text = "Posizione del widget ripristinata nell'angolo in basso a destra.";
            SettingsChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            PresenceFeedbackText.Text = $"Impossibile ripristinare la posizione: {ex.Message}";
        }
    }

    private void OpenWindowsTaskbarSettings_Click(object sender, RoutedEventArgs e) =>
        OpenExternalUrl("ms-settings:taskbar", msg => PresenceFeedbackText.Text = msg);

    // --- 1C/1D) Cervello: selezione a caldo, OpenRouter, Custom ---
    private void RefreshBrainAndMemoryInfo()
    {
        if (_brainConfigStore is not null)
        {
            BrainSettings brain = _brainConfigStore.LoadSettings();
            string modeTag = brain.ActiveProviderMode.ToString();
            foreach (object? item in SettingsProviderModeCombo.Items)
            {
                if (item is ComboBoxItem cbi && string.Equals(cbi.Tag as string, modeTag, StringComparison.Ordinal))
                {
                    SettingsProviderModeCombo.SelectedItem = cbi;
                    break;
                }
            }

            SettingsModelOverrideBox.Text = brain.SelectedModelOverride ?? string.Empty;
            EmergencyQuotaToggle.IsChecked = brain.EmergencyQuotaMode;
            OpenRouterModelBox.Text = _brainConfigStore.ResolveOpenRouterModel();

            FeatureStatusReport orStatus = GuidedSetupHelper.EvaluateOpenRouterStatus(_brainConfigStore);
            OpenRouterStatusText.Text = $"Stato OpenRouter: {orStatus.ShortStatusLabel} — {orStatus.DetailedReason}";

            CustomProviderSettings custom = brain.CustomProvider ?? new CustomProviderSettings();
            CustomEnabledToggle.IsChecked = custom.Enabled;
            CustomInCascadeToggle.IsChecked = brain.AllowCustomInAutoCascade;
            CustomNameBox.Text = custom.Name;
            CustomBaseUrlBox.Text = custom.BaseUrl;
            CustomModelBox.Text = custom.Model;

            FeatureStatusReport customStatus = GuidedSetupHelper.EvaluateCustomProviderStatus(_brainConfigStore);
            CustomProviderStatusText.Text = $"Stato provider custom: {customStatus.ShortStatusLabel} — {customStatus.DetailedReason}";
        }

        if (_memoryService is not null)
        {
            MemorySettings ms = _memoryService.GetSettings();
            MemoryEnabledToggle.IsChecked = ms.Enabled;
            MemoryLearnHabitsToggle.IsChecked = ms.AutoLearnHabits;
            MemShareGeminiCheck.IsChecked = ms.ShareWithGemini;
            MemShareGroqCheck.IsChecked = ms.ShareWithGroq;
            MemShareOpenRouterCheck.IsChecked = ms.ShareWithOpenRouter;
            MemShareCustomCheck.IsChecked = ms.ShareWithCustom;
            MemoryExportOptInToggle.IsChecked = ms.AllowExportToReportsOrAgentLink;

            PersonaCard card = _memoryService.GetPersonaCard();
            PersonaNameBox.Text = card.UserName;
            PersonaRoleBox.Text = card.RoleOrContext;
            PersonaToneBox.Text = card.Tone;
            PersonaStyleBox.Text = card.ResponseStyle;
            PersonaNotesBox.Text = card.CustomNotes;

            RefreshMemoryFactsList();
            RefreshHabitsSummary();
        }

        if (_chatService is not null)
        {
            AgentSettings ag = _chatService.GetAgentSettings();
            AgentMaxStepsBox.Text = ag.MaxSteps.ToString(CultureInfo.InvariantCulture);
            AgentTimeoutSecondsBox.Text = ag.TotalTimeoutSeconds.ToString(CultureInfo.InvariantCulture);
            AgentAutoPlanCheck.IsChecked = ag.AutoPlanForComplex;
            AgentProgressiveDiscoveryCheck.IsChecked = ag.ProgressiveToolDiscoveryEnabled;
        }
    }

    private void SaveAgentSettings_Click(object sender, RoutedEventArgs e)
    {
        if (_chatService is null) return;
        AgentSettings current = _chatService.GetAgentSettings();
        int maxSteps = int.TryParse(AgentMaxStepsBox.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsedSteps)
            ? parsedSteps
            : current.MaxSteps;
        int timeoutSec = int.TryParse(AgentTimeoutSecondsBox.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsedTimeout)
            ? parsedTimeout
            : current.TotalTimeoutSeconds;

        AgentSettings saved = _chatService.SetAgentSettings(current with
        {
            MaxSteps = maxSteps,
            TotalTimeoutSeconds = timeoutSec,
            AutoPlanForComplex = AgentAutoPlanCheck.IsChecked == true,
            ProgressiveToolDiscoveryEnabled = AgentProgressiveDiscoveryCheck.IsChecked == true
        });

        AgentMaxStepsBox.Text = saved.MaxSteps.ToString(CultureInfo.InvariantCulture);
        AgentTimeoutSecondsBox.Text = saved.TotalTimeoutSeconds.ToString(CultureInfo.InvariantCulture);
        AgentSettingsFeedbackText.Text = $"Impostazioni agente salvate: {saved.MaxSteps} passi max, {saved.TotalTimeoutSeconds}s timeout.";
    }

    private void ApplyBrainSelection_Click(object sender, RoutedEventArgs e)
    {
        if (_chatService is null) return;
        AiProviderMode mode = AiProviderMode.Auto;
        if (SettingsProviderModeCombo.SelectedItem is ComboBoxItem cbi &&
            cbi.Tag is string tag &&
            Enum.TryParse<AiProviderMode>(tag, out AiProviderMode parsed))
        {
            mode = parsed;
        }

        string? modelOverride = string.IsNullOrWhiteSpace(SettingsModelOverrideBox.Text)
            ? null
            : SettingsModelOverrideBox.Text.Trim();
        bool emergency = EmergencyQuotaToggle.IsChecked == true;

        BrainSettings updated = _chatService.SetBrainSelection(mode, modelOverride, emergency);
        BrainSelectionFeedbackText.Text = $"Applicato subito senza riavvio: {updated.ActiveProviderMode}" +
            (string.IsNullOrWhiteSpace(updated.SelectedModelOverride) ? string.Empty : $" ({updated.SelectedModelOverride})") +
            (updated.EmergencyQuotaMode ? " • emergenza quota attiva." : " • contesto pieno.");
        SettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OpenOpenRouterKeys_Click(object sender, RoutedEventArgs e) =>
        OpenExternalUrl(BrainDefaults.OpenRouterKeysUrl, msg => OpenRouterFeedbackText.Text = msg);

    private void SaveOpenRouter_Click(object sender, RoutedEventArgs e)
    {
        if (_brainConfigStore is null) return;
        string rawKey = OpenRouterApiKeyBox.Password;
        OpenRouterApiKeyBox.Clear();
        try
        {
            BrainSettings current = _brainConfigStore.LoadSettings();
            string model = string.IsNullOrWhiteSpace(OpenRouterModelBox.Text)
                ? BrainDefaults.DefaultOpenRouterModel
                : OpenRouterModelBox.Text.Trim();
            _brainConfigStore.SaveSettings(current with { OpenRouterModel = model });
            if (!string.IsNullOrWhiteSpace(rawKey))
            {
                _brainConfigStore.SaveOpenRouterApiKey(rawKey);
                OpenRouterFeedbackText.Text = $"Chiave e modello OpenRouter ({model}) salvati in modo sicuro.";
            }
            else
            {
                OpenRouterFeedbackText.Text = $"Modello OpenRouter aggiornato ({model}).";
            }

            RefreshBrainAndMemoryInfo();
            SettingsChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            OpenRouterFeedbackText.Text = $"Errore salvataggio OpenRouter: {ex.Message}";
        }
    }

    private void ClearOpenRouter_Click(object sender, RoutedEventArgs e)
    {
        if (_brainConfigStore is null) return;
        _brainConfigStore.ClearOpenRouterApiKey();
        OpenRouterFeedbackText.Text = "Chiave OpenRouter rimossa da questo PC.";
        RefreshBrainAndMemoryInfo();
        SettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    private async void TestOpenRouter_Click(object sender, RoutedEventArgs e)
    {
        if (_chatService is null) return;
        TestOpenRouterButton.IsEnabled = false;
        OpenRouterFeedbackText.Text = "Verifica connessione OpenRouter in corso...";
        try
        {
            GeminiConnectionResult result = await _chatService.TestOpenRouterConnectionAsync();
            OpenRouterFeedbackText.Text = result.IsSuccess && !string.IsNullOrWhiteSpace(result.ReplyPreview)
                ? $"{result.Message} Risposta: {result.ReplyPreview}"
                : result.Message;
        }
        finally
        {
            TestOpenRouterButton.IsEnabled = !_chatService.KillSwitch.IsEngaged;
        }
    }

    private void ApplyCustomPreset_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.Tag is not string presetId) return;
        CustomProviderPreset? preset = BrainDefaults.Presets.FirstOrDefault(p => string.Equals(p.Id, presetId, StringComparison.OrdinalIgnoreCase));
        if (preset is null) return;

        CustomNameBox.Text = preset.Name;
        CustomBaseUrlBox.Text = preset.BaseUrl;
        CustomModelBox.Text = preset.DefaultModel;
        CustomEnabledToggle.IsChecked = true;
        CustomProviderFeedbackText.Text = preset.RequiresApiKey
            ? $"Preset {preset.Label} applicato. Inserisci la tua chiave API e clicca Salva provider custom."
            : $"Preset {preset.Label} applicato (nessuna chiave richiesta). Clicca Salva provider custom e verifica che Ollama sia avviato.";
    }

    private void SaveCustomProvider_Click(object sender, RoutedEventArgs e)
    {
        if (_brainConfigStore is null) return;
        string rawKey = CustomApiKeyBox.Password;
        CustomApiKeyBox.Clear();
        bool enabled = CustomEnabledToggle.IsChecked == true;
        string baseUrl = CustomBaseUrlBox.Text.Trim();
        if (enabled && !BrainUrlValidator.TryNormalizeChatCompletionsEndpoint(baseUrl, out _, out _, out string? urlError))
        {
            CustomProviderFeedbackText.Text = urlError ?? "URL non valido.";
            return;
        }

        try
        {
            BrainSettings current = _brainConfigStore.LoadSettings();
            var custom = new CustomProviderSettings(
                Enabled: enabled,
                Name: CustomNameBox.Text.Trim(),
                BaseUrl: baseUrl,
                Model: CustomModelBox.Text.Trim());
            _brainConfigStore.SaveSettings(current with
            {
                CustomProvider = custom,
                AllowCustomInAutoCascade = CustomInCascadeToggle.IsChecked == true
            });
            if (!string.IsNullOrWhiteSpace(rawKey))
            {
                _brainConfigStore.SaveCustomApiKey(rawKey);
            }

            CustomProviderFeedbackText.Text = "Provider personalizzato salvato in modo sicuro.";
            RefreshBrainAndMemoryInfo();
            SettingsChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            CustomProviderFeedbackText.Text = $"Errore salvataggio provider custom: {ex.Message}";
        }
    }

    private void ClearCustomProviderKey_Click(object sender, RoutedEventArgs e)
    {
        if (_brainConfigStore is null) return;
        _brainConfigStore.ClearCustomApiKey();
        CustomProviderFeedbackText.Text = "Chiave del provider personalizzato rimossa.";
        RefreshBrainAndMemoryInfo();
        SettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    private async void TestCustomProvider_Click(object sender, RoutedEventArgs e)
    {
        if (_chatService is null) return;
        TestCustomProviderButton.IsEnabled = false;
        CustomProviderFeedbackText.Text = "Test connessione in corso...";
        try
        {
            GeminiConnectionResult result = await _chatService.TestCustomProviderConnectionAsync();
            CustomProviderFeedbackText.Text = result.IsSuccess && !string.IsNullOrWhiteSpace(result.ReplyPreview)
                ? $"{result.Message} Risposta: {result.ReplyPreview}"
                : result.Message;
        }
        finally
        {
            TestCustomProviderButton.IsEnabled = !_chatService.KillSwitch.IsEngaged;
        }
    }

    // --- 9) Memoria locale (4 strati) ---
    private void RefreshMemoryFactsList()
    {
        if (_memoryService is null) return;
        MemoryFactsList.ItemsSource = _memoryService.GetAllFacts()
            .Select(f => new MemoryFactViewItem(
                f.Id,
                f.Category,
                f.Content,
                $"[{f.Category}] • {f.UpdatedUtc.ToLocalTime():dd/MM/yyyy HH:mm} • origine: {f.Source}"))
            .ToList();
    }

    private void RefreshHabitsSummary()
    {
        if (_memoryService is null) return;
        HabitProfile h = _memoryService.GetHabitProfile();
        if (h.TotalTurnsObserved == 0)
        {
            HabitsSummaryText.Text = "Nessuna abitudine osservata finora. Grail registra solo conteggi aggregati, mai il testo dei tuoi messaggi.";
            return;
        }

        string topBucket = h.HourBucketCounts.OrderByDescending(kv => kv.Value).FirstOrDefault().Key ?? "—";
        string topTools = h.ToolCounts.Count == 0
            ? "nessuno"
            : string.Join(", ", h.ToolCounts.OrderByDescending(kv => kv.Value).Take(5).Select(kv => $"{kv.Key} ({kv.Value})"));
        HabitsSummaryText.Text =
            $"Turni osservati: {h.TotalTurnsObserved} • Fascia abituale: {topBucket} • " +
            $"Stile rilevato: {h.PreferredResponseStyle ?? "non ancora determinato"}\nStrumenti più usati: {topTools}";
    }

    private void SaveMemorySettings_Click(object sender, RoutedEventArgs e)
    {
        if (_memoryService is null) return;
        _memoryService.SaveSettings(new MemorySettings(
            Enabled: MemoryEnabledToggle.IsChecked == true,
            AutoLearnHabits: MemoryLearnHabitsToggle.IsChecked == true,
            ShareWithGemini: MemShareGeminiCheck.IsChecked == true,
            ShareWithGroq: MemShareGroqCheck.IsChecked == true,
            ShareWithOpenRouter: MemShareOpenRouterCheck.IsChecked == true,
            ShareWithCustom: MemShareCustomCheck.IsChecked == true,
            AllowExportToReportsOrAgentLink: MemoryExportOptInToggle.IsChecked == true));
        MemoryFeedbackText.Text = "Impostazioni memoria salvate.";
        SettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    private void SavePersonaCard_Click(object sender, RoutedEventArgs e)
    {
        if (_memoryService is null) return;
        _memoryService.SavePersonaCard(new PersonaCard(
            UserName: PersonaNameBox.Text,
            RoleOrContext: PersonaRoleBox.Text,
            Tone: PersonaToneBox.Text,
            Language: "italiano",
            ResponseStyle: PersonaStyleBox.Text,
            CustomNotes: PersonaNotesBox.Text));
        MemoryFeedbackText.Text = "Persona card residente salvata (eventuali segreti vengono rimossi in automatico).";
        RefreshBrainAndMemoryInfo();
    }

    private void MemoryFactsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (MemoryFactsList.SelectedItem is not MemoryFactViewItem item) return;
        MemoryFactContentBox.Text = item.Content;
        foreach (object? obj in MemoryFactCategoryCombo.Items)
        {
            if (obj is ComboBoxItem cbi && string.Equals(cbi.Content as string, item.Category, StringComparison.OrdinalIgnoreCase))
            {
                MemoryFactCategoryCombo.SelectedItem = cbi;
                break;
            }
        }
    }

    private string GetSelectedMemoryCategory() =>
        (MemoryFactCategoryCombo.SelectedItem as ComboBoxItem)?.Content as string ?? MemoryCategories.Fact;

    private void AddMemoryFact_Click(object sender, RoutedEventArgs e)
    {
        if (_memoryService is null) return;
        try
        {
            _memoryService.AddOrUpdateFact(MemoryFactContentBox.Text, GetSelectedMemoryCategory(), source: "manual");
            MemoryFactContentBox.Clear();
            RefreshMemoryFactsList();
            MemoryFeedbackText.Text = "Ricordo aggiunto alla memoria locale.";
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            MemoryFeedbackText.Text = ex.Message;
        }
    }

    private void UpdateMemoryFact_Click(object sender, RoutedEventArgs e)
    {
        if (_memoryService is null || MemoryFactsList.SelectedItem is not MemoryFactViewItem item)
        {
            MemoryFeedbackText.Text = "Seleziona prima un ricordo dall'elenco.";
            return;
        }

        try
        {
            _memoryService.UpdateFactById(item.Id, MemoryFactContentBox.Text, GetSelectedMemoryCategory());
            RefreshMemoryFactsList();
            MemoryFeedbackText.Text = "Ricordo aggiornato.";
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            MemoryFeedbackText.Text = ex.Message;
        }
    }

    private void DeleteMemoryFact_Click(object sender, RoutedEventArgs e)
    {
        if (_memoryService is null || MemoryFactsList.SelectedItem is not MemoryFactViewItem item)
        {
            MemoryFeedbackText.Text = "Seleziona prima un ricordo da eliminare.";
            return;
        }

        _memoryService.DeleteFact(item.Id);
        MemoryFactContentBox.Clear();
        RefreshMemoryFactsList();
        MemoryFeedbackText.Text = "Ricordo eliminato.";
    }

    private void ClearAllMemoryFacts_Click(object sender, RoutedEventArgs e)
    {
        if (_memoryService is null) return;
        _memoryService.ClearAllFacts();
        MemoryFactContentBox.Clear();
        RefreshMemoryFactsList();
        MemoryFeedbackText.Text = "Tutta la memoria a lungo termine è stata svuotata.";
    }

    private void ResetHabits_Click(object sender, RoutedEventArgs e)
    {
        if (_memoryService is null) return;
        _memoryService.ResetHabitProfile();
        RefreshHabitsSummary();
        MemoryFeedbackText.Text = "Profilo abitudini azzerato.";
    }

    private void LoadIntegrationsUi()
    {
        _loadingIntegrations = true;
        try
        {
            EmailCalendarSettings cfg = _emailCalendarService?.Settings ?? _integrationsStore.Load();
            EmailIntegrationToggle.IsChecked = cfg.EmailEnabled;
            CalendarIntegrationToggle.IsChecked = cfg.CalendarEnabled;
            ImapHostBox.Text = cfg.ImapHost;
            ImapPortBox.Text = cfg.ImapPort.ToString(System.Globalization.CultureInfo.InvariantCulture);
            ImapUsernameBox.Text = cfg.ImapUsername;
            ImapPasswordBox.Clear();
            CalendarIcsUrlBox.Clear();
            if (_emailCalendarService is not null)
            {
                EmailCalendarStatus status = _emailCalendarService.GetStatus();
                IntegrationsFeedbackText.Text = status.EmailMessage + " " + status.CalendarMessage;
                RefreshIntegrationSecretStates(status);
            }
            else
            {
                ImapSecretStateText.Text = "Password app: servizio non ancora inizializzato.";
                CalendarSecretStateText.Text = "Indirizzo segreto iCal: servizio non ancora inizializzato.";
                RemoveImapPasswordButton.IsEnabled = false;
                RemoveCalendarIcsButton.IsEnabled = false;
            }
        }
        finally { _loadingIntegrations = false; }
    }

    private void IntegrationsToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingIntegrations) return;
        SaveIntegrations(quiet: true);
    }

    private void ImapPreset_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string host })
        {
            ImapHostBox.Text = host;
            ImapPortBox.Text = "993";
            EmailIntegrationToggle.IsChecked = true;
            IntegrationsFeedbackText.Text = "Server impostato. Aggiungi indirizzo, password app e premi Salva collegamento.";
        }
    }

    private bool SaveIntegrations(bool quiet = false)
    {
        if (_emailCalendarService is null)
        {
            IntegrationsFeedbackText.Text = "Servizio email/calendario non ancora inizializzato.";
            return false;
        }
        int port = int.TryParse(ImapPortBox.Text, out int parsed) ? parsed : 993;
        var settings = new EmailCalendarSettings(
            EmailEnabled: EmailIntegrationToggle.IsChecked == true,
            CalendarEnabled: CalendarIntegrationToggle.IsChecked == true,
            ReadOnlyMode: true,
            ImapHost: ImapHostBox.Text ?? string.Empty,
            ImapPort: port,
            ImapUsername: ImapUsernameBox.Text ?? string.Empty);
        EmailCalendarSecrets current = _emailCalendarService.Secrets;
        string password = ImapPasswordBox.Password;
        string icsUrl = CalendarIcsUrlBox.Password;
        var secrets = new EmailCalendarSecrets(
            ImapPassword: string.IsNullOrWhiteSpace(password)
                ? current.ImapPassword
                : EmailCalendarDiagnostics.NormalizeAppPassword(password, settings.ImapHost),
            CalendarIcsUrl: string.IsNullOrWhiteSpace(icsUrl) ? current.CalendarIcsUrl : icsUrl.Trim());
        if (settings.EmailEnabled && secrets.HasImapPassword &&
            !EmailCalendarGuards.TryValidateImap(settings.ImapHost, settings.ImapPort, settings.ImapUsername, out string? emailError))
        {
            IntegrationsFeedbackText.Text = emailError;
            return false;
        }
        if (settings.CalendarEnabled && secrets.HasCalendarIcsUrl &&
            !EmailCalendarGuards.TryValidateCalendarIcsUrl(secrets.CalendarIcsUrl, out _, out string? calendarError))
        {
            IntegrationsFeedbackText.Text = calendarError;
            return false;
        }
        _emailCalendarService.SaveSettings(settings);
        _emailCalendarService.SaveSecrets(secrets);
        ImapPasswordBox.Clear();
        CalendarIcsUrlBox.Clear();
        EmailCalendarStatus status = _emailCalendarService.GetStatus();
        IntegrationsFeedbackText.Text = (quiet ? "Impostazione applicata subito. " : "Collegamento salvato. ") +
            status.EmailMessage + " " + status.CalendarMessage;
        RefreshIntegrationSecretStates(status);
        SettingsChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    private void SaveIntegrations_Click(object sender, RoutedEventArgs e) => SaveIntegrations();

    private async void TestEmail_Click(object sender, RoutedEventArgs e)
    {
        if (_emailCalendarService is null || !SaveIntegrations(quiet: true)) return;
        EmailFeedbackText.Text = "Prova email in corso: leggo le ultime email in sola lettura…";
        EmailFeedbackText.Text = await _emailCalendarService.TestEmailAsync();
    }

    private async void TestCalendar_Click(object sender, RoutedEventArgs e)
    {
        if (_emailCalendarService is null || !SaveIntegrations(quiet: true)) return;
        CalendarFeedbackText.Text = "Prova calendario in corso: leggo i prossimi eventi…";
        CalendarFeedbackText.Text = await _emailCalendarService.TestCalendarAsync();
    }

    private void RefreshIntegrationSecretStates(EmailCalendarStatus status)
    {
        ImapSecretStateText.Text = status.HasSavedImapPassword
            ? "Password app già salvata in Grail (cifrata, non mostrata). Campo vuoto = la mantieni; scrivine una nuova per sostituirla."
            : "Nessuna password app salvata: creala in Google e incollala qui sopra, mai in chat.";
        RemoveImapPasswordButton.IsEnabled = status.HasSavedImapPassword;
        CalendarSecretStateText.Text = status.HasSavedCalendarIcsUrl
            ? "Indirizzo segreto iCal già salvato in Grail (cifrato, non mostrato). Campo vuoto = lo mantieni; incollane uno nuovo per sostituirlo."
            : "Nessun indirizzo segreto iCal salvato: copialo da Google Calendar e incollalo qui sopra, senza condividerlo.";
        RemoveCalendarIcsButton.IsEnabled = status.HasSavedCalendarIcsUrl;
    }

    private void RemoveImapPassword_Click(object sender, RoutedEventArgs e)
    {
        if (_emailCalendarService is null) return;
        _emailCalendarService.RemoveImapPassword();
        ImapPasswordBox.Clear();
        EmailFeedbackText.Text = "Password app rimossa da questo PC. Il calendario salvato non è stato toccato.";
        RefreshIntegrationSecretStates(_emailCalendarService.GetStatus());
        SettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    private void RemoveCalendarIcs_Click(object sender, RoutedEventArgs e)
    {
        if (_emailCalendarService is null) return;
        _emailCalendarService.RemoveCalendarIcsUrl();
        CalendarIcsUrlBox.Clear();
        CalendarFeedbackText.Text = "Indirizzo segreto iCal rimosso da questo PC. La password app salvata non è stata toccata.";
        RefreshIntegrationSecretStates(_emailCalendarService.GetStatus());
        SettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OpenGoogleAppPasswords_Click(object sender, RoutedEventArgs e) =>
        OpenExternalUrl(EmailCalendarDiagnostics.GoogleAppPasswordsUrl,
            msg => EmailFeedbackText.Text = msg + " Apri manualmente myaccount.google.com/apppasswords.");

    private void OpenGoogleSecurity_Click(object sender, RoutedEventArgs e) =>
        OpenExternalUrl("https://myaccount.google.com/security",
            msg => EmailFeedbackText.Text = msg + " Apri manualmente myaccount.google.com/security e attiva la verifica in due passaggi.");

    private void OpenGoogleCalendarSettings_Click(object sender, RoutedEventArgs e) =>
        OpenExternalUrl(EmailCalendarDiagnostics.GoogleCalendarSettingsUrl,
            msg => CalendarFeedbackText.Text = msg + " Apri Google Calendar, impostazioni, calendario scelto, Integra calendario.");

    private void ClearIntegrationSecrets_Click(object sender, RoutedEventArgs e)
    {
        _emailCalendarService?.ClearSecrets();
        ImapPasswordBox.Clear();
        CalendarIcsUrlBox.Clear();
        IntegrationsFeedbackText.Text = "Password app e indirizzo segreto iCal rimossi da questo PC.";
        if (_emailCalendarService is not null)
            RefreshIntegrationSecretStates(_emailCalendarService.GetStatus());
        SettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ShowAdvancedSettingsToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressImmediateSave) return;
        bool visible = ShowAdvancedSettingsToggle.IsChecked == true;
        SaveSettingsAllVisible(visible);
        RebuildSettingsNavigation(visible);
    }

    private void SettingsSearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        bool showAdv = ShowAdvancedSettingsToggle.IsChecked == true;
        string query = SettingsSearchBox.Text ?? string.Empty;
        if (!string.IsNullOrWhiteSpace(query) && !SettingsNavigation.IsPaneOpen)
        {
            _suppressPaneTracking = true;
            SettingsNavigation.IsPaneOpen = true;
            _suppressPaneTracking = false;
        }

        BuildSettingsNavigationMenu(query, showAdv);
    }

    private void ClearSettingsSearch_Click(object sender, RoutedEventArgs e)
    {
        SettingsSearchBox.Text = string.Empty;
        SettingsSearchBox.Focus();
    }

    private void SettingsNavigation_Navigating(Wpf.Ui.Controls.NavigationView sender, Wpf.Ui.Controls.NavigatingCancelEventArgs args)
    {
        args.Cancel = true;
    }

    private void SettingsNavigation_ItemInvoked(Wpf.Ui.Controls.NavigationView sender, RoutedEventArgs args)
    {
        if (args.OriginalSource is Wpf.Ui.Controls.NavigationViewItem { Tag: string key })
        {
            SelectSettingByKey(key);
        }
        else if (sender.SelectedItem is Wpf.Ui.Controls.NavigationViewItem { Tag: string selectedKey })
        {
            SelectSettingByKey(selectedKey);
        }
    }

    private void SettingsNavigation_PaneChanged(Wpf.Ui.Controls.NavigationView sender, RoutedEventArgs args)
    {
        if (!_suppressPaneTracking)
        {
            _settingsPaneAutoCollapsed = !sender.IsPaneOpen;
        }
    }

    private void GuidedSettingsSectionView_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        bool shouldCollapse = e.NewSize.Width < 740;
        if (shouldCollapse == _settingsPaneAutoCollapsed)
        {
            return;
        }

        _settingsPaneAutoCollapsed = shouldCollapse;
        _suppressPaneTracking = true;
        SettingsNavigation.IsPaneOpen = !shouldCollapse;
        _suppressPaneTracking = false;
    }

    private void RebuildSettingsNavigation(bool showAdvanced)
    {
        BuildSettingsNavigationMenu(SettingsSearchBox?.Text ?? string.Empty, showAdvanced);
    }

    private void SaveSettingsAllVisible(bool visible)
    {
        if (_firstRunStore is null)
        {
            return;
        }

        FirstRunState cur = _firstRunStore.Load();
        _firstRunStore.Save(cur with
        {
            SettingsAllVisible = visible,
            AdvancedSettingsVisible = visible
        });
    }

    private IReadOnlyList<string> PinnedSettingsKeys =>
        (_firstRunStore ?? new FirstRunConfigStore()).Load().PinnedSettingsKeys ?? [];

    private void TogglePinnedSetting(string key)
    {
        _firstRunStore ??= new FirstRunConfigStore();
        // Salvataggio automatico immediato, senza pulsante Salva: il pin
        // resta fissato per sempre finché l'utente non lo sfissa.
        _firstRunStore.Save(_firstRunStore.Load().TogglePinnedSetting(key));
        BuildSettingsNavigationMenu(
            SettingsSearchBox.Text ?? string.Empty,
            ShowAdvancedSettingsToggle.IsChecked == true);
    }

    public void RefreshThemeSelector(string preference)
    {
        ThemeSystemButton.Appearance = string.Equals(preference, "System", StringComparison.OrdinalIgnoreCase)
            ? Wpf.Ui.Controls.ControlAppearance.Primary
            : Wpf.Ui.Controls.ControlAppearance.Secondary;
        ThemeLightButton.Appearance = string.Equals(preference, "Light", StringComparison.OrdinalIgnoreCase)
            ? Wpf.Ui.Controls.ControlAppearance.Primary
            : Wpf.Ui.Controls.ControlAppearance.Secondary;
        ThemeDarkButton.Appearance = string.Equals(preference, "Dark", StringComparison.OrdinalIgnoreCase)
            ? Wpf.Ui.Controls.ControlAppearance.Primary
            : Wpf.Ui.Controls.ControlAppearance.Secondary;
    }

    private void ThemeSystem_Click(object sender, RoutedEventArgs e) =>
        ThemeRequested?.Invoke(this, "system");

    private void ThemeLight_Click(object sender, RoutedEventArgs e) =>
        ThemeRequested?.Invoke(this, "light");

    private void ThemeDark_Click(object sender, RoutedEventArgs e) =>
        ThemeRequested?.Invoke(this, "dark");

    /// <summary>
    /// Pallino di stato a destra di ogni voce: verde quando la funzione è
    /// attiva/configurata, ambra se da sistemare, grigio/rosso se spenta o
    /// mai configurata. Il pin sta accanto, senza togliere il pallino.
    /// </summary>
    private SolidColorBrush ResolveSettingDotBrush(string key)
    {
        try
        {
            FeatureHealthState state = key switch
            {
                "gemini" or "voice" => _keyStore is null
                    ? FeatureHealthState.Disabled
                    : GuidedSetupHelper.EvaluateGrailChatStatus(_keyStore, _groqKeyStore, _brainConfigStore).State,
                "github" => _syncService is null
                    ? FeatureHealthState.Disabled
                    : GuidedSetupHelper.EvaluateGitHubSyncStatus(_syncService).State,
                "agy" => _agyService is null
                    ? FeatureHealthState.Disabled
                    : GuidedSetupHelper.EvaluateAgyStatus(_agyService).State,
                "agentlink" => _agentLinkService is null
                    ? FeatureHealthState.Disabled
                    : GuidedSetupHelper.EvaluateAgentLinkStatus(_agentLinkService).State,
                "files" => _fileNavigationService is null
                    ? FeatureHealthState.Disabled
                    : GuidedSetupHelper.EvaluateFileNavigationStatus(_fileNavigationService).State,
                "observer" or "eyes" => FeatureHealthState.Active,
                "presence" => _presenceStore?.LoadSettings().WidgetEnabled == true
                    ? FeatureHealthState.Active
                    : FeatureHealthState.Disabled,
                "memory" => _memoryService?.GetSettings().Enabled == true
                    ? FeatureHealthState.Active
                    : FeatureHealthState.Disabled,
                "browser" => _browserCopilotService is { IsConnected: true }
                    ? FeatureHealthState.Active
                    : _browserCopilotService?.GetSettings().Enabled == true
                        ? FeatureHealthState.Misconfigured
                        : FeatureHealthState.Disabled,
                "remote" => _rustDeskService?.LastKnownStatus?.IsRunning == true ||
                            _rustDeskService?.GetSettings().Enabled == true
                    ? FeatureHealthState.Active
                    : FeatureHealthState.Disabled,
                "perception" => _perceptionService?.GetSettings().Enabled == true
                    ? FeatureHealthState.Active
                    : FeatureHealthState.Disabled,
                "integrations" => _integrationsStore.Load() is { EmailEnabled: true } or { CalendarEnabled: true }
                    ? FeatureHealthState.Active
                    : FeatureHealthState.Disabled,
                "worker" => _delegatedWorkerService?.Settings.Enabled == true
                    ? FeatureHealthState.Active
                    : FeatureHealthState.Disabled,
                "deps" or "checklist" or "skills" or "autonomy" or "wol" => FeatureHealthState.Active,
                _ => FeatureHealthState.Disabled
            };
            return state switch
            {
                FeatureHealthState.Active => UiStatusPalette.GreenDot,
                FeatureHealthState.Misconfigured => UiStatusPalette.AmberDot,
                FeatureHealthState.NotConfigured => UiStatusPalette.RedDot,
                _ => UiStatusPalette.GrayDot
            };
        }
        catch
        {
            return UiStatusPalette.GrayDot;
        }
    }

    private Wpf.Ui.Controls.NavigationViewItem BuildSettingNavItem(
        SettingsNavigationItem entry,
        IReadOnlyList<string> pinnedKeys)
    {
        var symbol = Enum.TryParse<Wpf.Ui.Controls.SymbolRegular>(entry.IconName, out var parsed)
            ? parsed
            : Wpf.Ui.Controls.SymbolRegular.Settings20;
        bool pinned = SettingsNavigationCatalog.IsPinned(entry.Key, pinnedKeys);

        var title = new TextBlock
        {
            Text = entry.Title,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        var dot = new Ellipse
        {
            Width = 8,
            Height = 8,
            Fill = ResolveSettingDotBrush(entry.Key),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 2, 0),
            ToolTip = "Pallino di stato: verde = attivo/configurato"
        };
        var pinSymbol = Enum.TryParse<Wpf.Ui.Controls.SymbolRegular>("Pin20", out var pinParsed)
            ? pinParsed
            : Wpf.Ui.Controls.SymbolRegular.Settings20;
        var pinButton = new Wpf.Ui.Controls.Button
        {
            Content = new Wpf.Ui.Controls.SymbolIcon(pinSymbol) { FontSize = 13 },
            Appearance = pinned
                ? Wpf.Ui.Controls.ControlAppearance.Primary
                : Wpf.Ui.Controls.ControlAppearance.Transparent,
            Padding = new Thickness(5, 3, 5, 3),
            Margin = new Thickness(4, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = pinned
                ? $"Sfissa {entry.Title}: torna nella sua posizione in ordine"
                : $"Fissa {entry.Title} in alto (resta fissata a ogni riavvio)"
        };
        string capturedKey = entry.Key;
        pinButton.Click += (_, e) =>
        {
            e.Handled = true;
            TogglePinnedSetting(capturedKey);
        };

        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(title, 0);
        Grid.SetColumn(dot, 1);
        Grid.SetColumn(pinButton, 2);
        row.Children.Add(title);
        row.Children.Add(dot);
        row.Children.Add(pinButton);

        var navItem = new Wpf.Ui.Controls.NavigationViewItem
        {
            Content = row,
            Icon = new Wpf.Ui.Controls.SymbolIcon(symbol),
            Tag = entry.Key,
            ToolTip = $"{entry.Title} — {entry.Description}",
            HorizontalContentAlignment = HorizontalAlignment.Stretch
        };
        navItem.Click += (_, _) => SelectSettingByKey(capturedKey);
        return navItem;
    }

    private void BuildSettingsNavigationMenu(string query, bool showAdvanced)
    {
        // Durante InitializeComponent i controlli nominati possono non
        // esistere ancora: il menu viene costruito subito dopo, nel ctor.
        if (SettingsNavigation is null || SettingsEmptySearchState is null ||
            ActiveSettingHeader is null || WizardTabs is null)
        {
            return;
        }

        IReadOnlyList<SettingsNavigationItem> matches = SettingsNavigationCatalog.Filter(query, showAdvanced);
        IReadOnlyList<string> pinnedKeys = PinnedSettingsKeys;
        IReadOnlyList<SettingsNavigationItem> ordered =
            SettingsNavigationCatalog.OrderWithPinned(matches, pinnedKeys);
        SettingsNavigation.MenuItems.Clear();
        _navItemsByKey.Clear();

        // Fissate in alto, in un blocco distinguibile; sotto, tutte le altre
        // voci in ordine di catalogo. La ricerca filtra entrambe le parti.
        List<SettingsNavigationItem> pinnedItems = ordered
            .Where(m => SettingsNavigationCatalog.IsPinned(m.Key, pinnedKeys))
            .ToList();
        if (pinnedItems.Count > 0)
        {
            SettingsNavigation.MenuItems.Add(new Wpf.Ui.Controls.NavigationViewItemHeader
            {
                Text = SettingsNavigationCatalog.GroupPinned
            });
            foreach (SettingsNavigationItem entry in pinnedItems)
            {
                Wpf.Ui.Controls.NavigationViewItem navItem = BuildSettingNavItem(entry, pinnedKeys);
                SettingsNavigation.MenuItems.Add(navItem);
                _navItemsByKey[entry.Key] = navItem;
            }
        }

        foreach (string group in SettingsNavigationCatalog.GroupOrder)
        {
            List<SettingsNavigationItem> groupItems = ordered
                .Where(m => m.Group == group &&
                            !SettingsNavigationCatalog.IsPinned(m.Key, pinnedKeys))
                .ToList();
            if (groupItems.Count == 0)
            {
                continue;
            }

            SettingsNavigation.MenuItems.Add(new Wpf.Ui.Controls.NavigationViewItemHeader
            {
                Text = group
            });

            foreach (SettingsNavigationItem entry in groupItems)
            {
                Wpf.Ui.Controls.NavigationViewItem navItem = BuildSettingNavItem(entry, pinnedKeys);
                SettingsNavigation.MenuItems.Add(navItem);
                _navItemsByKey[entry.Key] = navItem;
            }
        }

        bool isEmpty = matches.Count == 0;
        SettingsEmptySearchState.Visibility = isEmpty ? Visibility.Visible : Visibility.Collapsed;
        ActiveSettingHeader.Visibility = isEmpty ? Visibility.Collapsed : Visibility.Visible;
        WizardTabs.Visibility = isEmpty ? Visibility.Collapsed : Visibility.Visible;

        if (!isEmpty)
        {
            string targetKey = _navItemsByKey.ContainsKey(_activeStepKey)
                ? _activeStepKey
                : ordered[0].Key;
            SelectSettingByKey(targetKey);
        }
    }

    private void SelectSettingByKey(string stepKey)
    {
        SettingsNavigationItem entry = SettingsNavigationCatalog.FindByKey(stepKey);
        _activeStepKey = entry.Key;

        WizardTabs.SelectedItem = entry.Key switch
        {
            "github" => GitHubTab,
            "agy" => AgyTab,
            "agentlink" => AgentLinkTab,
            "files" => FilesTab,
            "wol" => WolTab,
            "observer" => ObserverTab,
            "presence" => PresenceTab,
            "memory" => MemoryTab,
            "integrations" => IntegrationsTab,
            "skills" => SkillsMcpTab,
            "perception" => PerceptionTab,
            "autonomy" => AutonomyTab,
            "voice" => GeminiLiveTab,
            "eyes" => CopilotEyesTab,
            "browser" => BrowserCopilotTab,
            "worker" => DelegatedWorkerTab,
            "remote" => RemoteAccessTab,
            "deps" => DependenciesTab,
            "checklist" => ChecklistTab,
            _ => GeminiTab
        };

        ActiveSettingGroupText.Text = entry.Group;
        ActiveSettingTitleText.Text = entry.Title;
        ActiveSettingDescriptionText.Text = entry.Description;

        foreach ((string key, Wpf.Ui.Controls.NavigationViewItem item) in _navItemsByKey)
        {
            item.IsActive = string.Equals(key, entry.Key, StringComparison.OrdinalIgnoreCase);
        }
    }

    private void RefreshTokenUsage_Click(object sender, RoutedEventArgs e) => RefreshTokenUsageDisplay();

    private void RefreshTokenUsageDisplay()
    {
        if (_chatService is null) return;
        var rows = _chatService.GetTokenUsageByProvider();
        if (rows.Count == 0)
        {
            TokenUsageSummaryText.Text = "Nessun utilizzo registrato finora.";
            return;
        }

        var lines = rows.Select(r =>
            $"• {r.Provider}: oggi ~{r.TodayTotalTokens:N0} token ({r.TodayCalls} risp.) · totale ~{r.AllTimeTotalTokens:N0} token ({r.TotalCalls} risp., in {r.TotalInputTokens:N0} / out {r.TotalOutputTokens:N0})");
        TokenUsageSummaryText.Text = string.Join(Environment.NewLine, lines);
    }

    private async void OllamaDownloadAdd_Click(object sender, RoutedEventArgs e)
    {
        if (_ollamaService is null) return;
        OllamaDownloadAddButton.IsEnabled = false;
        try
        {
            string? preferred = CustomModelBox.Text.Trim();
            if (string.IsNullOrWhiteSpace(preferred) || !CustomBaseUrlBox.Text.Contains("11434", StringComparison.OrdinalIgnoreCase))
            {
                preferred = null;
            }
            var progress = new Progress<string>(msg => Dispatcher.Invoke(() => CustomProviderFeedbackText.Text = msg));
            OllamaOperationResult res = await _ollamaService.DownloadAndAddAsync(preferred, progress);
            CustomProviderFeedbackText.Text = res.Message;
            if (res.IsSuccess)
            {
                RefreshAllFields();
                SettingsChanged?.Invoke(this, EventArgs.Empty);
            }
        }
        finally
        {
            OllamaDownloadAddButton.IsEnabled = true;
        }
    }

    private void ImmediateBrainToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressImmediateSave || _brainConfigStore is null) return;
        BrainSettings cur = _brainConfigStore.LoadSettings();
        _brainConfigStore.SaveSettings(cur with
        {
            EmergencyQuotaMode = EmergencyQuotaToggle.IsChecked == true,
            AllowCustomInAutoCascade = CustomInCascadeToggle.IsChecked == true
        });
        BrainSelectionFeedbackText.Text = "Impostazione applicata subito.";
        SettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ImmediateCustomToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressImmediateSave || _brainConfigStore is null) return;
        BrainSettings cur = _brainConfigStore.LoadSettings();
        CustomProviderSettings cp = cur.CustomProvider ?? new CustomProviderSettings();
        _brainConfigStore.SaveSettings(cur with { CustomProvider = cp with { Enabled = CustomEnabledToggle.IsChecked == true } });
        CustomProviderFeedbackText.Text = CustomEnabledToggle.IsChecked == true ? "Provider personalizzato attivato." : "Provider personalizzato disattivato.";
        SettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ImmediateGitHubToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressImmediateSave) return;
        SaveGitHubConfig_Click(sender, e);
    }

    private void ImmediateAgyToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressImmediateSave) return;
        SaveAgyConfig_Click(sender, e);
    }

    private void ImmediateAgentLinkToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressImmediateSave) return;
        SaveAgentLinkConfig_Click(sender, e);
    }

    private void ImmediatePresenceToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressImmediateSave) return;
        SavePresenceSettings_Click(sender, e);
    }

    private void ImmediateMemoryToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressImmediateSave) return;
        SaveMemorySettings_Click(sender, e);
    }

    private sealed record MemoryFactViewItem(string Id, string Category, string Content, string HeaderLabel);

    private static void OpenExternalUrl(string url, Action<string> onError)
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = url,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            onError($"Impossibile aprire il browser su {url}: {ex.Message}");
        }
    }
}

