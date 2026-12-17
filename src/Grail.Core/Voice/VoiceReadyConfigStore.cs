using System.Text;
using System.Text.Json;

namespace Grail.Core.Voice;

/// <summary>
/// Persists <see cref="VoiceReadySettings"/> atomically in %LOCALAPPDATA%\Grail\voice\voice-ready.json.
/// Always defaults to opt-in disabled (wake word off, voicechat off, no saved recordings).
/// </summary>
public sealed class VoiceReadyConfigStore
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true
    };

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    public string FilePath { get; }

    public VoiceReadyConfigStore(string? filePath = null)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            FilePath = Path.Combine(localAppData, "Grail", "voice", "voice-ready.json");
        }
        else
        {
            FilePath = filePath;
        }
    }

    public VoiceReadySettings Load()
    {
        try
        {
            if (!File.Exists(FilePath))
            {
                return VoiceReadySettings.Default;
            }

            string json = File.ReadAllText(FilePath, Encoding.UTF8);
            VoiceReadySettings? loaded = JsonSerializer.Deserialize<VoiceReadySettings>(json, JsonOptions);
            return (loaded ?? VoiceReadySettings.Default).Normalize();
        }
        catch
        {
            return VoiceReadySettings.Default;
        }
    }

    public VoiceReadySettings Save(VoiceReadySettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        VoiceReadySettings normalized = settings.Normalize();

        string? directory = Path.GetDirectoryName(FilePath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        string tempPath = $"{FilePath}.{Guid.NewGuid():N}.tmp";
        string json = JsonSerializer.Serialize(normalized, JsonOptions);
        File.WriteAllText(tempPath, json, Utf8NoBom);
        File.Move(tempPath, FilePath, overwrite: true);
        return normalized;
    }
}
