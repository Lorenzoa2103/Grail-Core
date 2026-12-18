using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Grail.Core.AgentLink;
using Grail.Core.Policy;
using Grail.Core.Remote;
using Grail.Core.Storage;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Grail.Core.Integrations;

public sealed record DirectCommandRequestDto(
    [property: JsonPropertyName("device_id")] string? DeviceId,
    [property: JsonPropertyName("tool_name")] string? ToolName,
    [property: JsonPropertyName("arguments")] JsonElement? Arguments,
    [property: JsonPropertyName("ttl_seconds")] int? TtlSeconds,
    [property: JsonPropertyName("whatsapp_confirmed")] bool? WhatsAppConfirmed,
    [property: JsonPropertyName("dashboard_confirmed")] bool? DashboardConfirmed,
    [property: JsonPropertyName("whatsapp_confirmation_ref")] string? WhatsAppConfirmationRef,
    [property: JsonPropertyName("reason")] string? Reason);

public sealed record DirectChatRequestDto(
    [property: JsonPropertyName("device_id")] string? DeviceId,
    [property: JsonPropertyName("message")] string? Message,
    [property: JsonPropertyName("wait_seconds")] int? WaitSeconds);

public sealed record DirectScreenLeaseRequestDto(
    [property: JsonPropertyName("device_id")] string? DeviceId,
    [property: JsonPropertyName("active")] bool Active,
    [property: JsonPropertyName("lease_seconds")] int? LeaseSeconds);

public sealed record DirectKillSwitchRequestDto(
    [property: JsonPropertyName("device_id")] string? DeviceId,
    [property: JsonPropertyName("reason")] string? Reason);

/// <summary>
/// Optional lightweight HTTP/1.1 service powered by ASP.NET Core Kestrel
/// (https://github.com/dotnet/aspnetcore, MIT, 36k+ stars) using WebApplication.CreateSlimBuilder.
/// - Binds EXCLUSIVELY to the PC's private Tailscale CGNAT IPv4 (100.64.0.0/10) — never 0.0.0.0, LAN, or public IP.
/// - Optional 127.0.0.1 binding only when explicitly enabled for `tailscale serve` HTTPS proxying.
/// - Per-request fail-closed source IP guard (100.64.0.0/10, or loopback when explicitly allowed).
/// - Fail-closed X-Api-Key header-only authentication with constant-time SHA-256 comparison; rejects keys in URL query strings.
/// - Executes every command through the exact same RemoteCommandExecutor, PolicyEngine, confirmation tiers, and audit log as Render.
/// - Zero RAM/CPU when stopped: the Kestrel WebApplication is created only on StartAsync and disposed completely on StopAsync.
/// </summary>
public sealed class TailscaleDirectServer : IAsyncDisposable
{
    public const string ApiKeyHeaderName = "X-Api-Key";
    private const int MaxRecentCommands = 30;
    private static readonly TimeSpan FrameTtl = TimeSpan.FromSeconds(60);
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly string[] ForbiddenQueryKeys =
        ["api_key", "apikey", "x-api-key", "key", "token", "secret", "passphrase", "password"];

    private readonly RemoteCommandExecutor _commandExecutor;
    private readonly Func<(string DeviceId, string? ApiKey)> _credentialsProvider;
    private readonly Func<Pc2TelemetryPayload> _telemetryProvider;
    private readonly Func<IReadOnlyCollection<string>> _allowedOriginsProvider;
    private readonly Action<bool> _screenLeaseChanged;
    private readonly KillSwitch _killSwitch;
    private readonly SqliteChatStore? _auditStore;
    private readonly TimeProvider _timeProvider;
    private readonly SemaphoreSlim _lifecycleGate = new(1, 1);
    private readonly Lock _stateGate = new();
    private readonly ConcurrentQueue<object> _recentCommands = new();

    private WebApplication? _app;
    private TailscaleDirectServerStatus _status = TailscaleDirectServerStatus.Stopped;
    private DateTimeOffset? _screenLeaseUntilUtc;
    private Pc2ScreenFrameUploadPayload? _latestFrame;
    private DateTimeOffset? _frameStoredUtc;
    private DateTimeOffset? _lastCommandUtc;
    private DateTimeOffset? _lastDashboardRequestUtc;
    private bool _disposed;

    public event EventHandler<TailscaleDirectServerStatus>? StatusChanged;

    public TailscaleDirectServer(
        RemoteCommandExecutor commandExecutor,
        Func<(string DeviceId, string? ApiKey)> credentialsProvider,
        Func<Pc2TelemetryPayload> telemetryProvider,
        Func<IReadOnlyCollection<string>> allowedOriginsProvider,
        Action<bool> screenLeaseChanged,
        KillSwitch killSwitch,
        SqliteChatStore? auditStore = null,
        TimeProvider? timeProvider = null)
    {
        _commandExecutor = commandExecutor ?? throw new ArgumentNullException(nameof(commandExecutor));
        _credentialsProvider = credentialsProvider ?? throw new ArgumentNullException(nameof(credentialsProvider));
        _telemetryProvider = telemetryProvider ?? throw new ArgumentNullException(nameof(telemetryProvider));
        _allowedOriginsProvider = allowedOriginsProvider ?? throw new ArgumentNullException(nameof(allowedOriginsProvider));
        _screenLeaseChanged = screenLeaseChanged ?? throw new ArgumentNullException(nameof(screenLeaseChanged));
        _killSwitch = killSwitch ?? throw new ArgumentNullException(nameof(killSwitch));
        _auditStore = auditStore;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public TailscaleDirectServerStatus Status
    {
        get
        {
            lock (_stateGate)
            {
                return _status;
            }
        }
    }

    public bool IsRunning => Status.IsRunning;

    public DateTimeOffset? LastDashboardRequestUtc
    {
        get { lock (_stateGate) { return _lastDashboardRequestUtc; } }
    }

    public bool IsScreenLeaseActive()
    {
        lock (_stateGate)
        {
            if (_killSwitch.IsEngaged)
            {
                return false;
            }

            return _screenLeaseUntilUtc.HasValue && _screenLeaseUntilUtc.Value > _timeProvider.GetUtcNow();
        }
    }

    public void StoreDirectScreenFrame(Pc2ScreenFrameUploadPayload frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        DateTimeOffset nowUtc = _timeProvider.GetUtcNow();
        lock (_stateGate)
        {
            _latestFrame = frame.PrivacyPaused
                ? frame with
                {
                    ActiveWindowTitle = null,
                    NonceBase64 = null,
                    CiphertextBase64 = null,
                    TagBase64 = null,
                    Width = 0,
                    Height = 0
                }
                : frame;
            _frameStoredUtc = nowUtc;
        }
    }

    public void ClearDirectScreenFrame()
    {
        lock (_stateGate)
        {
            _latestFrame = null;
            _frameStoredUtc = null;
            _screenLeaseUntilUtc = null;
        }

        _screenLeaseChanged(false);
    }

    public Task<TailscaleDirectServerStatus> StartAsync(
        string tailscaleIpv4,
        int port,
        string? dnsName,
        bool allowLoopbackForServe = false,
        CancellationToken cancellationToken = default) =>
        StartCoreAsync(tailscaleIpv4, port, dnsName, allowLoopbackForServe, allowLoopbackBindForTests: false, cancellationToken);

    internal Task<TailscaleDirectServerStatus> StartForTestsAsync(
        string bindIpv4,
        int port,
        string? dnsName = "test-pc.tail.ts.net",
        CancellationToken cancellationToken = default) =>
        StartCoreAsync(bindIpv4, port, dnsName, allowLoopbackForServe: true, allowLoopbackBindForTests: true, cancellationToken);

    private async Task<TailscaleDirectServerStatus> StartCoreAsync(
        string bindIpv4,
        int port,
        string? dnsName,
        bool allowLoopbackForServe,
        bool allowLoopbackBindForTests,
        CancellationToken cancellationToken)
    {
        await _lifecycleGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            if (!IPAddress.TryParse(bindIpv4?.Trim(), out IPAddress? parsedIp))
            {
                return PublishStatus(TailscaleDirectServerStatus.Stopped with
                {
                    Message = "Indirizzo IP Tailscale non valido: avvio rifiutato (fail-closed).",
                    UpdatedUtc = _timeProvider.GetUtcNow()
                });
            }

            bool isAllowedBindIp = TailscaleService.IsTailscaleCgnatIpv4(parsedIp) ||
                                   (allowLoopbackBindForTests && IPAddress.IsLoopback(parsedIp));
            if (!isAllowedBindIp)
            {
                return PublishStatus(TailscaleDirectServerStatus.Stopped with
                {
                    Message = "Sicurezza fail-closed: il servizio diretto può ascoltare solo su rete privata Tailscale (100.64.0.0/10).",
                    UpdatedUtc = _timeProvider.GetUtcNow()
                });
            }

            if (port != 0 && (port < TailscaleDirectSettings.MinPort || port > TailscaleDirectSettings.MaxPort))
            {
                port = TailscaleDirectSettings.DefaultPort;
            }

            if (_app is not null)
            {
                TailscaleDirectServerStatus current = Status;
                if (current.IsRunning &&
                    string.Equals(current.BoundIpv4, parsedIp.ToString(), StringComparison.Ordinal) &&
                    (port == 0 || current.Port == port))
                {
                    return current;
                }

                await StopLockedAsync().ConfigureAwait(false);
            }

            WebApplicationBuilder builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
            {
                EnvironmentName = "Production"
            });

            builder.Logging.ClearProviders();
            builder.WebHost.ConfigureKestrel(options =>
            {
                options.AddServerHeader = false;
                options.Limits.MaxRequestBodySize = 2 * 1024 * 1024;
                options.Listen(parsedIp, port);
                if (allowLoopbackForServe && !IPAddress.IsLoopback(parsedIp) && port > 0)
                {
                    options.Listen(IPAddress.Loopback, port);
                }
            });

            WebApplication app = builder.Build();
            bool permitLoopbackClient = allowLoopbackForServe || allowLoopbackBindForTests;

            // 1. Fail-closed CORS + Private Network Access preflight + Source IP guard.
            app.Use(async (context, next) =>
            {
                ApplyCorsHeaders(context);

                if (!TailscaleService.IsTailscaleOrLoopback(context.Connection.RemoteIpAddress, permitLoopbackClient))
                {
                    context.Response.StatusCode = StatusCodes.Status403Forbidden;
                    await context.Response.WriteAsJsonAsync(
                        new { error = "forbidden_network", message = "Accesso consentito solo dalla rete privata Tailscale." },
                        JsonOptions).ConfigureAwait(false);
                    return;
                }

                if (HttpMethods.IsOptions(context.Request.Method))
                {
                    context.Response.StatusCode = StatusCodes.Status204NoContent;
                    return;
                }

                // Reject any accidental API key/secret in query string.
                foreach (string forbidden in ForbiddenQueryKeys)
                {
                    if (context.Request.Query.ContainsKey(forbidden))
                    {
                        context.Response.StatusCode = StatusCodes.Status400BadRequest;
                        await context.Response.WriteAsJsonAsync(
                            new { error = "query_key_forbidden", message = "La chiave API non deve mai essere passata nell'URL. Usa l'header X-Api-Key." },
                            JsonOptions).ConfigureAwait(false);
                        return;
                    }
                }

                // /health is minimal and unauthenticated (still Tailscale-IP-only).
                if (HttpMethods.IsGet(context.Request.Method) &&
                    string.Equals(context.Request.Path.Value, "/health", StringComparison.OrdinalIgnoreCase))
                {
                    await next().ConfigureAwait(false);
                    return;
                }

                // Fail-closed X-Api-Key header check (constant-time SHA-256).
                (_, string? configuredKey) = _credentialsProvider();
                if (string.IsNullOrWhiteSpace(configuredKey))
                {
                    context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                    await context.Response.WriteAsJsonAsync(
                        new { error = "auth_not_configured", message = "Chiave API Grail non configurata su questo PC." },
                        JsonOptions).ConfigureAwait(false);
                    return;
                }

                if (!context.Request.Headers.TryGetValue(ApiKeyHeaderName, out var values) ||
                    values.Count == 0 ||
                    string.IsNullOrWhiteSpace(values[0]))
                {
                    context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                    await context.Response.WriteAsJsonAsync(
                        new { error = "missing_api_key", message = "Header X-Api-Key obbligatorio." },
                        JsonOptions).ConfigureAwait(false);
                    return;
                }

                string presented = values[0]!.Trim();
                byte[] expectedHash = SHA256.HashData(Encoding.UTF8.GetBytes(configuredKey.Trim()));
                byte[] presentedHash = SHA256.HashData(Encoding.UTF8.GetBytes(presented));
                if (!CryptographicOperations.FixedTimeEquals(expectedHash, presentedHash))
                {
                    context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                    await context.Response.WriteAsJsonAsync(
                        new { error = "invalid_api_key", message = "Chiave API non valida." },
                        JsonOptions).ConfigureAwait(false);
                    return;
                }

                if (context.Connection.RemoteIpAddress is { } remoteIp && !IPAddress.IsLoopback(remoteIp))
                {
                    lock (_stateGate) { _lastDashboardRequestUtc = _timeProvider.GetUtcNow(); }
                }

                await next().ConfigureAwait(false);
            });

            MapEndpoints(app);

            try
            {
                await app.StartAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                await app.DisposeAsync().ConfigureAwait(false);
                return PublishStatus(TailscaleDirectServerStatus.Stopped with
                {
                    Port = port,
                    Message = $"Impossibile avviare il servizio diretto Tailscale sulla porta {port}: {ex.Message}",
                    UpdatedUtc = _timeProvider.GetUtcNow()
                });
            }

            _app = app;

            int actualPort = port;
            string? firstAddr = app.Urls.FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(firstAddr) && Uri.TryCreate(firstAddr, UriKind.Absolute, out Uri? boundUri))
            {
                actualPort = boundUri.Port;
            }

            string cleanDns = string.IsNullOrWhiteSpace(dnsName) ? string.Empty : dnsName.Trim().TrimEnd('.');
            // Indirizzo per dashboard/browser: HTTPS MagicDNS via tailscale serve
            // (il coordinatore corregge la porta se la 443 è occupata da altro).
            string? directDnsUrl = cleanDns.Length > 0 ? $"https://{cleanDns}" : null;
            string directLocalUrl = $"http://{parsedIp}:{actualPort}";

            RecordAudit("tailscale_direct_server", "route_coordinator", true, "started", $"Port={actualPort};LoopbackServe={allowLoopbackForServe}");

            return PublishStatus(new TailscaleDirectServerStatus(
                IsRunning: true,
                Port: actualPort,
                BoundIpv4: parsedIp.ToString(),
                DnsName: cleanDns.Length > 0 ? cleanDns : null,
                DirectHttpUrlForLocal: directLocalUrl,
                DirectDnsUrl: directDnsUrl,
                Message: $"Servizio diretto attivo solo su rete privata Tailscale (porta {actualPort}).",
                UpdatedUtc: _timeProvider.GetUtcNow()));
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    public async Task<TailscaleDirectServerStatus> StopAsync(CancellationToken cancellationToken = default)
    {
        await _lifecycleGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await StopLockedAsync().ConfigureAwait(false);
            return PublishStatus(TailscaleDirectServerStatus.Stopped with
            {
                UpdatedUtc = _timeProvider.GetUtcNow()
            });
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    private async Task StopLockedAsync()
    {
        ClearDirectScreenFrame();
        WebApplication? app = _app;
        _app = null;
        if (app is null)
        {
            return;
        }

        try
        {
            using var stopCts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await app.StopAsync(stopCts.Token).ConfigureAwait(false);
        }
        catch
        {
            // Best-effort graceful stop.
        }
        finally
        {
            try
            {
                await app.DisposeAsync().ConfigureAwait(false);
            }
            catch
            {
                // Ignore dispose errors.
            }

            RecordAudit("tailscale_direct_server", "route_coordinator", true, "stopped", "Stopped");
        }
    }

    private void MapEndpoints(WebApplication app)
    {
        app.MapGet("/health", () => Results.Json(new
        {
            status = "ok",
            service = "grail-tailscale-direct",
            transport = "tailscale_direct",
            version = "1.0",
            timestamp_utc = _timeProvider.GetUtcNow()
        }, JsonOptions));

        app.MapGet("/api/pc2/overview", () =>
        {
            DateTimeOffset nowUtc = _timeProvider.GetUtcNow();
            Pc2TelemetryPayload telemetry = _telemetryProvider();
            string deviceId = telemetry.DeviceId;
            object[] recent = _recentCommands.ToArray().Reverse().Take(20).ToArray();

            DateTimeOffset? lastCmd;
            lock (_stateGate)
            {
                lastCmd = _lastCommandUtc;
            }

            return Results.Json(new
            {
                device_id = deviceId,
                server_utc = nowUtc,
                device_status = new
                {
                    device_id = deviceId,
                    state = "online",
                    last_contact_utc = nowUtc,
                    last_power_event_utc = (DateTimeOffset?)null,
                    last_power_event_title = (string?)null,
                    last_power_event_source = (string?)null,
                    last_wake_request = (object?)null
                },
                remote_status = new
                {
                    device_id = deviceId,
                    connected = true,
                    active_pollers = 1,
                    last_poll_utc = nowUtc,
                    last_command_utc = lastCmd,
                    pending_commands = 0,
                    recent_commands = recent
                },
                telemetry,
                latest_report = (object?)null
            }, JsonOptions);
        });

        app.MapPost("/agentlink/commands", async (HttpContext ctx, CancellationToken ct) =>
            await HandleExecuteCommandAsync(ctx, isDashboard: false, ct).ConfigureAwait(false));

        app.MapGet("/agentlink/commands", () =>
            Results.Json(_recentCommands.ToArray().Reverse().Take(30).ToArray(), JsonOptions));

        app.MapPost("/api/pc2/commands", async (HttpContext ctx, CancellationToken ct) =>
            await HandleExecuteCommandAsync(ctx, isDashboard: true, ct).ConfigureAwait(false));

        app.MapPost("/api/pc2/chat", async (HttpContext ctx, CancellationToken ct) =>
        {
            DirectChatRequestDto? body = await ctx.Request.ReadFromJsonAsync<DirectChatRequestDto>(JsonOptions, ct).ConfigureAwait(false);
            if (body is null || string.IsNullOrWhiteSpace(body.Message))
            {
                return Results.BadRequest(new { error = "invalid_request", message = "Messaggio obbligatorio." });
            }

            string argsJson = JsonSerializer.Serialize(new { message = body.Message.Trim() });
            return await ExecuteSignedDirectCommandAsync(
                RemoteCommandExecutor.Pc2ChatCommandName,
                argsJson,
                confirmed: true,
                confirmationRef: "tailscale_direct_chat",
                ttlSeconds: 120,
                ct).ConfigureAwait(false);
        });

        app.MapPost("/api/pc2/killswitch", async (HttpContext ctx, CancellationToken ct) =>
        {
            DirectKillSwitchRequestDto? body = null;
            try
            {
                body = await ctx.Request.ReadFromJsonAsync<DirectKillSwitchRequestDto>(JsonOptions, ct).ConfigureAwait(false);
            }
            catch
            {
                // Empty body allowed.
            }

            string argsJson = JsonSerializer.Serialize(new { reason = body?.Reason ?? "Stop emergenza da rete privata Tailscale" });
            _ = await ExecuteSignedDirectCommandAsync(
                RemoteCommandExecutor.Pc2KillSwitchCommandName,
                argsJson,
                confirmed: true,
                confirmationRef: "tailscale_direct_killswitch",
                ttlSeconds: 30,
                ct).ConfigureAwait(false);

            ClearDirectScreenFrame();
            (string deviceId, _) = _credentialsProvider();
            bool engaged = _killSwitch.IsEngaged;
            return Results.Json(new
            {
                device_id = deviceId,
                kill_switch_requested = engaged,
                command = (object?)null,
                message = engaged
                    ? "Stop emergenza eseguito direttamente via Tailscale."
                    : "Stop emergenza non eseguito: comando negato o fallito sul PC."
            }, JsonOptions, statusCode: engaged ? StatusCodes.Status200OK : StatusCodes.Status409Conflict);
        });

        app.MapPost("/api/pc2/screen/lease", async (HttpContext ctx, CancellationToken ct) =>
        {
            DirectScreenLeaseRequestDto? body = await ctx.Request.ReadFromJsonAsync<DirectScreenLeaseRequestDto>(JsonOptions, ct).ConfigureAwait(false);
            (string deviceId, _) = _credentialsProvider();
            DateTimeOffset nowUtc = _timeProvider.GetUtcNow();
            bool active = body?.Active == true && !_killSwitch.IsEngaged;

            lock (_stateGate)
            {
                if (!active)
                {
                    _screenLeaseUntilUtc = null;
                    _latestFrame = null;
                    _frameStoredUtc = null;
                }
                else
                {
                    int seconds = Math.Clamp(body?.LeaseSeconds ?? 30, 10, 60);
                    _screenLeaseUntilUtc = nowUtc.AddSeconds(seconds);
                }
            }

            _screenLeaseChanged(active);
            return Results.Json(BuildScreenStatusDto(deviceId, nowUtc), JsonOptions);
        });

        app.MapGet("/api/pc2/screen/frame", () =>
        {
            (string deviceId, _) = _credentialsProvider();
            DateTimeOffset nowUtc = _timeProvider.GetUtcNow();
            lock (_stateGate)
            {
                if (_killSwitch.IsEngaged)
                {
                    _latestFrame = null;
                    _frameStoredUtc = null;
                    _screenLeaseUntilUtc = null;
                    return Results.Json(new
                    {
                        device_id = deviceId,
                        lease_active = false,
                        frame_available = false,
                        privacy_paused = false,
                        privacy_reason = (string?)null,
                        kill_switch_engaged = true,
                        frame = (object?)null
                    }, JsonOptions);
                }

                if (_latestFrame is not null &&
                    _frameStoredUtc.HasValue &&
                    nowUtc - _frameStoredUtc.Value > FrameTtl)
                {
                    _latestFrame = null;
                    _frameStoredUtc = null;
                }

                bool leaseActive = _screenLeaseUntilUtc.HasValue && _screenLeaseUntilUtc.Value > nowUtc;
                bool privacyPaused = _latestFrame?.PrivacyPaused == true;
                bool available = _latestFrame is not null && !privacyPaused && !string.IsNullOrEmpty(_latestFrame.CiphertextBase64);

                return Results.Json(new
                {
                    device_id = deviceId,
                    lease_active = leaseActive,
                    frame_available = available,
                    privacy_paused = privacyPaused,
                    privacy_reason = _latestFrame?.PrivacyReason,
                    kill_switch_engaged = false,
                    frame = _latestFrame
                }, JsonOptions);
            }
        });
    }

    private async Task<IResult> HandleExecuteCommandAsync(HttpContext ctx, bool isDashboard, CancellationToken ct)
    {
        DirectCommandRequestDto? body;
        try
        {
            body = await ctx.Request.ReadFromJsonAsync<DirectCommandRequestDto>(JsonOptions, ct).ConfigureAwait(false);
        }
        catch (JsonException)
        {
            return Results.BadRequest(new { error = "invalid_json", message = "Corpo JSON non valido." });
        }

        if (body is null || string.IsNullOrWhiteSpace(body.ToolName))
        {
            return Results.BadRequest(new { error = "invalid_request", message = "tool_name obbligatorio." });
        }

        string argsJson = body.Arguments.HasValue && body.Arguments.Value.ValueKind == JsonValueKind.Object
            ? body.Arguments.Value.GetRawText()
            : "{}";
        bool confirmed = isDashboard
            ? (body.DashboardConfirmed == true || body.WhatsAppConfirmed == true)
            : body.WhatsAppConfirmed == true;
        string? confirmRef = string.IsNullOrWhiteSpace(body.WhatsAppConfirmationRef)
            ? (confirmed ? (isDashboard ? "dashboard_direct" : "whatsapp_direct") : null)
            : body.WhatsAppConfirmationRef.Trim();

        return await ExecuteSignedDirectCommandAsync(
            body.ToolName.Trim(),
            argsJson,
            confirmed,
            confirmRef,
            body.TtlSeconds ?? 60,
            ct).ConfigureAwait(false);
    }

    private async Task<IResult> ExecuteSignedDirectCommandAsync(
        string toolName,
        string argsJson,
        bool confirmed,
        string? confirmationRef,
        int ttlSeconds,
        CancellationToken ct)
    {
        (string deviceId, string? apiKey) = _credentialsProvider();
        if (string.IsNullOrWhiteSpace(deviceId) || string.IsNullOrWhiteSpace(apiKey))
        {
            return Results.Json(
                new { error = "auth_not_configured", message = "Credenziali AgentLink non configurate." },
                JsonOptions,
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }

        DateTimeOffset nowUtc = _timeProvider.GetUtcNow();
        DateTimeOffset expiresUtc = nowUtc.AddSeconds(Math.Clamp(ttlSeconds, 10, 300));
        string cmdId = "ts_" + Guid.NewGuid().ToString("N")[..16];
        string nonce = Guid.NewGuid().ToString("N");
        string argsSha = RemoteCommandSigner.ComputeArgumentsSha256(argsJson);

        string? explicitSigning = Environment.GetEnvironmentVariable(RemoteCommandSigner.SigningKeyEnvVar);
        byte[] signingKey = RemoteCommandSigner.DeriveSigningKey(apiKey, explicitSigning);
        string signature = RemoteCommandSigner.ComputeSignature(
            signingKey,
            cmdId,
            deviceId,
            toolName,
            argsSha,
            nonce,
            nowUtc,
            expiresUtc,
            confirmed);

        var envelope = new RemoteCommandEnvelope(
            Id: cmdId,
            DeviceId: deviceId,
            ToolName: toolName,
            ArgumentsJson: argsJson,
            ArgumentsSha256: argsSha,
            Nonce: nonce,
            Signature: signature,
            WhatsAppConfirmed: confirmed,
            WhatsAppConfirmationRef: confirmationRef,
            IssuedUtc: nowUtc,
            ExpiresUtc: expiresUtc);

        (RemoteCommandResultPayload result, _) = await _commandExecutor
            .ExecuteAsync(envelope, deviceId, signingKey, ct)
            .ConfigureAwait(false);

        DateTimeOffset completedUtc = _timeProvider.GetUtcNow();
        lock (_stateGate)
        {
            _lastCommandUtc = completedUtc;
        }

        var record = new
        {
            id = cmdId,
            device_id = deviceId,
            tool_name = toolName,
            status = result.Status,
            whatsapp_confirmed = confirmed,
            confirmation_tier = result.ConfirmationTier,
            policy_decision = result.PolicyDecision,
            whatsapp_summary = result.WhatsAppSummary,
            dashboard_detail = result.DashboardDetail,
            error_code = result.ErrorCode,
            duration_ms = result.DurationMs,
            created_utc = nowUtc,
            expires_utc = expiresUtc,
            dispatched_utc = nowUtc,
            completed_utc = completedUtc,
            transport = "tailscale_direct"
        };

        _recentCommands.Enqueue(record);
        while (_recentCommands.Count > MaxRecentCommands)
        {
            _recentCommands.TryDequeue(out _);
        }

        RecordAudit("tailscale_direct_command", "tailscale_direct", string.Equals(result.Status, "completed", StringComparison.OrdinalIgnoreCase), result.Status, $"Tool={toolName}");

        int statusCode = result.Status switch
        {
            "completed" => StatusCodes.Status200OK,
            "awaiting_whatsapp_confirmation" => StatusCodes.Status202Accepted,
            "denied" => StatusCodes.Status403Forbidden,
            _ => StatusCodes.Status200OK
        };

        return Results.Json(record, JsonOptions, statusCode: statusCode);
    }

    private object BuildScreenStatusDto(string deviceId, DateTimeOffset nowUtc)
    {
        lock (_stateGate)
        {
            bool leaseActive = _screenLeaseUntilUtc.HasValue && _screenLeaseUntilUtc.Value > nowUtc && !_killSwitch.IsEngaged;
            bool privacyPaused = _latestFrame?.PrivacyPaused == true;
            bool available = _latestFrame is not null && !privacyPaused && !string.IsNullOrEmpty(_latestFrame.CiphertextBase64);
            return new
            {
                device_id = deviceId,
                lease_active = leaseActive,
                frame_available = available,
                privacy_paused = privacyPaused,
                privacy_reason = _latestFrame?.PrivacyReason,
                last_frame_seq = _latestFrame?.FrameSeq,
                last_frame_utc = _latestFrame?.CapturedUtc
            };
        }
    }

    private void ApplyCorsHeaders(HttpContext context)
    {
        string? origin = context.Request.Headers.Origin.FirstOrDefault()?.Trim();
        if (string.IsNullOrWhiteSpace(origin))
        {
            return;
        }

        bool allowed = false;
        if (Uri.TryCreate(origin, UriKind.Absolute, out Uri? originUri))
        {
            string normalizedOrigin = $"{originUri.Scheme}://{originUri.Authority}";
            if (originUri.IsLoopback && (originUri.Scheme == "http" || originUri.Scheme == "https"))
            {
                allowed = true;
            }
            else if (originUri.Scheme == "https" && originUri.Host.EndsWith(".ts.net", StringComparison.OrdinalIgnoreCase))
            {
                allowed = true;
            }
            else if (originUri.Scheme == "https" &&
                     (originUri.Host.EndsWith(".workers.dev", StringComparison.OrdinalIgnoreCase) ||
                      originUri.Host.EndsWith(".pages.dev", StringComparison.OrdinalIgnoreCase)))
            {
                // Dashboard Cloudflare dell'utente: la sorgente resta comunque
                // solo tailnet/loopback e serve sempre X-Api-Key.
                allowed = true;
            }
            else
            {
                foreach (string configured in _allowedOriginsProvider())
                {
                    if (string.Equals(configured.Trim().TrimEnd('/'), normalizedOrigin, StringComparison.OrdinalIgnoreCase))
                    {
                        allowed = true;
                        break;
                    }
                }
            }

            if (allowed)
            {
                context.Response.Headers["Access-Control-Allow-Origin"] = normalizedOrigin;
                context.Response.Headers["Vary"] = "Origin";
                context.Response.Headers["Access-Control-Allow-Methods"] = "GET, POST, OPTIONS";
                context.Response.Headers["Access-Control-Allow-Headers"] = "Content-Type, X-Api-Key";
                context.Response.Headers["Access-Control-Expose-Headers"] = "Retry-After";
                if (string.Equals(context.Request.Headers["Access-Control-Request-Private-Network"].FirstOrDefault(), "true", StringComparison.OrdinalIgnoreCase))
                {
                    context.Response.Headers["Access-Control-Allow-Private-Network"] = "true";
                }
            }
        }
    }

    private TailscaleDirectServerStatus PublishStatus(TailscaleDirectServerStatus status)
    {
        lock (_stateGate)
        {
            _status = status;
        }

        StatusChanged?.Invoke(this, status);
        return status;
    }

    private void RecordAudit(string operation, string triggerSource, bool isSuccess, string outcome, string summary)
    {
        _auditStore?.RecordAgentLinkAudit(
            operation: operation,
            triggerSource: triggerSource,
            isSuccess: isSuccess,
            httpStatusCode: null,
            messageId: null,
            outcome: outcome,
            itemsCount: 0,
            summary: summary);
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        await StopAsync().ConfigureAwait(false);
        _lifecycleGate.Dispose();
    }
}
