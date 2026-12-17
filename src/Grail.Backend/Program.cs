using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Threading.RateLimiting;
using Grail.Backend.Models;
using Grail.Backend.Security;
using Grail.Backend.Storage;
using Grail.Core;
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

// --- AgentLink API (Outbound reports/messages from PC -> Adolf; Inbound replies/guidance from Adolf -> PC) ---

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

