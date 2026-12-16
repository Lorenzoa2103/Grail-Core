using System.Globalization;

namespace GeminiForWindows.Core.Snapshot;

/// <summary>
/// Computes a structured, redacted diff between two SystemSnapshot instances,
/// highlighting relevant changes (apps, services, drivers, disks, errors, OS build, hardware, network)
/// while guaranteeing the same sensitive-data redaction rules as Task 9.
/// </summary>
public static class SnapshotDiffEngine
{
    private const double DiskFreeGbDeltaThreshold = 0.5;
    private const double DiskUsedPercentDeltaThreshold = 1.0;
    private const double DiskTotalGbDeltaThreshold = 0.1;

    public static SystemSnapshotDiff ComputeDiff(
        SystemSnapshot previous,
        SystemSnapshot current,
        SnapshotRedactionContext? redactionContext = null)
    {
        ArgumentNullException.ThrowIfNull(previous);
        ArgumentNullException.ThrowIfNull(current);

        // Always re-apply Task 9 redaction on both inputs so no sensitive data can ever leak into the diff.
        SnapshotRedactionContext ctx = redactionContext ?? SnapshotRedactionContext.CreateFromEnvironment();
        SystemSnapshot safePrev = SnapshotRedactor.Redact(previous, ctx).Snapshot;
        SystemSnapshot safeCurr = SnapshotRedactor.Redact(current, ctx).Snapshot;

        IReadOnlyList<FieldChange> hardwareChanges = DiffHardware(safePrev.Hardware, safeCurr.Hardware);
        IReadOnlyList<FieldChange> windowsBuildChanges = DiffWindowsBuild(safePrev.WindowsBuild, safeCurr.WindowsBuild);
        SectionDiff<InstalledAppSnapshot, InstalledAppSnapshot, InstalledAppChange> appsDiff =
            DiffApps(safePrev.InstalledApps, safeCurr.InstalledApps);
        SectionDiff<ServiceSnapshot, ServiceSnapshot, ServiceChange> servicesDiff =
            DiffServices(safePrev.Services, safeCurr.Services);
        SectionDiff<DriverSnapshot, DriverSnapshot, DriverChange> driversDiff =
            DiffDrivers(safePrev.Drivers, safeCurr.Drivers);
        SectionDiff<DiskSnapshot, DiskSnapshot, DiskChange> disksDiff =
            DiffDisks(safePrev.Disks, safeCurr.Disks);
        SectionDiff<NetworkInterfaceSnapshot, NetworkInterfaceSnapshot, NetworkInterfaceChange> networkDiff =
            DiffNetwork(safePrev.Network, safeCurr.Network);
        ErrorSectionDiff errorsDiff = DiffErrors(safePrev.RecentErrors, safeCurr.RecentErrors);

        int totalChanges =
            hardwareChanges.Count +
            windowsBuildChanges.Count +
            appsDiff.TotalChanges +
            servicesDiff.TotalChanges +
            driversDiff.TotalChanges +
            disksDiff.TotalChanges +
            networkDiff.TotalChanges +
            errorsDiff.TotalChanges;

        var highlights = new List<string>();
        if (appsDiff.TotalChanges > 0)
        {
            highlights.Add($"App: +{appsDiff.Added.Count} aggiunte, -{appsDiff.Removed.Count} rimosse, ~{appsDiff.Changed.Count} aggiornate");
        }

        if (servicesDiff.TotalChanges > 0)
        {
            highlights.Add($"Servizi: +{servicesDiff.Added.Count} aggiunti, -{servicesDiff.Removed.Count} rimossi, ~{servicesDiff.Changed.Count} cambiati");
        }

        if (driversDiff.TotalChanges > 0)
        {
            highlights.Add($"Driver: +{driversDiff.Added.Count} aggiunti, -{driversDiff.Removed.Count} rimossi, ~{driversDiff.Changed.Count} cambiati");
        }

        if (disksDiff.TotalChanges > 0)
        {
            highlights.Add($"Dischi: +{disksDiff.Added.Count} aggiunti, -{disksDiff.Removed.Count} rimossi, ~{disksDiff.Changed.Count} variati");
        }

        if (errorsDiff.TotalChanges > 0)
        {
            highlights.Add($"Errori recenti: +{errorsDiff.Added.Count} nuovi, -{errorsDiff.Removed.Count} usciti dalla finestra");
        }

        if (windowsBuildChanges.Count > 0)
        {
            highlights.Add($"Build Windows: {windowsBuildChanges.Count} campi modificati");
        }

        if (hardwareChanges.Count > 0)
        {
            highlights.Add($"Hardware: {hardwareChanges.Count} campi modificati");
        }

        if (networkDiff.TotalChanges > 0)
        {
            highlights.Add($"Rete: +{networkDiff.Added.Count} aggiunte, -{networkDiff.Removed.Count} rimosse, ~{networkDiff.Changed.Count} cambiate");
        }

        if (highlights.Count == 0)
        {
            highlights.Add("Nessun cambiamento rilevante rilevato tra i due snapshot.");
        }

        return new SystemSnapshotDiff(
            SchemaVersion: SnapshotDiffSchema.CurrentVersion,
            FromSnapshotId: safePrev.SnapshotId,
            ToSnapshotId: safeCurr.SnapshotId,
            FromCapturedUtc: safePrev.CapturedUtc,
            ToCapturedUtc: safeCurr.CapturedUtc,
            Redacted: true,
            HasRelevantChanges: totalChanges > 0,
            TotalChangesCount: totalChanges,
            Highlights: highlights,
            HardwareChanges: hardwareChanges,
            WindowsBuildChanges: windowsBuildChanges,
            InstalledApps: appsDiff,
            Services: servicesDiff,
            Drivers: driversDiff,
            Disks: disksDiff,
            Network: networkDiff,
            RecentErrors: errorsDiff);
    }

    private static IReadOnlyList<FieldChange> DiffHardware(HardwareSnapshot prev, HardwareSnapshot curr)
    {
        var changes = new List<FieldChange>();
        AddIfChanged(changes, "cpu_name", prev.CpuName, curr.CpuName);
        AddIfChanged(changes, "architecture", prev.Architecture, curr.Architecture);
        if (prev.LogicalProcessors != curr.LogicalProcessors)
        {
            changes.Add(new FieldChange(
                "logical_processors",
                prev.LogicalProcessors.ToString(CultureInfo.InvariantCulture),
                curr.LogicalProcessors.ToString(CultureInfo.InvariantCulture)));
        }

        if (prev.TotalMemoryMb != curr.TotalMemoryMb)
        {
            changes.Add(new FieldChange(
                "total_memory_mb",
                prev.TotalMemoryMb?.ToString("F1", CultureInfo.InvariantCulture),
                curr.TotalMemoryMb?.ToString("F1", CultureInfo.InvariantCulture)));
        }

        string prevGpus = string.Join("; ", prev.Gpus.OrderBy(x => x, StringComparer.OrdinalIgnoreCase));
        string currGpus = string.Join("; ", curr.Gpus.OrderBy(x => x, StringComparer.OrdinalIgnoreCase));
        AddIfChanged(changes, "gpus", prevGpus, currGpus);
        return changes;
    }

    private static IReadOnlyList<FieldChange> DiffWindowsBuild(WindowsBuildSnapshot prev, WindowsBuildSnapshot curr)
    {
        var changes = new List<FieldChange>();
        AddIfChanged(changes, "product_name", prev.ProductName, curr.ProductName);
        AddIfChanged(changes, "edition_id", prev.EditionId, curr.EditionId);
        AddIfChanged(changes, "display_version", prev.DisplayVersion, curr.DisplayVersion);
        AddIfChanged(changes, "current_build", prev.CurrentBuild, curr.CurrentBuild);
        if (prev.Ubr != curr.Ubr)
        {
            changes.Add(new FieldChange(
                "ubr",
                prev.Ubr?.ToString(CultureInfo.InvariantCulture),
                curr.Ubr?.ToString(CultureInfo.InvariantCulture)));
        }

        AddIfChanged(changes, "os_version", prev.OsVersion, curr.OsVersion);
        return changes;
    }

    private static SectionDiff<InstalledAppSnapshot, InstalledAppSnapshot, InstalledAppChange> DiffApps(
        IReadOnlyList<InstalledAppSnapshot> prev,
        IReadOnlyList<InstalledAppSnapshot> curr)
    {
        Dictionary<string, InstalledAppSnapshot> prevMap = ToUniqueMap(prev, a => a.Name);
        Dictionary<string, InstalledAppSnapshot> currMap = ToUniqueMap(curr, a => a.Name);

        var added = new List<InstalledAppSnapshot>();
        var removed = new List<InstalledAppSnapshot>();
        var changed = new List<InstalledAppChange>();

        foreach ((string key, InstalledAppSnapshot currApp) in currMap)
        {
            if (!prevMap.TryGetValue(key, out InstalledAppSnapshot? prevApp))
            {
                added.Add(currApp);
                continue;
            }

            if (!string.Equals(prevApp.Version, currApp.Version, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(prevApp.Publisher, currApp.Publisher, StringComparison.OrdinalIgnoreCase))
            {
                changed.Add(new InstalledAppChange(
                    Name: currApp.Name,
                    BeforeVersion: prevApp.Version,
                    AfterVersion: currApp.Version,
                    BeforePublisher: prevApp.Publisher,
                    AfterPublisher: currApp.Publisher));
            }
        }

        foreach ((string key, InstalledAppSnapshot prevApp) in prevMap)
        {
            if (!currMap.ContainsKey(key))
            {
                removed.Add(prevApp);
            }
        }

        return new SectionDiff<InstalledAppSnapshot, InstalledAppSnapshot, InstalledAppChange>(
            Added: added.OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ToArray(),
            Removed: removed.OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ToArray(),
            Changed: changed.OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ToArray());
    }

    private static SectionDiff<ServiceSnapshot, ServiceSnapshot, ServiceChange> DiffServices(
        IReadOnlyList<ServiceSnapshot> prev,
        IReadOnlyList<ServiceSnapshot> curr)
    {
        Dictionary<string, ServiceSnapshot> prevMap = ToUniqueMap(prev, s => s.Name);
        Dictionary<string, ServiceSnapshot> currMap = ToUniqueMap(curr, s => s.Name);

        var added = new List<ServiceSnapshot>();
        var removed = new List<ServiceSnapshot>();
        var changed = new List<ServiceChange>();

        foreach ((string key, ServiceSnapshot currSvc) in currMap)
        {
            if (!prevMap.TryGetValue(key, out ServiceSnapshot? prevSvc))
            {
                added.Add(currSvc);
                continue;
            }

            if (!string.Equals(prevSvc.Status, currSvc.Status, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(prevSvc.StartType, currSvc.StartType, StringComparison.OrdinalIgnoreCase))
            {
                changed.Add(new ServiceChange(
                    Name: currSvc.Name,
                    DisplayName: currSvc.DisplayName,
                    BeforeStatus: prevSvc.Status,
                    AfterStatus: currSvc.Status,
                    BeforeStartType: prevSvc.StartType,
                    AfterStartType: currSvc.StartType));
            }
        }

        foreach ((string key, ServiceSnapshot prevSvc) in prevMap)
        {
            if (!currMap.ContainsKey(key))
            {
                removed.Add(prevSvc);
            }
        }

        return new SectionDiff<ServiceSnapshot, ServiceSnapshot, ServiceChange>(
            Added: added.OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase).ToArray(),
            Removed: removed.OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase).ToArray(),
            Changed: changed.OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase).ToArray());
    }

    private static SectionDiff<DriverSnapshot, DriverSnapshot, DriverChange> DiffDrivers(
        IReadOnlyList<DriverSnapshot> prev,
        IReadOnlyList<DriverSnapshot> curr)
    {
        Dictionary<string, DriverSnapshot> prevMap = ToUniqueMap(prev, d => d.Name);
        Dictionary<string, DriverSnapshot> currMap = ToUniqueMap(curr, d => d.Name);

        var added = new List<DriverSnapshot>();
        var removed = new List<DriverSnapshot>();
        var changed = new List<DriverChange>();

        foreach ((string key, DriverSnapshot currDrv) in currMap)
        {
            if (!prevMap.TryGetValue(key, out DriverSnapshot? prevDrv))
            {
                added.Add(currDrv);
                continue;
            }

            if (!string.Equals(prevDrv.Status, currDrv.Status, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(prevDrv.StartType, currDrv.StartType, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(prevDrv.ServiceType, currDrv.ServiceType, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(prevDrv.ImagePath ?? string.Empty, currDrv.ImagePath ?? string.Empty, StringComparison.OrdinalIgnoreCase))
            {
                changed.Add(new DriverChange(
                    Name: currDrv.Name,
                    DisplayName: currDrv.DisplayName,
                    BeforeStatus: prevDrv.Status,
                    AfterStatus: currDrv.Status,
                    BeforeStartType: prevDrv.StartType,
                    AfterStartType: currDrv.StartType,
                    BeforeImagePath: prevDrv.ImagePath,
                    AfterImagePath: currDrv.ImagePath));
            }
        }

        foreach ((string key, DriverSnapshot prevDrv) in prevMap)
        {
            if (!currMap.ContainsKey(key))
            {
                removed.Add(prevDrv);
            }
        }

        return new SectionDiff<DriverSnapshot, DriverSnapshot, DriverChange>(
            Added: added.OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase).ToArray(),
            Removed: removed.OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase).ToArray(),
            Changed: changed.OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase).ToArray());
    }

    private static SectionDiff<DiskSnapshot, DiskSnapshot, DiskChange> DiffDisks(
        IReadOnlyList<DiskSnapshot> prev,
        IReadOnlyList<DiskSnapshot> curr)
    {
        Dictionary<string, DiskSnapshot> prevMap = ToUniqueMap(prev, d => d.Name);
        Dictionary<string, DiskSnapshot> currMap = ToUniqueMap(curr, d => d.Name);

        var added = new List<DiskSnapshot>();
        var removed = new List<DiskSnapshot>();
        var changed = new List<DiskChange>();

        foreach ((string key, DiskSnapshot currDisk) in currMap)
        {
            if (!prevMap.TryGetValue(key, out DiskSnapshot? prevDisk))
            {
                added.Add(currDisk);
                continue;
            }

            double deltaFreeGb = Math.Round(currDisk.FreeGb - prevDisk.FreeGb, 2);
            bool significantSpaceChange =
                Math.Abs(deltaFreeGb) >= DiskFreeGbDeltaThreshold ||
                Math.Abs(currDisk.UsedPercent - prevDisk.UsedPercent) >= DiskUsedPercentDeltaThreshold ||
                Math.Abs(currDisk.TotalGb - prevDisk.TotalGb) >= DiskTotalGbDeltaThreshold;

            bool metadataChange =
                !string.Equals(prevDisk.Format, currDisk.Format, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(prevDisk.DriveType, currDisk.DriveType, StringComparison.OrdinalIgnoreCase);

            if (significantSpaceChange || metadataChange)
            {
                changed.Add(new DiskChange(
                    Name: currDisk.Name,
                    BeforeFreeGb: prevDisk.FreeGb,
                    AfterFreeGb: currDisk.FreeGb,
                    DeltaFreeGb: deltaFreeGb,
                    BeforeUsedPercent: prevDisk.UsedPercent,
                    AfterUsedPercent: currDisk.UsedPercent,
                    BeforeTotalGb: prevDisk.TotalGb,
                    AfterTotalGb: currDisk.TotalGb,
                    BeforeFormat: prevDisk.Format,
                    AfterFormat: currDisk.Format));
            }
        }

        foreach ((string key, DiskSnapshot prevDisk) in prevMap)
        {
            if (!currMap.ContainsKey(key))
            {
                removed.Add(prevDisk);
            }
        }

        return new SectionDiff<DiskSnapshot, DiskSnapshot, DiskChange>(
            Added: added.OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase).ToArray(),
            Removed: removed.OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase).ToArray(),
            Changed: changed.OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase).ToArray());
    }

    private static SectionDiff<NetworkInterfaceSnapshot, NetworkInterfaceSnapshot, NetworkInterfaceChange> DiffNetwork(
        IReadOnlyList<NetworkInterfaceSnapshot> prev,
        IReadOnlyList<NetworkInterfaceSnapshot> curr)
    {
        Dictionary<string, NetworkInterfaceSnapshot> prevMap = ToUniqueMap(prev, n => n.Name);
        Dictionary<string, NetworkInterfaceSnapshot> currMap = ToUniqueMap(curr, n => n.Name);

        var added = new List<NetworkInterfaceSnapshot>();
        var removed = new List<NetworkInterfaceSnapshot>();
        var changed = new List<NetworkInterfaceChange>();

        foreach ((string key, NetworkInterfaceSnapshot currNet) in currMap)
        {
            if (!prevMap.TryGetValue(key, out NetworkInterfaceSnapshot? prevNet))
            {
                added.Add(currNet);
                continue;
            }

            string[] prevIps = prevNet.IpAddresses.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToArray();
            string[] currIps = currNet.IpAddresses.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToArray();

            if (!string.Equals(prevNet.OperationalStatus, currNet.OperationalStatus, StringComparison.OrdinalIgnoreCase) ||
                !prevIps.SequenceEqual(currIps, StringComparer.OrdinalIgnoreCase))
            {
                changed.Add(new NetworkInterfaceChange(
                    Name: currNet.Name,
                    BeforeStatus: prevNet.OperationalStatus,
                    AfterStatus: currNet.OperationalStatus,
                    BeforeIps: prevIps,
                    AfterIps: currIps));
            }
        }

        foreach ((string key, NetworkInterfaceSnapshot prevNet) in prevMap)
        {
            if (!currMap.ContainsKey(key))
            {
                removed.Add(prevNet);
            }
        }

        return new SectionDiff<NetworkInterfaceSnapshot, NetworkInterfaceSnapshot, NetworkInterfaceChange>(
            Added: added.OrderBy(n => n.Name, StringComparer.OrdinalIgnoreCase).ToArray(),
            Removed: removed.OrderBy(n => n.Name, StringComparer.OrdinalIgnoreCase).ToArray(),
            Changed: changed.OrderBy(n => n.Name, StringComparer.OrdinalIgnoreCase).ToArray());
    }

    private static ErrorSectionDiff DiffErrors(
        IReadOnlyList<RecentErrorSnapshot> prev,
        IReadOnlyList<RecentErrorSnapshot> curr)
    {
        static string BuildKey(RecentErrorSnapshot e) =>
            $"{e.LogName}|{e.TimeUtc.ToUniversalTime():O}|{e.Level}|{e.Source}|{e.EventId}|{e.Message}";

        var prevKeys = new HashSet<string>(prev.Select(BuildKey), StringComparer.Ordinal);
        var currKeys = new HashSet<string>(curr.Select(BuildKey), StringComparer.Ordinal);

        RecentErrorSnapshot[] added = curr
            .Where(e => !prevKeys.Contains(BuildKey(e)))
            .OrderByDescending(e => e.TimeUtc)
            .ToArray();

        RecentErrorSnapshot[] removed = prev
            .Where(e => !currKeys.Contains(BuildKey(e)))
            .OrderByDescending(e => e.TimeUtc)
            .ToArray();

        return new ErrorSectionDiff(Added: added, Removed: removed);
    }

    private static Dictionary<string, T> ToUniqueMap<T>(IEnumerable<T> items, Func<T, string> keySelector)
    {
        var map = new Dictionary<string, T>(StringComparer.OrdinalIgnoreCase);
        foreach (T item in items)
        {
            string key = keySelector(item)?.Trim() ?? string.Empty;
            if (!string.IsNullOrEmpty(key) && !map.ContainsKey(key))
            {
                map[key] = item;
            }
        }

        return map;
    }

    private static void AddIfChanged(List<FieldChange> list, string field, string? before, string? after)
    {
        if (!string.Equals(before ?? string.Empty, after ?? string.Empty, StringComparison.OrdinalIgnoreCase))
        {
            list.Add(new FieldChange(field, before, after));
        }
    }
}
