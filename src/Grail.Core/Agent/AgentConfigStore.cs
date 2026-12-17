using System.Text;
using System.Text.Json;

namespace Grail.Core.Agent;

/// <summary>
/// Thread-safe atomic JSON persistence for <see cref="AgentSettings"/> under %LOCALAPPDATA%\Grail\agent_config.json.
/// </summary>
public sealed class AgentConfigStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    private readonly Lock _sync = new();

    public string ConfigPath { get; }

    public AgentConfigStore(string? configPath = null)
    {
        ConfigPath = string.IsNullOrWhiteSpace(configPath)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Grail", "agent_config.json")
            : configPath;
    }

    public AgentSettings Load()
    {
        lock (_sync)
        {
            if (!File.Exists(ConfigPath))
            {
                return AgentSettings.Default;
            }

            try
            {
                string json = File.ReadAllText(ConfigPath, Encoding.UTF8);
                AgentSettings? parsed = JsonSerializer.Deserialize<AgentSettings>(json, JsonOptions);
                return (parsed ?? AgentSettings.Default).Normalize();
            }
            catch
            {
                return AgentSettings.Default;
            }
        }
    }

    public AgentSettings Save(AgentSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        AgentSettings normalized = settings.Normalize();

        lock (_sync)
        {
            string? dir = Path.GetDirectoryName(ConfigPath);
            if (!string.IsNullOrWhiteSpace(dir))
            {
                Directory.CreateDirectory(dir);
            }

            string tempPath = ConfigPath + ".tmp";
            File.WriteAllText(tempPath, JsonSerializer.Serialize(normalized, JsonOptions), Encoding.UTF8);
            File.Move(tempPath, ConfigPath, overwrite: true);
        }

        return normalized;
    }
}
