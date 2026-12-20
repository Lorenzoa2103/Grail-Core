using System.Text;
using System.Text.Json;

namespace Grail.Core.Vision;

/// <summary>
/// Persists <see cref="CopilotEyesSettings"/> atomically in %LOCALAPPDATA%\Grail\vision\copilot-eyes.json.
/// Occhi pronti su richiesta (Task 76): nessuna scansione continua, nessuna impostazione immagine.
/// </summary>
public sealed class CopilotEyesConfigStore
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true
    };

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    public string FilePath { get; }

    public CopilotEyesConfigStore(string? filePath = null)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            FilePath = Path.Combine(localAppData, "Grail", "vision", "copilot-eyes.json");
        }
        else
        {
            FilePath = filePath;
        }
    }

    public CopilotEyesSettings Load()
    {
        try
        {
            if (!File.Exists(FilePath))
            {
                return CopilotEyesSettings.Default;
            }

            string json = File.ReadAllText(FilePath, Encoding.UTF8);
            CopilotEyesSettings? loaded = JsonSerializer.Deserialize<CopilotEyesSettings>(json, JsonOptions);
            return (loaded ?? CopilotEyesSettings.Default).Normalize();
        }
        catch
        {
            return CopilotEyesSettings.Default;
        }
    }

    public CopilotEyesSettings Save(CopilotEyesSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        CopilotEyesSettings normalized = settings.Normalize();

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

