namespace GeminiForWindows.Core.Elevated;

/// <summary>
/// Closed allowlist for the elevated helper. Operations were chosen to be useful, bounded and
/// recoverable: read a service status, restart a small set of non-critical Windows services
/// (print spooler, search index, Windows Update, BITS, DNS client), flush the DNS cache.
/// No service start/stop of arbitrary services, no registry, no files, no shell.
/// </summary>
public static class ElevatedHelperCatalog
{
    public static IReadOnlyList<ElevatedServiceDefinition> Services { get; } =
    [
        new("spooler", "Spooler", "Spooler di stampa"),
        new("windows_search", "WSearch", "Windows Search"),
        new("windows_update", "wuauserv", "Windows Update"),
        new("bits", "BITS", "Background Intelligent Transfer Service"),
        new("dns_client", "Dnscache", "Client DNS")
    ];

    public static bool TryGetService(string? id, out ElevatedServiceDefinition? definition)
    {
        definition = string.IsNullOrWhiteSpace(id)
            ? null
            : Services.FirstOrDefault(s => string.Equals(s.Id, id.Trim(), StringComparison.OrdinalIgnoreCase));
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
