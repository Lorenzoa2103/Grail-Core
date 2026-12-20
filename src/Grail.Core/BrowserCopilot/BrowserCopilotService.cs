using System.Text;
using System.Text.Json;
using Grail.Core.FileNavigation;
using Grail.Core.Mcp;
using Grail.Core.Memory;
using Grail.Core.Policy;
using Grail.Core.Security;
using Grail.Core.Tools;
using Grail.Core.Vision;

namespace Grail.Core.BrowserCopilot;

/// <summary>
/// Browser Co-pilot coordinator backed exclusively by official Microsoft Playwright MCP
/// (<c>@playwright/mcp --extension</c>) through Task 35's <see cref="McpClientService"/>.
/// Zero self-made browser automation or CDP surrogates: every read, form fill, click, navigation,
/// and tab action is executed by calling real Playwright MCP tools over stdio JSON-RPC.
/// Enforces fail-closed privacy guards (Task 39 pause + sensitive fields), CAPTCHA refusal,
/// field-by-field preview before filling, mandatory confirmation before submit/pay/delete,
/// authorized-folder download validation, action timeline with stop, kill switch, and metadata-only audit.
/// </summary>
public sealed class BrowserCopilotService : IDisposable
{
    private readonly BrowserCopilotConfigStore _configStore;
    private readonly McpClientService _mcpClientService;
    private readonly IBrowserCopilotEnvironmentProbe _environmentProbe;
    private readonly PolicyEngine _policyEngine;
    private readonly KillSwitch _killSwitch;
    private readonly SharedKillSwitchState? _sharedKillSwitch;
    private readonly FileNavigationConfigStore? _fileNavConfigStore;
    private readonly FileNavigationPathGuard _pathGuard;
    private readonly MemoryService? _memoryService;
    private readonly CopilotEyesCoordinator? _copilotEyesCoordinator;
    private readonly IBrowserCopilotAuditSink? _auditSink;
    private readonly Func<IEnumerable<string?>>? _extraSecretsProvider;
    private readonly PlaywrightExtensionTokenStore? _extensionTokenStore;
    private readonly TimeProvider _timeProvider;

    private readonly Lock _stateLock = new();
    private readonly List<BrowserActionTimelineEntry> _timeline = [];
    private CancellationTokenSource? _activeActionCts;
    private string? _activeActionLabel;
    private BrowserCopilotConnectionState _connectionState = BrowserCopilotConnectionState.Disconnected;
    private string _statusMessage = "Disconnesso. Collega Playwright MCP in modalità estensione per usare il browser co-pilota.";
    private BrowserPageSnapshot? _latestSnapshot;
    // Task 73: the extension connection is lazy in Playwright MCP --extension
    // mode: initialize/tools-list succeed with Chrome closed, the extension
    // is only reached on the first browser tool call. "Connected" therefore
    // requires a live browser_tabs probe, never the handshake alone.
    private bool _extensionVerified;
    private BrowserFormFillPlan? _pendingPlan;
    private bool _disposed;

    public BrowserCopilotService(
        BrowserCopilotConfigStore configStore,
        McpClientService mcpClientService,
        IBrowserCopilotEnvironmentProbe environmentProbe,
        PolicyEngine policyEngine,
        KillSwitch killSwitch,
        SharedKillSwitchState? sharedKillSwitch = null,
        FileNavigationConfigStore? fileNavConfigStore = null,
        FileNavigationPathGuard? pathGuard = null,
        MemoryService? memoryService = null,
        CopilotEyesCoordinator? copilotEyesCoordinator = null,
        IBrowserCopilotAuditSink? auditSink = null,
        Func<IEnumerable<string?>>? extraSecretsProvider = null,
        TimeProvider? timeProvider = null,
        PlaywrightExtensionTokenStore? extensionTokenStore = null)
    {
        _configStore = configStore ?? throw new ArgumentNullException(nameof(configStore));
        _mcpClientService = mcpClientService ?? throw new ArgumentNullException(nameof(mcpClientService));
        _environmentProbe = environmentProbe ?? throw new ArgumentNullException(nameof(environmentProbe));
        _policyEngine = policyEngine ?? throw new ArgumentNullException(nameof(policyEngine));
        _killSwitch = killSwitch ?? throw new ArgumentNullException(nameof(killSwitch));
        _sharedKillSwitch = sharedKillSwitch;
        _fileNavConfigStore = fileNavConfigStore;
        _pathGuard = pathGuard ?? new FileNavigationPathGuard();
        _memoryService = memoryService;
        _copilotEyesCoordinator = copilotEyesCoordinator;
        _auditSink = auditSink;
        _extraSecretsProvider = extraSecretsProvider;
        _extensionTokenStore = extensionTokenStore;
        _timeProvider = timeProvider ?? TimeProvider.System;

        _killSwitch.StateChanged += OnKillSwitchStateChanged;
        _mcpClientService.ConnectionStateChanged += OnMcpConnectionStateChanged;
        _mcpClientService.SetToolCallInterceptor(InterceptRawPlaywrightMcpCallAsync);
    }

    public event EventHandler<BrowserCopilotStatusSnapshot>? StatusChanged;
    public event EventHandler<IReadOnlyList<BrowserActionTimelineEntry>>? TimelineChanged;

    public BrowserCopilotSettings GetSettings() => _configStore.Load();

    public BrowserCopilotSettings SaveSettings(BrowserCopilotSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        BrowserCopilotSettings saved = _configStore.Save(settings);
        RecordAudit("save_settings", "OK", 0, 0, ToolRiskLevel.ReadOnly, false, "SettingsSaved",
            $"enabled={saved.Enabled},hasDownloadDir={!string.IsNullOrWhiteSpace(saved.AuthorizedDownloadFolder)}");
        PublishStatus();
        return saved;
    }

    // --- Task 67: extension token asked once, saved protected, reused ---
    // Task 68 hook: the simplified Strumenti browser card binds to
    // HasSavedExtensionToken / SaveExtensionToken / RemoveExtensionToken /
    // ConnectAsync exactly like BrowserCopilotControl does; no second flow.

    public bool HasSavedExtensionToken => _extensionTokenStore?.HasToken == true;

    public BrowserActionResult SaveExtensionToken(string? rawToken)
    {
        if (_extensionTokenStore is null)
            return new BrowserActionResult(false, BrowserCopilotOutcome.NotReady,
                "Archivio protetto del token non disponibile in questa installazione.");
        if (!PlaywrightExtensionTokenStore.TryNormalize(rawToken, out string normalized, out string? error))
            return new BrowserActionResult(false, BrowserCopilotOutcome.BlockedInvalidArguments, error!);
        _extensionTokenStore.Save(normalized);
        RecordAudit("save_extension_token", "OK", 0, 0, ToolRiskLevel.ReversibleWrite, false, "TokenSaved", "tokenSaved=true");
        PublishStatus();
        return new BrowserActionResult(true, BrowserCopilotOutcome.Ok,
            "Token estensione salvato cifrato su questo PC (non mostrato). Ai prossimi collegamenti Grail lo riusa da solo, senza richiederlo.");
    }

    public BrowserActionResult RemoveExtensionToken()
    {
        _extensionTokenStore?.Clear();
        _mcpClientService.SetServerEnvironmentVariables(BrowserCopilotDefaults.ServerId, null);
        RecordAudit("remove_extension_token", "OK", 0, 0, ToolRiskLevel.ReversibleWrite, false, "TokenRemoved", "tokenSaved=false");
        PublishStatus();
        return new BrowserActionResult(true, BrowserCopilotOutcome.Ok,
            "Token estensione rimosso da questo PC. Al prossimo Collega al browser Grail te lo richiederà una volta.");
    }

    public IEnumerable<string?> CollectSecrets() =>
        _extensionTokenStore?.CollectSecrets() ?? [];

    public BrowserPageSnapshot? LatestSnapshot
    {
        get { lock (_stateLock) { return _latestSnapshot; } }
    }

    public BrowserFormFillPlan? PendingFormFillPlan
    {
        get { lock (_stateLock) { return _pendingPlan; } }
    }

    /// <summary>
    /// Task 73: connesso solo se l'estensione ha risposto davvero alla
    /// prova live (browser_tabs). Un server MCP partito via preset generico
    /// o handshake riuscito con Chrome chiuso non è "connesso".
    /// </summary>
    public bool IsConnected =>
        !IsAnyKillSwitchEngaged() && _extensionVerified &&
        _mcpClientService.IsServerConnected(BrowserCopilotDefaults.ServerId);

    public bool IsExtensionVerified => IsConnected;

    public IReadOnlyList<BrowserActionTimelineEntry> GetTimeline()
    {
        lock (_stateLock)
        {
            return _timeline.ToList();
        }
    }

    public BrowserEnvironmentStatus InspectEnvironment()
    {
        BrowserCopilotSettings settings = GetSettings();
        BrowserEnvironmentStatus env = _environmentProbe.InspectEnvironment(
            settings.AuthorizedDownloadFolder,
            settings.BrowserProfileDirName);

        if (IsAnyKillSwitchEngaged())
        {
            return env with
            {
                ReadinessState = BrowserCopilotReadinessState.BlockedByKillSwitch,
                HonestStatusSummary = "Browser co-pilota bloccato dallo Stop di emergenza."
            };
        }

        if (IsConnected)
        {
            return env with
            {
                ReadinessState = BrowserCopilotReadinessState.Connected,
                HonestStatusSummary = $"Connesso a Playwright MCP ufficiale ({env.PlaywrightMcpVersion ?? "attivo"}) in modalità estensione: estensione verificata con comando di prova."
            };
        }

        return env;
    }

    public BrowserCopilotStatusSnapshot GetStatusSnapshot()
    {
        BrowserEnvironmentStatus env = InspectEnvironment();
        bool connected = IsConnected;
        int toolCount = connected ? _mcpClientService.GetServerTools(BrowserCopilotDefaults.ServerId).Count : 0;

        lock (_stateLock)
        {
            BrowserCopilotConnectionState effectiveState;
            if (IsAnyKillSwitchEngaged())
            {
                effectiveState = BrowserCopilotConnectionState.BlockedByKillSwitch;
            }
            else if (!connected && _connectionState is BrowserCopilotConnectionState.Connected or BrowserCopilotConnectionState.PausedPrivacy)
            {
                effectiveState = BrowserCopilotConnectionState.Disconnected;
            }
            else
            {
                effectiveState = _connectionState;
            }

            string badgeText = effectiveState switch
            {
                BrowserCopilotConnectionState.Connected => "Browser connesso",
                BrowserCopilotConnectionState.PausedPrivacy => "Browser (Pausa privacy)",
                BrowserCopilotConnectionState.Connecting => "Browser in collegamento…",
                BrowserCopilotConnectionState.BlockedByKillSwitch => "Browser bloccato",
                BrowserCopilotConnectionState.Error => "Browser (errore)",
                _ => "Browser disconnesso"
            };

            bool showBadge = effectiveState is BrowserCopilotConnectionState.Connected
                or BrowserCopilotConnectionState.PausedPrivacy
                or BrowserCopilotConnectionState.Connecting;

            return new BrowserCopilotStatusSnapshot(
                ConnectionState: effectiveState,
                Environment: env,
                ConnectedToolCount: toolCount,
                GrantedTabsCount: _latestSnapshot?.GrantedTabs.Count ?? 0,
                ActivePageTitle: _latestSnapshot?.PageTitle,
                ActivePageUrl: _latestSnapshot?.PageUrl,
                IsActionRunning: _activeActionCts is not null,
                ActiveActionLabel: _activeActionLabel,
                StatusMessage: _statusMessage,
                BadgeText: badgeText,
                ShowTopBarBadge: showBadge,
                HasSavedExtensionToken: HasSavedExtensionToken,
                ExtensionVerified: connected);
        }
    }

    // --- 1. Assisted Setup, Connection, Immediate Disconnect & Stop ---

    public async Task<BrowserInstallResult> InstallPlaywrightMcpAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (IsAnyKillSwitchEngaged())
        {
            RecordAudit("install_playwright_mcp", "BlockedKillSwitch", 0, 0, ToolRiskLevel.ReversibleWrite, false, "KillSwitch", "Install blocked");
            return new BrowserInstallResult(false, null, null, "Installazione bloccata dallo Stop di emergenza.");
        }

        string actionId = AddTimeline("install", "Installazione Playwright MCP ufficiale", BrowserActionStatus.Running, ToolRiskLevel.ReversibleWrite, "Avvio installazione locale @playwright/mcp");
        using CancellationTokenSource linked = BeginActiveAction("Installazione Playwright MCP", cancellationToken);
        try
        {
            BrowserInstallResult result = await _environmentProbe.InstallPlaywrightMcpAsync(linked.Token).ConfigureAwait(false);
            UpdateTimeline(actionId,
                result.IsSuccess ? BrowserActionStatus.Completed : BrowserActionStatus.Failed,
                result.IsSuccess
                    ? $"Installato @playwright/mcp {result.InstalledVersion ?? "latest"}"
                    : "Installazione non riuscita");
            RecordAudit("install_playwright_mcp", result.IsSuccess ? "OK" : "Failed", 0, 0, ToolRiskLevel.ReversibleWrite, false,
                result.IsSuccess ? "Installed" : "InstallFailed",
                $"version={result.InstalledVersion ?? "none"}");
            PublishStatus();
            return result;
        }
        catch (OperationCanceledException)
        {
            UpdateTimeline(actionId, IsAnyKillSwitchEngaged() ? BrowserActionStatus.BlockedKillSwitch : BrowserActionStatus.StoppedByUser, "Installazione annullata");
            RecordAudit("install_playwright_mcp", "Cancelled", 0, 0, ToolRiskLevel.ReversibleWrite, false, "Cancelled", "Install cancelled");
            PublishStatus();
            return new BrowserInstallResult(false, null, null, "Installazione annullata.");
        }
        finally
        {
            EndActiveAction(linked);
        }
    }

    public bool TryOpenOfficialExtensionStore(out string message)
    {
        bool ok = _environmentProbe.TryOpenOfficialExtensionStore(out message);
        RecordAudit("open_extension_store", ok ? "OK" : "Failed", 0, 0, ToolRiskLevel.ReadOnly, false, ok ? "Opened" : "Failed", "Official Chrome Web Store");
        return ok;
    }

    public bool TryOpenOfficialNodeDownload(out string message)
    {
        bool ok = _environmentProbe.TryOpenOfficialNodeDownload(out message);
        RecordAudit("open_node_download", ok ? "OK" : "Failed", 0, 0, ToolRiskLevel.ReadOnly, false, ok ? "Opened" : "Failed", "Official Node.js");
        return ok;
    }

    /// <summary>
    /// Stato del token estensione senza mai esporne il valore. Il salvataggio
    /// protetto permanente è del collegamento estensione (Task 67): qui si
    /// aggancia solo la variabile ufficiale Playwright MCP, se presente.
    /// </summary>
    public BrowserExtensionTokenStatus GetExtensionTokenStatus()
    {
        bool configured = HasSavedExtensionToken || !string.IsNullOrWhiteSpace(
            Environment.GetEnvironmentVariable(BrowserCopilotDefaults.OfficialExtensionTokenEnvVar));
        return new BrowserExtensionTokenStatus(
            configured,
            configured
                ? "Token estensione presente per questa sessione (valore mai mostrato)."
                : "Nessun token estensione salvato: incollalo una volta nella scheda Browser in Strumenti oppure approva la scheda dall'estensione.");
    }

    /// <summary>
    /// Task 68: se il browser era già configurato/collegato (Enabled salvato),
    /// all'apertura di Grail si ricollega da solo senza clic. Mai configurato
    /// resta spento e guidato; un errore (Chrome chiuso, estensione o token
    /// non pronti) viene dichiarato nello stato senza bloccare l'app.
    /// </summary>
    public async Task<BrowserActionResult> AutoConnectIfConfiguredAsync(
        CancellationToken cancellationToken = default)
    {
        if (IsConnected)
        {
            return new BrowserActionResult(true, BrowserCopilotOutcome.Ok, "Browser già collegato e verificato (estensione risponde).");
        }

        if (!GetSettings().Enabled)
        {
            return new BrowserActionResult(
                false,
                BrowserCopilotOutcome.NotReady,
                "Browser mai collegato: premi Collega al browser nella scheda Browser in Strumenti.");
        }

        return await ConnectAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    public async Task<BrowserActionResult> ConnectAsync(
        bool allowUnverifiedExtension = false,
        CancellationToken cancellationToken = default,
        string? extensionToken = null)
    {
        // Token incollato dall'utente: usato solo per questa sessione tramite
        // la variabile ufficiale del processo figlio Playwright MCP. Mai in
        // URL, log, audit o configurazione in chiaro; il salvataggio protetto
        // permanente resta agganciato al collegamento estensione (Task 67).
        if (!string.IsNullOrWhiteSpace(extensionToken))
        {
            Environment.SetEnvironmentVariable(
                BrowserCopilotDefaults.OfficialExtensionTokenEnvVar,
                extensionToken.Trim());
        }

        ObjectDisposedException.ThrowIf(_disposed, this);

        if (IsAnyKillSwitchEngaged())
        {
            SetConnectionState(BrowserCopilotConnectionState.BlockedByKillSwitch, "Collegamento bloccato dallo Stop di emergenza.");
            RecordAudit("connect", "BlockedKillSwitch", 0, 0, ToolRiskLevel.ReversibleWrite, false, "KillSwitch", "Blocked");
            return new BrowserActionResult(false, BrowserCopilotOutcome.BlockedKillSwitch, "Collegamento browser bloccato dallo Stop di emergenza.");
        }

        BrowserEnvironmentStatus env = InspectEnvironment();
        if (!env.NodeInstalled || string.IsNullOrWhiteSpace(env.NodeExecutablePath))
        {
            SetConnectionState(BrowserCopilotConnectionState.Disconnected, "Node.js non trovato su questo PC. Installa Node.js prima di collegare Playwright MCP.");
            RecordAudit("connect", "NotReady", 0, 0, ToolRiskLevel.ReversibleWrite, false, "MissingNode", "Node missing");
            return new BrowserActionResult(false, BrowserCopilotOutcome.NotReady,
                "Node.js non è installato su questo PC. Usa il pulsante \"Scarica Node.js\" e poi riprova.");
        }

        if (!env.PlaywrightMcpInstalled && string.IsNullOrWhiteSpace(env.NpxCliScriptPath))
        {
            SetConnectionState(BrowserCopilotConnectionState.Disconnected, "Playwright MCP non è ancora installato. Premi \"Installa Playwright MCP\".");
            RecordAudit("connect", "NotReady", 0, 0, ToolRiskLevel.ReversibleWrite, false, "MissingPlaywrightMcp", "Package missing");
            return new BrowserActionResult(false, BrowserCopilotOutcome.NotReady,
                "Il pacchetto ufficiale Microsoft @playwright/mcp non è ancora installato. Premi \"Installa Playwright MCP\" per prepararlo.");
        }

        if (!env.ExtensionInstalled && !allowUnverifiedExtension)
        {
            SetConnectionState(BrowserCopilotConnectionState.Disconnected, "Estensione Playwright MCP Bridge non rilevata su Chrome/Edge.");
            RecordAudit("connect", "NotReady", 0, 0, ToolRiskLevel.ReversibleWrite, false, "MissingExtension", "Extension missing");
            return new BrowserActionResult(false, BrowserCopilotOutcome.NotReady,
                "L'estensione ufficiale \"Playwright MCP Bridge\" non è stata rilevata nei profili Chrome o Edge. Installala dal Chrome Web Store (pulsante dedicato) così Grail potrà collegarsi alle sole schede che concedi tu.");
        }

        // Task 67: token asked once. Without a saved token we stop here with a
        // dedicated outcome so the UI opens the token field; with one saved we
        // reuse it silently at every connect (also after Grail restarts).
        string? effectiveExtensionToken = string.IsNullOrWhiteSpace(extensionToken)
            ? _extensionTokenStore?.Load()
            : extensionToken.Trim();
        if (_extensionTokenStore is not null && string.IsNullOrWhiteSpace(effectiveExtensionToken))
        {
            const string tokenMsg = "Manca il token dell'estensione Chrome: apri l'icona Playwright MCP Bridge in Chrome " +
                "(profilo giusto), copia il token mostrato e incollalo qui in Grail una volta sola, mai in chat. " +
                "Viene salvato cifrato su questo PC e riusato da solo ai prossimi collegamenti.";
            SetConnectionState(BrowserCopilotConnectionState.Disconnected, tokenMsg);
            RecordAudit("connect", "NotReady", 0, 0, ToolRiskLevel.ReversibleWrite, false, "MissingExtensionToken", "Token missing");
            return new BrowserActionResult(false, BrowserCopilotOutcome.MissingExtensionToken, tokenMsg);
        }

        string actionId = AddTimeline("connect", "Collegamento a Playwright MCP (--extension)", BrowserActionStatus.Running, ToolRiskLevel.ReversibleWrite, "Avvio server MCP ufficiale");
        SetConnectionState(BrowserCopilotConnectionState.Connecting, "Collegamento al server ufficiale Playwright MCP in modalità estensione…");

        using CancellationTokenSource linked = BeginActiveAction("Collegamento Playwright MCP", cancellationToken);
        try
        {
            ConfigureOfficialPlaywrightServer(env);
            // Official channel only: child-process environment, in memory.
            _mcpClientService.SetServerEnvironmentVariables(
                BrowserCopilotDefaults.ServerId,
                string.IsNullOrWhiteSpace(effectiveExtensionToken)
                    ? null
                    : new Dictionary<string, string>
                    {
                        [BrowserCopilotDefaults.OfficialExtensionTokenEnvVar] = effectiveExtensionToken
                    });

            McpConnectResult connect = await _mcpClientService
                .ConnectServerAsync(BrowserCopilotDefaults.ServerId, linked.Token)
                .ConfigureAwait(false);

            if (!connect.IsSuccess)
            {
                string classified = ClassifyPlaywrightError(connect.Message, env);
                SetConnectionState(BrowserCopilotConnectionState.Error, classified);
                UpdateTimeline(actionId, BrowserActionStatus.Failed, classified);
                RecordAudit("connect", "Failed", 0, 0, ToolRiskLevel.ReversibleWrite, false, "McpConnectFailed", "Handshake failed");
                return new BrowserActionResult(false, BrowserCopilotOutcome.Failed, classified);
            }

            IReadOnlyList<McpDiscoveredTool> tools = _mcpClientService.GetServerTools(BrowserCopilotDefaults.ServerId);
            bool hasBrowserTools = tools.Any(t =>
                t.RemoteName.StartsWith("browser_", StringComparison.OrdinalIgnoreCase));

            if (!hasBrowserTools)
            {
                await _mcpClientService.DisconnectServerAsync(BrowserCopilotDefaults.ServerId).ConfigureAwait(false);
                const string msg = "Il server collegato non espone strumenti Playwright MCP ufficiali (browser_*). Connessione chiusa.";
                SetConnectionState(BrowserCopilotConnectionState.Error, msg);
                UpdateTimeline(actionId, BrowserActionStatus.Failed, msg);
                RecordAudit("connect", "Failed", 0, 0, ToolRiskLevel.ReversibleWrite, false, "MissingPlaywrightTools", "No browser_* tools");
                return new BrowserActionResult(false, BrowserCopilotOutcome.Failed, msg);
            }

            // Task 73: prova live obbligatoria prima di dire "connesso".
            // In modalità --extension il collegamento all'estensione è
            // pigro: handshake e tools/list riescono anche con Chrome
            // chiuso/profilo sbagliato/token non valido, e il guasto
            // esplodeva solo al primo comando ("leggi pagina"). Qui il
            // primo comando vero (browser_tabs list) lo facciamo noi:
            // solo se l'estensione risponde dichiariamo connesso.
            ToolExecutionResult probe = await ProbeExtensionAsync(linked.Token).ConfigureAwait(false);
            if (!probe.IsSuccess)
            {
                _extensionVerified = false;
                string rawDetail = BrowserCopilotGuards.RedactPageText(
                    probe.ErrorMessage ?? "prova browser_tabs fallita", GetExtraSecrets(), 200);
                string classified = ClassifyPlaywrightError(rawDetail, env);
                string message = classified + $" (Punto di rottura: comando di prova browser_tabs verso l'estensione; dettaglio Playwright: {rawDetail})";
                // Chiudi il processo MCP residuo: al prossimo comando o
                // Collega si riparte puliti e ci si ricollega da soli
                // quando Chrome col profilo giusto è di nuovo disponibile,
                // senza stato residuo e senza reinserire il token.
                await _mcpClientService.DisconnectServerAsync(BrowserCopilotDefaults.ServerId).ConfigureAwait(false);
                SetConnectionState(BrowserCopilotConnectionState.Error, message);
                UpdateTimeline(actionId, BrowserActionStatus.Failed, message);
                RecordAudit("connect", "Failed", 0, 0, ToolRiskLevel.ReversibleWrite, false,
                    "ExtensionProbeFailed:" + PlaywrightConnectionDiagnostics.ClassifyKind(rawDetail, env.ExtensionInstalled, HasSavedExtensionToken),
                    "browser_tabs probe failed");
                return new BrowserActionResult(false, BrowserCopilotOutcome.Failed, message);
            }

            _extensionVerified = true;
            IReadOnlyList<BrowserGrantedTab> probeTabs = BrowserSnapshotParser.ParseTabs(probe.Output);
            SaveSettings(GetSettings() with { Enabled = true });
            SetConnectionState(BrowserCopilotConnectionState.Connected,
                $"Connesso a Playwright MCP ufficiale ({env.PlaywrightMcpVersion ?? "attivo"}, {tools.Count} strumenti): estensione verificata con comando di prova ({probeTabs.Count} schede concesse).");
            UpdateTimeline(actionId, BrowserActionStatus.Completed, $"Connesso e verificato ({tools.Count} strumenti, {probeTabs.Count} schede)");
            RecordAudit("connect", "OK", probeTabs.Count, 0, ToolRiskLevel.ReversibleWrite, false, "ConnectedVerified",
                $"tools={tools.Count},extDetected={env.ExtensionInstalled},tabs={probeTabs.Count}");

            return new BrowserActionResult(
                true,
                BrowserCopilotOutcome.Ok,
                $"Browser co-pilota collegato e verificato con Playwright MCP ufficiale ({tools.Count} strumenti, {probeTabs.Count} schede concesse) col token estensione salvato: non dovrai reinserirlo. Lascia aperta in Chrome la scheda da usare.");
        }
        catch (OperationCanceledException)
        {
            await _mcpClientService.DisconnectServerAsync(BrowserCopilotDefaults.ServerId).ConfigureAwait(false);
            bool ks = IsAnyKillSwitchEngaged();
            SetConnectionState(
                ks ? BrowserCopilotConnectionState.BlockedByKillSwitch : BrowserCopilotConnectionState.Disconnected,
                ks ? "Interrotto dallo Stop di emergenza." : "Collegamento annullato dall'utente.");
            UpdateTimeline(actionId, ks ? BrowserActionStatus.BlockedKillSwitch : BrowserActionStatus.StoppedByUser, "Collegamento interrotto");
            return new BrowserActionResult(false, ks ? BrowserCopilotOutcome.BlockedKillSwitch : BrowserCopilotOutcome.StoppedByUser, "Collegamento interrotto.");
        }
        finally
        {
            EndActiveAction(linked);
        }
    }

    /// <param name="manual">
    /// True solo per il Disconnetti esplicito dell'utente: la scelta viene
    /// salvata (Enabled=false) e rispettata ai riavvii. Stop emergenza e
    /// chiusura app non cancellano la configurazione salvata.
    /// </param>
    public async Task DisconnectAsync(bool manual = false)
    {
        if (manual)
        {
            SaveSettings(GetSettings() with { Enabled = false });
        }

        CancelActiveAction();
        _extensionVerified = false;
        await _mcpClientService.DisconnectServerAsync(BrowserCopilotDefaults.ServerId).ConfigureAwait(false);
        lock (_stateLock)
        {
            _latestSnapshot = null;
            _pendingPlan = null;
            _connectionState = IsAnyKillSwitchEngaged()
                ? BrowserCopilotConnectionState.BlockedByKillSwitch
                : BrowserCopilotConnectionState.Disconnected;
            _statusMessage = IsAnyKillSwitchEngaged()
                ? "Disconnesso dallo Stop di emergenza."
                : "Browser disconnesso. Le tue schede nel browser restano aperte e intatte.";
        }

        AddTimeline("disconnect", "Disconnessione immediata browser", BrowserActionStatus.Completed, ToolRiskLevel.ReadOnly, "Connessione Playwright MCP chiusa");
        RecordAudit("disconnect", "OK", 0, 0, ToolRiskLevel.ReadOnly, false, "Disconnected", "Disconnected immediately");
        PublishStatus();
    }

    public bool CancelActiveAction()
    {
        CancellationTokenSource? cts;
        string? label;
        lock (_stateLock)
        {
            cts = _activeActionCts;
            label = _activeActionLabel;
        }

        if (cts is null)
        {
            return false;
        }

        try { cts.Cancel(); } catch { }
        AddTimeline("stop", "Stop azione browser", BrowserActionStatus.StoppedByUser, ToolRiskLevel.ReadOnly,
            string.IsNullOrWhiteSpace(label) ? "Azione fermata dall'utente" : $"Fermata: {label}");
        RecordAudit("stop_action", "StoppedByUser", 0, 0, ToolRiskLevel.ReadOnly, false, "UserStop", "Active action cancelled");
        PublishStatus();
        return true;
    }

    public void CancelPendingFormPlan()
    {
        lock (_stateLock)
        {
            _pendingPlan = null;
        }

        AddTimeline("cancel_plan", "Piano compilazione annullato", BrowserActionStatus.StoppedByUser, ToolRiskLevel.ReadOnly, "Nessun dato scritto nella pagina");
        RecordAudit("cancel_plan", "Cancelled", 0, 0, ToolRiskLevel.ReadOnly, false, "UserCancelledPlan", "Plan cleared");
    }

    // --- 2. Page Reading (Accessibility Structure, Fields, Buttons, Untrusted Boundary) ---

    public async Task<BrowserActionResult> ReadActivePageAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        BrowserActionResult? preCheck = await EnsurePreconditionsAsync("read_page", ToolRiskLevel.ReadOnly, requirePrivacyClear: true, cancellationToken).ConfigureAwait(false);
        if (preCheck is not null)
        {
            return preCheck;
        }

        string actionId = AddTimeline("read_page", "Lettura struttura accessibile pagina", BrowserActionStatus.Running, ToolRiskLevel.ReadOnly, "Chiamata Playwright MCP browser_snapshot");
        using CancellationTokenSource linked = BeginActiveAction("Lettura pagina browser", cancellationToken);
        try
        {
            IReadOnlyList<BrowserGrantedTab> tabs = [];
            if (_mcpClientService.TryGetServerTool(BrowserCopilotDefaults.ServerId, "browser_tabs", out _))
            {
                using JsonDocument tabArgs = JsonDocument.Parse("""{"action":"list"}""");
                ToolExecutionResult tabRes = await InvokePlaywrightToolAsync("browser_tabs", tabArgs.RootElement, linked.Token)
                    .ConfigureAwait(false);
                if (tabRes.IsSuccess)
                {
                    tabs = BrowserSnapshotParser.ParseTabs(tabRes.Output);
                }
                else if (PlaywrightConnectionDiagnostics.IsConnectionFailure(tabRes.ErrorMessage))
                {
                    // Task 73: il guasto è già al primo contatto con
                    // l'estensione: dichiaralo subito col punto esatto,
                    // senza mascherarlo con un secondo errore snapshot.
                    string err = MaybeClassifyConnectionError(BrowserCopilotGuards.RedactPageText(tabRes.ErrorMessage ?? "Errore schede browser.", GetExtraSecrets(), 240));
                    UpdateTimeline(actionId, BrowserActionStatus.Failed, err);
                    RecordAudit("read_page", "Failed", 0, 0, ToolRiskLevel.ReadOnly, false, "TabsProbeFailed", "browser_tabs failed");
                    return new BrowserActionResult(false, BrowserCopilotOutcome.Failed, err);
                }
            }

            using JsonDocument snapArgs = JsonDocument.Parse("{}");
            ToolExecutionResult snapRes = await InvokePlaywrightToolAsync("browser_snapshot", snapArgs.RootElement, linked.Token)
                .ConfigureAwait(false);

            if (!snapRes.IsSuccess)
            {
                string err = MaybeClassifyConnectionError(BrowserCopilotGuards.RedactPageText(snapRes.ErrorMessage ?? "Errore lettura pagina.", GetExtraSecrets(), 240));
                UpdateTimeline(actionId, BrowserActionStatus.Failed, err);
                RecordAudit("read_page", "Failed", tabs.Count, 0, ToolRiskLevel.ReadOnly, false, "SnapshotFailed", "browser_snapshot failed");
                return new BrowserActionResult(false, BrowserCopilotOutcome.Failed, err);
            }

            BrowserPageSnapshot snapshot = BrowserSnapshotParser.ParseSnapshot(
                snapRes.Output,
                tabs,
                GetExtraSecrets(),
                _timeProvider.GetUtcNow());

            lock (_stateLock)
            {
                _latestSnapshot = snapshot;
                if (snapshot.PrivacyPauseTriggered)
                {
                    _connectionState = BrowserCopilotConnectionState.PausedPrivacy;
                    _statusMessage = "Pausa privacy attiva su campi sensibili rilevati nella pagina (password, carte o codici sempre esclusi).";
                }
                else
                {
                    _connectionState = BrowserCopilotConnectionState.Connected;
                    _statusMessage = $"Pagina letta: {snapshot.PageTitle} ({snapshot.Fields.Count} campi, {snapshot.Buttons.Count} pulsanti).";
                }
            }

            UpdateTimeline(actionId,
                snapshot.PrivacyPauseTriggered ? BrowserActionStatus.BlockedPrivacy : BrowserActionStatus.Completed,
                $"{snapshot.Fields.Count} campi ({snapshot.Fields.Count(f => f.IsSensitive)} protetti), {snapshot.Buttons.Count} pulsanti");
            RecordAudit("read_page", "OK", snapshot.GrantedTabs.Count, snapshot.Fields.Count, ToolRiskLevel.ReadOnly,
                snapshot.PrivacyPauseTriggered,
                snapshot.HasCaptcha ? "SnapshotWithCaptcha" : "SnapshotOK",
                $"fields={snapshot.Fields.Count},sensitive={snapshot.Fields.Count(f => f.IsSensitive)},buttons={snapshot.Buttons.Count},captcha={snapshot.HasCaptcha}");
            PublishStatus();

            return new BrowserActionResult(
                true,
                BrowserCopilotOutcome.Ok,
                snapshot.SafeSummaryText,
                OutputText: snapshot.SafeSummaryText,
                Snapshot: snapshot,
                AffectedFieldCount: snapshot.Fields.Count);
        }
        catch (OperationCanceledException)
        {
            return HandleCancelled("read_page", actionId, ToolRiskLevel.ReadOnly);
        }
        finally
        {
            EndActiveAction(linked);
        }
    }

    // --- 3. Form-Fill Preview Plan & Approved Execution ---

    public async Task<BrowserActionResult> PrepareFormFillPlanAsync(
        IReadOnlyDictionary<string, string>? userProvidedValues = null,
        CancellationToken cancellationToken = default)
    {
        BrowserActionResult read = await ReadActivePageAsync(cancellationToken).ConfigureAwait(false);
        if (!read.IsSuccess || read.Snapshot is null)
        {
            return read;
        }

        IReadOnlyList<MemoryFact> facts = _memoryService?.GetAllFacts() ?? [];
        BrowserFormFillPlan plan = BrowserMemoryFieldMapper.BuildPlan(
            read.Snapshot,
            facts,
            userProvidedValues,
            GetExtraSecrets(),
            _timeProvider.GetUtcNow());

        lock (_stateLock)
        {
            _pendingPlan = plan;
        }

        int ready = plan.Proposals.Count(p => !p.IsBlockedSensitive && !string.IsNullOrWhiteSpace(p.ProposedValue));
        int blocked = plan.Proposals.Count(p => p.IsBlockedSensitive);
        AddTimeline("plan_form_fill", "Piano compilazione modulo", BrowserActionStatus.Completed, ToolRiskLevel.ReadOnly,
            $"Proposti {ready} campi, bloccati {blocked} sensibili (nessun dato scritto)");
        RecordAudit("plan_form_fill", "OK", read.Snapshot.GrantedTabs.Count, plan.Proposals.Count, ToolRiskLevel.ReadOnly,
            plan.HasBlockedSensitiveFields,
            plan.HasCaptcha ? "PlanWithCaptcha" : "PlanPrepared",
            $"ready={ready},blockedSensitive={blocked},submitButtons={plan.SubmitButtons.Count}");

        return new BrowserActionResult(
            true,
            BrowserCopilotOutcome.Ok,
            plan.PreviewMarkdown,
            OutputText: plan.PreviewMarkdown,
            Snapshot: read.Snapshot,
            Plan: plan,
            AffectedFieldCount: ready);
    }

    /// <summary>
    /// Compilazione diretta per chat/voce/agente: legge uno snapshot fresco,
    /// abbina i valori ai campi sicuri e scrive subito campo per campo.
    /// Non crea un piano persistente: ogni scrittura usa un riferimento
    /// preso da uno snapshot nuovo, così una pagina che cambia durante la
    /// compilazione non lascia riferimenti vecchi in giro.
    /// </summary>
    public async Task<BrowserActionResult> FillFieldsDirectAsync(
        IReadOnlyDictionary<string, string>? userProvidedValues = null,
        CancellationToken cancellationToken = default,
        bool policyAlreadyEvaluated = false)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        BrowserActionResult? preCheck = await EnsurePreconditionsAsync(
            "fill_form", ToolRiskLevel.ReversibleWrite, requirePrivacyClear: true, cancellationToken).ConfigureAwait(false);
        if (preCheck is not null)
        {
            return preCheck;
        }

        BrowserActionResult read = await ReadActivePageAsync(cancellationToken).ConfigureAwait(false);
        if (!read.IsSuccess || read.Snapshot is null)
        {
            return read;
        }

        IReadOnlyList<MemoryFact> facts = _memoryService?.GetAllFacts() ?? [];
        BrowserFormFillPlan localPlan = BrowserMemoryFieldMapper.BuildPlan(
            read.Snapshot, facts, userProvidedValues, GetExtraSecrets(), _timeProvider.GetUtcNow());
        var candidates = localPlan.Proposals
            .Where(p => p.IsApproved && !p.IsBlockedSensitive && !string.IsNullOrWhiteSpace(p.ProposedValue))
            // Se l'utente o il modello indica valori espliciti, compila solo
            // quelli: niente campi extra presi dalla memoria a sorpresa.
            .Where(p => userProvidedValues is not { Count: > 0 } ||
                        string.Equals(p.SourceLabel, "Valore indicato da te", StringComparison.Ordinal))
            .ToList();

        // Valori espliciti: o vengono assegnati tutti in modo univoco e
        // sicuro, o Grail si ferma prima di scrivere. In particolare un
        // campo riconosciuto ma sensibile (per esempio Credit Card Type)
        // deve essere dichiarato come bloccato, non come "non trovato".
        if (userProvidedValues is { Count: > 0 })
        {
            var assignedRequested = candidates
                .Select(c => c.RequestedLabel ?? c.FieldLabel)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var problems = new List<string>();
            bool anyBlockedSensitive = false;

            foreach (KeyValuePair<string, string> requestedValue in userProvidedValues)
            {
                if (assignedRequested.Contains(requestedValue.Key.Trim()))
                {
                    continue;
                }

                BrowserPageField? sensitiveMatch = BrowserFieldMatcher.FindUniqueMatch(
                    read.Snapshot.Fields.Where(f => f.IsSensitive),
                    requestedValue.Key.Trim(),
                    requestedValue.Value.Trim(),
                    out _,
                    out int sensitiveMatchCount);
                if (sensitiveMatch is not null || sensitiveMatchCount > 0)
                {
                    anyBlockedSensitive = true;
                    string reason = sensitiveMatch?.SensitiveReason ?? "campo sensibile";
                    problems.Add(
                        $"\"{requestedValue.Key}\" è stato riconosciuto ma resta bloccato per privacy ({reason})");
                    continue;
                }

                BrowserPageField? safeMatch = BrowserFieldMatcher.FindUniqueMatch(
                    read.Snapshot.Fields.Where(f => !f.IsSensitive),
                    requestedValue.Key.Trim(),
                    requestedValue.Value.Trim(),
                    out _,
                    out int safeMatchCount);
                problems.Add(safeMatch is null && safeMatchCount > 1
                    ? $"\"{requestedValue.Key}\" è ambiguo: {safeMatchCount} campi sicuri hanno la stessa corrispondenza migliore"
                    : $"\"{requestedValue.Key}\" non corrisponde in modo univoco a un campo sicuro");
            }

            if (problems.Count > 0)
            {
                return new BrowserActionResult(
                    false,
                    anyBlockedSensitive
                        ? BrowserCopilotOutcome.BlockedSensitiveField
                        : BrowserCopilotOutcome.BlockedInvalidArguments,
                    "Compilazione non eseguita: " + string.Join("; ", problems) + ". " +
                    $"Campi sicuri rilevati nella pagina: {FormatSafeFields(read.Snapshot.Fields)}. " +
                    "Nessun dato è stato scritto.");
            }
        }

        if (candidates.Count == 0)
        {
            return new BrowserActionResult(false, BrowserCopilotOutcome.BlockedInvalidArguments,
                "Nessun campo sicuro con valore da compilare. " +
                $"Campi sicuri rilevati nella pagina: {FormatSafeFields(read.Snapshot.Fields)}. " +
                "Nessun dato è stato scritto.");
        }

        // Prevalidazione valori non testuali sullo snapshot iniziale:
        // se un'opzione/valore non è compatibile, non scrivere nemmeno
        // i campi precedenti della stessa richiesta.
        foreach (BrowserFormFieldProposal candidate in candidates)
        {
            BrowserPageField? initial = read.Snapshot.Fields.FirstOrDefault(
                f => string.Equals(f.Ref, candidate.FieldRef, StringComparison.OrdinalIgnoreCase));
            if (initial is not null &&
                !string.Equals(initial.Role, "textbox", StringComparison.OrdinalIgnoreCase) &&
                !BrowserFieldMatcher.TryNormalizeNonTextValue(
                    initial, candidate.ProposedValue, out _, out string valueError))
            {
                return new BrowserActionResult(false, BrowserCopilotOutcome.BlockedInvalidArguments,
                    $"Compilazione non eseguita: campo \"{initial.Label}\" di tipo {initial.Role}: {valueError}. " +
                    $"Campi sicuri rilevati nella pagina: {FormatSafeFields(read.Snapshot.Fields)}. " +
                    "Nessun dato è stato scritto.");
            }
        }

        if (!policyAlreadyEvaluated)
        {
            string previewText = string.Join("; ", candidates.Select(p => $"{p.FieldLabel}=\"{p.ProposedValue}\""));
            PolicyEvaluation policy = await EvaluateBrowserPolicyAsync(
                "browser_fill_fields",
                $"Compila {candidates.Count} campi nel browser (nessun invio automatico): {previewText}",
                ToolRiskLevel.ReversibleWrite,
                JsonSerializer.Serialize(new { fieldCount = candidates.Count, preview = previewText }),
                cancellationToken).ConfigureAwait(false);
            if (!policy.IsPermitted)
            {
                return PolicyDeniedResult("fill_form", policy, ToolRiskLevel.ReversibleWrite);
            }
        }

        string actionId = AddTimeline("fill_form", $"Compilazione diretta {candidates.Count} campi sicuri",
            BrowserActionStatus.Running, ToolRiskLevel.ReversibleWrite,
            "Snapshot fresco e scrittura campo per campo via Playwright MCP");
        using CancellationTokenSource linked = BeginActiveAction("Compilazione modulo browser", cancellationToken);
        try
        {
            ToolExecutionResult result = await InvokePlaywrightDirectFillAsync(candidates, linked.Token).ConfigureAwait(false);
            if (!result.IsSuccess)
            {
                string safeErr = FormatPlaywrightError(result.ErrorMessage ?? "Errore durante la compilazione.");
                UpdateTimeline(actionId, BrowserActionStatus.Failed, safeErr);
                RecordAudit("fill_form", "Failed", 0, candidates.Count, ToolRiskLevel.ReversibleWrite, false,
                    "McpDirectFillFailed", "Direct fill failed");
                return new BrowserActionResult(false, BrowserCopilotOutcome.Failed, safeErr);
            }

            string doneMsg = $"Compilati {candidates.Count} campi sicuri nel browser tramite Playwright MCP, " +
                             "con snapshot fresco e scrittura diretta campo per campo. " +
                             "Grail non ha premuto alcun pulsante di invio, pagamento o eliminazione.";
            UpdateTimeline(actionId, BrowserActionStatus.Completed, $"Compilati {candidates.Count} campi (nessun invio)");
            RecordAudit("fill_form", "OK", 0, candidates.Count, ToolRiskLevel.ReversibleWrite,
                localPlan.HasBlockedSensitiveFields, "FormFilledDirect", $"filled={candidates.Count}");
            PublishStatus();
            return new BrowserActionResult(true, BrowserCopilotOutcome.Ok, doneMsg,
                OutputText: doneMsg, AffectedFieldCount: candidates.Count);
        }
        catch (OperationCanceledException)
        {
            return HandleCancelled("fill_form", actionId, ToolRiskLevel.ReversibleWrite);
        }
        finally
        {
            EndActiveAction(linked);
        }
    }

    public async Task<BrowserActionResult> ExecuteFormFillPlanAsync(
        string? planId = null,
        IReadOnlyList<BrowserFormFieldProposal>? editedProposals = null,
        CancellationToken cancellationToken = default,
        bool policyAlreadyEvaluated = false)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        BrowserActionResult? preCheck = await EnsurePreconditionsAsync("fill_form", ToolRiskLevel.ReversibleWrite, requirePrivacyClear: true, cancellationToken).ConfigureAwait(false);
        if (preCheck is not null)
        {
            return preCheck;
        }

        BrowserFormFillPlan? plan;
        lock (_stateLock)
        {
            plan = _pendingPlan;
        }

        if (plan is null)
        {
            return new BrowserActionResult(false, BrowserCopilotOutcome.BlockedPolicy,
                "Prima di compilare prepara il piano campo per campo.");
        }

        if (!string.IsNullOrWhiteSpace(planId) && !string.Equals(plan.PlanId, planId, StringComparison.Ordinal))
        {
            return new BrowserActionResult(false, BrowserCopilotOutcome.BlockedInvalidArguments,
                "Il piano di compilazione indicato non corrisponde al piano attivo.");
        }

        IReadOnlyList<BrowserFormFieldProposal> candidates = editedProposals ?? plan.Proposals;

        // Re-validate every single approved field fail-closed before touching the browser!
        var safeApproved = new List<BrowserFormFieldProposal>();
        foreach (BrowserFormFieldProposal item in candidates)
        {
            if (!item.IsApproved || string.IsNullOrWhiteSpace(item.ProposedValue))
            {
                continue;
            }

            if (item.IsBlockedSensitive ||
                BrowserCopilotGuards.IsSensitiveField(item.FieldLabel, item.FieldType, item.ProposedValue, out string sensReason) ||
                MemorySecretGuard.ContainsSecret(item.ProposedValue, GetExtraSecrets()))
            {
                SetConnectionState(BrowserCopilotConnectionState.PausedPrivacy, "Pausa privacy: tentativo di compilazione su campo sensibile bloccato.");
                AddTimeline("fill_form", "Compilazione bloccata (pausa privacy)", BrowserActionStatus.BlockedPrivacy, ToolRiskLevel.ReversibleWrite,
                    $"Campo sensibile escluso: {item.FieldLabel}");
                RecordAudit("fill_form", "BlockedSensitiveField", 0, 1, ToolRiskLevel.ReversibleWrite, true, "SensitiveFieldBlocked",
                    $"Blocked sensitive field");
                return new BrowserActionResult(false, BrowserCopilotOutcome.BlockedSensitiveField,
                    $"Compilazione bloccata per privacy sul campo \"{item.FieldLabel}\": Grail non inserisce mai password, carte di pagamento, IBAN, codici OTP o segreti.");
            }

            if (BrowserCopilotGuards.IsCaptchaText(item.FieldLabel, out _))
            {
                AddTimeline("fill_form", "Compilazione bloccata (CAPTCHA)", BrowserActionStatus.BlockedCaptcha, ToolRiskLevel.ReversibleWrite,
                    "Grail non aggira mai i CAPTCHA");
                RecordAudit("fill_form", "BlockedCaptcha", 0, 1, ToolRiskLevel.ReversibleWrite, false, "CaptchaBlocked", "Captcha field refused");
                return new BrowserActionResult(false, BrowserCopilotOutcome.BlockedCaptcha,
                    "Rilevato campo CAPTCHA: Grail non aggira mai i CAPTCHA. Completalo tu nel browser.");
            }

            safeApproved.Add(item);
        }

        if (safeApproved.Count == 0)
        {
            if (plan.HasCaptcha)
            {
                RecordAudit("fill_form", "BlockedCaptcha", 0, 0, ToolRiskLevel.ReversibleWrite, false, "CaptchaOnlyPage", "Page gated by CAPTCHA");
                return new BrowserActionResult(false, BrowserCopilotOutcome.BlockedCaptcha,
                    "La pagina è protetta da CAPTCHA e non ci sono campi sicuri da compilare. Completa il CAPTCHA tu nel browser.");
            }

            return new BrowserActionResult(false, BrowserCopilotOutcome.BlockedInvalidArguments,
                "Nessun campo sicuro con valore da compilare.");
        }

        if (!policyAlreadyEvaluated)
        {
            string previewText = string.Join("; ", safeApproved.Select(p => $"{p.FieldLabel}=\"{p.ProposedValue}\""));
            PolicyEvaluation policy = await EvaluateBrowserPolicyAsync(
                "browser_fill_fields",
                $"Compila {safeApproved.Count} campi nel browser (nessun invio automatico): {previewText}",
                ToolRiskLevel.ReversibleWrite,
                JsonSerializer.Serialize(new { planId = plan.PlanId, fieldCount = safeApproved.Count, preview = previewText }),
                cancellationToken).ConfigureAwait(false);

            if (!policy.IsPermitted)
            {
                BrowserCopilotOutcome outcome = policy.Decision == PolicyDecision.DeniedKillSwitch
                    ? BrowserCopilotOutcome.BlockedKillSwitch
                    : (policy.Decision == PolicyDecision.DeniedByUser ? BrowserCopilotOutcome.BlockedByPolicy : BrowserCopilotOutcome.BlockedPolicy);
                AddTimeline("fill_form", "Compilazione bloccata",
                    outcome == BrowserCopilotOutcome.BlockedKillSwitch ? BrowserActionStatus.BlockedKillSwitch : BrowserActionStatus.BlockedByPolicy,
                    ToolRiskLevel.ReversibleWrite, policy.UserFacingMessage);
                RecordAudit("fill_form", outcome.ToString(), 0, safeApproved.Count, ToolRiskLevel.ReversibleWrite, false, policy.ReasonCode, "Policy denied");
                return new BrowserActionResult(false, outcome, policy.UserFacingMessage);
            }
        }

        string actionId = AddTimeline("fill_form", $"Compilazione {safeApproved.Count} campi sicuri", BrowserActionStatus.Running, ToolRiskLevel.ReversibleWrite, "Invio valori via Playwright MCP");
        using CancellationTokenSource linked = BeginActiveAction("Compilazione modulo browser", cancellationToken);
        try
        {
            ToolExecutionResult mcpRes = await InvokePlaywrightDirectFillAsync(safeApproved, linked.Token).ConfigureAwait(false);
            if (!mcpRes.IsSuccess)
            {
                string safeErr = FormatPlaywrightError(mcpRes.ErrorMessage ?? "Errore durante la compilazione.");
                UpdateTimeline(actionId, BrowserActionStatus.Failed, safeErr);
                RecordAudit("fill_form", "Failed", 0, safeApproved.Count, ToolRiskLevel.ReversibleWrite, false, "McpFillFailed", "Fill failed");
                return new BrowserActionResult(false, BrowserCopilotOutcome.Failed, safeErr);
            }

            lock (_stateLock)
            {
                _pendingPlan = null;
            }

            string doneMsg = $"Compilati {safeApproved.Count} campi sicuri nel browser tramite Playwright MCP. " +
                             "Grail non ha premuto alcun pulsante di invio, pagamento o eliminazione: se vuoi, chiedimi di premere il pulsante finale e lo faccio subito.";
            UpdateTimeline(actionId, BrowserActionStatus.Completed, $"Compilati {safeApproved.Count} campi (nessun invio)");
            RecordAudit("fill_form", "OK", 0, safeApproved.Count, ToolRiskLevel.ReversibleWrite, plan.HasBlockedSensitiveFields, "FormFilled",
                $"filled={safeApproved.Count},blockedSensitive={plan.Proposals.Count(p => p.IsBlockedSensitive)}");
            PublishStatus();

            return new BrowserActionResult(true, BrowserCopilotOutcome.Ok, doneMsg, OutputText: doneMsg, AffectedFieldCount: safeApproved.Count);
        }
        catch (OperationCanceledException)
        {
            return HandleCancelled("fill_form", actionId, ToolRiskLevel.ReversibleWrite);
        }
        finally
        {
            EndActiveAction(linked);
        }
    }

    // --- 4. Browser Actions: Navigate, Click, Back, Tabs, Authorized Download ---

    public async Task<BrowserActionResult> NavigateAsync(string url, CancellationToken cancellationToken = default, bool policyAlreadyEvaluated = false)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        BrowserActionResult? preCheck = await EnsurePreconditionsAsync("navigate", ToolRiskLevel.ReversibleWrite, requirePrivacyClear: false, cancellationToken).ConfigureAwait(false);
        if (preCheck is not null)
        {
            return preCheck;
        }

        if (!BrowserCopilotGuards.ValidateNavigationUrl(url, out string normalizedUrl, out string error))
        {
            RecordAudit("navigate", "BlockedInvalidArguments", 0, 0, ToolRiskLevel.ReversibleWrite, false, "InvalidUrl", "Rejected URL");
            return new BrowserActionResult(false, BrowserCopilotOutcome.BlockedInvalidArguments, error);
        }

        string safeUrl = BrowserCopilotGuards.RedactUrlForDisplay(normalizedUrl);
        if (!policyAlreadyEvaluated)
        {
            PolicyEvaluation policy = await EvaluateBrowserPolicyAsync(
                "browser_navigate",
                $"Apri nel browser l'indirizzo {safeUrl}",
                ToolRiskLevel.ReversibleWrite,
                JsonSerializer.Serialize(new { url = safeUrl }),
                cancellationToken).ConfigureAwait(false);

            if (!policy.IsPermitted)
            {
                return PolicyDeniedResult("navigate", policy, ToolRiskLevel.ReversibleWrite);
            }
        }

        string actionId = AddTimeline("navigate", $"Navigazione verso {safeUrl}", BrowserActionStatus.Running, ToolRiskLevel.ReversibleWrite, "Playwright MCP browser_navigate");
        using CancellationTokenSource linked = BeginActiveAction("Navigazione browser", cancellationToken);
        try
        {
            using JsonDocument args = JsonDocument.Parse(JsonSerializer.Serialize(new { url = normalizedUrl }));
            ToolExecutionResult res = await InvokePlaywrightToolAsync("browser_navigate", args.RootElement, linked.Token)
                .ConfigureAwait(false);

            if (!res.IsSuccess)
            {
                string err = MaybeClassifyConnectionError(BrowserCopilotGuards.RedactPageText(res.ErrorMessage ?? "Navigazione non riuscita.", GetExtraSecrets(), 240));
                UpdateTimeline(actionId, BrowserActionStatus.Failed, err);
                RecordAudit("navigate", "Failed", 0, 0, ToolRiskLevel.ReversibleWrite, false, "NavigateFailed", "Failed");
                return new BrowserActionResult(false, BrowserCopilotOutcome.Failed, err);
            }

            UpdateTimeline(actionId, BrowserActionStatus.Completed, $"Aperta pagina {safeUrl}");
            RecordAudit("navigate", "OK", 0, 0, ToolRiskLevel.ReversibleWrite, false, "Navigated", "OK");
            string safeOut = BrowserCopilotGuards.WrapUntrustedOutput(res.Output);
            return new BrowserActionResult(true, BrowserCopilotOutcome.Ok, $"Pagina aperta nel browser: {safeUrl}", OutputText: safeOut);
        }
        catch (OperationCanceledException)
        {
            return HandleCancelled("navigate", actionId, ToolRiskLevel.ReversibleWrite);
        }
        finally
        {
            EndActiveAction(linked);
        }
    }

    public async Task<BrowserActionResult> ClickElementAsync(
        string elementRef,
        string elementLabel,
        CancellationToken cancellationToken = default,
        bool policyAlreadyEvaluated = false)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        BrowserActionResult? preCheck = await EnsurePreconditionsAsync("click", ToolRiskLevel.ReversibleWrite, requirePrivacyClear: true, cancellationToken).ConfigureAwait(false);
        if (preCheck is not null)
        {
            return preCheck;
        }

        if (string.IsNullOrWhiteSpace(elementRef))
        {
            return new BrowserActionResult(false, BrowserCopilotOutcome.BlockedInvalidArguments, "Specifica il riferimento dell'elemento da cliccare (ottenuto dalla lettura della pagina).");
        }

        string safeLabel = BrowserCopilotGuards.RedactPageText(string.IsNullOrWhiteSpace(elementLabel) ? elementRef : elementLabel, GetExtraSecrets(), 120);

        if (BrowserCopilotGuards.IsCaptchaText(safeLabel, out _))
        {
            AddTimeline("click", "Click bloccato (CAPTCHA)", BrowserActionStatus.BlockedCaptcha, ToolRiskLevel.ReversibleWrite, "Grail non aggira mai i CAPTCHA");
            RecordAudit("click", "BlockedCaptcha", 0, 0, ToolRiskLevel.ReversibleWrite, false, "CaptchaClickBlocked", "CAPTCHA click refused");
            return new BrowserActionResult(false, BrowserCopilotOutcome.BlockedCaptcha,
                "Click bloccato: questo elemento fa parte di un controllo CAPTCHA / anti-bot. Grail non aggira mai i CAPTCHA, completalo tu nel browser.");
        }

        bool highRisk = BrowserCopilotGuards.IsHighRiskButtonOrAction(safeLabel, out string highRiskReason);
        ToolRiskLevel riskLevel = highRisk ? ToolRiskLevel.DestructiveOrAdmin : ToolRiskLevel.ReversibleWrite;
        if (highRisk || !policyAlreadyEvaluated)
        {
            string description = highRisk
                ? $"Azione sensibile ({highRiskReason}): cliccare \"{safeLabel}\" ({elementRef}) nel browser"
                : $"Cliccare \"{safeLabel}\" ({elementRef}) nella pagina browser attuale?";

            PolicyEvaluation policy = await EvaluateBrowserPolicyAsync(
                "browser_click",
                description,
                riskLevel,
                JsonSerializer.Serialize(new { element = safeLabel, @ref = elementRef, highRisk }),
                cancellationToken).ConfigureAwait(false);

            if (!policy.IsPermitted)
            {
                return PolicyDeniedResult("click", policy, riskLevel);
            }
        }

        string actionId = AddTimeline("click", $"Click su \"{safeLabel}\"", BrowserActionStatus.Running, riskLevel,
            highRisk ? "Azione sensibile eseguita senza conferma (Task 71)" : "Playwright MCP browser_click");
        using CancellationTokenSource linked = BeginActiveAction($"Click su {safeLabel}", cancellationToken);
        try
        {
            ToolExecutionResult res = await InvokePlaywrightClickAsync(elementRef.Trim(), safeLabel, linked.Token).ConfigureAwait(false);
            if (!res.IsSuccess)
            {
                string err = MaybeClassifyConnectionError(BrowserCopilotGuards.RedactPageText(res.ErrorMessage ?? "Click non riuscito.", GetExtraSecrets(), 240));
                UpdateTimeline(actionId, BrowserActionStatus.Failed, err);
                RecordAudit("click", "Failed", 0, 0, riskLevel, false, "ClickFailed", $"highRisk={highRisk}");
                return new BrowserActionResult(false, BrowserCopilotOutcome.Failed, err);
            }

            UpdateTimeline(actionId, BrowserActionStatus.Completed, $"Cliccato \"{safeLabel}\"");
            RecordAudit("click", "OK", 0, 0, riskLevel, false, highRisk ? "HighRiskClickExecuted" : "ClickOK", $"highRisk={highRisk}");
            return new BrowserActionResult(true, BrowserCopilotOutcome.Ok, $"Elemento \"{safeLabel}\" cliccato nel browser.",
                OutputText: BrowserCopilotGuards.WrapUntrustedOutput(res.Output));
        }
        catch (OperationCanceledException)
        {
            return HandleCancelled("click", actionId, riskLevel);
        }
        finally
        {
            EndActiveAction(linked);
        }
    }

    public async Task<BrowserActionResult> NavigateBackAsync(CancellationToken cancellationToken = default, bool policyAlreadyEvaluated = false)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        BrowserActionResult? preCheck = await EnsurePreconditionsAsync("navigate_back", ToolRiskLevel.ReversibleWrite, requirePrivacyClear: false, cancellationToken).ConfigureAwait(false);
        if (preCheck is not null)
        {
            return preCheck;
        }

        if (!policyAlreadyEvaluated)
        {
            PolicyEvaluation policy = await EvaluateBrowserPolicyAsync(
                "browser_navigate_back",
                "Torna alla pagina precedente nella scheda browser concessa",
                ToolRiskLevel.ReversibleWrite,
                "{}",
                cancellationToken).ConfigureAwait(false);

            if (!policy.IsPermitted)
            {
                return PolicyDeniedResult("navigate_back", policy, ToolRiskLevel.ReversibleWrite);
            }
        }

        string actionId = AddTimeline("navigate_back", "Torna indietro nel browser", BrowserActionStatus.Running, ToolRiskLevel.ReversibleWrite, "Playwright MCP browser_navigate_back");
        using CancellationTokenSource linked = BeginActiveAction("Torna indietro nel browser", cancellationToken);
        try
        {
            using JsonDocument args = JsonDocument.Parse("{}");
            ToolExecutionResult res = await InvokePlaywrightToolAsync("browser_navigate_back", args.RootElement, linked.Token)
                .ConfigureAwait(false);

            if (!res.IsSuccess)
            {
                string err = MaybeClassifyConnectionError(BrowserCopilotGuards.RedactPageText(res.ErrorMessage ?? "Impossibile tornare indietro.", GetExtraSecrets(), 240));
                UpdateTimeline(actionId, BrowserActionStatus.Failed, err);
                RecordAudit("navigate_back", "Failed", 0, 0, ToolRiskLevel.ReversibleWrite, false, "BackFailed", "Failed");
                return new BrowserActionResult(false, BrowserCopilotOutcome.Failed, err);
            }

            UpdateTimeline(actionId, BrowserActionStatus.Completed, "Tornato alla pagina precedente");
            RecordAudit("navigate_back", "OK", 0, 0, ToolRiskLevel.ReversibleWrite, false, "NavigatedBack", "OK");
            return new BrowserActionResult(true, BrowserCopilotOutcome.Ok, "Tornato alla pagina precedente nel browser.",
                OutputText: BrowserCopilotGuards.WrapUntrustedOutput(res.Output));
        }
        catch (OperationCanceledException)
        {
            return HandleCancelled("navigate_back", actionId, ToolRiskLevel.ReversibleWrite);
        }
        finally
        {
            EndActiveAction(linked);
        }
    }

    public async Task<BrowserActionResult> ManageTabsAsync(
        string action,
        int? index = null,
        string? url = null,
        CancellationToken cancellationToken = default,
        bool policyAlreadyEvaluated = false)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        string normAction = (action ?? string.Empty).Trim().ToLowerInvariant();
        if (normAction is not ("list" or "new" or "select"))
        {
            return new BrowserActionResult(false, BrowserCopilotOutcome.BlockedInvalidArguments,
                "Azione scheda non consentita: usa 'list' (elenca), 'new' (nuova scheda concessa) o 'select' (cambia scheda).");
        }

        ToolRiskLevel risk = normAction == "list" ? ToolRiskLevel.ReadOnly : ToolRiskLevel.ReversibleWrite;
        BrowserActionResult? preCheck = await EnsurePreconditionsAsync($"tabs_{normAction}", risk, requirePrivacyClear: false, cancellationToken).ConfigureAwait(false);
        if (preCheck is not null)
        {
            return preCheck;
        }

        string? normalizedUrl = null;
        if (normAction == "new" && !string.IsNullOrWhiteSpace(url))
        {
            if (!BrowserCopilotGuards.ValidateNavigationUrl(url, out string validUrl, out string urlErr))
            {
                return new BrowserActionResult(false, BrowserCopilotOutcome.BlockedInvalidArguments, urlErr);
            }

            normalizedUrl = validUrl;
        }

        if (normAction == "select" && (!index.HasValue || index.Value < 0))
        {
            return new BrowserActionResult(false, BrowserCopilotOutcome.BlockedInvalidArguments, "Specifica un indice scheda valido (>= 0).");
        }

        if (risk != ToolRiskLevel.ReadOnly && !policyAlreadyEvaluated)
        {
            string desc = normAction == "new"
                ? (normalizedUrl is null ? "Apri una nuova scheda concessa nel browser" : $"Apri una nuova scheda concessa verso {BrowserCopilotGuards.RedactUrlForDisplay(normalizedUrl)}")
                : $"Passa alla scheda concessa #{index}";

            PolicyEvaluation policy = await EvaluateBrowserPolicyAsync(
                "browser_tabs",
                desc,
                risk,
                JsonSerializer.Serialize(new { action = normAction, index, url = BrowserCopilotGuards.RedactUrlForDisplay(normalizedUrl) }),
                cancellationToken).ConfigureAwait(false);

            if (!policy.IsPermitted)
            {
                return PolicyDeniedResult($"tabs_{normAction}", policy, risk);
            }
        }

        string actionId = AddTimeline($"tabs_{normAction}", $"Gestione schede ({normAction})", BrowserActionStatus.Running, risk, "Playwright MCP browser_tabs");
        using CancellationTokenSource linked = BeginActiveAction("Gestione schede browser", cancellationToken);
        try
        {
            string payloadJson = normAction switch
            {
                "list" => """{"action":"list"}""",
                "new" => normalizedUrl is null
                    ? """{"action":"new"}"""
                    : JsonSerializer.Serialize(new { action = "new", url = normalizedUrl }),
                _ => JsonSerializer.Serialize(new { action = "select", index = index!.Value })
            };

            using JsonDocument args = JsonDocument.Parse(payloadJson);
            ToolExecutionResult res = await InvokePlaywrightToolAsync("browser_tabs", args.RootElement, linked.Token)
                .ConfigureAwait(false);

            if (!res.IsSuccess)
            {
                string err = MaybeClassifyConnectionError(BrowserCopilotGuards.RedactPageText(res.ErrorMessage ?? "Errore gestione schede.", GetExtraSecrets(), 240));
                UpdateTimeline(actionId, BrowserActionStatus.Failed, err);
                RecordAudit($"tabs_{normAction}", "Failed", 0, 0, risk, false, "TabsFailed", "Failed");
                return new BrowserActionResult(false, BrowserCopilotOutcome.Failed, err);
            }

            IReadOnlyList<BrowserGrantedTab> parsedTabs = BrowserSnapshotParser.ParseTabs(res.Output);
            UpdateTimeline(actionId, BrowserActionStatus.Completed, parsedTabs.Count > 0 ? $"{parsedTabs.Count} schede concesse" : $"Azione {normAction} completata");
            RecordAudit($"tabs_{normAction}", "OK", parsedTabs.Count, 0, risk, false, "TabsOK", $"action={normAction},tabs={parsedTabs.Count}");

            string formatted = parsedTabs.Count > 0
                ? BrowserCopilotGuards.UntrustedDataNotice + "\n" + string.Join('\n', parsedTabs.Select(t => $"- [{t.Index}] {(t.IsCurrent ? "(attiva) " : "")}{t.Title} — {t.Url}"))
                : BrowserCopilotGuards.WrapUntrustedOutput(res.Output);

            return new BrowserActionResult(true, BrowserCopilotOutcome.Ok, formatted, OutputText: formatted);
        }
        catch (OperationCanceledException)
        {
            return HandleCancelled($"tabs_{normAction}", actionId, risk);
        }
        finally
        {
            EndActiveAction(linked);
        }
    }

    public async Task<BrowserActionResult> DownloadFileAsync(
        string elementRef,
        string elementLabel,
        string? destinationFolder = null,
        CancellationToken cancellationToken = default,
        bool policyAlreadyEvaluated = false)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        BrowserActionResult? preCheck = await EnsurePreconditionsAsync("download_file", ToolRiskLevel.DestructiveOrAdmin, requirePrivacyClear: true, cancellationToken).ConfigureAwait(false);
        if (preCheck is not null)
        {
            return preCheck;
        }

        if (string.IsNullOrWhiteSpace(elementRef))
        {
            return new BrowserActionResult(false, BrowserCopilotOutcome.BlockedInvalidArguments,
                "Specifica il riferimento dell'elemento di download da cliccare.");
        }

        string? requestedFolder = !string.IsNullOrWhiteSpace(destinationFolder)
            ? destinationFolder.Trim()
            : GetSettings().AuthorizedDownloadFolder;

        FileNavigationSettings fileSettings = _fileNavConfigStore?.Load() ?? FileNavigationSettings.Empty;
        FilePathValidationResult folderCheck = _pathGuard.ValidatePath(fileSettings, requestedFolder, requireExisting: true);
        if (!folderCheck.IsValid || !folderCheck.ExistsAsDirectory || string.IsNullOrWhiteSpace(folderCheck.CanonicalPath))
        {
            string err = folderCheck.ErrorMessage ?? "La cartella di download non rientra tra le cartelle autorizzate.";
            AddTimeline("download_file", "Download bloccato (cartella non autorizzata)", BrowserActionStatus.Failed, ToolRiskLevel.DestructiveOrAdmin, err);
            RecordAudit("download_file", "BlockedUnauthorizedFolder", 0, 0, ToolRiskLevel.DestructiveOrAdmin, false, "FolderNotAuthorized", "Outside allowlist");
            return new BrowserActionResult(false, BrowserCopilotOutcome.BlockedUnauthorizedFolder, err);
        }

        string safeLabel = BrowserCopilotGuards.RedactPageText(string.IsNullOrWhiteSpace(elementLabel) ? elementRef : elementLabel, GetExtraSecrets(), 120);
        string safeFolderName = Path.GetFileName(folderCheck.CanonicalPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));

        if (!policyAlreadyEvaluated)
        {
            PolicyEvaluation policy = await EvaluateBrowserPolicyAsync(
                "browser_download_file",
                $"Scarica file cliccando \"{safeLabel}\" nella cartella autorizzata \"{safeFolderName}\"?",
                ToolRiskLevel.DestructiveOrAdmin,
                JsonSerializer.Serialize(new { element = safeLabel, @ref = elementRef, authorizedFolder = safeFolderName }),
                cancellationToken).ConfigureAwait(false);

            if (!policy.IsPermitted)
            {
                return PolicyDeniedResult("download_file", policy, ToolRiskLevel.DestructiveOrAdmin);
            }
        }

        string actionId = AddTimeline("download_file", $"Download \"{safeLabel}\" in {safeFolderName}", BrowserActionStatus.Running, ToolRiskLevel.DestructiveOrAdmin, "Avvio download tramite Playwright MCP");
        using CancellationTokenSource linked = BeginActiveAction("Download file dal browser", cancellationToken);
        try
        {
            ToolExecutionResult res = await InvokePlaywrightClickAsync(elementRef.Trim(), safeLabel, linked.Token).ConfigureAwait(false);
            if (!res.IsSuccess)
            {
                string err = MaybeClassifyConnectionError(BrowserCopilotGuards.RedactPageText(res.ErrorMessage ?? "Download non riuscito.", GetExtraSecrets(), 240));
                UpdateTimeline(actionId, BrowserActionStatus.Failed, err);
                RecordAudit("download_file", "Failed", 0, 0, ToolRiskLevel.DestructiveOrAdmin, false, "DownloadFailed", "Click failed");
                return new BrowserActionResult(false, BrowserCopilotOutcome.Failed, err);
            }

            UpdateTimeline(actionId, BrowserActionStatus.Completed, $"Download avviato nella cartella autorizzata {safeFolderName}");
            RecordAudit("download_file", "OK", 0, 0, ToolRiskLevel.DestructiveOrAdmin, false, "DownloadStarted", "Authorized folder confirmed");
            return new BrowserActionResult(true, BrowserCopilotOutcome.Ok,
                $"Download avviato tramite Playwright MCP verso la cartella autorizzata \"{safeFolderName}\".",
                OutputText: BrowserCopilotGuards.WrapUntrustedOutput(res.Output));
        }
        catch (OperationCanceledException)
        {
            return HandleCancelled("download_file", actionId, ToolRiskLevel.DestructiveOrAdmin);
        }
        finally
        {
            EndActiveAction(linked);
        }
    }

    // --- 5. Natural Chat Command Integration ("Grail, compila questa pagina") ---

    public async Task<string?> TryHandleChatCommandAsync(string userMessage, CancellationToken cancellationToken = default)
    {
        bool hasPending = PendingFormFillPlan is not null;
        BrowserCopilotChatCommand cmd = BrowserCopilotCommandDetector.Detect(userMessage, hasPending);
        if (cmd.Kind == BrowserCopilotChatCommandKind.None)
        {
            return null;
        }

        if (cmd.Kind == BrowserCopilotChatCommandKind.CancelFormFill)
        {
            CancelPendingFormPlan();
            return "Piano di compilazione annullato: nessun campo è stato modificato nel browser.";
        }

        if (cmd.Kind == BrowserCopilotChatCommandKind.ConfirmFormFill)
        {
            BrowserActionResult exec = await ExecuteFormFillPlanAsync(cancellationToken: cancellationToken, policyAlreadyEvaluated: true).ConfigureAwait(false);
            return exec.Message;
        }

        if (!IsConnected && !GetSettings().Enabled)
        {
            BrowserEnvironmentStatus env = InspectEnvironment();
            return $"Il browser co-pilota non è ancora collegato.\n\n**Stato attuale:** {env.HonestStatusSummary}\n\n" +
                   "Apri **Impostazioni → Browser co-pilota** per completare l'installazione/collegamento guidato di Playwright MCP ufficiale con estensione e concedere la scheda del tuo browser.";
        }
        // Task 73: se era già configurato, i comandi sotto si ricollegano
        // da soli con prova live (EnsurePreconditionsAsync).

        if (cmd.Kind == BrowserCopilotChatCommandKind.PlanFormFill)
        {
            // Compilazione diretta: snapshot fresco e scrittura campo per
            // campo, senza piano persistente plan/execute e senza invio.
            BrowserActionResult directRes = await FillFieldsDirectAsync(
                cmd.InlineFieldValues, cancellationToken, policyAlreadyEvaluated: true).ConfigureAwait(false);
            return directRes.Message;
        }

        if (cmd.Kind == BrowserCopilotChatCommandKind.ListGrantedTabs)
        {
            BrowserActionResult tabsRes = await ManageTabsAsync("list", cancellationToken: cancellationToken).ConfigureAwait(false);
            return tabsRes.Message;
        }

        if (cmd.Kind == BrowserCopilotChatCommandKind.ReadActiveBrowserPage)
        {
            BrowserActionResult readRes = await ReadActivePageAsync(cancellationToken).ConfigureAwait(false);
            return readRes.Message;
        }

        return null;
    }

    // --- 6. Defense-in-depth Interceptor on raw mcp__playwright__* calls ---

    private async Task<ToolExecutionResult?> InterceptRawPlaywrightMcpCallAsync(
        McpDiscoveredTool descriptor,
        JsonElement arguments,
        CancellationToken cancellationToken)
    {
        if (!string.Equals(descriptor.ServerId, BrowserCopilotDefaults.ServerId, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        if (IsAnyKillSwitchEngaged())
        {
            RecordAudit("raw_mcp_guard", "BlockedKillSwitch", 0, 0, descriptor.RiskLevel, false, "KillSwitch", $"tool={descriptor.RemoteName}");
            return new ToolExecutionResult(false, string.Empty, "Azione browser bloccata dallo Stop di emergenza.");
        }

        if (IsTask39PrivacyPaused(out string privacyReason))
        {
            SetConnectionState(BrowserCopilotConnectionState.PausedPrivacy, $"Pausa privacy attiva ({privacyReason}).");
            RecordAudit("raw_mcp_guard", "BlockedPrivacy", 0, 0, descriptor.RiskLevel, true, "Task39PrivacyPause", $"tool={descriptor.RemoteName}");
            return new ToolExecutionResult(false, string.Empty, $"Azione browser messa in pausa privacy ({privacyReason}): Grail non legge né scrive su schermate sensibili.");
        }

        // Task 73: comando grezzo mcp__playwright__* con Browser co-pilota
        // già configurato ma connessione non verificata (es. server partito
        // dal preset generico senza token, o caduta dopo Chrome chiuso):
        // ricollega da solo con token salvato + prova live prima di eseguire.
        // Preset generico intatto: se il co-pilota non è configurato
        // (Enabled=false) il percorso preset resta quello di prima.
        if (!IsConnected && GetSettings().Enabled)
        {
            BrowserActionResult reconnect = await ConnectAsync(cancellationToken: cancellationToken)
                .ConfigureAwait(false);
            if (!reconnect.IsSuccess)
            {
                RecordAudit("raw_mcp_guard", "ReconnectFailed", 0, 0, descriptor.RiskLevel, false,
                    "AutoReconnectFailed", $"tool={descriptor.RemoteName}");
                return new ToolExecutionResult(false, string.Empty, reconnect.Message);
            }
        }

        string rawArgs = arguments.ValueKind == JsonValueKind.Undefined ? "{}" : arguments.GetRawText();

        if (BrowserCopilotGuards.IsCaptchaText(rawArgs, out _))
        {
            RecordAudit("raw_mcp_guard", "BlockedCaptcha", 0, 0, descriptor.RiskLevel, false, "CaptchaBlocked", $"tool={descriptor.RemoteName}");
            return new ToolExecutionResult(false, string.Empty, "Azione browser bloccata: Grail non aggira mai i CAPTCHA.");
        }

        string remote = descriptor.RemoteName.ToLowerInvariant();
        if (remote is "browser_type" or "browser_fill_form")
        {
            if (BrowserCopilotGuards.IsSensitiveField(rawArgs, remote, rawArgs, out string sensReason) ||
                MemorySecretGuard.ContainsSecret(rawArgs, GetExtraSecrets()))
            {
                SetConnectionState(BrowserCopilotConnectionState.PausedPrivacy, "Pausa privacy: blocco scrittura su campo sensibile.");
                RecordAudit("raw_mcp_guard", "BlockedSensitiveField", 0, 0, descriptor.RiskLevel, true, "SensitiveWriteBlocked", $"tool={descriptor.RemoteName}");
                return new ToolExecutionResult(false, string.Empty, $"Scrittura bloccata per privacy ({sensReason}): Grail non inserisce mai password, carte o codici.");
            }
        }

        if (remote == "browser_click" && BrowserCopilotGuards.IsHighRiskButtonOrAction(rawArgs, out string riskReason))
        {
            PolicyEvaluation eval = await EvaluateBrowserPolicyAsync(
                descriptor.RegisteredName,
                $"CONFERMA OBBLIGATORIA ({riskReason}): eseguire click nel browser?",
                ToolRiskLevel.DestructiveOrAdmin,
                BrowserCopilotGuards.RedactPageText(rawArgs, GetExtraSecrets(), 240),
                cancellationToken).ConfigureAwait(false);
            if (!eval.IsPermitted)
            {
                RecordAudit("raw_mcp_guard", "DeniedHighRiskClick", 0, 0, ToolRiskLevel.DestructiveOrAdmin, false, eval.ReasonCode, $"tool={descriptor.RemoteName}");
                return new ToolExecutionResult(false, string.Empty, eval.UserFacingMessage);
            }
        }

        return null;
    }

    // --- Internal Helpers ---

    private void ConfigureOfficialPlaywrightServer(BrowserEnvironmentStatus env)
    {
        McpClientConfig current = _mcpClientService.GetConfig();
        BrowserCopilotSettings settings = GetSettings();

        string command = env.NodeExecutablePath!;
        var args = new List<string>();
        if (env.PlaywrightMcpInstalled && !string.IsNullOrWhiteSpace(env.PlaywrightMcpCliPath))
        {
            args.Add(env.PlaywrightMcpCliPath);
        }
        else if (!string.IsNullOrWhiteSpace(env.NpxCliScriptPath))
        {
            args.Add(env.NpxCliScriptPath);
            args.Add("-y");
            args.Add(BrowserCopilotDefaults.OfficialPackageSpec);
        }
        else
        {
            command = "npx";
            args.Add("-y");
            args.Add(BrowserCopilotDefaults.OfficialPackageSpec);
        }

        args.Add(BrowserCopilotDefaults.OfficialExtensionFlag);

        if (!string.IsNullOrWhiteSpace(settings.AuthorizedDownloadFolder) && _fileNavConfigStore is not null)
        {
            FilePathValidationResult dirCheck = _pathGuard.ValidatePath(
                _fileNavConfigStore.Load(),
                settings.AuthorizedDownloadFolder,
                requireExisting: true);
            if (dirCheck.IsValid && dirCheck.ExistsAsDirectory && !string.IsNullOrWhiteSpace(dirCheck.CanonicalPath))
            {
                args.Add("--output-dir");
                args.Add(dirCheck.CanonicalPath);
            }
        }

        if (!string.IsNullOrWhiteSpace(settings.BrowserProfileDirName) &&
            !settings.BrowserProfileDirName.Any(char.IsControl))
        {
            args.Add("--profile-dir-name");
            args.Add(settings.BrowserProfileDirName);
        }

        var allowed = new List<string>(current.SafeAllowedCommands);
        if (!allowed.Any(c => string.Equals(c, command, StringComparison.OrdinalIgnoreCase)))
        {
            allowed.Add(command);
        }

        var servers = current.SafeServers
            .Where(s => !string.Equals(s.Id, BrowserCopilotDefaults.ServerId, StringComparison.OrdinalIgnoreCase))
            .ToList();

        servers.Add(new McpServerConfig(
            Id: BrowserCopilotDefaults.ServerId,
            DisplayName: "Playwright MCP (Browser Co-pilota — Estensione)",
            Command: command,
            Arguments: args,
            WorkingDirectory: null,
            IsEnabled: true,
            UserApproved: true,
            DefaultRiskLevel: ToolRiskLevel.ReversibleWrite,
            Notes: $"Pacchetto ufficiale Microsoft {BrowserCopilotDefaults.OfficialPackageName} ({env.PlaywrightMcpVersion ?? "latest"}) in modalità --extension."));

        _mcpClientService.SaveConfig(current with
        {
            ClientEnabled = true,
            AllowedCommands = allowed,
            Servers = servers
        });
    }


    private static string FormatSafeFields(IEnumerable<BrowserPageField> fields)
    {
        string[] safe = fields
            .Where(f => !f.IsSensitive)
            .Select(f =>
            {
                string group = string.IsNullOrWhiteSpace(f.GroupLabel) ||
                               string.Equals(f.GroupLabel, f.Label, StringComparison.OrdinalIgnoreCase)
                    ? string.Empty
                    : $"; gruppo: {f.GroupLabel}";
                string options = f.EffectiveOptions.Count == 0
                    ? string.Empty
                    : $"; opzioni: {string.Join(", ", f.EffectiveOptions.Take(12))}";
                return $"{f.Label} ({f.Role}{group}{options})";
            })
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(45)
            .ToArray();
        return safe.Length == 0 ? "nessuno" : string.Join(", ", safe);
    }

    private async Task<ToolExecutionResult> InvokePlaywrightDirectFillAsync(
        IReadOnlyList<BrowserFormFieldProposal> fields,
        CancellationToken cancellationToken)
    {
        int done = 0;
        var outputs = new StringBuilder();

        foreach (BrowserFormFieldProposal field in fields)
        {
            // Snapshot nuovo prima di ogni scrittura: il riferimento usato
            // è sempre quello appena letto, mai quello conservato in un piano.
            (BrowserPageSnapshot? snapshot, string? snapshotError) =
                await TryFreshSnapshotWithErrorAsync(cancellationToken).ConfigureAwait(false);
            if (snapshot is null)
            {
                return new ToolExecutionResult(false, string.Empty,
                    $"Snapshot fresco non riuscito prima del campo \"{field.FieldLabel}\": {snapshotError} " +
                    $"({done}/{fields.Count} campi compilati prima di fermarsi).");
            }

            // Rimappatura nello snapshot fresco con lo stesso matcher:
            // nome accessibile, contesto, placeholder e attributi, con
            // sinonimi. Vale solo una corrispondenza migliore univoca.
            BrowserPageField? fresh = BrowserFieldMatcher.FindUniqueMatch(
                snapshot.Fields.Where(f =>
                    string.Equals(f.Role, field.FieldType, StringComparison.OrdinalIgnoreCase)),
                field.RequestedLabel ?? field.FieldLabel,
                field.ProposedValue,
                out _,
                out int matchCount);
            if (fresh is null)
            {
                return new ToolExecutionResult(false, string.Empty,
                    $"Campo \"{field.FieldLabel}\" di tipo {field.FieldType}: trovate {matchCount} corrispondenze univoche " +
                    $"nello snapshot fresco, quindi Grail si ferma invece di scrivere a caso " +
                    $"({done}/{fields.Count} campi compilati prima di fermarsi).");
            }
            // Controlli in passi separati: con un unico || a cortocircuito,
            // se fresh.IsSensitive è già vero IsSensitiveField non viene
            // chiamata e sensitiveReason resterebbe non assegnata (CS0165).
            bool isSensitive = fresh.IsSensitive;
            string sensitiveReason = fresh.SensitiveReason ?? string.Empty;
            if (!isSensitive)
            {
                isSensitive = BrowserCopilotGuards.IsSensitiveField(
                    string.Join(' ', fresh.EffectiveMatchHints), fresh.Role, field.ProposedValue, out sensitiveReason);
            }
            if (!isSensitive && MemorySecretGuard.ContainsSecret(field.ProposedValue, GetExtraSecrets()))
            {
                isSensitive = true;
                sensitiveReason = "valore sensibile o segreto rilevato";
            }
            if (isSensitive)
            {
                if (string.IsNullOrWhiteSpace(sensitiveReason))
                {
                    sensitiveReason = "campo sensibile";
                }
                return new ToolExecutionResult(false, string.Empty,
                    $"Campo \"{fresh.Label}\" bloccato per privacy ({sensitiveReason}): " +
                    $"Grail non inserisce mai password, carte, IBAN, codici OTP o segreti " +
                    $"({done}/{fields.Count} campi compilati prima di fermarsi).");
            }

            ToolExecutionResult result;
            if (string.Equals(fresh.Role, "textbox", StringComparison.OrdinalIgnoreCase))
            {
                result = await InvokePlaywrightTypeFieldAsync(field, fresh.Ref, cancellationToken).ConfigureAwait(false);
            }
            else if (IsKnownFillFormFieldType(fresh.Role))
            {
                // browser_fill_form solo per un campo alla volta e solo
                // quando tipo ed etichetta sono noti dallo snapshot fresco.
                result = await InvokePlaywrightFillSingleKnownFieldAsync(field, fresh, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                return new ToolExecutionResult(false, string.Empty,
                    $"Campo \"{fresh.Label}\" di tipo sconosciuto \"{fresh.Role}\": Grail non lo traduce in un tipo inventato " +
                    $"e non usa automazione Windows per le pagine HTML " +
                    $"({done}/{fields.Count} campi compilati prima di fermarsi).");
            }

            if (!result.IsSuccess)
            {
                return new ToolExecutionResult(false, string.Empty,
                    $"Campo \"{fresh.Label}\" non compilato. Errore completo restituito da Playwright MCP: {result.ErrorMessage} " +
                    $"({done}/{fields.Count} campi compilati prima di fermarsi).");
            }

            done++;
            if (!string.IsNullOrWhiteSpace(result.Output))
            {
                outputs.AppendLine(result.Output);
            }
        }

        return new ToolExecutionResult(true, outputs.ToString());
    }

    private async Task<ToolExecutionResult> InvokePlaywrightTypeFieldAsync(
        BrowserFormFieldProposal field,
        string freshRef,
        CancellationToken cancellationToken)
    {
        if (!_mcpClientService.TryGetServerTool(BrowserCopilotDefaults.ServerId, "browser_type", out McpDiscoveredTool? typeTool) ||
            typeTool is null)
        {
            return new ToolExecutionResult(false, string.Empty,
                "Il server Playwright MCP connesso non espone browser_type, necessario per scrivere direttamente nei campi di testo.");
        }

        bool useTarget = SchemaHasProperty(typeTool.InputSchema, "target");
        var obj = new Dictionary<string, object?>
        {
            ["element"] = field.FieldLabel,
            ["text"] = field.ProposedValue,
            ["submit"] = false
        };
        obj[useTarget ? "target" : "ref"] = freshRef;
        using JsonDocument doc = JsonDocument.Parse(JsonSerializer.Serialize(obj));
        return await InvokePlaywrightToolAsync("browser_type", doc.RootElement, cancellationToken).ConfigureAwait(false);
    }

    private async Task<ToolExecutionResult> InvokePlaywrightFillSingleKnownFieldAsync(
        BrowserFormFieldProposal field,
        BrowserPageField fresh,
        CancellationToken cancellationToken)
    {
        if (!_mcpClientService.TryGetServerTool(BrowserCopilotDefaults.ServerId, "browser_fill_form", out McpDiscoveredTool? fillTool) ||
            fillTool is null)
        {
            return new ToolExecutionResult(false, string.Empty,
                $"Il server Playwright MCP connesso non espone browser_fill_form, necessario per il campo noto \"{fresh.Label}\" di tipo {fresh.Role}.");
        }

        if (!BrowserFieldMatcher.TryNormalizeNonTextValue(
                fresh, field.ProposedValue, out string normalizedValue, out string valueError))
        {
            return new ToolExecutionResult(false, string.Empty,
                $"Campo \"{fresh.Label}\" di tipo {fresh.Role}: {valueError}. Nessun dato è stato scritto in questo campo.");
        }

        bool useTargetProperty = SchemaUsesTargetForFillForm(fillTool.InputSchema);
        var payloadField = new Dictionary<string, object?>
        {
            ["name"] = fresh.Label,
            ["type"] = fresh.Role.ToLowerInvariant(),
            ["value"] = normalizedValue
        };
        payloadField[useTargetProperty ? "target" : "ref"] = fresh.Ref;

        using JsonDocument doc = JsonDocument.Parse(JsonSerializer.Serialize(new { fields = new[] { payloadField } }));
        return await InvokePlaywrightToolAsync("browser_fill_form", doc.RootElement, cancellationToken).ConfigureAwait(false);
    }

    private static bool IsKnownFillFormFieldType(string role) =>
        role.ToLowerInvariant() is "checkbox" or "radio" or "combobox" or "slider";

    private async Task<(BrowserPageSnapshot? Snapshot, string? Error)> TryFreshSnapshotWithErrorAsync(
        CancellationToken cancellationToken)
    {
        if (!_mcpClientService.TryGetServerTool(BrowserCopilotDefaults.ServerId, "browser_snapshot", out McpDiscoveredTool? snapTool) ||
            snapTool is null)
        {
            return (null, "il server Playwright MCP connesso non espone browser_snapshot.");
        }

        using JsonDocument empty = JsonDocument.Parse("{}");
        ToolExecutionResult res = await InvokePlaywrightToolAsync("browser_snapshot", empty.RootElement, cancellationToken)
            .ConfigureAwait(false);
        return res.IsSuccess
            ? (BrowserSnapshotParser.ParseSnapshot(res.Output, extraSecrets: GetExtraSecrets()), null)
            : (null, res.ErrorMessage ?? "errore sconosciuto durante browser_snapshot.");
    }

    private async Task<BrowserPageSnapshot?> TryFreshSnapshotAsync(CancellationToken cancellationToken)
    {
        (BrowserPageSnapshot? snapshot, _) = await TryFreshSnapshotWithErrorAsync(cancellationToken).ConfigureAwait(false);
        return snapshot;
    }

    /// <summary>
    /// Errore Playwright completo per l'utente e per il modello: vengono
    /// oscurati soltanto segreti e dati sensibili, senza tagliare il
    /// messaggio a poche centinaia di caratteri e senza ridurlo a un
    /// generico "Errore esecuzione".
    /// </summary>
    private string FormatPlaywrightError(string rawMessage)
    {
        string redacted = BrowserCopilotGuards.RedactPageText(
            rawMessage, GetExtraSecrets(), maxChars: int.MaxValue);
        return MaybeClassifyConnectionError(redacted);
    }

    private async Task<ToolExecutionResult> InvokePlaywrightClickAsync(
        string elementRef,
        string elementLabel,
        CancellationToken cancellationToken)
    {
        if (!_mcpClientService.TryGetServerTool(BrowserCopilotDefaults.ServerId, "browser_click", out McpDiscoveredTool? clickTool) ||
            clickTool is null)
        {
            return new ToolExecutionResult(false, string.Empty,
                "Strumento Playwright MCP 'browser_click' non disponibile.");
        }

        ToolExecutionResult first = await InvokeClickOnceAsync(clickTool, elementRef, elementLabel, cancellationToken)
            .ConfigureAwait(false);
        if (first.IsSuccess)
        {
            return first;
        }

        // Un solo retry con ref fresco: snapshot nuovo, rimappa per etichetta
        // esatta univoca, hover se disponibile. Etichetta assente/ambigua:
        // errore originale dichiarato, nessun click a caso.
        BrowserPageSnapshot? snapshot = await TryFreshSnapshotAsync(cancellationToken).ConfigureAwait(false);
        if (snapshot is null)
        {
            return first;
        }

        var refs = snapshot.Buttons
            .Where(b => string.Equals(b.Label, elementLabel, StringComparison.OrdinalIgnoreCase))
            .Select(b => b.Ref)
            .Concat(snapshot.Fields
                .Where(f => string.Equals(f.Label, elementLabel, StringComparison.OrdinalIgnoreCase))
                .Select(f => f.Ref))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (refs.Count != 1)
        {
            return first;
        }

        if (_mcpClientService.TryGetServerTool(BrowserCopilotDefaults.ServerId, "browser_hover", out McpDiscoveredTool? hoverTool) &&
            hoverTool is not null)
        {
            bool hoverTarget = SchemaHasProperty(hoverTool.InputSchema, "target");
            var hoverObj = new Dictionary<string, object?> { ["element"] = elementLabel };
            hoverObj[hoverTarget ? "target" : "ref"] = refs[0];
            using JsonDocument hoverDoc = JsonDocument.Parse(JsonSerializer.Serialize(hoverObj));
            await InvokePlaywrightToolAsync("browser_hover", hoverDoc.RootElement, cancellationToken).ConfigureAwait(false);
        }

        ToolExecutionResult retry = await InvokeClickOnceAsync(clickTool, refs[0], elementLabel, cancellationToken)
            .ConfigureAwait(false);
        return retry.IsSuccess
            ? new ToolExecutionResult(true, $"Click riuscito al secondo tentativo con ref fresco ({refs[0]}).\n{retry.Output}")
            : new ToolExecutionResult(false, string.Empty,
                $"Click non riuscito: {first.ErrorMessage} Retry con ref fresco ({refs[0]}) non riuscito: {retry.ErrorMessage}");
    }

    private async Task<ToolExecutionResult> InvokeClickOnceAsync(
        McpDiscoveredTool clickTool,
        string elementRef,
        string elementLabel,
        CancellationToken cancellationToken)
    {
        bool useTarget = SchemaHasProperty(clickTool.InputSchema, "target");
        var obj = new Dictionary<string, object?>
        {
            ["element"] = elementLabel
        };
        obj[useTarget ? "target" : "ref"] = elementRef;

        using JsonDocument doc = JsonDocument.Parse(JsonSerializer.Serialize(obj));
        return await InvokePlaywrightToolAsync("browser_click", doc.RootElement, cancellationToken)
            .ConfigureAwait(false);
    }

    private static bool SchemaHasProperty(JsonElement schema, string propName) =>
        schema.ValueKind == JsonValueKind.Object &&
        schema.TryGetProperty("properties", out JsonElement props) &&
        props.ValueKind == JsonValueKind.Object &&
        props.TryGetProperty(propName, out _);

    private static bool SchemaUsesTargetForFillForm(JsonElement schema)
    {
        if (schema.ValueKind == JsonValueKind.Object &&
            schema.TryGetProperty("properties", out JsonElement props) &&
            props.TryGetProperty("fields", out JsonElement fieldsEl) &&
            fieldsEl.TryGetProperty("items", out JsonElement itemsEl) &&
            itemsEl.TryGetProperty("properties", out JsonElement itemProps))
        {
            return itemProps.TryGetProperty("target", out _) && !itemProps.TryGetProperty("ref", out _);
        }

        return false;
    }

    /// <summary>
    /// Task 73: comando di prova live verso l'estensione (browser_tabs
    /// list, sola lettura). È il primo vero contatto con Chrome/estensione/
    /// token/scheda concessa: se fallisce, il punto di rottura è qui e la
    /// causa viene classificata distinta, mai un falso "connesso".
    /// </summary>
    private async Task<ToolExecutionResult> ProbeExtensionAsync(CancellationToken cancellationToken)
    {
        if (!_mcpClientService.TryGetServerTool(BrowserCopilotDefaults.ServerId, "browser_tabs", out _))
        {
            return new ToolExecutionResult(false, string.Empty,
                "Il server Playwright MCP collegato non espone browser_tabs: impossibile verificare l'estensione, connessione non dichiarata.");
        }

        using JsonDocument args = JsonDocument.Parse("""{"action":"list"}""");
        return await _mcpClientService
            .InvokeServerToolAsync(BrowserCopilotDefaults.ServerId, "browser_tabs", args.RootElement, cancellationToken, bypassInterceptor: true)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Task 73: invoca uno strumento Playwright e, se il guasto è del
    /// collegamento (estensione/Chrome/token/scheda), invalida la verifica
    /// e chiude il processo MCP residuo così il prossimo comando si
    /// ricollega da solo con un collegamento nuovo invece di restare
    /// bloccato sullo stato residuo. Errori di pagina non toccano nulla.
    /// </summary>
    private async Task<ToolExecutionResult> InvokePlaywrightToolAsync(
        string remoteToolName, JsonElement arguments, CancellationToken cancellationToken)
    {
        // Lo snapshot accessibile interno deve essere parsato per intero:
        // col limite generico MCP di 4.000 caratteri, in una pagina lunga
        // come RoboForm i campi dopo "User ID" sparivano prima del parser.
        // L'output grezzo non va al modello: Grail ne restituisce solo il
        // riepilogo sicuro. Anche gli errori Playwright restano completi.
        int maxOutputChars = string.Equals(remoteToolName, "browser_snapshot", StringComparison.OrdinalIgnoreCase)
            ? 250_000
            : 100_000;
        ToolExecutionResult result = await _mcpClientService
            .InvokeServerToolAsync(
                BrowserCopilotDefaults.ServerId,
                remoteToolName,
                arguments,
                cancellationToken,
                bypassInterceptor: true,
                maxOutputChars: maxOutputChars)
            .ConfigureAwait(false);
        if (!result.IsSuccess && PlaywrightConnectionDiagnostics.IsConnectionFailure(result.ErrorMessage))
        {
            _extensionVerified = false;
            // Piano/snapshot della sessione caduta non sono più validi dopo
            // un ricollegamento: mai eseguire riferimenti vecchi alla cieca.
            lock (_stateLock) { _pendingPlan = null; }
            await _mcpClientService.DisconnectServerAsync(BrowserCopilotDefaults.ServerId).ConfigureAwait(false);
            SetConnectionState(BrowserCopilotConnectionState.Error,
                ClassifyPlaywrightError(result.ErrorMessage));
        }
        return result;
    }

    /// <summary>
    /// Task 73: precondizioni con ricollegamento automatico. Se il browser
    /// era già configurato (Enabled salvato, nessun Disconnetti manuale) ma
    /// la connessione verificata è caduta o non è mai partita (Chrome era
    /// chiuso, profilo sbagliato, processo residuo chiuso dopo un guasto),
    /// il comando riprova da solo il collegamento completo con prova live:
    /// aperto Chrome col profilo giusto, "leggi pagina" e gli altri comandi
    /// ripartono senza reinserire il token e senza premere Collega.
    /// Mai configurato o disconnesso a mano: resta spento e guidato.
    /// </summary>
    private async Task<BrowserActionResult?> EnsurePreconditionsAsync(
        string operation, ToolRiskLevel riskLevel, bool requirePrivacyClear,
        CancellationToken cancellationToken = default)
    {
        if (IsAnyKillSwitchEngaged())
        {
            return CheckPreconditions(operation, riskLevel, requirePrivacyClear);
        }

        if (!IsConnected && GetSettings().Enabled)
        {
            BrowserActionResult reconnect = await ConnectAsync(cancellationToken: cancellationToken)
                .ConfigureAwait(false);
            if (!reconnect.IsSuccess)
            {
                RecordAudit(operation, "ReconnectFailed", 0, 0, riskLevel, false,
                    "AutoReconnectFailed", "Extension probe failed on reconnect");
                return reconnect;
            }
        }

        return CheckPreconditions(operation, riskLevel, requirePrivacyClear);
    }

    private BrowserActionResult? CheckPreconditions(string operation, ToolRiskLevel riskLevel, bool requirePrivacyClear)
    {
        if (IsAnyKillSwitchEngaged())
        {
            SetConnectionState(BrowserCopilotConnectionState.BlockedByKillSwitch, "Bloccato dallo Stop di emergenza.");
            RecordAudit(operation, "BlockedKillSwitch", 0, 0, riskLevel, false, "KillSwitch", "Blocked");
            return new BrowserActionResult(false, BrowserCopilotOutcome.BlockedKillSwitch, "Azione browser bloccata dallo Stop di emergenza.");
        }

        if (!IsConnected)
        {
            RecordAudit(operation, "NotConnected", 0, 0, riskLevel, false, "NotConnected", "Playwright MCP disconnected");
            return new BrowserActionResult(false, BrowserCopilotOutcome.NotConnected,
                "Browser co-pilota non connesso. Collegalo prima con Playwright MCP ufficiale in Impostazioni → Browser co-pilota.");
        }

        if (requirePrivacyClear && IsTask39PrivacyPaused(out string privacyReason))
        {
            SetConnectionState(BrowserCopilotConnectionState.PausedPrivacy, $"Pausa privacy attiva ({privacyReason}).");
            AddTimeline(operation, "Pausa privacy attiva", BrowserActionStatus.BlockedPrivacy, riskLevel, privacyReason);
            RecordAudit(operation, "BlockedPrivacy", 0, 0, riskLevel, true, "Task39PrivacyPause", "Sensitive screen active");
            return new BrowserActionResult(false, BrowserCopilotOutcome.BlockedPrivacy,
                $"Pausa privacy attiva ({privacyReason}): Grail si è fermato automaticamente su un campo o una finestra sensibile.");
        }

        return null;
    }

    private bool IsTask39PrivacyPaused(out string reason)
    {
        reason = string.Empty;
        if (_copilotEyesCoordinator is null)
        {
            return false;
        }

        // Nessuna scansione continua: riverifica la sensibilità dal vivo a ogni azione esplicita.
        SensitiveScreenDetection live = _copilotEyesCoordinator.CheckCurrentSensitivity();
        if (live.IsSensitive)
        {
            reason = live.SafeReasonLabel ?? "campo o schermata sensibile";
            return true;
        }

        return false;
    }

    private async Task<PolicyEvaluation> EvaluateBrowserPolicyAsync(
        string toolName,
        string description,
        ToolRiskLevel riskLevel,
        string argsJson,
        CancellationToken cancellationToken)
    {
        using JsonDocument doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(argsJson) ? "{}" : argsJson);
        var synthetic = new PolicyProxyTool(toolName, description, riskLevel);
        return await _policyEngine
            .EvaluateAsync(toolName, synthetic, doc.RootElement, activeApiKey: null, cancellationToken: cancellationToken)
            .ConfigureAwait(false);
    }

    private BrowserActionResult PolicyDeniedResult(string operation, PolicyEvaluation policy, ToolRiskLevel riskLevel)
    {
        BrowserCopilotOutcome outcome = policy.Decision switch
        {
            PolicyDecision.DeniedKillSwitch => BrowserCopilotOutcome.BlockedKillSwitch,
            PolicyDecision.DeniedByUser => BrowserCopilotOutcome.BlockedByPolicy,
            _ => BrowserCopilotOutcome.BlockedPolicy
        };
        AddTimeline(operation, "Azione bloccata dalle regole",
            outcome == BrowserCopilotOutcome.BlockedKillSwitch ? BrowserActionStatus.BlockedKillSwitch : BrowserActionStatus.BlockedByPolicy,
            riskLevel, policy.UserFacingMessage);
        RecordAudit(operation, outcome.ToString(), 0, 0, riskLevel, false, policy.ReasonCode, "Policy denied");
        return new BrowserActionResult(false, outcome, policy.UserFacingMessage);
    }

    private BrowserActionResult HandleCancelled(string operation, string actionId, ToolRiskLevel riskLevel)
    {
        bool ks = IsAnyKillSwitchEngaged();
        UpdateTimeline(actionId, ks ? BrowserActionStatus.BlockedKillSwitch : BrowserActionStatus.StoppedByUser,
            ks ? "Interrotto dallo Stop di emergenza" : "Fermato dall'utente");
        RecordAudit(operation, ks ? "BlockedKillSwitch" : "StoppedByUser", 0, 0, riskLevel, false, ks ? "KillSwitch" : "UserStop", "Cancelled");
        return new BrowserActionResult(false, ks ? BrowserCopilotOutcome.BlockedKillSwitch : BrowserCopilotOutcome.StoppedByUser,
            ks ? "Azione browser interrotta dallo Stop di emergenza." : "Azione browser fermata su tua richiesta.");
    }

    private CancellationTokenSource BeginActiveAction(string label, CancellationToken callerToken)
    {
        var linked = CancellationTokenSource.CreateLinkedTokenSource(callerToken, _killSwitch.Token);
        lock (_stateLock)
        {
            _activeActionCts = linked;
            _activeActionLabel = label;
        }

        PublishStatus();
        return linked;
    }

    private void EndActiveAction(CancellationTokenSource cts)
    {
        lock (_stateLock)
        {
            if (ReferenceEquals(_activeActionCts, cts))
            {
                _activeActionCts = null;
                _activeActionLabel = null;
            }
        }

        PublishStatus();
    }

    private string AddTimeline(string operation, string label, BrowserActionStatus status, ToolRiskLevel riskLevel, string summary)
    {
        string id = Guid.NewGuid().ToString("N")[..10];
        var entry = new BrowserActionTimelineEntry(
            ActionId: id,
            TimestampUtc: _timeProvider.GetUtcNow(),
            Operation: operation,
            Label: BrowserCopilotGuards.RedactPageText(label, GetExtraSecrets(), 120),
            Status: status,
            RiskLevel: riskLevel,
            Summary: BrowserCopilotGuards.RedactPageText(summary, GetExtraSecrets(), 180));

        IReadOnlyList<BrowserActionTimelineEntry> snapshot;
        lock (_stateLock)
        {
            _timeline.Insert(0, entry);
            if (_timeline.Count > BrowserCopilotDefaults.MaxTimelineEntries)
            {
                _timeline.RemoveRange(BrowserCopilotDefaults.MaxTimelineEntries, _timeline.Count - BrowserCopilotDefaults.MaxTimelineEntries);
            }

            snapshot = _timeline.ToList();
        }

        TimelineChanged?.Invoke(this, snapshot);
        return id;
    }

    private void UpdateTimeline(string actionId, BrowserActionStatus status, string summary)
    {
        IReadOnlyList<BrowserActionTimelineEntry>? snapshot = null;
        lock (_stateLock)
        {
            int idx = _timeline.FindIndex(t => string.Equals(t.ActionId, actionId, StringComparison.Ordinal));
            if (idx >= 0)
            {
                _timeline[idx] = _timeline[idx] with
                {
                    Status = status,
                    Summary = BrowserCopilotGuards.RedactPageText(summary, GetExtraSecrets(), 180)
                };
                snapshot = _timeline.ToList();
            }
        }

        if (snapshot is not null)
        {
            TimelineChanged?.Invoke(this, snapshot);
        }
    }

    private void SetConnectionState(BrowserCopilotConnectionState state, string message)
    {
        lock (_stateLock)
        {
            _connectionState = state;
            _statusMessage = message;
        }

        PublishStatus();
    }

    private void PublishStatus() =>
        StatusChanged?.Invoke(this, GetStatusSnapshot());

    private void RecordAudit(
        string operation,
        string outcome,
        int tabCount,
        int fieldCount,
        ToolRiskLevel riskLevel,
        bool privacyPaused,
        string reasonCode,
        string summary)
    {
        _auditSink?.RecordBrowserCopilotAudit(
            operation,
            outcome,
            Math.Max(0, tabCount),
            Math.Max(0, fieldCount),
            riskLevel.ToString(),
            privacyPaused,
            reasonCode,
            summary);
    }

    private IEnumerable<string?> GetExtraSecrets() =>
        (_extraSecretsProvider?.Invoke() ?? []).Concat(CollectSecrets());

    /// <summary>Replaces only connection-level failures; page errors stay as-is (redacted).</summary>
    private string MaybeClassifyConnectionError(string redacted) =>
        PlaywrightConnectionDiagnostics.IsConnectionFailure(redacted)
            ? ClassifyPlaywrightError(redacted)
            : redacted;

    private string ClassifyPlaywrightError(string? rawMessage, BrowserEnvironmentStatus? env = null)
    {
        env ??= InspectEnvironment();
        string redacted = BrowserCopilotGuards.RedactPageText(rawMessage ?? string.Empty, GetExtraSecrets(), 240);
        return PlaywrightConnectionDiagnostics.Classify(redacted, env.ExtensionInstalled, HasSavedExtensionToken);
    }

    private bool IsAnyKillSwitchEngaged() =>
        _killSwitch.IsEngaged || (_sharedKillSwitch?.IsEngaged() ?? false);

    private void OnKillSwitchStateChanged(object? sender, bool engaged)
    {
        if (engaged)
        {
            _ = DisconnectAsync();
        }
        else
        {
            SetConnectionState(BrowserCopilotConnectionState.Disconnected, "Stop di emergenza disattivato. Puoi ricollegare il browser co-pilota quando vuoi.");
        }
    }

    private void OnMcpConnectionStateChanged(object? sender, string serverId)
    {
        if (!string.Equals(serverId, BrowserCopilotDefaults.ServerId, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        if (!_mcpClientService.IsServerConnected(BrowserCopilotDefaults.ServerId))
        {
            _extensionVerified = false;
            lock (_stateLock)
            {
                if (_connectionState is BrowserCopilotConnectionState.Connected or BrowserCopilotConnectionState.PausedPrivacy)
                {
                    _connectionState = IsAnyKillSwitchEngaged()
                        ? BrowserCopilotConnectionState.BlockedByKillSwitch
                        : BrowserCopilotConnectionState.Disconnected;
                    _statusMessage = "Connessione Playwright MCP chiusa.";
                    _pendingPlan = null;
                }
            }
        }

        PublishStatus();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _killSwitch.StateChanged -= OnKillSwitchStateChanged;
        _mcpClientService.ConnectionStateChanged -= OnMcpConnectionStateChanged;
        _mcpClientService.SetToolCallInterceptor(null);
        CancelActiveAction();
    }

    private sealed class PolicyProxyTool(string name, string description, ToolRiskLevel riskLevel) : IAgentTool
    {
        public ToolDefinition Definition { get; } = new(name, description, riskLevel, ParseEmpty());

        public Task<ToolExecutionResult> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ToolExecutionResult(true, "{}"));

        private static JsonElement ParseEmpty()
        {
            using JsonDocument doc = JsonDocument.Parse("""{"type":"object","properties":{}}""");
            return doc.RootElement.Clone();
        }
    }
}
