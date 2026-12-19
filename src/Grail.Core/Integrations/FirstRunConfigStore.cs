using System.Text.Json;
using System.Text.Json.Serialization;

namespace Grail.Core.Integrations;

/// <summary>
/// Tracks whether the guided first-run onboarding wizard has been completed or dismissed.
/// </summary>
public sealed record FirstRunState(
    [property: JsonPropertyName("completed")] bool Completed = false,
    [property: JsonPropertyName("completed_utc")] DateTimeOffset? CompletedUtc = null,
    [property: JsonPropertyName("advanced_settings_visible")] bool AdvancedSettingsVisible = false,
    // Task 69: null = mai scelto, quindi Impostazioni mostra tutte le voci in
    // ordine come "apri tutte". Appena l'utente cambia il toggle, la scelta
    // viene salvata e rispettata a ogni riavvio.
    [property: JsonPropertyName("settings_all_visible")] bool? SettingsAllVisible = null,
    // Task 69: chiavi delle impostazioni fissate in alto col pin, salvate subito.
    [property: JsonPropertyName("pinned_settings_keys")] IReadOnlyList<string>? PinnedSettingsKeys = null,
    // Task 68: la proiezione schermo dashboard parte attiva da sola; resta
    // spenta ai riavvii solo se l'utente l'ha spenta a mano in modo esplicito.
    [property: JsonPropertyName("screen_projection_manually_disabled")] bool ScreenProjectionManuallyDisabled = false)
{
    public static readonly FirstRunState Default = new();

    /// <summary>Tutte le impostazioni visibili salvo scelta esplicita contraria salvata.</summary>
    public bool ResolveSettingsAllVisible() => SettingsAllVisible ?? true;

    public bool IsSettingPinned(string key) =>
        PinnedSettingsKeys is not null &&
        PinnedSettingsKeys.Any(k => string.Equals(k, key, StringComparison.OrdinalIgnoreCase));

    /// <summary>Fissa/sfissa una voce mantenendo l'ordine di fissaggio.</summary>
    public FirstRunState TogglePinnedSetting(string key)
    {
        var keys = (PinnedSettingsKeys ?? [])
            .Where(k => !string.IsNullOrWhiteSpace(k))
            .ToList();
        int existing = keys.FindIndex(k => string.Equals(k, key, StringComparison.OrdinalIgnoreCase));
        if (existing >= 0)
        {
            keys.RemoveAt(existing);
        }
        else
        {
            keys.Add(key);
        }

        return this with { PinnedSettingsKeys = keys };
    }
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
