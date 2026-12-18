using System.Globalization;
using System.Text;
using System.Text.Json;
using Grail.Core.Security;

namespace Grail.Core.Diagnostics;

/// <summary>
/// Persistenza locale atomica (JSON) della checklist di collaudo pre build finale (Task 50).
/// Sanitizza sempre le note con <see cref="SecretRedactor"/> per evitare di salvare segreti in chiaro.
/// </summary>
public sealed class ReleaseChecklistStore
{
    public const int MaxNoteLength = 2000;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly Lock _gate = new();
    private readonly string _filePath;
    private readonly Func<DateTimeOffset> _clock;

    public ReleaseChecklistStore(string? filePath = null, Func<DateTimeOffset>? clock = null)
    {
        _filePath = string.IsNullOrWhiteSpace(filePath)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Grail",
                "release-checklist.json")
            : filePath;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    public string FilePath => _filePath;

    public ReleaseChecklistState Load()
    {
        lock (_gate)
        {
            return LoadUnlocked();
        }
    }

    public ReleaseChecklistState UpdateItem(string itemId, ChecklistItemStatus status, string? notes)
    {
        if (ReleaseChecklistCatalog.FindById(itemId) is null)
        {
            throw new ArgumentException($"Voce checklist sconosciuta: '{itemId}'.", nameof(itemId));
        }

        lock (_gate)
        {
            ReleaseChecklistState current = LoadUnlocked();
            var items = new Dictionary<string, ChecklistItemResult>(
                current.Items ?? new Dictionary<string, ChecklistItemResult>(StringComparer.OrdinalIgnoreCase),
                StringComparer.OrdinalIgnoreCase);

            string safeNotes = SanitizeNotes(notes);
            DateTimeOffset now = _clock();
            items[itemId] = new ChecklistItemResult(itemId, status, safeNotes, now);

            ReleaseChecklistState updated = current with
            {
                SchemaVersion = 1,
                UpdatedUtc = now,
                Items = items
            };
            SaveUnlocked(updated);
            return updated;
        }
    }

    public ReleaseChecklistState SaveRamMeasurement(bool isBefore, RamMeasurementSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        lock (_gate)
        {
            ReleaseChecklistState current = LoadUnlocked();
            DateTimeOffset now = _clock();
            ReleaseChecklistState updated = isBefore
                ? current with { SchemaVersion = 1, UpdatedUtc = now, RamBefore = snapshot }
                : current with { SchemaVersion = 1, UpdatedUtc = now, RamAfter = snapshot };

            SaveUnlocked(updated);
            return updated;
        }
    }

    public ReleaseChecklistState Reset()
    {
        lock (_gate)
        {
            ReleaseChecklistState fresh = new(
                SchemaVersion: 1,
                UpdatedUtc: _clock(),
                Items: new Dictionary<string, ChecklistItemResult>(StringComparer.OrdinalIgnoreCase),
                RamBefore: null,
                RamAfter: null);
            SaveUnlocked(fresh);
            return fresh;
        }
    }

    public static ChecklistItemResult GetResult(ReleaseChecklistState state, string itemId)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (state.Items is not null && state.Items.TryGetValue(itemId, out ChecklistItemResult? existing))
        {
            return existing;
        }

        return new ChecklistItemResult(itemId, ChecklistItemStatus.Pending, string.Empty, null);
    }

    public static ReleaseChecklistSummary ComputeSummary(ReleaseChecklistState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        int passed = 0;
        int failed = 0;
        int pending = 0;

        foreach (ChecklistItemDefinition def in ReleaseChecklistCatalog.All)
        {
            ChecklistItemResult res = GetResult(state, def.Id);
            switch (res.Status)
            {
                case ChecklistItemStatus.Pass:
                    passed++;
                    break;
                case ChecklistItemStatus.Fail:
                    failed++;
                    break;
                default:
                    pending++;
                    break;
            }
        }

        return new ReleaseChecklistSummary(ReleaseChecklistCatalog.All.Count, passed, failed, pending);
    }

    public static string FormatMegabytes(long bytes)
    {
        double mb = bytes / (1024.0 * 1024.0);
        return string.Format(CultureInfo.GetCultureInfo("it-IT"), "{0:0.0} MB", mb);
    }

    public static string FormatDeltaMegabytes(long beforeBytes, long afterBytes)
    {
        double deltaMb = (afterBytes - beforeBytes) / (1024.0 * 1024.0);
        return string.Format(CultureInfo.GetCultureInfo("it-IT"), "{0:+0.0;-0.0;0.0} MB", deltaMb);
    }

    public static string ExportMarkdown(ReleaseChecklistState state, DateTimeOffset? exportedAtUtc = null)
    {
        ArgumentNullException.ThrowIfNull(state);
        ReleaseChecklistSummary summary = ComputeSummary(state);
        DateTimeOffset timestamp = exportedAtUtc ?? DateTimeOffset.UtcNow;

        var sb = new StringBuilder();
        sb.AppendLine("# Report collaudo completo Grail (Task 50)");
        sb.AppendLine();
        sb.AppendLine($"- **Data export (UTC)**: {timestamp:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine($"- **Avanzamento**: {summary.Completed}/{summary.Total} ({summary.CompletionPercent:0}%)");
        sb.AppendLine($"- **Pass (OK)**: {summary.Passed} | **Fail (Problema)**: {summary.Failed} | **Da provare**: {summary.Pending}");
        sb.AppendLine();

        sb.AppendLine("## Misure RAM prima e dopo");
        if (state.RamBefore is null && state.RamAfter is null)
        {
            sb.AppendLine("_Nessuna misura RAM registrata._");
        }
        else
        {
            sb.AppendLine("| Fase | Orario (UTC) | Grail (Working Set) | Grail (Privata) | Processi correlati | RAM correlati |");
            sb.AppendLine("| :--- | :--- | :---: | :---: | :---: | :---: |");
            AppendRamRow(sb, "Prima (a riposo)", state.RamBefore);
            AppendRamRow(sb, "Dopo (strumenti spenti)", state.RamAfter);
            if (state.RamBefore is not null && state.RamAfter is not null)
            {
                string wsDelta = FormatDeltaMegabytes(state.RamBefore.GrailWorkingSetBytes, state.RamAfter.GrailWorkingSetBytes);
                string privDelta = FormatDeltaMegabytes(state.RamBefore.GrailPrivateBytes, state.RamAfter.GrailPrivateBytes);
                string relDelta = FormatDeltaMegabytes(state.RamBefore.RelatedTotalWorkingSetBytes, state.RamAfter.RelatedTotalWorkingSetBytes);
                sb.AppendLine($"| **Differenza (Dopo - Prima)** | — | **{wsDelta}** | **{privDelta}** | — | **{relDelta}** |");
            }
            sb.AppendLine();
            sb.AppendLine("> _Nota: il conteggio di `node` e `python` può includere anche altri processi aperti sul PC non avviati da Grail._");
        }

        sb.AppendLine();
        sb.AppendLine("## Risultati per funzione");
        sb.AppendLine();
        sb.AppendLine("| # | Categoria | Funzione | Esito | Note |");
        sb.AppendLine("| :---: | :--- | :--- | :---: | :--- |");

        foreach (ChecklistItemDefinition def in ReleaseChecklistCatalog.All)
        {
            ChecklistItemResult res = GetResult(state, def.Id);
            string statusLabel = res.Status switch
            {
                ChecklistItemStatus.Pass => "PASS",
                ChecklistItemStatus.Fail => "FAIL",
                _ => "DA PROVARE"
            };
            string safeNotes = SanitizeNotes(res.Notes)
                .Replace("\r\n", " ", StringComparison.Ordinal)
                .Replace('\n', ' ')
                .Replace("|", "\\|", StringComparison.Ordinal);
            sb.AppendLine($"| {def.Order} | {def.Category} | {def.Title} | **{statusLabel}** | {(string.IsNullOrWhiteSpace(safeNotes) ? "—" : safeNotes)} |");
        }

        return SecretRedactor.Redact(sb.ToString(), null);
    }

    public static string SanitizeNotes(string? notes)
    {
        if (string.IsNullOrWhiteSpace(notes))
        {
            return string.Empty;
        }

        string trimmed = notes.Trim();
        if (trimmed.Length > MaxNoteLength)
        {
            trimmed = trimmed[..MaxNoteLength];
        }

        return SecretRedactor.Redact(trimmed, null);
    }

    private static void AppendRamRow(StringBuilder sb, string label, RamMeasurementSnapshot? snap)
    {
        if (snap is null)
        {
            sb.AppendLine($"| {label} | — | — | — | — | — |");
            return;
        }

        string detail = snap.RelatedProcesses.Count == 0
            ? "Nessuno (0)"
            : string.Join(", ", snap.RelatedProcesses.Select(p => $"{p.ProcessName}×{p.Count}"));
        sb.AppendLine($"| {label} | {snap.CapturedUtc:HH:mm:ss} | {FormatMegabytes(snap.GrailWorkingSetBytes)} | {FormatMegabytes(snap.GrailPrivateBytes)} | {detail} | {FormatMegabytes(snap.RelatedTotalWorkingSetBytes)} |");
    }

    private ReleaseChecklistState LoadUnlocked()
    {
        if (!File.Exists(_filePath))
        {
            return ReleaseChecklistState.Empty;
        }

        try
        {
            ReleaseChecklistState? parsed = JsonSerializer.Deserialize<ReleaseChecklistState>(File.ReadAllText(_filePath), JsonOptions);
            if (parsed is null)
            {
                return ReleaseChecklistState.Empty;
            }

            var normalized = new Dictionary<string, ChecklistItemResult>(StringComparer.OrdinalIgnoreCase);
            if (parsed.Items is not null)
            {
                foreach (KeyValuePair<string, ChecklistItemResult> kvp in parsed.Items)
                {
                    if (ReleaseChecklistCatalog.FindById(kvp.Key) is null)
                    {
                        continue;
                    }

                    normalized[kvp.Key] = kvp.Value with
                    {
                        Id = kvp.Key,
                        Notes = SanitizeNotes(kvp.Value.Notes)
                    };
                }
            }

            return parsed with { SchemaVersion = 1, Items = normalized };
        }
        catch
        {
            return ReleaseChecklistState.Empty;
        }
    }

    private void SaveUnlocked(ReleaseChecklistState state)
    {
        string? dir = Path.GetDirectoryName(_filePath);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        string tmp = _filePath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(state, JsonOptions), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        File.Move(tmp, _filePath, overwrite: true);
    }
}
