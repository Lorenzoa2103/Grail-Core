using System.Security.Cryptography;
using System.Text;

namespace Grail.Core.Config;

/// <summary>
/// Resolves the Groq API key from environment variables or an encrypted DPAPI file outside the repository,
/// plus the configurable Groq model (default: openai/gpt-oss-120b).
/// </summary>
public sealed class GroqApiKeyStore
{
    public const string ApiKeyEnvVar = "GRAIL_GROQ_API_KEY";
    public const string ModelEnvVar = "GRAIL_GROQ_MODEL";
    public const string DefaultModel = "openai/gpt-oss-120b";
    public const string ConsoleKeysUrl = "https://console.groq.com/keys";

    private readonly IByteProtector _protector;
    private readonly Func<string, string?> _envReader;

    public string DpapiFilePath { get; }
    public string ModelFilePath { get; }

    public GroqApiKeyStore(
        IByteProtector protector,
        string? dpapiFilePath = null,
        Func<string, string?>? envReader = null,
        string? modelFilePath = null)
    {
        _protector = protector ?? throw new ArgumentNullException(nameof(protector));
        DpapiFilePath = string.IsNullOrWhiteSpace(dpapiFilePath)
            ? GetDefaultDpapiFilePath()
            : dpapiFilePath;
        ModelFilePath = string.IsNullOrWhiteSpace(modelFilePath)
            ? GetDefaultModelFilePath(DpapiFilePath)
            : modelFilePath;
        _envReader = envReader ?? ReadEnvironmentVariable;
    }

    public ApiKeyResolution ResolveApiKey()
    {
        string? envKey = _envReader(ApiKeyEnvVar);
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
                $"Impossibile decifrare la chiave Groq salvata per l'utente corrente. Risalvala dalle Impostazioni guidate oppure imposta {ApiKeyEnvVar}.");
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
        string? envModel = _envReader(ModelEnvVar);
        if (!string.IsNullOrWhiteSpace(envModel))
        {
            return envModel.Trim();
        }

        if (File.Exists(ModelFilePath))
        {
            try
            {
                string saved = File.ReadAllText(ModelFilePath).Trim();
                if (!string.IsNullOrWhiteSpace(saved))
                {
                    return saved;
                }
            }
            catch
            {
                // Fall back to default model if file cannot be read.
            }
        }

        return DefaultModel;
    }

    public void SaveModel(string? model)
    {
        string clean = string.IsNullOrWhiteSpace(model) ? DefaultModel : model.Trim();
        string? directory = Path.GetDirectoryName(ModelFilePath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllText(ModelFilePath, clean, Encoding.UTF8);
    }

    public void SaveToDpapi(string apiKey)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            throw new ArgumentException("La chiave Groq API non può essere vuota.", nameof(apiKey));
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
        return Path.Combine(localAppData, "Grail", "groq_api_key.dpapi");
    }

    private static string GetDefaultModelFilePath(string dpapiPath)
    {
        string? dir = Path.GetDirectoryName(dpapiPath);
        return string.IsNullOrWhiteSpace(dir)
            ? "groq_model.txt"
            : Path.Combine(dir, "groq_model.txt");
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

