using System.Diagnostics;

namespace Grail.Core.Diagnostics;

/// <summary>
/// Contratto sola lettura per rilevare il consumo RAM di Grail e dei processi correlati.
/// </summary>
public interface IRamSampler
{
    RamMeasurementSnapshot Capture(string label);
}

/// <summary>
/// Legge il consumo RAM reale tramite <see cref="Process"/> senza shell e senza privilegi elevati.
/// </summary>
public sealed class RuntimeProcessRamSampler : IRamSampler
{
    private static readonly string[] WatchedProcessNames =
    [
        "Grail.McpServer",
        "ollama",
        "ollama app",
        "rustdesk",
        "tailscale",
        "tailscaled",
        "node",
        "python",
        "pythonw"
    ];

    public RamMeasurementSnapshot Capture(string label)
    {
        string normalizedLabel = string.IsNullOrWhiteSpace(label) ? "Misura" : label.Trim();
        using Process current = Process.GetCurrentProcess();
        current.Refresh();

        long grailWorkingSet = SafeRead(() => current.WorkingSet64);
        long grailPrivate = SafeRead(() => current.PrivateMemorySize64);

        var groups = new List<RamProcessGroupSnapshot>();
        foreach (string name in WatchedProcessNames)
        {
            Process[] matches;
            try
            {
                matches = Process.GetProcessesByName(name);
            }
            catch
            {
                continue;
            }

            if (matches.Length == 0)
            {
                continue;
            }

            long totalWs = 0;
            int counted = 0;
            foreach (Process proc in matches)
            {
                using (proc)
                {
                    if (proc.Id == current.Id)
                    {
                        continue;
                    }

                    long ws = SafeRead(() => proc.WorkingSet64);
                    totalWs += ws;
                    counted++;
                }
            }

            if (counted > 0)
            {
                groups.Add(new RamProcessGroupSnapshot(name, counted, totalWs));
            }
        }

        return new RamMeasurementSnapshot(
            Label: normalizedLabel,
            CapturedUtc: DateTimeOffset.UtcNow,
            GrailWorkingSetBytes: grailWorkingSet,
            GrailPrivateBytes: grailPrivate,
            RelatedProcesses: groups);
    }

    private static long SafeRead(Func<long> reader)
    {
        try
        {
            return Math.Max(0, reader());
        }
        catch
        {
            return 0;
        }
    }
}
