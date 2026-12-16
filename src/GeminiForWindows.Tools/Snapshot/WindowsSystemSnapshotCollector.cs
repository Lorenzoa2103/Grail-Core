using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using GeminiForWindows.Core;
using GeminiForWindows.Core.Snapshot;
using Microsoft.Win32;

namespace GeminiForWindows.Tools.Snapshot;

/// <summary>
/// Read-only Windows collector for versioned PC state snapshots.
/// Uses native .NET/Win32/Registry APIs only (no shell commands, no serial/PII fields).
/// </summary>
public sealed class WindowsSystemSnapshotCollector : ISystemSnapshotCollector
{
    public const int DefaultMaxErrorsPerLog = 25;
    private const int MaxEventLogScanEntries = 500;
    private const int MaxErrorMessageChars = 300;

    private static readonly (RegistryHive Hive, RegistryView View, string SubKey)[] UninstallSources =
    [
        (RegistryHive.LocalMachine, RegistryView.Registry64, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"),
        (RegistryHive.LocalMachine, RegistryView.Registry32, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"),
        (RegistryHive.CurrentUser, RegistryView.Default, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall")
    ];

    private static readonly string[] AllowedEventLogs = ["Application", "System"];

    private readonly int _maxErrorsPerLog;

    public WindowsSystemSnapshotCollector(int maxErrorsPerLog = DefaultMaxErrorsPerLog)
    {
        _maxErrorsPerLog = Math.Clamp(maxErrorsPerLog, 1, 100);
    }

    public Task<SystemSnapshot> CollectAsync(CancellationToken cancellationToken = default)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("WindowsSystemSnapshotCollector è disponibile solo su Windows.");
        }

        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();

            HardwareSnapshot hardware = CollectHardware();
            cancellationToken.ThrowIfCancellationRequested();

            WindowsBuildSnapshot windowsBuild = CollectWindowsBuild();
            cancellationToken.ThrowIfCancellationRequested();

            IReadOnlyList<DriverSnapshot> drivers = CollectDrivers(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();

            IReadOnlyList<InstalledAppSnapshot> apps = CollectInstalledApps(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();

            IReadOnlyList<ServiceSnapshot> services = CollectServices(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();

            IReadOnlyList<NetworkInterfaceSnapshot> network = CollectNetwork(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();

            IReadOnlyList<DiskSnapshot> disks = CollectDisks();
            cancellationToken.ThrowIfCancellationRequested();

            IReadOnlyList<RecentErrorSnapshot> recentErrors = CollectRecentErrors(cancellationToken);

            return new SystemSnapshot(
                SchemaVersion: SystemSnapshotSchema.CurrentVersion,
                SnapshotId: Guid.NewGuid().ToString("N"),
                CapturedUtc: DateTimeOffset.UtcNow,
                AppVersion: AppInfo.Version,
                Redacted: false,
                Hardware: hardware,
                WindowsBuild: windowsBuild,
                Drivers: drivers,
                InstalledApps: apps,
                Services: services,
                Network: network,
                Disks: disks,
                RecentErrors: recentErrors);
        }, cancellationToken);
    }

    private static HardwareSnapshot CollectHardware()
    {
        string cpuName = ReadRegistryString(
            RegistryHive.LocalMachine,
            RegistryView.Registry64,
            @"HARDWARE\DESCRIPTION\System\CentralProcessor\0",
            "ProcessorNameString") ?? "Unknown CPU";

        (double? totalMb, double? availMb) = ReadMemoryMb();
        IReadOnlyList<string> gpus = CollectGpuNames();

        return new HardwareSnapshot(
            CpuName: cpuName,
            Architecture: RuntimeInformation.OSArchitecture.ToString(),
            LogicalProcessors: Environment.ProcessorCount,
            TotalMemoryMb: totalMb,
            AvailableMemoryMb: availMb,
            Gpus: gpus);
    }

    private static IReadOnlyList<string> CollectGpuNames()
    {
        var gpus = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using RegistryKey baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using RegistryKey? displayClass = baseKey.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
            if (displayClass is not null)
            {
                foreach (string subName in displayClass.GetSubKeyNames())
                {
                    if (subName.Length != 4 || !subName.All(char.IsDigit))
                    {
                        continue;
                    }

                    try
                    {
                        using RegistryKey? gpuKey = displayClass.OpenSubKey(subName);
                        string? desc = (gpuKey?.GetValue("DriverDesc") as string)?.Trim();
                        if (!string.IsNullOrWhiteSpace(desc))
                        {
                            gpus.Add(desc);
                        }
                    }
                    catch
                    {
                        // Skip inaccessible subkey.
                    }
                }
            }
        }
        catch
        {
            // Ignore registry access failure.
        }

        return gpus.OrderBy(g => g, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static WindowsBuildSnapshot CollectWindowsBuild()
    {
        const string ntKey = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion";
        string productName = ReadRegistryString(RegistryHive.LocalMachine, RegistryView.Registry64, ntKey, "ProductName") ?? string.Empty;
        string editionId = ReadRegistryString(RegistryHive.LocalMachine, RegistryView.Registry64, ntKey, "EditionID") ?? string.Empty;
        string displayVersion = ReadRegistryString(RegistryHive.LocalMachine, RegistryView.Registry64, ntKey, "DisplayVersion")
            ?? ReadRegistryString(RegistryHive.LocalMachine, RegistryView.Registry64, ntKey, "ReleaseId")
            ?? string.Empty;
        string currentBuild = ReadRegistryString(RegistryHive.LocalMachine, RegistryView.Registry64, ntKey, "CurrentBuild")
            ?? Environment.OSVersion.Version.Build.ToString();
        int? ubr = ReadRegistryInt(RegistryHive.LocalMachine, RegistryView.Registry64, ntKey, "UBR");

        return new WindowsBuildSnapshot(
            OsDescription: RuntimeInformation.OSDescription,
            ProductName: productName,
            EditionId: editionId,
            DisplayVersion: displayVersion,
            CurrentBuild: currentBuild,
            Ubr: ubr,
            OsVersion: Environment.OSVersion.Version.ToString(),
            UptimeMinutes: Math.Round(TimeSpan.FromMilliseconds(Environment.TickCount64).TotalMinutes, 1));
    }

    private static IReadOnlyList<DriverSnapshot> CollectDrivers(CancellationToken cancellationToken)
    {
        var drivers = new List<DriverSnapshot>();
        ServiceController[] devices;
        try
        {
            devices = ServiceController.GetDevices();
        }
        catch
        {
            return drivers;
        }

        try
        {
            using RegistryKey hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using RegistryKey? servicesRoot = hklm.OpenSubKey(@"SYSTEM\CurrentControlSet\Services");

            foreach (ServiceController dev in devices)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    string name = dev.ServiceName;
                    string displayName = dev.DisplayName;
                    string status = dev.Status.ToString();
                    string serviceType = dev.ServiceType.ToString();
                    string startType = "Unknown";
                    string? imagePath = null;

                    if (servicesRoot is not null)
                    {
                        try
                        {
                            using RegistryKey? drvKey = servicesRoot.OpenSubKey(name);
                            if (drvKey is not null)
                            {
                                if (drvKey.GetValue("Start") is int startCode)
                                {
                                    startType = MapDriverStartType(startCode);
                                }

                                imagePath = (drvKey.GetValue("ImagePath") as string)?.Trim();
                                if (string.IsNullOrWhiteSpace(imagePath))
                                {
                                    imagePath = null;
                                }
                            }
                        }
                        catch
                        {
                            // Skip inaccessible driver metadata.
                        }
                    }

                    drivers.Add(new DriverSnapshot(
                        Name: name,
                        DisplayName: displayName,
                        Status: status,
                        ServiceType: serviceType,
                        StartType: startType,
                        ImagePath: imagePath));
                }
                catch
                {
                    // Skip inaccessible driver entry.
                }
            }
        }
        finally
        {
            foreach (ServiceController dev in devices)
            {
                dev.Dispose();
            }
        }

        return drivers
            .OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static IReadOnlyList<InstalledAppSnapshot> CollectInstalledApps(CancellationToken cancellationToken)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var apps = new List<InstalledAppSnapshot>();

        foreach ((RegistryHive hive, RegistryView view, string subKeyPath) in UninstallSources)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                using RegistryKey baseKey = RegistryKey.OpenBaseKey(hive, view);
                using RegistryKey? uninstallKey = baseKey.OpenSubKey(subKeyPath);
                if (uninstallKey is null)
                {
                    continue;
                }

                foreach (string subKeyName in uninstallKey.GetSubKeyNames())
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    try
                    {
                        using RegistryKey? appKey = uninstallKey.OpenSubKey(subKeyName);
                        string? displayName = (appKey?.GetValue("DisplayName") as string)?.Trim();
                        if (string.IsNullOrWhiteSpace(displayName))
                        {
                            continue;
                        }

                        string version = (appKey?.GetValue("DisplayVersion") as string)?.Trim() ?? string.Empty;
                        string publisher = (appKey?.GetValue("Publisher") as string)?.Trim() ?? string.Empty;
                        string? installDate = (appKey?.GetValue("InstallDate") as string)?.Trim();
                        if (string.IsNullOrWhiteSpace(installDate))
                        {
                            installDate = null;
                        }

                        string dedupeKey = $"{displayName}|{version}";
                        if (seen.Add(dedupeKey))
                        {
                            apps.Add(new InstalledAppSnapshot(
                                Name: displayName,
                                Version: version,
                                Publisher: publisher,
                                InstallDate: installDate));
                        }
                    }
                    catch
                    {
                        // Skip unreadable subkey.
                    }
                }
            }
            catch
            {
                // Skip inaccessible hive.
            }
        }

        return apps
            .OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(a => a.Version, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static IReadOnlyList<ServiceSnapshot> CollectServices(CancellationToken cancellationToken)
    {
        var list = new List<ServiceSnapshot>();
        ServiceController[] services;
        try
        {
            services = ServiceController.GetServices();
        }
        catch
        {
            return list;
        }

        try
        {
            foreach (ServiceController svc in services)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    string startType;
                    try
                    {
                        startType = svc.StartType.ToString();
                    }
                    catch
                    {
                        startType = "Unknown";
                    }

                    list.Add(new ServiceSnapshot(
                        Name: svc.ServiceName,
                        DisplayName: svc.DisplayName,
                        Status: svc.Status.ToString(),
                        StartType: startType));
                }
                catch
                {
                    // Skip inaccessible service.
                }
            }
        }
        finally
        {
            foreach (ServiceController svc in services)
            {
                svc.Dispose();
            }
        }

        return list
            .OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static IReadOnlyList<NetworkInterfaceSnapshot> CollectNetwork(CancellationToken cancellationToken)
    {
        var interfaces = new List<NetworkInterfaceSnapshot>();
        NetworkInterface[] all;
        try
        {
            all = NetworkInterface.GetAllNetworkInterfaces();
        }
        catch
        {
            return interfaces;
        }

        foreach (NetworkInterface nic in all)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var ipList = new List<string>();
                var gatewayList = new List<string>();
                var dnsList = new List<string>();

                try
                {
                    IPInterfaceProperties ipProps = nic.GetIPProperties();
                    foreach (UnicastIPAddressInformation uni in ipProps.UnicastAddresses)
                    {
                        ipList.Add(uni.Address.ToString());
                    }

                    foreach (GatewayIPAddressInformation gw in ipProps.GatewayAddresses)
                    {
                        gatewayList.Add(gw.Address.ToString());
                    }

                    foreach (var dns in ipProps.DnsAddresses)
                    {
                        dnsList.Add(dns.ToString());
                    }
                }
                catch
                {
                    // Skip IP properties on restricted adapters.
                }

                double? speedMbps = nic.Speed > 0 ? Math.Round(nic.Speed / 1_000_000.0, 1) : null;

                // Note: Physical/MAC addresses are intentionally excluded to avoid leaking hardware identifiers.
                interfaces.Add(new NetworkInterfaceSnapshot(
                    Name: nic.Name,
                    Description: nic.Description,
                    InterfaceType: nic.NetworkInterfaceType.ToString(),
                    OperationalStatus: nic.OperationalStatus.ToString(),
                    SpeedMbps: speedMbps,
                    IpAddresses: ipList,
                    GatewayAddresses: gatewayList,
                    DnsAddresses: dnsList));
            }
            catch
            {
                // Skip inaccessible interface.
            }
        }

        return interfaces
            .OrderBy(n => n.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static IReadOnlyList<DiskSnapshot> CollectDisks()
    {
        var disks = new List<DiskSnapshot>();
        foreach (DriveInfo drive in DriveInfo.GetDrives())
        {
            try
            {
                if (!drive.IsReady)
                {
                    continue;
                }

                double totalGb = Math.Round(drive.TotalSize / 1_073_741_824.0, 2);
                double freeGb = Math.Round(drive.AvailableFreeSpace / 1_073_741_824.0, 2);
                double usedPercent = drive.TotalSize > 0
                    ? Math.Round((double)(drive.TotalSize - drive.AvailableFreeSpace) / drive.TotalSize * 100.0, 1)
                    : 0.0;

                // Note: VolumeLabel is intentionally excluded to avoid leaking personal drive names.
                disks.Add(new DiskSnapshot(
                    Name: drive.Name,
                    DriveType: drive.DriveType.ToString(),
                    Format: drive.DriveFormat,
                    TotalGb: totalGb,
                    FreeGb: freeGb,
                    UsedPercent: usedPercent));
            }
            catch
            {
                // Skip inaccessible drive.
            }
        }

        return disks
            .OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private IReadOnlyList<RecentErrorSnapshot> CollectRecentErrors(CancellationToken cancellationToken)
    {
        var errors = new List<RecentErrorSnapshot>();

        foreach (string logName in AllowedEventLogs)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                using var eventLog = new EventLog(logName);
                int totalCount = eventLog.Entries.Count;
                int minIndex = Math.Max(0, totalCount - MaxEventLogScanEntries);
                int collectedForLog = 0;

                for (int i = totalCount - 1; i >= minIndex && collectedForLog < _maxErrorsPerLog; i--)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    EventLogEntry entry;
                    try
                    {
                        entry = eventLog.Entries[i];
                    }
                    catch
                    {
                        continue;
                    }

                    if (entry.EntryType != EventLogEntryType.Error)
                    {
                        continue;
                    }

                    string msg = (entry.Message ?? string.Empty).Replace("\r\n", " ").Replace('\n', ' ').Trim();
                    if (msg.Length > MaxErrorMessageChars)
                    {
                        msg = string.Concat(msg.AsSpan(0, MaxErrorMessageChars), "...");
                    }

                    errors.Add(new RecentErrorSnapshot(
                        LogName: logName,
                        TimeUtc: entry.TimeGenerated.ToUniversalTime(),
                        Level: entry.EntryType.ToString(),
                        Source: entry.Source ?? string.Empty,
                        EventId: entry.InstanceId & 0xFFFF,
                        Message: msg));
                    collectedForLog++;
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                // Skip unreadable log.
            }
        }

        return errors
            .OrderByDescending(e => e.TimeUtc)
            .ToArray();
    }

    private static string MapDriverStartType(int startCode) => startCode switch
    {
        0 => "Boot",
        1 => "System",
        2 => "Automatic",
        3 => "Manual",
        4 => "Disabled",
        _ => startCode.ToString()
    };

    private static string? ReadRegistryString(RegistryHive hive, RegistryView view, string subKeyPath, string valueName)
    {
        try
        {
            using RegistryKey baseKey = RegistryKey.OpenBaseKey(hive, view);
            using RegistryKey? subKey = baseKey.OpenSubKey(subKeyPath);
            string? value = (subKey?.GetValue(valueName) as string)?.Trim();
            return string.IsNullOrWhiteSpace(value) ? null : value;
        }
        catch
        {
            return null;
        }
    }

    private static int? ReadRegistryInt(RegistryHive hive, RegistryView view, string subKeyPath, string valueName)
    {
        try
        {
            using RegistryKey baseKey = RegistryKey.OpenBaseKey(hive, view);
            using RegistryKey? subKey = baseKey.OpenSubKey(subKeyPath);
            object? value = subKey?.GetValue(valueName);
            return value is int i ? i : null;
        }
        catch
        {
            return null;
        }
    }

    private static (double? TotalMb, double? AvailableMb) ReadMemoryMb()
    {
        var status = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        if (!GlobalMemoryStatusEx(ref status) || status.TotalPhys == 0)
        {
            return (null, null);
        }

        double totalMb = Math.Round(status.TotalPhys / 1_048_576.0, 1);
        double availMb = Math.Round(status.AvailPhys / 1_048_576.0, 1);
        return (totalMb, availMb);
    }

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
}

