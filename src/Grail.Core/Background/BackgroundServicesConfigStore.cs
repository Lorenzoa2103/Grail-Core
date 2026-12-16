using System.Text;
using System.Text.Json;

namespace Grail.Core.Background;

/// <summary>
/// Persists non-sensitive opt-in background service settings outside the repository.
/// Defaults to disabled (Enabled = false) with documented local ports (Backend 5080, Frontend 4200).
/// </summary>
public sealed class BackgroundServicesConfigStore
{
    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        WriteIndented = true
    };

    public string ConfigFilePath { get; }

    public BackgroundServicesConfigStore(string? configFilePath = null)
    {
        ConfigFilePath = string.IsNullOrWhiteSpace(configFilePath)
            ? GetDefaultConfigPath()
            : configFilePath;
    }

    public static string GetDefaultConfigPath()
    {
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(localAppData, "Grail", "background_services_config.json");
    }

    public BackgroundServicesSettings LoadSettings()
    {
        if (!File.Exists(ConfigFilePath))
        {
            return BackgroundServicesSettings.Default;
        }

        try
        {
            string json = File.ReadAllText(ConfigFilePath, Encoding.UTF8);
            BackgroundServicesSettings? parsed = JsonSerializer.Deserialize<BackgroundServicesSettings>(json, JsonOptions);
            return Normalize(parsed ?? BackgroundServicesSettings.Default);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return BackgroundServicesSettings.Default;
        }
    }

    public BackgroundServicesSettings SaveSettings(BackgroundServicesSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        if (!settings.TryValidate(out string? error))
        {
            throw new ArgumentException(error, nameof(settings));
        }

        BackgroundServicesSettings normalized = Normalize(settings);
        string? directory = Path.GetDirectoryName(ConfigFilePath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        string tempPath = ConfigFilePath + ".tmp." + Guid.NewGuid().ToString("N");
        try
        {
            byte[] bytes = Utf8NoBom.GetBytes(JsonSerializer.Serialize(normalized, JsonOptions));
            File.WriteAllBytes(tempPath, bytes);
            File.Move(tempPath, ConfigFilePath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                try
                {
                    File.Delete(tempPath);
                }
                catch
                {
                    // Best-effort temp cleanup.
                }
            }
        }

        return normalized;
    }

    public static BackgroundServicesSettings Normalize(BackgroundServicesSettings settings)
    {
        int backendPort = BackgroundServicesSettings.IsValidPort(settings.BackendPort)
            ? settings.BackendPort
            : BackgroundServicesSettings.DefaultBackendPort;

        int frontendPort = BackgroundServicesSettings.IsValidPort(settings.FrontendPort)
            ? settings.FrontendPort
            : BackgroundServicesSettings.DefaultFrontendPort;

        if (backendPort == frontendPort)
        {
            backendPort = BackgroundServicesSettings.DefaultBackendPort;
            frontendPort = BackgroundServicesSettings.DefaultFrontendPort;
        }

        return new BackgroundServicesSettings
        {
            Enabled = settings.Enabled,
            BackendEnabled = settings.BackendEnabled,
            FrontendEnabled = settings.FrontendEnabled,
            BackendPort = backendPort,
            FrontendPort = frontendPort,
            StartAppMinimized = settings.StartAppMinimized,
            BackendWorkingDirectory = string.IsNullOrWhiteSpace(settings.BackendWorkingDirectory)
                ? null
                : settings.BackendWorkingDirectory.Trim(),
            FrontendWorkingDirectory = string.IsNullOrWhiteSpace(settings.FrontendWorkingDirectory)
                ? null
                : settings.FrontendWorkingDirectory.Trim()
        };
    }
}

