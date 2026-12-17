using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Grail.Core.Observer;

public sealed record ObserverEvaluationResult(
    IReadOnlyList<ObserverFinding> AllFindings,
    IReadOnlyList<ObserverFinding> AlertsToNotify,
    int SuppressedCount,
    ObserverState NextState,
    bool IsBaselineInitializedNow,
    string RedactedNotificationTitle,
    string RedactedNotificationSummary,
    ObserverSeverity? HighestNotifiedSeverity);

/// <summary>
/// Pure, deterministic evaluator for PC health and security signals with anti-spam deduplication.
/// Produces strictly metadata/aggregated descriptions (never personal file names, usernames, or secrets).
/// </summary>
public static class ObserverEvaluator
{
    public static ObserverEvaluationResult Evaluate(
        ObserverProbeSnapshot snapshot,
        ObserverSettings rawSettings,
        ObserverState? rawPreviousState,
        DateTimeOffset nowUtc)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ObserverSettings settings = (rawSettings ?? ObserverSettings.Default).Normalize();
        ObserverState previous = rawPreviousState ?? ObserverState.Empty;

        var findings = new List<ObserverFinding>();

        // 1) Disk space (fixed drives)
        foreach (DiskMetric disk in snapshot.Disks ?? [])
        {
            string driveLabel = NormalizeDriveLabel(disk.DriveName);
            double freePct = Math.Clamp(disk.FreePercent, 0.0, 100.0);
            double freeGb = Math.Max(0.0, disk.FreeGb);

            bool lowByPct = freePct <= settings.DiskFreePercentThreshold;
            bool lowByGb = freeGb <= settings.DiskFreeGbThreshold;
            if (!lowByPct && !lowByGb)
            {
                continue;
            }

            bool isCritical = freePct <= Math.Max(2.0, settings.DiskFreePercentThreshold / 2.0) || freeGb <= 5.0;
            ObserverSeverity severity = isCritical ? ObserverSeverity.Error : ObserverSeverity.Warning;
            double score = Math.Round(100.0 - freePct, 1);
            string msg = string.Format(
                CultureInfo.InvariantCulture,
                "Spazio disco basso su {0}: {1:0.#}% libero ({2:0.#} GB).",
                driveLabel,
                freePct,
                freeGb);

            findings.Add(new ObserverFinding(
                IssueKey: $"disk_low:{driveLabel.TrimEnd(':')}",
                Severity: severity,
                WorseningScore: score,
                WorseningDelta: 3.0,
                RedactedMessage: msg));
        }

        // 2) RAM usage
        if (snapshot.RamUsedPercent.HasValue)
        {
            double ramUsed = Math.Clamp(snapshot.RamUsedPercent.Value, 0.0, 100.0);
            if (ramUsed >= settings.RamUsedPercentThreshold)
            {
                bool isCritical = ramUsed >= Math.Min(98.0, settings.RamUsedPercentThreshold + 5.0);
                string msg = string.Format(
                    CultureInfo.InvariantCulture,
                    "Memoria RAM elevata: {0:0.#}% in uso.",
                    ramUsed);

                findings.Add(new ObserverFinding(
                    IssueKey: "ram_high",
                    Severity: isCritical ? ObserverSeverity.Error : ObserverSeverity.Warning,
                    WorseningScore: Math.Round(ramUsed, 1),
                    WorseningDelta: 3.0,
                    RedactedMessage: msg));
            }
        }

        // 3) Recent Event Log errors (Application + System)
        if (snapshot.RecentEventLogErrors >= settings.EventLogErrorsThreshold)
        {
            bool isCritical = snapshot.RecentEventLogErrors >= settings.EventLogErrorsThreshold * 3;
            string msg = $"Errori recenti nel Registro Eventi: {snapshot.RecentEventLogErrors}.";
            findings.Add(new ObserverFinding(
                IssueKey: "event_log_errors",
                Severity: isCritical ? ObserverSeverity.Error : ObserverSeverity.Warning,
                WorseningScore: snapshot.RecentEventLogErrors,
                WorseningDelta: 5.0,
                RedactedMessage: msg));
        }

        // 4) Pending Windows updates / reboot required
        if (snapshot.WindowsUpdateRebootRequired || snapshot.PendingWindowsUpdates > 0)
        {
            int count = Math.Max(0, snapshot.PendingWindowsUpdates);
            string msg = snapshot.WindowsUpdateRebootRequired
                ? (count > 0
                    ? $"Aggiornamenti Windows in attesa ({count}) e riavvio richiesto."
                    : "Aggiornamento Windows in attesa di riavvio.")
                : $"Aggiornamenti Windows in attesa: {count}.";

            double score = count + (snapshot.WindowsUpdateRebootRequired ? 1.0 : 0.0);
            findings.Add(new ObserverFinding(
                IssueKey: "windows_update_pending",
                Severity: ObserverSeverity.Warning,
                WorseningScore: score,
                WorseningDelta: 2.0,
                RedactedMessage: msg));
        }

        // 5) Baseline comparisons (hashed identifiers only — never persist raw names/paths)
        HashSet<string> currentStartup = HashIdentifiers(snapshot.StartupItemIdentifiers);
        HashSet<string> currentApps = HashIdentifiers(snapshot.InstalledAppIdentifiers);
        HashSet<string> currentServices = HashIdentifiers(snapshot.ServiceIdentifiers);

        bool isBaselineInitializedNow = !previous.BaselineInitialized;
        if (previous.BaselineInitialized)
        {
            var prevStartup = new HashSet<string>(previous.StartupHashes ?? [], StringComparer.Ordinal);
            var prevApps = new HashSet<string>(previous.InstalledAppHashes ?? [], StringComparer.Ordinal);
            var prevServices = new HashSet<string>(previous.ServiceHashes ?? [], StringComparer.Ordinal);

            int newStartupCount = CountNew(currentStartup, prevStartup);
            if (newStartupCount > 0)
            {
                findings.Add(new ObserverFinding(
                    IssueKey: "new_startup_items",
                    Severity: ObserverSeverity.Warning,
                    WorseningScore: newStartupCount,
                    WorseningDelta: 1.0,
                    RedactedMessage: newStartupCount == 1
                        ? "Rilevato 1 nuovo programma all'avvio di Windows."
                        : $"Rilevati {newStartupCount} nuovi programmi all'avvio di Windows."));
            }

            int newAppsCount = CountNew(currentApps, prevApps);
            if (newAppsCount > 0)
            {
                findings.Add(new ObserverFinding(
                    IssueKey: "new_installed_apps",
                    Severity: ObserverSeverity.Warning,
                    WorseningScore: newAppsCount,
                    WorseningDelta: 1.0,
                    RedactedMessage: newAppsCount == 1
                        ? "Rilevata 1 nuova applicazione installata."
                        : $"Rilevate {newAppsCount} nuove applicazioni installate."));
            }

            int newServicesCount = CountNew(currentServices, prevServices);
            if (newServicesCount > 0)
            {
                findings.Add(new ObserverFinding(
                    IssueKey: "new_services",
                    Severity: ObserverSeverity.Warning,
                    WorseningScore: newServicesCount,
                    WorseningDelta: 1.0,
                    RedactedMessage: newServicesCount == 1
                        ? "Rilevato 1 nuovo servizio Windows."
                        : $"Rilevati {newServicesCount} nuovi servizi Windows."));
            }
        }

        // 6) Repeated failed logins (only when readable without admin)
        if (snapshot.RecentFailedLogins.HasValue && snapshot.RecentFailedLogins.Value >= settings.FailedLoginsThreshold)
        {
            int failed = snapshot.RecentFailedLogins.Value;
            bool isCritical = failed >= settings.FailedLoginsThreshold * 2;
            findings.Add(new ObserverFinding(
                IssueKey: "failed_logins",
                Severity: isCritical ? ObserverSeverity.Error : ObserverSeverity.Warning,
                WorseningScore: failed,
                WorseningDelta: 3.0,
                RedactedMessage: $"Rilevati {failed} tentativi di accesso falliti recenti."));
        }

        // 7) Anti-spam deduplication (re-alert only if new, worsened, or cooldown elapsed)
        var prevAlertsByKey = (previous.ActiveAlerts ?? [])
            .GroupBy(a => a.IssueKey, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

        TimeSpan cooldown = TimeSpan.FromHours(settings.CooldownHours);
        var alertsToNotify = new List<ObserverFinding>();
        var nextActiveAlerts = new List<ObserverActiveAlert>();
        int suppressedCount = 0;

        foreach (ObserverFinding finding in findings)
        {
            if (!prevAlertsByKey.TryGetValue(finding.IssueKey, out ObserverActiveAlert? prevAlert))
            {
                alertsToNotify.Add(finding);
                nextActiveAlerts.Add(new ObserverActiveAlert(
                    finding.IssueKey,
                    finding.Severity.ToString(),
                    finding.WorseningScore,
                    nowUtc,
                    nowUtc));
                continue;
            }

            ObserverSeverity prevSeverity = Enum.TryParse<ObserverSeverity>(prevAlert.Severity, out var parsed)
                ? parsed
                : ObserverSeverity.Warning;

            bool cooldownElapsed = (nowUtc - prevAlert.LastNotifiedUtc) >= cooldown;
            bool severityIncreased = finding.Severity > prevSeverity;
            bool scoreWorsened = finding.WorseningScore >= prevAlert.WorseningScore + finding.WorseningDelta;

            if (cooldownElapsed || severityIncreased || scoreWorsened)
            {
                alertsToNotify.Add(finding);
                nextActiveAlerts.Add(new ObserverActiveAlert(
                    finding.IssueKey,
                    finding.Severity.ToString(),
                    finding.WorseningScore,
                    prevAlert.FirstSeenUtc,
                    nowUtc));
            }
            else
            {
                suppressedCount++;
                nextActiveAlerts.Add(prevAlert);
            }
        }

        ObserverSeverity? highest = alertsToNotify.Count == 0
            ? null
            : alertsToNotify.Max(a => a.Severity);

        string title = alertsToNotify.Count switch
        {
            0 => "Grail — Nessun avviso",
            1 when highest == ObserverSeverity.Error => "Grail — Avviso importante sul PC",
            1 => "Grail — Segnalazione sul PC",
            _ when highest == ObserverSeverity.Error => $"Grail — {alertsToNotify.Count} avvisi importanti sul PC",
            _ => $"Grail — {alertsToNotify.Count} segnalazioni sul PC"
        };

        string summary = alertsToNotify.Count == 0
            ? string.Empty
            : string.Join(" ", alertsToNotify.Select(a => a.RedactedMessage));

        if (summary.Length > 1500)
        {
            summary = summary[..1497] + "...";
        }

        var nextState = new ObserverState(
            BaselineInitialized: true,
            StartupHashes: currentStartup.OrderBy(h => h, StringComparer.Ordinal).ToArray(),
            InstalledAppHashes: currentApps.OrderBy(h => h, StringComparer.Ordinal).ToArray(),
            ServiceHashes: currentServices.OrderBy(h => h, StringComparer.Ordinal).ToArray(),
            ActiveAlerts: nextActiveAlerts,
            LastCheckUtc: nowUtc,
            LastOutcome: null,
            LastSummary: null);

        return new ObserverEvaluationResult(
            AllFindings: findings,
            AlertsToNotify: alertsToNotify,
            SuppressedCount: suppressedCount,
            NextState: nextState,
            IsBaselineInitializedNow: isBaselineInitializedNow,
            RedactedNotificationTitle: title,
            RedactedNotificationSummary: summary,
            HighestNotifiedSeverity: highest);
    }

    public static string HashIdentifier(string value)
    {
        string normalized = (value ?? string.Empty).Trim().ToLowerInvariant();
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(normalized));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static HashSet<string> HashIdentifiers(IReadOnlyList<string>? identifiers)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        if (identifiers is null)
        {
            return set;
        }

        foreach (string id in identifiers)
        {
            if (!string.IsNullOrWhiteSpace(id))
            {
                set.Add(HashIdentifier(id));
            }
        }

        return set;
    }

    private static int CountNew(HashSet<string> current, HashSet<string> previous)
    {
        int count = 0;
        foreach (string item in current)
        {
            if (!previous.Contains(item))
            {
                count++;
            }
        }

        return count;
    }

    private static string NormalizeDriveLabel(string? raw)
    {
        string trimmed = (raw ?? string.Empty).Trim().TrimEnd('\\', '/');
        if (trimmed.Length == 2 && char.IsAsciiLetter(trimmed[0]) && trimmed[1] == ':')
        {
            return trimmed.ToUpperInvariant();
        }

        if (trimmed.Length == 1 && char.IsAsciiLetter(trimmed[0]))
        {
            return $"{char.ToUpperInvariant(trimmed[0])}:";
        }

        var sb = new StringBuilder(8);
        foreach (char c in trimmed)
        {
            if (char.IsAsciiLetterOrDigit(c) && sb.Length < 8)
            {
                sb.Append(char.ToUpperInvariant(c));
            }
        }

        return sb.Length > 0 ? $"{sb}:" : "DISK:";
    }
}

