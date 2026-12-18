using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Grail.Core.BrowserCopilot;
using Grail.Core.DelegatedWorker;
using Grail.Core.Integrations;
using Grail.Tools.Voice;

namespace Grail.App.Views;

public partial class DependenciesControl : UserControl
{
    private BrowserCopilotService? _browserService;
    private OllamaService? _ollamaService;
    private DelegatedWorkerService? _workerService;
    private RustDeskService? _rustDeskService;
    private TailscaleService? _tailscaleService;
    private bool _suppressEvents;

    public event EventHandler? OpenOnboardingRequested;
    public event EventHandler? DependencyChanged;

    public DependenciesControl()
    {
        InitializeComponent();
    }

    public void Initialize(
        BrowserCopilotService browserService,
        OllamaService ollamaService,
        DelegatedWorkerService workerService,
        RustDeskService rustDeskService,
        TailscaleService tailscaleService)
    {
        _browserService = browserService;
        _ollamaService = ollamaService;
        _workerService = workerService;
        _rustDeskService = rustDeskService;
        _tailscaleService = tailscaleService;
        LoadSentryUi();
        _ = RefreshAllAsync();
    }

    public async Task RefreshAllAsync()
    {
        SetBanner("Controllo stato dipendenze in corso...");
        try
        {
            // 1. openWakeWord
            string bundledOww = OpenWakeWordInstaller.GetBundledVenvPythonPath();
            string managedOww = OpenWakeWordInstaller.GetManagedVenvPythonPath();
            if (File.Exists(bundledOww))
            {
                OwwStatusText.Text = "Pronto (preinstallato nel pacchetto Grail).";
            }
            else if (File.Exists(managedOww))
            {
                OwwStatusText.Text = "Pronto (ambiente Python isolato in Grail).";
            }
            else
            {
                OwwStatusText.Text = "Non ancora installato nell'ambiente isolato. Premi \"Installa openWakeWord\" per configurarlo in automatico.";
            }

            // 2. Playwright MCP
            if (_browserService is not null)
            {
                BrowserCopilotStatusSnapshot bSnap = _browserService.GetStatusSnapshot();
                BrowserEnvironmentStatus env = bSnap.Environment;
                string mcpPart = env.PlaywrightMcpInstalled ? $"Playwright MCP v{env.PlaywrightMcpVersion ?? "ok"}" : "Playwright MCP mancante";
                string extPart = env.ExtensionInstalled ? "estensione rilevata" : "estensione da aggiungere dal browser";
                PlaywrightStatusText.Text = $"{mcpPart} · {extPart}.";
            }

            // 3. Ollama
            if (_ollamaService is not null)
            {
                OllamaStatus o = await _ollamaService.CheckStatusAsync();
                OllamaStatusText.Text = o.Summary;
            }

            // 4. n8n
            if (_workerService is not null)
            {
                DelegatedWorkerStatusSnapshot w = await _workerService.RefreshStatusAsync(probeN8nHealth: false);
                N8nStatusText.Text = w.N8nStatus.N8nInstalled
                    ? $"Pronto ({w.N8nStatus.InstallSource}) · {(w.N8nStatus.IsManagedProcessRunning || w.N8nStatus.IsHealthy ? "in esecuzione" : "fermo (0 RAM)")}."
                    : "Non ancora installato. Premi \"Installa n8n locale\" oppure usa scripts/prepare-runtime.ps1 per l'exe finale.";
            }

            // 5. RustDesk
            if (_rustDeskService is not null)
            {
                RustDeskStatusSnapshot r = await _rustDeskService.CheckStatusAsync();
                RustDeskStatusText.Text = r.IsInstalled
                    ? $"Installato{(string.IsNullOrWhiteSpace(r.DeviceId) ? string.Empty : $" · ID: {r.DeviceId}")} · {(r.IsRunning || r.IsServiceRunning ? "attivo" : "fermo")}."
                    : "Non installato. Premi \"Installa RustDesk\" per il controllo desktop fluido da telefono.";
            }

            // 6. Tailscale
            if (_tailscaleService is not null)
            {
                TailscaleStatusSnapshot t = await _tailscaleService.CheckStatusAsync();
                TailscaleStatusText.Text = t.IsConnected
                    ? $"Connesso ({t.DeviceDnsName ?? t.BackendState})."
                    : t.IsInstalled
                        ? $"Installato ma disconnesso ({t.BackendState})."
                        : "Non installato (opzionale). Premi \"Installa / Apri guida\" per rete privata veloce.";
            }

            LoadSentryUi();
            StatusBanner.Visibility = Visibility.Collapsed;
        }
        catch (Exception ex)
        {
            SetBanner($"Errore durante il controllo: {ex.Message}");
        }
    }

    private void LoadSentryUi()
    {
        _suppressEvents = true;
        try
        {
            CrashReportingSettings cfg = App.CrashReportingStore.Load();
            string? effectiveDsn = App.CrashReportingStore.ResolveEffectiveDsn();
            SentryEnabledToggle.IsChecked = cfg.Enabled;
            SentryDsnBox.Text = cfg.Dsn ?? string.Empty;
            SentryStatusText.Text = !cfg.Enabled
                ? "Stato: spento (0 RAM, 0 rete)."
                : string.IsNullOrWhiteSpace(effectiveDsn)
                    ? "Stato: attivo, ma manca il DSN (inseriscilo sopra o imposta GRAIL_SENTRY_DSN)."
                    : "Stato: attivo in modalità anonima (nessun dato personale inviato).";
        }
        finally
        {
            _suppressEvents = false;
        }
    }

    private void SetBanner(string text)
    {
        StatusBannerText.Text = text;
        StatusBanner.Visibility = Visibility.Visible;
    }

    private void OpenOnboarding_Click(object sender, RoutedEventArgs e) =>
        OpenOnboardingRequested?.Invoke(this, EventArgs.Empty);

    private void RefreshAll_Click(object sender, RoutedEventArgs e) =>
        _ = RefreshAllAsync();

    private async void InstallOww_Click(object sender, RoutedEventArgs e)
    {
        InstallOwwButton.IsEnabled = false;
        try
        {
            var progress = new Progress<string>(msg => Dispatcher.Invoke(() => SetBanner(msg)));
            OpenWakeWordInstallResult res = await OpenWakeWordInstaller.InstallAsync(progress);
            SetBanner(res.Message);
            await RefreshAllAsync();
            DependencyChanged?.Invoke(this, EventArgs.Empty);
        }
        finally
        {
            InstallOwwButton.IsEnabled = true;
        }
    }

    private async void InstallPlaywright_Click(object sender, RoutedEventArgs e)
    {
        if (_browserService is null) return;
        InstallPlaywrightButton.IsEnabled = false;
        try
        {
            SetBanner("Installazione Playwright MCP ufficiale in corso...");
            BrowserInstallResult res = await _browserService.InstallPlaywrightMcpAsync();
            SetBanner(res.Message);
            await RefreshAllAsync();
            DependencyChanged?.Invoke(this, EventArgs.Empty);
        }
        finally
        {
            InstallPlaywrightButton.IsEnabled = true;
        }
    }

    private void OpenPlaywrightExtension_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "https://chromewebstore.google.com/detail/playwright-mcp-bridge/mmlmfjhmonkocbjadbfplnigmagldckm",
                UseShellExecute = true
            });
        }
        catch { }
    }

    private async void InstallOllama_Click(object sender, RoutedEventArgs e)
    {
        if (_ollamaService is null) return;
        InstallOllamaButton.IsEnabled = false;
        try
        {
            var progress = new Progress<string>(msg => Dispatcher.Invoke(() => SetBanner(msg)));
            OllamaOperationResult res = await _ollamaService.DownloadAndAddAsync(progress: progress);
            SetBanner(res.Message);
            await RefreshAllAsync();
            DependencyChanged?.Invoke(this, EventArgs.Empty);
        }
        finally
        {
            InstallOllamaButton.IsEnabled = true;
        }
    }

    private async void InstallN8n_Click(object sender, RoutedEventArgs e)
    {
        if (_workerService is null) return;
        InstallN8nButton.IsEnabled = false;
        try
        {
            SetBanner("Installazione n8n locale in corso (può richiedere qualche minuto)...");
            N8nInstallResult res = await _workerService.InstallN8nAsync();
            SetBanner(res.Message);
            await RefreshAllAsync();
            DependencyChanged?.Invoke(this, EventArgs.Empty);
        }
        finally
        {
            InstallN8nButton.IsEnabled = true;
        }
    }

    private async void InstallRustDesk_Click(object sender, RoutedEventArgs e)
    {
        if (_rustDeskService is null) return;
        InstallRustDeskButton.IsEnabled = false;
        try
        {
            SetBanner("Installazione RustDesk ufficiale in corso...");
            RustDeskOperationResult res = await _rustDeskService.InstallGuidedAsync();
            SetBanner(res.Message);
            await RefreshAllAsync();
            DependencyChanged?.Invoke(this, EventArgs.Empty);
        }
        finally
        {
            InstallRustDeskButton.IsEnabled = true;
        }
    }

    private async void InstallTailscale_Click(object sender, RoutedEventArgs e)
    {
        if (_tailscaleService is null) return;
        InstallTailscaleButton.IsEnabled = false;
        try
        {
            SetBanner("Avvio installazione guidata Tailscale...");
            TailscaleInstallResult res = await _tailscaleService.InstallGuidedAsync();
            SetBanner(res.Message);
            await RefreshAllAsync();
            DependencyChanged?.Invoke(this, EventArgs.Empty);
        }
        finally
        {
            InstallTailscaleButton.IsEnabled = true;
        }
    }

    private void SentryToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents) return;
        CrashReportingSettings cur = App.CrashReportingStore.Load();
        App.CrashReportingStore.Save(cur with { Enabled = SentryEnabledToggle.IsChecked == true });
        App.RefreshCrashReporting();
        LoadSentryUi();
    }

    private void SaveSentryDsn_Click(object sender, RoutedEventArgs e)
    {
        string raw = SentryDsnBox.Text.Trim();
        if (!CrashReportingConfigStore.TryValidateDsn(raw, out string? err))
        {
            SetBanner(err ?? "DSN Sentry non valido.");
            return;
        }

        CrashReportingSettings cur = App.CrashReportingStore.Load();
        App.CrashReportingStore.Save(cur with { Dsn = string.IsNullOrWhiteSpace(raw) ? null : raw });
        App.RefreshCrashReporting();
        LoadSentryUi();
        SetBanner("DSN Sentry salvato.");
    }
}
