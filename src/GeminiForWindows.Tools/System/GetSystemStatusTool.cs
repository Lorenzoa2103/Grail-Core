using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using GeminiForWindows.Core.Tools;

namespace GeminiForWindows.Tools.System;

/// <summary>
/// Read-only tool returning host OS info, uptime, approximate CPU usage, RAM, and fixed drives.
/// </summary>
public sealed class GetSystemStatusTool : IAgentTool
{
    public ToolDefinition Definition { get; } = new(
        Name: "get_system_status",
        Description: "Legge lo stato attuale del PC Windows in sola lettura: sistema operativo, uptime, carico CPU stimato, memoria RAM e spazio su disco.",
        RiskLevel: ToolRiskLevel.ReadOnly,
        ParametersSchema: ToolArgumentParser.ParseSchema("""{"type":"object","properties":{}}"""));

    public async Task<ToolExecutionResult> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken = default)
    {
        double? cpuPercent = await SampleCpuUsagePercentAsync(cancellationToken).ConfigureAwait(false);
        MemorySnapshot? memory = ReadMemorySnapshot();
        var drives = DriveInfo.GetDrives()
            .Where(d => d.IsReady && d.DriveType == DriveType.Fixed)
            .Select(d =>
            {
                double totalGb = Math.Round(d.TotalSize / 1_073_741_824.0, 2);
                double freeGb = Math.Round(d.AvailableFreeSpace / 1_073_741_824.0, 2);
                double usedPercent = d.TotalSize > 0
                    ? Math.Round((double)(d.TotalSize - d.AvailableFreeSpace) / d.TotalSize * 100.0, 1)
                    : 0.0;
                return new
                {
                    name = d.Name,
                    format = d.DriveFormat,
                    total_gb = totalGb,
                    free_gb = freeGb,
                    used_percent = usedPercent
                };
            })
            .ToArray();

        string json = JsonSerializer.Serialize(new
        {
            os = RuntimeInformation.OSDescription,
            architecture = RuntimeInformation.OSArchitecture.ToString(),
            processor_count = Environment.ProcessorCount,
            uptime_minutes = Math.Round(TimeSpan.FromMilliseconds(Environment.TickCount64).TotalMinutes, 1),
            cpu_percent_approx = cpuPercent,
            memory_mb = memory is null
                ? null
                : new
                {
                    total = memory.TotalMb,
                    available = memory.AvailableMb,
                    used_percent = memory.UsedPercent
                },
            drives
        });

        return new ToolExecutionResult(IsSuccess: true, Output: json);
    }

    private static async Task<double?> SampleCpuUsagePercentAsync(CancellationToken cancellationToken)
    {
        try
        {
            var startTimes = ReadProcessCpuTimes();
            long startTicks = Stopwatch.GetTimestamp();
            await Task.Delay(150, cancellationToken).ConfigureAwait(false);
            var endTimes = ReadProcessCpuTimes();
            double elapsedMs = Stopwatch.GetElapsedTime(startTicks).TotalMilliseconds;

            if (elapsedMs <= 0)
            {
                return null;
            }

            double deltaCpuMs = 0;
            foreach ((int pid, double endMs) in endTimes)
            {
                if (startTimes.TryGetValue(pid, out double startMs) && endMs >= startMs)
                {
                    deltaCpuMs += endMs - startMs;
                }
            }

            double pct = deltaCpuMs / (elapsedMs * Math.Max(1, Environment.ProcessorCount)) * 100.0;
            return Math.Round(Math.Clamp(pct, 0.0, 100.0), 1);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    private static Dictionary<int, double> ReadProcessCpuTimes()
    {
        var times = new Dictionary<int, double>();
        Process[] processes = Process.GetProcesses();
        try
        {
            foreach (Process proc in processes)
            {
                try
                {
                    times[proc.Id] = proc.TotalProcessorTime.TotalMilliseconds;
                }
                catch
                {
                    // Skip protected or exited processes.
                }
            }
        }
        finally
        {
            foreach (Process proc in processes)
            {
                proc.Dispose();
            }
        }

        return times;
    }

    private static MemorySnapshot? ReadMemorySnapshot()
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        var status = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        if (!GlobalMemoryStatusEx(ref status) || status.TotalPhys == 0)
        {
            return null;
        }

        double totalMb = Math.Round(status.TotalPhys / 1_048_576.0, 1);
        double availMb = Math.Round(status.AvailPhys / 1_048_576.0, 1);
        double usedPercent = Math.Round((double)(status.TotalPhys - status.AvailPhys) / status.TotalPhys * 100.0, 1);
        return new MemorySnapshot(totalMb, availMb, usedPercent);
    }

    private sealed record MemorySnapshot(double TotalMb, double AvailableMb, double UsedPercent);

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
