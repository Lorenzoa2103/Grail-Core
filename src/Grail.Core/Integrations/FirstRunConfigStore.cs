using System.Text.Json;
using System.Text.Json.Serialization;

namespace Grail.Core.Integrations;

/// <summary>
/// Tracks whether the guided first-run onboarding wizard has been completed or dismissed.
/// </summary>
public sealed record FirstRunState(
    [property: JsonPropertyName("completed")] bool Completed = false,
    [property: JsonPropertyName("completed_utc")] DateTimeOffset? CompletedUtc = null,
    [property: JsonPropertyName("advanced_settings_visible")] bool AdvancedSettingsVisible = false)
{
    public static readonly FirstRunState Default = new();
}

public sealed class FirstRunConfigStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly Lock _gate = new();
    private readonly string _filePath;

    public FirstRunConfigStore(string? filePath = null)
    {
        _filePath = string.IsNullOrWhiteSpace(filePath)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Grail", "onboarding.json")
            : filePath;
    }

    public FirstRunState Load()
    {
        lock (_gate)
        {
            if (!File.Exists(_filePath))
            {
                return FirstRunState.Default;
            }

            try
            {
                return JsonSerializer.Deserialize<FirstRunState>(File.ReadAllText(_filePath), JsonOptions) ?? FirstRunState.Default;
            }
            catch
            {
                return FirstRunState.Default;
            }
        }
    }

    public FirstRunState Save(FirstRunState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        lock (_gate)
        {
            string? dir = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrWhiteSpace(dir))
            {
                Directory.CreateDirectory(dir);
            }

            string tmp = _filePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(state, JsonOptions));
            File.Move(tmp, _filePath, overwrite: true);
            return state;
        }
    }
}
