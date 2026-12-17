using System.Text;
using System.Text.Json;

namespace Grail.Core.Mcp;

/// <summary>
/// Thread-safe atomic JSON persistence for <see cref="McpClientConfig"/> under %LOCALAPPDATA%\Grail\mcp-client-config.json.
/// </summary>
public sealed class McpClientConfigStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private readonly Lock _sync = new();

    public string ConfigPath { get; }

    public McpClientConfigStore(string? configPath = null)
    {
        ConfigPath = string.IsNullOrWhiteSpace(configPath)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Grail",
                McpClientDefaults.ConfigFileName)
            : configPath;
    }

    public McpClientConfig Load()
    {
        lock (_sync)
        {
            if (!File.Exists(ConfigPath))
            {
                return McpClientConfig.Default;
            }

            try
            {
                string json = File.ReadAllText(ConfigPath, Encoding.UTF8);
                McpClientConfig? parsed = JsonSerializer.Deserialize<McpClientConfig>(json, JsonOptions);
                return (parsed ?? McpClientConfig.Default).Normalize();
            }
            catch
            {
                return McpClientConfig.Default;
            }
        }
    }

    public McpClientConfig Save(McpClientConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        McpClientConfig normalized = config.Normalize();

        lock (_sync)
        {
            string? dir = Path.GetDirectoryName(ConfigPath);
            if (!string.IsNullOrWhiteSpace(dir))
            {
                Directory.CreateDirectory(dir);
            }

            string temp = ConfigPath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(normalized, JsonOptions), Utf8NoBom);
            File.Move(temp, ConfigPath, overwrite: true);
        }

        return normalized;
    }
}

