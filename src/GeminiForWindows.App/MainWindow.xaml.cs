using System.Collections.ObjectModel;
using System.Net.Http;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using GeminiForWindows.Core.Chat;
using GeminiForWindows.Core.Config;
using GeminiForWindows.Core.Gemini;
using GeminiForWindows.Core.Policy;
using GeminiForWindows.Core.Storage;
using GeminiForWindows.Core.Tools;
using GeminiForWindows.Tools;
using GeminiForWindows.Tools.Security;

namespace GeminiForWindows.App;

public partial class MainWindow : Window
{
    private static readonly HttpClient SharedHttpClient = new()
    {
        Timeout = TimeSpan.FromSeconds(30)
    };

    private static readonly SolidColorBrush KillSwitchReadyBrush = new(Color.FromRgb(0xB7, 0x1C, 0x1C));
    private static readonly SolidColorBrush KillSwitchEngagedBrush = new(Color.FromRgb(0x2E, 0x7D, 0x32));

    private readonly GeminiApiKeyStore _keyStore;
    private readonly ChatService _chatService;
    private readonly ObservableCollection<ChatMessageViewItem> _messages = [];
    private string _activeConversationId = string.Empty;

    public MainWindow()
    {
        InitializeComponent();
        _keyStore = new GeminiApiKeyStore(new DpapiByteProtector());
        var geminiClient = new GeminiClient(SharedHttpClient);
        var chatStore = new SqliteChatStore();
        var policyEngine = new PolicyEngine(new KillSwitch(), new WpfConfirmationHandler(this));
        _chatService = new ChatService(
            _keyStore,
            geminiClient,
            chatStore,
            ToolsCatalog.CreateReadOnlyRegistry(),
            policyEngine: policyEngine);

        MessagesList.ItemsSource = _messages;

        bool isKeyConfigured = RefreshStatus();
        ConfigExpander.IsExpanded = !isKeyConfigured;
        UpdateKillSwitchVisuals();
        LoadActiveConversation();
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

    private void KillSwitch_Click(object sender, RoutedEventArgs e)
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
        SetChatInputEnabled(!engaged);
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
