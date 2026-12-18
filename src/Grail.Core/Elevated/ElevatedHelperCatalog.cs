namespace Grail.Core.Elevated;

/// <summary>
/// Curated allowlist + validated user-added non-critical services for maintenance.
/// Operations remain strictly bounded: read a service status, restart a validated non-critical Windows service,
/// or flush the DNS cache. No arbitrary paths, no registry, no files, no shell.
/// </summary>
public static class ElevatedHelperCatalog
{
    public static IReadOnlyList<ElevatedServiceDefinition> Services { get; } =
    [
        new("spooler", "Spooler", "Spooler di stampa"),
        new("windows_search", "WSearch", "Windows Search"),
        new("windows_update", "wuauserv", "Windows Update"),
        new("bits", "BITS", "Background Intelligent Transfer Service"),
        new("dns_client", "Dnscache", "Client DNS"),
        new("windows_audio", "AudioSrv", "Audio di Windows"),
        new("audio_endpoint", "AudioEndpointBuilder", "Generatore endpoint audio Windows"),
        new("windows_time", "W32Time", "Ora di Windows"),
        new("bluetooth_support", "bthserv", "Supporto Bluetooth"),
        new("themes", "Themes", "Temi Windows"),
        new("font_cache", "FontCache", "Cache caratteri Windows"),
        new("error_reporting", "WerSvc", "Segnalazione errori Windows")
    ];

    public static bool IsBuiltInServiceName(string? serviceName) =>
        !string.IsNullOrWhiteSpace(serviceName) &&
        Services.Any(s => string.Equals(s.ServiceName, serviceName.Trim(), StringComparison.OrdinalIgnoreCase));

    public static IReadOnlyList<ElevatedServiceDefinition> GetAllServices(UserMaintenanceServiceStore? userStore = null)
    {
        IReadOnlyList<ElevatedServiceDefinition> custom = (userStore ?? new UserMaintenanceServiceStore()).Load();
        if (custom.Count == 0)
        {
            return Services;
        }

        var combined = new List<ElevatedServiceDefinition>(Services.Count + custom.Count);
        combined.AddRange(Services);
        combined.AddRange(custom);
        return combined;
    }

    public static bool TryGetService(string? id, out ElevatedServiceDefinition? definition, UserMaintenanceServiceStore? userStore = null)
    {
        definition = null;
        if (string.IsNullOrWhiteSpace(id))
        {
            return false;
        }

        string cleanId = id.Trim();
        definition = Services.FirstOrDefault(s => string.Equals(s.Id, cleanId, StringComparison.OrdinalIgnoreCase));
        if (definition is not null)
        {
            return true;
        }

        if (cleanId.StartsWith(UserMaintenanceServiceStore.CustomPrefix, StringComparison.OrdinalIgnoreCase))
        {
            IReadOnlyList<ElevatedServiceDefinition> custom = (userStore ?? new UserMaintenanceServiceStore()).Load();
            definition = custom.FirstOrDefault(s => string.Equals(s.Id, cleanId, StringComparison.OrdinalIgnoreCase));
        }

        return definition is not null;
    }

    public static bool TryParseOperation(string? value, out ElevatedOperation operation)
    {
        operation = default;
        return !string.IsNullOrWhiteSpace(value) &&
               Enum.TryParse(value.Trim(), ignoreCase: true, out operation) &&
               Enum.IsDefined(operation);
    }

    public static bool RequiresService(ElevatedOperation operation) =>
        operation is ElevatedOperation.GetServiceStatus or ElevatedOperation.RestartService;

    public static bool IsMutating(ElevatedOperation operation) =>
        operation is ElevatedOperation.RestartService or ElevatedOperation.FlushDnsCache;
}
