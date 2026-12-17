using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Grail.Core.AgentLink;
using Grail.Core.Memory;
using Grail.Core.Observer;
using Grail.Core.Policy;
using Grail.Core.Security;

namespace Grail.Core.Perception;

/// <summary>
/// Local opt-in perception event bus, notification budget coordinator, reminder manager,
/// and morning briefing service. Strictly metadata-only: never persists or forwards
/// file contents, email bodies, screen pixels, or secrets.
/// </summary>
public sealed class PerceptionService : IAsyncDisposable
{
    public delegate Task<bool> AgentLinkSender(
        string title,
        string summary,
        string kind,
        string severity,
        string triggerSource,
        CancellationToken cancellationToken);

    private readonly PerceptionStore _store;
    private readonly IPerceptionProbe _probe;
    private readonly KillSwitch _killSwitch;
    private readonly SharedKillSwitchState? _sharedKillSwitch;
    private readonly Func<IReadOnlyList<string>> _allowedFoldersProvider;
    private readonly IObserverNotifier? _windowsNotifier;
    private readonly AgentLinkSender? _agentLinkSender;
    private readonly IPerceptionAuditSink? _auditSink;
    private readonly Func<IEnumerable<string?>>? _extraSecretsProvider;
    private readonly Func<string?>? _observerSummaryProvider;
    private readonly TimeProvider _timeProvider;
    private readonly Lock _scheduleLock = new();
    private readonly SemaphoreSlim _gate = new(1, 1);

    private CancellationTokenSource? _loopCts;
    private Task? _loopTask;
    private bool _disposed;

    public event EventHandler<PerceptionEvent>? EventPublished;
    public event EventHandler<NotificationDispatchResult>? NotificationDispatched;

    public PerceptionService(
        PerceptionStore store,
        IPerceptionProbe probe,
        KillSwitch killSwitch,
        SharedKillSwitchState? sharedKillSwitch = null,
        Func<IReadOnlyList<string>>? allowedFoldersProvider = null,
        IObserverNotifier? windowsNotifier = null,
        AgentLinkSender? agentLinkSender = null,
        IPerceptionAuditSink? auditSink = null,
        Func<IEnumerable<string?>>? extraSecretsProvider = null,
        Func<string?>? observerSummaryProvider = null,
        TimeProvider? timeProvider = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _probe = probe ?? throw new ArgumentNullException(nameof(probe));
        _killSwitch = killSwitch ?? throw new ArgumentNullException(nameof(killSwitch));
        _sharedKillSwitch = sharedKillSwitch;
        _allowedFoldersProvider = allowedFoldersProvider ?? (() => []);
        _windowsNotifier = windowsNotifier;
        _agentLinkSender = agentLinkSender;
        _auditSink = auditSink;
        _extraSecretsProvider = extraSecretsProvider;
        _observerSummaryProvider = observerSummaryProvider;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public PerceptionSettings GetSettings() => _store.LoadSettings();

    public NotificationBudgetState GetBudgetState() => _store.LoadState();

    public IReadOnlyList<PerceptionEvent> GetRecentEvents(int limit = 50) =>
        _store.LoadEvents().TakeLast(Math.Clamp(limit, 1, PerceptionDefaults.MaxRetainedEvents)).Reverse().ToList();

    public IReadOnlyList<ReminderItem> GetReminders(bool includeCompleted = false)
    {
        IReadOnlyList<ReminderItem> all = _store.LoadReminders();
        return (includeCompleted ? all : all.Where(r => !r.IsCompleted))
            .OrderBy(r => r.IsCompleted)
            .ThenBy(r => r.DueUtc)
            .ToList();
    }

    public PerceptionSettings UpdateSettings(PerceptionSettings settings, string triggerSource = "ui")
    {
        PerceptionSettings saved = _store.SaveSettings(settings);
        _auditSink?.RecordPerceptionAudit(
            operation: "config_updated",
            source: SanitizeToken(triggerSource),
            decision: "ok",
            itemCount: saved.EnabledSensorCount,
            windowsNotified: false,
            agentLinkNotified: false,
            summary: $"Enabled={saved.Enabled} Sensors={saved.EnabledSensorCount} Budget={saved.DailyBudget} Quiet={saved.QuietHoursEnabled} Briefing={saved.BriefingEnabled} AgentLink={saved.NotifyAgentLink}/{saved.SendBriefingToAgentLink}");
        RefreshSchedule();
        return saved;
    }

    public void Start()
    {
        RefreshSchedule();
    }

    public void RefreshSchedule()
    {
        PerceptionSettings settings = _store.LoadSettings();
        bool hasActiveReminders = _store.LoadReminders().Any(r => !r.IsCompleted && !r.NotifiedUtc.HasValue);
        bool shouldRun = (settings.Enabled && settings.EnabledSensorCount > 0) ||
                         settings.BriefingEnabled ||
                         hasActiveReminders;

        if (!shouldRun)
        {
            Stop();
            return;
        }

        lock (_scheduleLock)
        {
            if (_disposed || (_loopTask is not null && !_loopTask.IsCompleted))
            {
                return;
            }

            CancelLoopLocked();
            _loopCts = new CancellationTokenSource();
            CancellationToken token = _loopCts.Token;
            // Lightweight 1-minute tick checks due reminders/briefing/grouping; sensors obey PollIntervalMinutes.
            _loopTask = Task.Run(() => RunLoopAsync(token), CancellationToken.None);
        }
    }

    public void Stop()
    {
        lock (_scheduleLock)
        {
            CancelLoopLocked();
        }
    }

    /// <summary>
    /// Publishes a metadata-only event into the local bus, enforcing secret redaction,
    /// deduplication, quiet hours, priority, grouping, daily budget, and kill switch.
    /// </summary>
    public async Task<NotificationDispatchResult> PublishAsync(
        PerceptionEvent rawEvent,
        bool bypassGrouping = false,
        bool? allowWindowsOverride = null,
        bool? allowAgentLinkOverride = null,
        string? agentLinkKindOverride = null,
        string triggerSource = "bus",
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(rawEvent);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await PublishLockedAsync(
                rawEvent,
                bypassGrouping,
                allowWindowsOverride,
                allowAgentLinkOverride,
                agentLinkKindOverride,
                triggerSource,
                cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Routes a Task 30B BackgroundObserverService alert (already filtered by observer 24h anti-spam)
    /// through the perception bus so budget, quiet hours, and deduplication apply uniformly.
    /// </summary>
    public async Task<(bool WindowsNotified, bool AgentLinkNotified)> PublishObserverAlertAsync(
        string title,
        string summary,
        ObserverSeverity severity,
        string triggerSource,
        bool observerAllowsWindows,
        bool observerAllowsAgentLink,
        CancellationToken cancellationToken = default)
    {
        DateTimeOffset nowUtc = _timeProvider.GetUtcNow();
        PerceptionPriority priority = severity == ObserverSeverity.Error
            ? PerceptionPriority.Critical
            : PerceptionPriority.High;
        bool isManual = string.Equals(triggerSource, "manual", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(triggerSource, "tray", StringComparison.OrdinalIgnoreCase);

        var evt = new PerceptionEvent(
            EventId: Guid.NewGuid().ToString("N")[..12],
            TimestampUtc: nowUtc,
            Source: PerceptionSourceKind.Observer,
            Category: severity == ObserverSeverity.Error ? "observer_error" : "observer_warning",
            DedupKey: $"observer:{ComputeShortHash(title + "|" + summary)}",
            Priority: priority,
            Title: title,
            Summary: summary,
            Metadata: new Dictionary<string, string>
            {
                ["severity"] = severity.ToString().ToLowerInvariant(),
                ["trigger"] = SanitizeToken(triggerSource)
            });

        NotificationDispatchResult result = await PublishAsync(
            evt,
            bypassGrouping: isManual || priority >= PerceptionPriority.High,
            allowWindowsOverride: observerAllowsWindows,
            allowAgentLinkOverride: observerAllowsAgentLink,
            agentLinkKindOverride: ObserverDefaults.AgentLinkReportKind,
            triggerSource: $"observer_{SanitizeToken(triggerSource)}",
            cancellationToken: cancellationToken).ConfigureAwait(false);

        return (result.WindowsNotified, result.AgentLinkNotified);
    }

    /// <summary>
    /// Runs one perception cycle: samples ONLY enabled sources (when master is enabled),
    /// checks due reminders, checks morning briefing, and flushes pending grouped events.
    /// </summary>
    public async Task<int> PollOnceAsync(
        string triggerSource = "scheduled",
        bool pollSensors = true,
        CancellationToken cancellationToken = default)
    {
        if (IsKillSwitchActive())
        {
            _auditSink?.RecordPerceptionAudit("poll", SanitizeToken(triggerSource), "BlockedKillSwitch", 0, false, false, "KillSwitchActive");
            return 0;
        }

        int published = 0;
        PerceptionSettings settings = _store.LoadSettings();

        if (pollSensors && settings.Enabled && settings.EnabledSensorCount > 0)
        {
            IReadOnlyList<string> allowedFolders = _allowedFoldersProvider();
            NotificationBudgetState state = _store.LoadState();
            IReadOnlyDictionary<string, double> baselines = state.FolderSizeBaselinesMb ?? new Dictionary<string, double>();
            Dictionary<string, double>? updatedBaselines = null;

            foreach (PerceptionSourceDescriptor desc in PerceptionSourceCatalog.All)
            {
                if (!settings.IsSourceEnabled(desc.Kind) || IsKillSwitchActive())
                {
                    continue;
                }

                try
                {
                    using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _killSwitch.Token);
                    PerceptionProbeReading reading = await _probe.SampleAsync(desc.Kind, settings, allowedFolders, baselines, linkedCts.Token).ConfigureAwait(false);

                    if (reading.FolderBaselineUpdates is { Count: > 0 })
                    {
                        updatedBaselines ??= new Dictionary<string, double>(baselines, StringComparer.Ordinal);
                        foreach (KeyValuePair<string, double> kv in reading.FolderBaselineUpdates)
                        {
                            updatedBaselines[kv.Key] = kv.Value;
                        }
                    }

                    foreach (PerceptionEvent candidate in reading.CandidateEvents)
                    {
                        await PublishAsync(candidate, triggerSource: triggerSource, cancellationToken: linkedCts.Token).ConfigureAwait(false);
                        published++;
                    }
                }
                catch (OperationCanceledException) when (IsKillSwitchActive())
                {
                    break;
                }
                catch
                {
                    _auditSink?.RecordPerceptionAudit("probe_error", desc.Kind.ToString(), "Failed", 0, false, false, "ProbeSampleFailed");
                }
            }

            if (updatedBaselines is not null)
            {
                await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    NotificationBudgetState current = _store.LoadState();
                    _store.SaveState(current with { FolderSizeBaselinesMb = updatedBaselines });
                }
                finally
                {
                    _gate.Release();
                }
            }
        }

        published += await CheckDueRemindersAsync(cancellationToken).ConfigureAwait(false);
        await CheckMorningBriefingAsync(cancellationToken).ConfigureAwait(false);
        await FlushPendingAsync(force: false, cancellationToken).ConfigureAwait(false);
        return published;
    }

    public async Task<NotificationDispatchResult> FlushPendingAsync(bool force = false, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (IsKillSwitchActive())
            {
                return new NotificationDispatchResult(NotificationDispatchDecision.BlockedKillSwitch, 0, false, false, "KillSwitchActive");
            }

            PerceptionSettings settings = _store.LoadSettings();
            NotificationBudgetState state = _store.LoadState();
            DateTimeOffset nowUtc = _timeProvider.GetUtcNow();
            BudgetEvaluationOutcome outcome = NotificationBudgetEngine.TryFlushPending(settings, state, nowUtc, _timeProvider.LocalTimeZone, force);
            _store.SaveState(outcome.NextState);

            if (outcome.Decision != NotificationDispatchDecision.DeliverNow || outcome.EventsToDeliver.Count == 0)
            {
                return new NotificationDispatchResult(outcome.Decision, 0, false, false, outcome.Reason);
            }

            (string title, string summary, bool isError) = NotificationBudgetEngine.FormatBatchForNotification(outcome.EventsToDeliver);
            (bool win, bool al) = await DeliverAsync(
                title,
                summary,
                PerceptionDefaults.AgentLinkAlertKind,
                isError ? "error" : "info",
                "perception_group",
                settings.NotifyWindows,
                settings.NotifyAgentLink,
                cancellationToken).ConfigureAwait(false);

            var result = new NotificationDispatchResult(NotificationDispatchDecision.DeliverNow, outcome.EventsToDeliver.Count, win, al, outcome.Reason);
            _auditSink?.RecordPerceptionAudit("flush", "bus", result.Decision.ToString(), result.EventCount, win, al, outcome.Reason);
            NotificationDispatched?.Invoke(this, result);
            return result;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// On-demand, read-only "what would Grail see right now" preview.
    /// Does NOT save events, does NOT update baselines, and does NOT send notifications.
    /// </summary>
    public async Task<PerceptionPreviewSnapshot> GetPreviewAsync(CancellationToken cancellationToken = default)
    {
        DateTimeOffset nowUtc = _timeProvider.GetUtcNow();
        PerceptionSettings settings = _store.LoadSettings();
        NotificationBudgetState state = _store.LoadState();
        IReadOnlyList<string> allowedFolders = _allowedFoldersProvider();
        IReadOnlyDictionary<string, double> baselines = state.FolderSizeBaselinesMb ?? new Dictionary<string, double>();
        bool quietNow = NotificationBudgetEngine.IsQuietHours(nowUtc, _timeProvider.LocalTimeZone, settings);
        int pendingReminders = _store.LoadReminders().Count(r => !r.IsCompleted);
        string today = NotificationBudgetEngine.GetLocalDateKey(nowUtc, _timeProvider.LocalTimeZone);
        int sentToday = string.Equals(state.LocalDate, today, StringComparison.Ordinal) ? state.SentTodayCount : 0;

        var items = new List<PerceptionPreviewItem>();
        bool killActive = IsKillSwitchActive();

        foreach (PerceptionSourceDescriptor desc in PerceptionSourceCatalog.All)
        {
            bool isEnabled = settings.Enabled && settings.IsSourceEnabled(desc.Kind);
            if (killActive)
            {
                items.Add(new PerceptionPreviewItem(desc.Kind, desc.DisplayName, isEnabled, false, "blocked", "Stop di emergenza attivo: nessuna lettura eseguita.", nowUtc));
                continue;
            }

            try
            {
                PerceptionProbeReading reading = await _probe.SampleAsync(desc.Kind, settings, allowedFolders, baselines, cancellationToken).ConfigureAwait(false);
                string safeText = SanitizeText(reading.Summary, PerceptionDefaults.MaxSummaryLength);
                if (!isEnabled)
                {
                    safeText += " (Attualmente spenta: anteprima locale, nulla viene salvato.)";
                }

                items.Add(new PerceptionPreviewItem(desc.Kind, desc.DisplayName, isEnabled, reading.IsAvailable, reading.Status, safeText, nowUtc));
            }
            catch
            {
                items.Add(new PerceptionPreviewItem(desc.Kind, desc.DisplayName, isEnabled, false, "error", "Lettura non riuscita.", nowUtc));
            }
        }

        _auditSink?.RecordPerceptionAudit("preview", "ui", "ok", items.Count, false, false, $"EnabledSensors={settings.EnabledSensorCount}");
        return new PerceptionPreviewSnapshot(nowUtc, items, pendingReminders, sentToday, settings.DailyBudget, quietNow);
    }

    public ReminderChatResult TryHandleReminderInChat(string? userMessage)
    {
        DateTimeOffset nowUtc = _timeProvider.GetUtcNow();
        ReminderParseResult parsed = ReminderParser.TryParse(userMessage, nowUtc, _timeProvider.LocalTimeZone);
        if (!parsed.Matched)
        {
            return new ReminderChatResult(Matched: false, Saved: false, RefusedForSecret: false);
        }

        if (MemorySecretGuard.ContainsSecret(parsed.Title, GetExtraSecrets()))
        {
            _auditSink?.RecordPerceptionAudit("reminder_refused", "chat", "SecretDetected", 0, false, false, "SecretBlocked");
            return new ReminderChatResult(
                Matched: true,
                Saved: false,
                RefusedForSecret: true,
                UserReply: "Per sicurezza non salvo password, chiavi API, token o dati sensibili nei promemoria.");
        }

        ReminderItem saved = AddReminder(parsed.Title, parsed.DueUtc, source: "chat");
        DateTimeOffset localDue = TimeZoneInfo.ConvertTime(saved.DueUtc, _timeProvider.LocalTimeZone);
        string whenText = localDue.ToString("dd/MM/yyyy 'alle' HH:mm", CultureInfo.InvariantCulture);
        string note = parsed.HasExplicitTime ? string.Empty : " (non hai indicato un orario, ho impostato tra 1 ora)";
        return new ReminderChatResult(
            Matched: true,
            Saved: true,
            RefusedForSecret: false,
            Reminder: saved,
            UserReply: $"Promemoria salvato per il **{whenText}**{note}: *{saved.Title}*.\nPuoi vederlo o eliminarlo in **Impostazioni → 12. Percezione e avvisi**.");
    }

    public ReminderItem AddReminder(string title, DateTimeOffset dueUtc, string source = "ui")
    {
        string safeTitle = SanitizeText(title, PerceptionDefaults.MaxReminderTitleLength);
        if (string.IsNullOrWhiteSpace(safeTitle))
        {
            throw new ArgumentException("Il testo del promemoria non può essere vuoto.", nameof(title));
        }

        if (MemorySecretGuard.ContainsSecret(safeTitle, GetExtraSecrets()))
        {
            throw new InvalidOperationException("Per sicurezza non salvo dati sensibili nei promemoria.");
        }

        var item = new ReminderItem(
            Id: Guid.NewGuid().ToString("N")[..12],
            Title: safeTitle,
            DueUtc: dueUtc,
            CreatedUtc: _timeProvider.GetUtcNow(),
            IsCompleted: false,
            NotifiedUtc: null,
            Source: SanitizeToken(source));

        var list = _store.LoadReminders().ToList();
        list.Add(item);
        _store.SaveReminders(list);
        _auditSink?.RecordPerceptionAudit("reminder_created", SanitizeToken(source), "ok", list.Count, false, false, "ReminderSaved");
        RefreshSchedule();
        return item;
    }

    public bool CompleteReminder(string id)
    {
        var list = _store.LoadReminders().ToList();
        int idx = list.FindIndex(r => string.Equals(r.Id, id, StringComparison.Ordinal));
        if (idx < 0)
        {
            return false;
        }

        list[idx] = list[idx] with { IsCompleted = true };
        _store.SaveReminders(list);
        _auditSink?.RecordPerceptionAudit("reminder_completed", "ui", "ok", 1, false, false, "Completed");
        return true;
    }

    public bool DeleteReminder(string id)
    {
        var list = _store.LoadReminders().ToList();
        int removed = list.RemoveAll(r => string.Equals(r.Id, id, StringComparison.Ordinal));
        if (removed > 0)
        {
            _store.SaveReminders(list);
            _auditSink?.RecordPerceptionAudit("reminder_deleted", "ui", "ok", removed, false, false, "Deleted");
        }

        return removed > 0;
    }

    public async Task<int> CheckDueRemindersAsync(CancellationToken cancellationToken = default)
    {
        if (IsKillSwitchActive())
        {
            return 0;
        }

        DateTimeOffset nowUtc = _timeProvider.GetUtcNow();
        var list = _store.LoadReminders().ToList();
        int fired = 0;
        bool changed = false;

        for (int i = 0; i < list.Count; i++)
        {
            ReminderItem r = list[i];
            if (r.IsCompleted || r.NotifiedUtc.HasValue || r.DueUtc > nowUtc)
            {
                continue;
            }

            var evt = new PerceptionEvent(
                EventId: Guid.NewGuid().ToString("N")[..12],
                TimestampUtc: nowUtc,
                Source: PerceptionSourceKind.Reminder,
                Category: "reminder_due",
                DedupKey: $"reminder:{r.Id}",
                Priority: PerceptionPriority.High,
                Title: "Promemoria Grail",
                Summary: r.Title,
                Metadata: new Dictionary<string, string> { ["reminder_id"] = r.Id });

            NotificationDispatchResult dispatch = await PublishAsync(
                evt,
                bypassGrouping: true,
                triggerSource: "reminder",
                cancellationToken: cancellationToken).ConfigureAwait(false);

            if (dispatch.Decision == NotificationDispatchDecision.DeliverNow ||
                dispatch.Decision == NotificationDispatchDecision.SuppressedBudgetExhausted)
            {
                list[i] = r with { NotifiedUtc = nowUtc };
                changed = true;
                fired++;
            }
        }

        if (changed)
        {
            _store.SaveReminders(list);
        }

        return fired;
    }

    public async Task<BriefingSnapshot> GenerateBriefingAsync(bool sendNotifications = true, CancellationToken cancellationToken = default)
    {
        DateTimeOffset nowUtc = _timeProvider.GetUtcNow();
        DateTimeOffset localNow = TimeZoneInfo.ConvertTime(nowUtc, _timeProvider.LocalTimeZone);
        PerceptionSettings settings = _store.LoadSettings();
        var sections = new List<string>();

        // 1. Reminders due today or overdue
        DateTimeOffset endOfTodayUtc = new DateTimeOffset(localNow.Year, localNow.Month, localNow.Day, 23, 59, 59, localNow.Offset).ToUniversalTime();
        var dueReminders = _store.LoadReminders()
            .Where(r => !r.IsCompleted && r.DueUtc <= endOfTodayUtc)
            .OrderBy(r => r.DueUtc)
            .ToList();

        if (dueReminders.Count > 0)
        {
            string items = string.Join("; ", dueReminders.Take(5).Select(r =>
            {
                DateTimeOffset l = TimeZoneInfo.ConvertTime(r.DueUtc, _timeProvider.LocalTimeZone);
                return $"{l:HH:mm} {r.Title}";
            }));
            sections.Add($"Promemoria di oggi ({dueReminders.Count}): {items}");
        }
        else
        {
            sections.Add("Promemoria di oggi: nessuno in scadenza.");
        }

        // 2. Last observer summary (if available)
        string? observerSummary = _observerSummaryProvider?.Invoke();
        if (!string.IsNullOrWhiteSpace(observerSummary))
        {
            sections.Add($"Salute PC: {SanitizeText(observerSummary, 160)}");
        }

        // 3. Enabled perception sources (metadata-only)
        if (settings.Enabled && settings.EnabledSensorCount > 0 && !IsKillSwitchActive())
        {
            IReadOnlyList<string> allowedFolders = _allowedFoldersProvider();
            IReadOnlyDictionary<string, double> baselines = _store.LoadState().FolderSizeBaselinesMb ?? new Dictionary<string, double>();
            foreach (PerceptionSourceDescriptor desc in PerceptionSourceCatalog.All)
            {
                if (!settings.IsSourceEnabled(desc.Kind))
                {
                    continue;
                }

                try
                {
                    PerceptionProbeReading reading = await _probe.SampleAsync(desc.Kind, settings, allowedFolders, baselines, cancellationToken).ConfigureAwait(false);
                    if (reading.IsAvailable)
                    {
                        sections.Add($"{desc.DisplayName}: {SanitizeText(reading.Summary, 140)}");
                    }
                }
                catch
                {
                    // Skip unavailable source in briefing.
                }
            }
        }

        string title = $"Briefing Grail · {localNow:dd/MM/yyyy}";
        string summary = SanitizeText(string.Join(" | ", sections), AgentLinkOutboundGuard.MaxSummaryOrBodyLength);

        bool win = false;
        bool al = false;

        if (sendNotifications && !IsKillSwitchActive())
        {
            // AgentLink briefing forwarding is strictly opt-in via SendBriefingToAgentLink.
            (win, al) = await DeliverAsync(
                title,
                summary,
                PerceptionDefaults.AgentLinkBriefingKind,
                "info",
                "briefing",
                settings.NotifyWindows,
                settings.SendBriefingToAgentLink,
                cancellationToken).ConfigureAwait(false);
        }

        _auditSink?.RecordPerceptionAudit("briefing", "briefing", "ok", sections.Count, win, al, $"Sections={sections.Count}");
        return new BriefingSnapshot(nowUtc, title, summary, sections, win, al);
    }

    public string ExportDataJson()
    {
        string json = _store.ExportMetadataJson(_timeProvider.GetUtcNow());
        _auditSink?.RecordPerceptionAudit("export", "ui", "ok", 1, false, false, $"Bytes={json.Length}");
        return json;
    }

    public int ClearData(bool includeReminders = false)
    {
        int removed = _store.ClearData(includeReminders);
        _auditSink?.RecordPerceptionAudit("clear_data", "ui", "ok", removed, false, false, $"IncludeReminders={includeReminders}");
        return removed;
    }

    private async Task CheckMorningBriefingAsync(CancellationToken cancellationToken)
    {
        PerceptionSettings settings = _store.LoadSettings();
        if (!settings.BriefingEnabled || IsKillSwitchActive())
        {
            return;
        }

        DateTimeOffset nowUtc = _timeProvider.GetUtcNow();
        DateTimeOffset localNow = TimeZoneInfo.ConvertTime(nowUtc, _timeProvider.LocalTimeZone);
        int currentMinutes = localNow.Hour * 60 + localNow.Minute;
        int targetMinutes = settings.BriefingHour * 60 + settings.BriefingMinute;
        if (currentMinutes < targetMinutes)
        {
            return;
        }

        string today = NotificationBudgetEngine.GetLocalDateKey(nowUtc, _timeProvider.LocalTimeZone);
        NotificationBudgetState state = _store.LoadState();
        if (string.Equals(state.LastBriefingLocalDate, today, StringComparison.Ordinal))
        {
            return;
        }

        await GenerateBriefingAsync(sendNotifications: true, cancellationToken).ConfigureAwait(false);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            NotificationBudgetState updated = _store.LoadState();
            _store.SaveState(updated with { LastBriefingLocalDate = today });
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<NotificationDispatchResult> PublishLockedAsync(
        PerceptionEvent rawEvent,
        bool bypassGrouping,
        bool? allowWindowsOverride,
        bool? allowAgentLinkOverride,
        string? agentLinkKindOverride,
        string triggerSource,
        CancellationToken cancellationToken)
    {
        if (IsKillSwitchActive())
        {
            var blocked = new NotificationDispatchResult(NotificationDispatchDecision.BlockedKillSwitch, 0, false, false, "KillSwitchActive");
            _auditSink?.RecordPerceptionAudit("publish", rawEvent.Source.ToString(), blocked.Decision.ToString(), 0, false, false, "KillSwitchActive");
            return blocked;
        }

        PerceptionEvent safeEvent = SanitizeEvent(rawEvent);
        _store.AppendEvent(safeEvent);
        EventPublished?.Invoke(this, safeEvent);

        PerceptionSettings settings = _store.LoadSettings();
        NotificationBudgetState state = _store.LoadState();
        DateTimeOffset nowUtc = _timeProvider.GetUtcNow();

        BudgetEvaluationOutcome eval = NotificationBudgetEngine.Evaluate(
            safeEvent,
            settings,
            state,
            nowUtc,
            _timeProvider.LocalTimeZone,
            bypassGrouping);

        _store.SaveState(eval.NextState);

        bool win = false;
        bool al = false;

        if (eval.Decision == NotificationDispatchDecision.DeliverNow && eval.EventsToDeliver.Count > 0)
        {
            (string title, string summary, bool isError) = NotificationBudgetEngine.FormatBatchForNotification(eval.EventsToDeliver);
            bool allowWin = allowWindowsOverride ?? settings.NotifyWindows;
            bool allowAl = allowAgentLinkOverride ?? settings.NotifyAgentLink;
            string kind = string.IsNullOrWhiteSpace(agentLinkKindOverride)
                ? PerceptionDefaults.AgentLinkAlertKind
                : agentLinkKindOverride;
            string severity = safeEvent.Priority >= PerceptionPriority.Critical ? "error"
                : safeEvent.Priority == PerceptionPriority.High ? "warning"
                : "info";

            (win, al) = await DeliverAsync(title, summary, kind, severity, triggerSource, allowWin, allowAl, cancellationToken).ConfigureAwait(false);
        }

        var result = new NotificationDispatchResult(eval.Decision, eval.EventsToDeliver.Count, win, al, eval.Reason);
        _auditSink?.RecordPerceptionAudit("publish", safeEvent.Source.ToString(), eval.Decision.ToString(), eval.EventsToDeliver.Count, win, al, $"{safeEvent.Category}:{eval.Reason}");
        if (eval.Decision == NotificationDispatchDecision.DeliverNow)
        {
            NotificationDispatched?.Invoke(this, result);
        }

        return result;
    }

    private async Task<(bool WindowsNotified, bool AgentLinkNotified)> DeliverAsync(
        string title,
        string summary,
        string kind,
        string severity,
        string triggerSource,
        bool allowWindows,
        bool allowAgentLink,
        CancellationToken cancellationToken)
    {
        bool win = false;
        bool al = false;

        if (IsKillSwitchActive())
        {
            return (false, false);
        }

        if (allowWindows && _windowsNotifier is not null)
        {
            try
            {
                bool isError = string.Equals(severity, "error", StringComparison.OrdinalIgnoreCase);
                _windowsNotifier.ShowNotification(title, summary, isError);
                win = true;
            }
            catch
            {
                // Local notification failure must never crash the host.
            }
        }

        if (allowAgentLink && _agentLinkSender is not null && !IsKillSwitchActive())
        {
            OutboundGuardResult guard = AgentLinkOutboundGuard.ValidateNoSecretsOrCleartext([title, summary], GetExtraSecrets());
            if (guard.IsAllowed)
            {
                try
                {
                    using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _killSwitch.Token);
                    al = await _agentLinkSender(title, summary, kind, severity, triggerSource, linkedCts.Token).ConfigureAwait(false);
                }
                catch
                {
                    // AgentLink failure is audited by the bridge.
                }
            }
            else
            {
                _auditSink?.RecordPerceptionAudit("agentlink_blocked", kind, "OutboundGuardBlocked", 0, win, false, guard.ReasonCode ?? "Blocked");
            }
        }

        return (win, al);
    }

    private PerceptionEvent SanitizeEvent(PerceptionEvent evt)
    {
        Dictionary<string, string>? safeMeta = null;
        if (evt.Metadata is { Count: > 0 })
        {
            safeMeta = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, string> kv in evt.Metadata.Take(12))
            {
                string k = SanitizeToken(kv.Key);
                string v = SanitizeText(kv.Value, 80);
                safeMeta[k] = v;
            }
        }

        return evt with
        {
            EventId = string.IsNullOrWhiteSpace(evt.EventId) ? Guid.NewGuid().ToString("N")[..12] : SanitizeToken(evt.EventId),
            Category = SanitizeToken(evt.Category),
            DedupKey = SanitizeText(evt.DedupKey, 100),
            Title = SanitizeText(evt.Title, PerceptionDefaults.MaxTitleLength),
            Summary = SanitizeText(evt.Summary, PerceptionDefaults.MaxSummaryLength),
            Metadata = safeMeta
        };
    }

    private string SanitizeText(string? input, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return string.Empty;
        }

        string?[] extra = GetExtraSecrets().ToArray();
        string redacted = SecretRedactor.RedactMultiple(input.Replace('\r', ' ').Replace('\n', ' ').Trim(), extra);
        if (MemorySecretGuard.ContainsSecret(redacted, extra))
        {
            redacted = "[contenuto sensibile rimosso]";
        }

        return redacted.Length <= maxLength ? redacted : redacted[..(maxLength - 1)] + "…";
    }

    private IEnumerable<string?> GetExtraSecrets()
    {
        try
        {
            return _extraSecretsProvider?.Invoke() ?? [];
        }
        catch
        {
            return [];
        }
    }

    private bool IsKillSwitchActive() =>
        _killSwitch.IsEngaged || (_sharedKillSwitch?.IsEngaged() == true);

    private static string SanitizeToken(string? value)
    {
        string trimmed = (value ?? "unknown").Trim();
        if (string.IsNullOrEmpty(trimmed)) return "unknown";
        var sb = new StringBuilder(Math.Min(trimmed.Length, 40));
        foreach (char c in trimmed)
        {
            if (sb.Length >= 40) break;
            if (char.IsLetterOrDigit(c) || c is '_' or '-' or '.')
            {
                sb.Append(c);
            }
        }

        return sb.Length > 0 ? sb.ToString() : "unknown";
    }

    public static string ComputeShortHash(string input)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(input ?? string.Empty));
        return Convert.ToHexString(hash)[..16].ToLowerInvariant();
    }

    private async Task RunLoopAsync(CancellationToken cancellationToken)
    {
        DateTimeOffset lastSensorPollUtc = DateTimeOffset.MinValue;
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1), _timeProvider);
        try
        {
            while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
            {
                try
                {
                    DateTimeOffset nowUtc = _timeProvider.GetUtcNow();
                    PerceptionSettings settings = _store.LoadSettings();
                    bool pollSensors = settings.Enabled &&
                                       settings.EnabledSensorCount > 0 &&
                                       nowUtc - lastSensorPollUtc >= TimeSpan.FromMinutes(settings.PollIntervalMinutes);
                    if (pollSensors)
                    {
                        lastSensorPollUtc = nowUtc;
                    }

                    await PollOnceAsync("scheduled", pollSensors, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    break;
                }
                catch
                {
                    // Background perception loop must never crash the desktop host.
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown.
        }
    }

    private void CancelLoopLocked()
    {
        if (_loopCts is not null)
        {
            try { _loopCts.Cancel(); } catch { }
            _loopCts.Dispose();
            _loopCts = null;
        }
    }

    public async ValueTask DisposeAsync()
    {
        Task? pending;
        lock (_scheduleLock)
        {
            if (_disposed) return;
            _disposed = true;
            CancelLoopLocked();
            pending = _loopTask;
        }

        if (pending is not null)
        {
            try { await pending.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); } catch { }
        }

        _gate.Dispose();
    }
}
