using System.Runtime.Versioning;
using System.ServiceProcess;
using Grail.Core.Elevated;

namespace Grail.Tools.Maintenance;

public sealed record DiscoveredServiceCandidate(
    string ServiceName,
    string DisplayName,
    string StatusLabel)
{
    public string ComboLabel => $"{DisplayName} ({ServiceName}) — {StatusLabel}";
}

/// <summary>
/// Read-only discovery of installed non-critical Windows services that the user can add
/// to the local maintenance list. Protected OS/security services are always excluded.
/// </summary>
[SupportedOSPlatform("windows")]
public static class WindowsServiceDiscovery
{
    public static IReadOnlyList<DiscoveredServiceCandidate> ListAvailableMaintenanceCandidates(
        UserMaintenanceServiceStore? userStore = null)
    {
        var existingNames = new HashSet<string>(
            ElevatedHelperCatalog.GetAllServices(userStore).Select(s => s.ServiceName),
            StringComparer.OrdinalIgnoreCase);

        var candidates = new List<DiscoveredServiceCandidate>();
        try
        {
            foreach (ServiceController sc in ServiceController.GetServices())
            {
                using (sc)
                {
                    try
                    {
                        string name = sc.ServiceName?.Trim() ?? string.Empty;
                        if (string.IsNullOrEmpty(name) ||
                            existingNames.Contains(name) ||
                            !UserMaintenanceServiceStore.TryValidateCandidate(name, sc.DisplayName, out string cleanName, out string cleanDisplay, out _))
                        {
                            continue;
                        }

                        string statusLabel = sc.Status switch
                        {
                            ServiceControllerStatus.Running => "Attivo",
                            ServiceControllerStatus.Stopped => "Fermo",
                            ServiceControllerStatus.Paused => "In pausa",
                            _ => sc.Status.ToString()
                        };
                        candidates.Add(new DiscoveredServiceCandidate(cleanName, cleanDisplay, statusLabel));
                    }
                    catch
                    {
                        // Skip inaccessible services cleanly.
                    }
                }
            }
        }
        catch
        {
            return [];
        }

        return candidates
            .OrderBy(c => c.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}
