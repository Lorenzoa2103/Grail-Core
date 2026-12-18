using System.Text.Json;

namespace Grail.Core.Elevated;

/// <summary>
/// Persists user-added Windows maintenance services in %LOCALAPPDATA%\Grail\user_maintenance_services.json.
/// Strictly validated (safe service name characters only, never critical OS/security services).
/// </summary>
public sealed class UserMaintenanceServiceStore
{
    public const string CustomPrefix = "custom_";
    public const int MaxUserServices = 50;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower
    };

    public static readonly IReadOnlySet<string> ProtectedSystemServiceNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "lsass", "csrss", "smss", "services", "wininit", "winlogon", "rpcss", "dcomlaunch",
        "plugplay", "samss", "windefend", "mpssvc", "wscsvc", "securityhealthservice",
        "eventlog", "bfe", "dhcp", "nsi", "power", "lsm", "trustedinstaller",
        "cryptsvc", "vss", "wdfilter", "sense", "grail"
    };

    public string ConfigFilePath { get; }

    public UserMaintenanceServiceStore(string? configFilePath = null)
    {
        ConfigFilePath = string.IsNullOrWhiteSpace(configFilePath)
            ? GetDefaultConfigPath()
            : configFilePath;
    }

    public IReadOnlyList<ElevatedServiceDefinition> Load()
    {
        if (!File.Exists(ConfigFilePath))
        {
            return [];
        }

        try
        {
            string json = File.ReadAllText(ConfigFilePath);
            List<PersistedUserService>? items = JsonSerializer.Deserialize<List<PersistedUserService>>(json, JsonOptions);
            if (items is null || items.Count == 0)
            {
                return [];
            }

            var result = new List<ElevatedServiceDefinition>();
            var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (PersistedUserService item in items)
            {
                if (!TryValidateCandidate(item.ServiceName, item.DisplayName, out string cleanName, out string cleanDisplay, out _))
                {
                    continue;
                }

                if (ElevatedHelperCatalog.IsBuiltInServiceName(cleanName) || !seenNames.Add(cleanName))
                {
                    continue;
                }

                result.Add(new ElevatedServiceDefinition(BuildCustomId(cleanName), cleanName, cleanDisplay));
                if (result.Count >= MaxUserServices)
                {
                    break;
                }
            }

            return result;
        }
        catch
        {
            return [];
        }
    }

    public (bool IsSuccess, ElevatedServiceDefinition? Service, string Message) AddService(string? serviceName, string? displayName = null)
    {
        if (!TryValidateCandidate(serviceName, displayName, out string cleanName, out string cleanDisplay, out string error))
        {
            return (false, null, error);
        }

        if (ElevatedHelperCatalog.IsBuiltInServiceName(cleanName))
        {
            return (false, null, $"Il servizio '{cleanName}' è già presente tra i servizi predefiniti.");
        }

        List<ElevatedServiceDefinition> existing = Load().ToList();
        if (existing.Any(s => string.Equals(s.ServiceName, cleanName, StringComparison.OrdinalIgnoreCase)))
        {
            return (false, null, $"Il servizio '{cleanName}' è già presente nei tuoi servizi personalizzati.");
        }

        if (existing.Count >= MaxUserServices)
        {
            return (false, null, $"Hai raggiunto il limite massimo di {MaxUserServices} servizi personalizzati.");
        }

        var created = new ElevatedServiceDefinition(BuildCustomId(cleanName), cleanName, cleanDisplay);
        existing.Add(created);
        Save(existing);
        return (true, created, $"Servizio '{cleanDisplay}' ({cleanName}) aggiunto all'elenco di manutenzione.");
    }

    public bool RemoveService(string? idOrServiceName)
    {
        if (string.IsNullOrWhiteSpace(idOrServiceName))
        {
            return false;
        }

        string needle = idOrServiceName.Trim();
        List<ElevatedServiceDefinition> existing = Load().ToList();
        int removed = existing.RemoveAll(s =>
            string.Equals(s.Id, needle, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(s.ServiceName, needle, StringComparison.OrdinalIgnoreCase));
        if (removed == 0)
        {
            return false;
        }

        Save(existing);
        return true;
    }

    public static bool TryValidateCandidate(
        string? rawServiceName,
        string? rawDisplayName,
        out string cleanServiceName,
        out string cleanDisplayName,
        out string error)
    {
        cleanServiceName = string.Empty;
        cleanDisplayName = string.Empty;
        error = string.Empty;

        string name = (rawServiceName ?? string.Empty).Trim();
        if (name.Length is < 1 or > 80)
        {
            error = "Inserisci un nome servizio Windows valido (1–80 caratteri).";
            return false;
        }

        foreach (char c in name)
        {
            if (!(char.IsAsciiLetterOrDigit(c) || c is '_' or '.' or '-'))
            {
                error = "Il nome del servizio può contenere solo lettere, numeri, '_', '.' e '-'.";
                return false;
            }
        }

        if (ProtectedSystemServiceNames.Contains(name))
        {
            error = $"Il servizio '{name}' è protetto dal sistema e non può essere aggiunto.";
            return false;
        }

        string display = string.IsNullOrWhiteSpace(rawDisplayName) ? name : rawDisplayName.Trim();
        display = new string(display.Where(ch => !char.IsControl(ch)).ToArray());
        if (display.Length > 100)
        {
            display = display[..100].Trim();
        }

        if (string.IsNullOrWhiteSpace(display))
        {
            display = name;
        }

        cleanServiceName = name;
        cleanDisplayName = display;
        return true;
    }

    public static string BuildCustomId(string serviceName) =>
        CustomPrefix + serviceName.Trim().ToLowerInvariant();

    private void Save(IReadOnlyList<ElevatedServiceDefinition> services)
    {
        string? dir = Path.GetDirectoryName(ConfigFilePath);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        List<PersistedUserService> payload = services
            .Select(s => new PersistedUserService(s.ServiceName, s.DisplayName))
            .ToList();

        string tempPath = ConfigFilePath + ".tmp";
        string json = JsonSerializer.Serialize(payload, JsonOptions);
        File.WriteAllText(tempPath, json);
        File.Move(tempPath, ConfigFilePath, overwrite: true);
    }

    private static string GetDefaultConfigPath() =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Grail",
            "user_maintenance_services.json");

    private sealed record PersistedUserService(string ServiceName, string DisplayName);
}
