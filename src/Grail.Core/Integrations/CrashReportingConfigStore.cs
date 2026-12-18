using System.Text.Json;
using System.Text.Json.Serialization;

namespace Grail.Core.Integrations;

/// <summary>
/// Non-sensitive, opt-in configuration for anonymous crash reporting via Sentry
/// (getsentry/sentry-dotnet, MIT). Always disabled by default; never sends PII.
/// </summary>
public sealed record CrashReportingSettings(
    [property: JsonPropertyName("enabled")] bool Enabled = false,
    [property: JsonPropertyName("dsn")] string? Dsn = null)
{
    public const string DsnEnvVar = "GRAIL_SENTRY_DSN";
    public static readonly CrashReportingSettings Default = new();

    public CrashReportingSettings Normalize()
    {
        string? cleanDsn = string.IsNullOrWhiteSpace(Dsn) ? null : Dsn.Trim();
        return new CrashReportingSettings(Enabled, cleanDsn);
    }
}

public sealed class CrashReportingConfigStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly Lock _gate = new();
    private readonly string _filePath;
    private readonly Func<string, string?> _envReader;

    public string FilePath => _filePath;

    public CrashReportingConfigStore(string? filePath = null, Func<string, string?>? envReader = null)
    {
        _filePath = string.IsNullOrWhiteSpace(filePath)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Grail", "crash-reporting.json")
            : filePath;
        _envReader = envReader ?? Environment.GetEnvironmentVariable;
    }

    public CrashReportingSettings Load()
    {
        lock (_gate)
        {
            if (!File.Exists(_filePath))
            {
                return CrashReportingSettings.Default;
            }

            try
            {
                string json = File.ReadAllText(_filePath);
                return (JsonSerializer.Deserialize<CrashReportingSettings>(json, JsonOptions) ?? CrashReportingSettings.Default).Normalize();
            }
            catch
            {
                return CrashReportingSettings.Default;
            }
        }
    }

    public CrashReportingSettings Save(CrashReportingSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        CrashReportingSettings normalized = settings.Normalize();
        lock (_gate)
        {
            string? dir = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrWhiteSpace(dir))
            {
                Directory.CreateDirectory(dir);
            }

            string tmp = _filePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(normalized, JsonOptions));
            File.Move(tmp, _filePath, overwrite: true);
            return normalized;
        }
    }

    public string? ResolveEffectiveDsn()
    {
        CrashReportingSettings settings = Load();
        if (!string.IsNullOrWhiteSpace(settings.Dsn) && TryValidateDsn(settings.Dsn, out _))
        {
            return settings.Dsn;
        }

        string? envDsn = _envReader(CrashReportingSettings.DsnEnvVar)?.Trim();
        return !string.IsNullOrWhiteSpace(envDsn) && TryValidateDsn(envDsn, out _) ? envDsn : null;
    }

    public static bool TryValidateDsn(string? rawDsn, out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(rawDsn))
        {
            return true; // Optional: Sentry stays inert without a DSN.
        }

        if (!Uri.TryCreate(rawDsn.Trim(), UriKind.Absolute, out Uri? uri) ||
            !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            error = "Il DSN Sentry deve essere un indirizzo HTTPS valido.";
            return false;
        }

        if (string.IsNullOrWhiteSpace(uri.Host) || string.IsNullOrWhiteSpace(uri.AbsolutePath.Trim('/')))
        {
            error = "Il DSN Sentry non è completo (manca host o ID progetto).";
            return false;
        }

        return true;
    }
}
