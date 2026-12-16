using System.Net.Http;
using System.Windows;
using GeminiForWindows.Core.Config;
using GeminiForWindows.Core.Gemini;
using GeminiForWindows.Tools.Security;

namespace GeminiForWindows.App;

public partial class MainWindow : Window
{
    private static readonly HttpClient SharedHttpClient = new()
    {
        Timeout = TimeSpan.FromSeconds(20)
    };

    private readonly GeminiApiKeyStore _keyStore;
    private readonly GeminiClient _geminiClient;

    public MainWindow()
    {
        InitializeComponent();
        _keyStore = new GeminiApiKeyStore(new DpapiByteProtector());
        _geminiClient = new GeminiClient(SharedHttpClient);
        RefreshStatus();
    }

    private void RefreshStatus()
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
        }
        catch (InvalidOperationException ex)
        {
            KeySourceText.Text = "Origine chiave: Errore DPAPI";
            StatusText.Text = ex.Message;
        }
    }

    private void SaveDpapi_Click(object sender, RoutedEventArgs e)
    {
        string rawKey = ApiKeyPasswordBox.Password;
        ApiKeyPasswordBox.Clear();

        if (string.IsNullOrWhiteSpace(rawKey))
        {
            StatusText.Text = "Inserisci una chiave API valida prima di salvare in DPAPI.";
            return;
        }

        _keyStore.SaveToDpapi(rawKey);
        RefreshStatus();
        StatusText.Text = "Chiave salvata in DPAPI per l'utente corrente (fuori dal repository).";
    }

    private void ClearDpapi_Click(object sender, RoutedEventArgs e)
    {
        _keyStore.ClearDpapi();
        RefreshStatus();
        StatusText.Text = "Eventuale chiave salvata in DPAPI rimossa.";
    }

    private async void TestConnection_Click(object sender, RoutedEventArgs e)
    {
        TestConnectionButton.IsEnabled = false;
        StatusText.Text = "Test di connessione free tier in corso...";

        try
        {
            ApiKeyResolution resolution = _keyStore.ResolveApiKey();
            string model = _keyStore.ResolveModel();
            GeminiConnectionResult result = await _geminiClient.TestConnectionAsync(resolution.ApiKey, model);

            StatusText.Text = string.IsNullOrWhiteSpace(result.ReplyPreview)
                ? result.Message
                : $"{result.Message} Risposta: {result.ReplyPreview}";
        }
        catch (InvalidOperationException ex)
        {
            StatusText.Text = ex.Message;
        }
        finally
        {
            TestConnectionButton.IsEnabled = true;
            RefreshStatus();
        }
    }
}
