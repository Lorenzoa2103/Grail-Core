using System.Text.Json;

namespace Grail.Core.Observer;

/// <summary>
/// Persists background observer settings and hashed anti-spam/baseline state
/// outside the repository in %LOCALAPPDATA%\Grail\ (zero secrets, atomic writes).
/// </summary>
public sealed class ObserverStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    public string ConfigFilePath { get; }
    public string StateFilePath { get; }

    public ObserverStore(string? configFilePath = null, string? stateFilePath = null)
    {
        string defaultDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Grail");

        ConfigFilePath = string.IsNullOrWhiteSpace(configFilePath)
            ? Path.Combine(defaultDir, "observer_config.json")
            : configFilePath;

        StateFilePath = string.IsNullOrWhiteSpace(stateFilePath)
            ? Path.Combine(defaultDir, "observer_state.json")
            : stateFilePath;
    }

    public ObserverSettings LoadSettings()
    {
        if (!File.Exists(ConfigFilePath))
        {
            return ObserverSettings.Default;
        }

        try
        {
            string json = File.ReadAllText(ConfigFilePath);
            ObserverSettings? parsed = JsonSerializer.Deserialize<ObserverSettings>(json, JsonOptions);
            return (parsed ?? ObserverSettings.Default).Normalize();
        }
        catch
        {
            return ObserverSettings.Default;
        }
    }

    public ObserverSettings SaveSettings(ObserverSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ObserverSettings normalized = settings.Normalize();
        WriteAtomicJson(ConfigFilePath, normalized);
        return normalized;
    }

    public ObserverState LoadState()
    {
        if (!File.Exists(StateFilePath))
        {
            return ObserverState.Empty;
        }

        try
        {
            string json = File.ReadAllText(StateFilePath);
            return JsonSerializer.Deserialize<ObserverState>(json, JsonOptions) ?? ObserverState.Empty;
        }
        catch
        {
            return ObserverState.Empty;
        }
    }

    public void SaveState(ObserverState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        WriteAtomicJson(StateFilePath, state);
    }

    private static void WriteAtomicJson<T>(string path, T value)
    {
        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        string tempPath = path + ".tmp";
        string json = JsonSerializer.Serialize(value, JsonOptions);
        File.WriteAllText(tempPath, json);
        File.Move(tempPath, path, overwrite: true);
    }
}

