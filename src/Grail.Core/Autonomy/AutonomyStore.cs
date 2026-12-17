using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Grail.Core.Autonomy;

/// <summary>
/// Thread-safe, atomic JSON persistence for safe autonomy state (leases, folder rules, away queue)
/// outside the repository in %LOCALAPPDATA%\Grail\autonomy\. Stores zero secrets.
/// </summary>
public sealed class AutonomyStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly object _sync = new();

    public string BaseDirectory { get; }
    public string LeasesFilePath { get; }
    public string FolderRulesFilePath { get; }
    public string AwayQueueFilePath { get; }

    public AutonomyStore(string? baseDirectory = null)
    {
        BaseDirectory = string.IsNullOrWhiteSpace(baseDirectory)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Grail", "autonomy")
            : baseDirectory;

        LeasesFilePath = Path.Combine(BaseDirectory, "leases.json");
        FolderRulesFilePath = Path.Combine(BaseDirectory, "folder_rules.json");
        AwayQueueFilePath = Path.Combine(BaseDirectory, "away_queue.json");
    }

    public List<AuthorizationLease> LoadLeases()
    {
        lock (_sync)
        {
            PersistedLeases? dto = ReadJson<PersistedLeases>(LeasesFilePath);
            return dto?.Leases is { Count: > 0 } ? new List<AuthorizationLease>(dto.Leases) : [];
        }
    }

    public void SaveLeases(IReadOnlyList<AuthorizationLease> leases)
    {
        ArgumentNullException.ThrowIfNull(leases);
        lock (_sync)
        {
            WriteJsonAtomic(LeasesFilePath, new PersistedLeases(leases));
        }
    }

    public List<FolderAccessRule> LoadFolderRules()
    {
        lock (_sync)
        {
            PersistedFolderRules? dto = ReadJson<PersistedFolderRules>(FolderRulesFilePath);
            return dto?.Rules is { Count: > 0 } ? new List<FolderAccessRule>(dto.Rules) : [];
        }
    }

    public void SaveFolderRules(IReadOnlyList<FolderAccessRule> rules)
    {
        ArgumentNullException.ThrowIfNull(rules);
        lock (_sync)
        {
            WriteJsonAtomic(FolderRulesFilePath, new PersistedFolderRules(rules));
        }
    }

    public (AwayModeState State, List<AwayTaskItem> Tasks) LoadAwayQueue()
    {
        lock (_sync)
        {
            PersistedAwayQueue? dto = ReadJson<PersistedAwayQueue>(AwayQueueFilePath);
            AwayModeState state = dto?.State ?? AwayModeState.Default;
            List<AwayTaskItem> tasks = dto?.Tasks is { Count: > 0 } ? new List<AwayTaskItem>(dto.Tasks) : [];
            return (state, tasks);
        }
    }

    public void SaveAwayQueue(AwayModeState state, IReadOnlyList<AwayTaskItem> tasks)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(tasks);
        lock (_sync)
        {
            WriteJsonAtomic(AwayQueueFilePath, new PersistedAwayQueue(state, tasks));
        }
    }

    private static T? ReadJson<T>(string path) where T : class
    {
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            string json = File.ReadAllText(path, Encoding.UTF8);
            return JsonSerializer.Deserialize<T>(json, JsonOptions);
        }
        catch
        {
            return null;
        }
    }

    private static void WriteJsonAtomic<T>(string path, T payload)
    {
        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        string tempPath = path + ".tmp";
        string json = JsonSerializer.Serialize(payload, JsonOptions);
        File.WriteAllText(tempPath, json, Encoding.UTF8);
        File.Move(tempPath, path, overwrite: true);
    }

    private sealed record PersistedLeases([property: JsonPropertyName("leases")] IReadOnlyList<AuthorizationLease> Leases);
    private sealed record PersistedFolderRules([property: JsonPropertyName("rules")] IReadOnlyList<FolderAccessRule> Rules);
    private sealed record PersistedAwayQueue(
        [property: JsonPropertyName("state")] AwayModeState State,
        [property: JsonPropertyName("tasks")] IReadOnlyList<AwayTaskItem> Tasks);
}
