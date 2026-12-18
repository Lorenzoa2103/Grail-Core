using Grail.Core.Policy;
using Grail.Core.Storage;

namespace Grail.Core.Integrations;

/// <summary>
/// Coordinates the two remote command routes enforcing Lorenzo's rule:
/// "One active route at a time, unused tools stopped with zero RAM/CPU impact."
/// - When Tailscale direct is enabled AND Tailscale is connected: starts TailscaleDirectServer
///   on 100.64.0.0/10 for the dashboard. Render long polling stays ON: it is the
///   Muse command/report channel and the declared fallback if the direct
///   dashboard probe fails. Pausing it at startup left AgentLink amber/deaf
///   until the user toggled the Muse connection off and on (fix-4).
/// - When Tailscale is unavailable, disabled, or KillSwitch engages: stops TailscaleDirectServer
///   immediately (0 RAM); Render long polling keeps running unless KillSwitch is engaged.
/// </summary>
public sealed class TailscaleRouteCoordinator : IAsyncDisposable
{
    private readonly TailscaleService _tailscaleService;
    private readonly TailscaleDirectServer _directServer;
    private readonly TailscaleDirectConfigStore _configStore;
    private readonly Func<bool> _isRenderPollingEnabled;
    private readonly Action _startRenderPolling;
    private readonly Action _stopRenderPolling;
    private readonly Action<bool>? _onDirectModeChanged;
    private readonly KillSwitch _killSwitch;
    private readonly SqliteChatStore? _auditStore;
    private readonly TimeProvider _timeProvider;
    private readonly SemaphoreSlim _reconcileGate = new(1, 1);
    private readonly Lock _stateGate = new();
    private readonly bool _useTestLoopbackBind;

    private RemoteRouteStatusSnapshot _status;
    private bool _disposed;

    public event EventHandler<RemoteRouteStatusSnapshot>? StatusChanged;

    public TailscaleRouteCoordinator(
        TailscaleService tailscaleService,
        TailscaleDirectServer directServer,
        TailscaleDirectConfigStore configStore,
        Func<bool> isRenderPollingEnabled,
        Action startRenderPolling,
        Action stopRenderPolling,
        KillSwitch killSwitch,
        Action<bool>? onDirectModeChanged = null,
        SqliteChatStore? auditStore = null,
        TimeProvider? timeProvider = null,
        bool useTestLoopbackBind = false)
    {
        _tailscaleService = tailscaleService ?? throw new ArgumentNullException(nameof(tailscaleService));
        _directServer = directServer ?? throw new ArgumentNullException(nameof(directServer));
        _configStore = configStore ?? throw new ArgumentNullException(nameof(configStore));
        _isRenderPollingEnabled = isRenderPollingEnabled ?? throw new ArgumentNullException(nameof(isRenderPollingEnabled));
        _startRenderPolling = startRenderPolling ?? throw new ArgumentNullException(nameof(startRenderPolling));
        _stopRenderPolling = stopRenderPolling ?? throw new ArgumentNullException(nameof(stopRenderPolling));
        _killSwitch = killSwitch ?? throw new ArgumentNullException(nameof(killSwitch));
        _onDirectModeChanged = onDirectModeChanged;
        _auditStore = auditStore;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _useTestLoopbackBind = useTestLoopbackBind;

        _status = new RemoteRouteStatusSnapshot(
            ActiveRoute: ActiveRemoteRoute.None,
            TailscaleDirectEnabled: _configStore.LoadSettings().Enabled,
            TailscaleConnected: false,
            DirectServerRunning: false,
            RenderPollingPausedByDirect: false,
            DirectDnsUrl: null,
            DirectHttpUrlForLocal: null,
            TailscaleDnsName: null,
            Summary: "Percorso remoto non ancora verificato.",
            UpdatedUtc: _timeProvider.GetUtcNow());

        _killSwitch.StateChanged += OnKillSwitchStateChanged;
    }

    public TailscaleDirectSettings GetSettings() => _configStore.LoadSettings();

    public RemoteRouteStatusSnapshot Status
    {
        get
        {
            lock (_stateGate)
            {
                return _status;
            }
        }
    }

    public async Task<RemoteRouteStatusSnapshot> UpdateSettingsAndReconcileAsync(
        TailscaleDirectSettings settings,
        CancellationToken cancellationToken = default)
    {
        _configStore.SaveSettings(settings);
        return await ReconcileAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<RemoteRouteStatusSnapshot> ReconcileAsync(CancellationToken cancellationToken = default)
    {
        await _reconcileGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_disposed)
            {
                return Status;
            }

            TailscaleDirectSettings settings = _configStore.LoadSettings();
            DateTimeOffset nowUtc = _timeProvider.GetUtcNow();
            bool renderEnabled = _isRenderPollingEnabled();

            if (_killSwitch.IsEngaged)
            {
                await _tailscaleService.DisableServeHttpsAsync(settings.Port, cancellationToken).ConfigureAwait(false);
                await _directServer.StopAsync(cancellationToken).ConfigureAwait(false);
                _stopRenderPolling();
                _onDirectModeChanged?.Invoke(false);
                return PublishIfChanged(new RemoteRouteStatusSnapshot(
                    ActiveRoute: ActiveRemoteRoute.None,
                    TailscaleDirectEnabled: settings.Enabled,
                    TailscaleConnected: _tailscaleService.LastKnownStatus?.IsConnected ?? false,
                    DirectServerRunning: false,
                    RenderPollingPausedByDirect: false,
                    DirectDnsUrl: null,
                    DirectHttpUrlForLocal: null,
                    TailscaleDnsName: _tailscaleService.LastKnownStatus?.DeviceDnsName,
                    Summary: "Tutti i canali remoti fermati dallo Stop emergenza.",
                    UpdatedUtc: nowUtc));
            }

            if (settings.Enabled)
            {
                TailscaleStatusSnapshot ts = await _tailscaleService.CheckStatusAsync(cancellationToken).ConfigureAwait(false);
                if (ts.IsConnected && !string.IsNullOrWhiteSpace(ts.TailscaleIpv4))
                {
                    TailscaleDirectServerStatus serverStatus = _useTestLoopbackBind
                        ? await _directServer.StartForTestsAsync("127.0.0.1", 0, ts.DeviceDnsName, cancellationToken).ConfigureAwait(false)
                        : await _directServer.StartAsync(ts.TailscaleIpv4, settings.Port, ts.DeviceDnsName, settings.AllowLoopbackForServe, cancellationToken).ConfigureAwait(false);

                    if (serverStatus.IsRunning)
                    {
                        // Dashboard HTTPS: esponi il servizio locale in HTTPS
                        // MagicDNS con tailscale serve, automaticamente.
                        TailscaleServeResult serve = _useTestLoopbackBind
                            ? new TailscaleServeResult(true, 443, "Test loopback.")
                            : await _tailscaleService.EnsureServeHttpsAsync(serverStatus.Port, cancellationToken).ConfigureAwait(false);
                        string? httpsDirectUrl = null;
                        if (serve.IsSuccess && !string.IsNullOrWhiteSpace(ts.DeviceDnsName))
                        {
                            string dns = ts.DeviceDnsName.Trim().TrimEnd('.');
                            httpsDirectUrl = serve.HttpsPort == 443
                                ? $"https://{dns}"
                                : $"https://{dns}:{serve.HttpsPort}";
                        }
                        // fix-4: mai spegnere il polling Render per il diretto.
                        // PreferDirectWhenAvailable è solo la preferenza di
                        // strada della dashboard, non un interruttore AgentLink.
                        bool pausedRender = false;
                        if (renderEnabled)
                        {
                            _startRenderPolling();
                        }

                        _onDirectModeChanged?.Invoke(true);
                        return PublishIfChanged(new RemoteRouteStatusSnapshot(
                            ActiveRoute: ActiveRemoteRoute.TailscaleDirect,
                            TailscaleDirectEnabled: true,
                            TailscaleConnected: true,
                            DirectServerRunning: true,
                            RenderPollingPausedByDirect: pausedRender,
                            // fix-4: pubblicizza l'URL HTTPS solo se tailscale serve è davvero riuscito.
                            DirectDnsUrl: httpsDirectUrl,
                            DirectHttpUrlForLocal: serverStatus.DirectHttpUrlForLocal,
                            TailscaleDnsName: ts.DeviceDnsName,
                            Summary: !serve.IsSuccess
                                ? $"Servizio diretto attivo, ma dashboard HTTPS non pronta: {serve.Message} Intanto la dashboard usa il fallback cifrato via Render."
                                : $"Strada attiva: diretta privata Tailscale, HTTPS automatico pronto per la dashboard ({httpsDirectUrl}). Ascolto Muse via Render sempre attivo come canale comandi e fallback dichiarato.",
                            UpdatedUtc: nowUtc));
                    }
                }

                // Tailscale unavailable or server failed to bind -> transparent fallback to Render.
                await _tailscaleService.DisableServeHttpsAsync(settings.Port, cancellationToken).ConfigureAwait(false);
                await _directServer.StopAsync(cancellationToken).ConfigureAwait(false);
                _onDirectModeChanged?.Invoke(false);
                if (renderEnabled)
                {
                    _startRenderPolling();
                    return PublishIfChanged(new RemoteRouteStatusSnapshot(
                        ActiveRoute: ActiveRemoteRoute.RenderCloudFallback,
                        TailscaleDirectEnabled: true,
                        TailscaleConnected: ts.IsConnected,
                        DirectServerRunning: false,
                        RenderPollingPausedByDirect: false,
                        DirectDnsUrl: null,
                        DirectHttpUrlForLocal: null,
                        TailscaleDnsName: ts.DeviceDnsName,
                        Summary: "Tailscale non disponibile ora: attivo fallback automatico su Render/Cloudflare (proiezione schermo limitata e lenta).",
                        UpdatedUtc: nowUtc));
                }

                return PublishIfChanged(new RemoteRouteStatusSnapshot(
                    ActiveRoute: ActiveRemoteRoute.None,
                    TailscaleDirectEnabled: true,
                    TailscaleConnected: ts.IsConnected,
                    DirectServerRunning: false,
                    RenderPollingPausedByDirect: false,
                    DirectDnsUrl: null,
                    DirectHttpUrlForLocal: null,
                    TailscaleDnsName: ts.DeviceDnsName,
                    Summary: "Tailscale non connesso e polling Render non attivo.",
                    UpdatedUtc: nowUtc));
            }

            // Direct mode disabled -> zero local listener, Render handles remote traffic if enabled.
            await _tailscaleService.DisableServeHttpsAsync(settings.Port, cancellationToken).ConfigureAwait(false);
                await _directServer.StopAsync(cancellationToken).ConfigureAwait(false);
            _onDirectModeChanged?.Invoke(false);
            if (renderEnabled)
            {
                _startRenderPolling();
                return PublishIfChanged(new RemoteRouteStatusSnapshot(
                    ActiveRoute: ActiveRemoteRoute.RenderCloudFallback,
                    TailscaleDirectEnabled: false,
                    TailscaleConnected: _tailscaleService.LastKnownStatus?.IsConnected ?? false,
                    DirectServerRunning: false,
                    RenderPollingPausedByDirect: false,
                    DirectDnsUrl: null,
                    DirectHttpUrlForLocal: null,
                    TailscaleDnsName: _tailscaleService.LastKnownStatus?.DeviceDnsName,
                    Summary: "Strada attiva: cloud Render/Cloudflare (servizio diretto Tailscale spento, 0 RAM).",
                    UpdatedUtc: nowUtc));
            }

            return PublishIfChanged(new RemoteRouteStatusSnapshot(
                ActiveRoute: ActiveRemoteRoute.None,
                TailscaleDirectEnabled: false,
                TailscaleConnected: _tailscaleService.LastKnownStatus?.IsConnected ?? false,
                DirectServerRunning: false,
                RenderPollingPausedByDirect: false,
                DirectDnsUrl: null,
                DirectHttpUrlForLocal: null,
                TailscaleDnsName: _tailscaleService.LastKnownStatus?.DeviceDnsName,
                Summary: "Nessun canale remoto attivo (0 RAM).",
                UpdatedUtc: nowUtc));
        }
        finally
        {
            _reconcileGate.Release();
        }
    }

    private void OnKillSwitchStateChanged(object? sender, bool isEngaged)
    {
        if (!_disposed && isEngaged)
        {
            _ = ReconcileAsync();
        }
    }

    private RemoteRouteStatusSnapshot PublishIfChanged(RemoteRouteStatusSnapshot next)
    {
        ActiveRemoteRoute previousRoute;
        lock (_stateGate)
        {
            previousRoute = _status.ActiveRoute;
            _status = next;
        }

        if (previousRoute != next.ActiveRoute)
        {
            _auditStore?.RecordAgentLinkAudit(
                operation: "remote_route_switch",
                triggerSource: "route_coordinator",
                isSuccess: true,
                httpStatusCode: null,
                messageId: null,
                outcome: next.RouteCode,
                itemsCount: 0,
                summary: $"From={previousRoute};To={next.ActiveRoute};DirectRunning={next.DirectServerRunning}");
        }

        StatusChanged?.Invoke(this, next);
        return next;
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _killSwitch.StateChanged -= OnKillSwitchStateChanged;
        await _directServer.DisposeAsync().ConfigureAwait(false);
        _reconcileGate.Dispose();
    }
}
