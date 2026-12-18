using System.Text;
using Grail.Core.Agent;
using Grail.Core.FileNavigation;
using Grail.Core.Files;
using Grail.Core.Policy;

namespace Grail.Core.Maintenance;

/// <summary>
/// PC maintenance service: bounded disk-usage breakdown, safe temp-file scan &amp; quarantine cleanup
/// (never permanent delete), and 7-area health report (resources, disk, security/antivirus,
/// processes, startup, power, temperature if readable) with honest admin/unavailability reporting.
/// </summary>
public sealed class MaintenanceService(
    IMaintenanceProbe probe,
    FileNavigationConfigStore fileConfigStore,
    FileQuarantineStore quarantineStore,
    KillSwitch killSwitch,
    IAgentAuditSink? auditSink = null,
    SharedKillSwitchState? sharedKillSwitch = null,
    FileNavigationPathGuard? pathGuard = null)
{
    private readonly IMaintenanceProbe _probe = probe ?? throw new ArgumentNullException(nameof(probe));
    private readonly FileNavigationConfigStore _fileConfigStore = fileConfigStore ?? throw new ArgumentNullException(nameof(fileConfigStore));
    private readonly FileQuarantineStore _quarantine = quarantineStore ?? throw new ArgumentNullException(nameof(quarantineStore));
    private readonly KillSwitch _killSwitch = killSwitch ?? throw new ArgumentNullException(nameof(killSwitch));
    private readonly IAgentAuditSink? _auditSink = auditSink;
    private readonly SharedKillSwitchState? _sharedKillSwitch = sharedKillSwitch;
    private readonly FileNavigationPathGuard _guard = pathGuard ?? new FileNavigationPathGuard();

    public DiskUsageResult AnalyzeDiskUsage(string? path = null, int maxDepth = MaintenanceDefaults.DefaultDiskMaxDepth, int topCount = MaintenanceDefaults.DefaultDiskTopCount)
    {
        if (IsKillSwitchEngaged())
        {
            Audit("analyze_disk_usage", "BlockedKillSwitch", "kill_switch");
            return new DiskUsageResult(false, string.Empty, 0, 0, 0, 0, false, [], "Operazione bloccata dallo Stop emergenza.");
        }

        int depth = Math.Clamp(maxDepth, 1, MaintenanceDefaults.HardDiskMaxDepth);
        int top = Math.Clamp(topCount, 1, MaintenanceDefaults.HardDiskTopCount);
        FileNavigationSettings settings = _fileConfigStore.Load();

        var rootsToScan = new List<(string Canonical, string Root)>();
        string scopeLabel = string.Empty;

        if (string.IsNullOrWhiteSpace(path))
        {
            foreach (string r in _guard.GetExistingNormalizedRoots(settings.AllowedFolders))
            {
                rootsToScan.Add((r, r));
            }

            if (rootsToScan.Count == 0 && settings.AllowAllFolders)
            {
                string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                if (!string.IsNullOrWhiteSpace(userProfile) && Directory.Exists(userProfile))
                {
                    string normProfile = Path.GetFullPath(userProfile).TrimEnd(Path.DirectorySeparatorChar);
                    rootsToScan.Add((normProfile, normProfile));
                    scopeLabel = "Tutte le cartelle locali (profilo utente)";
                }
                else
                {
                    foreach (string r in _guard.GetExistingNormalizedRoots(settings))
                    {
                        rootsToScan.Add((r, r));
                    }

                    scopeLabel = "Tutte le cartelle locali";
                }
            }

            if (rootsToScan.Count == 0)
            {
                string tempDir = _probe.GetUserTempDirectory();
                if (!string.IsNullOrWhiteSpace(tempDir) && Directory.Exists(tempDir))
                {
                    string normTemp = Path.GetFullPath(tempDir).TrimEnd(Path.DirectorySeparatorChar);
                    rootsToScan.Add((normTemp, normTemp));
                    scopeLabel = "Cartella temporanea utente (%TEMP%)";
                }
                else
                {
                    Audit("analyze_disk_usage", "BlockedNotAuthorized", "no_folders");
                    return new DiskUsageResult(false, string.Empty, 0, 0, 0, 0, false, [],
                        "Nessuna cartella autorizzata configurata. Aggiungi una cartella in Impostazioni → Cartelle autorizzate oppure indica una cartella autorizzata.");
                }
            }
            else if (string.IsNullOrEmpty(scopeLabel))
            {
                scopeLabel = "Cartelle autorizzate";
            }
        }
        else if (string.Equals(path.Trim(), "temp", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(path.Trim(), "%TEMP%", StringComparison.OrdinalIgnoreCase))
        {
            string tempDir = Path.GetFullPath(_probe.GetUserTempDirectory()).TrimEnd(Path.DirectorySeparatorChar);
            if (!Directory.Exists(tempDir))
            {
                return new DiskUsageResult(false, "TEMP", 0, 0, 0, 0, false, [], "Cartella temporanea utente non trovata.");
            }

            rootsToScan.Add((tempDir, tempDir));
            scopeLabel = "Cartella temporanea utente (%TEMP%)";
        }
        else
        {
            FilePathValidationResult check = _guard.ValidatePath(settings, path, requireExisting: true);
            if (!check.IsValid || !check.ExistsAsDirectory || string.IsNullOrEmpty(check.CanonicalPath))
            {
                Audit("analyze_disk_usage", check.FailureOutcome.ToString(), "invalid_path");
                return new DiskUsageResult(false, string.Empty, 0, 0, 0, 0, false, [],
                    check.ErrorMessage ?? "Specifica una cartella autorizzata esistente.");
            }

            rootsToScan.Add((check.CanonicalPath, check.MatchedAuthorizedRoot!));
            scopeLabel = FileNavigationPathGuard.RedactDisplayPath(check.CanonicalPath);
        }

        var buckets = new Dictionary<string, (long Bytes, int Files)>(StringComparer.OrdinalIgnoreCase);
        long totalBytes = 0;
        int totalFiles = 0;
        int skippedDenied = 0;
        int skippedLinks = 0;
        bool truncated = false;

        foreach ((string scanDir, string root) in rootsToScan)
        {
            var stack = new Stack<(string Dir, int CurrentDepth, string BucketDir)>();
            stack.Push((scanDir, 0, scanDir));

            while (stack.Count > 0 && !truncated)
            {
                if (IsKillSwitchEngaged())
                {
                    Audit("analyze_disk_usage", "BlockedKillSwitch", "mid_scan");
                    return new DiskUsageResult(false, scopeLabel, 0, 0, skippedDenied, skippedLinks, true, [], "Operazione interrotta dallo Stop emergenza.");
                }

                (string currentDir, int currentDepth, string bucketDir) = stack.Pop();

                IEnumerable<FileSystemInfo> children;
                try
                {
                    children = new DirectoryInfo(currentDir).EnumerateFileSystemInfos();
                }
                catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
                {
                    skippedDenied++;
                    continue;
                }

                foreach (FileSystemInfo child in children)
                {
                    if (totalFiles >= MaintenanceDefaults.MaxVisitedFilesPerDiskScan)
                    {
                        truncated = true;
                        break;
                    }

                    bool isDir = child is DirectoryInfo;
                    if (child.Attributes.HasFlag(FileAttributes.ReparsePoint) ||
                        !_guard.IsEntrySafeWithinRoot(child.FullName, root, isDir))
                    {
                        skippedLinks++;
                        continue;
                    }

                    if (isDir)
                    {
                        string nextBucket = currentDepth < depth ? child.FullName : bucketDir;
                        stack.Push((child.FullName, currentDepth + 1, nextBucket));
                    }
                    else if (child is FileInfo fi)
                    {
                        try
                        {
                            long len = fi.Length;
                            totalBytes += len;
                            totalFiles++;

                            // Roll up into the chosen bucket (and root).
                            if (buckets.TryGetValue(bucketDir, out var existing))
                            {
                                buckets[bucketDir] = (existing.Bytes + len, existing.Files + 1);
                            }
                            else
                            {
                                buckets[bucketDir] = (len, 1);
                            }
                        }
                        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
                        {
                            skippedDenied++;
                        }
                    }
                }
            }
        }

        List<DiskFolderUsage> ordered = buckets
            .OrderByDescending(kv => kv.Value.Bytes)
            .Take(top)
            .Select(kv => new DiskFolderUsage(
                Name: Path.GetFileName(kv.Key) is { Length: > 0 } n ? n : kv.Key,
                DisplayPath: FileNavigationPathGuard.RedactDisplayPath(kv.Key),
                SizeBytes: kv.Value.Bytes,
                SizeMb: Math.Round(kv.Value.Bytes / (1024.0 * 1024.0), 2),
                FileCount: kv.Value.Files,
                SharePercent: totalBytes > 0 ? Math.Round(kv.Value.Bytes * 100.0 / totalBytes, 1) : 0.0))
            .ToList();

        Audit("analyze_disk_usage", "Succeeded", $"files={totalFiles},mb={totalBytes / (1024 * 1024)},truncated={truncated}");
        return new DiskUsageResult(true, scopeLabel, totalBytes, totalFiles, skippedDenied, skippedLinks, truncated, ordered);
    }

    public CleanScanResult ScanCleanableFiles(int minAgeDays = MaintenanceDefaults.DefaultCleanMinAgeDays, int maxItems = MaintenanceDefaults.DefaultCleanMaxItems)
    {
        if (IsKillSwitchEngaged())
        {
            Audit("scan_cleanable_files", "BlockedKillSwitch", "kill_switch");
            return new CleanScanResult(false, [], 0, 0, false, "Operazione bloccata dallo Stop emergenza.");
        }

        int ageDays = Math.Clamp(minAgeDays, 0, 365);
        int limit = Math.Clamp(maxItems, 1, MaintenanceDefaults.HardCleanMaxItems);
        DateTimeOffset cutoff = DateTimeOffset.UtcNow.AddDays(-ageDays);

        string tempDir = _probe.GetUserTempDirectory();
        if (string.IsNullOrWhiteSpace(tempDir) || !Directory.Exists(tempDir))
        {
            Audit("scan_cleanable_files", "Succeeded", "no_temp_dir");
            return new CleanScanResult(true, [], 0, 0, false);
        }

        string normTemp = Path.GetFullPath(tempDir).TrimEnd(Path.DirectorySeparatorChar);
        var items = new List<CleanableFileItem>();
        long totalBytes = 0;
        int skipped = 0;
        bool truncated = false;

        try
        {
            foreach (string filePath in Directory.EnumerateFiles(normTemp, "*", SearchOption.TopDirectoryOnly))
            {
                if (IsKillSwitchEngaged())
                {
                    Audit("scan_cleanable_files", "BlockedKillSwitch", "mid_scan");
                    return new CleanScanResult(false, [], 0, skipped, true, "Operazione interrotta dallo Stop emergenza.");
                }

                if (items.Count >= limit)
                {
                    truncated = true;
                    break;
                }

                try
                {
                    var fi = new FileInfo(filePath);
                    if (fi.Attributes.HasFlag(FileAttributes.ReparsePoint) ||
                        FileNavigationPathGuard.IsSensitivePathOrName(fi.FullName))
                    {
                        skipped++;
                        continue;
                    }

                    DateTimeOffset modified = fi.LastWriteTimeUtc;
                    if (modified > cutoff)
                    {
                        continue;
                    }

                    items.Add(new CleanableFileItem(
                        FileName: fi.Name,
                        CanonicalPath: fi.FullName,
                        DisplayPath: FileNavigationPathGuard.RedactDisplayPath(fi.FullName),
                        SizeBytes: fi.Length,
                        LastModifiedUtc: modified,
                        Category: "user_temp"));
                    totalBytes += fi.Length;
                }
                catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
                {
                    skipped++;
                }
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            skipped++;
        }

        List<CleanableFileItem> sorted = items.OrderByDescending(i => i.SizeBytes).ToList();
        Audit("scan_cleanable_files", "Succeeded", $"count={sorted.Count},bytes={totalBytes},skipped={skipped}");
        return new CleanScanResult(true, sorted, totalBytes, skipped, truncated);
    }

    public CleanExecuteResult CleanFilesToQuarantine(IReadOnlyList<string> paths, string? reason = null)
    {
        if (IsKillSwitchEngaged())
        {
            Audit("clean_files_to_quarantine", "BlockedKillSwitch", "kill_switch");
            return new CleanExecuteResult(false, 0, 0, paths?.Count ?? 0, [], "Operazione bloccata dallo Stop emergenza.");
        }

        if (paths is null || paths.Count == 0)
        {
            return new CleanExecuteResult(false, 0, 0, 0, [], "Specifica almeno un file da spostare in quarantena.");
        }

        string tempDir = _probe.GetUserTempDirectory();
        string normTemp = string.IsNullOrWhiteSpace(tempDir)
            ? string.Empty
            : Path.GetFullPath(tempDir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        FileNavigationSettings settings = _fileConfigStore.Load();

        int quarantined = 0;
        long bytes = 0;
        int skipped = 0;
        var ids = new List<string>();
        string safeReason = string.IsNullOrWhiteSpace(reason) ? "maintenance_clean" : reason.Trim();

        foreach (string rawPath in paths.Take(MaintenanceDefaults.HardCleanMaxItems))
        {
            if (IsKillSwitchEngaged())
            {
                Audit("clean_files_to_quarantine", "BlockedKillSwitch", "mid_clean");
                return new CleanExecuteResult(false, quarantined, bytes, skipped, ids, "Pulizia interrotta dallo Stop emergenza.");
            }

            string? canonical = ResolveAllowedCleanTarget(rawPath, normTemp, settings);
            if (canonical is null || !File.Exists(canonical))
            {
                skipped++;
                continue;
            }

            try
            {
                long size = new FileInfo(canonical).Length;
                QuarantineOperationResult q = _quarantine.QuarantineFile(canonical, safeReason);
                if (q.IsSuccess && !string.IsNullOrEmpty(q.QuarantineId))
                {
                    quarantined++;
                    bytes += size;
                    ids.Add(q.QuarantineId);
                }
                else
                {
                    skipped++;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                skipped++;
            }
        }

        Audit("clean_files_to_quarantine", "Succeeded", $"quarantined={quarantined},skipped={skipped},bytes={bytes}");
        return new CleanExecuteResult(
            quarantined > 0,
            quarantined,
            bytes,
            skipped,
            ids,
            quarantined > 0
                ? $"Spostati {quarantined} file in quarantena ripristinabile ({Math.Round(bytes / (1024.0 * 1024.0), 2)} MB)."
                : "Nessun file spostato in quarantena (verifica percorsi o file in uso).");
    }

    public async Task<PcHealthReport> GetHealthReportAsync(CancellationToken cancellationToken = default)
    {
        if (IsKillSwitchEngaged())
        {
            Audit("pc_health_check", "BlockedKillSwitch", "kill_switch");
            return new PcHealthReport(false, DateTimeOffset.UtcNow, "blocked", [], "Controllo stato PC bloccato dallo Stop emergenza.");
        }

        try
        {
            IReadOnlyList<HealthAreaReport> areas = await _probe.CollectSevenAreasAsync(cancellationToken).ConfigureAwait(false);
            string overall = "ok";
            if (areas.Any(a => string.Equals(a.Status, "critical", StringComparison.OrdinalIgnoreCase)))
            {
                overall = "critical";
            }
            else if (areas.Any(a => string.Equals(a.Status, "warning", StringComparison.OrdinalIgnoreCase)))
            {
                overall = "warning";
            }

            Audit("pc_health_check", "Succeeded", $"overall={overall},areas={areas.Count}");
            return new PcHealthReport(true, DateTimeOffset.UtcNow, overall, areas);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            Audit("pc_health_check", "Error", ex.GetType().Name);
            return new PcHealthReport(false, DateTimeOffset.UtcNow, "error", [], $"Errore controllo stato PC: {ex.GetType().Name}.");
        }
    }

    public static string FormatDiskUsageMarkdown(DiskUsageResult result)
    {
        if (!result.IsSuccess) return $"Impossibile analizzare lo spazio disco: {result.ErrorMessage}";

        var sb = new StringBuilder();
        sb.AppendLine($"**Spazio occupato — {result.ScopeDisplayPath}**");
        sb.AppendLine($"Totale analizzato: **{Math.Round(result.TotalBytes / (1024.0 * 1024.0), 2)} MB** ({result.TotalFiles} file).");
        if (result.Truncated) sb.AppendLine("_Nota: scansione limitata al tetto massimo di sicurezza._");
        if (result.SkippedAccessDeniedCount > 0) sb.AppendLine($"_Cartelle/file saltati per permessi: {result.SkippedAccessDeniedCount}._");
        sb.AppendLine();

        foreach (DiskFolderUsage f in result.TopFolders.Take(10))
        {
            sb.AppendLine($"- **{f.Name}**: {f.SizeMb} MB ({f.SharePercent}%, {f.FileCount} file)");
        }

        return sb.ToString().TrimEnd();
    }

    public static string FormatHealthReportMarkdown(PcHealthReport report)
    {
        if (!report.IsSuccess) return $"Impossibile controllare la salute del PC: {report.ErrorMessage}";

        var sb = new StringBuilder();
        sb.AppendLine($"**Salute del PC (7 aree) — stato generale: {report.OverallStatus.ToUpperInvariant()}**");
        sb.AppendLine();
        foreach (HealthAreaReport area in report.Areas)
        {
            string badge = area.Status switch
            {
                "ok" => "OK",
                "warning" => "Attenzione",
                "critical" => "Critico",
                "admin_required" => "Richiede admin",
                _ => "Non disponibile"
            };
            sb.Append($"- **{area.DisplayName}** [{badge}]: {area.Summary}");
            if (!string.IsNullOrWhiteSpace(area.AccessNote))
            {
                sb.Append($" _({area.AccessNote})_");
            }

            sb.AppendLine();
        }

        return sb.ToString().TrimEnd();
    }

    private string? ResolveAllowedCleanTarget(string? rawPath, string normTempWithSep, FileNavigationSettings settings)
    {
        if (string.IsNullOrWhiteSpace(rawPath) || rawPath.Contains("..") || rawPath.Any(char.IsControl))
        {
            return null;
        }

        try
        {
            if (!string.IsNullOrEmpty(normTempWithSep))
            {
                string full = Path.GetFullPath(rawPath.Trim());
                if (full.StartsWith(normTempWithSep, StringComparison.OrdinalIgnoreCase) &&
                    !FileNavigationPathGuard.IsSensitivePathOrName(full))
                {
                    var fi = new FileInfo(full);
                    if (fi.Exists && !fi.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    {
                        return fi.FullName;
                    }
                }
            }

            FilePathValidationResult check = _guard.ValidatePath(settings, rawPath, requireExisting: true);
            return check.IsValid && check.ExistsAsFile ? check.CanonicalPath : null;
        }
        catch
        {
            return null;
        }
    }

    private bool IsKillSwitchEngaged() =>
        _killSwitch.IsEngaged || (_sharedKillSwitch?.IsEngaged() ?? false);

    private void Audit(string operation, string outcome, string summary) =>
        _auditSink?.RecordAgentAudit("maintenance", operation, outcome, 1, 0, summary);
}

