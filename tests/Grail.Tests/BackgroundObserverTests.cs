using Grail.Core.AgentLink;
using Grail.Core.Observer;
using Grail.Core.Policy;
using Grail.Core.Storage;
using Grail.Tools.Observer;

namespace Grail.Tests;

public sealed class BackgroundObserverTests
{
    private static string CreateTempDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), "grail-observer-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (int i = 0; i < 8 && dir is not null; i++)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Grail.slnx")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new InvalidOperationException("Unable to locate Grail repository root.");
    }

    private static ObserverProbeSnapshot HealthySnapshot(
        DateTimeOffset? now = null,
        IReadOnlyList<string>? startup = null,
        IReadOnlyList<string>? apps = null,
        IReadOnlyList<string>? services = null,
        int? failedLogins = null) =>
        new(
            CapturedUtc: now ?? new DateTimeOffset(2026, 12, 17, 10, 0, 0, TimeSpan.Zero),
            Disks: [new DiskMetric("C:\\", 500, 200, 40.0)],
            RamUsedPercent: 55.0,
            RecentEventLogErrors: 1,
            PendingWindowsUpdates: 0,
            WindowsUpdateRebootRequired: false,
            StartupItemIdentifiers: startup ?? ["HKCU\\Run|OneDrive", "HKLM\\Run|SecurityHealth"],
            InstalledAppIdentifiers: apps ?? ["Grail", "Visual Studio"],
            ServiceIdentifiers: services ?? ["Spooler", "wuauserv"],
            RecentFailedLogins: failedLogins);

    [Fact]
    public void Evaluator_FirstRun_InitializesHashedBaselineWithoutSpuriousChangeAlerts()
    {
        DateTimeOffset t0 = new(2026, 12, 17, 10, 0, 0, TimeSpan.Zero);
        ObserverProbeSnapshot snap = HealthySnapshot(
            t0,
            startup: ["HKCU\\Run|C:\\Users\\lorenzo\\SecretApp.exe"],
            apps: ["PersonalTaxApp 2026"],
            services: ["CustomSvc"]);

        ObserverEvaluationResult eval = ObserverEvaluator.Evaluate(snap, ObserverSettings.Default, ObserverState.Empty, t0);

        Assert.True(eval.IsBaselineInitializedNow);
        Assert.True(eval.NextState.BaselineInitialized);
        Assert.Empty(eval.AllFindings);
        Assert.Empty(eval.AlertsToNotify);
        Assert.Equal(0, eval.SuppressedCount);

        // Baseline must store SHA-256 hashes, never raw identifiers/paths.
        Assert.All(eval.NextState.StartupHashes!, h => Assert.Equal(64, h.Length));
        Assert.DoesNotContain(eval.NextState.StartupHashes!, h => h.Contains("SecretApp", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(eval.NextState.InstalledAppHashes!, h => h.Contains("PersonalTax", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Evaluator_DetectsAllHealthAndSecuritySignals_AndNeverLeaksRawNames()
    {
        DateTimeOffset t0 = new(2026, 12, 17, 10, 0, 0, TimeSpan.Zero);
        ObserverEvaluationResult baseline = ObserverEvaluator.Evaluate(HealthySnapshot(t0), ObserverSettings.Default, ObserverState.Empty, t0);

        DateTimeOffset t1 = t0.AddHours(1);
        var riskySnap = new ObserverProbeSnapshot(
            CapturedUtc: t1,
            Disks: [new DiskMetric("C:\\", 500, 4.0, 4.0), new DiskMetric("D:\\", 1000, 500, 50.0)],
            RamUsedPercent: 92.5,
            RecentEventLogErrors: 15,
            PendingWindowsUpdates: 2,
            WindowsUpdateRebootRequired: true,
            StartupItemIdentifiers: ["HKCU\\Run|OneDrive", "HKLM\\Run|SecurityHealth", "HKCU\\Run|C:\\Users\\lorenzo\\stipendi.exe"],
            InstalledAppIdentifiers: ["Grail", "Visual Studio", "NuovaAppPrivata_gsk_secret12345678901234"],
            ServiceIdentifiers: ["Spooler", "wuauserv", "ServizioSegretoX"],
            RecentFailedLogins: 7);

        ObserverEvaluationResult eval = ObserverEvaluator.Evaluate(riskySnap, ObserverSettings.Default, baseline.NextState, t1);

        Assert.False(eval.IsBaselineInitializedNow);
        Assert.Equal(8, eval.AllFindings.Count);
        Assert.Equal(8, eval.AlertsToNotify.Count);
        Assert.Equal(ObserverSeverity.Error, eval.HighestNotifiedSeverity); // C: is 4% / 4 GB -> critical

        string[] keys = eval.AllFindings.Select(f => f.IssueKey).ToArray();
        Assert.Contains("disk_low:C", keys);
        Assert.DoesNotContain("disk_low:D", keys);
        Assert.Contains("ram_high", keys);
        Assert.Contains("event_log_errors", keys);
        Assert.Contains("windows_update_pending", keys);
        Assert.Contains("new_startup_items", keys);
        Assert.Contains("new_installed_apps", keys);
        Assert.Contains("new_services", keys);
        Assert.Contains("failed_logins", keys);

        // Redacted summary must NEVER leak raw file names, usernames, app names, or secrets.
        Assert.DoesNotContain("lorenzo", eval.RedactedNotificationSummary, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("stipendi", eval.RedactedNotificationSummary, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("NuovaAppPrivata", eval.RedactedNotificationSummary, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("gsk_", eval.RedactedNotificationSummary, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("ServizioSegretoX", eval.RedactedNotificationSummary, StringComparison.OrdinalIgnoreCase);

        // Must also pass AgentLinkOutboundGuard without issues.
        OutboundGuardResult guard = AgentLinkOutboundGuard.ValidateNoSecretsOrCleartext(
            [eval.RedactedNotificationTitle, eval.RedactedNotificationSummary, ObserverDefaults.AgentLinkReportKind]);
        Assert.True(guard.IsAllowed, guard.ErrorMessage);
    }

    [Fact]
    public void Evaluator_AntiSpam_SuppressesSameIssue_RealertsOnWorseningOrAfter24h_AndClearsOnRecovery()
    {
        DateTimeOffset t0 = new(2026, 12, 17, 10, 0, 0, TimeSpan.Zero);
        ObserverSettings settings = ObserverSettings.Default with { RamUsedPercentThreshold = 90, CooldownHours = 24 };

        // Initial alert at 91% RAM (Warning)
        ObserverProbeSnapshot snap1 = HealthySnapshot(t0) with { RamUsedPercent = 91.0 };
        ObserverEvaluationResult r1 = ObserverEvaluator.Evaluate(snap1, settings, ObserverState.Empty, t0);
        Assert.Single(r1.AlertsToNotify);
        Assert.Equal(0, r1.SuppressedCount);

        // 1 hour later, 91.8% RAM -> within delta (3.0) and within 24h -> suppressed
        DateTimeOffset t1 = t0.AddHours(1);
        ObserverEvaluationResult r2 = ObserverEvaluator.Evaluate(snap1 with { CapturedUtc = t1, RamUsedPercent = 91.8 }, settings, r1.NextState, t1);
        Assert.Empty(r2.AlertsToNotify);
        Assert.Equal(1, r2.SuppressedCount);

        // 2 hours later, 96.0% RAM -> worsened (score delta >= 3 AND severity Error) -> re-alerts!
        DateTimeOffset t2 = t0.AddHours(2);
        ObserverEvaluationResult r3 = ObserverEvaluator.Evaluate(snap1 with { CapturedUtc = t2, RamUsedPercent = 96.0 }, settings, r2.NextState, t2);
        Assert.Single(r3.AlertsToNotify);
        Assert.Equal(ObserverSeverity.Error, r3.HighestNotifiedSeverity);

        // 10 hours later, still 96.0% -> suppressed
        DateTimeOffset t3 = t2.AddHours(10);
        ObserverEvaluationResult r4 = ObserverEvaluator.Evaluate(snap1 with { CapturedUtc = t3, RamUsedPercent = 96.0 }, settings, r3.NextState, t3);
        Assert.Empty(r4.AlertsToNotify);
        Assert.Equal(1, r4.SuppressedCount);

        // 24 hours after t2, still 96.0% -> cooldown elapsed -> re-alerts!
        DateTimeOffset t4 = t2.AddHours(24);
        ObserverEvaluationResult r5 = ObserverEvaluator.Evaluate(snap1 with { CapturedUtc = t4, RamUsedPercent = 96.0 }, settings, r4.NextState, t4);
        Assert.Single(r5.AlertsToNotify);

        // Recovery to 60% -> clears active alert
        DateTimeOffset t5 = t4.AddHours(1);
        ObserverEvaluationResult r6 = ObserverEvaluator.Evaluate(snap1 with { CapturedUtc = t5, RamUsedPercent = 60.0 }, settings, r5.NextState, t5);
        Assert.Empty(r6.AllFindings);
        Assert.Empty(r6.NextState.ActiveAlerts!);

        // Returns to 91% -> alerts again immediately because previous incident cleared
        DateTimeOffset t6 = t5.AddHours(1);
        ObserverEvaluationResult r7 = ObserverEvaluator.Evaluate(snap1 with { CapturedUtc = t6, RamUsedPercent = 91.0 }, settings, r6.NextState, t6);
        Assert.Single(r7.AlertsToNotify);
    }

    [Fact]
    public async Task Service_DualChannelNotification_AndMetadataOnlyAudit()
    {
        string dir = CreateTempDir();
        try
        {
            var store = new ObserverStore(Path.Combine(dir, "cfg.json"), Path.Combine(dir, "state.json"));
            var db = new SqliteChatStore(Path.Combine(dir, "grail.db"));
            var killSwitch = new KillSwitch();
            var sharedKs = new SharedKillSwitchState(Path.Combine(dir, "ks.engaged"));
            var notifier = new RecordingNotifier();
            var agentLinkCalls = new List<(string Title, string Summary, string Severity, string Trigger)>();

            var probe = new StubObserverProbe(HealthySnapshot() with { RamUsedPercent = 93.0 });
            await using var service = new BackgroundObserverService(
                store,
                probe,
                killSwitch,
                sharedKs,
                notifier,
                (title, summary, severity, trigger, _) =>
                {
                    agentLinkCalls.Add((title, summary, severity, trigger));
                    return Task.FromResult(true);
                },
                db);

            ObserverRunResult result = await service.RunCheckOnceAsync("startup");

            Assert.Equal(ObserverRunOutcome.AlertsRaised, result.Outcome);
            Assert.True(result.WindowsNotified);
            Assert.True(result.AgentLinkNotified);
            Assert.Single(notifier.Notifications);
            Assert.Single(agentLinkCalls);
            Assert.Equal("warning", agentLinkCalls[0].Severity);
            Assert.Equal("observer_startup", agentLinkCalls[0].Trigger);

            // Second run with same snapshot -> suppressed, no duplicate notifications
            ObserverRunResult result2 = await service.RunCheckOnceAsync("hourly");
            Assert.Equal(ObserverRunOutcome.AlertsSuppressed, result2.Outcome);
            Assert.False(result2.WindowsNotified);
            Assert.False(result2.AgentLinkNotified);
            Assert.Single(notifier.Notifications);
            Assert.Single(agentLinkCalls);

            // Audit log persisted with metadata only
            IReadOnlyList<ObserverAuditEntry> audits = db.GetRecentObserverAuditEntries(10);
            Assert.Equal(2, audits.Count);
            Assert.Equal(ObserverRunOutcome.AlertsSuppressed, audits[0].Outcome);
            Assert.Equal(ObserverRunOutcome.AlertsRaised, audits[1].Outcome);
            Assert.True(audits[1].WindowsNotified);
            Assert.True(audits[1].AgentLinkNotified);
            Assert.Contains("ram_high", audits[1].Summary);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task Service_RespectsKillSwitch_AndDisabledFlag()
    {
        string dir = CreateTempDir();
        try
        {
            var store = new ObserverStore(Path.Combine(dir, "cfg.json"), Path.Combine(dir, "state.json"));
            var db = new SqliteChatStore(Path.Combine(dir, "grail.db"));
            var killSwitch = new KillSwitch();
            var sharedKs = new SharedKillSwitchState(Path.Combine(dir, "ks.engaged"));
            var notifier = new RecordingNotifier();
            var probe = new StubObserverProbe(HealthySnapshot() with { RamUsedPercent = 97.0 });

            await using var service = new BackgroundObserverService(store, probe, killSwitch, sharedKs, notifier, null, db);

            // Cross-process kill switch engaged -> blocks before probe
            sharedKs.SetEngaged(true);
            ObserverRunResult blocked = await service.RunCheckOnceAsync("manual", forceIfDisabled: true);
            Assert.Equal(ObserverRunOutcome.BlockedByKillSwitch, blocked.Outcome);
            Assert.Equal(0, probe.CallCount);
            Assert.Empty(notifier.Notifications);
            sharedKs.SetEngaged(false);

            // Task 61: osservatore sempre attivo, Enabled=false viene normalizzato.
            service.UpdateSettings(ObserverSettings.Default with { Enabled = false });
            Assert.True(service.GetSettings().Enabled);
            ObserverRunResult automatic = await service.RunCheckOnceAsync("hourly", forceIfDisabled: false);
            Assert.Equal(ObserverRunOutcome.AlertsRaised, automatic.Outcome);
            Assert.Equal(1, probe.CallCount);
            Assert.Single(notifier.Notifications);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Store_NormalizesToAlwaysOnBalancedSettings()
    {
        string dir = CreateTempDir();
        try
        {
            var store = new ObserverStore(Path.Combine(dir, "cfg.json"), Path.Combine(dir, "state.json"));
            ObserverSettings saved = store.SaveSettings(new ObserverSettings(
                Enabled: false,
                RunOnStartup: false,
                IntervalMinutes: 1,
                DiskFreePercentThreshold: 99,
                DiskFreeGbThreshold: 0,
                RamUsedPercentThreshold: 10,
                EventLogErrorsThreshold: 9999,
                FailedLoginsThreshold: 0,
                CooldownHours: 999,
                Profile: ObserverProfile.Custom));

            ObserverSettings loaded = store.LoadSettings();
            Assert.True(loaded.Enabled);
            Assert.True(loaded.RunOnStartup);
            Assert.Equal(ObserverProfile.Balanced, loaded.Profile);
            Assert.Equal(ObserverDefaults.DefaultIntervalMinutes, loaded.IntervalMinutes);
            Assert.Equal(ObserverDefaults.DefaultDiskFreePercentThreshold, loaded.DiskFreePercentThreshold);
            Assert.Equal(ObserverDefaults.DefaultDiskFreeGbThreshold, loaded.DiskFreeGbThreshold);
            Assert.Equal(ObserverDefaults.DefaultRamUsedPercentThreshold, loaded.RamUsedPercentThreshold);
            Assert.Equal(ObserverDefaults.DefaultEventLogErrorsThreshold, loaded.EventLogErrorsThreshold);
            Assert.Equal(ObserverDefaults.DefaultFailedLoginsThreshold, loaded.FailedLoginsThreshold);
            Assert.Equal(ObserverDefaults.DefaultCooldownHours, loaded.CooldownHours);
            Assert.Equal(saved, loaded);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task WindowsProbe_RunsReadOnlyWithoutThrowing()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var probe = new WindowsObserverProbe();
        ObserverProbeSnapshot snap = await probe.CollectAsync(TimeSpan.FromMinutes(30));

        Assert.NotEmpty(snap.Disks);
        Assert.NotNull(snap.RamUsedPercent);
        Assert.True(snap.RecentEventLogErrors >= 0);
        Assert.NotNull(snap.ServicesOrEmpty());
    }

    [Fact]
    public void GuidedSettingsAndMainWindow_IncludeObserverControls()
    {
        string repoRoot = FindRepoRoot();
        string guidedXaml = File.ReadAllText(Path.Combine(repoRoot, "src", "Grail.App", "Views", "GuidedSettingsSectionView.xaml"));
        string mainXaml = File.ReadAllText(Path.Combine(repoRoot, "src", "Grail.App", "MainWindow.xaml"));

        Assert.Contains("x:Name=\"ObserverTab\"", guidedXaml, StringComparison.Ordinal);
        Assert.DoesNotContain("ObserverEnabledToggle", guidedXaml, StringComparison.Ordinal);
        Assert.DoesNotContain("ObserverIntervalMinutesBox", guidedXaml, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"RunObserverNowButton\"", guidedXaml, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"ObserverLastCheckText\"", guidedXaml, StringComparison.Ordinal);
        // Task 69: pallino di stato nella lista Impostazioni, non nel vecchio menu rapido.
        Assert.DoesNotContain("MenuObserverDot", mainXaml, StringComparison.Ordinal);
    }

    private sealed class StubObserverProbe(ObserverProbeSnapshot snapshot) : IObserverProbe
    {
        public int CallCount { get; private set; }

        public Task<ObserverProbeSnapshot> CollectAsync(TimeSpan lookbackWindow, CancellationToken cancellationToken = default)
        {
            CallCount++;
            return Task.FromResult(snapshot);
        }
    }

    private sealed class RecordingNotifier : IObserverNotifier
    {
        public List<(string Title, string Message, bool IsError)> Notifications { get; } = [];

        public void ShowNotification(string title, string message, bool isError) =>
            Notifications.Add((title, message, isError));
    }
}

internal static class ObserverTestExtensions
{
    public static IReadOnlyList<string> ServicesOrEmpty(this ObserverProbeSnapshot snapshot) =>
        snapshot.ServiceIdentifiers ?? [];
}

