using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;
using Grail.Core.Security;

namespace Grail.Core.Config;

/// <summary>
/// Non-secret configuration for Grail's online-only architecture:
/// - Render backend base URL (HTTPS)
/// - Cloudflare Pages dashboard URL (HTTPS)
/// Stored outside the repository in %LOCALAPPDATA%\Grail\online_endpoints.json.
/// </summary>
public sealed record OnlineEndpointsSettings(
    [property: JsonPropertyName("backend_base_url")] string BackendBaseUrl,
    [property: JsonPropertyName("dashboard_url")] string DashboardUrl)
{
    public static OnlineEndpointsSettings Empty { get; } = new(string.Empty, string.Empty);
}

public sealed record OnlineBackendHealthResult(
    bool IsReachable,
    string TargetUrl,
    int? HttpStatusCode,
    string Summary);

public sealed class OnlineEndpointsConfigStore
{
    public const string BackendUrlEnvVar = "GRAIL_ONLINE_BACKEND_URL";
    public const string DashboardUrlEnvVar = "GRAIL_ONLINE_DASHBOARD_URL";
    public const string DefaultOnlineBackendUrl = "https://grail-backend.onrender.com";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    private readonly Func<string, string?> _envReader;

    public string ConfigFilePath { get; }

    public OnlineEndpointsConfigStore(
        string? configFilePath = null,
        Func<string, string?>? envReader = null)
    {
        ConfigFilePath = string.IsNullOrWhiteSpace(configFilePath)
            ? GetDefaultConfigPath()
            : configFilePath;
        _envReader = envReader ?? Environment.GetEnvironmentVariable;
    }

    public static string GetDefaultConfigPath()
    {
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(localAppData, "Grail", "online_endpoints.json");
    }

    public OnlineEndpointsSettings LoadSettings()
    {
        if (!File.Exists(ConfigFilePath))
        {
            return OnlineEndpointsSettings.Empty;
        }

        try
        {
            string json = File.ReadAllText(ConfigFilePath);
            OnlineEndpointsSettings? loaded = JsonSerializer.Deserialize<OnlineEndpointsSettings>(json, JsonOptions);
            return loaded ?? OnlineEndpointsSettings.Empty;
        }
        catch
        {
            return OnlineEndpointsSettings.Empty;
        }
    }

    public void SaveSettings(OnlineEndpointsSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        string normalizedBackend = string.Empty;
        if (!string.IsNullOrWhiteSpace(settings.BackendBaseUrl))
        {
            if (!TryNormalizeHttpsOriginUrl(settings.BackendBaseUrl, out normalizedBackend, out string? backendErr))
            {
                throw new ArgumentException(backendErr ?? "Indirizzo del backend online non valido.", nameof(settings));
            }
        }

        string normalizedDashboard = string.Empty;
        if (!string.IsNullOrWhiteSpace(settings.DashboardUrl))
        {
            if (!TryNormalizeHttpsOriginUrl(settings.DashboardUrl, out normalizedDashboard, out string? dashErr))
            {
                throw new ArgumentException(dashErr ?? "Indirizzo della dashboard Cloudflare non valido.", nameof(settings));
            }
        }

        var clean = new OnlineEndpointsSettings(normalizedBackend, normalizedDashboard);

        string? directory = Path.GetDirectoryName(ConfigFilePath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        string tempPath = ConfigFilePath + ".tmp." + Guid.NewGuid().ToString("N");
        try
        {
            string json = JsonSerializer.Serialize(clean, JsonOptions);
            File.WriteAllText(tempPath, json);
            File.Move(tempPath, ConfigFilePath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                try { File.Delete(tempPath); } catch { }
            }
        }
    }

    public void SaveBackendUrl(string backendUrl)
    {
        OnlineEndpointsSettings current = LoadSettings();
        SaveSettings(current with { BackendBaseUrl = backendUrl });
    }

    /// <summary>
    /// Resolves the online backend URL to prefill in guided settings and health checks.
    /// Priority: explicit override (e.g. saved AgentLink URL) -> saved online config -> env var -> default Render URL.
    /// </summary>
    public string ResolveBackendUrl(string? preferredUrl = null)
    {
        if (!string.IsNullOrWhiteSpace(preferredUrl) &&
            TryNormalizeHttpsOriginUrl(preferredUrl, out string normalizedPreferred, out _))
        {
            return normalizedPreferred;
        }

        OnlineEndpointsSettings saved = LoadSettings();
        if (!string.IsNullOrWhiteSpace(saved.BackendBaseUrl) &&
            TryNormalizeHttpsOriginUrl(saved.BackendBaseUrl, out string normalizedSaved, out _))
        {
            return normalizedSaved;
        }

        string? envUrl = _envReader(BackendUrlEnvVar);
        if (!string.IsNullOrWhiteSpace(envUrl) &&
            TryNormalizeHttpsOriginUrl(envUrl, out string normalizedEnv, out _))
        {
            return normalizedEnv;
        }

        return DefaultOnlineBackendUrl;
    }

    /// <summary>
    /// Resolves the configured Cloudflare Pages dashboard URL (HTTPS).
    /// Returns empty string when not configured yet.
    /// </summary>
    public string ResolveDashboardUrl()
    {
        OnlineEndpointsSettings saved = LoadSettings();
        if (!string.IsNullOrWhiteSpace(saved.DashboardUrl) &&
            TryNormalizeHttpsOriginUrl(saved.DashboardUrl, out string normalizedSaved, out _))
        {
            return normalizedSaved;
        }

        string? envUrl = _envReader(DashboardUrlEnvVar);
        if (!string.IsNullOrWhiteSpace(envUrl) &&
            TryNormalizeHttpsOriginUrl(envUrl, out string normalizedEnv, out _))
        {
            return normalizedEnv;
        }

        return string.Empty;
    }

    public static bool TryNormalizeHttpsOriginUrl(
        string? rawUrl,
        out string normalizedUrl,
        out string? errorMessage)
    {
        normalizedUrl = string.Empty;
        errorMessage = null;

        if (string.IsNullOrWhiteSpace(rawUrl))
        {
            errorMessage = "Inserisci un indirizzo HTTPS valido (es. https://grail-backend.onrender.com).";
            return false;
        }

        string trimmed = rawUrl.Trim();
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out Uri? uri))
        {
            errorMessage = "Indirizzo non valido: controlla il formato (es. https://tuo-progetto.pages.dev).";
            return false;
        }

        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            errorMessage = "Usa un indirizzo sicuro HTTPS (che inizia con https://).";
            return false;
        }

        if (!string.IsNullOrEmpty(uri.UserInfo))
        {
            errorMessage = "L'indirizzo non deve contenere credenziali o password.";
            return false;
        }

        if (!string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment))
        {
            errorMessage = "Inserisci solo l'indirizzo principale senza parametri o chiavi nell'URL.";
            return false;
        }

        if (uri.IsLoopback)
        {
            errorMessage = "Inserisci l'indirizzo online pubblico (Render o Cloudflare), non un indirizzo locale.";
            return false;
        }

        string cleanPath = uri.AbsolutePath.TrimEnd('/');
        if (!string.IsNullOrEmpty(cleanPath))
        {
            errorMessage = "Inserisci solo l'origine del dominio (es. https://tuo-progetto.pages.dev senza percorsi extra).";
            return false;
        }

        string origin = uri.GetLeftPart(UriPartial.Authority).TrimEnd('/');
        if (!string.Equals(SecretRedactor.Redact(origin, null), origin, StringComparison.Ordinal))
        {
            errorMessage = "L'indirizzo contiene caratteri o chiavi non consentiti.";
            return false;
        }

        normalizedUrl = origin;
        return true;
    }
}

/// <summary>
/// Lightweight, secret-free health checker for the online Render backend (/health).
/// </summary>
public sealed class OnlineBackendHealthChecker(HttpClient httpClient)
{
    private readonly HttpClient _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));

    public async Task<OnlineBackendHealthResult> CheckHealthAsync(
        string backendBaseUrl,
        CancellationToken cancellationToken = default)
    {
        if (!OnlineEndpointsConfigStore.TryNormalizeHttpsOriginUrl(backendBaseUrl, out string origin, out string? error))
        {
            return new OnlineBackendHealthResult(
                IsReachable: false,
                TargetUrl: backendBaseUrl?.Trim() ?? string.Empty,
                HttpStatusCode: null,
                Summary: error ?? "Indirizzo backend online non valido.");
        }

        string healthUrl = origin + "/health";
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(TimeSpan.FromSeconds(12));

            using var request = new HttpRequestMessage(HttpMethod.Get, healthUrl);
            using HttpResponseMessage response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
            int statusCode = (int)response.StatusCode;

            if (response.IsSuccessStatusCode)
            {
                return new OnlineBackendHealthResult(
                    IsReachable: true,
                    TargetUrl: origin,
                    HttpStatusCode: statusCode,
                    Summary: $"Backend online raggiungibile ({origin}).");
            }

            return new OnlineBackendHealthResult(
                IsReachable: false,
                TargetUrl: origin,
                HttpStatusCode: statusCode,
                Summary: $"Backend online ha risposto con codice HTTP {statusCode} ({origin}).");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new OnlineBackendHealthResult(
                IsReachable: false,
                TargetUrl: origin,
                HttpStatusCode: null,
                Summary: $"Tempo scaduto nel contattare {origin} (su Render Free il server può impiegare alcuni secondi a svegliarsi).");
        }
        catch (HttpRequestException ex)
        {
            string safeMessage = SecretRedactor.Redact(ex.Message, null);
            return new OnlineBackendHealthResult(
                IsReachable: false,
                TargetUrl: origin,
                HttpStatusCode: null,
                Summary: $"Backend online non raggiungibile ({origin}): {safeMessage}");
        }
    }
}

