using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security;
using System.ServiceProcess;
using Grail.Core.Maintenance;
using Microsoft.Win32;

namespace Grail.Tools.Maintenance;

/// <summary>
/// Read-only Windows maintenance probe covering 7 health areas without administrator privileges,
/// without shell execution, and without extra NuGet packages.
/// Honestly reports admin-required or unavailable sensors (never returns fake zeros).
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsMaintenanceProbe : IMaintenanceProbe
{
    public string GetUserTempDirectory() => Path.GetTempPath();

    public Task<IReadOnlyList<HealthAreaReport>> CollectSevenAreasAsync(CancellationToken cancellationToken = default) =>
        Task.Run(() => Collect(cancellationToken), cancellationToken);

    private static IReadOnlyList<HealthAreaReport> Collect(CancellationToken ct)
    {
        return
        [
            CollectResources(),
            CollectDisks(ct),
            CollectSecurity(),
            CollectProcesses(ct),
            CollectStartup(),
            CollectPower(),
            CollectTemperature()
        ];
    }

    private static HealthAreaReport CollectResources()
    {
        int cores = Environment.ProcessorCount;
        TimeSpan uptime = TimeSpan.FromMilliseconds(Environment.TickCount64);
        var mem = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        bool hasMem = GlobalMemoryStatusEx(ref mem) && mem.TotalPhys > 0;

        if (!hasMem)
        {
            return new HealthAreaReport(
                "resources", "Risorse (CPU e RAM)", "unavailable",
                $"CPU: {cores} core logici. RAM non leggibile.",
                false, "Impossibile leggere lo stato RAM.",
                new Dictionary<string, object?> { ["cpu_cores"] = cores, ["ram_used_percent"] = null, ["uptime_hours"] = Math.Round(uptime.TotalHours, 1) });
        }

        double totalGb = Math.Round(mem.TotalPhys / 1_073_741_824.0, 2);
        double usedGb = Math.Round((mem.TotalPhys - mem.AvailPhys) / 1_073_741_824.0, 2);
        double usedPct = Math.Round((double)(mem.TotalPhys - mem.AvailPhys) / mem.TotalPhys * 100.0, 1);
        string status = usedPct >= 92 ? "critical" : usedPct >= 82 ? "warning" : "ok";

        return new HealthAreaReport(
            "resources", "Risorse (CPU e RAM)", status,
            $"RAM {usedGb}/{totalGb} GB ({usedPct}%), CPU {cores} core, acceso da {Math.Round(uptime.TotalHours, 1)} ore.",
            false, null,
            new Dictionary<string, object?>
            {
                ["cpu_cores"] = cores,
                ["ram_total_gb"] = totalGb,
                ["ram_used_gb"] = usedGb,
                ["ram_used_percent"] = usedPct,
                ["uptime_hours"] = Math.Round(uptime.TotalHours, 1)
            });
    }

    private static HealthAreaReport CollectDisks(CancellationToken ct)
    {
        var drives = new List<object>();
        string worst = "ok";
        int skipped = 0;

        foreach (DriveInfo d in DriveInfo.GetDrives())
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                if (!d.IsReady || d.DriveType != DriveType.Fixed || d.TotalSize <= 0) continue;
                double totalGb = Math.Round(d.TotalSize / 1_073_741_824.0, 1);
                double freeGb = Math.Round(d.AvailableFreeSpace / 1_073_741_824.0, 1);
                double freePct = Math.Round(d.AvailableFreeSpace * 100.0 / d.TotalSize, 1);

                if (freePct < 8) worst = "critical";
                else if (freePct < 15 && worst == "ok") worst = "warning";

                drives.Add(new { name = d.Name, total_gb = totalGb, free_gb = freeGb, free_percent = freePct });
            }
            catch
            {
                skipped++;
            }
        }

        string summary = drives.Count == 0
            ? "Nessun disco fisso leggibile."
            : $"{drives.Count} dischi fissi controllati.";

        return new HealthAreaReport(
            "disk", "Dischi", drives.Count == 0 ? "unavailable" : worst,
            summary, false, skipped > 0 ? $"{skipped} unità non leggibili." : null,
            new Dictionary<string, object?> { ["drives"] = drives, ["skipped"] = skipped });
    }

    private static HealthAreaReport CollectSecurity()
    {
        bool adminBlocked = false;
        string? defenderService = TryGetServiceStatus("WinDefend", ref adminBlocked);
        string? firewallService = TryGetServiceStatus("mpssvc", ref adminBlocked);
        bool? uacEnabled = TryReadDword(RegistryHive.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System", "EnableLUA", ref adminBlocked) is { } lua ? lua != 0 : null;
        bool? realTimeDisabled = TryReadDword(RegistryHive.LocalMachine, @"SOFTWARE\Microsoft\Windows Defender\Real-Time Protection", "DisableRealtimeMonitoring", ref adminBlocked) is { } rtp ? rtp != 0 : null;

        bool? realTimeOn = realTimeDisabled.HasValue ? !realTimeDisabled.Value : null;
        string status = "ok";
        if (string.Equals(defenderService, "Stopped", StringComparison.OrdinalIgnoreCase) || realTimeOn == false)
        {
            status = "warning";
        }
        else if (defenderService is null && firewallService is null && adminBlocked)
        {
            status = "admin_required";
        }

        string summary = $"Defender: {defenderService ?? "non leggibile"}, Firewall: {firewallService ?? "non leggibile"}, UAC: {(uacEnabled is null ? "non leggibile" : uacEnabled.Value ? "attivo" : "disattivo")}.";
        string? note = adminBlocked ? "Alcune chiavi di sicurezza richiedono privilegi di amministratore." : null;

        return new HealthAreaReport(
            "security", "Sicurezza e antivirus", status, summary, adminBlocked, note,
            new Dictionary<string, object?>
            {
                ["defender_service"] = defenderService,
                ["firewall_service"] = firewallService,
                ["realtime_protection"] = realTimeOn,
                ["uac_enabled"] = uacEnabled
            });
    }

    private static HealthAreaReport CollectProcesses(CancellationToken ct)
    {
        Process[] all = Process.GetProcesses();
        var samples = new List<(string Name, double RamMb)>();
        int skipped = 0;

        foreach (Process p in all)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                samples.Add((p.ProcessName, Math.Round(p.WorkingSet64 / (1024.0 * 1024.0), 1)));
            }
            catch
            {
                skipped++;
            }
            finally
            {
                p.Dispose();
            }
        }

        var top5 = samples.OrderByDescending(s => s.RamMb).Take(5).Select(s => new { name = s.Name, ram_mb = s.RamMb }).ToList();
        return new HealthAreaReport(
            "processes", "Processi", "ok",
            $"{samples.Count} processi attivi letti.",
            skipped > 0, skipped > 0 ? $"{skipped} processi protetti non accessibili senza admin." : null,
            new Dictionary<string, object?> { ["count"] = samples.Count, ["skipped"] = skipped, ["top_by_ram"] = top5 });
    }

    private static HealthAreaReport CollectStartup()
    {
        bool adminBlocked = false;
        int hkcu = CountRegistryValues(RegistryHive.CurrentUser, RegistryView.Default, @"Software\Microsoft\Windows\CurrentVersion\Run", ref adminBlocked);
        int hklm = CountRegistryValues(RegistryHive.LocalMachine, RegistryView.Registry64, @"Software\Microsoft\Windows\CurrentVersion\Run", ref adminBlocked);
        int total = hkcu + hklm;
        string status = total >= 20 ? "warning" : "ok";

        return new HealthAreaReport(
            "startup", "Avvio automatico", status,
            $"{total} programmi in avvio automatico ({hkcu} utente, {hklm} sistema).",
            adminBlocked, adminBlocked ? "Alcune voci di sistema richiedono privilegi di amministratore." : null,
            new Dictionary<string, object?> { ["user_count"] = hkcu, ["machine_count"] = hklm, ["total"] = total });
    }

    private static HealthAreaReport CollectPower()
    {
        if (!GetSystemPowerStatus(out SystemPowerStatus sps))
        {
            return new HealthAreaReport(
                "power", "Energia e batteria", "unavailable",
                "Stato alimentazione non leggibile.", false, null,
                new Dictionary<string, object?> { ["on_ac_power"] = null, ["battery_percent"] = null });
        }

        bool hasBattery = (sps.BatteryFlag & 128) == 0 && sps.BatteryLifePercent <= 100;
        bool? onAc = sps.ACLineStatus switch { 1 => true, 0 => false, _ => null };
        int? pct = hasBattery ? sps.BatteryLifePercent : null;
        bool saver = (sps.SystemStatusFlag & 1) != 0;

        string status = pct is <= 15 && onAc == false ? "warning" : "ok";
        string summary = hasBattery
            ? $"Batteria {pct}% ({(onAc == true ? "in carica/rete" : "a batteria")}{(saver ? ", risparmio attivo" : "")})."
            : onAc == true ? "Alimentazione da rete (nessuna batteria rilevata)." : "Stato alimentazione parziale.";

        return new HealthAreaReport(
            "power", "Energia e batteria", status, summary, false, null,
            new Dictionary<string, object?> { ["has_battery"] = hasBattery, ["on_ac_power"] = onAc, ["battery_percent"] = pct, ["power_saver"] = saver });
    }

    private static HealthAreaReport CollectTemperature()
    {
        // Honest fallback: standard Windows user-mode without WMI/ACPI admin rights or OEM kernel drivers
        // cannot reliably read CPU/GPU temperatures. Never emit a fake 0 °C reading.
        return new HealthAreaReport(
            "temperature", "Temperatura", "admin_required",
            "Sensore temperatura non leggibile senza permessi di amministratore o driver dedicato.",
            RequiresAdmin: true,
            AccessNote: "Lettura temperatura omessa per evitare valori finti: su Windows i sensori termici richiedono privilegi elevati o accesso hardware dedicato.",
            Metrics: new Dictionary<string, object?> { ["available"] = false, ["celsius"] = null });
    }

    private static string? TryGetServiceStatus(string serviceName, ref bool adminBlocked)
    {
        try
        {
            using var sc = new ServiceController(serviceName);
            return sc.Status.ToString();
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException)
        {
            adminBlocked = true;
            return null;
        }
        catch
        {
            return null;
        }
    }

    private static int? TryReadDword(RegistryHive hive, string subKey, string valueName, ref bool adminBlocked)
    {
        try
        {
            using RegistryKey baseKey = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
            using RegistryKey? key = baseKey.OpenSubKey(subKey, writable: false);
            return key?.GetValue(valueName) is int v ? v : null;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException)
        {
            adminBlocked = true;
            return null;
        }
        catch
        {
            return null;
        }
    }

    private static int CountRegistryValues(RegistryHive hive, RegistryView view, string subKey, ref bool adminBlocked)
    {
        try
        {
            using RegistryKey baseKey = RegistryKey.OpenBaseKey(hive, view);
            using RegistryKey? key = baseKey.OpenSubKey(subKey, writable: false);
            return key?.ValueCount ?? 0;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException)
        {
            adminBlocked = true;
            return 0;
        }
        catch
        {
            return 0;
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
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx lpBuffer);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemPowerStatus(out SystemPowerStatus lpSystemPowerStatus);
}

