using System.Text.Json;

namespace Grail.Core.Presence;

/// <summary>
/// Persists JARVIS presence and floating widget settings outside the repository
/// in %LOCALAPPDATA%\Grail\presence_config.json (zero secrets, atomic writes).
/// </summary>
public sealed class PresenceConfigStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    public string ConfigFilePath { get; }

    public PresenceConfigStore(string? configFilePath = null)
    {
        string defaultDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Grail");

        ConfigFilePath = string.IsNullOrWhiteSpace(configFilePath)
            ? Path.Combine(defaultDir, "presence_config.json")
            : configFilePath;
    }

    public PresenceSettings LoadSettings()
    {
        if (!File.Exists(ConfigFilePath))
        {
            return PresenceSettings.Default;
        }

        try
        {
            string json = File.ReadAllText(ConfigFilePath);
            PresenceSettings? parsed = JsonSerializer.Deserialize<PresenceSettings>(json, JsonOptions);
            return (parsed ?? PresenceSettings.Default).Normalize();
        }
        catch
        {
            return PresenceSettings.Default;
        }
    }

    public PresenceSettings SaveSettings(PresenceSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        PresenceSettings normalized = settings.Normalize();

        string? dir = Path.GetDirectoryName(ConfigFilePath);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        string tempPath = ConfigFilePath + ".tmp";
        File.WriteAllText(tempPath, JsonSerializer.Serialize(normalized, JsonOptions));
        File.Move(tempPath, ConfigFilePath, overwrite: true);
        return normalized;
    }
}
