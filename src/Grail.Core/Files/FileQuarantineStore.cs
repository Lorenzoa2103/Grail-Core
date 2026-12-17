using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Grail.Core.Agent;
using Grail.Core.FileNavigation;
using Grail.Core.Policy;

namespace Grail.Core.Files;

public enum QuarantineEntryStatus
{
    Quarantined,
    Restored,
    Purged
}

/// <summary>
/// Metadata-only record saved in index.json (never stores raw paths, file contents, or secrets).
/// </summary>
public sealed record QuarantineEntryMetadata(
    string Id,
    string FileName,
    string RedactedTarget,
    string OriginalPathHashSha256,
    long SizeBytes,
    string? Sha256,
    string Reason,
    QuarantineEntryStatus Status,
    DateTimeOffset QuarantinedUtc,
    DateTimeOffset? RestoredUtc = null,
    DateTimeOffset? PurgedUtc = null);

public sealed record QuarantineOperationResult(
    bool IsSuccess,
    string? QuarantineId,
    string? RedactedTarget,
    string Message);

/// <summary>
/// Restorable local quarantine store under %LOCALAPPDATA%\Grail\quarantine.
/// Keeps index.json strictly metadata-only; original paths and file payloads stay strictly local
/// in &lt;id&gt;.path and &lt;id&gt;.bin files. Permanent deletion requires explicit confirmation.
/// </summary>
public sealed class FileQuarantineStore
{
    private const int MaxRetainedEntries = 200;
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private readonly Lock _sync = new();
    private readonly KillSwitch _killSwitch;
    private readonly SharedKillSwitchState? _sharedKillSwitch;

    public string QuarantineDirectory { get; }
    public string IndexPath { get; }

    public FileQuarantineStore(
        KillSwitch killSwitch,
        string? quarantineDirectory = null,
        SharedKillSwitchState? sharedKillSwitch = null)
    {
        _killSwitch = killSwitch ?? throw new ArgumentNullException(nameof(killSwitch));
        _sharedKillSwitch = sharedKillSwitch;
        QuarantineDirectory = string.IsNullOrWhiteSpace(quarantineDirectory)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Grail", "quarantine")
            : quarantineDirectory;
        IndexPath = Path.Combine(QuarantineDirectory, "index.json");
    }

    public QuarantineOperationResult QuarantineFile(string canonicalFilePath, string? reason = null)
    {
        if (IsKillSwitchEngaged())
        {
            return new QuarantineOperationResult(false, null, null, "Operazione bloccata dallo Stop emergenza.");
        }

        if (string.IsNullOrWhiteSpace(canonicalFilePath) || !File.Exists(canonicalFilePath))
        {
            return new QuarantineOperationResult(false, null, null, "Il file indicato non esiste.");
        }

        string fullPath = Path.GetFullPath(canonicalFilePath);
        string id = Guid.NewGuid().ToString("N")[..16];
        string safeReason = string.IsNullOrWhiteSpace(reason) ? "delete_file" : Truncate(reason.Trim(), 80);

        lock (_sync)
        {
            Directory.CreateDirectory(QuarantineDirectory);

            var info = new FileInfo(fullPath);
            long sizeBytes = info.Length;
            string? sha256 = null;
            if (sizeBytes <= 50 * 1024 * 1024)
            {
                using FileStream stream = File.OpenRead(fullPath);
                sha256 = Convert.ToHexStringLower(SHA256.HashData(stream));
            }

            string payloadPath = Path.Combine(QuarantineDirectory, id + ".bin");
            string pathSidecar = Path.Combine(QuarantineDirectory, id + ".path");

            File.Move(fullPath, payloadPath, overwrite: true);
            File.WriteAllText(pathSidecar, fullPath, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

            string redacted = AgentPlanDetector.RedactPath(fullPath);
            var entry = new QuarantineEntryMetadata(
                Id: id,
                FileName: Path.GetFileName(fullPath),
                RedactedTarget: redacted,
                OriginalPathHashSha256: ComputeSha256Hex(fullPath.ToLowerInvariant()),
                SizeBytes: sizeBytes,
                Sha256: sha256,
                Reason: safeReason,
                Status: QuarantineEntryStatus.Quarantined,
                QuarantinedUtc: DateTimeOffset.UtcNow);

            List<QuarantineEntryMetadata> entries = LoadIndexUnsafe();
            entries.Insert(0, entry);
            if (entries.Count > MaxRetainedEntries)
            {
                entries.RemoveRange(MaxRetainedEntries, entries.Count - MaxRetainedEntries);
            }

            SaveIndexUnsafe(entries);
            return new QuarantineOperationResult(true, id, redacted, "File spostato in quarantena ripristinabile.");
        }
    }

    public IReadOnlyList<QuarantineEntryMetadata> ListEntries(int limit = 50, bool includeRestoredOrPurged = false)
    {
        lock (_sync)
        {
            IEnumerable<QuarantineEntryMetadata> query = LoadIndexUnsafe();
            if (!includeRestoredOrPurged)
            {
                query = query.Where(e => e.Status == QuarantineEntryStatus.Quarantined);
            }

            return query.Take(Math.Clamp(limit, 1, MaxRetainedEntries)).ToList();
        }
    }

    public string? TryGetOriginalPath(string quarantineId)
    {
        if (!IsValidId(quarantineId))
        {
            return null;
        }

        string sidecar = Path.Combine(QuarantineDirectory, quarantineId + ".path");
        if (!File.Exists(sidecar))
        {
            return null;
        }

        return File.ReadAllText(sidecar, Encoding.UTF8).Trim();
    }

    public QuarantineOperationResult RestoreFile(
        string quarantineId,
        Func<string, (bool IsValid, string? CanonicalPath, string? Error)> destinationValidator,
        bool overwrite = false)
    {
        if (IsKillSwitchEngaged())
        {
            return new QuarantineOperationResult(false, quarantineId, null, "Operazione bloccata dallo Stop emergenza.");
        }

        if (!IsValidId(quarantineId))
        {
            return new QuarantineOperationResult(false, quarantineId, null, "Identificativo quarantena non valido.");
        }

        lock (_sync)
        {
            List<QuarantineEntryMetadata> entries = LoadIndexUnsafe();
            int idx = entries.FindIndex(e => string.Equals(e.Id, quarantineId, StringComparison.Ordinal));
            if (idx < 0)
            {
                return new QuarantineOperationResult(false, quarantineId, null, "Voce di quarantena non trovata.");
            }

            QuarantineEntryMetadata entry = entries[idx];
            if (entry.Status != QuarantineEntryStatus.Quarantined)
            {
                return new QuarantineOperationResult(false, quarantineId, entry.RedactedTarget, "Il file non è più in quarantena (già ripristinato o eliminato definitivamente).");
            }

            string payloadPath = Path.Combine(QuarantineDirectory, quarantineId + ".bin");
            string sidecarPath = Path.Combine(QuarantineDirectory, quarantineId + ".path");
            if (!File.Exists(payloadPath) || !File.Exists(sidecarPath))
            {
                return new QuarantineOperationResult(false, quarantineId, entry.RedactedTarget, "Dati locali del file in quarantena mancanti.");
            }

            string originalPath = File.ReadAllText(sidecarPath, Encoding.UTF8).Trim();
            (bool isValid, string? canonicalDest, string? error) = destinationValidator(originalPath);
            if (!isValid || string.IsNullOrWhiteSpace(canonicalDest))
            {
                return new QuarantineOperationResult(false, quarantineId, entry.RedactedTarget, error ?? "Percorso di ripristino non autorizzato.");
            }

            if (File.Exists(canonicalDest) && !overwrite)
            {
                return new QuarantineOperationResult(false, quarantineId, entry.RedactedTarget, "Esiste già un file nella posizione originale. Imposta overwrite=true per sostituirlo.");
            }

            string? parentDir = Path.GetDirectoryName(canonicalDest);
            if (!string.IsNullOrEmpty(parentDir))
            {
                Directory.CreateDirectory(parentDir);
            }

            File.Move(payloadPath, canonicalDest, overwrite: overwrite);
            TryDeleteFile(sidecarPath);

            entries[idx] = entry with
            {
                Status = QuarantineEntryStatus.Restored,
                RestoredUtc = DateTimeOffset.UtcNow
            };
            SaveIndexUnsafe(entries);

            return new QuarantineOperationResult(true, quarantineId, entry.RedactedTarget, "File ripristinato dalla quarantena.");
        }
    }

    public QuarantineOperationResult PurgeFile(string quarantineId, bool confirmPermanentDelete)
    {
        if (IsKillSwitchEngaged())
        {
            return new QuarantineOperationResult(false, quarantineId, null, "Operazione bloccata dallo Stop emergenza.");
        }

        if (!confirmPermanentDelete)
        {
            return new QuarantineOperationResult(false, quarantineId, null, "Eliminazione definitiva rifiutata: imposta confirm_permanent=true per procedere.");
        }

        if (!IsValidId(quarantineId))
        {
            return new QuarantineOperationResult(false, quarantineId, null, "Identificativo quarantena non valido.");
        }

        lock (_sync)
        {
            List<QuarantineEntryMetadata> entries = LoadIndexUnsafe();
            int idx = entries.FindIndex(e => string.Equals(e.Id, quarantineId, StringComparison.Ordinal));
            if (idx < 0)
            {
                return new QuarantineOperationResult(false, quarantineId, null, "Voce di quarantena non trovata.");
            }

            QuarantineEntryMetadata entry = entries[idx];
            TryDeleteFile(Path.Combine(QuarantineDirectory, quarantineId + ".bin"));
            TryDeleteFile(Path.Combine(QuarantineDirectory, quarantineId + ".path"));

            entries[idx] = entry with
            {
                Status = QuarantineEntryStatus.Purged,
                PurgedUtc = DateTimeOffset.UtcNow
            };
            SaveIndexUnsafe(entries);

            return new QuarantineOperationResult(true, quarantineId, entry.RedactedTarget, "File eliminato definitivamente dalla quarantena.");
        }
    }

    private bool IsKillSwitchEngaged() =>
        _killSwitch.IsEngaged || (_sharedKillSwitch?.IsEngaged() ?? false);

    private List<QuarantineEntryMetadata> LoadIndexUnsafe()
    {
        if (!File.Exists(IndexPath))
        {
            return [];
        }

        try
        {
            string json = File.ReadAllText(IndexPath, Encoding.UTF8);
            return JsonSerializer.Deserialize<List<QuarantineEntryMetadata>>(json, JsonOptions) ?? [];
        }
        catch
        {
            return [];
        }
    }

    private void SaveIndexUnsafe(List<QuarantineEntryMetadata> entries)
    {
        Directory.CreateDirectory(QuarantineDirectory);
        string tmp = IndexPath + ".tmp";
        string json = JsonSerializer.Serialize(entries, JsonOptions);
        File.WriteAllText(tmp, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        File.Move(tmp, IndexPath, overwrite: true);
    }

    private static bool IsValidId(string? id) =>
        !string.IsNullOrWhiteSpace(id) && id.Length <= 32 && id.All(char.IsLetterOrDigit);

    private static string ComputeSha256Hex(string input) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(input)));

    private static string Truncate(string value, int maxLength) =>
        value.Length <= maxLength ? value : value[..maxLength];

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // Ignore cleanup failure on sidecar.
        }
    }
}

