using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using GeminiForWindows.Core.Security;

namespace GeminiForWindows.Core.Sync;

/// <summary>
/// Uploads and downloads encrypted report blobs via GitHub REST Contents API with:
/// - Fine-grained PAT in Authorization header (never in URI, always redacted from errors)
/// - Existing SHA lookup and automatic 409/422 conflict resolution
/// - Exponential backoff retry for transient network / 429 / 5xx errors
/// </summary>
public sealed class GitHubContentsSyncTransport : IReportSyncTransport
{
    public const string DefaultApiBaseUrl = "https://api.github.com";
    public const string ApiVersionHeaderValue = "2022-11-28";

    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private readonly HttpClient _httpClient;
    private readonly string _apiBaseUrl;
    private readonly int _maxTransientRetries;
    private readonly int _maxConflictRetries;
    private readonly TimeSpan _baseRetryDelay;
    private readonly Func<TimeSpan, CancellationToken, Task> _delayAsync;

    public GitHubContentsSyncTransport(
        HttpClient httpClient,
        string apiBaseUrl = DefaultApiBaseUrl,
        int maxTransientRetries = 3,
        int maxConflictRetries = 3,
        TimeSpan? baseRetryDelay = null,
        Func<TimeSpan, CancellationToken, Task>? delayAsync = null)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _apiBaseUrl = string.IsNullOrWhiteSpace(apiBaseUrl)
            ? DefaultApiBaseUrl
            : apiBaseUrl.TrimEnd('/');
        _maxTransientRetries = Math.Clamp(maxTransientRetries, 0, 8);
        _maxConflictRetries = Math.Clamp(maxConflictRetries, 0, 8);
        _baseRetryDelay = baseRetryDelay ?? TimeSpan.FromMilliseconds(400);
        _delayAsync = delayAsync ?? ((delay, ct) => Task.Delay(delay, ct));
    }

    public async Task<RemoteFileReadResult> GetFileAsync(
        SyncRemoteTarget target,
        string remotePath,
        CancellationToken cancellationToken = default)
    {
        ValidateTargetAndPath(target, remotePath);
        string url = BuildContentsUrl(target.Owner, target.Repository, remotePath, target.Branch);

        int attempt = 0;
        while (true)
        {
            attempt++;
            try
            {
                using HttpRequestMessage request = CreateRequest(HttpMethod.Get, url, target.AccessToken);
                using HttpResponseMessage response = await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
                int statusCode = (int)response.StatusCode;

                if (response.StatusCode == HttpStatusCode.NotFound)
                {
                    return new RemoteFileReadResult(
                        IsSuccess: true,
                        Exists: false,
                        ContentBytes: null,
                        Sha: null,
                        HttpStatusCode: statusCode,
                        ErrorCode: "NotFound");
                }

                string body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

                if (response.IsSuccessStatusCode)
                {
                    GitHubContentsGetResponse? parsed = JsonSerializer.Deserialize<GitHubContentsGetResponse>(body);
                    if (parsed is null || string.IsNullOrWhiteSpace(parsed.Content))
                    {
                        return new RemoteFileReadResult(
                            IsSuccess: false,
                            Exists: true,
                            ContentBytes: null,
                            Sha: parsed?.Sha,
                            HttpStatusCode: statusCode,
                            ErrorCode: "InvalidRemotePayload",
                            ErrorMessage: "Risposta GitHub Contents API priva di contenuto.");
                    }

                    byte[] decoded = DecodeGitHubBase64(parsed.Content);
                    return new RemoteFileReadResult(
                        IsSuccess: true,
                        Exists: true,
                        ContentBytes: decoded,
                        Sha: parsed.Sha,
                        HttpStatusCode: statusCode,
                        ErrorCode: "OK");
                }

                if (IsTransientStatus(response.StatusCode) && attempt <= _maxTransientRetries)
                {
                    await DelayBackoffAsync(attempt, response, cancellationToken).ConfigureAwait(false);
                    continue;
                }

                string safeError = BuildSafeHttpError(statusCode, body, target.AccessToken);
                return new RemoteFileReadResult(
                    IsSuccess: false,
                    Exists: false,
                    ContentBytes: null,
                    Sha: null,
                    HttpStatusCode: statusCode,
                    ErrorCode: ClassifyHttpErrorCode(response.StatusCode),
                    ErrorMessage: safeError);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                if (attempt <= _maxTransientRetries)
                {
                    await DelayBackoffAsync(attempt, response: null, cancellationToken).ConfigureAwait(false);
                    continue;
                }

                string safeDetail = SecretRedactor.Redact(ex.Message, target.AccessToken);
                return new RemoteFileReadResult(
                    IsSuccess: false,
                    Exists: false,
                    ContentBytes: null,
                    Sha: null,
                    HttpStatusCode: null,
                    ErrorCode: ex is TaskCanceledException ? "Timeout" : "NetworkError",
                    ErrorMessage: $"Errore di rete durante la lettura da GitHub: {safeDetail}");
            }
        }
    }

    public async Task<RemoteFileWriteResult> PutFileAsync(
        SyncRemoteTarget target,
        string remotePath,
        byte[] contentBytes,
        string commitMessage,
        CancellationToken cancellationToken = default)
    {
        ValidateTargetAndPath(target, remotePath);
        ArgumentNullException.ThrowIfNull(contentBytes);

        string safeMessage = string.IsNullOrWhiteSpace(commitMessage)
            ? "chore: sync encrypted report"
            : commitMessage.Trim();
        string url = BuildContentsUrl(target.Owner, target.Repository, remotePath, branch: null);
        string contentBase64 = Convert.ToBase64String(contentBytes);

        int totalAttempts = 0;
        int conflictRetries = 0;
        int transientRetries = 0;
        string? currentSha = null;
        bool needShaLookup = true;

        while (true)
        {
            if (needShaLookup)
            {
                RemoteFileReadResult existing = await GetFileAsync(target, remotePath, cancellationToken).ConfigureAwait(false);
                if (!existing.IsSuccess)
                {
                    return new RemoteFileWriteResult(
                        IsSuccess: false,
                        NewSha: null,
                        HttpStatusCode: existing.HttpStatusCode,
                        Attempts: totalAttempts,
                        ErrorCode: existing.ErrorCode,
                        ErrorMessage: existing.ErrorMessage);
                }

                currentSha = existing.Exists ? existing.Sha : null;
                needShaLookup = false;
            }

            totalAttempts++;
            var payload = new GitHubContentsPutRequest(
                Message: safeMessage,
                Content: contentBase64,
                Branch: target.Branch,
                Sha: currentSha);
            string payloadJson = JsonSerializer.Serialize(payload, WriteOptions);

            try
            {
                using HttpRequestMessage request = CreateRequest(HttpMethod.Put, url, target.AccessToken);
                request.Content = new StringContent(payloadJson, Encoding.UTF8, "application/json");
                using HttpResponseMessage response = await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
                int statusCode = (int)response.StatusCode;
                string body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

                if (response.IsSuccessStatusCode)
                {
                    string? newSha = TryExtractCommitContentSha(body);
                    return new RemoteFileWriteResult(
                        IsSuccess: true,
                        NewSha: newSha,
                        HttpStatusCode: statusCode,
                        Attempts: totalAttempts,
                        ErrorCode: "OK");
                }

                if (IsShaConflict(response.StatusCode, body) && conflictRetries < _maxConflictRetries)
                {
                    conflictRetries++;
                    needShaLookup = true;
                    await DelayBackoffAsync(conflictRetries, response, cancellationToken).ConfigureAwait(false);
                    continue;
                }

                if (IsTransientStatus(response.StatusCode) && transientRetries < _maxTransientRetries)
                {
                    transientRetries++;
                    await DelayBackoffAsync(transientRetries, response, cancellationToken).ConfigureAwait(false);
                    continue;
                }

                string safeError = BuildSafeHttpError(statusCode, body, target.AccessToken);
                return new RemoteFileWriteResult(
                    IsSuccess: false,
                    NewSha: null,
                    HttpStatusCode: statusCode,
                    Attempts: totalAttempts,
                    ErrorCode: ClassifyHttpErrorCode(response.StatusCode),
                    ErrorMessage: safeError);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                if (transientRetries < _maxTransientRetries)
                {
                    transientRetries++;
                    await DelayBackoffAsync(transientRetries, response: null, cancellationToken).ConfigureAwait(false);
                    continue;
                }

                string safeDetail = SecretRedactor.Redact(ex.Message, target.AccessToken);
                return new RemoteFileWriteResult(
                    IsSuccess: false,
                    NewSha: null,
                    HttpStatusCode: null,
                    Attempts: totalAttempts,
                    ErrorCode: ex is TaskCanceledException ? "Timeout" : "NetworkError",
                    ErrorMessage: $"Errore di rete durante l'upload su GitHub: {safeDetail}");
            }
        }
    }

    private static void ValidateTargetAndPath(SyncRemoteTarget target, string remotePath)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (string.IsNullOrWhiteSpace(target.Owner) || string.IsNullOrWhiteSpace(target.Repository))
        {
            throw new ArgumentException("Owner e repository GitHub sono obbligatori.", nameof(target));
        }

        if (string.IsNullOrWhiteSpace(target.AccessToken))
        {
            throw new ArgumentException("Token GitHub obbligatorio.", nameof(target));
        }

        if (string.IsNullOrWhiteSpace(remotePath) || remotePath.Contains("..", StringComparison.Ordinal))
        {
            throw new ArgumentException("Percorso remoto non valido.", nameof(remotePath));
        }
    }

    private string BuildContentsUrl(string owner, string repo, string remotePath, string? branch)
    {
        string encodedPath = string.Join(
            '/',
            remotePath
                .Trim('/')
                .Split('/', StringSplitOptions.RemoveEmptyEntries)
                .Select(Uri.EscapeDataString));

        string url = $"{_apiBaseUrl}/repos/{Uri.EscapeDataString(owner.Trim())}/{Uri.EscapeDataString(repo.Trim())}/contents/{encodedPath}";
        if (!string.IsNullOrWhiteSpace(branch))
        {
            url += $"?ref={Uri.EscapeDataString(branch.Trim())}";
        }

        return url;
    }

    private static HttpRequestMessage CreateRequest(HttpMethod method, string url, string accessToken)
    {
        var request = new HttpRequestMessage(method, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken.Trim());
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        request.Headers.Add("X-GitHub-Api-Version", ApiVersionHeaderValue);
        request.Headers.UserAgent.Add(new ProductInfoHeaderValue("GeminiForWindows", AppInfo.Version));
        return request;
    }

    private static bool IsTransientStatus(HttpStatusCode statusCode) =>
        statusCode is HttpStatusCode.TooManyRequests
            or HttpStatusCode.InternalServerError
            or HttpStatusCode.BadGateway
            or HttpStatusCode.ServiceUnavailable
            or HttpStatusCode.GatewayTimeout;

    private static bool IsShaConflict(HttpStatusCode statusCode, string responseBody)
    {
        if (statusCode == HttpStatusCode.Conflict)
        {
            return true;
        }

        if (statusCode == HttpStatusCode.UnprocessableEntity &&
            !string.IsNullOrWhiteSpace(responseBody) &&
            responseBody.Contains("sha", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return false;
    }

    private static string ClassifyHttpErrorCode(HttpStatusCode statusCode) => statusCode switch
    {
        HttpStatusCode.Unauthorized => "Unauthorized",
        HttpStatusCode.Forbidden => "Forbidden",
        HttpStatusCode.NotFound => "NotFound",
        HttpStatusCode.Conflict => "Conflict",
        HttpStatusCode.TooManyRequests => "RateLimited",
        >= HttpStatusCode.InternalServerError => "ServerError",
        _ => $"Http{(int)statusCode}"
    };

    private static string BuildSafeHttpError(int statusCode, string rawBody, string accessToken)
    {
        string excerpt = string.Empty;
        if (!string.IsNullOrWhiteSpace(rawBody))
        {
            try
            {
                using JsonDocument doc = JsonDocument.Parse(rawBody);
                if (doc.RootElement.TryGetProperty("message", out JsonElement msgEl) &&
                    msgEl.ValueKind == JsonValueKind.String)
                {
                    excerpt = msgEl.GetString() ?? string.Empty;
                }
            }
            catch (JsonException)
            {
                excerpt = rawBody;
            }
        }

        string redacted = SecretRedactor.Redact(excerpt, accessToken).Trim();
        if (redacted.Length > 200)
        {
            redacted = redacted[..200] + "...";
        }

        return string.IsNullOrWhiteSpace(redacted)
            ? $"GitHub API ha risposto HTTP {statusCode}."
            : $"GitHub API HTTP {statusCode}: {redacted}";
    }

    private async Task DelayBackoffAsync(int attempt, HttpResponseMessage? response, CancellationToken cancellationToken)
    {
        TimeSpan delay = TimeSpan.FromMilliseconds(_baseRetryDelay.TotalMilliseconds * Math.Pow(2, Math.Max(0, attempt - 1)));
        if (response?.Headers.RetryAfter?.Delta is TimeSpan retryDelta && retryDelta > TimeSpan.Zero)
        {
            delay = retryDelta > TimeSpan.FromSeconds(10) ? TimeSpan.FromSeconds(10) : retryDelta;
        }

        await _delayAsync(delay, cancellationToken).ConfigureAwait(false);
    }

    private static byte[] DecodeGitHubBase64(string base64WithNewlines)
    {
        var sb = new StringBuilder(base64WithNewlines.Length);
        foreach (char c in base64WithNewlines)
        {
            if (!char.IsWhiteSpace(c))
            {
                sb.Append(c);
            }
        }

        return Convert.FromBase64String(sb.ToString());
    }

    private static string? TryExtractCommitContentSha(string body)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return null;
        }

        try
        {
            using JsonDocument doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("content", out JsonElement contentEl) &&
                contentEl.ValueKind == JsonValueKind.Object &&
                contentEl.TryGetProperty("sha", out JsonElement shaEl) &&
                shaEl.ValueKind == JsonValueKind.String)
            {
                return shaEl.GetString();
            }
        }
        catch (JsonException)
        {
            // Ignore non-JSON response bodies.
        }

        return null;
    }

    private sealed record GitHubContentsGetResponse(
        [property: JsonPropertyName("sha")] string? Sha,
        [property: JsonPropertyName("content")] string? Content);

    private sealed record GitHubContentsPutRequest(
        [property: JsonPropertyName("message")] string Message,
        [property: JsonPropertyName("content")] string Content,
        [property: JsonPropertyName("branch")] string Branch,
        [property: JsonPropertyName("sha")] string? Sha);
}
