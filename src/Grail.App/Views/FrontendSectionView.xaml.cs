using System.Diagnostics;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using Grail.Core.AgentLink;
using Grail.Core.Config;
using Grail.Core.Integrations;
using Grail.Core.Remote;

namespace Grail.App.Views;

public partial class FrontendSectionView : UserControl
{
    private OnlineEndpointsConfigStore? _endpointsStore;
    private AgentLinkBridgeService? _agentLinkService;
    private Func<Task<OnlineBackendHealthResult>>? _checkBackendHealthAsync;
    private Pc2ScreenProjectionService? _pc2ScreenService;
    private TailscaleService? _tailscaleService;
    private TailscaleRouteCoordinator? _routeCoordinator;
    private FirstRunConfigStore? _firstRunStore;
    private bool _suppressScreenToggle;
    private string? _lastError;

    public event EventHandler? OnlineEndpointsChanged;
    public event EventHandler? Pc2StateChanged;
    public event EventHandler<(string SectionName, string ErrorMessage)>? SendErrorToChatRequested;

    public FrontendSectionView()
    {
        InitializeComponent();
    }

    public void Initialize(
        OnlineEndpointsConfigStore endpointsStore,
        AgentLinkBridgeService agentLinkService,
        Func<Task<OnlineBackendHealthResult>> checkBackendHealthAsync,
        Pc2ScreenProjectionService? pc2ScreenService = null,
        TailscaleService? tailscaleService = null,
        TailscaleRouteCoordinator? routeCoordinator = null,
        FirstRunConfigStore? firstRunStore = null)
    {
        _endpointsStore = endpointsStore;
        _agentLinkService = agentLinkService;
        _checkBackendHealthAsync = checkBackendHealthAsync;
        _pc2ScreenService = pc2ScreenService;
        _tailscaleService = tailscaleService;
        _routeCoordinator = routeCoordinator;
        _firstRunStore = firstRunStore;

        RefreshUiState();
        if (_pc2ScreenService is not null)
        {
            UpdateScreenProjectionStatus(_pc2ScreenService.Status);
        }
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

    public void UpdateScreenProjectionStatus(Pc2ScreenProjectionStatus status)
    {
        _suppressScreenToggle = true;
        try
        {
            EnableScreenProjectionToggle.IsChecked = status.Enabled;
        }
        finally
        {
            _suppressScreenToggle = false;
        }

        ScreenProjectionBadgeText.Text = status.State switch
        {
            Pc2ScreenProjectionState.Streaming => "In diretta (Tailscale)",
            Pc2ScreenProjectionState.PausedPrivacy => "Oscurata per privacy",
            Pc2ScreenProjectionState.BlockedKillSwitch => "Stop emergenza",
            Pc2ScreenProjectionState.StandbyWaitingViewer => "Pronta",
            Pc2ScreenProjectionState.Error => "Errore",
            _ => "Spenta"
        };
        ScreenProjectionStatusText.Text = status.Message;
    }

    public void UpdateTailscaleStatus(TailscaleStatusSnapshot status)
    {
        TailscaleBadgeText.Text = status.State switch
        {
            TailscaleConnectionState.Connected => "Connessa",
            TailscaleConnectionState.NeedsLogin => "Accesso richiesto",
            TailscaleConnectionState.Stopped => "Spenta",
            TailscaleConnectionState.NotInstalled => "Non installato",
            _ => "Non disponibile"
        };
        TailscaleStatusText.Text = status.Summary;
        InstallTailscaleButton.IsEnabled = !status.IsInstalled;
    }

    private void EnableScreenProjectionToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressScreenToggle || _pc2ScreenService is null)
        {
            return;
        }

        bool enabled = EnableScreenProjectionToggle.IsChecked == true;
        // Task 68: spegnimento manuale esplicito salvato e rispettato ai
        // riavvii; altrimenti la proiezione riparte attiva da sola.
        if (_firstRunStore is not null)
        {
            FirstRunState cur = _firstRunStore.Load();
            _firstRunStore.Save(cur with { ScreenProjectionManuallyDisabled = !enabled });
        }

        Pc2ScreenProjectionStatus status = _pc2ScreenService.SetEnabled(enabled);
        UpdateScreenProjectionStatus(status);
        Pc2StateChanged?.Invoke(this, EventArgs.Empty);
    }

    private async void CheckTailscale_Click(object sender, RoutedEventArgs e)
    {
        if (_tailscaleService is null)
        {
            return;
        }

        CheckTailscaleButton.IsEnabled = false;
        TailscaleStatusText.Text = "Verifica Tailscale e dashboard in corso...";
        try
        {
            TailscaleVerificationResult result = await VerifyTailscaleAsync();
            TailscaleStatusText.Text = result.Summary;
            TailscaleVerificationText.Text = string.Join("\n", result.Rows.Select(r =>
                $"{(r.IsOk ? "✓" : r.IsUnknown ? "?" : "✗")} {r.Label}: {r.Detail}" +
                (r.IsOk ? string.Empty : $" Rimediо: {r.Remedy}").Replace("Rimediо", "Rimedio")));
            TailscaleBadgeText.Text = result.IsReady ? "Pronto" : "Da sistemare";
            if (!string.IsNullOrWhiteSpace(result.DirectAddress))
            {
                TailscaleAddressTextBox.Text = result.DirectAddress;
                CopyTailscaleAddressButton.IsEnabled = true;
            }
            else
            {
                TailscaleAddressTextBox.Text = "Non pronto: completa i passaggi segnati ✗ qui sopra.";
                CopyTailscaleAddressButton.IsEnabled = false;
            }

            Pc2StateChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            TailscaleStatusText.Text = $"Verifica non riuscita: {ex.Message}";
        }
        finally
        {
            CheckTailscaleButton.IsEnabled = true;
        }
    }

    private async Task<TailscaleVerificationResult> VerifyTailscaleAsync()
    {
        var rows = new List<TailscaleVerificationRow>();
        TailscaleStatusSnapshot ts = await _tailscaleService!.CheckStatusAsync();
        UpdateTailscaleStatus(ts);

        rows.Add(new TailscaleVerificationRow(
            "Tailscale installato", ts.IsInstalled, false,
            ts.IsInstalled ? "presente su questo PC." : "non trovato su questo PC.",
            "premi Installa Tailscale qui sopra, poi accedi col tuo account."));
        rows.Add(new TailscaleVerificationRow(
            "Connesso / accesso fatto", ts.IsConnected, false,
            ts.IsConnected ? "rete privata attiva." : ts.Summary,
            "apri Tailscale nella barra di sistema, accedi con lo stesso account del telefono e attiva la connessione."));

        bool magicOk = !string.IsNullOrWhiteSpace(ts.DeviceDnsName) || !string.IsNullOrWhiteSpace(ts.MagicDnsSuffix);
        rows.Add(new TailscaleVerificationRow(
            "MagicDNS", magicOk, !magicOk && ts.IsConnected,
            magicOk ? $"nome del PC: {ts.DeviceDnsName ?? ts.MagicDnsSuffix}." : "non determinabile dal PC o non attivo.",
            "apri login.tailscale.com/admin/dns e attiva MagicDNS, poi ripeti la verifica."));

        bool? cert = ts.HttpsCertificatesEnabled;
        rows.Add(new TailscaleVerificationRow(
            "Certificati HTTPS", cert == true, cert is null,
            cert == true ? "attivi per la tua rete." : cert == false ? "non attivi." : "non determinabile dal PC.",
            "in login.tailscale.com/admin/dns attiva HTTPS Certificates → Enable HTTPS e conferma, poi ripeti la verifica."));

        RemoteRouteStatusSnapshot? route = null;
        if (_routeCoordinator is not null && ts.IsConnected)
        {
            TailscaleDirectSettings settings = _routeCoordinator.GetSettings();
            route = await _routeCoordinator.UpdateSettingsAndReconcileAsync(settings with { Enabled = true });
        }

        bool serveOk = !string.IsNullOrWhiteSpace(route?.DirectDnsUrl);
        rows.Add(new TailscaleVerificationRow(
            "Ponte HTTPS (tailscale serve)", serveOk, false,
            serveOk ? $"attivo su {route!.DirectDnsUrl}." : route?.ServeMessage ?? route?.Summary ?? "servizio diretto non avviato.",
            "controlla MagicDNS e certificati HTTPS qui sopra; Grail non ruba porte occupate da altri programmi."));

        bool localOk = _routeCoordinator?.DirectServerStatus.IsRunning == true;
        string localDetail = localOk ? "in ascolto sulla rete privata." : "non in ascolto.";
        if (localOk && _routeCoordinator is not null)
        {
            int port = _routeCoordinator.DirectServerStatus.Port;
            localOk = await ProbeHealthAsync($"http://127.0.0.1:{port}/health");
            localDetail = localOk ? $"risponde in locale (porta {port})." : $"non risponde in locale (porta {port}).";
        }

        rows.Add(new TailscaleVerificationRow(
            "Servizio Grail sul PC", localOk, false, localDetail,
            "riavvia Grail; se resta fermo controlla lo Stop emergenza."));

        bool httpsOk = serveOk && await ProbeHealthAsync(route!.DirectDnsUrl!.TrimEnd('/') + "/health");
        DateTimeOffset? lastDashboard = _routeCoordinator?.LastDashboardRequestUtc;
        bool dashboardSeen = lastDashboard.HasValue;
        rows.Add(new TailscaleVerificationRow(
            "Dashboard arriva al PC", httpsOk && dashboardSeen, httpsOk && !dashboardSeen,
            !httpsOk
                ? "l'indirizzo HTTPS non risponde dal PC."
                : dashboardSeen
                    ? $"ultima richiesta della dashboard: {lastDashboard!.Value.ToLocalTime():HH:mm:ss}."
                    : "indirizzo HTTPS pronto, ma la dashboard non è ancora arrivata fin qui.",
            "copia l'indirizzo qui sotto, incollalo nella dashboard web nel campo indirizzo diretto e apri la pagina PC2; telefono e PC devono essere nella stessa rete Tailscale."));

        bool ready = rows.Take(6).All(r => r.IsOk);
        string summary = ready
            ? dashboardSeen
                ? "Tutto pronto: proiezione schermo via Tailscale diretto attiva e dashboard già arrivata al PC."
                : "Pronto dal lato PC: copia l'indirizzo qui sotto nella dashboard web per completare il giro."
            : "Proiezione schermo non disponibile finché i passaggi segnati ✗ non sono a posto. Dati e comandi possono usare Render; per controllare il PC usa RustDesk da telefono.";
        return new TailscaleVerificationResult(ready, summary, serveOk ? route!.DirectDnsUrl : null, rows);
    }

    private static async Task<bool> ProbeHealthAsync(string url)
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(6) };
            using HttpResponseMessage response = await http.GetAsync(url);
            return response.IsSuccessStatusCode;
        }
        catch
        {
            return false;
        }
    }

    private void OpenTailscaleAdmin_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "https://login.tailscale.com/admin/dns",
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            TailscaleStatusText.Text = $"Impossibile aprire il browser: {ex.Message} Apri a mano login.tailscale.com/admin/dns.";
        }
    }

    private void CopyTailscaleAddress_Click(object sender, RoutedEventArgs e)
    {
        string address = TailscaleAddressTextBox.Text.Trim();
        if (address.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            Clipboard.SetText(address);
            TailscaleStatusText.Text = "Indirizzo copiato: incollalo nella dashboard web nel campo indirizzo diretto Tailscale.";
        }
    }

    private async void InstallTailscale_Click(object sender, RoutedEventArgs e)
    {
        if (_tailscaleService is null)
        {
            return;
        }

        InstallTailscaleButton.IsEnabled = false;
        CheckTailscaleButton.IsEnabled = false;
        TailscaleStatusText.Text = "Installazione guidata Tailscale in corso...";
        try
        {
            TailscaleInstallResult result = await _tailscaleService.InstallGuidedAsync();
            TailscaleStatusText.Text = result.Message;
            TailscaleStatusSnapshot status = await _tailscaleService.CheckStatusAsync();
            UpdateTailscaleStatus(status);
            TailscaleStatusText.Text = result.Message + " Ora accedi a Tailscale e premi Verifica Tailscale e dashboard.";
            Pc2StateChanged?.Invoke(this, EventArgs.Empty);
        }
        finally
        {
            CheckTailscaleButton.IsEnabled = true;
            InstallTailscaleButton.IsEnabled = _tailscaleService.LastKnownStatus?.IsInstalled != true;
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

        // Task 63: passa alla dashboard solo dati non segreti (backend,
        // indirizzo Tailscale diretto o nome MagicDNS, nome PC) nel
        // frammento dell'URL, così i campi arrivano già compilati.
        // Nessuna chiave viaggia mai nell'URL.
        RemoteRouteStatusSnapshot? route = _routeCoordinator?.Status;
        string? directUrl = route?.DirectDnsUrl;
        string? dnsName = route?.TailscaleDnsName ?? _tailscaleService?.LastKnownStatus?.DeviceDnsName;
        string backendUrl = _endpointsStore.ResolveBackendUrl(_agentLinkService?.GetSettings().BackendBaseUrl);
        string deviceId = _agentLinkService?.GetSettings().DeviceId ?? string.Empty;
        string launchUrl = DashboardLaunchUrlBuilder.Build(
            normalized, backendUrl, directUrl, dnsName, deviceId) ?? normalized;

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = launchUrl,
                UseShellExecute = true
            });
            ClearError(!string.IsNullOrWhiteSpace(directUrl)
                ? $"Dashboard aperta con indirizzo Tailscale già compilato: {normalized}"
                : !string.IsNullOrWhiteSpace(dnsName)
                    ? $"Dashboard aperta con nome Tailscale precompilato, ma il ponte HTTPS non è ancora pronto: premi 'Verifica Tailscale e dashboard' nel blocco in fondo (MagicDNS e certificati HTTPS), poi riapri la dashboard. {normalized}"
                    : $"Dashboard aperta: {normalized}. Indirizzo Tailscale non ancora pronto: completa la verifica Tailscale nel blocco in fondo, poi riapri la dashboard per trovarlo compilato.");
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
