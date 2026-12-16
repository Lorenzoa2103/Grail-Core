using System.Text.RegularExpressions;
using Grail.Core.Security;

namespace Grail.Core.Background;

public enum BackgroundServiceKind
{
    Backend,
    Frontend
}

public enum BackgroundServiceState
{
    Disabled,
    Stopped,
    Starting,
    Running,
    Restarting,
    Crashed,
    StoppedByKillSwitch
}

/// <summary>
/// Non-sensitive opt-in configuration for always-on local background services (Backend + Frontend).
/// Persisted outside the repository in %LOCALAPPDATA%\Grail\background_services_config.json.
/// </summary>
public sealed record BackgroundServicesSettings
{
    public const int DefaultBackendPort = 5080;
    public const int DefaultFrontendPort = 4200;
    public const int MinPort = 1024;
    public const int MaxPort = 65535;

    /// <summary>
    /// Master opt-in flag. Always false by default so nothing runs in background without explicit user consent.
    /// </summary>
    public bool Enabled { get; init; }

    public bool BackendEnabled { get; init; } = true;
    public bool FrontendEnabled { get; init; } = true;
    public int BackendPort { get; init; } = DefaultBackendPort;
    public int FrontendPort { get; init; } = DefaultFrontendPort;

    /// <summary>
    /// When Windows auto-startup is enabled, launches Grail minimized to tray (--background).
    /// </summary>
    public bool StartAppMinimized { get; init; } = true;

    public string? BackendWorkingDirectory { get; init; }
    public string? FrontendWorkingDirectory { get; init; }

    public static BackgroundServicesSettings Default => new();

    public static bool IsValidPort(int port) => port is >= MinPort and <= MaxPort;

    public string GetBackendLocalUrl() => $"http://127.0.0.1:{BackendPort}";
    public string GetFrontendLocalUrl() => $"http://127.0.0.1:{FrontendPort}";

    public bool TryValidate(out string? error)
    {
        if (!IsValidPort(BackendPort))
        {
            error = $"La porta Backend deve essere compresa tra {MinPort} e {MaxPort}.";
            return false;
        }

        if (!IsValidPort(FrontendPort))
        {
            error = $"La porta Frontend deve essere compresa tra {MinPort} e {MaxPort}.";
            return false;
        }

        if (BackendPort == FrontendPort)
        {
            error = "Le porte locali di Backend e Frontend devono essere diverse.";
            return false;
        }

        error = null;
        return true;
    }
}

public sealed record BackgroundServiceStatus(
    BackgroundServiceKind Service,
    BackgroundServiceState State,
    int Port,
    string LocalUrl,
    int? ProcessId,
    int RestartCount,
    int? LastExitCode,
    DateTimeOffset? LastTransitionUtc,
    string Summary);

public sealed record BackgroundSupervisorSnapshot(
    bool OptInEnabled,
    bool KillSwitchEngaged,
    BackgroundServiceStatus Backend,
    BackgroundServiceStatus Frontend);

public sealed record BackgroundServiceAuditEntry(
    long Id,
    DateTimeOffset TimestampUtc,
    string ServiceName,
    string EventType,
    int Port,
    int? ProcessId,
    int? ExitCode,
    int RestartCount,
    string Summary);

/// <summary>
/// Typed, shell-free process launch specification for a local background service.
/// </summary>
public sealed record ManagedProcessLaunchSpec(
    string FileName,
    IReadOnlyList<string> Arguments,
    string WorkingDirectory,
    IReadOnlyDictionary<string, string>? EnvironmentOverrides = null)
{
    private static readonly string[] ForbiddenSecretEnvVars =
    [
        "GRAIL_GEMINI_API_KEY",
        "GRAIL_AGENTLINK_API_KEY",
        "GRAIL_BACKEND_CLIENT_API_KEY",
        "GRAIL_BACKEND_AGENTLINK_API_KEY",
        "GRAIL_BACKEND_API_KEYS",
        "GEMINI_API_KEY",
        "BACKEND_CLIENT_API_KEY",
        "BACKEND_AGENTLINK_API_KEY"
    ];

    private static readonly Regex ForbiddenArgSecretPattern = new(
        @"(?i)(--api[-_]?key|--token|--secret|--password|--passphrase|(?:api[_-]?key|token|secret|password|passphrase)\s*=|AIza[0-9A-Za-z\-_]{15,}|github_pat_[A-Za-z0-9_]+|gh[pousr]_[A-Za-z0-9_]+|Bearer\s+[A-Za-z0-9\-._~+/]+=*|BEGIN\s+(?:RSA\s+|EC\s+|OPENSSH\s+)?PRIVATE\s+KEY)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>
    /// Ensures no API keys, tokens, passphrases, or secret env overrides ever appear in launch commands.
    /// </summary>
    public void ValidateNoSecretsInLaunchSpec()
    {
        if (string.IsNullOrWhiteSpace(FileName))
        {
            throw new InvalidOperationException("Percorso eseguibile del servizio non valido.");
        }

        if (ContainsSecretPattern(FileName))
        {
            throw new InvalidOperationException("Rilevato possibile segreto nel percorso eseguibile di avvio.");
        }

        if (Arguments is not null)
        {
            foreach (string arg in Arguments)
            {
                if (!string.IsNullOrEmpty(arg) && ContainsSecretPattern(arg))
                {
                    throw new InvalidOperationException("Vietato passare chiavi o segreti in chiaro negli argomenti di avvio.");
                }
            }
        }

        if (EnvironmentOverrides is not null)
        {
            foreach (KeyValuePair<string, string> pair in EnvironmentOverrides)
            {
                if (ForbiddenSecretEnvVars.Contains(pair.Key, StringComparer.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException($"Vietato iniettare segreti nelle variabili di override di avvio ({pair.Key}).");
                }

                if (!string.IsNullOrEmpty(pair.Value) && ContainsSecretPattern(pair.Value))
                {
                    throw new InvalidOperationException($"Rilevato possibile segreto nel valore di configurazione di avvio ({pair.Key}).");
                }
            }
        }
    }

    public static bool ContainsSecretPattern(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        if (ForbiddenArgSecretPattern.IsMatch(text))
        {
            return true;
        }

        string redacted = SecretRedactor.Redact(text, secret: null);
        return !string.Equals(redacted, text, StringComparison.Ordinal);
    }
}

public sealed record BackgroundSupervisorOptions
{
    public TimeSpan HealthPollInterval { get; init; } = TimeSpan.FromSeconds(5);
    public TimeSpan StartupProbeInterval { get; init; } = TimeSpan.FromMilliseconds(400);
    public TimeSpan StartupProbeTimeout { get; init; } = TimeSpan.FromSeconds(30);
    public TimeSpan InitialRestartDelay { get; init; } = TimeSpan.FromSeconds(1);
    public TimeSpan MaxRestartDelay { get; init; } = TimeSpan.FromSeconds(30);
    public int MaxConsecutiveCrashes { get; init; } = 5;
    public TimeSpan CrashWindow { get; init; } = TimeSpan.FromMinutes(2);
    public TimeSpan StableRunResetDuration { get; init; } = TimeSpan.FromSeconds(30);

    public static BackgroundSupervisorOptions Default => new();
}
