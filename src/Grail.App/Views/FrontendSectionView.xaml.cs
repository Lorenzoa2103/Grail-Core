using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using Grail.Core.AgentLink;
using Grail.Core.Config;

namespace Grail.App.Views;

public partial class FrontendSectionView : UserControl
{
    private OnlineEndpointsConfigStore? _endpointsStore;
    private AgentLinkBridgeService? _agentLinkService;
    private Func<Task<OnlineBackendHealthResult>>? _checkBackendHealthAsync;
    private string? _lastError;

    public event EventHandler? OnlineEndpointsChanged;
    public event EventHandler<(string SectionName, string ErrorMessage)>? SendErrorToChatRequested;

    public FrontendSectionView()
    {
        InitializeComponent();
    }

    public void Initialize(
        OnlineEndpointsConfigStore endpointsStore,
        AgentLinkBridgeService agentLinkService,
        Func<Task<OnlineBackendHealthResult>> checkBackendHealthAsync)
    {
        _endpointsStore = endpointsStore;
        _agentLinkService = agentLinkService;
        _checkBackendHealthAsync = checkBackendHealthAsync;

        RefreshUiState();
    }

    public void RefreshUiState()
    {
        if (_endpointsStore is null)
        {
            return;
        }

        string agentLinkUrl = _agentLinkService?.GetSettings().BackendBaseUrl ?? string.Empty;
        string effectiveBackend = _endpointsStore.ResolveBackendUrl(agentLinkUrl);
        string effectiveDashboard = _endpointsStore.ResolveDashboardUrl();

        OnlineBackendUrlTextBox.Text = effectiveBackend;
        OnlineDashboardUrlTextBox.Text = effectiveDashboard;
        UpdateDashboardHint(effectiveDashboard);
    }

    public void UpdateBackendHealthStatus(OnlineBackendHealthResult result)
    {
        if (result.IsReachable)
        {
            ClearError(result.Summary);
        }
        else
        {
            OnlineEndpointsStatusText.Text = result.Summary;
        }
    }

    public void OpenDashboard()
    {
        if (_endpointsStore is null)
        {
            return;
        }

        string dashboardUrl = _endpointsStore.ResolveDashboardUrl();
        if (!OnlineEndpointsConfigStore.TryNormalizeHttpsOriginUrl(dashboardUrl, out string normalized, out _))
        {
            SetError("Inserisci prima il dominio Cloudflare HTTPS della tua dashboard (es. https://tuo-progetto.pages.dev) e clicca 'Salva indirizzi online'.");
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = normalized,
                UseShellExecute = true
            });
            ClearError($"Dashboard online aperta nel browser: {normalized}");
        }
        catch (Exception ex)
        {
            SetError($"Impossibile aprire il browser su {normalized}: {ex.Message}");
        }
    }

    private void UpdateDashboardHint(string dashboardUrl)
    {
        if (!string.IsNullOrWhiteSpace(dashboardUrl))
        {
            DashboardTargetHintText.Text = $"Aprirà nel browser la tua dashboard Cloudflare: {dashboardUrl}";
            OpenDashboardButton.IsEnabled = true;
        }
        else
        {
            DashboardTargetHintText.Text = "Inserisci qui sotto il dominio Cloudflare HTTPS (es. https://tuo-progetto.pages.dev) e salva per attivare il pulsante.";
            OpenDashboardButton.IsEnabled = true;
        }
    }

    private void OpenDashboard_Click(object sender, RoutedEventArgs e) => OpenDashboard();

    private void SaveOnlineEndpoints_Click(object sender, RoutedEventArgs e)
    {
        if (_endpointsStore is null)
        {
            return;
        }

        string rawDashboard = OnlineDashboardUrlTextBox.Text.Trim();
        string rawBackend = OnlineBackendUrlTextBox.Text.Trim();

        try
        {
            _endpointsStore.SaveSettings(new OnlineEndpointsSettings(
                BackendBaseUrl: rawBackend,
                DashboardUrl: rawDashboard));

            // Keep AgentLink URL aligned when user updates the online backend URL.
            if (_agentLinkService is not null && !string.IsNullOrWhiteSpace(rawBackend))
            {
                AgentLinkSettings current = _agentLinkService.GetSettings();
                if (string.IsNullOrWhiteSpace(current.BackendBaseUrl) ||
                    !string.Equals(current.BackendBaseUrl, _endpointsStore.ResolveBackendUrl(), StringComparison.OrdinalIgnoreCase))
                {
                    _agentLinkService.UpdateSettings(
                        current with { BackendBaseUrl = _endpointsStore.ResolveBackendUrl() },
                        triggerSource: "online_endpoints_save");
                }
            }

            RefreshUiState();
            ClearError("Indirizzi online salvati correttamente.");
            OnlineEndpointsChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            SetError(ex.Message);
        }
    }

    private async void CheckOnlineBackend_Click(object sender, RoutedEventArgs e)
    {
        if (_checkBackendHealthAsync is null)
        {
            return;
        }

        CheckOnlineBackendButton.IsEnabled = false;
        OnlineEndpointsStatusText.Text = "Controllo connessione con il backend online in corso...";
        try
        {
            OnlineBackendHealthResult result = await _checkBackendHealthAsync();
            if (result.IsReachable)
            {
                ClearError(result.Summary);
            }
            else
            {
                SetError(result.Summary);
            }
        }
        finally
        {
            CheckOnlineBackendButton.IsEnabled = true;
        }
    }

    private void SendErrorToChat_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(_lastError))
        {
            SendErrorToChatRequested?.Invoke(this, ("Dashboard Web e Servizi Online", _lastError));
        }
    }

    private void SetError(string message)
    {
        _lastError = message;
        OnlineEndpointsStatusText.Text = message;
        SendErrorToChatButton.Visibility = Visibility.Visible;
    }

    private void ClearError(string statusMessage)
    {
        _lastError = null;
        OnlineEndpointsStatusText.Text = statusMessage;
        SendErrorToChatButton.Visibility = Visibility.Collapsed;
    }
}
