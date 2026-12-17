using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using Grail.Core.AgentLink;
using Grail.Core.Antigravity;
using Grail.Core.Chat;
using Grail.Core.Config;
using Grail.Core.FileNavigation;
using Grail.Core.Gemini;
using Grail.Core.Observer;
using Grail.Core.Power;
using Grail.Core.Presence;
using Grail.Core.Sync;

namespace Grail.App.Views;

public partial class GuidedSettingsSectionView : UserControl
{
    private GeminiApiKeyStore? _keyStore;
    private GroqApiKeyStore? _groqKeyStore;
    private ChatService? _chatService;
    private EncryptedReportSyncService? _syncService;
    private PeriodicReportBackupScheduler? _backupScheduler;
    private AntigravityCliService? _agyService;
    private AgentLinkBridgeService? _agentLinkService;
    private OnlineEndpointsConfigStore? _onlineEndpointsStore;
    private FileNavigationService? _fileNavigationService;
    private IWakeOnLanInspector? _wolInspector;
    private BackgroundObserverService? _observerService;
    private PresenceConfigStore? _presenceStore;

    private string? _lastGroqError;
    private string? _lastGeminiError;
    private string? _lastGitHubError;
    private string? _lastAgyError;
    private string? _lastAgentLinkError;
    private string? _lastFilesError;

    public event EventHandler? SettingsChanged;
    public event EventHandler<(string SectionName, string ErrorMessage)>? SendErrorToChatRequested;

    public GuidedSettingsSectionView()
    {
        InitializeComponent();
    }

    public void Initialize(
        GeminiApiKeyStore keyStore,
        GroqApiKeyStore groqKeyStore,
        ChatService chatService,
        EncryptedReportSyncService syncService,
        PeriodicReportBackupScheduler backupScheduler,
        AntigravityCliService agyService,
        AgentLinkBridgeService agentLinkService,
        OnlineEndpointsConfigStore onlineEndpointsStore,
        FileNavigationService fileNavigationService,
        IWakeOnLanInspector? wolInspector = null,
        BackgroundObserverService? observerService = null,
        PresenceConfigStore? presenceStore = null)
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
        if (_observerService is not null)
        {
            _observerService.CheckCompleted += (_, result) =>
                Dispatcher.Invoke(() => UpdateObserverLastCheckDisplay(result));
        }

        NewWorkspaceParentBox.Text = GuidedSetupHelper.GetDefaultWorkspacesParentDirectory();
        RefreshAllFields(prefillDetectedValues: true);
    }

    public void OpenStep(string stepKey)
    {
        RefreshAllFields(prefillDetectedValues: true);
        WizardTabs.SelectedItem = stepKey switch
        {
            "github" => GitHubTab,
            "agy" => AgyTab,
            "agentlink" => AgentLinkTab,
            "files" => FilesTab,
            "wol" => WolTab,
            "observer" => ObserverTab,
            "presence" => PresenceTab,
            _ => GeminiTab
        };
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

    public void RefreshAllFields(bool prefillDetectedValues = false)
    {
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
            AllowedFoldersListBox.ItemsSource = _fileNavigationService.GetSettings().AllowedFolders;
        }

        RefreshWolInfo();
        RefreshObserverInfo();
        RefreshPresenceInfo();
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
                AutoBackupIntervalHours: current.AutoBackupIntervalHours);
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

    // --- 3) AGY CLI ---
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
            string created = AntigravityCliService.EnsureDefaultChatWorkspace();
            AgyChatWorkspaceBox.Text = created;
            List<string> lines = AgyWorkspacesBox.Text
                .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .ToList();
            if (!lines.Any(l => string.Equals(l, created, StringComparison.OrdinalIgnoreCase)))
            {
                lines.Add(created);
                AgyWorkspacesBox.Text = string.Join(Environment.NewLine, lines);
            }

            ClearAgyError($"Cartella chat dedicata pronta: {created}. Clicca 'Salva configurazione AGY' per confermare.");
        }
        catch (Exception ex)
        {
            SetAgyError($"Impossibile creare la cartella chat dedicata: {ex.Message}");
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
                chatWorkspace = AntigravityCliService.EnsureDefaultChatWorkspace(chatWorkspace);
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

            var updated = new AgentLinkSettings(
                Enabled: AgentLinkEnabledCheckBox.IsChecked == true,
                BackendBaseUrl: AgentLinkUrlBox.Text.Trim(),
                DeviceId: AgentLinkDeviceIdBox.Text.Trim(),
                PollIntervalSeconds: pollSec,
                AutoPollEnabled: AgentLinkAutoPollCheckBox.IsChecked == true);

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

            if (updated.Enabled && updated.AutoPollEnabled)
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
            SendErrorToChatRequested?.Invoke(this, ("Impostazioni AGY CLI", _lastAgyError));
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
        AddAuthorizedFolderCore(Path.Combine(profile, "Downloads"));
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

        ObserverSettings s = _observerService.GetSettings();
        ObserverEnabledToggle.IsChecked = s.Enabled;
        ObserverNotifyWindowsToggle.IsChecked = s.NotifyWindows;
        ObserverNotifyAgentLinkToggle.IsChecked = s.NotifyAgentLink;
        ObserverIntervalMinutesBox.Text = s.IntervalMinutes.ToString(CultureInfo.InvariantCulture);
        ObserverDiskPercentBox.Text = s.DiskFreePercentThreshold.ToString(CultureInfo.InvariantCulture);
        ObserverDiskGbBox.Text = s.DiskFreeGbThreshold.ToString(CultureInfo.InvariantCulture);
        ObserverRamPercentBox.Text = s.RamUsedPercentThreshold.ToString(CultureInfo.InvariantCulture);
        ObserverEventErrorsBox.Text = s.EventLogErrorsThreshold.ToString(CultureInfo.InvariantCulture);
        ObserverFailedLoginsBox.Text = s.FailedLoginsThreshold.ToString(CultureInfo.InvariantCulture);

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
        nameof(ObserverRunOutcome.SkippedDisabled) => "Saltato (disattivato)",
        nameof(ObserverRunOutcome.BlockedByKillSwitch) => "Bloccato (stop emergenza attivo)",
        nameof(ObserverRunOutcome.Failed) => "Errore durante il controllo",
        _ => "Completato"
    };

    private void SaveObserverSettings_Click(object sender, RoutedEventArgs e)
    {
        if (_observerService is null)
        {
            return;
        }

        if (!int.TryParse(ObserverIntervalMinutesBox.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int intervalMin) ||
            !int.TryParse(ObserverDiskPercentBox.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int diskPct) ||
            !int.TryParse(ObserverDiskGbBox.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int diskGb) ||
            !int.TryParse(ObserverRamPercentBox.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int ramPct) ||
            !int.TryParse(ObserverEventErrorsBox.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int eventErr) ||
            !int.TryParse(ObserverFailedLoginsBox.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int failedLogins))
        {
            ObserverFeedbackText.Text = "Inserisci solo numeri interi validi per cadenza e soglie.";
            return;
        }

        ObserverSettings current = _observerService.GetSettings();
        ObserverSettings updated = current with
        {
            Enabled = ObserverEnabledToggle.IsChecked == true,
            NotifyWindows = ObserverNotifyWindowsToggle.IsChecked == true,
            NotifyAgentLink = ObserverNotifyAgentLinkToggle.IsChecked == true,
            IntervalMinutes = intervalMin,
            DiskFreePercentThreshold = diskPct,
            DiskFreeGbThreshold = diskGb,
            RamUsedPercentThreshold = ramPct,
            EventLogErrorsThreshold = eventErr,
            FailedLoginsThreshold = failedLogins
        };

        try
        {
            ObserverSettings saved = _observerService.UpdateSettings(updated, "ui");
            RefreshObserverInfo();
            ObserverFeedbackText.Text = saved.Enabled
                ? $"Impostazioni salvate. Osservatore attivo ogni {saved.IntervalMinutes} minuti."
                : "Impostazioni salvate. Osservatore automatico disattivato.";
            SettingsChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            ObserverFeedbackText.Text = $"Errore durante il salvataggio: {ex.Message}";
        }
    }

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

