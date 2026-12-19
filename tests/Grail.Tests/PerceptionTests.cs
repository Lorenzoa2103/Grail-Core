using System.Net;
using System.Net.Http;
using System.Text.RegularExpressions;
using Grail.Core.Chat;
using Grail.Core.Config;
using Grail.Core.Gemini;
using Grail.Core.Integrations;
using Grail.Core.Observer;
using Grail.Core.Perception;
using Grail.Core.Policy;
using Grail.Core.Security;
using Grail.Core.Storage;
using Grail.Tools.Perception;

namespace Grail.Tests;

public sealed class PerceptionTests : IDisposable
{
    private readonly string _tempDir;

    public PerceptionTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "grail-perception-tests-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch
        {
            // Ignore temp cleanup races.
        }
    }

    private sealed class FakeTimeProvider(DateTimeOffset utcNow, TimeZoneInfo? tz = null) : TimeProvider
    {
        private DateTimeOffset _utcNow = utcNow;
        private readonly TimeZoneInfo _tz = tz ?? TimeZoneInfo.Utc;
        public override DateTimeOffset GetUtcNow() => _utcNow;
        public override TimeZoneInfo LocalTimeZone => _tz;
        public void SetUtcNow(DateTimeOffset value) => _utcNow = value;
        public void Advance(TimeSpan delta) => _utcNow = _utcNow.Add(delta);
    }

    private sealed class FakeProbe : IPerceptionProbe
    {
        public List<PerceptionSourceKind> SampledSources { get; } = [];
        public Func<PerceptionSourceKind, PerceptionProbeReading>? Handler { get; set; }

        public Task<PerceptionProbeReading> SampleAsync(
            PerceptionSourceKind source,
            PerceptionSettings settings,
            IReadOnlyList<string> allowedFolders,
            IReadOnlyDictionary<string, double> folderBaselinesMb,
            CancellationToken cancellationToken = default)
        {
            SampledSources.Add(source);
            if (Handler is not null)
            {
                return Task.FromResult(Handler(source));
            }

            return Task.FromResult(new PerceptionProbeReading(
                source, true, "ok", $"OK {source}", new Dictionary<string, string>(), []));
        }
    }

    private sealed class RecordingNotifier : IObserverNotifier
    {
        public List<(string Title, string Message, bool IsError)> Messages { get; } = [];
        public void ShowNotification(string title, string message, bool isError) => Messages.Add((title, message, isError));
    }

    private sealed class FailingHttpHandler : HttpMessageHandler
    {
        public int CallCount { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            CallCount++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));
        }
    }

    private sealed class PassThroughProtector : IByteProtector
    {
        public byte[] Protect(byte[] plaintext) => plaintext;
        public byte[] Unprotect(byte[] ciphertext) => ciphertext;
    }

    private sealed class FakeObserverProbe(ObserverProbeSnapshot snapshot) : IObserverProbe
    {
        public ObserverProbeSnapshot Snapshot { get; set; } = snapshot;
        public Task<ObserverProbeSnapshot> CollectAsync(TimeSpan lookbackWindow, CancellationToken cancellationToken = default) =>
            Task.FromResult(Snapshot);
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

    [Fact]
    public void Defaults_AreStrictlyOptIn_AndStoreClampsInvalidValues()
    {
        PerceptionSettings defaults = PerceptionSettings.Default;
        Assert.False(defaults.Enabled);
        Assert.Equal(0, defaults.EnabledSensorCount);
        Assert.False(defaults.ActiveWindowEnabled);
        Assert.False(defaults.GitReposEnabled);
        Assert.False(defaults.SystemResourcesEnabled);
        Assert.False(defaults.CalendarEnabled);
        Assert.False(defaults.GrowingFoldersEnabled);
        Assert.False(defaults.BatteryPowerEnabled);
        Assert.False(defaults.NotifyAgentLink);
        Assert.False(defaults.BriefingEnabled);
        Assert.False(defaults.SendBriefingToAgentLink);
        Assert.Equal(6, PerceptionSourceCatalog.All.Count);
        Assert.All(PerceptionSourceCatalog.All, d =>
        {
            Assert.False(string.IsNullOrWhiteSpace(d.PlainDescription));
            Assert.False(string.IsNullOrWhiteSpace(d.WhatItCollects));
            Assert.False(string.IsNullOrWhiteSpace(d.WhatItNeverCollects));
        });

        var store = new PerceptionStore(Path.Combine(_tempDir, "store1"));
        PerceptionSettings saved = store.SaveSettings(defaults with
        {
            DailyBudget = 9999,
            PollIntervalMinutes = 0,
            GroupingWindowMinutes = -5,
            QuietStartHour = 99,
            QuietEndMinute = -1,
            BriefingHour = 25
        });

        Assert.Equal(PerceptionDefaults.MaxDailyBudget, saved.DailyBudget);
        Assert.Equal(PerceptionDefaults.MinPollIntervalMinutes, saved.PollIntervalMinutes);
        Assert.Equal(0, saved.GroupingWindowMinutes);
        Assert.Equal(23, saved.QuietStartHour);
        Assert.Equal(0, saved.QuietEndMinute);
        Assert.Equal(23, saved.BriefingHour);
        Assert.Equal(saved, store.LoadSettings());
    }

    [Fact]
    public async Task PollOnce_SamplesOnlyEnabledSources_RedactsSecrets_AndAuditsMetadata()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 17, 11, 0, 0, TimeSpan.Zero));
        var store = new PerceptionStore(Path.Combine(_tempDir, "store2"));
        var dbPath = Path.Combine(_tempDir, "audit.db");
        var chatStore = new SqliteChatStore(dbPath);
        var probe = new FakeProbe();
        var notifier = new RecordingNotifier();
        int agentLinkCalls = 0;

        await using var service = new PerceptionService(
            store,
            probe,
            new KillSwitch(),
            windowsNotifier: notifier,
            agentLinkSender: (_, _, _, _, _, _) => { agentLinkCalls++; return Task.FromResult(true); },
            auditSink: chatStore,
            timeProvider: clock);

        // Master OFF: zero probes called.
        Assert.Equal(0, await service.PollOnceAsync("test"));
        Assert.Empty(probe.SampledSources);

        // Enable only BatteryPower; keep AgentLink OFF (default).
        service.UpdateSettings(PerceptionSettings.Default with
        {
            Enabled = true,
            BatteryPowerEnabled = true,
            QuietHoursEnabled = false
        });

        probe.Handler = src => new PerceptionProbeReading(
            src,
            true,
            "attention",
            "Batteria bassa",
            new Dictionary<string, string> { ["pct"] = "15" },
            [
                new PerceptionEvent(
                    "evt1",
                    clock.GetUtcNow(),
                    PerceptionSourceKind.BatteryPower,
                    "battery_low",
                    "power:bat:15",
                    PerceptionPriority.High,
                    "Batteria bassa",
                    "Test AIzaSyAbCdEfGhIjKlMnOpQrStUvWxYz123456 fine",
                    new Dictionary<string, string> { ["token"] = "ghp_1234567890abcdefghij123456" })
            ]);

        int published = await service.PollOnceAsync("test");
        Assert.Equal(1, published);
        Assert.Single(probe.SampledSources);
        Assert.Equal(PerceptionSourceKind.BatteryPower, probe.SampledSources[0]);
        Assert.Single(notifier.Messages);
        Assert.DoesNotContain("AIzaSy", notifier.Messages[0].Message, StringComparison.Ordinal);
        Assert.Equal(0, agentLinkCalls);

        IReadOnlyList<PerceptionEvent> stored = service.GetRecentEvents();
        Assert.Single(stored);
        Assert.DoesNotContain("AIzaSy", stored[0].Summary, StringComparison.Ordinal);

        IReadOnlyList<PerceptionAuditEntry> audit = chatStore.GetRecentPerceptionAuditEntries(10);
        Assert.Contains(audit, a => a.Operation == "publish" && a.Decision == "DeliverNow");
    }

    [Fact]
    public async Task BudgetEngine_Deduplicates_GroupsNormal_EnforcesDailyCap_AndResetsNextDay()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 17, 10, 0, 0, TimeSpan.Zero));
        var store = new PerceptionStore(Path.Combine(_tempDir, "store3"));
        var notifier = new RecordingNotifier();
        var settings = PerceptionSettings.Default with
        {
            Enabled = true,
            DailyBudget = 2,
            QuietHoursEnabled = false,
            GroupingWindowMinutes = 10,
            DedupWindowMinutes = 60
        };
        store.SaveSettings(settings);

        await using var service = new PerceptionService(
            store, new FakeProbe(), new KillSwitch(), windowsNotifier: notifier, timeProvider: clock);

        PerceptionEvent Make(string key, PerceptionPriority prio, string title) =>
            new(Guid.NewGuid().ToString("N")[..8], clock.GetUtcNow(), PerceptionSourceKind.SystemResources, "cat", key, prio, title, "sum");

        // 1. Two Normal events get queued for grouping; duplicate of first is suppressed.
        var r1 = await service.PublishAsync(Make("k1", PerceptionPriority.Normal, "N1"));
        var rDup = await service.PublishAsync(Make("k1", PerceptionPriority.Normal, "N1 dup"));
        var r2 = await service.PublishAsync(Make("k2", PerceptionPriority.Normal, "N2"));
        Assert.Equal(NotificationDispatchDecision.DeferredGrouping, r1.Decision);
        Assert.Equal(NotificationDispatchDecision.SuppressedDuplicate, rDup.Decision);
        Assert.Equal(NotificationDispatchDecision.DeferredGrouping, r2.Decision);
        Assert.Empty(notifier.Messages);

        // Advance past grouping window -> flush as 1 grouped notification (consumes 1 of 2 budget).
        clock.Advance(TimeSpan.FromMinutes(11));
        var flush = await service.FlushPendingAsync();
        Assert.Equal(NotificationDispatchDecision.DeliverNow, flush.Decision);
        Assert.Equal(2, flush.EventCount);
        Assert.Single(notifier.Messages);

        // Duplicate after delivery still suppressed within dedup window.
        var rDupAfter = await service.PublishAsync(Make("k1", PerceptionPriority.High, "N1 again"));
        Assert.Equal(NotificationDispatchDecision.SuppressedDuplicate, rDupAfter.Decision);

        // High priority delivers immediately (consumes 2 of 2 budget).
        var rHigh = await service.PublishAsync(Make("k3", PerceptionPriority.High, "H1"));
        Assert.Equal(NotificationDispatchDecision.DeliverNow, rHigh.Decision);
        Assert.Equal(2, notifier.Messages.Count);

        // Next event exceeds daily budget.
        var rCap = await service.PublishAsync(Make("k4", PerceptionPriority.High, "H2"));
        Assert.Equal(NotificationDispatchDecision.SuppressedBudgetExhausted, rCap.Decision);
        Assert.Equal(2, notifier.Messages.Count);

        // Next local day resets budget.
        clock.SetUtcNow(new DateTimeOffset(2026, 12, 18, 10, 0, 0, TimeSpan.Zero));
        var rNextDay = await service.PublishAsync(Make("k5", PerceptionPriority.High, "H3"));
        Assert.Equal(NotificationDispatchDecision.DeliverNow, rNextDay.Decision);
        Assert.Equal(3, notifier.Messages.Count);
    }

    [Fact]
    public async Task QuietHours_DeferNormalAndHigh_AllowCriticalWhenConfigured_AndFlushAfter()
    {
        var wrapSettings = PerceptionSettings.Default with
        {
            QuietHoursEnabled = true,
            QuietStartHour = 22,
            QuietStartMinute = 0,
            QuietEndHour = 8,
            QuietEndMinute = 0,
            AllowCriticalInQuietHours = true
        };
        var sameDaySettings = wrapSettings with { QuietStartHour = 13, QuietEndHour = 15 };

        Assert.True(NotificationBudgetEngine.IsQuietHours(new DateTimeOffset(2026, 12, 17, 23, 30, 0, TimeSpan.Zero), TimeZoneInfo.Utc, wrapSettings));
        Assert.True(NotificationBudgetEngine.IsQuietHours(new DateTimeOffset(2026, 12, 18, 7, 59, 0, TimeSpan.Zero), TimeZoneInfo.Utc, wrapSettings));
        Assert.False(NotificationBudgetEngine.IsQuietHours(new DateTimeOffset(2026, 12, 18, 8, 0, 0, TimeSpan.Zero), TimeZoneInfo.Utc, wrapSettings));
        Assert.True(NotificationBudgetEngine.IsQuietHours(new DateTimeOffset(2026, 12, 17, 14, 0, 0, TimeSpan.Zero), TimeZoneInfo.Utc, sameDaySettings));
        Assert.False(NotificationBudgetEngine.IsQuietHours(new DateTimeOffset(2026, 12, 17, 15, 0, 0, TimeSpan.Zero), TimeZoneInfo.Utc, sameDaySettings));

        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 17, 23, 0, 0, TimeSpan.Zero));
        var store = new PerceptionStore(Path.Combine(_tempDir, "store4"));
        store.SaveSettings(wrapSettings);
        var notifier = new RecordingNotifier();
        await using var service = new PerceptionService(store, new FakeProbe(), new KillSwitch(), windowsNotifier: notifier, timeProvider: clock);

        var deferred = await service.PublishAsync(new PerceptionEvent("e1", clock.GetUtcNow(), PerceptionSourceKind.SystemResources, "ram", "ram:1", PerceptionPriority.High, "RAM", "Alta"));
        Assert.Equal(NotificationDispatchDecision.DeferredQuietHours, deferred.Decision);
        Assert.Empty(notifier.Messages);

        var critical = await service.PublishAsync(new PerceptionEvent("e2", clock.GetUtcNow(), PerceptionSourceKind.BatteryPower, "bat", "bat:5", PerceptionPriority.Critical, "Crit", "5%"));
        Assert.Equal(NotificationDispatchDecision.DeliverNow, critical.Decision);
        Assert.Single(notifier.Messages);

        // Move past quiet hours -> flush queued RAM alert.
        clock.SetUtcNow(new DateTimeOffset(2026, 12, 18, 8, 10, 0, TimeSpan.Zero));
        var flushed = await service.FlushPendingAsync();
        Assert.Equal(NotificationDispatchDecision.DeliverNow, flushed.Decision);
        Assert.Equal(2, notifier.Messages.Count);
    }

    [Fact]
    public async Task ObserverIntegration_PreservesAntiSpam_AppliesQuietHours_AndRespectsKillSwitch()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 17, 12, 0, 0, TimeSpan.Zero));
        var killSwitch = new KillSwitch();
        var perceptionStore = new PerceptionStore(Path.Combine(_tempDir, "pstore"));
        perceptionStore.SaveSettings(PerceptionSettings.Default with { QuietHoursEnabled = false, DailyBudget = 10 });
        var observerStore = new ObserverStore(
            Path.Combine(_tempDir, "obs_cfg.json"),
            Path.Combine(_tempDir, "obs_state.json"));
        observerStore.SaveSettings(ObserverSettings.Default with { NotifyWindows = true, NotifyAgentLink = false });

        var notifier = new RecordingNotifier();
        await using var perception = new PerceptionService(perceptionStore, new FakeProbe(), killSwitch, windowsNotifier: notifier, timeProvider: clock);

        var unhealthy = new ObserverProbeSnapshot(
            clock.GetUtcNow(),
            [new DiskMetric("C:\\", 100, 5, 5)],
            50, 0, 0, false, [], [], [], null);
        var obsProbe = new FakeObserverProbe(unhealthy);

        await using var observer = new BackgroundObserverService(
            observerStore,
            obsProbe,
            killSwitch,
            timeProvider: clock,
            perceptionBusRouter: perception.PublishObserverAlertAsync);

        // 1. First run raises alert and delivers through perception bus.
        var r1 = await observer.RunCheckOnceAsync("hourly");
        Assert.Equal(ObserverRunOutcome.AlertsRaised, r1.Outcome);
        Assert.True(r1.WindowsNotified);
        Assert.Single(notifier.Messages);

        // 2. Immediate second run with same disk metric is suppressed by ObserverEvaluator anti-spam (24h).
        var r2 = await observer.RunCheckOnceAsync("hourly");
        Assert.Equal(ObserverRunOutcome.AlertsSuppressed, r2.Outcome);
        Assert.Single(notifier.Messages);

        // 3. Kill switch blocks perception publish.
        killSwitch.Engage();
        var blocked = await perception.PublishAsync(new PerceptionEvent("x", clock.GetUtcNow(), PerceptionSourceKind.Observer, "t", "t:1", PerceptionPriority.Critical, "T", "S"));
        Assert.Equal(NotificationDispatchDecision.BlockedKillSwitch, blocked.Decision);
        Assert.Single(notifier.Messages);
    }

    [Fact]
    public async Task Reminders_BriefingOptIn_Preview_ExportAndClear_WorkEndToEnd()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 17, 8, 30, 0, TimeSpan.Zero));
        var store = new PerceptionStore(Path.Combine(_tempDir, "store5"));
        var notifier = new RecordingNotifier();
        int agentLinkCalls = 0;

        await using var service = new PerceptionService(
            store,
            new FakeProbe(),
            new KillSwitch(),
            windowsNotifier: notifier,
            agentLinkSender: (_, _, _, _, _, _) => { agentLinkCalls++; return Task.FromResult(true); },
            observerSummaryProvider: () => "Tutto regolare",
            timeProvider: clock);

        // ChatService handles "ricordami..." locally without calling any LLM HTTP endpoint.
        var handler = new FailingHttpHandler();
        var chatStore = new SqliteChatStore(Path.Combine(_tempDir, "chat.db"));
        var keyStore = new GeminiApiKeyStore(new PassThroughProtector(), Path.Combine(_tempDir, "gemini.key"), _ => null);
        var chat = new ChatService(
            keyStore,
            new GeminiClient(new HttpClient(handler)),
            chatStore,
            perceptionService: service);
        ChatConversation conv = chatStore.CreateConversation("Test");

        ChatTurnResult turn = await chat.SendMessageAsync(conv.Id, "ricordami tra 30 minuti di chiamare Mario");
        Assert.Equal(0, handler.CallCount);
        Assert.Contains("chiamare Mario", turn.AssistantMessage?.Content ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        Assert.Single(service.GetReminders());

        // Secret inside reminder is rejected.
        ChatTurnResult secretTurn = await chat.SendMessageAsync(conv.Id, "ricordami password=SuperSecretValue12345!");
        Assert.Equal(0, handler.CallCount);
        Assert.Single(service.GetReminders());
        Assert.Contains("sicurezza", secretTurn.AssistantMessage?.Content ?? string.Empty, StringComparison.OrdinalIgnoreCase);

        // Briefing with SendBriefingToAgentLink = false (default) does NOT call AgentLink.
        BriefingSnapshot b1 = await service.GenerateBriefingAsync(sendNotifications: true);
        Assert.True(b1.WindowsNotified);
        Assert.False(b1.AgentLinkNotified);
        Assert.Equal(0, agentLinkCalls);

        // Enable SendBriefingToAgentLink -> calls AgentLink.
        service.UpdateSettings(service.GetSettings() with { SendBriefingToAgentLink = true, QuietHoursEnabled = false });
        BriefingSnapshot b2 = await service.GenerateBriefingAsync(sendNotifications: true);
        Assert.True(b2.AgentLinkNotified);
        Assert.Equal(1, agentLinkCalls);

        // Due reminder fires after 31 minutes.
        clock.Advance(TimeSpan.FromMinutes(31));
        int fired = await service.CheckDueRemindersAsync();
        Assert.Equal(1, fired);

        // Preview does NOT save events.
        int beforeEvents = service.GetRecentEvents().Count;
        PerceptionPreviewSnapshot preview = await service.GetPreviewAsync();
        Assert.Equal(6, preview.Items.Count);
        Assert.Equal(beforeEvents, service.GetRecentEvents().Count);

        // Export & clear.
        string exported = service.ExportDataJson();
        Assert.Contains("chiamare Mario", exported, StringComparison.OrdinalIgnoreCase);
        int cleared = service.ClearData(includeReminders: false);
        Assert.True(cleared > 0);
        Assert.Empty(service.GetRecentEvents());
        Assert.Single(service.GetReminders()); // reminders preserved when includeReminders=false
    }

    [Fact]
    public async Task WindowsProbeSmoke_AndXamlContract_NoTechnicalJargon()
    {
        if (OperatingSystem.IsWindows())
        {
            var probe = new WindowsPerceptionProbe(new NullCalendarProvider());
            PerceptionSettings s = PerceptionSettings.Default;
            var res = await probe.SampleAsync(PerceptionSourceKind.SystemResources, s, [], new Dictionary<string, double>());
            Assert.True(res.IsAvailable);
            var cal = await probe.SampleAsync(PerceptionSourceKind.Calendar, s, [], new Dictionary<string, double>());
            Assert.False(cal.IsAvailable);
            Assert.Equal("prepared", cal.Status);
            var pwr = await probe.SampleAsync(PerceptionSourceKind.BatteryPower, s, [], new Dictionary<string, double>());
            Assert.True(pwr.IsAvailable);
        }

        string repoRoot = FindRepoRoot();
        string perceptionXaml = File.ReadAllText(Path.Combine(repoRoot, "src", "Grail.App", "Views", "PerceptionControl.xaml"));
        var forbiddenJargon = new Regex(@"\b(DPAPI|opt-in|envelope|fail-closed|HKCU|PBKDF2|AES-256-GCM)\b", RegexOptions.IgnoreCase);
        Assert.DoesNotMatch(forbiddenJargon, perceptionXaml);
        Assert.Contains("Aggiorna anteprima", perceptionXaml, StringComparison.Ordinal);
        Assert.DoesNotContain("HoldToConfirmButton", perceptionXaml, StringComparison.Ordinal);

        string guidedXaml = File.ReadAllText(Path.Combine(repoRoot, "src", "Grail.App", "Views", "GuidedSettingsSectionView.xaml"));
        Assert.Contains("PerceptionTab", guidedXaml, StringComparison.Ordinal);
        Assert.DoesNotMatch(forbiddenJargon, guidedXaml);
    }
}
