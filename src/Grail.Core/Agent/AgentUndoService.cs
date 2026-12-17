using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Grail.Core.Policy;
using Grail.Core.Settings;

namespace Grail.Core.Agent;

public enum AgentUndoEntryKind
{
    File,
    WindowsSetting
}

public enum AgentUndoEntryStatus
{
    Captured,
    Undone,
    Conflict,
    Failed
}

/// <summary>
/// Metadata-only journal record stored in journal.json (never stores file contents, raw paths, or secrets).
/// </summary>
public sealed record AgentUndoEntryMetadata(
    string EntryId,
    AgentUndoEntryKind Kind,
    string ToolName,
    string RedactedTarget,
    string TargetPathHashSha256,
    bool ExistedBefore,
    string? PreviousSha256,
    string? AfterSha256,
    string? SnapshotFileName,
    string? SettingId,
    string? SettingChangeId,
    AgentUndoEntryStatus Status,
    DateTimeOffset CapturedUtc,
    DateTimeOffset? UndoneUtc = null);

public sealed record AgentUndoRunRecord(
    string RunId,
    DateTimeOffset CreatedUtc,
    bool IsUndone,
    DateTimeOffset? UndoneUtc,
    List<AgentUndoEntryMetadata> Entries);

public sealed record AgentUndoResult(
    bool IsSuccess,
    string RunId,
    int RestoredCount,
    int ConflictCount,
    int FailedCount,
    string Message);

/// <summary>
/// Local snapshot-before-write undo manager for agent runs.
/// - Captures file bytes (up to 10 MB) and existence before any file modification, plus links Windows setting changes.
/// - Stores a strictly metadata-only journal.json (no file contents, no raw paths, no secrets).
/// - Keeps actual snapshot payloads strictly local under %LOCALAPPDATA%\Grail\agent-undo\snapshots\.
/// - Restores ONLY the items modified in the selected run, in reverse (LIFO) order, checking for external conflicts and kill switch.
/// </summary>
public sealed class AgentUndoService
{
    public const long MaxSnapshotBytes = 10 * 1024 * 1024;
    private const int MaxRetainedRuns = 25;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    private readonly Lock _sync = new();
    private readonly KillSwitch _killSwitch;
    private readonly ReversibleSettingsService? _settingsService;
    private readonly IAgentAuditSink? _auditSink;

    public string UndoDirectory { get; }
    public string JournalPath { get; }
    public string SnapshotsDirectory { get; }

    public AgentUndoService(
        KillSwitch killSwitch,
        ReversibleSettingsService? settingsService = null,
        string? undoDirectory = null,
        IAgentAuditSink? auditSink = null)
    {
        _killSwitch = killSwitch ?? throw new ArgumentNullException(nameof(killSwitch));
        _settingsService = settingsService;
        _auditSink = auditSink;

        UndoDirectory = string.IsNullOrWhiteSpace(undoDirectory)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Grail", "agent-undo")
            : undoDirectory;
        JournalPath = Path.Combine(UndoDirectory, "journal.json");
        SnapshotsDirectory = Path.Combine(UndoDirectory, "snapshots");
    }

    public string? GetLatestUndoableRunId()
    {
        lock (_sync)
        {
            List<AgentUndoRunRecord> runs = LoadJournalUnsafe();
            return runs
                .Where(r => !r.IsUndone && r.Entries.Any(e => e.Status == AgentUndoEntryStatus.Captured))
                .OrderByDescending(r => r.CreatedUtc)
                .Select(r => r.RunId)
                .FirstOrDefault();
        }
    }

    public IReadOnlyList<AgentUndoRunRecord> GetRecentRuns(int limit = 10)
    {
        lock (_sync)
        {
            return LoadJournalUnsafe()
                .OrderByDescending(r => r.CreatedUtc)
                .Take(Math.Max(1, limit))
                .ToList();
        }
    }

    /// <summary>
    /// Captures a file snapshot before a tool writes to <paramref name="filePath"/>.
    /// Returns the created EntryId, or null if skipped (e.g. invalid path or exceeds size cap).
    /// </summary>
    public string? CaptureFileBeforeWrite(string runId, string toolName, string filePath, string? allowedRoot = null)
    {
        if (string.IsNullOrWhiteSpace(runId) || string.IsNullOrWhiteSpace(filePath))
        {
            return null;
        }

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(filePath);
        }
        catch
        {
            return null;
        }

        if (!string.IsNullOrWhiteSpace(allowedRoot))
        {
            string fullRoot = Path.GetFullPath(allowedRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (!fullPath.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }
        }

        bool existed = File.Exists(fullPath);
        string entryId = Guid.NewGuid().ToString("N")[..16];
        string? prevHash = null;
        string? snapshotFileName = null;

        lock (_sync)
        {
            Directory.CreateDirectory(SnapshotsDirectory);

            if (existed)
            {
                var info = new FileInfo(fullPath);
                if (info.Length > MaxSnapshotBytes)
                {
                    _auditSink?.RecordAgentAudit(runId, "undo_snapshot_skipped", "Skipped", 0, 0, "FileTooLarge");
                    return null;
                }

                byte[] bytes = File.ReadAllBytes(fullPath);
                prevHash = ComputeSha256Hex(bytes);
                snapshotFileName = entryId + ".bin";
                string snapPath = Path.Combine(SnapshotsDirectory, snapshotFileName);
                File.WriteAllBytes(snapPath, bytes);
            }

            // Store the exact local target path strictly inside the local snapshots folder, never in journal.json.
            string targetFile = Path.Combine(SnapshotsDirectory, entryId + ".path");
            File.WriteAllText(targetFile, fullPath, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

            var entry = new AgentUndoEntryMetadata(
                EntryId: entryId,
                Kind: AgentUndoEntryKind.File,
                ToolName: toolName,
                RedactedTarget: AgentPlanDetector.RedactPath(fullPath),
                TargetPathHashSha256: ComputeSha256Hex(Encoding.UTF8.GetBytes(fullPath.ToLowerInvariant())),
                ExistedBefore: existed,
                PreviousSha256: prevHash,
                AfterSha256: null,
                SnapshotFileName: snapshotFileName,
                SettingId: null,
                SettingChangeId: null,
                Status: AgentUndoEntryStatus.Captured,
                CapturedUtc: DateTimeOffset.UtcNow);

            AppendEntryUnsafe(runId, entry);
        }

        _auditSink?.RecordAgentAudit(runId, "undo_snapshot", "Captured", 1, 0, $"kind=file,existed={existed}");
        return entryId;
    }

    public void RecordFileAfterWrite(string runId, string entryId, string filePath)
    {
        if (string.IsNullOrWhiteSpace(runId) || string.IsNullOrWhiteSpace(entryId) || string.IsNullOrWhiteSpace(filePath))
        {
            return;
        }

        string? afterHash = null;
        try
        {
            string fullPath = Path.GetFullPath(filePath);
            if (File.Exists(fullPath) && new FileInfo(fullPath).Length <= MaxSnapshotBytes)
            {
                afterHash = ComputeSha256Hex(File.ReadAllBytes(fullPath));
            }
        }
        catch
        {
            return;
        }

        lock (_sync)
        {
            List<AgentUndoRunRecord> runs = LoadJournalUnsafe();
            AgentUndoRunRecord? run = runs.FirstOrDefault(r => string.Equals(r.RunId, runId, StringComparison.Ordinal));
            if (run is null) return;
            int idx = run.Entries.FindIndex(e => string.Equals(e.EntryId, entryId, StringComparison.Ordinal));
            if (idx < 0) return;

            run.Entries[idx] = run.Entries[idx] with { AfterSha256 = afterHash };
            SaveJournalUnsafe(runs);
        }
    }

    public string? RecordSettingChange(string runId, string toolName, string settingId, string changeId)
    {
        if (string.IsNullOrWhiteSpace(runId) || string.IsNullOrWhiteSpace(changeId))
        {
            return null;
        }

        string entryId = Guid.NewGuid().ToString("N")[..16];
        var entry = new AgentUndoEntryMetadata(
            EntryId: entryId,
            Kind: AgentUndoEntryKind.WindowsSetting,
            ToolName: toolName,
            RedactedTarget: string.IsNullOrWhiteSpace(settingId) ? "impostazione" : settingId.Trim(),
            TargetPathHashSha256: ComputeSha256Hex(Encoding.UTF8.GetBytes($"setting:{settingId}:{changeId}")),
            ExistedBefore: true,
            PreviousSha256: null,
            AfterSha256: null,
            SnapshotFileName: null,
            SettingId: settingId,
            SettingChangeId: changeId,
            Status: AgentUndoEntryStatus.Captured,
            CapturedUtc: DateTimeOffset.UtcNow);

        lock (_sync)
        {
            AppendEntryUnsafe(runId, entry);
        }

        _auditSink?.RecordAgentAudit(runId, "undo_snapshot", "Captured", 1, 0, "kind=setting");
        return entryId;
    }

    public Task<AgentUndoResult> UndoLatestRunAsync(CancellationToken cancellationToken = default)
    {
        string? latest = GetLatestUndoableRunId();
        if (latest is null)
        {
            return Task.FromResult(new AgentUndoResult(false, string.Empty, 0, 0, 0, "Nessuna azione annullabile disponibile."));
        }

        return UndoRunAsync(latest, cancellationToken);
    }

    public async Task<AgentUndoResult> UndoRunAsync(string runId, CancellationToken cancellationToken = default)
    {
        if (_killSwitch.IsEngaged)
        {
            _auditSink?.RecordAgentAudit(runId, "undo_run", "BlockedKillSwitch", 0, 0, "KillSwitchActive");
            return new AgentUndoResult(false, runId, 0, 0, 0, "Ripristino bloccato dallo Stop emergenza.");
        }

        List<AgentUndoEntryMetadata> entriesToUndo;
        lock (_sync)
        {
            List<AgentUndoRunRecord> runs = LoadJournalUnsafe();
            AgentUndoRunRecord? run = runs.FirstOrDefault(r => string.Equals(r.RunId, runId, StringComparison.Ordinal));
            if (run is null || run.IsUndone)
            {
                return new AgentUndoResult(false, runId, 0, 0, 0, "Lavoro non trovato o già annullato.");
            }

            entriesToUndo = run.Entries
                .Where(e => e.Status == AgentUndoEntryStatus.Captured)
                .Reverse()
                .ToList();
        }

        if (entriesToUndo.Count == 0)
        {
            return new AgentUndoResult(false, runId, 0, 0, 0, "Nessuna modifica annullabile in questo lavoro.");
        }

        int restored = 0;
        int conflicts = 0;
        int failed = 0;

        foreach (AgentUndoEntryMetadata entry in entriesToUndo)
        {
            if (_killSwitch.IsEngaged)
            {
                _auditSink?.RecordAgentAudit(runId, "undo_run", "BlockedKillSwitch", restored, 0, "KillSwitchMidUndo");
                return new AgentUndoResult(false, runId, restored, conflicts, failed + 1, "Ripristino interrotto dallo Stop emergenza.");
            }

            AgentUndoEntryStatus newStatus;
            if (entry.Kind == AgentUndoEntryKind.File)
            {
                newStatus = RestoreFileEntry(entry);
            }
            else if (entry.Kind == AgentUndoEntryKind.WindowsSetting)
            {
                newStatus = await RestoreSettingEntryAsync(entry, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                newStatus = AgentUndoEntryStatus.Failed;
            }

            switch (newStatus)
            {
                case AgentUndoEntryStatus.Undone:
                    restored++;
                    break;
                case AgentUndoEntryStatus.Conflict:
                    conflicts++;
                    break;
                default:
                    failed++;
                    break;
            }

            UpdateEntryStatus(runId, entry.EntryId, newStatus);
        }

        bool allOk = conflicts == 0 && failed == 0 && restored > 0;
        if (allOk || (conflicts == 0 && failed == 0))
        {
            MarkRunUndone(runId);
        }

        string msg = allOk
            ? $"Ripristinate {restored} modifiche del lavoro."
            : $"Ripristino parziale: {restored} ripristinate, {conflicts} conflitti (modificate fuori da Grail), {failed} errori.";

        _auditSink?.RecordAgentAudit(runId, "undo_run", allOk ? "Undone" : "Partial", restored, 0, $"restored={restored},conflicts={conflicts},failed={failed}");
        return new AgentUndoResult(allOk, runId, restored, conflicts, failed, msg);
    }

    private AgentUndoEntryStatus RestoreFileEntry(AgentUndoEntryMetadata entry)
    {
        string targetMetaPath = Path.Combine(SnapshotsDirectory, entry.EntryId + ".path");
        if (!File.Exists(targetMetaPath))
        {
            return AgentUndoEntryStatus.Failed;
        }

        try
        {
            string targetPath = File.ReadAllText(targetMetaPath, Encoding.UTF8).Trim();
            if (string.IsNullOrWhiteSpace(targetPath))
            {
                return AgentUndoEntryStatus.Failed;
            }

            // Verify target path hash matches the metadata journal.
            string actualPathHash = ComputeSha256Hex(Encoding.UTF8.GetBytes(targetPath.ToLowerInvariant()));
            if (!string.Equals(actualPathHash, entry.TargetPathHashSha256, StringComparison.OrdinalIgnoreCase))
            {
                return AgentUndoEntryStatus.Failed;
            }

            // Conflict check: if we recorded AfterSha256 and the file was altered externally, refuse to overwrite.
            if (!string.IsNullOrWhiteSpace(entry.AfterSha256) && File.Exists(targetPath))
            {
                string currentHash = ComputeSha256Hex(File.ReadAllBytes(targetPath));
                if (!string.Equals(currentHash, entry.AfterSha256, StringComparison.OrdinalIgnoreCase))
                {
                    return AgentUndoEntryStatus.Conflict;
                }
            }

            if (entry.ExistedBefore)
            {
                if (string.IsNullOrWhiteSpace(entry.SnapshotFileName))
                {
                    return AgentUndoEntryStatus.Failed;
                }

                string snapPath = Path.Combine(SnapshotsDirectory, entry.SnapshotFileName);
                if (!File.Exists(snapPath))
                {
                    return AgentUndoEntryStatus.Failed;
                }

                byte[] originalBytes = File.ReadAllBytes(snapPath);
                string? parent = Path.GetDirectoryName(targetPath);
                if (!string.IsNullOrWhiteSpace(parent))
                {
                    Directory.CreateDirectory(parent);
                }

                string tempTarget = targetPath + ".grail_undo_tmp";
                File.WriteAllBytes(tempTarget, originalBytes);
                File.Move(tempTarget, targetPath, overwrite: true);
            }
            else
            {
                if (File.Exists(targetPath))
                {
                    File.Delete(targetPath);
                }
            }

            TryDeleteSnapshotFiles(entry);
            return AgentUndoEntryStatus.Undone;
        }
        catch
        {
            return AgentUndoEntryStatus.Failed;
        }
    }

    private async Task<AgentUndoEntryStatus> RestoreSettingEntryAsync(AgentUndoEntryMetadata entry, CancellationToken cancellationToken)
    {
        if (_settingsService is null || string.IsNullOrWhiteSpace(entry.SettingChangeId))
        {
            return AgentUndoEntryStatus.Failed;
        }

        SettingsOperationResult res = await _settingsService
            .UndoAsync(entry.SettingChangeId, triggerSource: "agent_undo", cancellationToken)
            .ConfigureAwait(false);

        return res.Outcome switch
        {
            SettingsOperationOutcome.Undone => AgentUndoEntryStatus.Undone,
            SettingsOperationOutcome.BlockedConflict => AgentUndoEntryStatus.Conflict,
            _ => AgentUndoEntryStatus.Failed
        };
    }

    private void AppendEntryUnsafe(string runId, AgentUndoEntryMetadata entry)
    {
        List<AgentUndoRunRecord> runs = LoadJournalUnsafe();
        AgentUndoRunRecord? run = runs.FirstOrDefault(r => string.Equals(r.RunId, runId, StringComparison.Ordinal));
        if (run is null)
        {
            run = new AgentUndoRunRecord(runId, DateTimeOffset.UtcNow, IsUndone: false, UndoneUtc: null, Entries: []);
            runs.Add(run);
        }

        run.Entries.Add(entry);
        PruneOldRunsUnsafe(runs);
        SaveJournalUnsafe(runs);
    }

    private void UpdateEntryStatus(string runId, string entryId, AgentUndoEntryStatus status)
    {
        lock (_sync)
        {
            List<AgentUndoRunRecord> runs = LoadJournalUnsafe();
            AgentUndoRunRecord? run = runs.FirstOrDefault(r => string.Equals(r.RunId, runId, StringComparison.Ordinal));
            if (run is null) return;
            int idx = run.Entries.FindIndex(e => string.Equals(e.EntryId, entryId, StringComparison.Ordinal));
            if (idx < 0) return;

            run.Entries[idx] = run.Entries[idx] with
            {
                Status = status,
                UndoneUtc = status == AgentUndoEntryStatus.Undone ? DateTimeOffset.UtcNow : run.Entries[idx].UndoneUtc
            };
            SaveJournalUnsafe(runs);
        }
    }

    private void MarkRunUndone(string runId)
    {
        lock (_sync)
        {
            List<AgentUndoRunRecord> runs = LoadJournalUnsafe();
            int idx = runs.FindIndex(r => string.Equals(r.RunId, runId, StringComparison.Ordinal));
            if (idx < 0) return;
            runs[idx] = runs[idx] with { IsUndone = true, UndoneUtc = DateTimeOffset.UtcNow };
            SaveJournalUnsafe(runs);
        }
    }

    private void PruneOldRunsUnsafe(List<AgentUndoRunRecord> runs)
    {
        if (runs.Count <= MaxRetainedRuns)
        {
            return;
        }

        var ordered = runs.OrderByDescending(r => r.CreatedUtc).ToList();
        var toRemove = ordered.Skip(MaxRetainedRuns).ToList();
        foreach (AgentUndoRunRecord old in toRemove)
        {
            foreach (AgentUndoEntryMetadata entry in old.Entries)
            {
                TryDeleteSnapshotFiles(entry);
            }

            runs.Remove(old);
        }
    }

    private void TryDeleteSnapshotFiles(AgentUndoEntryMetadata entry)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(entry.SnapshotFileName))
            {
                string snap = Path.Combine(SnapshotsDirectory, entry.SnapshotFileName);
                if (File.Exists(snap)) File.Delete(snap);
            }

            string meta = Path.Combine(SnapshotsDirectory, entry.EntryId + ".path");
            if (File.Exists(meta)) File.Delete(meta);
        }
        catch
        {
            // Best-effort cleanup of local snapshot payload.
        }
    }

    private List<AgentUndoRunRecord> LoadJournalUnsafe()
    {
        if (!File.Exists(JournalPath))
        {
            return [];
        }

        try
        {
            string json = File.ReadAllText(JournalPath, Encoding.UTF8);
            return JsonSerializer.Deserialize<List<AgentUndoRunRecord>>(json, JsonOptions) ?? [];
        }
        catch
        {
            return [];
        }
    }

    private void SaveJournalUnsafe(List<AgentUndoRunRecord> runs)
    {
        Directory.CreateDirectory(UndoDirectory);
        string temp = JournalPath + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(runs, JsonOptions), Encoding.UTF8);
        File.Move(temp, JournalPath, overwrite: true);
    }

    private static string ComputeSha256Hex(byte[] data) =>
        Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();
}
