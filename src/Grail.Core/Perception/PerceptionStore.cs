using System.Text;
using System.Text.Json;

namespace Grail.Core.Perception;

/// <summary>
/// Atomic JSON storage for perception settings, notification budget state,
/// rolling metadata-only events, and local reminders under %LOCALAPPDATA%\Grail\perception.
/// </summary>
public sealed class PerceptionStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private readonly Lock _sync = new();

    public string BaseDirectory { get; }
    public string ConfigPath { get; }
    public string StatePath { get; }
    public string EventsPath { get; }
    public string RemindersPath { get; }

    public PerceptionStore(string? baseDirectory = null)
    {
        BaseDirectory = string.IsNullOrWhiteSpace(baseDirectory)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Grail", "perception")
            : baseDirectory;
        ConfigPath = Path.Combine(BaseDirectory, "perception_config.json");
        StatePath = Path.Combine(BaseDirectory, "perception_state.json");
        EventsPath = Path.Combine(BaseDirectory, "perception_events.json");
        RemindersPath = Path.Combine(BaseDirectory, "perception_reminders.json");
    }

    public PerceptionSettings LoadSettings() =>
        ReadOrDefault(ConfigPath, () => PerceptionSettings.Default, s => s.Normalize());

    public PerceptionSettings SaveSettings(PerceptionSettings settings)
    {
        PerceptionSettings normalized = (settings ?? PerceptionSettings.Default).Normalize();
        WriteAtomic(ConfigPath, normalized);
        return normalized;
    }

    public NotificationBudgetState LoadState() =>
        ReadOrDefault(StatePath, () => CloneState(NotificationBudgetState.Empty), CloneState);

    public NotificationBudgetState SaveState(NotificationBudgetState state)
    {
        NotificationBudgetState safe = CloneState(state ?? NotificationBudgetState.Empty);
        WriteAtomic(StatePath, safe);
        return safe;
    }

    public IReadOnlyList<PerceptionEvent> LoadEvents() =>
        ReadOrDefault<List<PerceptionEvent>>(EventsPath, () => [], list => list.TakeLast(PerceptionDefaults.MaxRetainedEvents).ToList());

    public void AppendEvent(PerceptionEvent evt)
    {
        ArgumentNullException.ThrowIfNull(evt);
        lock (_sync)
        {
            List<PerceptionEvent> current = ReadOrDefaultUnsafe<List<PerceptionEvent>>(EventsPath, () => []);
            current.Add(evt);
            if (current.Count > PerceptionDefaults.MaxRetainedEvents)
            {
                current = current.Skip(current.Count - PerceptionDefaults.MaxRetainedEvents).ToList();
            }

            WriteAtomicUnsafe(EventsPath, current);
        }
    }

    public IReadOnlyList<ReminderItem> LoadReminders() =>
        ReadOrDefault<List<ReminderItem>>(RemindersPath, () => [], list => list);

    public void SaveReminders(IReadOnlyList<ReminderItem> reminders)
    {
        ArgumentNullException.ThrowIfNull(reminders);
        WriteAtomic(RemindersPath, reminders.ToList());
    }

    public string ExportMetadataJson(DateTimeOffset exportedUtc)
    {
        lock (_sync)
        {
            var payload = new PerceptionExportPayload(
                ExportedUtc: exportedUtc,
                PrivacyNote: "Esportazione di soli metadati e aggregati locali. Nessun contenuto di file, email, schermo o segreto.",
                Settings: ReadOrDefaultUnsafe(ConfigPath, () => PerceptionSettings.Default).Normalize(),
                BudgetState: CloneState(ReadOrDefaultUnsafe(StatePath, () => NotificationBudgetState.Empty)),
                RecentEvents: ReadOrDefaultUnsafe<List<PerceptionEvent>>(EventsPath, () => []),
                Reminders: ReadOrDefaultUnsafe<List<ReminderItem>>(RemindersPath, () => []));
            return JsonSerializer.Serialize(payload, JsonOptions);
        }
    }

    public int ClearData(bool includeReminders = false)
    {
        lock (_sync)
        {
            int removed = 0;
            removed += DeleteIfExists(EventsPath) ? 1 : 0;
            removed += DeleteIfExists(StatePath) ? 1 : 0;
            if (includeReminders)
            {
                removed += DeleteIfExists(RemindersPath) ? 1 : 0;
            }

            return removed;
        }
    }

    private T ReadOrDefault<T>(string path, Func<T> fallback, Func<T, T> postProcess)
    {
        lock (_sync)
        {
            return postProcess(ReadOrDefaultUnsafe(path, fallback));
        }
    }

    private static T ReadOrDefaultUnsafe<T>(string path, Func<T> fallback)
    {
        if (!File.Exists(path))
        {
            return fallback();
        }

        try
        {
            string json = File.ReadAllText(path, Encoding.UTF8);
            T? parsed = JsonSerializer.Deserialize<T>(json, JsonOptions);
            return parsed is not null ? parsed : fallback();
        }
        catch
        {
            return fallback();
        }
    }

    private void WriteAtomic<T>(string path, T value)
    {
        lock (_sync)
        {
            WriteAtomicUnsafe(path, value);
        }
    }

    private void WriteAtomicUnsafe<T>(string path, T value)
    {
        Directory.CreateDirectory(BaseDirectory);
        string tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(value, JsonOptions), Utf8NoBom);
        File.Move(tmp, path, overwrite: true);
    }

    private static bool DeleteIfExists(string path)
    {
        if (!File.Exists(path))
        {
            return false;
        }

        File.Delete(path);
        return true;
    }

    private static NotificationBudgetState CloneState(NotificationBudgetState state) => new(
        LocalDate: state.LocalDate ?? string.Empty,
        SentTodayCount: Math.Max(0, state.SentTodayCount),
        RecentDedupKeys: state.RecentDedupKeys is null
            ? new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal)
            : new Dictionary<string, DateTimeOffset>(state.RecentDedupKeys, StringComparer.Ordinal),
        PendingGrouped: state.PendingGrouped is null
            ? []
            : [.. state.PendingGrouped],
        LastGroupFlushUtc: state.LastGroupFlushUtc,
        LastBriefingLocalDate: state.LastBriefingLocalDate,
        FolderSizeBaselinesMb: state.FolderSizeBaselinesMb is null
            ? new Dictionary<string, double>(StringComparer.Ordinal)
            : new Dictionary<string, double>(state.FolderSizeBaselinesMb, StringComparer.Ordinal));
}

