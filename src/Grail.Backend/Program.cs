using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.RateLimiting;
using Grail.Backend.Models;
using Grail.Backend.Security;
using Grail.Backend.Storage;
using Grail.Core;
using Grail.Core.AgentLink;
using Microsoft.AspNetCore.Cors.Infrastructure;

const string CallerItemKey = "Grail.AuthenticatedCaller";
const string ApiRateLimitPolicy = "api-fixed-window";
const string DashboardCorsPolicy = "dashboard-cors";
const long MaxRequestBodyBytes = 2 * 1024 * 1024; // 2 MB

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddCors();
builder.Services.AddOptions<CorsOptions>()
    .Configure<IConfiguration, IHostEnvironment>((options, configuration, environment) =>
    {
        var corsOrigins = ParseCorsOrigins(
            configuration["GRAIL_BACKEND_CORS_ALLOWED_ORIGINS"],
            environment.IsDevelopment());

        options.AddPolicy(DashboardCorsPolicy, policy =>
        {
            if (corsOrigins.Length > 0)
            {
                policy.WithOrigins(corsOrigins)
                    .WithMethods("GET", "POST", "OPTIONS")
                    .WithHeaders(ApiKeyAuthenticator.ApiKeyHeaderName, "Content-Type")
                    .WithExposedHeaders("Retry-After");
            }
        });
    });

builder.WebHost.ConfigureKestrel(options =>
{
    options.Limits.MaxRequestBodySize = MaxRequestBodyBytes;
});

builder.Services.AddSingleton(sp =>
{
    var configuration = sp.GetRequiredService<IConfiguration>();
    var configuredDbPath = configuration["GRAIL_BACKEND_DB_PATH"];
    if (string.IsNullOrWhiteSpace(configuredDbPath))
    {
        configuredDbPath = BackendSqliteStore.GetDefaultDatabasePath();
    }

    return new BackendSqliteStore(configuredDbPath);
});
builder.Services.AddSingleton<ApiKeyAuthenticator>();
builder.Services.AddSingleton<RemoteCommandSignalHub>();
builder.Services.AddSingleton<Pc2RemoteHub>();

builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.OnRejected = async (context, cancellationToken) =>
    {
        var configuration = context.HttpContext.RequestServices.GetRequiredService<IConfiguration>();
        var windowSeconds = ParsePositiveInt(configuration["GRAIL_BACKEND_RATE_LIMIT_WINDOW_SECONDS"], fallback: 60, min: 1, max: 3600);
        context.HttpContext.Response.Headers.RetryAfter = windowSeconds.ToString(CultureInfo.InvariantCulture);

        var caller = context.HttpContext.Items[CallerItemKey] as AuthenticatedCaller;
        var store = context.HttpContext.RequestServices.GetRequiredService<BackendSqliteStore>();
        await store.RecordAuditAsync(
            context.HttpContext.Request.Method,
            context.HttpContext.Request.Path.Value ?? "/",
            caller?.KeyId ?? "anonymous",
            caller?.Role ?? "none",
            StatusCodes.Status429TooManyRequests,
            "rate_limited",
            "Rate limit exceeded.",
            cancellationToken);

        await context.HttpContext.Response.WriteAsJsonAsync(
            new ApiErrorResponse("rate_limited", "Too many requests. Retry later."),
            cancellationToken);
    };

    options.AddPolicy(ApiRateLimitPolicy, httpContext =>
    {
        var configuration = httpContext.RequestServices.GetRequiredService<IConfiguration>();
        var permits = ParsePositiveInt(configuration["GRAIL_BACKEND_RATE_LIMIT_PERMITS"], fallback: 60, min: 1, max: 10_000);
        var windowSeconds = ParsePositiveInt(configuration["GRAIL_BACKEND_RATE_LIMIT_WINDOW_SECONDS"], fallback: 60, min: 1, max: 3600);

        var caller = httpContext.Items[CallerItemKey] as AuthenticatedCaller;
        var partitionKey = caller is not null
            ? $"key:{caller.KeyId}"
            : $"ip:{httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown"}";

        return RateLimitPartition.GetFixedWindowLimiter(
            partitionKey,
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = permits,
                Window = TimeSpan.FromSeconds(windowSeconds),
                QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                QueueLimit = 0,
                AutoReplenishment = true
            });
    });
});

var app = builder.Build();

app.UseCors(DashboardCorsPolicy);

// Authentication middleware for all protected endpoints (/api/* and /agentlink/*).
app.Use(async (context, next) =>
{
    var path = context.Request.Path.Value ?? "/";
    if (string.Equals(path, "/health", StringComparison.OrdinalIgnoreCase))
    {
        await next();
        return;
    }

    var authenticator = context.RequestServices.GetRequiredService<ApiKeyAuthenticator>();
    var store = context.RequestServices.GetRequiredService<BackendSqliteStore>();
    var validation = await authenticator.ValidateAsync(context.Request, context.RequestAborted);

    if (!validation.IsValid || validation.Caller is null)
    {
        var (statusCode, errorCode, message, summary) = validation.Outcome switch
        {
            ApiKeyValidationOutcome.QueryKeyForbidden => (
                StatusCodes.Status400BadRequest,
                "api_key_in_query_forbidden",
                "API keys must be sent in the X-Api-Key header, never in the query string.",
                "Rejected API key in query string."),
            ApiKeyValidationOutcome.RevokedKey => (
                StatusCodes.Status401Unauthorized,
                "api_key_revoked",
                "API key has been revoked.",
                "Rejected revoked API key."),
            ApiKeyValidationOutcome.MissingHeader => (
                StatusCodes.Status401Unauthorized,
                "api_key_missing",
                "Missing X-Api-Key header.",
                "Rejected request without X-Api-Key header."),
            _ => (
                StatusCodes.Status401Unauthorized,
                "api_key_invalid",
                "Invalid API key.",
                "Rejected invalid API key.")
        };

        await store.RecordAuditAsync(
            context.Request.Method,
            path,
            validation.Caller?.KeyId ?? "anonymous",
            validation.Caller?.Role ?? "none",
            statusCode,
            errorCode,
            summary,
            context.RequestAborted);

        context.Response.StatusCode = statusCode;
        await context.Response.WriteAsJsonAsync(
            new ApiErrorResponse(errorCode, message),
            context.RequestAborted);
        return;
    }

    context.Items[CallerItemKey] = validation.Caller;
    await next();
});

app.UseRateLimiter();

// Public health check (for free-tier liveness/readiness probes; exposes zero secrets).
app.MapGet("/health", async (BackendSqliteStore store, CancellationToken cancellationToken) =>
{
    var dbOk = await store.CheckHealthAsync(cancellationToken);
    var response = new HealthResponseDto(
        dbOk ? "healthy" : "unhealthy",
        "Grail.Backend",
        AppInfo.Version,
        DateTimeOffset.UtcNow);

    return dbOk
        ? Results.Ok(response)
        : Results.Json(response, statusCode: StatusCodes.Status503ServiceUnavailable);
}).DisableRateLimiting();

// --- Encrypted Reports API (client role) ---

app.MapPost("/api/reports", async (HttpContext context, BackendSqliteStore store, CancellationToken cancellationToken) =>
{
    var caller = GetCaller(context);
    if (!IsRole(caller, ApiKeyRoles.Client))
    {
        return await ForbiddenAsync(context, store, caller, "Client role required for report upload.", cancellationToken);
    }

    JsonDocument rawDoc;
    try
    {
        rawDoc = await JsonDocument.ParseAsync(context.Request.Body, cancellationToken: cancellationToken);
    }
    catch (JsonException)
    {
        return await BadRequestAsync(context, store, caller, "invalid_json", "Request body must be valid JSON.", cancellationToken);
    }

    using (rawDoc)
    {
        var rawCheck = PayloadSecurityGuard.ValidateRawEncryptedReportJson(rawDoc.RootElement);
        if (!rawCheck.IsValid)
        {
            return await BadRequestAsync(
                context,
                store,
                caller,
                rawCheck.ErrorCode ?? "invalid_payload",
                rawCheck.ErrorMessage ?? "Invalid encrypted report payload.",
                cancellationToken);
        }

        EncryptedReportUploadRequest? payload;
        try
        {
            payload = rawDoc.RootElement.Deserialize<EncryptedReportUploadRequest>(new JsonSerializerOptions(JsonSerializerDefaults.Web));
        }
        catch (JsonException)
        {
            return await BadRequestAsync(context, store, caller, "invalid_json", "Unable to deserialize encrypted report payload.", cancellationToken);
        }

        var deviceId = PayloadSecurityGuard.NormalizeDeviceId(payload?.DeviceId);
        var deviceCheck = PayloadSecurityGuard.ValidateDeviceId(deviceId);
        if (!deviceCheck.IsValid)
        {
            return await BadRequestAsync(context, store, caller, deviceCheck.ErrorCode!, deviceCheck.ErrorMessage!, cancellationToken);
        }

        var envelopeCheck = PayloadSecurityGuard.ValidateEncryptedEnvelope(payload?.Envelope);
        if (!envelopeCheck.IsValid)
        {
            return await BadRequestAsync(context, store, caller, envelopeCheck.ErrorCode!, envelopeCheck.ErrorMessage!, cancellationToken);
        }

        var envelope = payload!.Envelope!;
        var canonicalJson = JsonSerializer.Serialize(envelope, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        var payloadBytes = Encoding.UTF8.GetByteCount(canonicalJson);

        var saved = await store.SaveEncryptedReportAsync(deviceId, envelope, canonicalJson, payloadBytes, cancellationToken);
        await store.TouchDeviceContactAsync(deviceId, saved.ReceivedUtc, cancellationToken);
        await store.RecordAuditAsync(
            context.Request.Method,
            context.Request.Path.Value ?? "/api/reports",
            caller.KeyId,
            caller.Role,
            StatusCodes.Status201Created,
            "report_stored",
            $"Encrypted report seq={saved.Sequence} device={saved.DeviceId} bytes={saved.PayloadBytes}.",
            cancellationToken);

        return Results.Created($"/api/reports/latest?deviceId={Uri.EscapeDataString(saved.DeviceId)}", saved);
    }
}).RequireRateLimiting(ApiRateLimitPolicy);

app.MapGet("/api/reports", async (HttpContext context, BackendSqliteStore store, string? deviceId, int? limit, CancellationToken cancellationToken) =>
{
    var caller = GetCaller(context);
    if (!IsRole(caller, ApiKeyRoles.Client))
    {
        return await ForbiddenAsync(context, store, caller, "Client role required to list reports.", cancellationToken);
    }

    var items = await store.ListEncryptedReportsAsync(deviceId, limit ?? 20, cancellationToken);
    await store.RecordAuditAsync(
        context.Request.Method,
        context.Request.Path.Value ?? "/api/reports",
        caller.KeyId,
        caller.Role,
        StatusCodes.Status200OK,
        "reports_listed",
        $"Listed {items.Count} encrypted report metadata entries.",
        cancellationToken);

    return Results.Ok(items);
}).RequireRateLimiting(ApiRateLimitPolicy);

app.MapGet("/api/reports/latest", async (HttpContext context, BackendSqliteStore store, string? deviceId, CancellationToken cancellationToken) =>
{
    var caller = GetCaller(context);
    if (!IsRole(caller, ApiKeyRoles.Client))
    {
        return await ForbiddenAsync(context, store, caller, "Client role required to read latest report.", cancellationToken);
    }

    var latest = await store.GetLatestEncryptedReportAsync(deviceId, cancellationToken);
    if (latest is null)
    {
        await store.RecordAuditAsync(
            context.Request.Method,
            context.Request.Path.Value ?? "/api/reports/latest",
            caller.KeyId,
            caller.Role,
            StatusCodes.Status404NotFound,
            "report_not_found",
            "No encrypted reports stored yet.",
            cancellationToken);
        return Results.NotFound(new ApiErrorResponse("not_found", "No encrypted reports found."));
    }

    await store.RecordAuditAsync(
        context.Request.Method,
        context.Request.Path.Value ?? "/api/reports/latest",
        caller.KeyId,
        caller.Role,
        StatusCodes.Status200OK,
        "report_fetched",
        $"Fetched latest encrypted report seq={latest.Envelope.Sequence}.",
        cancellationToken);

    return Results.Ok(latest);
}).RequireRateLimiting(ApiRateLimitPolicy);

app.MapGet("/api/reports/{id}", async (HttpContext context, BackendSqliteStore store, string id, CancellationToken cancellationToken) =>
{
    var caller = GetCaller(context);
    if (!IsRole(caller, ApiKeyRoles.Client))
    {
        return await ForbiddenAsync(context, store, caller, "Client role required to read encrypted report.", cancellationToken);
    }

    var record = await store.GetEncryptedReportByIdAsync(id, cancellationToken);
    if (record is null)
    {
        await store.RecordAuditAsync(
            context.Request.Method,
            context.Request.Path.Value ?? "/api/reports/{id}",
            caller.KeyId,
            caller.Role,
            StatusCodes.Status404NotFound,
            "report_not_found",
            "Encrypted report not found.",
            cancellationToken);
        return Results.NotFound(new ApiErrorResponse("not_found", "Encrypted report not found."));
    }

    await store.RecordAuditAsync(
        context.Request.Method,
        context.Request.Path.Value ?? "/api/reports/{id}",
        caller.KeyId,
        caller.Role,
        StatusCodes.Status200OK,
        "report_fetched",
        $"Fetched encrypted report seq={record.Envelope.Sequence}.",
        cancellationToken);

    return Results.Ok(record);
}).RequireRateLimiting(ApiRateLimitPolicy);

// --- Key Revocation & Audit Metadata API ---

app.MapPost("/api/auth/revoke", async (
    HttpContext context,
    BackendSqliteStore store,
    ApiKeyAuthenticator authenticator,
    RevokeApiKeyRequest? request,
    CancellationToken cancellationToken) =>
{
    var caller = GetCaller(context);
    var targetKeyId = string.IsNullOrWhiteSpace(request?.KeyId) ? caller.KeyId : request.KeyId.Trim();

    // Non-client keys may only revoke themselves.
    if (!IsRole(caller, ApiKeyRoles.Client) &&
        !string.Equals(targetKeyId, caller.KeyId, StringComparison.OrdinalIgnoreCase))
    {
        return await ForbiddenAsync(context, store, caller, "Only client role can revoke another key.", cancellationToken);
    }

    if (!authenticator.HasKeyId(targetKeyId))
    {
        return await BadRequestAsync(context, store, caller, "unknown_key_id", "Specified key_id does not exist.", cancellationToken);
    }

    var reason = string.IsNullOrWhiteSpace(request?.Reason) ? "manual_revocation" : request.Reason.Trim();
    if (reason.Length > 120)
    {
        reason = reason[..120];
    }

    var secretCheck = PayloadSecurityGuard.ValidateNoSecretsOrCleartextSnapshot(reason);
    if (!secretCheck.IsValid)
    {
        return await BadRequestAsync(context, store, caller, secretCheck.ErrorCode!, secretCheck.ErrorMessage!, cancellationToken);
    }

    await store.RevokeKeyAsync(targetKeyId, reason, cancellationToken);
    await store.RecordAuditAsync(
        context.Request.Method,
        context.Request.Path.Value ?? "/api/auth/revoke",
        caller.KeyId,
        caller.Role,
        StatusCodes.Status200OK,
        "api_key_revoked",
        $"Revoked key_id={targetKeyId}.",
        cancellationToken);

    return Results.Ok(new { revoked_key_id = targetKeyId, status = "revoked" });
}).RequireRateLimiting(ApiRateLimitPolicy);

app.MapGet("/api/audit", async (HttpContext context, BackendSqliteStore store, int? limit, CancellationToken cancellationToken) =>
{
    var caller = GetCaller(context);
    if (!IsRole(caller, ApiKeyRoles.Client))
    {
        return await ForbiddenAsync(context, store, caller, "Client role required to read audit metadata.", cancellationToken);
    }

    var entries = await store.GetRecentAuditEntriesAsync(limit ?? 50, cancellationToken);
    await store.RecordAuditAsync(
        context.Request.Method,
        context.Request.Path.Value ?? "/api/audit",
        caller.KeyId,
        caller.Role,
        StatusCodes.Status200OK,
        "audit_listed",
        $"Listed {entries.Count} audit metadata entries.",
        cancellationToken);

    return Results.Ok(entries);
}).RequireRateLimiting(ApiRateLimitPolicy);

// --- AgentLink API (Outbound reports/messages from PC -> Muse; Inbound replies/guidance from Muse -> PC) ---

app.MapPost("/agentlink/reports", async (
    HttpContext context,
    BackendSqliteStore store,
    AgentLinkReportRequest? request,
    CancellationToken cancellationToken) =>
{
    var caller = GetCaller(context);
    if (!IsRole(caller, ApiKeyRoles.Client))
    {
        return await ForbiddenAsync(context, store, caller, "Client role required for AgentLink outbound reports.", cancellationToken);
    }

    if (request is null || string.IsNullOrWhiteSpace(request.Title) || string.IsNullOrWhiteSpace(request.Summary))
    {
        return await BadRequestAsync(context, store, caller, "invalid_request", "title and summary are required.", cancellationToken);
    }

    var deviceId = PayloadSecurityGuard.NormalizeDeviceId(request.DeviceId);
    var deviceCheck = PayloadSecurityGuard.ValidateDeviceId(deviceId);
    if (!deviceCheck.IsValid)
    {
        return await BadRequestAsync(context, store, caller, deviceCheck.ErrorCode!, deviceCheck.ErrorMessage!, cancellationToken);
    }

    var title = request.Title.Trim();
    var summary = request.Summary.Trim();
    var kind = string.IsNullOrWhiteSpace(request.Kind) ? "status_summary" : request.Kind.Trim().ToLowerInvariant();
    var severity = string.IsNullOrWhiteSpace(request.Severity) ? "info" : request.Severity.Trim().ToLowerInvariant();

    if (title.Length > 200 || summary.Length > 2000 || kind.Length > 40)
    {
        return await BadRequestAsync(context, store, caller, "field_too_long", "title (<=200), summary (<=2000), or kind (<=40) exceeds limit.", cancellationToken);
    }

    if (severity is not ("info" or "warning" or "error"))
    {
        return await BadRequestAsync(context, store, caller, "invalid_severity", "severity must be info, warning, or error.", cancellationToken);
    }

    var chainPrefix = string.IsNullOrWhiteSpace(request.ChainHashPrefix) ? null : request.ChainHashPrefix.Trim();
    if (chainPrefix is not null && chainPrefix.Length > 16)
    {
        return await BadRequestAsync(context, store, caller, "invalid_chain_prefix", "chain_hash_prefix must be <= 16 characters.", cancellationToken);
    }

    var securityCheck = PayloadSecurityGuard.ValidateNoSecretsOrCleartextSnapshot(title, summary, kind, chainPrefix);
    if (!securityCheck.IsValid)
    {
        return await BadRequestAsync(context, store, caller, securityCheck.ErrorCode!, securityCheck.ErrorMessage!, cancellationToken);
    }

    var created = await store.CreateAgentLinkOutboxItemAsync(
        "report", deviceId, kind, severity, title, summary,
        request.ReportSequence, chainPrefix, null, cancellationToken);

    if (string.Equals(kind, "power_state", StringComparison.OrdinalIgnoreCase))
    {
        var classifiedState = ClassifyPowerState(title, summary);
        await store.RecordDevicePowerStateAsync(deviceId, classifiedState, title, "agentlink_power_state", created.CreatedUtc, cancellationToken);
    }
    else
    {
        await store.TouchDeviceContactAsync(deviceId, created.CreatedUtc, cancellationToken);
    }

    await store.RecordAuditAsync(
        context.Request.Method,
        context.Request.Path.Value ?? "/agentlink/reports",
        caller.KeyId,
        caller.Role,
        StatusCodes.Status201Created,
        "agentlink_report_created",
        $"Created AgentLink report id={created.Id} severity={created.Severity}.",
        cancellationToken);

    return Results.Created($"/agentlink/inbox", created);
}).RequireRateLimiting(ApiRateLimitPolicy);

app.MapPost("/agentlink/messages", async (
    HttpContext context,
    BackendSqliteStore store,
    AgentLinkMessageRequest? request,
    CancellationToken cancellationToken) =>
{
    var caller = GetCaller(context);
    if (!IsRole(caller, ApiKeyRoles.Client))
    {
        return await ForbiddenAsync(context, store, caller, "Client role required for AgentLink outbound messages.", cancellationToken);
    }

    if (request is null || string.IsNullOrWhiteSpace(request.Subject) || string.IsNullOrWhiteSpace(request.Body))
    {
        return await BadRequestAsync(context, store, caller, "invalid_request", "subject and body are required.", cancellationToken);
    }

    var deviceId = PayloadSecurityGuard.NormalizeDeviceId(request.DeviceId);
    var deviceCheck = PayloadSecurityGuard.ValidateDeviceId(deviceId);
    if (!deviceCheck.IsValid)
    {
        return await BadRequestAsync(context, store, caller, deviceCheck.ErrorCode!, deviceCheck.ErrorMessage!, cancellationToken);
    }

    var subject = request.Subject.Trim();
    var body = request.Body.Trim();
    var correlationId = string.IsNullOrWhiteSpace(request.CorrelationId) ? null : request.CorrelationId.Trim();

    if (subject.Length > 200 || body.Length > 2000 || (correlationId is not null && correlationId.Length > 64))
    {
        return await BadRequestAsync(context, store, caller, "field_too_long", "subject (<=200), body (<=2000), or correlation_id (<=64) exceeds limit.", cancellationToken);
    }

    var securityCheck = PayloadSecurityGuard.ValidateNoSecretsOrCleartextSnapshot(subject, body, correlationId);
    if (!securityCheck.IsValid)
    {
        return await BadRequestAsync(context, store, caller, securityCheck.ErrorCode!, securityCheck.ErrorMessage!, cancellationToken);
    }

    var created = await store.CreateAgentLinkOutboxItemAsync(
        "message", deviceId, "message", "info", subject, body,
        null, null, correlationId, cancellationToken);
    await store.TouchDeviceContactAsync(deviceId, created.CreatedUtc, cancellationToken);

    await store.RecordAuditAsync(
        context.Request.Method,
        context.Request.Path.Value ?? "/agentlink/messages",
        caller.KeyId,
        caller.Role,
        StatusCodes.Status201Created,
        "agentlink_message_created",
        $"Created AgentLink message id={created.Id}.",
        cancellationToken);

    return Results.Created($"/agentlink/inbox", created);
}).RequireRateLimiting(ApiRateLimitPolicy);

app.MapGet("/agentlink/inbox", async (
    HttpContext context,
    BackendSqliteStore store,
    bool? includeRead,
    int? limit,
    CancellationToken cancellationToken) =>
{
    var caller = GetCaller(context);
    if (!IsRole(caller, ApiKeyRoles.AgentLink))
    {
        return await ForbiddenAsync(context, store, caller, "AgentLink role required to read inbox.", cancellationToken);
    }

    var items = await store.GetAgentLinkInboxAsync(includeRead ?? false, limit ?? 50, cancellationToken);
    await store.RecordAuditAsync(
        context.Request.Method,
        context.Request.Path.Value ?? "/agentlink/inbox",
        caller.KeyId,
        caller.Role,
        StatusCodes.Status200OK,
        "agentlink_inbox_read",
        $"Read {items.Count} AgentLink inbox items.",
        cancellationToken);

    return Results.Ok(items);
}).RequireRateLimiting(ApiRateLimitPolicy);

app.MapPost("/agentlink/inbox/{id}/ack", async (
    HttpContext context,
    BackendSqliteStore store,
    string id,
    CancellationToken cancellationToken) =>
{
    var caller = GetCaller(context);
    if (!IsRole(caller, ApiKeyRoles.AgentLink))
    {
        return await ForbiddenAsync(context, store, caller, "AgentLink role required to acknowledge inbox items.", cancellationToken);
    }

    var updated = await store.MarkAgentLinkInboxItemReadAsync(id, cancellationToken);
    if (!updated)
    {
        await store.RecordAuditAsync(
            context.Request.Method,
            context.Request.Path.Value ?? "/agentlink/inbox/ack",
            caller.KeyId,
            caller.Role,
            StatusCodes.Status404NotFound,
            "agentlink_inbox_not_found",
            "Inbox item not found.",
            cancellationToken);
        return Results.NotFound(new ApiErrorResponse("not_found", "Inbox item not found."));
    }

    await store.RecordAuditAsync(
        context.Request.Method,
        context.Request.Path.Value ?? "/agentlink/inbox/ack",
        caller.KeyId,
        caller.Role,
        StatusCodes.Status200OK,
        "agentlink_inbox_acked",
        $"Marked inbox item id={id} as read.",
        cancellationToken);

    return Results.Ok(new { id, status = "read" });
}).RequireRateLimiting(ApiRateLimitPolicy);

app.MapPost("/agentlink/replies", async (
    HttpContext context,
    BackendSqliteStore store,
    RemoteCommandSignalHub signalHub,
    AgentLinkReplyRequest? request,
    CancellationToken cancellationToken) =>
{
    var caller = GetCaller(context);
    if (!IsRole(caller, ApiKeyRoles.AgentLink))
    {
        return await ForbiddenAsync(context, store, caller, "AgentLink role required to post replies/guidance.", cancellationToken);
    }

    if (request is null || string.IsNullOrWhiteSpace(request.Title) || string.IsNullOrWhiteSpace(request.Instruction))
    {
        return await BadRequestAsync(context, store, caller, "invalid_request", "title and instruction are required.", cancellationToken);
    }

    var targetDeviceId = PayloadSecurityGuard.NormalizeDeviceId(request.TargetDeviceId);
    var deviceCheck = PayloadSecurityGuard.ValidateDeviceId(targetDeviceId);
    if (!deviceCheck.IsValid)
    {
        return await BadRequestAsync(context, store, caller, deviceCheck.ErrorCode!, deviceCheck.ErrorMessage!, cancellationToken);
    }

    var title = request.Title.Trim();
    var instruction = request.Instruction.Trim();
    var kind = string.IsNullOrWhiteSpace(request.Kind) ? "guidance" : request.Kind.Trim().ToLowerInvariant();

    if (title.Length > 200 || instruction.Length > 4000)
    {
        return await BadRequestAsync(context, store, caller, "field_too_long", "title (<=200) or instruction (<=4000) exceeds limit.", cancellationToken);
    }

    if (kind is not ("guidance" or "reply" or "task_suggestion"))
    {
        return await BadRequestAsync(context, store, caller, "invalid_kind", "kind must be guidance, reply, or task_suggestion.", cancellationToken);
    }

    var securityCheck = PayloadSecurityGuard.ValidateNoSecretsOrCleartextSnapshot(title, instruction, request.InReplyToId);
    if (!securityCheck.IsValid)
    {
        return await BadRequestAsync(context, store, caller, securityCheck.ErrorCode!, securityCheck.ErrorMessage!, cancellationToken);
    }

    var now = DateTimeOffset.UtcNow;
    var expiresUtc = request.ExpiresUtc?.ToUniversalTime() ?? now.AddHours(24);
    if (expiresUtc <= now || expiresUtc > now.AddDays(7))
    {
        return await BadRequestAsync(context, store, caller, "invalid_expiry", "expires_utc must be in the future and within 7 days.", cancellationToken);
    }

    var created = await store.CreateAgentLinkReplyAsync(
        string.IsNullOrWhiteSpace(request.InReplyToId) ? null : request.InReplyToId.Trim(),
        targetDeviceId,
        kind,
        title,
        instruction,
        request.RequiresLocalConfirmation ?? true,
        expiresUtc,
        cancellationToken);

    signalHub.NotifyDevice(targetDeviceId);

    await store.RecordAuditAsync(
        context.Request.Method,
        context.Request.Path.Value ?? "/agentlink/replies",
        caller.KeyId,
        caller.Role,
        StatusCodes.Status201Created,
        "agentlink_reply_created",
        $"Created AgentLink reply id={created.Id} kind={created.Kind}.",
        cancellationToken);

    return Results.Created($"/agentlink/replies", created);
}).RequireRateLimiting(ApiRateLimitPolicy);

app.MapGet("/agentlink/replies", async (
    HttpContext context,
    BackendSqliteStore store,
    string? deviceId,
    bool? includeAcknowledged,
    bool? includeExpired,
    int? limit,
    CancellationToken cancellationToken) =>
{
    var caller = GetCaller(context);
    if (!IsRole(caller, ApiKeyRoles.Client))
    {
        return await ForbiddenAsync(context, store, caller, "Client role required to poll AgentLink replies.", cancellationToken);
    }

    var items = await store.GetAgentLinkRepliesAsync(
        deviceId,
        includeAcknowledged ?? false,
        includeExpired ?? false,
        limit ?? 50,
        cancellationToken);

    if (!string.IsNullOrWhiteSpace(deviceId) && PayloadSecurityGuard.ValidateDeviceId(deviceId.Trim()).IsValid)
    {
        await store.TouchDeviceContactAsync(deviceId.Trim(), DateTimeOffset.UtcNow, cancellationToken);
    }

    await store.RecordAuditAsync(
        context.Request.Method,
        context.Request.Path.Value ?? "/agentlink/replies",
        caller.KeyId,
        caller.Role,
        StatusCodes.Status200OK,
        "agentlink_replies_polled",
        $"Polled {items.Count} AgentLink replies.",
        cancellationToken);

    return Results.Ok(items);
}).RequireRateLimiting(ApiRateLimitPolicy);

app.MapPost("/agentlink/replies/{id}/ack", async (
    HttpContext context,
    BackendSqliteStore store,
    string id,
    AgentLinkReplyAckRequest? request,
    CancellationToken cancellationToken) =>
{
    var caller = GetCaller(context);
    if (!IsRole(caller, ApiKeyRoles.Client))
    {
        return await ForbiddenAsync(context, store, caller, "Client role required to acknowledge AgentLink replies.", cancellationToken);
    }

    var outcome = string.IsNullOrWhiteSpace(request?.Outcome) ? "acknowledged" : request.Outcome.Trim().ToLowerInvariant();
    if (outcome is not ("acknowledged" or "executed" or "rejected"))
    {
        return await BadRequestAsync(context, store, caller, "invalid_outcome", "outcome must be acknowledged, executed, or rejected.", cancellationToken);
    }

    var updated = await store.AcknowledgeAgentLinkReplyAsync(id, outcome, cancellationToken);
    if (!updated)
    {
        await store.RecordAuditAsync(
            context.Request.Method,
            context.Request.Path.Value ?? "/agentlink/replies/ack",
            caller.KeyId,
            caller.Role,
            StatusCodes.Status404NotFound,
            "agentlink_reply_not_found",
            "Reply not found.",
            cancellationToken);
        return Results.NotFound(new ApiErrorResponse("not_found", "Reply not found."));
    }

    await store.RecordAuditAsync(
        context.Request.Method,
        context.Request.Path.Value ?? "/agentlink/replies/ack",
        caller.KeyId,
        caller.Role,
        StatusCodes.Status200OK,
        "agentlink_reply_acked",
        $"Acknowledged reply id={id} outcome={outcome}.",
        cancellationToken);

    return Results.Ok(new { id, status = "acknowledged", outcome });
}).RequireRateLimiting(ApiRateLimitPolicy);

// --- Device Status & Wake-on-LAN API ---

app.MapGet("/api/device-status", async (
    HttpContext context,
    BackendSqliteStore store,
    string? deviceId,
    CancellationToken cancellationToken) =>
{
    var caller = GetCaller(context);
    if (!IsRole(caller, ApiKeyRoles.Client))
    {
        return await ForbiddenAsync(context, store, caller, "Client role required to read device status.", cancellationToken);
    }

    var status = await store.GetDeviceStatusAsync(deviceId, cancellationToken);
    if (status is null)
    {
        return Results.NotFound(new ApiErrorResponse("not_found", "No device status recorded yet."));
    }

    await store.RecordAuditAsync(
        context.Request.Method,
        context.Request.Path.Value ?? "/api/device-status",
        caller.KeyId,
        caller.Role,
        StatusCodes.Status200OK,
        "device_status_read",
        $"Read device status device={status.DeviceId} state={status.State}.",
        cancellationToken);

    return Results.Ok(status);
}).RequireRateLimiting(ApiRateLimitPolicy);

app.MapGet("/agentlink/device-status", async (
    HttpContext context,
    BackendSqliteStore store,
    string? deviceId,
    CancellationToken cancellationToken) =>
{
    var caller = GetCaller(context);
    if (!IsRole(caller, ApiKeyRoles.AgentLink))
    {
        return await ForbiddenAsync(context, store, caller, "AgentLink role required to read device status.", cancellationToken);
    }

    var status = await store.GetDeviceStatusAsync(deviceId, cancellationToken);
    if (status is null)
    {
        return Results.NotFound(new ApiErrorResponse("not_found", "No device status recorded yet."));
    }

    await store.RecordAuditAsync(
        context.Request.Method,
        context.Request.Path.Value ?? "/agentlink/device-status",
        caller.KeyId,
        caller.Role,
        StatusCodes.Status200OK,
        "agentlink_device_status_read",
        $"Read device status device={status.DeviceId} state={status.State}.",
        cancellationToken);

    return Results.Ok(status);
}).RequireRateLimiting(ApiRateLimitPolicy);

app.MapPost("/agentlink/wake", async (
    HttpContext context,
    BackendSqliteStore store,
    CancellationToken cancellationToken) =>
{
    var caller = GetCaller(context);
    if (!IsRole(caller, ApiKeyRoles.AgentLink))
    {
        return await ForbiddenAsync(context, store, caller, "AgentLink role required to request wake-on-LAN.", cancellationToken);
    }

    AgentLinkWakeRequest? request = null;
    if (context.Request.ContentLength is null or > 0)
    {
        JsonDocument rawDoc;
        try
        {
            rawDoc = await JsonDocument.ParseAsync(context.Request.Body, cancellationToken: cancellationToken);
        }
        catch (JsonException)
        {
            return await BadRequestAsync(context, store, caller, "invalid_json", "Request body must be valid JSON.", cancellationToken);
        }

        using (rawDoc)
        {
            if (rawDoc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return await BadRequestAsync(context, store, caller, "invalid_payload", "Request body must be a JSON object.", cancellationToken);
            }

            foreach (var prop in rawDoc.RootElement.EnumerateObject())
            {
                if (prop.Name is not ("device_id" or "channel" or "reason"))
                {
                    return await BadRequestAsync(context, store, caller, "unexpected_property", $"Unexpected field '{prop.Name}'. MAC and IP addresses must not be sent to the backend.", cancellationToken);
                }
            }

            request = rawDoc.RootElement.Deserialize<AgentLinkWakeRequest>(new JsonSerializerOptions(JsonSerializerDefaults.Web));
        }
    }

    var deviceId = PayloadSecurityGuard.NormalizeDeviceId(request?.DeviceId);
    var deviceCheck = PayloadSecurityGuard.ValidateDeviceId(deviceId);
    if (!deviceCheck.IsValid)
    {
        return await BadRequestAsync(context, store, caller, deviceCheck.ErrorCode!, deviceCheck.ErrorMessage!, cancellationToken);
    }

    var channel = string.IsNullOrWhiteSpace(request?.Channel) ? "manual_router" : request.Channel.Trim().ToLowerInvariant();
    if (channel is not ("manual_router" or "lan_relay" or "cloud_direct"))
    {
        return await BadRequestAsync(context, store, caller, "invalid_channel", "channel must be manual_router, lan_relay, or cloud_direct.", cancellationToken);
    }

    var reason = string.IsNullOrWhiteSpace(request?.Reason) ? null : request.Reason.Trim();
    if (reason is not null && reason.Length > 200)
    {
        return await BadRequestAsync(context, store, caller, "field_too_long", "reason must be <= 200 characters.", cancellationToken);
    }

    var secCheck = PayloadSecurityGuard.ValidateNoSecretsOrCleartextSnapshot(reason);
    if (!secCheck.IsValid)
    {
        return await BadRequestAsync(context, store, caller, secCheck.ErrorCode!, secCheck.ErrorMessage!, cancellationToken);
    }

    var netCheck = PayloadSecurityGuard.ValidateNoNetworkIdentifiers(reason);
    if (!netCheck.IsValid)
    {
        return await BadRequestAsync(context, store, caller, netCheck.ErrorCode!, netCheck.ErrorMessage!, cancellationToken);
    }

    // Honest cloud boundary: Render Free cannot send a Layer-2/UDP Wake-on-LAN magic packet into a home LAN behind NAT.
    var (deliveryMode, status, message) = channel switch
    {
        "lan_relay" => (
            "lan_relay_queue",
            "pending_relay",
            "Richiesta registrata in coda per un dispositivo sempre acceso nella rete locale. Il backend su Render non può inviare magic packet direttamente nella LAN di casa."),
        "cloud_direct" => (
            "unsupported_from_cloud",
            "manual_required",
            "Invio diretto non possibile dal cloud: il backend su Render non può inviare magic packet nella rete locale di casa. Usa il router con Wake-on-LAN oppure un dispositivo sempre acceso in LAN."),
        _ => (
            "unsupported_from_cloud",
            "manual_required",
            "Richiesta registrata. Il magic packet non può partire da Render: avvia il risveglio dal pannello/app del router di casa (usando il MAC nelle impostazioni locali di Grail).")
    };

    var created = await store.CreateWakeRequestAsync(
        deviceId,
        channel,
        deliveryMode,
        magicPacketSent: false,
        status,
        message,
        reason,
        cancellationToken);

    await store.RecordAuditAsync(
        context.Request.Method,
        context.Request.Path.Value ?? "/agentlink/wake",
        caller.KeyId,
        caller.Role,
        StatusCodes.Status202Accepted,
        "agentlink_wake_requested",
        $"Wake request id={created.Id} device={created.DeviceId} channel={created.Channel} status={created.Status}.",
        cancellationToken);

    return Results.Json(created, statusCode: StatusCodes.Status202Accepted);
}).RequireRateLimiting(ApiRateLimitPolicy);

app.MapGet("/agentlink/wake", async (
    HttpContext context,
    BackendSqliteStore store,
    string? deviceId,
    bool? pendingOnly,
    int? limit,
    CancellationToken cancellationToken) =>
{
    var caller = GetCaller(context);
    if (!IsRole(caller, ApiKeyRoles.AgentLink))
    {
        return await ForbiddenAsync(context, store, caller, "AgentLink role required to list wake requests.", cancellationToken);
    }

    var items = await store.ListWakeRequestsAsync(deviceId, pendingOnly ?? false, limit ?? 20, cancellationToken);
    await store.RecordAuditAsync(
        context.Request.Method,
        context.Request.Path.Value ?? "/agentlink/wake",
        caller.KeyId,
        caller.Role,
        StatusCodes.Status200OK,
        "agentlink_wake_listed",
        $"Listed {items.Count} wake requests.",
        cancellationToken);

    return Results.Ok(items);
}).RequireRateLimiting(ApiRateLimitPolicy);

app.MapPost("/agentlink/wake/{id}/outcome", async (
    HttpContext context,
    BackendSqliteStore store,
    string id,
    AgentLinkWakeOutcomeRequest? request,
    CancellationToken cancellationToken) =>
{
    var caller = GetCaller(context);
    if (!IsRole(caller, ApiKeyRoles.AgentLink))
    {
        return await ForbiddenAsync(context, store, caller, "AgentLink role required to record wake outcome.", cancellationToken);
    }

    var outcome = (request?.Outcome ?? string.Empty).Trim().ToLowerInvariant();
    if (outcome is not ("sent" or "failed" or "cancelled" or "verified_online" or "manual_required"))
    {
        return await BadRequestAsync(context, store, caller, "invalid_outcome", "outcome must be sent, failed, cancelled, verified_online, or manual_required.", cancellationToken);
    }

    var note = string.IsNullOrWhiteSpace(request?.Note) ? null : request.Note.Trim();
    if (note is not null && note.Length > 200)
    {
        return await BadRequestAsync(context, store, caller, "field_too_long", "note must be <= 200 characters.", cancellationToken);
    }

    var secCheck = PayloadSecurityGuard.ValidateNoSecretsOrCleartextSnapshot(note);
    if (!secCheck.IsValid)
    {
        return await BadRequestAsync(context, store, caller, secCheck.ErrorCode!, secCheck.ErrorMessage!, cancellationToken);
    }

    var netCheck = PayloadSecurityGuard.ValidateNoNetworkIdentifiers(note);
    if (!netCheck.IsValid)
    {
        return await BadRequestAsync(context, store, caller, netCheck.ErrorCode!, netCheck.ErrorMessage!, cancellationToken);
    }

    var updated = await store.UpdateWakeRequestOutcomeAsync(id, outcome, note, cancellationToken);
    if (updated is null)
    {
        return Results.NotFound(new ApiErrorResponse("not_found", "Wake request not found."));
    }

    await store.RecordAuditAsync(
        context.Request.Method,
        context.Request.Path.Value ?? "/agentlink/wake/outcome",
        caller.KeyId,
        caller.Role,
        StatusCodes.Status200OK,
        "agentlink_wake_outcome",
        $"Wake request id={updated.Id} outcome={updated.Status}.",
        cancellationToken);

    return Results.Ok(updated);
}).RequireRateLimiting(ApiRateLimitPolicy);

// --- Remote Tool Commands & Instant Long Polling API (Task 43) ---

app.MapPost("/agentlink/commands", async (
    HttpContext context,
    BackendSqliteStore store,
    ApiKeyAuthenticator authenticator,
    RemoteCommandSignalHub signalHub,
    RemoteCommandEnqueueRequest? request,
    CancellationToken cancellationToken) =>
{
    var caller = GetCaller(context);
    if (!IsRole(caller, ApiKeyRoles.AgentLink))
    {
        return await ForbiddenAsync(context, store, caller, "AgentLink role required to enqueue remote commands.", cancellationToken);
    }

    if (authenticator.CommandSigningKey is null)
    {
        return await BadRequestAsync(context, store, caller, "signing_key_unavailable", "Backend client/signing key is not configured.", cancellationToken);
    }

    if (request is null || string.IsNullOrWhiteSpace(request.ToolName))
    {
        return await BadRequestAsync(context, store, caller, "invalid_request", "tool_name is required.", cancellationToken);
    }

    var deviceId = PayloadSecurityGuard.NormalizeDeviceId(request.DeviceId);
    var deviceCheck = PayloadSecurityGuard.ValidateDeviceId(deviceId);
    if (!deviceCheck.IsValid)
    {
        return await BadRequestAsync(context, store, caller, deviceCheck.ErrorCode!, deviceCheck.ErrorMessage!, cancellationToken);
    }

    var toolName = request.ToolName.Trim().ToLowerInvariant();
    if (!Regex.IsMatch(toolName, @"^[a-z][a-z0-9_]{1,63}$", RegexOptions.CultureInvariant))
    {
        return await BadRequestAsync(context, store, caller, "invalid_tool_name", "tool_name must be a valid snake_case tool identifier.", cancellationToken);
    }

    string argumentsJson = "{}";
    if (request.Arguments.HasValue && request.Arguments.Value.ValueKind != JsonValueKind.Null && request.Arguments.Value.ValueKind != JsonValueKind.Undefined)
    {
        if (request.Arguments.Value.ValueKind != JsonValueKind.Object)
        {
            return await BadRequestAsync(context, store, caller, "invalid_arguments", "arguments must be a JSON object.", cancellationToken);
        }

        argumentsJson = request.Arguments.Value.GetRawText();
        if (Encoding.UTF8.GetByteCount(argumentsJson) > 8192)
        {
            return await BadRequestAsync(context, store, caller, "arguments_too_large", "arguments JSON exceeds 8 KB limit.", cancellationToken);
        }
    }

    string? waRef = string.IsNullOrWhiteSpace(request.WhatsAppConfirmationRef) ? null : request.WhatsAppConfirmationRef.Trim();
    if (waRef is not null && waRef.Length > 120)
    {
        return await BadRequestAsync(context, store, caller, "field_too_long", "whatsapp_confirmation_ref must be <= 120 chars.", cancellationToken);
    }

    var secretCheck = PayloadSecurityGuard.ValidateNoSecretsOrCleartextSnapshot(toolName, argumentsJson, waRef, request.Reason);
    if (!secretCheck.IsValid)
    {
        return await BadRequestAsync(context, store, caller, secretCheck.ErrorCode!, secretCheck.ErrorMessage!, cancellationToken);
    }

    int ttlSeconds = request.TtlSeconds ?? 120;
    if (ttlSeconds < 10 || ttlSeconds > 900)
    {
        return await BadRequestAsync(context, store, caller, "invalid_ttl", "ttl_seconds must be between 10 and 900 seconds.", cancellationToken);
    }

    DateTimeOffset nowUtc = DateTimeOffset.UtcNow;
    DateTimeOffset expiresUtc = nowUtc.AddSeconds(ttlSeconds);
    string commandId = Guid.NewGuid().ToString("N");
    string nonce = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
    string argsSha256 = RemoteCommandSigner.ComputeArgumentsSha256(argumentsJson);
    bool whatsAppConfirmed = request.WhatsAppConfirmed ?? false;
    string signature = RemoteCommandSigner.ComputeSignature(
        authenticator.CommandSigningKey,
        commandId,
        deviceId,
        toolName,
        argsSha256,
        nonce,
        nowUtc,
        expiresUtc,
        whatsAppConfirmed);

    RemoteCommandRecordDto created = await store.CreateRemoteCommandAsync(
        commandId,
        deviceId,
        toolName,
        argumentsJson,
        argsSha256,
        nonce,
        signature,
        whatsAppConfirmed,
        waRef,
        caller.KeyId,
        nowUtc,
        expiresUtc,
        cancellationToken);

    signalHub.NotifyDevice(deviceId, nowUtc);

    await store.RecordAuditAsync(
        context.Request.Method,
        context.Request.Path.Value ?? "/agentlink/commands",
        caller.KeyId,
        caller.Role,
        StatusCodes.Status201Created,
        "remote_command_enqueued",
        $"Enqueued remote command id={created.Id} tool={created.ToolName} device={created.DeviceId} wa_confirmed={whatsAppConfirmed}.",
        cancellationToken);

    return Results.Created($"/agentlink/commands/{created.Id}", created);
}).RequireRateLimiting(ApiRateLimitPolicy);

app.MapGet("/agentlink/commands/poll", async (
    HttpContext context,
    BackendSqliteStore store,
    RemoteCommandSignalHub signalHub,
    Pc2RemoteHub pc2Hub,
    string? deviceId,
    int? waitSeconds,
    int? limit,
    CancellationToken cancellationToken) =>
{
    var caller = GetCaller(context);
    if (!IsRole(caller, ApiKeyRoles.Client))
    {
        return await ForbiddenAsync(context, store, caller, "Client role required for long polling.", cancellationToken);
    }

    var resolvedDeviceId = PayloadSecurityGuard.NormalizeDeviceId(deviceId);
    var deviceCheck = PayloadSecurityGuard.ValidateDeviceId(resolvedDeviceId);
    if (!deviceCheck.IsValid)
    {
        return await BadRequestAsync(context, store, caller, deviceCheck.ErrorCode!, deviceCheck.ErrorMessage!, cancellationToken);
    }

    int clampedWait = Math.Clamp(waitSeconds ?? 20, 0, 25);
    int clampedLimit = Math.Clamp(limit ?? 10, 1, 20);
    DateTimeOffset nowUtc = DateTimeOffset.UtcNow;

    using IDisposable pollerScope = signalHub.EnterPoller(resolvedDeviceId, nowUtc);
    await store.TouchDeviceContactAsync(resolvedDeviceId, nowUtc, cancellationToken);

    // Capture signal BEFORE querying SQLite to eliminate any lost-wakeup race window.
    Task<bool> signalTask = signalHub.CaptureDeviceSignal(resolvedDeviceId);

    (IReadOnlyList<RemoteCommandEnvelopeDto> commands, bool hasMore) =
        await store.DequeuePendingRemoteCommandsAsync(resolvedDeviceId, clampedLimit, cancellationToken);
    IReadOnlyList<AgentLinkReplyDto> replies =
        await store.GetAgentLinkRepliesAsync(resolvedDeviceId, includeAcknowledged: false, includeExpired: false, limit: 20, cancellationToken);

    if (commands.Count == 0 && replies.Count == 0 && clampedWait > 0)
    {
        bool signaled = await signalHub.WaitForDeviceSignalAsync(
            resolvedDeviceId,
            TimeSpan.FromSeconds(clampedWait),
            cancellationToken,
            signalTask);

        if (signaled && !cancellationToken.IsCancellationRequested)
        {
            (commands, hasMore) =
                await store.DequeuePendingRemoteCommandsAsync(resolvedDeviceId, clampedLimit, cancellationToken);
            replies =
                await store.GetAgentLinkRepliesAsync(resolvedDeviceId, includeAcknowledged: false, includeExpired: false, limit: 20, cancellationToken);
        }
    }

    signalHub.TouchPoll(resolvedDeviceId, DateTimeOffset.UtcNow);

    if (commands.Count > 0 || replies.Count > 0)
    {
        await store.RecordAuditAsync(
            context.Request.Method,
            context.Request.Path.Value ?? "/agentlink/commands/poll",
            caller.KeyId,
            caller.Role,
            StatusCodes.Status200OK,
            "remote_long_poll_delivered",
            $"Delivered {commands.Count} commands and {replies.Count} replies to device={resolvedDeviceId}.",
            cancellationToken);
    }

    DateTimeOffset pollEndUtc = DateTimeOffset.UtcNow;
    bool screenLeaseActive = pc2Hub.IsScreenLeaseActive(resolvedDeviceId, pollEndUtc);
    return Results.Ok(new RemoteLongPollResponseDto(commands, replies, pollEndUtc, hasMore, screenLeaseActive));
}).RequireRateLimiting(ApiRateLimitPolicy);

app.MapPost("/agentlink/commands/{id}/result", async (
    HttpContext context,
    BackendSqliteStore store,
    RemoteCommandSignalHub signalHub,
    string id,
    RemoteCommandResultRequest? request,
    CancellationToken cancellationToken) =>
{
    var caller = GetCaller(context);
    if (!IsRole(caller, ApiKeyRoles.Client))
    {
        return await ForbiddenAsync(context, store, caller, "Client role required to submit remote command results.", cancellationToken);
    }

    if (request is null || string.IsNullOrWhiteSpace(request.Status))
    {
        return await BadRequestAsync(context, store, caller, "invalid_request", "status is required.", cancellationToken);
    }

    string status = request.Status.Trim().ToLowerInvariant();
    if (status is not ("completed" or "failed" or "denied" or "awaiting_whatsapp_confirmation"))
    {
        return await BadRequestAsync(context, store, caller, "invalid_status", "status must be completed, failed, denied, or awaiting_whatsapp_confirmation.", cancellationToken);
    }

    string waSummary = string.IsNullOrWhiteSpace(request.WhatsAppSummary) ? $"Stato comando: {status}." : request.WhatsAppSummary.Trim();
    string dashDetail = string.IsNullOrWhiteSpace(request.DashboardDetail) ? waSummary : request.DashboardDetail.Trim();
    if (waSummary.Length > 500 || dashDetail.Length > 4000)
    {
        return await BadRequestAsync(context, store, caller, "field_too_long", "whatsapp_summary (<=500) or dashboard_detail (<=4000) exceeds limit.", cancellationToken);
    }

    var secretCheck = PayloadSecurityGuard.ValidateNoSecretsOrCleartextSnapshot(
        waSummary, dashDetail, request.ConfirmationTier, request.PolicyDecision, request.ErrorCode);
    if (!secretCheck.IsValid)
    {
        return await BadRequestAsync(context, store, caller, secretCheck.ErrorCode!, secretCheck.ErrorMessage!, cancellationToken);
    }

    RemoteCommandRecordDto? updated = await store.CompleteRemoteCommandAsync(
        id,
        status,
        request.ConfirmationTier?.Trim(),
        request.PolicyDecision?.Trim(),
        waSummary,
        dashDetail,
        request.ErrorCode?.Trim(),
        request.DurationMs,
        cancellationToken);

    if (updated is null)
    {
        return Results.NotFound(new ApiErrorResponse("not_found", "Remote command not found."));
    }

    signalHub.NotifyCommandCompleted(updated.Id);

    // Mirror concise summary to agentlink_outbox so Muse's inbox sees remote command outcomes too.
    string severity = status == "completed" ? "info" : (status == "awaiting_whatsapp_confirmation" ? "warning" : "error");
    await store.CreateAgentLinkOutboxItemAsync(
        itemType: "report",
        deviceId: updated.DeviceId,
        kind: "remote_command_result",
        severity: severity,
        title: $"Esito remoto {updated.ToolName} ({updated.Status})",
        body: waSummary,
        reportSequence: null,
        chainHashPrefix: null,
        correlationId: updated.Id,
        cancellationToken);

    await store.RecordAuditAsync(
        context.Request.Method,
        context.Request.Path.Value ?? "/agentlink/commands/result",
        caller.KeyId,
        caller.Role,
        StatusCodes.Status200OK,
        "remote_command_result_stored",
        $"Command id={updated.Id} tool={updated.ToolName} status={updated.Status} tier={updated.ConfirmationTier}.",
        cancellationToken);

    return Results.Ok(updated);
}).RequireRateLimiting(ApiRateLimitPolicy);

app.MapGet("/agentlink/commands/{id}", async (
    HttpContext context,
    BackendSqliteStore store,
    RemoteCommandSignalHub signalHub,
    string id,
    int? waitSeconds,
    CancellationToken cancellationToken) =>
{
    var caller = GetCaller(context);
    if (!IsRole(caller, ApiKeyRoles.AgentLink) && !IsRole(caller, ApiKeyRoles.Client))
    {
        return await ForbiddenAsync(context, store, caller, "Valid role required to inspect remote command.", cancellationToken);
    }

    RemoteCommandRecordDto? record = await store.GetRemoteCommandByIdAsync(id, cancellationToken);
    if (record is null)
    {
        return Results.NotFound(new ApiErrorResponse("not_found", "Remote command not found."));
    }

    int clampedWait = Math.Clamp(waitSeconds ?? 0, 0, 25);
    if (clampedWait > 0 && record.Status is "pending" or "dispatched")
    {
        await signalHub.WaitForCommandCompletedAsync(record.Id, TimeSpan.FromSeconds(clampedWait), cancellationToken);
        record = await store.GetRemoteCommandByIdAsync(id, cancellationToken) ?? record;
    }

    return Results.Ok(record);
}).RequireRateLimiting(ApiRateLimitPolicy);

app.MapGet("/agentlink/commands", async (
    HttpContext context,
    BackendSqliteStore store,
    string? deviceId,
    int? limit,
    CancellationToken cancellationToken) =>
{
    var caller = GetCaller(context);
    if (!IsRole(caller, ApiKeyRoles.AgentLink))
    {
        return await ForbiddenAsync(context, store, caller, "AgentLink role required to list remote commands.", cancellationToken);
    }

    var items = await store.ListRecentRemoteCommandsAsync(deviceId, limit ?? 25, cancellationToken);
    return Results.Ok(items);
}).RequireRateLimiting(ApiRateLimitPolicy);

app.MapGet("/api/remote/status", async (
    HttpContext context,
    BackendSqliteStore store,
    RemoteCommandSignalHub signalHub,
    string? deviceId,
    int? limit,
    CancellationToken cancellationToken) =>
{
    var caller = GetCaller(context);
    if (!IsRole(caller, ApiKeyRoles.Client))
    {
        return await ForbiddenAsync(context, store, caller, "Client role required to read remote status.", cancellationToken);
    }

    var resolvedDeviceId = PayloadSecurityGuard.NormalizeDeviceId(deviceId);
    var presence = signalHub.GetPresence(resolvedDeviceId, DateTimeOffset.UtcNow);
    var pendingCount = await store.CountPendingRemoteCommandsAsync(resolvedDeviceId, cancellationToken);
    var recent = await store.ListRecentRemoteCommandsAsync(resolvedDeviceId, limit ?? 15, cancellationToken);

    await store.RecordAuditAsync(
        context.Request.Method,
        context.Request.Path.Value ?? "/api/remote/status",
        caller.KeyId,
        caller.Role,
        StatusCodes.Status200OK,
        "remote_status_read",
        $"Read remote status device={resolvedDeviceId} connected={presence.IsConnected} recent={recent.Count}.",
        cancellationToken);

    return Results.Ok(new RemoteChannelStatusDto(
        resolvedDeviceId,
        presence.IsConnected,
        presence.ActivePollers,
        presence.LastPollUtc,
        presence.LastCommandUtc,
        pendingCount,
        recent));
}).RequireRateLimiting(ApiRateLimitPolicy);

app.MapGet("/agentlink/remote/status", async (
    HttpContext context,
    BackendSqliteStore store,
    RemoteCommandSignalHub signalHub,
    string? deviceId,
    int? limit,
    CancellationToken cancellationToken) =>
{
    var caller = GetCaller(context);
    if (!IsRole(caller, ApiKeyRoles.AgentLink))
    {
        return await ForbiddenAsync(context, store, caller, "AgentLink role required to read remote status.", cancellationToken);
    }

    var resolvedDeviceId = PayloadSecurityGuard.NormalizeDeviceId(deviceId);
    var presence = signalHub.GetPresence(resolvedDeviceId, DateTimeOffset.UtcNow);
    var pendingCount = await store.CountPendingRemoteCommandsAsync(resolvedDeviceId, cancellationToken);
    var recent = await store.ListRecentRemoteCommandsAsync(resolvedDeviceId, limit ?? 15, cancellationToken);

    return Results.Ok(new RemoteChannelStatusDto(
        resolvedDeviceId,
        presence.IsConnected,
        presence.ActivePollers,
        presence.LastPollUtc,
        presence.LastCommandUtc,
        pendingCount,
        recent));
}).RequireRateLimiting(ApiRateLimitPolicy);

// --- Dashboard PC2 Remoto API (Task 44 — Client role, zero cleartext screen storage, RAM-only relay) ---

app.MapGet("/api/pc2/overview", async (
    HttpContext context,
    BackendSqliteStore store,
    RemoteCommandSignalHub signalHub,
    Pc2RemoteHub pc2Hub,
    string? deviceId,
    int? limit,
    CancellationToken cancellationToken) =>
{
    var caller = GetCaller(context);
    if (!IsRole(caller, ApiKeyRoles.Client))
    {
        return await ForbiddenAsync(context, store, caller, "Client role required for PC2 overview.", cancellationToken);
    }

    var resolvedDeviceId = PayloadSecurityGuard.NormalizeDeviceId(deviceId);
    var deviceCheck = PayloadSecurityGuard.ValidateDeviceId(resolvedDeviceId);
    if (!deviceCheck.IsValid)
    {
        return await BadRequestAsync(context, store, caller, deviceCheck.ErrorCode!, deviceCheck.ErrorMessage!, cancellationToken);
    }

    DateTimeOffset nowUtc = DateTimeOffset.UtcNow;
    var deviceStatus = await store.GetDeviceStatusAsync(resolvedDeviceId, cancellationToken);
    var presence = signalHub.GetPresence(resolvedDeviceId, nowUtc);
    var pendingCount = await store.CountPendingRemoteCommandsAsync(resolvedDeviceId, cancellationToken);
    var recent = await store.ListRecentRemoteCommandsAsync(resolvedDeviceId, Math.Clamp(limit ?? 20, 1, 50), cancellationToken);
    var reports = await store.ListEncryptedReportsAsync(resolvedDeviceId, 1, cancellationToken);
    if (reports.Count == 0 && string.IsNullOrWhiteSpace(deviceId))
    {
        reports = await store.ListEncryptedReportsAsync(null, 1, cancellationToken);
    }
    var telemetry = pc2Hub.GetTelemetry(resolvedDeviceId);
    var screenStatus = pc2Hub.GetScreenStatus(resolvedDeviceId, nowUtc);

    var remoteStatus = new RemoteChannelStatusDto(
        resolvedDeviceId,
        presence.IsConnected,
        presence.ActivePollers,
        presence.LastPollUtc,
        presence.LastCommandUtc,
        pendingCount,
        recent);

    await store.RecordAuditAsync(
        context.Request.Method,
        context.Request.Path.Value ?? "/api/pc2/overview",
        caller.KeyId,
        caller.Role,
        StatusCodes.Status200OK,
        "pc2_overview_read",
        $"PC2 overview device={resolvedDeviceId} connected={presence.IsConnected} screen_lease={screenStatus.LeaseActive}.",
        cancellationToken);

    return Results.Ok(new Pc2OverviewDto(
        resolvedDeviceId,
        nowUtc,
        deviceStatus,
        remoteStatus,
        telemetry,
        screenStatus,
        reports.FirstOrDefault()));
}).RequireRateLimiting(ApiRateLimitPolicy);

app.MapPost("/api/pc2/telemetry", async (
    HttpContext context,
    BackendSqliteStore store,
    Pc2RemoteHub pc2Hub,
    Pc2TelemetryDto? request,
    CancellationToken cancellationToken) =>
{
    var caller = GetCaller(context);
    if (!IsRole(caller, ApiKeyRoles.Client))
    {
        return await ForbiddenAsync(context, store, caller, "Client role required to update PC2 telemetry.", cancellationToken);
    }

    if (request is null)
    {
        return await BadRequestAsync(context, store, caller, "invalid_request", "Telemetry payload is required.", cancellationToken);
    }

    var resolvedDeviceId = PayloadSecurityGuard.NormalizeDeviceId(request.DeviceId);
    var deviceCheck = PayloadSecurityGuard.ValidateDeviceId(resolvedDeviceId);
    if (!deviceCheck.IsValid)
    {
        return await BadRequestAsync(context, store, caller, deviceCheck.ErrorCode!, deviceCheck.ErrorMessage!, cancellationToken);
    }

    var secretCheck = PayloadSecurityGuard.ValidateNoSecretsOrCleartextSnapshot(
        request.ObserverSummary,
        request.PerceptionSummary,
        request.EyesState,
        request.EyesPrivacyReason,
        request.TailscaleState,
        request.TailscaleSummary,
        request.RustDeskState,
        request.RustDeskId,
        request.RustDeskServerMode,
        request.RustDeskSummary,
        request.RemoteRouteActive,
        request.TailscaleDirectUrl,
        request.TailscaleDnsName);
    if (!secretCheck.IsValid)
    {
        return await BadRequestAsync(context, store, caller, secretCheck.ErrorCode!, secretCheck.ErrorMessage!, cancellationToken);
    }

    var netCheck = PayloadSecurityGuard.ValidateNoNetworkIdentifiers(
        request.ObserverSummary,
        request.PerceptionSummary,
        request.TailscaleSummary,
        request.RustDeskSummary,
        request.TailscaleDirectUrl,
        request.TailscaleDnsName);
    if (!netCheck.IsValid)
    {
        return await BadRequestAsync(context, store, caller, netCheck.ErrorCode!, netCheck.ErrorMessage!, cancellationToken);
    }

    if (!string.IsNullOrWhiteSpace(request.RustDeskId))
    {
        string compactRd = request.RustDeskId.Trim().Replace(" ", string.Empty, StringComparison.Ordinal);
        if (compactRd.Length > 32 || !compactRd.All(static c => char.IsAsciiLetterOrDigit(c) || c == '-'))
        {
            return await BadRequestAsync(context, store, caller, "invalid_rustdesk_id", "rustdesk_id contains invalid characters.", cancellationToken);
        }
    }

    DateTimeOffset nowUtc = DateTimeOffset.UtcNow;
    var stored = pc2Hub.StoreTelemetry(resolvedDeviceId, request, nowUtc);
    await store.TouchDeviceContactAsync(resolvedDeviceId, nowUtc, cancellationToken);

    await store.RecordAuditAsync(
        context.Request.Method,
        context.Request.Path.Value ?? "/api/pc2/telemetry",
        caller.KeyId,
        caller.Role,
        StatusCodes.Status200OK,
        "pc2_telemetry_updated",
        $"Telemetry device={resolvedDeviceId} eyes={stored.EyesState} tailscale={stored.TailscaleState} ks={stored.KillSwitchEngaged}.",
        cancellationToken);

    return Results.Ok(stored);
}).RequireRateLimiting(ApiRateLimitPolicy);

app.MapPost("/api/pc2/screen/lease", async (
    HttpContext context,
    BackendSqliteStore store,
    RemoteCommandSignalHub signalHub,
    Pc2RemoteHub pc2Hub,
    Pc2ScreenLeaseRequest? request,
    CancellationToken cancellationToken) =>
{
    var caller = GetCaller(context);
    if (!IsRole(caller, ApiKeyRoles.Client))
    {
        return await ForbiddenAsync(context, store, caller, "Client role required to manage PC2 screen lease.", cancellationToken);
    }

    var resolvedDeviceId = PayloadSecurityGuard.NormalizeDeviceId(request?.DeviceId);
    var deviceCheck = PayloadSecurityGuard.ValidateDeviceId(resolvedDeviceId);
    if (!deviceCheck.IsValid)
    {
        return await BadRequestAsync(context, store, caller, deviceCheck.ErrorCode!, deviceCheck.ErrorMessage!, cancellationToken);
    }

    DateTimeOffset nowUtc = DateTimeOffset.UtcNow;
    bool active = request?.Active ?? false;
    int leaseSeconds = Math.Clamp(request?.LeaseSeconds ?? 45, 10, Pc2RemoteHub.MaxLeaseSeconds);

    Pc2ScreenStatusDto status = pc2Hub.SetScreenLease(resolvedDeviceId, active, leaseSeconds, nowUtc);
    // Wake the PC long-poll loop immediately so screen projection starts or stops right away.
    signalHub.NotifyDevice(resolvedDeviceId, nowUtc);

    await store.RecordAuditAsync(
        context.Request.Method,
        context.Request.Path.Value ?? "/api/pc2/screen/lease",
        caller.KeyId,
        caller.Role,
        StatusCodes.Status200OK,
        active ? "pc2_screen_lease_started" : "pc2_screen_lease_stopped",
        $"Screen lease device={resolvedDeviceId} active={active}.",
        cancellationToken);

    return Results.Ok(status);
}).RequireRateLimiting(ApiRateLimitPolicy);

app.MapPost("/api/pc2/screen/frame", async (
    HttpContext context,
    BackendSqliteStore store,
    Pc2RemoteHub pc2Hub,
    Pc2ScreenFrameDto? request,
    CancellationToken cancellationToken) =>
{
    var caller = GetCaller(context);
    if (!IsRole(caller, ApiKeyRoles.Client))
    {
        return await ForbiddenAsync(context, store, caller, "Client role required to upload encrypted screen frame.", cancellationToken);
    }

    if (request is null)
    {
        return await BadRequestAsync(context, store, caller, "invalid_request", "Screen frame payload is required.", cancellationToken);
    }

    var resolvedDeviceId = PayloadSecurityGuard.NormalizeDeviceId(request.DeviceId);
    var deviceCheck = PayloadSecurityGuard.ValidateDeviceId(resolvedDeviceId);
    if (!deviceCheck.IsValid)
    {
        return await BadRequestAsync(context, store, caller, deviceCheck.ErrorCode!, deviceCheck.ErrorMessage!, cancellationToken);
    }

    var secretCheck = PayloadSecurityGuard.ValidateNoSecretsOrCleartextSnapshot(
        request.ActiveWindowTitle,
        request.PrivacyReason);
    if (!secretCheck.IsValid)
    {
        return await BadRequestAsync(context, store, caller, secretCheck.ErrorCode!, secretCheck.ErrorMessage!, cancellationToken);
    }

    if (!request.PrivacyPaused)
    {
        if (!string.Equals(request.Algorithm, Grail.Core.Remote.Pc2ScreenCrypto.CipherAlgorithm, StringComparison.Ordinal))
        {
            return await BadRequestAsync(context, store, caller, "invalid_cipher", "Only AES-256-GCM encrypted screen frames are accepted.", cancellationToken);
        }

        if (string.IsNullOrWhiteSpace(request.NonceBase64) ||
            string.IsNullOrWhiteSpace(request.CiphertextBase64) ||
            string.IsNullOrWhiteSpace(request.TagBase64))
        {
            return await BadRequestAsync(context, store, caller, "missing_cipher_fields", "Encrypted screen frame requires nonce_base64, ciphertext_base64, and tag_base64.", cancellationToken);
        }

        try
        {
            byte[] nonce = Convert.FromBase64String(request.NonceBase64);
            byte[] tag = Convert.FromBase64String(request.TagBase64);
            byte[] cipher = Convert.FromBase64String(request.CiphertextBase64);
            if (nonce.Length != Grail.Core.Remote.Pc2ScreenCrypto.NonceSizeBytes ||
                tag.Length != Grail.Core.Remote.Pc2ScreenCrypto.TagSizeBytes ||
                cipher.Length == 0 ||
                cipher.Length > PayloadSecurityGuard.MaxCiphertextBytes)
            {
                return await BadRequestAsync(context, store, caller, "invalid_cipher_sizes", "Invalid encrypted screen frame sizes.", cancellationToken);
            }
        }
        catch (FormatException)
        {
            return await BadRequestAsync(context, store, caller, "invalid_base64", "Invalid Base64 in encrypted screen frame.", cancellationToken);
        }
    }

    DateTimeOffset nowUtc = DateTimeOffset.UtcNow;
    Pc2ScreenStatusDto status = pc2Hub.StoreEncryptedFrame(resolvedDeviceId, request with { DeviceId = resolvedDeviceId }, nowUtc);

    return Results.Ok(status);
}).RequireRateLimiting(ApiRateLimitPolicy);

app.MapGet("/api/pc2/screen/frame", async (
    HttpContext context,
    BackendSqliteStore store,
    Pc2RemoteHub pc2Hub,
    string? deviceId,
    CancellationToken cancellationToken) =>
{
    var caller = GetCaller(context);
    if (!IsRole(caller, ApiKeyRoles.Client))
    {
        return await ForbiddenAsync(context, store, caller, "Client role required to view encrypted screen frame.", cancellationToken);
    }

    var resolvedDeviceId = PayloadSecurityGuard.NormalizeDeviceId(deviceId);
    var deviceCheck = PayloadSecurityGuard.ValidateDeviceId(resolvedDeviceId);
    if (!deviceCheck.IsValid)
    {
        return await BadRequestAsync(context, store, caller, deviceCheck.ErrorCode!, deviceCheck.ErrorMessage!, cancellationToken);
    }

    Pc2ScreenFrameResponseDto response = pc2Hub.GetLatestFrame(resolvedDeviceId, DateTimeOffset.UtcNow);
    return Results.Ok(response);
}).RequireRateLimiting(ApiRateLimitPolicy);

app.MapPost("/api/pc2/commands", async (
    HttpContext context,
    BackendSqliteStore store,
    ApiKeyAuthenticator authenticator,
    RemoteCommandSignalHub signalHub,
    Pc2CommandRequest? request,
    CancellationToken cancellationToken) =>
{
    var caller = GetCaller(context);
    if (!IsRole(caller, ApiKeyRoles.Client))
    {
        return await ForbiddenAsync(context, store, caller, "Client role required to enqueue PC2 commands.", cancellationToken);
    }

    if (authenticator.CommandSigningKey is null)
    {
        return await BadRequestAsync(context, store, caller, "signing_key_unavailable", "Backend signing key is not configured.", cancellationToken);
    }

    if (request is null || string.IsNullOrWhiteSpace(request.ToolName))
    {
        return await BadRequestAsync(context, store, caller, "invalid_request", "tool_name is required.", cancellationToken);
    }

    var resolvedDeviceId = PayloadSecurityGuard.NormalizeDeviceId(request.DeviceId);
    var deviceCheck = PayloadSecurityGuard.ValidateDeviceId(resolvedDeviceId);
    if (!deviceCheck.IsValid)
    {
        return await BadRequestAsync(context, store, caller, deviceCheck.ErrorCode!, deviceCheck.ErrorMessage!, cancellationToken);
    }

    var toolName = request.ToolName.Trim().ToLowerInvariant();
    if (!Regex.IsMatch(toolName, @"^[a-z][a-z0-9_]{1,63}$", RegexOptions.CultureInvariant))
    {
        return await BadRequestAsync(context, store, caller, "invalid_tool_name", "tool_name must be a valid snake_case identifier.", cancellationToken);
    }

    string argumentsJson = "{}";
    if (request.Arguments.HasValue && request.Arguments.Value.ValueKind != JsonValueKind.Null && request.Arguments.Value.ValueKind != JsonValueKind.Undefined)
    {
        if (request.Arguments.Value.ValueKind != JsonValueKind.Object)
        {
            return await BadRequestAsync(context, store, caller, "invalid_arguments", "arguments must be a JSON object.", cancellationToken);
        }

        argumentsJson = request.Arguments.Value.GetRawText();
        if (Encoding.UTF8.GetByteCount(argumentsJson) > 8192)
        {
            return await BadRequestAsync(context, store, caller, "arguments_too_large", "arguments JSON exceeds 8 KB limit.", cancellationToken);
        }
    }

    var secretCheck = PayloadSecurityGuard.ValidateNoSecretsOrCleartextSnapshot(toolName, argumentsJson, request.Reason);
    if (!secretCheck.IsValid)
    {
        return await BadRequestAsync(context, store, caller, secretCheck.ErrorCode!, secretCheck.ErrorMessage!, cancellationToken);
    }

    DateTimeOffset nowUtc = DateTimeOffset.UtcNow;
    DateTimeOffset expiresUtc = nowUtc.AddSeconds(120);
    string commandId = Guid.NewGuid().ToString("N");
    string nonce = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
    string argsSha256 = RemoteCommandSigner.ComputeArgumentsSha256(argumentsJson);
    bool confirmed = request.DashboardConfirmed ?? false;
    string? confirmRef = confirmed ? $"dashboard:{nowUtc:yyyyMMddHHmmss}" : null;

    string signature = RemoteCommandSigner.ComputeSignature(
        authenticator.CommandSigningKey,
        commandId,
        resolvedDeviceId,
        toolName,
        argsSha256,
        nonce,
        nowUtc,
        expiresUtc,
        confirmed);

    RemoteCommandRecordDto created = await store.CreateRemoteCommandAsync(
        commandId,
        resolvedDeviceId,
        toolName,
        argumentsJson,
        argsSha256,
        nonce,
        signature,
        confirmed,
        confirmRef,
        caller.KeyId,
        nowUtc,
        expiresUtc,
        cancellationToken);

    signalHub.NotifyDevice(resolvedDeviceId, nowUtc);

    await store.RecordAuditAsync(
        context.Request.Method,
        context.Request.Path.Value ?? "/api/pc2/commands",
        caller.KeyId,
        caller.Role,
        StatusCodes.Status201Created,
        "pc2_command_enqueued",
        $"PC2 command id={created.Id} tool={created.ToolName} device={created.DeviceId} confirmed={confirmed}.",
        cancellationToken);

    int clampedWait = Math.Clamp(request.WaitSeconds ?? 0, 0, 25);
    if (clampedWait > 0)
    {
        await signalHub.WaitForCommandCompletedAsync(created.Id, TimeSpan.FromSeconds(clampedWait), cancellationToken);
        created = await store.GetRemoteCommandByIdAsync(created.Id, cancellationToken) ?? created;
    }

    return Results.Created($"/agentlink/commands/{created.Id}", created);
}).RequireRateLimiting(ApiRateLimitPolicy);

app.MapPost("/api/pc2/chat", async (
    HttpContext context,
    BackendSqliteStore store,
    ApiKeyAuthenticator authenticator,
    RemoteCommandSignalHub signalHub,
    Pc2ChatRequest? request,
    CancellationToken cancellationToken) =>
{
    var caller = GetCaller(context);
    if (!IsRole(caller, ApiKeyRoles.Client))
    {
        return await ForbiddenAsync(context, store, caller, "Client role required for PC2 chat.", cancellationToken);
    }

    if (authenticator.CommandSigningKey is null)
    {
        return await BadRequestAsync(context, store, caller, "signing_key_unavailable", "Backend signing key is not configured.", cancellationToken);
    }

    if (request is null || string.IsNullOrWhiteSpace(request.Message))
    {
        return await BadRequestAsync(context, store, caller, "invalid_request", "message is required.", cancellationToken);
    }

    string trimmedMessage = request.Message.Trim();
    if (trimmedMessage.Length > 2000)
    {
        return await BadRequestAsync(context, store, caller, "message_too_long", "message must be <= 2000 characters.", cancellationToken);
    }

    var resolvedDeviceId = PayloadSecurityGuard.NormalizeDeviceId(request.DeviceId);
    var deviceCheck = PayloadSecurityGuard.ValidateDeviceId(resolvedDeviceId);
    if (!deviceCheck.IsValid)
    {
        return await BadRequestAsync(context, store, caller, deviceCheck.ErrorCode!, deviceCheck.ErrorMessage!, cancellationToken);
    }

    var secretCheck = PayloadSecurityGuard.ValidateNoSecretsOrCleartextSnapshot(trimmedMessage);
    if (!secretCheck.IsValid)
    {
        return await BadRequestAsync(context, store, caller, secretCheck.ErrorCode!, secretCheck.ErrorMessage!, cancellationToken);
    }

    string argumentsJson = JsonSerializer.Serialize(new { message = trimmedMessage });
    DateTimeOffset nowUtc = DateTimeOffset.UtcNow;
    DateTimeOffset expiresUtc = nowUtc.AddSeconds(180);
    string commandId = Guid.NewGuid().ToString("N");
    string nonce = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
    string argsSha256 = RemoteCommandSigner.ComputeArgumentsSha256(argumentsJson);

    string signature = RemoteCommandSigner.ComputeSignature(
        authenticator.CommandSigningKey,
        commandId,
        resolvedDeviceId,
        RemoteCommandExecutor.Pc2ChatCommandName,
        argsSha256,
        nonce,
        nowUtc,
        expiresUtc,
        whatsAppConfirmed: false);

    RemoteCommandRecordDto created = await store.CreateRemoteCommandAsync(
        commandId,
        resolvedDeviceId,
        RemoteCommandExecutor.Pc2ChatCommandName,
        argumentsJson,
        argsSha256,
        nonce,
        signature,
        false,
        null,
        caller.KeyId,
        nowUtc,
        expiresUtc,
        cancellationToken);

    signalHub.NotifyDevice(resolvedDeviceId, nowUtc);

    await store.RecordAuditAsync(
        context.Request.Method,
        context.Request.Path.Value ?? "/api/pc2/chat",
        caller.KeyId,
        caller.Role,
        StatusCodes.Status201Created,
        "pc2_chat_enqueued",
        $"PC2 chat id={created.Id} device={resolvedDeviceId} chars={trimmedMessage.Length}.",
        cancellationToken);

    int clampedWait = Math.Clamp(request.WaitSeconds ?? 20, 0, 25);
    if (clampedWait > 0)
    {
        await signalHub.WaitForCommandCompletedAsync(created.Id, TimeSpan.FromSeconds(clampedWait), cancellationToken);
        created = await store.GetRemoteCommandByIdAsync(created.Id, cancellationToken) ?? created;
    }

    return Results.Created($"/agentlink/commands/{created.Id}", created);
}).RequireRateLimiting(ApiRateLimitPolicy);

app.MapPost("/api/pc2/killswitch", async (
    HttpContext context,
    BackendSqliteStore store,
    ApiKeyAuthenticator authenticator,
    RemoteCommandSignalHub signalHub,
    Pc2RemoteHub pc2Hub,
    Pc2KillSwitchRequest? request,
    CancellationToken cancellationToken) =>
{
    var caller = GetCaller(context);
    if (!IsRole(caller, ApiKeyRoles.Client))
    {
        return await ForbiddenAsync(context, store, caller, "Client role required to engage Kill Switch.", cancellationToken);
    }

    var resolvedDeviceId = PayloadSecurityGuard.NormalizeDeviceId(request?.DeviceId);
    var deviceCheck = PayloadSecurityGuard.ValidateDeviceId(resolvedDeviceId);
    if (!deviceCheck.IsValid)
    {
        return await BadRequestAsync(context, store, caller, deviceCheck.ErrorCode!, deviceCheck.ErrorMessage!, cancellationToken);
    }

    string reason = string.IsNullOrWhiteSpace(request?.Reason)
        ? "Stop emergenza richiesto dalla Dashboard PC2"
        : request.Reason.Trim();
    if (reason.Length > 120)
    {
        reason = reason[..120];
    }

    var secretCheck = PayloadSecurityGuard.ValidateNoSecretsOrCleartextSnapshot(reason);
    if (!secretCheck.IsValid)
    {
        return await BadRequestAsync(context, store, caller, secretCheck.ErrorCode!, secretCheck.ErrorMessage!, cancellationToken);
    }

    DateTimeOffset nowUtc = DateTimeOffset.UtcNow;
    pc2Hub.EngageKillSwitch(resolvedDeviceId, nowUtc);

    RemoteCommandRecordDto? created = null;
    if (authenticator.CommandSigningKey is not null)
    {
        string argumentsJson = JsonSerializer.Serialize(new { engage = true, reason });
        DateTimeOffset expiresUtc = nowUtc.AddSeconds(120);
        string commandId = Guid.NewGuid().ToString("N");
        string nonce = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
        string argsSha256 = RemoteCommandSigner.ComputeArgumentsSha256(argumentsJson);
        string signature = RemoteCommandSigner.ComputeSignature(
            authenticator.CommandSigningKey,
            commandId,
            resolvedDeviceId,
            RemoteCommandExecutor.Pc2KillSwitchCommandName,
            argsSha256,
            nonce,
            nowUtc,
            expiresUtc,
            whatsAppConfirmed: false);

        created = await store.CreateRemoteCommandAsync(
            commandId,
            resolvedDeviceId,
            RemoteCommandExecutor.Pc2KillSwitchCommandName,
            argumentsJson,
            argsSha256,
            nonce,
            signature,
            false,
            null,
            caller.KeyId,
            nowUtc,
            expiresUtc,
            cancellationToken);
    }

    signalHub.NotifyDevice(resolvedDeviceId, nowUtc);

    await store.RecordAuditAsync(
        context.Request.Method,
        context.Request.Path.Value ?? "/api/pc2/killswitch",
        caller.KeyId,
        caller.Role,
        StatusCodes.Status200OK,
        "pc2_killswitch_engaged",
        $"PC2 Kill Switch engaged for device={resolvedDeviceId}.",
        cancellationToken);

    return Results.Ok(new Pc2KillSwitchResponseDto(
        resolvedDeviceId,
        KillSwitchRequested: true,
        ScreenCleared: true,
        Command: created,
        Message: "Stop emergenza inviato al PC e proiezione schermo azzerata."));
}).RequireRateLimiting(ApiRateLimitPolicy);

app.Run();

static string ClassifyPowerState(string title, string summary)
{
    var combined = $"{title} {summary}";
    if (combined.Contains("tornato online", StringComparison.OrdinalIgnoreCase) ||
        combined.Contains("online", StringComparison.OrdinalIgnoreCase))
    {
        return "online";
    }

    if (combined.Contains("ibernazione", StringComparison.OrdinalIgnoreCase) ||
        combined.Contains("hibernate", StringComparison.OrdinalIgnoreCase))
    {
        return "hibernate";
    }

    if (combined.Contains("standby", StringComparison.OrdinalIgnoreCase) ||
        combined.Contains("suspend", StringComparison.OrdinalIgnoreCase))
    {
        return "standby";
    }

    return "unknown";
}

static AuthenticatedCaller GetCaller(HttpContext context) =>
    (AuthenticatedCaller)context.Items[CallerItemKey]!;

static bool IsRole(AuthenticatedCaller caller, string expectedRole) =>
    string.Equals(caller.Role, expectedRole, StringComparison.OrdinalIgnoreCase);

static async Task<IResult> ForbiddenAsync(
    HttpContext context,
    BackendSqliteStore store,
    AuthenticatedCaller caller,
    string message,
    CancellationToken cancellationToken)
{
    await store.RecordAuditAsync(
        context.Request.Method,
        context.Request.Path.Value ?? "/",
        caller.KeyId,
        caller.Role,
        StatusCodes.Status403Forbidden,
        "forbidden_role",
        message,
        cancellationToken);

    return Results.Json(new ApiErrorResponse("forbidden", message), statusCode: StatusCodes.Status403Forbidden);
}

static async Task<IResult> BadRequestAsync(
    HttpContext context,
    BackendSqliteStore store,
    AuthenticatedCaller caller,
    string errorCode,
    string message,
    CancellationToken cancellationToken)
{
    await store.RecordAuditAsync(
        context.Request.Method,
        context.Request.Path.Value ?? "/",
        caller.KeyId,
        caller.Role,
        StatusCodes.Status400BadRequest,
        errorCode,
        $"Validation rejected ({errorCode}).",
        cancellationToken);

    return Results.BadRequest(new ApiErrorResponse(errorCode, message));
}

static int ParsePositiveInt(string? raw, int fallback, int min, int max)
{
    if (int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) &&
        parsed >= min &&
        parsed <= max)
    {
        return parsed;
    }

    return fallback;
}

static string[] ParseCorsOrigins(string? raw, bool isDevelopment)
{
    if (string.IsNullOrWhiteSpace(raw))
    {
        return isDevelopment
            ? ["http://localhost:4200", "http://127.0.0.1:4200"]
            : [];
    }

    var results = new List<string>();
    foreach (var candidate in raw.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
    {
        if (candidate.Contains('*', StringComparison.Ordinal))
        {
            continue;
        }

        var trimmed = candidate.TrimEnd('/');
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri))
        {
            continue;
        }

        var isHttp = uri.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase);
        var isHttps = uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase);
        if (!isHttp && !isHttps)
        {
            continue;
        }

        // Origins must not carry userinfo, paths, query strings, or fragments.
        if (!string.IsNullOrEmpty(uri.UserInfo) ||
            !string.IsNullOrEmpty(uri.Query) ||
            !string.IsNullOrEmpty(uri.Fragment) ||
            (uri.AbsolutePath.Length > 0 && uri.AbsolutePath != "/"))
        {
            continue;
        }

        // In non-Development (Production), remote origins must use HTTPS (fail-closed).
        if (!isDevelopment && isHttp && !uri.IsLoopback)
        {
            continue;
        }

        var normalized = uri.GetLeftPart(UriPartial.Authority);
        if (!results.Contains(normalized, StringComparer.OrdinalIgnoreCase))
        {
            results.Add(normalized);
        }
    }

    return results.ToArray();
}

