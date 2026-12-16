using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using GeminiForWindows.Core.Config;
using GeminiForWindows.Core.Security;

namespace GeminiForWindows.Core.Gemini;

public enum GeminiConnectionErrorKind
{
    None,
    MissingApiKey,
    Unauthorized,
    RateLimited,
    NetworkOrTimeout,
    ApiError
}

public sealed record GeminiConnectionResult(
    bool IsSuccess,
    string Model,
    string Message,
    GeminiConnectionErrorKind ErrorKind = GeminiConnectionErrorKind.None,
    int? HttpStatusCode = null,
    string? ReplyPreview = null);

/// <summary>
/// Minimal REST client for the Gemini Interactions API supporting free-tier connection checks.
/// </summary>
public sealed class GeminiClient(HttpClient httpClient)
{
    private static readonly Uri InteractionsEndpoint = new("https://generativelanguage.googleapis.com/v1beta/interactions");
    private readonly HttpClient _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));

    public async Task<GeminiConnectionResult> TestConnectionAsync(
        string? apiKey,
        string? model = null,
        CancellationToken cancellationToken = default)
    {
        string targetModel = string.IsNullOrWhiteSpace(model)
            ? GeminiApiKeyStore.DefaultFreeTierModel
            : model.Trim();

        if (string.IsNullOrWhiteSpace(apiKey))
        {
            return new GeminiConnectionResult(
                IsSuccess: false,
                Model: targetModel,
                Message: $"Chiave Gemini API non configurata. Imposta la variabile d'ambiente {GeminiApiKeyStore.ApiKeyEnvVar} oppure salva la chiave in DPAPI dall'applicazione.",
                ErrorKind: GeminiConnectionErrorKind.MissingApiKey);
        }

        string cleanKey = apiKey.Trim();
        string payload = JsonSerializer.Serialize(new
        {
            model = targetModel,
            input = "Reply only with OK.",
            store = false
        });

        using var request = new HttpRequestMessage(HttpMethod.Post, InteractionsEndpoint)
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json")
        };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.Add("x-goog-api-key", cleanKey);

        HttpResponseMessage response;
        try
        {
            response = await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new GeminiConnectionResult(
                IsSuccess: false,
                Model: targetModel,
                Message: "Timeout durante la connessione a Gemini API. Verifica la connessione di rete e riprova.",
                ErrorKind: GeminiConnectionErrorKind.NetworkOrTimeout);
        }
        catch (HttpRequestException ex)
        {
            string safeError = SecretRedactor.Redact(ex.Message, cleanKey);
            return new GeminiConnectionResult(
                IsSuccess: false,
                Model: targetModel,
                Message: $"Errore di rete verso Gemini API: {safeError}",
                ErrorKind: GeminiConnectionErrorKind.NetworkOrTimeout);
        }

        using (response)
        {
            int statusCode = (int)response.StatusCode;
            string body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

            if (response.IsSuccessStatusCode)
            {
                return ParseSuccessResponse(targetModel, statusCode, body, cleanKey);
            }

            if (IsUnauthorizedResponse(statusCode, body))
            {
                return new GeminiConnectionResult(
                    IsSuccess: false,
                    Model: targetModel,
                    Message: $"Autenticazione fallita (HTTP {statusCode}): chiave Gemini API non valida, revocata o non autorizzata. Verifica la chiave creata in Google AI Studio.",
                    ErrorKind: GeminiConnectionErrorKind.Unauthorized,
                    HttpStatusCode: statusCode);
            }

            if (statusCode == 429)
            {
                string retryHint = FormatRetryAfterHint(response.Headers.RetryAfter);
                return new GeminiConnectionResult(
                    IsSuccess: false,
                    Model: targetModel,
                    Message: $"Limite di richieste o quota free tier superato (HTTP 429). Attendi prima di riprovare o controlla i limiti su Google AI Studio.{retryHint}",
                    ErrorKind: GeminiConnectionErrorKind.RateLimited,
                    HttpStatusCode: statusCode);
            }

            string detail = ExtractErrorDetail(body, cleanKey);
            return new GeminiConnectionResult(
                IsSuccess: false,
                Model: targetModel,
                Message: $"Errore Gemini API (HTTP {statusCode}): {detail}",
                ErrorKind: GeminiConnectionErrorKind.ApiError,
                HttpStatusCode: statusCode);
        }
    }

    private static GeminiConnectionResult ParseSuccessResponse(
        string model,
        int statusCode,
        string body,
        string secret)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            string? reply = ExtractReplyText(doc.RootElement);
            string? safePreview = reply is null
                ? null
                : SecretRedactor.Redact(Truncate(reply, 80), secret);

            return new GeminiConnectionResult(
                IsSuccess: true,
                Model: model,
                Message: $"Connessione free tier riuscita (modello: {model}).",
                ErrorKind: GeminiConnectionErrorKind.None,
                HttpStatusCode: statusCode,
                ReplyPreview: safePreview);
        }
        catch (JsonException)
        {
            return new GeminiConnectionResult(
                IsSuccess: false,
                Model: model,
                Message: "Risposta non valida ricevuta da Gemini API (JSON malformato).",
                ErrorKind: GeminiConnectionErrorKind.ApiError,
                HttpStatusCode: statusCode);
        }
    }

    private static bool IsUnauthorizedResponse(int statusCode, string body) =>
        statusCode is 401 or 403 ||
        (statusCode == 400 &&
         (body.Contains("API_KEY_INVALID", StringComparison.OrdinalIgnoreCase) ||
          body.Contains("API key not valid", StringComparison.OrdinalIgnoreCase)));

    private static string FormatRetryAfterHint(RetryConditionHeaderValue? retryAfter)
    {
        if (retryAfter?.Delta is TimeSpan delta && delta.TotalSeconds > 0)
        {
            return $" Riprova tra {(int)Math.Ceiling(delta.TotalSeconds)}s.";
        }

        return string.Empty;
    }

    private static string ExtractErrorDetail(string body, string secret)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return "nessun dettaglio restituito dal server.";
        }

        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("error", out JsonElement errorObj) &&
                errorObj.ValueKind == JsonValueKind.Object &&
                errorObj.TryGetProperty("message", out JsonElement msgProp) &&
                msgProp.ValueKind == JsonValueKind.String)
            {
                string? msg = msgProp.GetString();
                if (!string.IsNullOrWhiteSpace(msg))
                {
                    return SecretRedactor.Redact(Truncate(msg, 160), secret);
                }
            }
        }
        catch (JsonException)
        {
            // Fall back to truncated raw body when error payload is not JSON.
        }

        return SecretRedactor.Redact(Truncate(body.Trim(), 160), secret);
    }

    private static string? ExtractReplyText(JsonElement root)
    {
        var parts = new List<string>();
        CollectTextFromArrayProperty(root, "outputs", parts);

        if (parts.Count == 0 &&
            root.TryGetProperty("steps", out JsonElement steps) &&
            steps.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement step in steps.EnumerateArray())
            {
                CollectTextFromArrayProperty(step, "outputs", parts);
                CollectTextFromArrayProperty(step, "content", parts);
            }
        }

        return parts.Count == 0 ? null : string.Join(" ", parts).Trim();
    }

    private static void CollectTextFromArrayProperty(JsonElement container, string propertyName, List<string> parts)
    {
        if (!container.TryGetProperty(propertyName, out JsonElement array) ||
            array.ValueKind != JsonValueKind.Array)
        {
            return;
        }

        foreach (JsonElement item in array.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.Object &&
                item.TryGetProperty("text", out JsonElement textProp) &&
                textProp.ValueKind == JsonValueKind.String)
            {
                string? text = textProp.GetString();
                if (!string.IsNullOrWhiteSpace(text))
                {
                    parts.Add(text.Trim());
                }
            }
        }
    }

    private static string Truncate(string value, int maxLength) =>
        value.Length <= maxLength ? value : string.Concat(value.AsSpan(0, maxLength), "...");
}

