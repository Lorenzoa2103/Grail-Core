using System.Text;
using System.Text.Json;

namespace Grail.Core.Memory;

/// <summary>
/// Thread-safe atomic JSON persistence for the 4-layer local memory under %LOCALAPPDATA%\Grail\memory.
/// Never stores files inside the repository.
/// </summary>
public sealed class MemoryStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    private readonly Lock _sync = new();

    public string MemoryDirectory { get; }
    public string SettingsPath { get; }
    public string LongTermPath { get; }
    public string HabitsPath { get; }
    public string PersonaCardPath { get; }
    public string EpisodicSummariesPath { get; }

    public MemoryStore(string? memoryDirectory = null)
    {
        MemoryDirectory = string.IsNullOrWhiteSpace(memoryDirectory)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Grail", "memory")
            : memoryDirectory;

        SettingsPath = Path.Combine(MemoryDirectory, "settings.json");
        LongTermPath = Path.Combine(MemoryDirectory, "long_term.json");
        HabitsPath = Path.Combine(MemoryDirectory, "habits.json");
        PersonaCardPath = Path.Combine(MemoryDirectory, "persona_card.json");
        EpisodicSummariesPath = Path.Combine(MemoryDirectory, "episodic_summaries.json");
    }

    public MemorySettings LoadSettings() => ReadJson(SettingsPath, MemorySettings.Default);
    public void SaveSettings(MemorySettings settings) => WriteJson(SettingsPath, settings ?? MemorySettings.Default);

    public List<MemoryFact> LoadFacts() => ReadJson(LongTermPath, new List<MemoryFact>());
    public void SaveFacts(IReadOnlyList<MemoryFact> facts) => WriteJson(LongTermPath, facts);

    public HabitProfile LoadHabits()
    {
        HabitProfile loaded = ReadJson(HabitsPath, HabitProfile.Empty());
        return loaded with
        {
            TopicCounts = loaded.TopicCounts is null
                ? new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, int>(loaded.TopicCounts, StringComparer.OrdinalIgnoreCase),
            ToolCounts = loaded.ToolCounts is null
                ? new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, int>(loaded.ToolCounts, StringComparer.OrdinalIgnoreCase),
            HourBucketCounts = loaded.HourBucketCounts is null
                ? new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, int>(loaded.HourBucketCounts, StringComparer.OrdinalIgnoreCase)
        };
    }

    public void SaveHabits(HabitProfile profile) => WriteJson(HabitsPath, profile ?? HabitProfile.Empty());

    public PersonaCard LoadPersonaCard() => ReadJson(PersonaCardPath, PersonaCard.Default);
    public void SavePersonaCard(PersonaCard card) => WriteJson(PersonaCardPath, card ?? PersonaCard.Default);

    public Dictionary<string, EpisodicSummary> LoadSummaries()
    {
        var loaded = ReadJson(EpisodicSummariesPath, new Dictionary<string, EpisodicSummary>());
        return new Dictionary<string, EpisodicSummary>(loaded, StringComparer.Ordinal);
    }

    public void SaveSummaries(IReadOnlyDictionary<string, EpisodicSummary> summaries) =>
        WriteJson(EpisodicSummariesPath, summaries);

    private T ReadJson<T>(string path, T fallback)
    {
        lock (_sync)
        {
            if (!File.Exists(path))
            {
                return fallback;
            }

            try
            {
                string json = File.ReadAllText(path, Encoding.UTF8);
                T? parsed = JsonSerializer.Deserialize<T>(json, JsonOptions);
                return parsed is null ? fallback : parsed;
            }
            catch
            {
                return fallback;
            }
        }
    }

    private void WriteJson<T>(string path, T value)
    {
        lock (_sync)
        {
            Directory.CreateDirectory(MemoryDirectory);
            string tempPath = path + ".tmp";
            File.WriteAllText(tempPath, JsonSerializer.Serialize(value, JsonOptions), Encoding.UTF8);
            File.Move(tempPath, path, overwrite: true);
        }
    }
}

