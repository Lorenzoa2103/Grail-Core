using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Grail.Core.Config;

namespace Grail.Core.Brain;

/// <summary>
/// Persists non-sensitive brain settings in %LOCALAPPDATA%\Grail\brain_config.json (atomic write)
/// and protects OpenRouter / Custom provider API keys in DPAPI files (with env var precedence).
/// </summary>
public sealed class BrainConfigStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly IByteProtector _protector;
    private readonly Func<string, string?> _envReader;

    public string ConfigFilePath { get; }
    public string OpenRouterKeyFilePath { get; }
    public string CustomKeyFilePath { get; }

    public BrainConfigStore(
        IByteProtector protector,
        string? baseDirectory = null,
        Func<string, string?>? envReader = null)
    {
        _protector = protector ?? throw new ArgumentNullException(nameof(protector));
        _envReader = envReader ?? ReadEnvironmentVariable;

        string dir = string.IsNullOrWhiteSpace(baseDirectory)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Grail")
            : baseDirectory;

        ConfigFilePath = Path.Combine(dir, "brain_config.json");
        OpenRouterKeyFilePath = Path.Combine(dir, "openrouter_api_key.dpapi");
        CustomKeyFilePath = Path.Combine(dir, "custom_ai_api_key.dpapi");
    }

    public BrainSettings LoadSettings()
    {
        if (!File.Exists(ConfigFilePath))
        {
            return BrainSettings.Default;
        }

        try
        {
            string json = File.ReadAllText(ConfigFilePath, Encoding.UTF8);
            BrainSettings? parsed = JsonSerializer.Deserialize<BrainSettings>(json, JsonOptions);
            return (parsed ?? BrainSettings.Default).Normalize();
        }
        catch
        {
            return BrainSettings.Default;
        }
    }

    public BrainSettings SaveSettings(BrainSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        BrainSettings normalized = settings.Normalize();
        EnsureDirectory(ConfigFilePath);

        string tempPath = ConfigFilePath + ".tmp";
        File.WriteAllText(tempPath, JsonSerializer.Serialize(normalized, JsonOptions), Encoding.UTF8);
        File.Move(tempPath, ConfigFilePath, overwrite: true);
        return normalized;
    }

    public string ResolveOpenRouterModel()
    {
        string? envModel = _envReader(BrainDefaults.OpenRouterModelEnvVar);
        if (!string.IsNullOrWhiteSpace(envModel))
        {
            return envModel.Trim();
        }

        return LoadSettings().OpenRouterModel;
    }

    public ApiKeyResolution ResolveOpenRouterApiKey() =>
        ResolveKey(BrainDefaults.OpenRouterApiKeyEnvVar, OpenRouterKeyFilePath, "OpenRouter");

    public void SaveOpenRouterApiKey(string apiKey) =>
        SaveKey(apiKey, OpenRouterKeyFilePath, "OpenRouter");

    public void ClearOpenRouterApiKey() =>
        ClearKey(OpenRouterKeyFilePath);

    public ApiKeyResolution ResolveCustomApiKey() =>
        ResolveKey(BrainDefaults.CustomApiKeyEnvVar, CustomKeyFilePath, "del provider personalizzato");

    public void SaveCustomApiKey(string apiKey) =>
        SaveKey(apiKey, CustomKeyFilePath, "del provider personalizzato");

    public void ClearCustomApiKey() =>
        ClearKey(CustomKeyFilePath);

    private ApiKeyResolution ResolveKey(string envVar, string dpapiPath, string label)
    {
        string? envKey = _envReader(envVar);
        if (!string.IsNullOrWhiteSpace(envKey))
        {
            return new ApiKeyResolution(envKey.Trim(), ApiKeySource.EnvironmentVariable);
        }

        if (!File.Exists(dpapiPath))
        {
            return new ApiKeyResolution(null, ApiKeySource.None);
        }

        byte[] encrypted = File.ReadAllBytes(dpapiPath);
        if (encrypted.Length == 0)
        {
            return new ApiKeyResolution(null, ApiKeySource.None);
        }

        byte[]? plain = null;
        try
        {
            plain = _protector.Unprotect(encrypted);
            string decoded = Encoding.UTF8.GetString(plain).Trim();
            return string.IsNullOrWhiteSpace(decoded)
                ? new ApiKeyResolution(null, ApiKeySource.None)
                : new ApiKeyResolution(decoded, ApiKeySource.Dpapi);
        }
        catch (CryptographicException)
        {
            throw new InvalidOperationException(
                $"Impossibile decifrare la chiave {label} salvata per l'utente corrente. Risalvala dalle Impostazioni guidate oppure imposta {envVar}.");
        }
        finally
        {
            if (plain is not null)
            {
                CryptographicOperations.ZeroMemory(plain);
            }
        }
    }

    private void SaveKey(string apiKey, string dpapiPath, string label)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            throw new ArgumentException($"La chiave {label} non può essere vuota.", nameof(apiKey));
        }

        byte[] plain = Encoding.UTF8.GetBytes(apiKey.Trim());
        try
        {
            byte[] encrypted = _protector.Protect(plain);
            EnsureDirectory(dpapiPath);
            string tempPath = dpapiPath + ".tmp";
            File.WriteAllBytes(tempPath, encrypted);
            File.Move(tempPath, dpapiPath, overwrite: true);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
        }
    }

    private static void ClearKey(string dpapiPath)
    {
        if (File.Exists(dpapiPath))
        {
            File.Delete(dpapiPath);
        }
    }

    private static void EnsureDirectory(string filePath)
    {
        string? dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }
    }

    private static string? ReadEnvironmentVariable(string name)
    {
        string? value = Environment.GetEnvironmentVariable(name);
        if (!string.IsNullOrWhiteSpace(value))
        {
            return value;
        }

        return OperatingSystem.IsWindows()
            ? Environment.GetEnvironmentVariable(name, EnvironmentVariableTarget.User)
            : null;
    }
}

