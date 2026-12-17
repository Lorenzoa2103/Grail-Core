using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Grail.Core.Config;
using Grail.Core.Gemini;
using Grail.Core.Security;
using Grail.Core.Tools;

namespace Grail.Core.Groq;

/// <summary>
/// Minimal REST client for Groq's OpenAI-compatible Chat Completions API supporting connection tests,
/// text chat, and function calling. Never logs or leaks API keys.
/// </summary>
public sealed class GroqClient(HttpClient httpClient, Uri? endpoint = null)
{
    public static readonly Uri DefaultEndpoint = new("https://api.groq.com/openai/v1/chat/completions");

    private static readonly JsonElement EmptyArguments = ParseEmptyObject();
    private readonly HttpClient _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
    private readonly Uri _endpoint = endpoint ?? DefaultEndpoint;

    public async Task<GeminiConnectionResult> TestConnectionAsync(
        string? apiKey,
        string? model = null,
        CancellationToken cancellationToken = default)
    {
        string targetModel = string.IsNullOrWhiteSpace(model) ? GroqApiKeyStore.DefaultModel : model.Trim();
        object[] messages =
        [
            new { role = "user", content = "Reply only with OK." }
        ];

        GeminiChatResult result = await SendChatCompletionsAsync(
            apiKey,
            messages,
            targetModel,
            tools: null,
            maxTokens: 16,
            cancellationToken).ConfigureAwait(false);

        string? preview = result.ReplyText is null ? null : Truncate(result.ReplyText, 80);
        string message = result.IsSuccess
            ? $"Connessione Groq riuscita (modello: {targetModel})."
            : result.Message;

        return new GeminiConnectionResult(
            IsSuccess: result.IsSuccess,
            Model: targetModel,
            Message: message,
            ErrorKind: result.ErrorKind,
            HttpStatusCode: result.HttpStatusCode,
            ReplyPreview: preview);
    }

    public async Task<GeminiChatResult> SendChatCompletionsAsync(
        string? apiKey,
        IReadOnlyList<object> messages,
        string? model = null,
        IReadOnlyList<ToolDefinition>? tools = null,
        int? maxTokens = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(messages);

        string targetModel = string.IsNullOrWhiteSpace(model)
            ? GroqApiKeyStore.DefaultModel
            : model.Trim();

        if (string.IsNullOrWhiteSpace(apiKey))
        {
            return new GeminiChatResult(
                IsSuccess: false,
                Model: targetModel,
                Message: $"Chiave Groq API non configurata. Inseriscila nelle Impostazioni guidate oppure imposta {GroqApiKeyStore.ApiKeyEnvVar}.",
                ErrorKind: GeminiConnectionErrorKind.MissingApiKey);
        }

        string cleanKey = apiKey.Trim();
        var bodyMap = new Dictionary<string, object>
        {
            ["model"] = targetModel,
            ["messages"] = messages
        };

        if (maxTokens.HasValue && maxTokens.Value > 0)
        {
            bodyMap["max_tokens"] = maxTokens.Value;
        }

        if (tools is { Count: > 0 })
        {
            bodyMap["tools"] = tools.Select(t => new
            {
                type = "function",
                function = new
                {
                    name = t.Name,
                    description = t.Description,
                    parameters = t.ParametersSchema
                }
            }).ToArray();
            bodyMap["tool_choice"] = "auto";
        }

        string payload = JsonSerializer.Serialize(bodyMap);

        using var request = new HttpRequestMessage(HttpMethod.Post, _endpoint)
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json")
        };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", cleanKey);

        HttpResponseMessage response;
        try
        {
            response = await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new GeminiChatResult(
                IsSuccess: false,
                Model: targetModel,
                Message: "Timeout durante la connessione a Groq.",
                ErrorKind: GeminiConnectionErrorKind.NetworkOrTimeout);
        }
        catch (HttpRequestException ex)
        {
            string safeError = SecretRedactor.Redact(ex.Message, cleanKey);
            return new GeminiChatResult(
                IsSuccess: false,
                Model: targetModel,
                Message: $"Errore di rete verso Groq: {safeError}",
                ErrorKind: GeminiConnectionErrorKind.NetworkOrTimeout);
        }

        using (response)
        {
            int statusCode = (int)response.StatusCode;
            string body;
            try
            {
                body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return new GeminiChatResult(
                    IsSuccess: false,
                    Model: targetModel,
                    Message: "Timeout durante la lettura della risposta da Groq.",
                    ErrorKind: GeminiConnectionErrorKind.NetworkOrTimeout);
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException)
            {
                string safeError = SecretRedactor.Redact(ex.Message, cleanKey);
                return new GeminiChatResult(
                    IsSuccess: false,
                    Model: targetModel,
                    Message: $"Errore di rete durante la lettura da Groq: {safeError}",
                    ErrorKind: GeminiConnectionErrorKind.NetworkOrTimeout);
            }

            if (response.IsSuccessStatusCode)
            {
                return ParseSuccessResponse(targetModel, statusCode, body, cleanKey);
            }

            if (statusCode is 401 or 403)
            {
                return new GeminiChatResult(
                    IsSuccess: false,
                    Model: targetModel,
                    Message: $"Chiave Groq non valida o non autorizzata (HTTP {statusCode}). Controllala nelle Impostazioni guidate.",
                    ErrorKind: GeminiConnectionErrorKind.Unauthorized,
                    HttpStatusCode: statusCode);
            }

            if (statusCode == 429 || statusCode == 413 || (statusCode is 400 or 422 && IsQuotaOrTooLargeBody(body)))
            {
                string retryHint = FormatRetryAfter(response);
                return new GeminiChatResult(
                    IsSuccess: false,
                    Model: targetModel,
                    Message: $"Quota Groq temporaneamente esaurita o richiesta oltre il limite (HTTP {statusCode}{retryHint}).",
                    ErrorKind: GeminiConnectionErrorKind.RateLimited,
                    HttpStatusCode: statusCode);
            }

            string detail = ExtractErrorMessage(body, cleanKey);
            string suffix = string.IsNullOrWhiteSpace(detail) ? string.Empty : $" Dettaglio: {detail}";
            if (statusCode is 400 or 422)
            {
                return new GeminiChatResult(
                    IsSuccess: false,
                    Model: targetModel,
                    Message: $"Richiesta non valida per Groq (HTTP {statusCode}).{suffix}",
                    ErrorKind: GeminiConnectionErrorKind.InvalidRequest,
                    HttpStatusCode: statusCode);
            }

            if (statusCode is >= 500 and <= 599)
            {
                return new GeminiChatResult(
                    IsSuccess: false,
                    Model: targetModel,
                    Message: $"Errore temporaneo del server Groq (HTTP {statusCode}).{suffix}",
                    ErrorKind: GeminiConnectionErrorKind.ServerError,
                    HttpStatusCode: statusCode);
            }

            return new GeminiChatResult(
                IsSuccess: false,
                Model: targetModel,
                Message: $"Errore Groq (HTTP {statusCode}).{suffix}",
                ErrorKind: GeminiConnectionErrorKind.ApiError,
                HttpStatusCode: statusCode);
        }
    }

    private static GeminiChatResult ParseSuccessResponse(
        string targetModel,
        int statusCode,
        string body,
        string cleanKey)
    {
        try
        {
            using JsonDocument doc = JsonDocument.Parse(body);
            JsonElement root = doc.RootElement;

            string resolvedModel = root.TryGetProperty("model", out JsonElement modelProp) &&
                                   modelProp.ValueKind == JsonValueKind.String &&
                                   !string.IsNullOrWhiteSpace(modelProp.GetString())
                ? modelProp.GetString()!.Trim()
                : targetModel;

            string? replyText = null;
            List<GeminiFunctionCall>? functionCalls = null;

            if (root.TryGetProperty("choices", out JsonElement choices) &&
                choices.ValueKind == JsonValueKind.Array &&
                choices.GetArrayLength() > 0)
            {
                JsonElement firstChoice = choices[0];
                if (firstChoice.TryGetProperty("message", out JsonElement message))
                {
                    if (message.TryGetProperty("content", out JsonElement contentProp) &&
                        contentProp.ValueKind == JsonValueKind.String)
                    {
                        string? rawText = contentProp.GetString();
                        if (!string.IsNullOrWhiteSpace(rawText))
                        {
                            replyText = SecretRedactor.Redact(rawText.Trim(), cleanKey);
                        }
                    }

                    if (message.TryGetProperty("tool_calls", out JsonElement toolCallsProp) &&
                        toolCallsProp.ValueKind == JsonValueKind.Array)
                    {
                        foreach (JsonElement tc in toolCallsProp.EnumerateArray())
                        {
                            if (!tc.TryGetProperty("function", out JsonElement fn) || fn.ValueKind != JsonValueKind.Object)
                            {
                                continue;
                            }

                            string? fnName = fn.TryGetProperty("name", out JsonElement nameProp) && nameProp.ValueKind == JsonValueKind.String
                                ? nameProp.GetString()?.Trim()
                                : null;
                            if (string.IsNullOrWhiteSpace(fnName))
                            {
                                continue;
                            }

                            string callId = tc.TryGetProperty("id", out JsonElement idProp) && idProp.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(idProp.GetString())
                                ? idProp.GetString()!.Trim()
                                : "call_" + Guid.NewGuid().ToString("N")[..12];

                            JsonElement argsElement = ParseToolArguments(fn);
                            functionCalls ??= [];
                            functionCalls.Add(new GeminiFunctionCall(callId, fnName, argsElement));
                        }
                    }
                }
            }

            if (string.IsNullOrWhiteSpace(replyText) && functionCalls is not { Count: > 0 })
            {
                return new GeminiChatResult(
                    IsSuccess: false,
                    Model: resolvedModel,
                    Message: "Groq ha restituito una risposta vuota.",
                    ErrorKind: GeminiConnectionErrorKind.EmptyOrMalformedResponse,
                    HttpStatusCode: statusCode);
            }

            return new GeminiChatResult(
                IsSuccess: true,
                Model: resolvedModel,
                Message: $"Risposta ricevuta da Groq ({resolvedModel}).",
                ErrorKind: GeminiConnectionErrorKind.None,
                HttpStatusCode: statusCode,
                ReplyText: replyText,
                FunctionCalls: functionCalls);
        }
        catch (JsonException)
        {
            return new GeminiChatResult(
                IsSuccess: false,
                Model: targetModel,
                Message: "Risposta Groq non valida o non interpretabile.",
                ErrorKind: GeminiConnectionErrorKind.EmptyOrMalformedResponse,
                HttpStatusCode: statusCode);
        }
    }

    private static bool IsQuotaOrTooLargeBody(string body) =>
        body.Contains("rate_limit", StringComparison.OrdinalIgnoreCase) ||
        body.Contains("rate limit", StringComparison.OrdinalIgnoreCase) ||
        body.Contains("tokens per minute", StringComparison.OrdinalIgnoreCase) ||
        body.Contains("too many tokens", StringComparison.OrdinalIgnoreCase) ||
        body.Contains("request too large", StringComparison.OrdinalIgnoreCase) ||
        body.Contains("quota", StringComparison.OrdinalIgnoreCase);

    private static JsonElement ParseToolArguments(JsonElement functionObj)
    {
        if (!functionObj.TryGetProperty("arguments", out JsonElement argsProp))
        {
            return EmptyArguments;
        }

        if (argsProp.ValueKind == JsonValueKind.Object)
        {
            return argsProp.Clone();
        }

        if (argsProp.ValueKind == JsonValueKind.String)
        {
            string? raw = argsProp.GetString();
            if (string.IsNullOrWhiteSpace(raw))
            {
                return EmptyArguments;
            }

            try
            {
                using JsonDocument parsed = JsonDocument.Parse(raw);
                return parsed.RootElement.ValueKind == JsonValueKind.Object
                    ? parsed.RootElement.Clone()
                    : EmptyArguments;
            }
            catch (JsonException)
            {
                return EmptyArguments;
            }
        }

        return EmptyArguments;
    }

    private static string ExtractErrorMessage(string body, string cleanKey)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return string.Empty;
        }

        try
        {
            using JsonDocument doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("error", out JsonElement err) &&
                err.ValueKind == JsonValueKind.Object &&
                err.TryGetProperty("message", out JsonElement msg) &&
                msg.ValueKind == JsonValueKind.String)
            {
                return Truncate(SecretRedactor.Redact(msg.GetString() ?? string.Empty, cleanKey), 180);
            }
        }
        catch (JsonException)
        {
            // Fall back to redacted snippet.
        }

        return Truncate(SecretRedactor.Redact(body.Trim(), cleanKey), 180);
    }

    private static string FormatRetryAfter(HttpResponseMessage response)
    {
        if (response.Headers.RetryAfter?.Delta is TimeSpan delta)
        {
            int seconds = Math.Max(1, (int)Math.Ceiling(delta.TotalSeconds));
            return $", riprova tra {seconds.ToString(CultureInfo.InvariantCulture)}s";
        }

        return string.Empty;
    }

    private static string Truncate(string value, int maxLength)
    {
        string normalized = value.Trim();
        return normalized.Length <= maxLength ? normalized : normalized[..maxLength] + "...";
    }

    private static JsonElement ParseEmptyObject()
    {
        using JsonDocument doc = JsonDocument.Parse("{}");
        return doc.RootElement.Clone();
    }
}

