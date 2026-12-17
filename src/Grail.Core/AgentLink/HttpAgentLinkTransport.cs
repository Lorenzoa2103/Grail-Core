using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Grail.Core.Remote;
using Grail.Core.Security;
using Grail.Core.Sync;

namespace Grail.Core.AgentLink;

/// <summary>
/// Outbound-only HTTP client for the Task 12 ASP.NET Core AgentLink backend.
/// Always sends the revocable key exclusively in the X-Api-Key header (never in query strings)
/// and redacts keys/tokens from all error messages.
/// </summary>
public sealed class HttpAgentLinkTransport(HttpClient httpClient) : IAgentLinkTransport
{
    public const string ApiKeyHeaderName = "X-Api-Key";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly HttpClient _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));

    public Task<AgentLinkOperationResult> UploadEncryptedReportAsync(
        string baseUrl,
        string apiKey,
        string deviceId,
        EncryptedReportEnvelope envelope,
        CancellationToken cancellationToken = default)
    {
        var payload = new AgentLinkEncryptedReportPayload(deviceId, envelope);
        return PostJsonForResourceAsync(baseUrl, "/api/reports", apiKey, payload, cancellationToken);
    }

    public Task<AgentLinkOperationResult> SendReportSummaryAsync(
        string baseUrl,
        string apiKey,
        AgentLinkReportSummaryPayload payload,
        CancellationToken cancellationToken = default)
    {
        return PostJsonForResourceAsync(baseUrl, "/agentlink/reports", apiKey, payload, cancellationToken);
    }

    public Task<AgentLinkOperationResult> SendMessageAsync(
        string baseUrl,
        string apiKey,
        AgentLinkMessagePayload payload,
        CancellationToken cancellationToken = default)
    {
        return PostJsonForResourceAsync(baseUrl, "/agentlink/messages", apiKey, payload, cancellationToken);
    }

    public async Task<AgentLinkPollResult> PollRepliesAsync(
        string baseUrl,
        string apiKey,
        string deviceId,
        int limit,
        CancellationToken cancellationToken = default)
    {
        int clampedLimit = Math.Clamp(limit, 1, 100);
        string path =
            $"/agentlink/replies?deviceId={Uri.EscapeDataString(deviceId)}&includeAcknowledged=false&includeExpired=false&limit={clampedLimit}";

        using var request = CreateRequest(HttpMethod.Get, baseUrl, path, apiKey);
        try
        {
            using HttpResponseMessage response = await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
            string body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            int statusCode = (int)response.StatusCode;

            if (!response.IsSuccessStatusCode)
            {
                (AgentLinkErrorKind kind, string message, int? retryAfter) = MapHttpError(response, body, apiKey);
                return new AgentLinkPollResult(false, kind, message, [], 0, statusCode, retryAfter);
            }

            List<AgentLinkReply>? replies = JsonSerializer.Deserialize<List<AgentLinkReply>>(body, JsonOptions);
            return new AgentLinkPollResult(
                IsSuccess: true,
                ErrorKind: AgentLinkErrorKind.None,
                Message: "Polling completato.",
                Replies: replies ?? [],
                ExpiredDroppedCount: 0,
                HttpStatusCode: statusCode);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException)
        {
            string safeMessage = SecretRedactor.Redact(ex.Message, apiKey);
            return new AgentLinkPollResult(
                false,
                AgentLinkErrorKind.NetworkError,
                $"Errore di rete durante il polling AgentLink: {safeMessage}",
                []);
        }
    }

    public Task<AgentLinkOperationResult> AcknowledgeReplyAsync(
        string baseUrl,
        string apiKey,
        string replyId,
        string outcome,
        CancellationToken cancellationToken = default)
    {
        string path = $"/agentlink/replies/{Uri.EscapeDataString(replyId)}/ack";
        var payload = new AgentLinkReplyAckPayload(outcome);
        return PostJsonForResourceAsync(baseUrl, path, apiKey, payload, cancellationToken);
    }

    public Task<AgentLinkOperationResult> RevokeApiKeyAsync(
        string baseUrl,
        string apiKey,
        string? keyId,
        string? reason,
        CancellationToken cancellationToken = default)
    {
        var payload = new AgentLinkRevokeKeyPayload(keyId, reason);
        return PostJsonForResourceAsync(baseUrl, "/api/auth/revoke", apiKey, payload, cancellationToken);
    }

    public async Task<AgentLinkLongPollResult> LongPollCommandsAsync(
        string baseUrl,
        string apiKey,
        string deviceId,
        int waitSeconds,
        int limit,
        CancellationToken cancellationToken = default)
    {
        int clampedWait = Math.Clamp(waitSeconds, 0, 25);
        int clampedLimit = Math.Clamp(limit, 1, 20);
        string path =
            $"/agentlink/commands/poll?deviceId={Uri.EscapeDataString(deviceId)}&waitSeconds={clampedWait}&limit={clampedLimit}";

        using var request = CreateRequest(HttpMethod.Get, baseUrl, path, apiKey);
        try
        {
            using HttpResponseMessage response = await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
            string body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            int statusCode = (int)response.StatusCode;

            if (!response.IsSuccessStatusCode)
            {
                (AgentLinkErrorKind kind, string message, int? retryAfter) = MapHttpError(response, body, apiKey);
                return new AgentLinkLongPollResult(false, kind, message, [], [], statusCode, retryAfter);
            }

            AgentLinkLongPollResponseDto? dto = JsonSerializer.Deserialize<AgentLinkLongPollResponseDto>(body, JsonOptions);
            return new AgentLinkLongPollResult(
                IsSuccess: true,
                ErrorKind: AgentLinkErrorKind.None,
                Message: "Canale istantaneo connesso.",
                Commands: dto?.Commands ?? [],
                Replies: dto?.Replies ?? [],
                HttpStatusCode: statusCode,
                ScreenLeaseActive: dto?.ScreenLeaseActive ?? false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException)
        {
            string safeMessage = SecretRedactor.Redact(ex.Message, apiKey);
            return new AgentLinkLongPollResult(
                false,
                AgentLinkErrorKind.NetworkError,
                $"Errore di rete sul canale istantaneo AgentLink: {safeMessage}",
                [],
                []);
        }
    }

    public Task<AgentLinkOperationResult> PostRemoteCommandResultAsync(
        string baseUrl,
        string apiKey,
        string commandId,
        RemoteCommandResultPayload payload,
        CancellationToken cancellationToken = default)
    {
        string path = $"/agentlink/commands/{Uri.EscapeDataString(commandId.Trim())}/result";
        return PostJsonForResourceAsync(baseUrl, path, apiKey, payload, cancellationToken);
    }

    public Task<AgentLinkOperationResult> UploadPc2ScreenFrameAsync(
        string baseUrl,
        string apiKey,
        Pc2ScreenFrameUploadPayload payload,
        CancellationToken cancellationToken = default)
    {
        return PostJsonForResourceAsync(baseUrl, "/api/pc2/screen/frame", apiKey, payload, cancellationToken);
    }

    public Task<AgentLinkOperationResult> SendPc2TelemetryAsync(
        string baseUrl,
        string apiKey,
        Pc2TelemetryPayload payload,
        CancellationToken cancellationToken = default)
    {
        return PostJsonForResourceAsync(baseUrl, "/api/pc2/telemetry", apiKey, payload, cancellationToken);
    }

    private async Task<AgentLinkOperationResult> PostJsonForResourceAsync<TPayload>(
        string baseUrl,
        string relativePath,
        string apiKey,
        TPayload payload,
        CancellationToken cancellationToken)
    {
        using var request = CreateRequest(HttpMethod.Post, baseUrl, relativePath, apiKey);
        string json = JsonSerializer.Serialize(payload, JsonOptions);
        request.Content = new StringContent(json, Encoding.UTF8, "application/json");

        try
        {
            using HttpResponseMessage response = await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
            string body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            int statusCode = (int)response.StatusCode;

            if (!response.IsSuccessStatusCode)
            {
                (AgentLinkErrorKind kind, string message, int? retryAfter) = MapHttpError(response, body, apiKey);
                return new AgentLinkOperationResult(false, kind, message, statusCode, null, retryAfter);
            }

            string? resourceId = TryExtractId(body);
            return new AgentLinkOperationResult(
                IsSuccess: true,
                ErrorKind: AgentLinkErrorKind.None,
                Message: "Operazione AgentLink completata.",
                HttpStatusCode: statusCode,
                ResourceId: resourceId);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException)
        {
            string safeMessage = SecretRedactor.Redact(ex.Message, apiKey);
            return new AgentLinkOperationResult(
                false,
                AgentLinkErrorKind.NetworkError,
                $"Errore di rete verso il backend AgentLink: {safeMessage}");
        }
    }

    private static HttpRequestMessage CreateRequest(HttpMethod method, string baseUrl, string relativePath, string apiKey)
    {
        string normalizedBase = baseUrl.Trim().TrimEnd('/');
        var uri = new Uri($"{normalizedBase}{relativePath}", UriKind.Absolute);
        var request = new HttpRequestMessage(method, uri);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.TryAddWithoutValidation(ApiKeyHeaderName, apiKey.Trim());
        return request;
    }

    private static (AgentLinkErrorKind Kind, string Message, int? RetryAfterSeconds) MapHttpError(
        HttpResponseMessage response,
        string responseBody,
        string apiKey)
    {
        int statusCode = (int)response.StatusCode;
        (string? errorCode, string? serverMessage) = TryExtractError(responseBody);
        string safeServerMessage = SecretRedactor.Redact(serverMessage, apiKey);

        int? retryAfter = null;
        if (response.Headers.RetryAfter?.Delta is TimeSpan delta)
        {
            retryAfter = Math.Max(1, (int)Math.Ceiling(delta.TotalSeconds));
        }

        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            if (string.Equals(errorCode, "api_key_revoked", StringComparison.OrdinalIgnoreCase))
            {
                return (AgentLinkErrorKind.Revoked, "Chiave AgentLink revocata sul backend (401).", retryAfter);
            }

            return (AgentLinkErrorKind.Unauthorized, "Chiave AgentLink non valida o mancante (401).", retryAfter);
        }

        if (response.StatusCode == HttpStatusCode.Forbidden)
        {
            return (AgentLinkErrorKind.Forbidden, "Permessi insufficienti per la chiave AgentLink (403).", retryAfter);
        }

        if (response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            string retryText = retryAfter.HasValue ? $" Riprova tra {retryAfter.Value}s." : string.Empty;
            return (AgentLinkErrorKind.RateLimited, $"Rate limit backend raggiunto (429).{retryText}", retryAfter);
        }

        if (response.StatusCode == HttpStatusCode.BadRequest)
        {
            if (errorCode is "secret_rejected" or "cleartext_report_rejected" or "plaintext_or_secret_rejected")
            {
                return (AgentLinkErrorKind.SecretOrCleartextBlocked,
                    $"Payload rifiutato dal backend per sicurezza (400): {safeServerMessage}", retryAfter);
            }

            return (AgentLinkErrorKind.InvalidPayload,
                string.IsNullOrWhiteSpace(safeServerMessage)
                    ? "Richiesta rifiutata dal backend (400)."
                    : $"Richiesta rifiutata dal backend (400): {safeServerMessage}",
                retryAfter);
        }

        return (AgentLinkErrorKind.ServerError,
            string.IsNullOrWhiteSpace(safeServerMessage)
                ? $"Errore backend AgentLink (HTTP {statusCode})."
                : $"Errore backend AgentLink (HTTP {statusCode}): {safeServerMessage}",
            retryAfter);
    }

    private static (string? ErrorCode, string? Message) TryExtractError(string body)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return (null, null);
        }

        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return (null, null);
            }

            string? code = doc.RootElement.TryGetProperty("error", out JsonElement errEl) && errEl.ValueKind == JsonValueKind.String
                ? errEl.GetString()
                : null;
            string? msg = doc.RootElement.TryGetProperty("message", out JsonElement msgEl) && msgEl.ValueKind == JsonValueKind.String
                ? msgEl.GetString()
                : null;
            return (code, msg);
        }
        catch (JsonException)
        {
            return (null, null);
        }
    }

    private static string? TryExtractId(string body)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            if (doc.RootElement.TryGetProperty("id", out JsonElement idEl) && idEl.ValueKind == JsonValueKind.String)
            {
                return idEl.GetString();
            }

            if (doc.RootElement.TryGetProperty("revoked_key_id", out JsonElement revEl) && revEl.ValueKind == JsonValueKind.String)
            {
                return revEl.GetString();
            }

            return null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
