using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using Grail.Core.Voice;

namespace Grail.Backend.GeminiLive;

/// <summary>
/// Task 65 — Gemini Live in dashboard senza esporre la chiave vera nel browser.
///
/// La chiave Gemini dell'utente vive solo nell'ambiente del backend
/// (<c>GEMINI_API_KEY</c>, configurata una volta sola sul server, es. Render).
/// Questo servizio chiede a Google un token effimero ufficiale Live API
/// (POST /v1beta/auth_tokens, header x-goog-api-key): 1 solo uso, circa
/// 1 minuto per iniziare la sessione, scadenza messaggi pari al tetto di
/// sessione, vincolato a modello + risposta AUDIO + trascrizioni +
/// istruzioni e strumenti sicuri Grail.
/// La dashboard usa solo quel token usa-e-getta; chiave vera mai in
/// browser, URL, log o audit. Riferimento: documentazione ufficiale Google
/// "Ephemeral tokens in Live API" (aistudio.google.com/docs/live-api/ephemeral-tokens).
/// </summary>
public sealed class GeminiLiveTokenService
{
    public const string ApiKeyEnvVar = "GEMINI_API_KEY";
    public const string ApiKeyFallbackEnvVar = "GRAIL_GEMINI_API_KEY";
    public const string LiveModelEnvVar = "GRAIL_GEMINI_LIVE_MODEL";
    public const string MaxSessionMinutesEnvVar = "GRAIL_GEMINI_LIVE_MAX_SESSION_MINUTES";

    // Stesso modello di default della voce nell'app desktop
    // (Grail.Core GeminiApiKeyStore.DefaultLiveModel): una sola voce Grail.
    public const string DefaultLiveModel = "gemini-2.5-flash-native-audio-latest";
    public const int DefaultMaxSessionMinutes = 15;
    public const int HardMaxSessionMinutes = 30;

    private static readonly Uri AuthTokensEndpoint =
        new("https://generativelanguage.googleapis.com/v1beta/auth_tokens");

    private readonly HttpClient _httpClient;
    private readonly IConfiguration _configuration;
    private readonly TimeProvider _timeProvider;

    public GeminiLiveTokenService(
        HttpClient httpClient,
        IConfiguration configuration,
        TimeProvider? timeProvider = null)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public string ResolveLiveModel()
    {
        string? configured = _configuration[LiveModelEnvVar];
        return string.IsNullOrWhiteSpace(configured) ? DefaultLiveModel : configured.Trim();
    }

    public int ResolveMaxSessionMinutes()
    {
        string? raw = _configuration[MaxSessionMinutesEnvVar];
        if (int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed))
        {
            return Math.Clamp(parsed, 1, HardMaxSessionMinutes);
        }

        return DefaultMaxSessionMinutes;
    }

    public bool HasServerApiKey() => ResolveApiKey() is not null;

    private string? ResolveApiKey()
    {
        string? key = _configuration[ApiKeyEnvVar];
        if (string.IsNullOrWhiteSpace(key))
        {
            key = _configuration[ApiKeyFallbackEnvVar];
        }

        return string.IsNullOrWhiteSpace(key) ? null : key.Trim();
    }

    public async Task<GeminiLiveTokenResult> CreateTokenAsync(CancellationToken cancellationToken)
    {
        string? apiKey = ResolveApiKey();
        if (apiKey is null)
        {
            return GeminiLiveTokenResult.Failure(
                "gemini_key_missing",
                "Voce dashboard non configurata: imposta GEMINI_API_KEY (la stessa chiave Gemini di Grail) "
                + "una volta sola nelle variabili d'ambiente del backend (Render → Environment), poi redeploy. "
                + "La chat testuale resta disponibile.",
                StatusCodes.Status503ServiceUnavailable);
        }

        string model = ResolveLiveModel();
        int maxSessionMinutes = ResolveMaxSessionMinutes();
        DateTimeOffset now = _timeProvider.GetUtcNow();
        DateTimeOffset expireUtc = now.AddMinutes(maxSessionMinutes);
        DateTimeOffset newSessionExpireUtc = now.AddMinutes(1);

        // Vincoli del token: setup completa bloccata lato server.
        // Radice del bug permessi dashboard: con bidiGenerateContentSetup
        // presente e senza fieldMask, Google usa interamente la setup del
        // token e ignora systemInstruction/tools inviati dal browser. La
        // sessione partiva quindi senza strumenti e Gemini rispondeva di
        // non avere permessi. Istruzioni e strumenti sicuri devono stare
        // qui; l'esecuzione resta comunque decisa dalla policy del PC.
        var payload = new
        {
            uses = 1,
            expireTime = expireUtc.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
            newSessionExpireTime = newSessionExpireUtc.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
            bidiGenerateContentSetup = new
            {
                model = model.StartsWith("models/", StringComparison.Ordinal) ? model : $"models/{model}",
                generationConfig = new { responseModalities = new[] { "AUDIO" } },
                systemInstruction = new
                {
                    parts = new[]
                    {
                        new { text = GeminiLiveDashboardToolCatalog.SystemInstruction }
                    }
                },
                tools = new[]
                {
                    new { functionDeclarations = GeminiLiveDashboardToolCatalog.Declarations }
                },
                inputAudioTranscription = new { },
                outputAudioTranscription = new { }
            }
        };

        using var request = new HttpRequestMessage(HttpMethod.Post, AuthTokensEndpoint)
        {
            Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json")
        };
        // Chiave vera solo in header verso Google, mai in URL o log.
        request.Headers.Add("x-goog-api-key", apiKey);

        HttpResponseMessage response;
        try
        {
            response = await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return GeminiLiveTokenResult.Failure(
                "gemini_unreachable",
                "Impossibile raggiungere Google per avviare la voce (rete o timeout). "
                + "La chat testuale resta disponibile; riprova tra poco.",
                StatusCodes.Status502BadGateway);
        }

        using (response)
        {
            string body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

            if (response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                return GeminiLiveTokenResult.Failure(
                    "gemini_quota_exhausted",
                    "Quota Gemini esaurita o limite raggiunto: la voce non parte. "
                    + "Controlla quota/credito della chiave Gemini; la chat testuale resta disponibile.",
                    StatusCodes.Status429TooManyRequests);
            }

            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden
                or HttpStatusCode.BadRequest)
            {
                // Motivo reale Google visibile ma sicuro: solo error.message/
                // status dal JSON strutturato, con chiave e token oscurati.
                // Mai il corpo grezzo: potrebbe citare dettagli della chiave.
                string? googleDetail = TryReadGoogleErrorDetail(body, apiKey);
                string detailSuffix = googleDetail is null
                    ? string.Empty
                    : $" Motivo Google: {googleDetail}.";
                return GeminiLiveTokenResult.Failure(
                    "gemini_key_rejected",
                    "Google ha rifiutato la chiave Gemini del backend (chiave errata, modello Live "
                    + "non abilitato o configurazione non valida). Verifica GEMINI_API_KEY sul backend "
                    + "e il modello in GRAIL_GEMINI_LIVE_MODEL." + detailSuffix
                    + " La chat testuale resta disponibile.",
                    StatusCodes.Status502BadGateway);
            }

            if (!response.IsSuccessStatusCode)
            {
                return GeminiLiveTokenResult.Failure(
                    "gemini_token_failed",
                    $"Google non ha creato la sessione voce (HTTP {(int)response.StatusCode}). "
                    + "La chat testuale resta disponibile; riprova tra poco.",
                    StatusCodes.Status502BadGateway);
            }

            string? tokenName = TryReadTokenName(body);
            if (string.IsNullOrWhiteSpace(tokenName))
            {
                return GeminiLiveTokenResult.Failure(
                    "gemini_token_failed",
                    "Google ha risposto senza un token voce valido. La chat testuale resta disponibile.",
                    StatusCodes.Status502BadGateway);
            }

            return GeminiLiveTokenResult.Success(
                tokenName, model, expireUtc, newSessionExpireUtc, maxSessionMinutes * 60);
        }
    }

    /// <summary>
    /// Estrae il motivo reale da un errore Google strutturato
    /// ({error:{message,status}}) rendendolo sicuro da mostrare: chiave API
    /// esatta e valori auth_tokens oscurati, lunghezza limitata. Corpi non
    /// JSON o senza messaggio danno null (resta il motivo generico).
    /// </summary>
    private static string? TryReadGoogleErrorDetail(string json, string apiKey)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object
                || !doc.RootElement.TryGetProperty("error", out JsonElement error)
                || error.ValueKind != JsonValueKind.Object
                || !error.TryGetProperty("message", out JsonElement message)
                || message.ValueKind != JsonValueKind.String)
            {
                return null;
            }

            string detail = message.GetString()?.Trim() ?? string.Empty;
            if (detail.Length == 0)
            {
                return null;
            }

            if (error.TryGetProperty("status", out JsonElement status)
                && status.ValueKind == JsonValueKind.String
                && !string.IsNullOrWhiteSpace(status.GetString()))
            {
                detail = $"{status.GetString()!.Trim()}: {detail}";
            }

            detail = detail.Replace(apiKey, "[chiave oscurata]", StringComparison.Ordinal);
            detail = System.Text.RegularExpressions.Regex.Replace(
                detail, @"auth_tokens/[A-Za-z0-9_\-\.]+", "auth_tokens/[oscurato]");
            detail = System.Text.RegularExpressions.Regex.Replace(
                detail, @"(?i)(api[_-]?key|access_token|key)=[^\s&""']+", "$1=[oscurato]");
            return detail.Length <= 300 ? detail : detail[..300] + "…";
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? TryReadTokenName(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("name", out JsonElement name)
                && name.ValueKind == JsonValueKind.String
                    ? name.GetString()
                    : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

public sealed record GeminiLiveTokenResult(
    bool IsSuccess,
    string? Token,
    string? Model,
    DateTimeOffset? ExpiresUtc,
    DateTimeOffset? NewSessionExpiresUtc,
    int MaxSessionSeconds,
    string? ErrorCode,
    string? ErrorMessage,
    int HttpStatusCode)
{
    public static GeminiLiveTokenResult Success(
        string token,
        string model,
        DateTimeOffset expiresUtc,
        DateTimeOffset newSessionExpiresUtc,
        int maxSessionSeconds) =>
        new(true, token, model, expiresUtc, newSessionExpiresUtc, maxSessionSeconds,
            null, null, StatusCodes.Status200OK);

    public static GeminiLiveTokenResult Failure(string errorCode, string errorMessage, int httpStatusCode) =>
        new(false, null, null, null, null, 0, errorCode, errorMessage, httpStatusCode);
}
