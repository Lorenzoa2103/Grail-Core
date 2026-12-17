using System.Net;

namespace Grail.Core.Brain;

public enum AiProviderMode
{
    Auto,
    Gemini,
    Groq,
    OpenRouter,
    Custom
}

public sealed record CustomProviderPreset(
    string Id,
    string Label,
    string Name,
    string BaseUrl,
    string DefaultModel,
    bool RequiresApiKey);

public sealed record CustomProviderSettings(
    bool Enabled = false,
    string Name = "Custom",
    string BaseUrl = "",
    string Model = "")
{
    public CustomProviderSettings Normalize() => new(
        Enabled: Enabled,
        Name: string.IsNullOrWhiteSpace(Name) ? "Custom" : Truncate(Name.Trim(), 40),
        BaseUrl: (BaseUrl ?? string.Empty).Trim(),
        Model: (Model ?? string.Empty).Trim());

    private static string Truncate(string value, int maxLength) =>
        value.Length <= maxLength ? value : value[..maxLength];
}

/// <summary>
/// Non-sensitive configuration for Grail's AI brain (provider selection, hot-switched model override,
/// OpenRouter free model, custom OpenAI-compatible endpoint, and quota-emergency flag).
/// API keys are never stored here; they live exclusively in environment variables or DPAPI files.
/// </summary>
public sealed record BrainSettings(
    AiProviderMode ActiveProviderMode = AiProviderMode.Auto,
    string? SelectedModelOverride = null,
    string OpenRouterModel = BrainDefaults.DefaultOpenRouterModel,
    bool AllowCustomInAutoCascade = false,
    bool EmergencyQuotaMode = false,
    CustomProviderSettings? CustomProvider = null)
{
    public static readonly BrainSettings Default = new();

    public BrainSettings Normalize()
    {
        string orModel = string.IsNullOrWhiteSpace(OpenRouterModel)
            ? BrainDefaults.DefaultOpenRouterModel
            : OpenRouterModel.Trim();
        string? modelOverride = string.IsNullOrWhiteSpace(SelectedModelOverride)
            ? null
            : SelectedModelOverride.Trim();
        return new BrainSettings(
            ActiveProviderMode: Enum.IsDefined(ActiveProviderMode) ? ActiveProviderMode : AiProviderMode.Auto,
            SelectedModelOverride: modelOverride,
            OpenRouterModel: orModel,
            AllowCustomInAutoCascade: AllowCustomInAutoCascade,
            EmergencyQuotaMode: EmergencyQuotaMode,
            CustomProvider: (CustomProvider ?? new CustomProviderSettings()).Normalize());
    }
}

public static class BrainDefaults
{
    public const string OpenRouterApiKeyEnvVar = "GRAIL_OPENROUTER_API_KEY";
    public const string OpenRouterModelEnvVar = "GRAIL_OPENROUTER_MODEL";
    public const string CustomApiKeyEnvVar = "GRAIL_CUSTOM_AI_API_KEY";
    public const string DefaultOpenRouterModel = "openrouter/free";
    public const string OpenRouterBaseUrl = "https://openrouter.ai/api/v1";
    public const string OpenRouterKeysUrl = "https://openrouter.ai/keys";
    public const string OpenRouterReferer = "https://github.com/Lorenzoa2103/Grail-Core";
    public const string OpenRouterTitle = "Grail";

    public static readonly IReadOnlyList<CustomProviderPreset> Presets =
    [
        new("ollama", "Ollama locale (senza chiave)", "Ollama", "http://localhost:11434/v1", "qwen2.5:7b", false),
        new("qwen", "Qwen / DashScope", "Qwen", "https://dashscope-intl.aliyuncs.com/compatible-mode/v1", "qwen-plus", true),
        new("deepseek", "DeepSeek", "DeepSeek", "https://api.deepseek.com/v1", "deepseek-chat", true)
    ];

    public static readonly IReadOnlyList<string> SuggestedOpenRouterFreeModels =
    [
        "openrouter/free",
        "meta-llama/llama-3.3-70b-instruct:free",
        "qwen/qwen-2.5-72b-instruct:free",
        "google/gemma-3-27b-it:free"
    ];
}

/// <summary>
/// Validates and normalizes OpenAI-compatible base URLs.
/// Allows HTTPS for any host and HTTP strictly for loopback addresses (e.g. local Ollama).
/// Rejects embedded credentials and non-HTTP schemes.
/// </summary>
public static class BrainUrlValidator
{
    public static bool TryNormalizeChatCompletionsEndpoint(
        string? rawBaseUrl,
        out Uri? endpoint,
        out bool isLoopback,
        out string? errorMessage)
    {
        endpoint = null;
        isLoopback = false;
        errorMessage = null;

        if (string.IsNullOrWhiteSpace(rawBaseUrl))
        {
            errorMessage = "Inserisci un indirizzo URL valido (es. http://localhost:11434/v1 oppure https://api.deepseek.com/v1).";
            return false;
        }

        string trimmed = rawBaseUrl.Trim();
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out Uri? parsed))
        {
            errorMessage = "L'indirizzo URL non è valido.";
            return false;
        }

        if (!string.IsNullOrEmpty(parsed.UserInfo))
        {
            errorMessage = "L'URL non può contenere credenziali (utente/password).";
            return false;
        }

        bool isHttps = string.Equals(parsed.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase);
        bool isHttp = string.Equals(parsed.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase);
        if (!isHttps && !isHttp)
        {
            errorMessage = "Sono consentiti solo indirizzi HTTPS (oppure HTTP per servizi locali come Ollama).";
            return false;
        }

        isLoopback = IsLoopbackHost(parsed.Host);
        if (isHttp && !isLoopback)
        {
            errorMessage = "Per server esterni è obbligatorio HTTPS. HTTP è consentito solo per localhost / 127.0.0.1 (es. Ollama locale).";
            return false;
        }

        string withoutTrailing = parsed.AbsoluteUri.TrimEnd('/');
        if (!string.IsNullOrEmpty(parsed.Query) || !string.IsNullOrEmpty(parsed.Fragment))
        {
            errorMessage = "Inserisci solo l'URL base senza parametri query o frammenti.";
            return false;
        }

        string finalUrl = withoutTrailing.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase)
            ? withoutTrailing
            : withoutTrailing + "/chat/completions";

        endpoint = new Uri(finalUrl, UriKind.Absolute);
        return true;
    }

    public static bool IsLoopbackHost(string? host)
    {
        if (string.IsNullOrWhiteSpace(host))
        {
            return false;
        }

        string clean = host.Trim().Trim('[', ']');
        if (string.Equals(clean, "localhost", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return IPAddress.TryParse(clean, out IPAddress? ip) && IPAddress.IsLoopback(ip);
    }
}

