using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Grail.Core.Gemini;
using Grail.Core.Security;
using Grail.Core.Tools;

namespace Grail.Core.Brain;

/// <summary>
/// Generic REST client for OpenAI-compatible Chat Completions endpoints
/// (OpenRouter, Groq, Qwen/DashScope, DeepSeek, local Ollama, and other custom providers).
/// Never logs or leaks API keys.
/// </summary>
public sealed class OpenAiCompatibleClient(HttpClient httpClient)
{
    private static readonly JsonElement EmptyArguments = ParseEmptyObject();
    private readonly HttpClient _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));

    public async Task<GeminiConnectionResult> TestConnectionAsync(
        Uri endpoint,
        string providerDisplayName,
        string? apiKey,
        string model,
        bool requireApiKey = true,
        IReadOnlyDictionary<string, string>? extraHeaders = null,
        CancellationToken cancellationToken = default)
    {
        object[] messages = [new { role = "user", content = "Reply only with OK." }];
        GeminiChatResult result = await SendChatCompletionsAsync(
            endpoint,
            providerDisplayName,
            apiKey,
            messages,
            model,
            tools: null,
            maxTokens: 16,
            requireApiKey: requireApiKey,
            extraHeaders: extraHeaders,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        string? preview = result.ReplyText is null ? null : Truncate(result.ReplyText, 80);
        string message = result.IsSuccess
            ? $"Connessione {providerDisplayName} riuscita (modello: {model})."
            : result.Message;

        return new GeminiConnectionResult(
            IsSuccess: result.IsSuccess,
            Model: model,
            Message: message,
            ErrorKind: result.ErrorKind,
            HttpStatusCode: result.HttpStatusCode,
            ReplyPreview: preview);
    }

    public async Task<GeminiChatResult> SendChatCompletionsAsync(
        Uri endpoint,
        string providerDisplayName,
        string? apiKey,
        IReadOnlyList<object> messages,
        string model,
        IReadOnlyList<ToolDefinition>? tools = null,
        int? maxTokens = null,
        bool requireApiKey = true,
        IReadOnlyDictionary<string, string>? extraHeaders = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        ArgumentNullException.ThrowIfNull(messages);

        string provider = string.IsNullOrWhiteSpace(providerDisplayName) ? "Provider AI" : providerDisplayName.Trim();
        string targetModel = (model ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(targetModel))
        {
            return new GeminiChatResult(
                IsSuccess: false,
                Model: string.Empty,
                Message: $"Modello mancante per {provider}. Impostalo nelle Impostazioni guidate.",
                ErrorKind: GeminiConnectionErrorKind.InvalidRequest);
        }

        string? cleanKey = string.IsNullOrWhiteSpace(apiKey) ? null : apiKey.Trim();
        if (requireApiKey && cleanKey is null)
        {
            return new GeminiChatResult(
                IsSuccess: false,
                Model: targetModel,
                Message: $"Chiave {provider} non configurata. Inseriscila nelle Impostazioni guidate.",
                ErrorKind: GeminiConnectionErrorKind.MissingApiKey);
        }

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

        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json")
        };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        if (cleanKey is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", cleanKey);
        }

        if (extraHeaders is not null)
        {
            foreach (KeyValuePair<string, string> header in extraHeaders)
            {
                if (!string.IsNullOrWhiteSpace(header.Key) && !string.IsNullOrWhiteSpace(header.Value))
                {
                    request.Headers.TryAddWithoutValidation(header.Key, header.Value);
                }
            }
        }

        HttpResponseMessage response;
        try
        {
            response = await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new GeminiChatResult(
                false, targetModel, $"Timeout durante la connessione a {provider}.", GeminiConnectionErrorKind.NetworkOrTimeout);
        }
        catch (HttpRequestException ex)
        {
            string safeError = SecretRedactor.Redact(ex.Message, cleanKey);
            return new GeminiChatResult(
                false, targetModel, $"Impossibile contattare {provider}: {safeError}", GeminiConnectionErrorKind.NetworkOrTimeout);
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
                    false, targetModel, $"Timeout durante la lettura della risposta da {provider}.", GeminiConnectionErrorKind.NetworkOrTimeout);
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException)
            {
                string safeError = SecretRedactor.Redact(ex.Message, cleanKey);
                return new GeminiChatResult(
                    false, targetModel, $"Errore di rete durante la lettura da {provider}: {safeError}", GeminiConnectionErrorKind.NetworkOrTimeout);
            }

            if (response.IsSuccessStatusCode)
            {
                return ParseSuccessResponse(provider, targetModel, statusCode, body, cleanKey);
            }

            if (statusCode is 401 or 403)
            {
                return new GeminiChatResult(
                    false, targetModel,
                    $"Chiave {provider} non valida o non autorizzata (HTTP {statusCode}). Controllala nelle Impostazioni guidate.",
                    GeminiConnectionErrorKind.Unauthorized, statusCode);
            }

            if (statusCode is 429 or 413 || (statusCode is 400 or 422 && IsQuotaOrTooLargeBody(body)))
            {
                string retryHint = FormatRetryAfter(response);
                return new GeminiChatResult(
                    false, targetModel,
                    $"Quota {provider} temporaneamente esaurita o richiesta oltre il limite (HTTP {statusCode}{retryHint}).",
                    GeminiConnectionErrorKind.RateLimited, statusCode);
            }

            string detail = ExtractErrorMessage(body, cleanKey);
            string suffix = string.IsNullOrWhiteSpace(detail) ? string.Empty : $" Dettaglio: {detail}";
            if (statusCode is 400 or 422)
            {
                return new GeminiChatResult(
                    false, targetModel,
                    $"Richiesta non valida per {provider} (HTTP {statusCode}).{suffix}",
                    GeminiConnectionErrorKind.InvalidRequest, statusCode);
            }

            if (statusCode is >= 500 and <= 599)
            {
                return new GeminiChatResult(
                    false, targetModel,
                    $"Errore temporaneo del server {provider} (HTTP {statusCode}).{suffix}",
                    GeminiConnectionErrorKind.ServerError, statusCode);
            }

            return new GeminiChatResult(
                false, targetModel,
                $"Errore {provider} (HTTP {statusCode}).{suffix}",
                GeminiConnectionErrorKind.ApiError, statusCode);
        }
    }

    private static GeminiChatResult ParseSuccessResponse(
        string provider,
        string targetModel,
        int statusCode,
        string body,
        string? cleanKey)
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
                    false, resolvedModel, $"{provider} ha restituito una risposta vuota.",
                    GeminiConnectionErrorKind.EmptyOrMalformedResponse, statusCode);
            }

            return new GeminiChatResult(
                true, resolvedModel, $"Risposta ricevuta da {provider} ({resolvedModel}).",
                GeminiConnectionErrorKind.None, statusCode, replyText, FunctionCalls: functionCalls);
        }
        catch (JsonException)
        {
            return new GeminiChatResult(
                false, targetModel, $"Risposta {provider} non valida o non interpretabile.",
                GeminiConnectionErrorKind.EmptyOrMalformedResponse, statusCode);
        }
    }

    private static bool IsQuotaOrTooLargeBody(string body) =>
        body.Contains("rate_limit", StringComparison.OrdinalIgnoreCase) ||
        body.Contains("rate limit", StringComparison.OrdinalIgnoreCase) ||
        body.Contains("tokens per minute", StringComparison.OrdinalIgnoreCase) ||
        body.Contains("too many tokens", StringComparison.OrdinalIgnoreCase) ||
        body.Contains("request too large", StringComparison.OrdinalIgnoreCase) ||
        body.Contains("context_length_exceeded", StringComparison.OrdinalIgnoreCase) ||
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

    private static string ExtractErrorMessage(string body, string? cleanKey)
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

