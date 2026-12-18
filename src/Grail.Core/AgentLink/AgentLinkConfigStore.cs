using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Grail.Core.Config;

namespace Grail.Core.AgentLink;

/// <summary>
/// Persists non-sensitive AgentLink bridge settings (opt-in flag, backend URL, device ID, poll interval)
/// in JSON outside the repository, and stores the dedicated revocable AgentLink API key encrypted via DPAPI
/// (or resolved from the optional GRAIL_AGENTLINK_API_KEY environment variable).
/// </summary>
public sealed class AgentLinkConfigStore
{
    public const string ApiKeyEnvVar = "GRAIL_AGENTLINK_API_KEY";

    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
    private static readonly JsonSerializerOptions SerializerOptions = new() { WriteIndented = true };

    private readonly IByteProtector _protector;
    private readonly Func<string, string?> _getEnvironmentVariable;

    public string ConfigDirectory { get; }
    public string SettingsFilePath { get; }
    public string ApiKeyDpapiFilePath { get; }

    public AgentLinkConfigStore(
        IByteProtector protector,
        string? configDirectory = null,
        Func<string, string?>? getEnvironmentVariable = null)
    {
        _protector = protector ?? throw new ArgumentNullException(nameof(protector));
        _getEnvironmentVariable = getEnvironmentVariable ?? Environment.GetEnvironmentVariable;
        ConfigDirectory = string.IsNullOrWhiteSpace(configDirectory)
            ? GetDefaultConfigDirectory()
            : configDirectory;
        SettingsFilePath = Path.Combine(ConfigDirectory, "agentlink_config.json");
        ApiKeyDpapiFilePath = Path.Combine(ConfigDirectory, "agentlink_api_key.dpapi");
    }

    public static string GetDefaultConfigDirectory()
    {
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(localAppData, "Grail");
    }

    public AgentLinkSettings LoadSettings()
    {
        if (!File.Exists(SettingsFilePath))
        {
            return AgentLinkSettings.Default;
        }

        try
        {
            byte[] bytes = File.ReadAllBytes(SettingsFilePath);
            AgentLinkSettings? loaded = JsonSerializer.Deserialize<AgentLinkSettings>(bytes);
            if (loaded is null)
            {
                return AgentLinkSettings.Default;
            }

            return NormalizeSettings(loaded);
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            return AgentLinkSettings.Default;
        }
    }

    public void SaveSettings(AgentLinkSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        AgentLinkSettings normalized = NormalizeSettings(settings);
        Directory.CreateDirectory(ConfigDirectory);
        byte[] bytes = Utf8NoBom.GetBytes(JsonSerializer.Serialize(normalized, SerializerOptions));
        WriteAtomic(SettingsFilePath, bytes);
    }

    public bool HasDpapiApiKey() =>
        File.Exists(ApiKeyDpapiFilePath) && new FileInfo(ApiKeyDpapiFilePath).Length > 0;

    public AgentLinkApiKeyResolution ResolveApiKey()
    {
        string? envKey = _getEnvironmentVariable(ApiKeyEnvVar)?.Trim();
        if (!string.IsNullOrWhiteSpace(envKey))
        {
            return new AgentLinkApiKeyResolution(envKey, AgentLinkApiKeySource.EnvironmentVariable);
        }

        if (!File.Exists(ApiKeyDpapiFilePath))
        {
            return new AgentLinkApiKeyResolution(null, AgentLinkApiKeySource.None);
        }

        byte[] encrypted = File.ReadAllBytes(ApiKeyDpapiFilePath);
        if (encrypted.Length == 0)
        {
            return new AgentLinkApiKeyResolution(null, AgentLinkApiKeySource.None);
        }

        byte[]? plain = null;
        try
        {
            plain = _protector.Unprotect(encrypted);
            string key = Utf8NoBom.GetString(plain).Trim();
            return string.IsNullOrWhiteSpace(key)
                ? new AgentLinkApiKeyResolution(null, AgentLinkApiKeySource.None)
                : new AgentLinkApiKeyResolution(key, AgentLinkApiKeySource.Dpapi);
        }
        catch (CryptographicException)
        {
            throw new InvalidOperationException(
                "Impossibile decifrare la chiave AgentLink salvata in DPAPI per l'utente corrente. Reinseriscila nelle impostazioni AgentLink.");
        }
        finally
        {
            if (plain is not null)
            {
                CryptographicOperations.ZeroMemory(plain);
            }
        }
    }

    public void SaveApiKey(string apiKey)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            throw new ArgumentException("La chiave AgentLink non può essere vuota.", nameof(apiKey));
        }

        byte[] plain = Utf8NoBom.GetBytes(apiKey.Trim());
        try
        {
            byte[] encrypted = _protector.Protect(plain);
            Directory.CreateDirectory(ConfigDirectory);
            WriteAtomic(ApiKeyDpapiFilePath, encrypted);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
        }
    }

    public void ClearApiKey()
    {
        if (File.Exists(ApiKeyDpapiFilePath))
        {
            File.Delete(ApiKeyDpapiFilePath);
        }
    }

    private static AgentLinkSettings NormalizeSettings(AgentLinkSettings settings)
    {
        string baseUrl = settings.BackendBaseUrl?.Trim().TrimEnd('/') ?? string.Empty;
        string deviceId = string.IsNullOrWhiteSpace(settings.DeviceId)
            ? AgentLinkSettings.DefaultDeviceId
            : settings.DeviceId.Trim();
        int pollSeconds = Math.Clamp(
            settings.PollIntervalSeconds <= 0 ? AgentLinkSettings.DefaultPollIntervalSeconds : settings.PollIntervalSeconds,
            AgentLinkSettings.MinPollIntervalSeconds,
            AgentLinkSettings.MaxPollIntervalSeconds);

        return new AgentLinkSettings(
            Enabled: settings.Enabled,
            BackendBaseUrl: baseUrl,
            DeviceId: deviceId,
            PollIntervalSeconds: pollSeconds,
            // Product invariant: enabling the Muse connection also enables automatic listening.
            // This migrates existing Enabled=true/AutoPollEnabled=false configurations on load/save.
            AutoPollEnabled: settings.Enabled || settings.AutoPollEnabled);
    }

    private static void WriteAtomic(string targetPath, byte[] bytes)
    {
        string tempPath = targetPath + ".tmp";
        try
        {
            File.WriteAllBytes(tempPath, bytes);
            File.Move(tempPath, targetPath, overwrite: true);
        }
        catch
        {
            try
            {
                if (File.Exists(tempPath))
                {
                    File.Delete(tempPath);
                }
            }
            catch
            {
                // Ignore temp cleanup failure.
            }

            throw;
        }
    }
}
