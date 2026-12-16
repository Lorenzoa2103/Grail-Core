using System.Security.Cryptography;
using System.Text;

namespace Grail.Core.Config;

public enum ApiKeySource
{
    None,
    EnvironmentVariable,
    Dpapi
}

public interface IByteProtector
{
    byte[] Protect(byte[] plaintext);
    byte[] Unprotect(byte[] ciphertext);
}

public sealed class ApiKeyResolution(string? apiKey, ApiKeySource source)
{
    public string? ApiKey { get; } = apiKey;
    public ApiKeySource Source { get; } = source;
    public bool IsConfigured => !string.IsNullOrWhiteSpace(ApiKey);

    public override string ToString() =>
        $"ApiKeyResolution(Source={Source}, IsConfigured={IsConfigured})";
}

/// <summary>
/// Resolves the Gemini API key from environment variables or an encrypted DPAPI file outside the repository.
/// </summary>
public sealed class GeminiApiKeyStore
{
    public const string ApiKeyEnvVar = "GRAIL_GEMINI_API_KEY";
    public const string ModelEnvVar = "GRAIL_GEMINI_MODEL";
    public const string LiveModelEnvVar = "GRAIL_GEMINI_LIVE_MODEL";
    public const string DefaultPrimaryChatModel = "gemini-3.8-flash";
    public const string DefaultFreeTierModel = "gemini-3.5-flash-lite";
    public const string DefaultLiveModel = "gemini-2.5-flash-native-audio-latest";

    private readonly IByteProtector _protector;
    private readonly Func<string, string?> _envReader;

    public string DpapiFilePath { get; }

    public GeminiApiKeyStore(
        IByteProtector protector,
        string? dpapiFilePath = null,
        Func<string, string?>? envReader = null)
    {
        _protector = protector ?? throw new ArgumentNullException(nameof(protector));
        DpapiFilePath = string.IsNullOrWhiteSpace(dpapiFilePath)
            ? GetDefaultDpapiFilePath()
            : dpapiFilePath;
        _envReader = envReader ?? ReadEnvironmentVariable;
    }

    public ApiKeyResolution ResolveApiKey()
    {
        var envKey = _envReader(ApiKeyEnvVar);
        if (!string.IsNullOrWhiteSpace(envKey))
        {
            return new ApiKeyResolution(envKey.Trim(), ApiKeySource.EnvironmentVariable);
        }

        if (!File.Exists(DpapiFilePath))
        {
            return new ApiKeyResolution(null, ApiKeySource.None);
        }

        byte[] encryptedBytes = File.ReadAllBytes(DpapiFilePath);
        if (encryptedBytes.Length == 0)
        {
            return new ApiKeyResolution(null, ApiKeySource.None);
        }

        byte[]? plainBytes = null;
        try
        {
            plainBytes = _protector.Unprotect(encryptedBytes);
            string decoded = Encoding.UTF8.GetString(plainBytes).Trim();
            return string.IsNullOrWhiteSpace(decoded)
                ? new ApiKeyResolution(null, ApiKeySource.None)
                : new ApiKeyResolution(decoded, ApiKeySource.Dpapi);
        }
        catch (CryptographicException)
        {
            throw new InvalidOperationException(
                $"Impossibile decifrare la chiave Gemini salvata in DPAPI per l'utente corrente. Risalvala oppure imposta {ApiKeyEnvVar}.");
        }
        finally
        {
            if (plainBytes is not null)
            {
                CryptographicOperations.ZeroMemory(plainBytes);
            }
        }
    }

    public string ResolveModel()
    {
        var envModel = _envReader(ModelEnvVar);
        return string.IsNullOrWhiteSpace(envModel)
            ? DefaultFreeTierModel
            : envModel.Trim();
    }

    public IReadOnlyList<string> ResolveChatFallbackModels()
    {
        var envModel = _envReader(ModelEnvVar);
        var models = new List<string>();
        if (!string.IsNullOrWhiteSpace(envModel))
        {
            models.Add(envModel.Trim());
        }

        if (!models.Contains(DefaultPrimaryChatModel, StringComparer.OrdinalIgnoreCase))
        {
            models.Add(DefaultPrimaryChatModel);
        }

        if (!models.Contains(DefaultFreeTierModel, StringComparer.OrdinalIgnoreCase))
        {
            models.Add(DefaultFreeTierModel);
        }

        return models;
    }

    public string ResolveLiveModel()
    {
        var envModel = _envReader(LiveModelEnvVar);
        return string.IsNullOrWhiteSpace(envModel)
            ? DefaultLiveModel
            : envModel.Trim();
    }

    public void SaveToDpapi(string apiKey)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            throw new ArgumentException("La chiave Gemini API non può essere vuota.", nameof(apiKey));
        }

        byte[] plainBytes = Encoding.UTF8.GetBytes(apiKey.Trim());
        try
        {
            byte[] encryptedBytes = _protector.Protect(plainBytes);
            string? directory = Path.GetDirectoryName(DpapiFilePath);
            if (!string.IsNullOrWhiteSpace(directory))
            {
                Directory.CreateDirectory(directory);
            }

            File.WriteAllBytes(DpapiFilePath, encryptedBytes);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plainBytes);
        }
    }

    public void ClearDpapi()
    {
        if (File.Exists(DpapiFilePath))
        {
            File.Delete(DpapiFilePath);
        }
    }

    private static string GetDefaultDpapiFilePath()
    {
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(localAppData, "Grail", "gemini_api_key.dpapi");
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

