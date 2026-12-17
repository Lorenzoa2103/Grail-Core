using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using Grail.Core.Integrations;
using Grail.Core.Perception;

namespace Grail.Tools.Perception;

/// <summary>
/// Read-only Windows perception probe without administrator privileges, shell execution,
/// or extra NuGet packages. Emits strictly metadata and aggregates: never reads file contents,
/// window titles, mail bodies, or screen pixels.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsPerceptionProbe : IPerceptionProbe
{
    private const int MaxGitRepos = 20;
    private const int MaxFilesPerFolderWalk = 10_000;
    private readonly ICalendarProvider _calendarProvider;
    private readonly TimeProvider _timeProvider;

    public WindowsPerceptionProbe(ICalendarProvider? calendarProvider = null, TimeProvider? timeProvider = null)
    {
        _calendarProvider = calendarProvider ?? new NullCalendarProvider();
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public Task<PerceptionProbeReading> SampleAsync(
        PerceptionSourceKind source,
        PerceptionSettings settings,
        IReadOnlyList<string> allowedFolders,
        IReadOnlyDictionary<string, double> folderBaselinesMb,
        CancellationToken cancellationToken = default) => source switch
        {
            PerceptionSourceKind.ActiveWindow => Task.FromResult(SampleActiveWindow()),
            PerceptionSourceKind.GitRepos => SampleGitReposAsync(allowedFolders, cancellationToken),
            PerceptionSourceKind.SystemResources => Task.FromResult(SampleSystemResources(settings, cancellationToken)),
            PerceptionSourceKind.Calendar => SampleCalendarAsync(settings, cancellationToken),
            PerceptionSourceKind.GrowingFolders => Task.Run(() => SampleGrowingFolders(settings, allowedFolders, folderBaselinesMb, cancellationToken), cancellationToken),
            PerceptionSourceKind.BatteryPower => Task.FromResult(SampleBatteryPower(settings)),
            _ => Task.FromResult(new PerceptionProbeReading(source, false, "unsupported", "Sorgente non supportata.", new Dictionary<string, string>(), []))
        };

    private static PerceptionProbeReading SampleActiveWindow()
    {
        try
        {
            nint hwnd = GetForegroundWindow();
            if (hwnd == 0)
            {
                return new PerceptionProbeReading(
                    PerceptionSourceKind.ActiveWindow, true, "ok",
                    "Nessuna finestra in primo piano rilevata.",
                    new Dictionary<string, string> { ["process"] = "none" },
                    []);
            }

            _ = GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == 0)
            {
                return new PerceptionProbeReading(
                    PerceptionSourceKind.ActiveWindow, false, "unavailable",
                    "Processo della finestra attiva non determinabile.",
                    new Dictionary<string, string>(),
                    []);
            }

            using Process proc = Process.GetProcessById((int)pid);
            string processName = string.IsNullOrWhiteSpace(proc.ProcessName) ? "unknown" : proc.ProcessName;

            // Intentionally NEVER reads window title (could expose document names, URLs, emails, or OTP codes).
            return new PerceptionProbeReading(
                PerceptionSourceKind.ActiveWindow, true, "ok",
                $"App in primo piano: {processName}.",
                new Dictionary<string, string> { ["process"] = processName },
                []);
        }
        catch
        {
            return new PerceptionProbeReading(
                PerceptionSourceKind.ActiveWindow, false, "unavailable",
                "Impossibile leggere il programma in primo piano (processo protetto o chiuso).",
                new Dictionary<string, string>(),
                []);
        }
    }

    private async Task<PerceptionProbeReading> SampleGitReposAsync(IReadOnlyList<string> allowedFolders, CancellationToken cancellationToken)
    {
        if (allowedFolders.Count == 0)
        {
            return new PerceptionProbeReading(
                PerceptionSourceKind.GitRepos, true, "ok",
                "Nessuna cartella autorizzata configurata.",
                new Dictionary<string, string> { ["repos_scanned"] = "0" },
                []);
        }

        List<string> repoDirs = DiscoverGitRepos(allowedFolders, cancellationToken);
        if (repoDirs.Count == 0)
        {
            return new PerceptionProbeReading(
                PerceptionSourceKind.GitRepos, true, "ok",
                "Nessun repository Git trovato nelle cartelle autorizzate.",
                new Dictionary<string, string> { ["repos_scanned"] = "0" },
                []);
        }

        int dirtyRepos = 0;
        int totalDirtyFiles = 0;
        bool gitMissing = false;
        var summaries = new List<string>();
        var events = new List<PerceptionEvent>();
        DateTimeOffset nowUtc = _timeProvider.GetUtcNow();

        foreach (string repoDir in repoDirs)
        {
            cancellationToken.ThrowIfCancellationRequested();
            (bool ok, bool notFound, string branch, int dirtyCount) = await InspectGitRepoAsync(repoDir, cancellationToken).ConfigureAwait(false);
            if (notFound)
            {
                gitMissing = true;
                break;
            }

            if (!ok)
            {
                continue;
            }

            string repoName = Path.GetFileName(repoDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (dirtyCount > 0)
            {
                dirtyRepos++;
                totalDirtyFiles += dirtyCount;
                summaries.Add($"{repoName} ({branch}: {dirtyCount} mod.)");
            }
            else
            {
                summaries.Add($"{repoName} ({branch}: pulito)");
            }
        }

        if (gitMissing)
        {
            return new PerceptionProbeReading(
                PerceptionSourceKind.GitRepos, false, "unavailable",
                "Git non trovato sul PC (nessuna scansione eseguita).",
                new Dictionary<string, string> { ["git_available"] = "false" },
                []);
        }

        if (dirtyRepos > 0)
        {
            events.Add(new PerceptionEvent(
                EventId: Guid.NewGuid().ToString("N")[..12],
                TimestampUtc: nowUtc,
                Source: PerceptionSourceKind.GitRepos,
                Category: "git_dirty",
                DedupKey: $"git:dirty:{dirtyRepos}:{totalDirtyFiles}",
                Priority: PerceptionPriority.Low,
                Title: $"Repository Git: {dirtyRepos} con modifiche locali",
                Summary: $"{dirtyRepos} repository hanno in totale {totalDirtyFiles} file non salvati in commit.",
                Metadata: new Dictionary<string, string>
                {
                    ["repos_scanned"] = repoDirs.Count.ToString(CultureInfo.InvariantCulture),
                    ["dirty_repos"] = dirtyRepos.ToString(CultureInfo.InvariantCulture),
                    ["dirty_files"] = totalDirtyFiles.ToString(CultureInfo.InvariantCulture)
                }));
        }

        string preview = $"{repoDirs.Count} repository controllati, {dirtyRepos} con modifiche. {string.Join(", ", summaries.Take(4))}".Trim();
        return new PerceptionProbeReading(
            PerceptionSourceKind.GitRepos, true, dirtyRepos > 0 ? "attention" : "ok",
            preview,
            new Dictionary<string, string>
            {
                ["repos_scanned"] = repoDirs.Count.ToString(CultureInfo.InvariantCulture),
                ["dirty_repos"] = dirtyRepos.ToString(CultureInfo.InvariantCulture),
                ["dirty_files"] = totalDirtyFiles.ToString(CultureInfo.InvariantCulture)
            },
            events);
    }

    private PerceptionProbeReading SampleSystemResources(PerceptionSettings settings, CancellationToken cancellationToken)
    {
        DateTimeOffset nowUtc = _timeProvider.GetUtcNow();
        var events = new List<PerceptionEvent>();
        var metrics = new Dictionary<string, string>
        {
            ["cpu_cores"] = Environment.ProcessorCount.ToString(CultureInfo.InvariantCulture),
            ["uptime_hours"] = Math.Round(TimeSpan.FromMilliseconds(Environment.TickCount64).TotalHours, 1).ToString(CultureInfo.InvariantCulture)
        };

        var mem = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        double? ramPct = null;
        if (GlobalMemoryStatusEx(ref mem) && mem.TotalPhys > 0)
        {
            ramPct = Math.Round((double)(mem.TotalPhys - mem.AvailPhys) / mem.TotalPhys * 100.0, 1);
            metrics["ram_used_percent"] = ramPct.Value.ToString(CultureInfo.InvariantCulture);
            if (ramPct.Value >= settings.RamAlertPercent)
            {
                events.Add(new PerceptionEvent(
                    EventId: Guid.NewGuid().ToString("N")[..12],
                    TimestampUtc: nowUtc,
                    Source: PerceptionSourceKind.SystemResources,
                    Category: "ram_high",
                    DedupKey: $"sys:ram:{(int)(ramPct.Value / 5) * 5}",
                    Priority: ramPct.Value >= 95 ? PerceptionPriority.High : PerceptionPriority.Normal,
                    Title: $"Memoria RAM alta ({ramPct.Value:0}%)",
                    Summary: $"La RAM in uso ha raggiunto il {ramPct.Value:0}% (soglia {settings.RamAlertPercent}%).",
                    Metadata: new Dictionary<string, string> { ["ram_used_percent"] = ramPct.Value.ToString(CultureInfo.InvariantCulture) }));
            }
        }

        double? minDiskFreePct = null;
        string? lowestDrive = null;
        foreach (DriveInfo d in DriveInfo.GetDrives())
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                if (!d.IsReady || d.DriveType != DriveType.Fixed || d.TotalSize <= 0) continue;
                double freePct = Math.Round(d.AvailableFreeSpace * 100.0 / d.TotalSize, 1);
                if (!minDiskFreePct.HasValue || freePct < minDiskFreePct.Value)
                {
                    minDiskFreePct = freePct;
                    lowestDrive = d.Name.TrimEnd('\\');
                }
            }
            catch
            {
                // Skip unreadable drive.
            }
        }

        if (minDiskFreePct.HasValue && lowestDrive is not null)
        {
            metrics["min_disk_free_percent"] = minDiskFreePct.Value.ToString(CultureInfo.InvariantCulture);
            metrics["lowest_drive"] = lowestDrive;
            if (minDiskFreePct.Value <= settings.DiskFreeAlertPercent)
            {
                events.Add(new PerceptionEvent(
                    EventId: Guid.NewGuid().ToString("N")[..12],
                    TimestampUtc: nowUtc,
                    Source: PerceptionSourceKind.SystemResources,
                    Category: "disk_low",
                    DedupKey: $"sys:disk:{lowestDrive}:{(int)minDiskFreePct.Value}",
                    Priority: minDiskFreePct.Value <= 5 ? PerceptionPriority.High : PerceptionPriority.Normal,
                    Title: $"Spazio disco basso su {lowestDrive}",
                    Summary: $"Resta solo il {minDiskFreePct.Value:0.#}% di spazio libero su {lowestDrive} (soglia {settings.DiskFreeAlertPercent}%).",
                    Metadata: new Dictionary<string, string>
                    {
                        ["drive"] = lowestDrive,
                        ["free_percent"] = minDiskFreePct.Value.ToString(CultureInfo.InvariantCulture)
                    }));
            }
        }

        string ramText = ramPct.HasValue ? $"RAM {ramPct.Value:0.#}%" : "RAM non leggibile";
        string diskText = minDiskFreePct.HasValue ? $"disco {lowestDrive} {minDiskFreePct.Value:0.#}% libero" : "nessun disco fisso leggibile";
        string status = events.Count > 0 ? "attention" : "ok";
        return new PerceptionProbeReading(PerceptionSourceKind.SystemResources, true, status, $"{ramText}, {diskText}, {Environment.ProcessorCount} core CPU.", metrics, events);
    }

    private async Task<PerceptionProbeReading> SampleCalendarAsync(PerceptionSettings settings, CancellationToken cancellationToken)
    {
        if (!_calendarProvider.IsConfigured)
        {
            return new PerceptionProbeReading(
                PerceptionSourceKind.Calendar, false, "prepared",
                "Predisposto: nessun calendario collegato in questa versione (nessuna credenziale raccolta).",
                new Dictionary<string, string> { ["configured"] = "false" },
                []);
        }

        DateTimeOffset nowUtc = _timeProvider.GetUtcNow();
        DateTimeOffset untilUtc = nowUtc.AddMinutes(settings.CalendarLeadMinutes);
        IntegrationCallResult<IReadOnlyList<CalendarEventSummary>> res =
            await _calendarProvider.ListUpcomingAsync(nowUtc, untilUtc, cancellationToken).ConfigureAwait(false);

        if (!res.IsAvailable || res.Data is null)
        {
            return new PerceptionProbeReading(
                PerceptionSourceKind.Calendar, false, "unavailable",
                res.Message,
                new Dictionary<string, string> { ["configured"] = "true" },
                []);
        }

        int count = res.Data.Count;
        var events = new List<PerceptionEvent>();
        if (count > 0)
        {
            CalendarEventSummary next = res.Data.OrderBy(e => e.StartUtc).First();
            DateTimeOffset localStart = TimeZoneInfo.ConvertTime(next.StartUtc, _timeProvider.LocalTimeZone);
            // Metadata only: count and next start time (no full body/attendees).
            events.Add(new PerceptionEvent(
                EventId: Guid.NewGuid().ToString("N")[..12],
                TimestampUtc: nowUtc,
                Source: PerceptionSourceKind.Calendar,
                Category: "calendar_upcoming",
                DedupKey: $"cal:{PerceptionService.ComputeShortHash(next.Id)}",
                Priority: PerceptionPriority.High,
                Title: $"Impegno in arrivo alle {localStart:HH:mm}",
                Summary: count == 1
                    ? $"Hai 1 impegno in arrivo alle {localStart:HH:mm}."
                    : $"Hai {count} impegni nei prossimi {settings.CalendarLeadMinutes} minuti (prossimo alle {localStart:HH:mm}).",
                Metadata: new Dictionary<string, string>
                {
                    ["upcoming_count"] = count.ToString(CultureInfo.InvariantCulture),
                    ["next_start_utc"] = next.StartUtc.ToString("O", CultureInfo.InvariantCulture)
                }));
        }

        string summary = count == 0
            ? $"Nessun impegno nei prossimi {settings.CalendarLeadMinutes} minuti."
            : $"{count} impegni nei prossimi {settings.CalendarLeadMinutes} minuti.";
        return new PerceptionProbeReading(
            PerceptionSourceKind.Calendar, true, count > 0 ? "attention" : "ok",
            summary,
            new Dictionary<string, string> { ["upcoming_count"] = count.ToString(CultureInfo.InvariantCulture) },
            events);
    }

    private PerceptionProbeReading SampleGrowingFolders(
        PerceptionSettings settings,
        IReadOnlyList<string> allowedFolders,
        IReadOnlyDictionary<string, double> baselinesMb,
        CancellationToken cancellationToken)
    {
        if (allowedFolders.Count == 0)
        {
            return new PerceptionProbeReading(
                PerceptionSourceKind.GrowingFolders, true, "ok",
                "Nessuna cartella autorizzata configurata.",
                new Dictionary<string, string> { ["folders_checked"] = "0" },
                []);
        }

        DateTimeOffset nowUtc = _timeProvider.GetUtcNow();
        var events = new List<PerceptionEvent>();
        var updates = new Dictionary<string, double>(StringComparer.Ordinal);
        var parts = new List<string>();
        int checkedCount = 0;

        foreach (string rawFolder in allowedFolders.Take(10))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(rawFolder) || !Directory.Exists(rawFolder))
            {
                continue;
            }

            string full = Path.GetFullPath(rawFolder);
            if (IsReparsePoint(full))
            {
                continue;
            }

            (double sizeMb, bool truncated) = MeasureFolderSizeMb(full, cancellationToken);
            checkedCount++;
            string hashKey = PerceptionService.ComputeShortHash(full.ToUpperInvariant());
            string label = Path.GetFileName(full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (string.IsNullOrWhiteSpace(label)) label = full;

            updates[hashKey] = Math.Round(sizeMb, 1);
            parts.Add($"{label}: {FormatSize(sizeMb)}{(truncated ? "+" : string.Empty)}");

            if (baselinesMb.TryGetValue(hashKey, out double prevMb))
            {
                double deltaMb = sizeMb - prevMb;
                if (deltaMb >= settings.FolderGrowthAlertMb)
                {
                    events.Add(new PerceptionEvent(
                        EventId: Guid.NewGuid().ToString("N")[..12],
                        TimestampUtc: nowUtc,
                        Source: PerceptionSourceKind.GrowingFolders,
                        Category: "folder_growth",
                        DedupKey: $"folder:grow:{hashKey}:{(int)(sizeMb / 256)}",
                        Priority: PerceptionPriority.Normal,
                        Title: $"Cartella in crescita: {label}",
                        Summary: $"La cartella autorizzata {label} è cresciuta di {FormatSize(deltaMb)} (totale {FormatSize(sizeMb)}).",
                        Metadata: new Dictionary<string, string>
                        {
                            ["folder_hash"] = hashKey,
                            ["size_mb"] = Math.Round(sizeMb, 1).ToString(CultureInfo.InvariantCulture),
                            ["delta_mb"] = Math.Round(deltaMb, 1).ToString(CultureInfo.InvariantCulture)
                        }));
                }
            }
            else if (sizeMb >= settings.FolderMaxSizeAlertMb)
            {
                events.Add(new PerceptionEvent(
                    EventId: Guid.NewGuid().ToString("N")[..12],
                    TimestampUtc: nowUtc,
                    Source: PerceptionSourceKind.GrowingFolders,
                    Category: "folder_large",
                    DedupKey: $"folder:max:{hashKey}:{(int)(sizeMb / 1024)}",
                    Priority: PerceptionPriority.Low,
                    Title: $"Cartella grande: {label}",
                    Summary: $"La cartella autorizzata {label} occupa {FormatSize(sizeMb)} (soglia {FormatSize(settings.FolderMaxSizeAlertMb)}).",
                    Metadata: new Dictionary<string, string>
                    {
                        ["folder_hash"] = hashKey,
                        ["size_mb"] = Math.Round(sizeMb, 1).ToString(CultureInfo.InvariantCulture)
                    }));
            }
        }

        string summary = checkedCount == 0
            ? "Nessuna cartella autorizzata accessibile."
            : string.Join(", ", parts.Take(4));
        return new PerceptionProbeReading(
            PerceptionSourceKind.GrowingFolders, true, events.Count > 0 ? "attention" : "ok",
            summary,
            new Dictionary<string, string> { ["folders_checked"] = checkedCount.ToString(CultureInfo.InvariantCulture) },
            events,
            updates);
    }

    private PerceptionProbeReading SampleBatteryPower(PerceptionSettings settings)
    {
        if (!GetSystemPowerStatus(out SystemPowerStatus sps))
        {
            return new PerceptionProbeReading(
                PerceptionSourceKind.BatteryPower, false, "unavailable",
                "Stato alimentazione non leggibile.",
                new Dictionary<string, string>(),
                []);
        }

        bool hasBattery = (sps.BatteryFlag & 128) == 0 && sps.BatteryLifePercent <= 100;
        bool? onAc = sps.ACLineStatus switch { 1 => true, 0 => false, _ => null };
        int? pct = hasBattery ? sps.BatteryLifePercent : null;
        bool saver = (sps.SystemStatusFlag & 1) != 0;

        var metrics = new Dictionary<string, string>
        {
            ["has_battery"] = hasBattery ? "true" : "false",
            ["on_ac_power"] = onAc.HasValue ? (onAc.Value ? "true" : "false") : "unknown",
            ["power_saver"] = saver ? "true" : "false"
        };
        if (pct.HasValue)
        {
            metrics["battery_percent"] = pct.Value.ToString(CultureInfo.InvariantCulture);
        }

        var events = new List<PerceptionEvent>();
        if (pct.HasValue && onAc == false && pct.Value <= settings.BatteryLowPercent)
        {
            events.Add(new PerceptionEvent(
                EventId: Guid.NewGuid().ToString("N")[..12],
                TimestampUtc: _timeProvider.GetUtcNow(),
                Source: PerceptionSourceKind.BatteryPower,
                Category: "battery_low",
                DedupKey: $"power:bat:{(pct.Value / 5) * 5}",
                Priority: pct.Value <= 10 ? PerceptionPriority.Critical : PerceptionPriority.High,
                Title: $"Batteria bassa ({pct.Value}%)",
                Summary: $"Il PC è a batteria al {pct.Value}% (soglia {settings.BatteryLowPercent}%).",
                Metadata: metrics));
        }

        string summary = hasBattery
            ? $"Batteria {pct}% ({(onAc == true ? "alimentatore collegato" : "a batteria")}{(saver ? ", risparmio attivo" : string.Empty)})."
            : onAc == true ? "PC alimentato da rete (nessuna batteria rilevata)." : "Stato alimentazione parziale.";

        return new PerceptionProbeReading(PerceptionSourceKind.BatteryPower, true, events.Count > 0 ? "attention" : "ok", summary, metrics, events);
    }

    private static List<string> DiscoverGitRepos(IReadOnlyList<string> allowedFolders, CancellationToken ct)
    {
        var found = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (string raw in allowedFolders)
        {
            ct.ThrowIfCancellationRequested();
            if (found.Count >= MaxGitRepos || string.IsNullOrWhiteSpace(raw) || !Directory.Exists(raw)) continue;
            string root = Path.GetFullPath(raw);
            if (IsReparsePoint(root)) continue;

            if (HasGitMarker(root) && seen.Add(root))
            {
                found.Add(root);
                continue;
            }

            try
            {
                foreach (string sub in Directory.EnumerateDirectories(root))
                {
                    ct.ThrowIfCancellationRequested();
                    if (found.Count >= MaxGitRepos) break;
                    if (IsReparsePoint(sub)) continue;
                    if (HasGitMarker(sub) && seen.Add(sub))
                    {
                        found.Add(sub);
                    }
                }
            }
            catch
            {
                // Skip unreadable root.
            }
        }

        return found;
    }

    private static bool HasGitMarker(string dir)
    {
        string gitPath = Path.Combine(dir, ".git");
        return Directory.Exists(gitPath) || File.Exists(gitPath);
    }

    private static async Task<(bool Ok, bool GitNotFound, string Branch, int DirtyCount)> InspectGitRepoAsync(string repoDir, CancellationToken ct)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "git",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            psi.ArgumentList.Add("-C");
            psi.ArgumentList.Add(repoDir);
            psi.ArgumentList.Add("status");
            psi.ArgumentList.Add("--porcelain=v1");
            psi.ArgumentList.Add("--branch");

            using var proc = Process.Start(psi);
            if (proc is null)
            {
                return (false, true, string.Empty, 0);
            }

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(3));
            string stdout = await proc.StandardOutput.ReadToEndAsync(timeoutCts.Token).ConfigureAwait(false);
            await proc.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);

            if (proc.ExitCode != 0)
            {
                return (false, false, string.Empty, 0);
            }

            string branch = "unknown";
            int dirty = 0;
            foreach (string line in stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                string trimmed = line.TrimEnd('\r');
                if (trimmed.StartsWith("## ", StringComparison.Ordinal))
                {
                    string rest = trimmed[3..];
                    int dots = rest.IndexOf("...", StringComparison.Ordinal);
                    branch = dots >= 0 ? rest[..dots] : rest.Split(' ')[0];
                }
                else if (trimmed.Length >= 3)
                {
                    dirty++;
                }
            }

            return (true, false, branch, dirty);
        }
        catch (global::System.ComponentModel.Win32Exception)
        {
            return (false, true, string.Empty, 0);
        }
        catch
        {
            return (false, false, string.Empty, 0);
        }
    }

    private static (double SizeMb, bool Truncated) MeasureFolderSizeMb(string root, CancellationToken ct)
    {
        long totalBytes = 0;
        int visited = 0;
        bool truncated = false;
        var stack = new Stack<string>();
        stack.Push(root);

        while (stack.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            string current = stack.Pop();
            try
            {
                foreach (string file in Directory.EnumerateFiles(current))
                {
                    if (++visited > MaxFilesPerFolderWalk)
                    {
                        truncated = true;
                        break;
                    }

                    try
                    {
                        totalBytes += new FileInfo(file).Length;
                    }
                    catch
                    {
                        // Skip inaccessible file.
                    }
                }

                if (truncated) break;

                foreach (string sub in Directory.EnumerateDirectories(current))
                {
                    if (!IsReparsePoint(sub))
                    {
                        stack.Push(sub);
                    }
                }
            }
            catch
            {
                // Skip inaccessible directory.
            }
        }

        return (totalBytes / 1_048_576.0, truncated);
    }

    private static bool IsReparsePoint(string path)
    {
        try
        {
            return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
        }
        catch
        {
            return true;
        }
    }

    private static string FormatSize(double mb) =>
        mb >= 1024 ? $"{mb / 1024.0:0.##} GB" : $"{mb:0.#} MB";

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint GetWindowThreadProcessId(nint hWnd, out uint lpdwProcessId);

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhys;
        public ulong AvailPhys;
        public ulong TotalPageFile;
        public ulong AvailPageFile;
        public ulong TotalVirtual;
        public ulong AvailVirtual;
        public ulong AvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx lpBuffer);

    [StructLayout(LayoutKind.Sequential)]
    private struct SystemPowerStatus
    {
        public byte ACLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public int BatteryLifeTime;
        public int BatteryFullLifeTime;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemPowerStatus(out SystemPowerStatus lpSystemPowerStatus);
}
