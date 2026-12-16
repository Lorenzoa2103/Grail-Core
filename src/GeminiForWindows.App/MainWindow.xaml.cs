using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Net.Http;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using GeminiForWindows.App.Native;
using GeminiForWindows.Core.Chat;
using GeminiForWindows.Core.Config;
using GeminiForWindows.Core.Gemini;
using GeminiForWindows.Core.Policy;
using GeminiForWindows.Core.Snapshot;
using GeminiForWindows.Core.Storage;
using GeminiForWindows.Core.Tools;
using GeminiForWindows.Core.Voice;
using GeminiForWindows.Tools;
using GeminiForWindows.Tools.Audio;
using GeminiForWindows.Tools.Security;
using GeminiForWindows.Tools.Snapshot;
using GeminiForWindows.Tools.System;

namespace GeminiForWindows.App;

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

    private readonly GeminiApiKeyStore _keyStore;
    private readonly ChatService _chatService;
    private readonly VoiceSessionService _voiceService;
    private readonly SystemSnapshotService _snapshotService;
    private readonly WindowsStartupManager _startupManager;
    private readonly GlobalHotkeyManager _hotkeyManager = new();
    private readonly TrayIconController _trayIcon;
    private readonly ObservableCollection<ChatMessageViewItem> _messages = [];
    private string _activeConversationId = string.Empty;
    private HwndSource? _hwndSource;
    private bool _isExplicitExit;

    public MainWindow()
    {
        InitializeComponent();
        _keyStore = new GeminiApiKeyStore(new DpapiByteProtector());
        var geminiClient = new GeminiClient(SharedHttpClient);
        var chatStore = new SqliteChatStore();
        _snapshotService = new SystemSnapshotService(new WindowsSystemSnapshotCollector(), chatStore);
        var policyEngine = new PolicyEngine(new KillSwitch(), new WpfConfirmationHandler(this));
        ToolRegistry toolRegistry = ToolsCatalog.CreateDefaultRegistry(_snapshotService);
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
        StartupCheckBox.IsChecked = _startupManager.IsEnabled();

        bool isKeyConfigured = RefreshStatus();
        ConfigExpander.IsExpanded = !isKeyConfigured;
        UpdateKillSwitchVisuals();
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
                ApiKeySource.Dpapi => "Origine chiave: DPAPI utente corrente (%LOCALAPPDATA%\\GeminiForWindows)",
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
            bool changed = _startupManager.SetEnabled(requested);
            if (changed)
            {
                ConfigStatusText.Text = requested
                    ? "Avvio automatico con Windows attivato (opt-in registrato in audit)."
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

    private void SetChatInputEnabled(bool enabled)
    {
        bool allow = enabled && !_chatService.KillSwitch.IsEngaged;
        SendButton.IsEnabled = allow;
        NewChatButton.IsEnabled = allow;
        MessageInputBox.IsEnabled = allow;
        TestConnectionButton.IsEnabled = allow;
        VoiceToggleButton.IsEnabled = !_chatService.KillSwitch.IsEngaged;
    }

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
                    "GeminiForWindows — Conferma Azione",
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
}
