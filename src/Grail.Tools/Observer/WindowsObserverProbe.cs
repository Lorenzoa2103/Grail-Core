using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.ServiceProcess;
using Grail.Core.Observer;
using Microsoft.Win32;

namespace Grail.Tools.Observer;

/// <summary>
/// Lightweight, strictly read-only Windows probe for the JARVIS background observer.
/// Runs without administrator privileges and without invoking any shell.
/// Degrades gracefully if any individual source (such as the Security Event Log) is inaccessible.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsObserverProbe : IObserverProbe
{
    private const int MaxEventLogScan = 500;
    private const long FailedLogonEventId = 4625;

    private static readonly (string Label, RegistryHive Hive, RegistryView View, string SubKey)[] RunKeySources =
    [
        ("HKCU\\Run", RegistryHive.CurrentUser, RegistryView.Default, @"Software\Microsoft\Windows\CurrentVersion\Run"),
        ("HKLM\\Run", RegistryHive.LocalMachine, RegistryView.Registry64, @"Software\Microsoft\Windows\CurrentVersion\Run"),
        ("HKLM\\WOW6432Node\\Run", RegistryHive.LocalMachine, RegistryView.Registry32, @"Software\Microsoft\Windows\CurrentVersion\Run")
    ];

    private static readonly (RegistryHive Hive, RegistryView View, string SubKey)[] UninstallSources =
    [
        (RegistryHive.LocalMachine, RegistryView.Registry64, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"),
        (RegistryHive.LocalMachine, RegistryView.Registry32, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"),
        (RegistryHive.CurrentUser, RegistryView.Default, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall")
    ];

    public Task<ObserverProbeSnapshot> CollectAsync(TimeSpan lookbackWindow, CancellationToken cancellationToken = default)
    {
        return Task.Run(() => Collect(lookbackWindow, cancellationToken), cancellationToken);
    }

    private static ObserverProbeSnapshot Collect(TimeSpan lookbackWindow, CancellationToken cancellationToken)
    {
        DateTimeOffset nowUtc = DateTimeOffset.UtcNow;
        DateTime cutoffUtc = nowUtc.Subtract(lookbackWindow > TimeSpan.Zero ? lookbackWindow : TimeSpan.FromHours(1)).UtcDateTime;

        IReadOnlyList<DiskMetric> disks = ReadDisks(cancellationToken);
        double? ramUsed = ReadRamUsedPercent();
        int recentErrors = CountRecentEventLogErrors("Application", cutoffUtc, cancellationToken)
                         + CountRecentEventLogErrors("System", cutoffUtc, cancellationToken);
        (int pendingUpdates, bool rebootRequired) = ReadWindowsUpdateIndicators();
        IReadOnlyList<string> startupItems = ReadStartupIdentifiers(cancellationToken);
        IReadOnlyList<string> installedApps = ReadInstalledAppIdentifiers(cancellationToken);
        IReadOnlyList<string> services = ReadServiceIdentifiers(cancellationToken);
        int? failedLogins = TryCountRecentFailedLogins(cutoffUtc, cancellationToken);

        return new ObserverProbeSnapshot(
            CapturedUtc: nowUtc,
            Disks: disks,
            RamUsedPercent: ramUsed,
            RecentEventLogErrors: recentErrors,
            PendingWindowsUpdates: pendingUpdates,
            WindowsUpdateRebootRequired: rebootRequired,
            StartupItemIdentifiers: startupItems,
            InstalledAppIdentifiers: installedApps,
            ServiceIdentifiers: services,
            RecentFailedLogins: failedLogins);
    }

    private static IReadOnlyList<DiskMetric> ReadDisks(CancellationToken cancellationToken)
    {
        var result = new List<DiskMetric>();
        try
        {
            foreach (DriveInfo drive in DriveInfo.GetDrives())
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    if (!drive.IsReady || drive.DriveType != DriveType.Fixed || drive.TotalSize <= 0)
                    {
                        continue;
                    }

                    double totalGb = Math.Round(drive.TotalSize / 1_073_741_824.0, 2);
                    double freeGb = Math.Round(drive.AvailableFreeSpace / 1_073_741_824.0, 2);
                    double freePct = Math.Round((double)drive.AvailableFreeSpace / drive.TotalSize * 100.0, 1);
                    result.Add(new DiskMetric(drive.Name, totalGb, freeGb, freePct));
                }
                catch
                {
                    // Skip temporarily unavailable drive.
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            // Return empty list on enumeration error.
        }

        return result;
    }

    private static double? ReadRamUsedPercent()
    {
        var status = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        if (!GlobalMemoryStatusEx(ref status) || status.TotalPhys == 0)
        {
            return null;
        }

        return Math.Round((double)(status.TotalPhys - status.AvailPhys) / status.TotalPhys * 100.0, 1);
    }

    private static int CountRecentEventLogErrors(string logName, DateTime cutoffUtc, CancellationToken cancellationToken)
    {
        int count = 0;
        try
        {
            using var eventLog = new EventLog(logName);
            int total = eventLog.Entries.Count;
            int minIndex = Math.Max(0, total - MaxEventLogScan);

            for (int i = total - 1; i >= minIndex; i--)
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

                if (entry.TimeGenerated.ToUniversalTime() < cutoffUtc)
                {
                    break;
                }

                if (entry.EntryType == EventLogEntryType.Error)
                {
                    count++;
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            // Degrade cleanly if event log cannot be read.
        }

        return count;
    }

    private static (int PendingCount, bool RebootRequired) ReadWindowsUpdateIndicators()
    {
        bool rebootRequired = false;
        int pendingCount = 0;

        try
        {
            using RegistryKey hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);

            using (RegistryKey? wuReboot = hklm.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired"))
            {
                if (wuReboot is not null)
                {
                    rebootRequired = true;
                }
            }

            if (!rebootRequired)
            {
                using RegistryKey? cbsReboot = hklm.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending");
                if (cbsReboot is not null)
                {
                    rebootRequired = true;
                }
            }

            using (RegistryKey? uxState = hklm.OpenSubKey(@"SOFTWARE\Microsoft\WindowsUpdate\UX\StateVariables"))
            {
                if (uxState?.GetValue("PendingUpdateCount") is int uxCount && uxCount > 0)
                {
                    pendingCount = Math.Max(pendingCount, uxCount);
                }
            }

            using (RegistryKey? uas = hklm.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\UAS"))
            {
                if (uas?.GetValue("UpdateCount") is int uasCount && uasCount > 0)
                {
                    pendingCount = Math.Max(pendingCount, uasCount);
                }
            }
        }
        catch
        {
            // Registry indicator inaccessible without admin; degrade cleanly.
        }

        return (pendingCount, rebootRequired);
    }

    private static IReadOnlyList<string> ReadStartupIdentifiers(CancellationToken cancellationToken)
    {
        var items = new List<string>();
        foreach ((string label, RegistryHive hive, RegistryView view, string subKeyPath) in RunKeySources)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                using RegistryKey baseKey = RegistryKey.OpenBaseKey(hive, view);
                using RegistryKey? runKey = baseKey.OpenSubKey(subKeyPath);
                if (runKey is null)
                {
                    continue;
                }

                foreach (string valueName in runKey.GetValueNames())
                {
                    if (!string.IsNullOrWhiteSpace(valueName))
                    {
                        items.Add($"{label}|{valueName.Trim()}");
                    }
                }
            }
            catch
            {
                // Skip inaccessible registry keys.
            }
        }

        CollectStartupFolder("UserStartupFolder", Environment.GetFolderPath(Environment.SpecialFolder.Startup), items);
        CollectStartupFolder("CommonStartupFolder", Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup), items);
        return items;
    }

    private static void CollectStartupFolder(string sourceLabel, string folderPath, List<string> items)
    {
        if (string.IsNullOrWhiteSpace(folderPath) || !Directory.Exists(folderPath))
        {
            return;
        }

        try
        {
            foreach (string file in Directory.EnumerateFiles(folderPath))
            {
                string fileName = Path.GetFileName(file);
                if (!string.Equals(fileName, "desktop.ini", StringComparison.OrdinalIgnoreCase) &&
                    !string.IsNullOrWhiteSpace(fileName))
                {
                    items.Add($"{sourceLabel}|{fileName.Trim()}");
                }
            }
        }
        catch
        {
            // Skip inaccessible startup directory.
        }
    }

    private static IReadOnlyList<string> ReadInstalledAppIdentifiers(CancellationToken cancellationToken)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var items = new List<string>();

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
                        if (!string.IsNullOrWhiteSpace(displayName) && seen.Add(displayName))
                        {
                            items.Add(displayName);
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

        return items;
    }

    private static IReadOnlyList<string> ReadServiceIdentifiers(CancellationToken cancellationToken)
    {
        var items = new List<string>();
        try
        {
            ServiceController[] services = ServiceController.GetServices();
            try
            {
                foreach (ServiceController svc in services)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    try
                    {
                        if (!string.IsNullOrWhiteSpace(svc.ServiceName))
                        {
                            items.Add(svc.ServiceName.Trim());
                        }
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
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            // Degrade cleanly if SCM cannot be queried.
        }

        return items;
    }

    /// <summary>
    /// Attempts to count recent failed logon events (Event ID 4625) from the Security Event Log.
    /// Without administrator/SeSecurityPrivilege, Windows denies access: returns null cleanly without throwing.
    /// </summary>
    private static int? TryCountRecentFailedLogins(DateTime cutoffUtc, CancellationToken cancellationToken)
    {
        try
        {
            using var securityLog = new EventLog("Security");
            int total = securityLog.Entries.Count;
            int minIndex = Math.Max(0, total - MaxEventLogScan);
            int count = 0;

            for (int i = total - 1; i >= minIndex; i--)
            {
                cancellationToken.ThrowIfCancellationRequested();
                EventLogEntry entry = securityLog.Entries[i];
                if (entry.TimeGenerated.ToUniversalTime() < cutoffUtc)
                {
                    break;
                }

                if ((entry.InstanceId & 0xFFFF) == FailedLogonEventId)
                {
                    count++;
                }
            }

            return count;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            // Expected without admin privileges (SecurityException / UnauthorizedAccessException).
            return null;
        }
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

