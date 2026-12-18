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

    private DependencyHealthResult _owwHealth = new(DependencyInstallState.NotInstalled, null, string.Empty);
    private DependencyHealthResult _playwrightHealth = new(DependencyInstallState.NotInstalled, null, string.Empty);
    private DependencyHealthResult _ollamaHealth = new(DependencyInstallState.NotInstalled, null, string.Empty);
    private DependencyHealthResult _n8nHealth = new(DependencyInstallState.NotInstalled, null, string.Empty);
    private DependencyHealthResult _rustDeskHealth = new(DependencyInstallState.NotInstalled, null, string.Empty);
    private DependencyHealthResult _tailscaleHealth = new(DependencyInstallState.NotInstalled, null, string.Empty);

    public async Task RefreshAllAsync()
    {
        SetBanner("Controllo stato dipendenze in corso...");
        try
        {
            // 1. openWakeWord
            string bundledOww = OpenWakeWordInstaller.GetBundledVenvPythonPath();
            string managedOww = OpenWakeWordInstaller.GetManagedVenvPythonPath();
            string? owwPython = File.Exists(bundledOww) ? bundledOww : (File.Exists(managedOww) ? managedOww : null);
            _owwHealth = DependencyHealthEvaluator.EvaluatePythonVenvPackage(
                "openWakeWord",
                owwPython,
                "openwakeword",
                DependencyHealthEvaluator.MinPythonVersion,
                notInstalledReason: "Non ancora installato nell'ambiente isolato. Premi \"Installa openWakeWord\" per configurarlo in automatico.");
            DependencyInstallButtonHelper.Apply(InstallOwwButton, _owwHealth, "Installa openWakeWord");
            OwwStatusText.Text = _owwHealth.State == DependencyInstallState.InstalledOk
                ? (File.Exists(bundledOww)
                    ? "Pronto (preinstallato nel pacchetto Grail)."
                    : "Pronto (ambiente Python isolato in Grail).")
                : _owwHealth.Reason;

            // 2. Playwright MCP
            if (_browserService is not null)
            {
                BrowserCopilotStatusSnapshot bSnap = _browserService.GetStatusSnapshot();
                BrowserEnvironmentStatus env = bSnap.Environment;
                string? pwPkgJson = string.IsNullOrWhiteSpace(env.PlaywrightMcpCliPath)
                    ? null
                    : Path.Combine(Path.GetDirectoryName(env.PlaywrightMcpCliPath)!, "package.json");
                _playwrightHealth = DependencyHealthEvaluator.EvaluateNodePackageTool(
                    "Playwright MCP",
                    env.PlaywrightMcpCliPath,
                    pwPkgJson,
                    env.NodeInstalled,
                    env.NodeVersion,
                    DependencyHealthEvaluator.MinNodeVersionForPlaywright,
                    DependencyHealthEvaluator.MinPlaywrightMcpVersion,
                    notInstalledReason: "Playwright MCP non installato. Premi \"Installa Playwright MCP\" per configurarlo.");
                DependencyInstallButtonHelper.Apply(InstallPlaywrightButton, _playwrightHealth, "Installa Playwright MCP");
                if (_playwrightHealth.IsBrokenOrOutdated)
                {
                    PlaywrightStatusText.Text = _playwrightHealth.Reason;
                }
                else
                {
                    string mcpPart = env.PlaywrightMcpInstalled ? $"Playwright MCP v{env.PlaywrightMcpVersion ?? "ok"}" : "Playwright MCP mancante";
                    string extPart = env.ExtensionInstalled ? "estensione rilevata" : "estensione da aggiungere dal browser";
                    PlaywrightStatusText.Text = $"{mcpPart} · {extPart}.";
                }
            }

            // 3. Ollama
            if (_ollamaService is not null)
            {
                OllamaStatus o = await _ollamaService.CheckStatusAsync();
                if (o.ExecutablePath is not null)
                {
                    _ollamaHealth = DependencyHealthEvaluator.EvaluateBinaryTool(
                        "Ollama",
                        o.ExecutablePath,
                        DependencyHealthEvaluator.MinOllamaVersion,
                        notInstalledReason: o.Summary);
                }
                else if (o.IsInstalled)
                {
                    _ollamaHealth = new DependencyHealthResult(DependencyInstallState.InstalledOk, null, o.Summary);
                }
                else
                {
                    _ollamaHealth = new DependencyHealthResult(DependencyInstallState.NotInstalled, null, o.Summary);
                }

                DependencyInstallButtonHelper.Apply(InstallOllamaButton, _ollamaHealth, "Scarica e aggiungi");
                OllamaStatusText.Text = _ollamaHealth.IsBrokenOrOutdated ? _ollamaHealth.Reason : o.Summary;
            }

            // 4. n8n
            if (_workerService is not null)
            {
                DelegatedWorkerStatusSnapshot w = await _workerService.RefreshStatusAsync(probeN8nHealth: false);
                string? n8nBin = w.N8nStatus.N8nEntryScriptPath;
                string? n8nPkgDir = string.IsNullOrWhiteSpace(n8nBin) ? null : Path.GetDirectoryName(Path.GetDirectoryName(n8nBin));
                string? n8nPkgJson = string.IsNullOrWhiteSpace(n8nPkgDir) ? null : Path.Combine(n8nPkgDir, "package.json");
                _n8nHealth = DependencyHealthEvaluator.EvaluateNodePackageTool(
                    "n8n",
                    n8nBin,
                    n8nPkgJson,
                    w.N8nStatus.NodeInstalled,
                    w.N8nStatus.NodeVersion,
                    DependencyHealthEvaluator.MinNodeVersionForN8n,
                    DependencyHealthEvaluator.MinN8nVersion,
                    notInstalledReason: "Non ancora installato. Premi \"Installa n8n locale\" oppure usa scripts/prepare-runtime.ps1 per l'exe finale.");
                DependencyInstallButtonHelper.Apply(InstallN8nButton, _n8nHealth, "Installa n8n locale");
                N8nStatusText.Text = _n8nHealth.IsBrokenOrOutdated
                    ? _n8nHealth.Reason
                    : w.N8nStatus.N8nInstalled
                        ? $"Pronto ({w.N8nStatus.InstallSource}) · {(w.N8nStatus.IsManagedProcessRunning || w.N8nStatus.IsHealthy ? "in esecuzione" : "fermo (0 RAM)")}."
                        : _n8nHealth.Reason;
            }

            // 5. RustDesk
            if (_rustDeskService is not null)
            {
                RustDeskStatusSnapshot r = await _rustDeskService.CheckStatusAsync();
                _rustDeskHealth = DependencyHealthEvaluator.EvaluateBinaryTool(
                    "RustDesk",
                    r.ExecutablePath,
                    DependencyHealthEvaluator.MinRustDeskVersion,
                    notInstalledReason: "Non installato. Premi \"Installa RustDesk\" per il controllo desktop fluido da telefono.");
                DependencyInstallButtonHelper.Apply(InstallRustDeskButton, _rustDeskHealth, "Installa RustDesk");
                RustDeskStatusText.Text = _rustDeskHealth.IsBrokenOrOutdated
                    ? _rustDeskHealth.Reason
                    : r.IsInstalled
                        ? $"Installato{(string.IsNullOrWhiteSpace(r.DeviceId) ? string.Empty : $" · ID: {r.DeviceId}")} · {(r.IsRunning || r.IsServiceRunning ? "attivo" : "fermo")}."
                        : _rustDeskHealth.Reason;
            }

            // 6. Tailscale
            if (_tailscaleService is not null)
            {
                TailscaleStatusSnapshot t = await _tailscaleService.CheckStatusAsync();
                _tailscaleHealth = DependencyHealthEvaluator.EvaluateBinaryTool(
                    "Tailscale",
                    t.ExecutablePath,
                    DependencyHealthEvaluator.MinTailscaleVersion,
                    runtimeError: t.State == TailscaleConnectionState.Error ? "tailscale.exe non risponde al controllo di stato." : null,
                    notInstalledReason: "Non installato (opzionale). Premi \"Installa / Apri guida\" per rete privata veloce.");
                DependencyInstallButtonHelper.Apply(InstallTailscaleButton, _tailscaleHealth, "Installa / Apri guida");
                TailscaleStatusText.Text = _tailscaleHealth.IsBrokenOrOutdated
                    ? _tailscaleHealth.Reason
                    : t.IsConnected
                        ? $"Connesso ({t.DeviceDnsName ?? t.BackendState})."
                        : t.IsInstalled
                            ? $"Installato ma disconnesso ({t.BackendState})."
                            : _tailscaleHealth.Reason;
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
            DependencyInstallButtonHelper.Apply(InstallOwwButton, _owwHealth, "Installa openWakeWord");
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
            DependencyInstallButtonHelper.Apply(InstallPlaywrightButton, _playwrightHealth, "Installa Playwright MCP");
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
            DependencyInstallButtonHelper.Apply(InstallOllamaButton, _ollamaHealth, "Scarica e aggiungi");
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
            DependencyInstallButtonHelper.Apply(InstallN8nButton, _n8nHealth, "Installa n8n locale");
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
            DependencyInstallButtonHelper.Apply(InstallRustDeskButton, _rustDeskHealth, "Installa RustDesk");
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
            DependencyInstallButtonHelper.Apply(InstallTailscaleButton, _tailscaleHealth, "Installa / Apri guida");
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

    private void OpenSentry_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo("https://sentry.io/signup/") { UseShellExecute = true });
            SetBanner("Sentry aperto nel browser: crea il progetto .NET gratuito, copia il DSN e incollalo qui.");
        }
        catch
        {
            SetBanner("Non riesco ad aprire il browser: vai su sentry.io, crea un progetto .NET gratuito e copia il DSN.");
        }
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
