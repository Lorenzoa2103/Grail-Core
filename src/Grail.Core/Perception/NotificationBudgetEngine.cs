using System.Globalization;

namespace Grail.Core.Perception;

public sealed record BudgetEvaluationOutcome(
    NotificationDispatchDecision Decision,
    NotificationBudgetState NextState,
    IReadOnlyList<PerceptionEvent> EventsToDeliver,
    string Reason);

/// <summary>
/// Pure deterministic evaluator for notification budgets, quiet hours, deduplication,
/// priority handling, and grouping.
/// </summary>
public static class NotificationBudgetEngine
{
    public static bool IsQuietHours(DateTimeOffset nowUtc, TimeZoneInfo timeZone, PerceptionSettings settings)
    {
        if (!settings.QuietHoursEnabled)
        {
            return false;
        }

        int startMinutes = settings.QuietStartHour * 60 + settings.QuietStartMinute;
        int endMinutes = settings.QuietEndHour * 60 + settings.QuietEndMinute;
        if (startMinutes == endMinutes)
        {
            return false;
        }

        DateTimeOffset local = TimeZoneInfo.ConvertTime(nowUtc, timeZone);
        int currentMinutes = local.Hour * 60 + local.Minute;

        return startMinutes < endMinutes
            ? currentMinutes >= startMinutes && currentMinutes < endMinutes
            : currentMinutes >= startMinutes || currentMinutes < endMinutes;
    }

    public static string GetLocalDateKey(DateTimeOffset nowUtc, TimeZoneInfo timeZone) =>
        TimeZoneInfo.ConvertTime(nowUtc, timeZone).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public static BudgetEvaluationOutcome Evaluate(
        PerceptionEvent evt,
        PerceptionSettings settings,
        NotificationBudgetState state,
        DateTimeOffset nowUtc,
        TimeZoneInfo timeZone,
        bool bypassGrouping = false)
    {
        ArgumentNullException.ThrowIfNull(evt);
        PerceptionSettings norm = (settings ?? PerceptionSettings.Default).Normalize();
        NotificationBudgetState working = RolloverAndPrune(state ?? NotificationBudgetState.Empty, norm, nowUtc, timeZone);

        // 1. Deduplication (never send duplicates within window)
        string dedupKey = string.IsNullOrWhiteSpace(evt.DedupKey)
            ? $"{evt.Source}:{evt.Category}"
            : evt.DedupKey.Trim();

        if (working.RecentDedupKeys!.TryGetValue(dedupKey, out DateTimeOffset lastSeen) &&
            nowUtc - lastSeen < TimeSpan.FromMinutes(norm.DedupWindowMinutes))
        {
            return new BudgetEvaluationOutcome(
                NotificationDispatchDecision.SuppressedDuplicate,
                working,
                [],
                "DuplicateWithinWindow");
        }

        // Also check already pending grouped queue to prevent duplicates waiting to flush.
        if (working.PendingGrouped!.Any(p => string.Equals(p.DedupKey, dedupKey, StringComparison.Ordinal)))
        {
            return new BudgetEvaluationOutcome(
                NotificationDispatchDecision.SuppressedDuplicate,
                working,
                [],
                "DuplicateAlreadyQueued");
        }

        // 2. Daily budget check
        if (working.SentTodayCount >= norm.DailyBudget)
        {
            working.RecentDedupKeys[dedupKey] = nowUtc;
            return new BudgetEvaluationOutcome(
                NotificationDispatchDecision.SuppressedBudgetExhausted,
                working,
                [],
                "DailyBudgetExhausted");
        }

        // 3. Quiet hours check
        bool inQuietHours = IsQuietHours(nowUtc, timeZone, norm);
        if (inQuietHours && !(evt.Priority == PerceptionPriority.Critical && norm.AllowCriticalInQuietHours))
        {
            EnqueueCapped(working.PendingGrouped!, evt);
            return new BudgetEvaluationOutcome(
                NotificationDispatchDecision.DeferredQuietHours,
                working,
                [],
                "QuietHoursActive");
        }

        // 4. Grouping for Low/Normal priority when enabled
        if (!bypassGrouping && norm.GroupingWindowMinutes > 0 && evt.Priority <= PerceptionPriority.Normal)
        {
            EnqueueCapped(working.PendingGrouped!, evt);
            bool reachedBatchThreshold = working.PendingGrouped!.Count >= PerceptionDefaults.GroupingFlushBatchThreshold;
            bool windowElapsed = working.LastGroupFlushUtc.HasValue &&
                nowUtc - working.LastGroupFlushUtc.Value >= TimeSpan.FromMinutes(norm.GroupingWindowMinutes);

            if (!reachedBatchThreshold && !windowElapsed)
            {
                if (!working.LastGroupFlushUtc.HasValue)
                {
                    working = working with { LastGroupFlushUtc = nowUtc };
                }

                return new BudgetEvaluationOutcome(
                    NotificationDispatchDecision.DeferredGrouping,
                    working,
                    [],
                    "QueuedForGrouping");
            }

            return FlushPendingInternal(working, norm, nowUtc, "GroupingBatchReady");
        }

        // 5. Immediate delivery (High/Critical or bypassGrouping or grouping disabled)
        working.RecentDedupKeys[dedupKey] = nowUtc;
        working = working with { SentTodayCount = working.SentTodayCount + 1 };
        return new BudgetEvaluationOutcome(
            NotificationDispatchDecision.DeliverNow,
            working,
            [evt],
            "Delivered");
    }

    public static BudgetEvaluationOutcome TryFlushPending(
        PerceptionSettings settings,
        NotificationBudgetState state,
        DateTimeOffset nowUtc,
        TimeZoneInfo timeZone,
        bool force = false)
    {
        PerceptionSettings norm = (settings ?? PerceptionSettings.Default).Normalize();
        NotificationBudgetState working = RolloverAndPrune(state ?? NotificationBudgetState.Empty, norm, nowUtc, timeZone);

        if (working.PendingGrouped!.Count == 0)
        {
            return new BudgetEvaluationOutcome(
                NotificationDispatchDecision.DeferredGrouping,
                working,
                [],
                "QueueEmpty");
        }

        if (!force && IsQuietHours(nowUtc, timeZone, norm))
        {
            return new BudgetEvaluationOutcome(
                NotificationDispatchDecision.DeferredQuietHours,
                working,
                [],
                "QuietHoursActive");
        }

        if (working.SentTodayCount >= norm.DailyBudget)
        {
            working.PendingGrouped.Clear();
            return new BudgetEvaluationOutcome(
                NotificationDispatchDecision.SuppressedBudgetExhausted,
                working,
                [],
                "DailyBudgetExhausted");
        }

        bool windowElapsed = !working.LastGroupFlushUtc.HasValue ||
            nowUtc - working.LastGroupFlushUtc.Value >= TimeSpan.FromMinutes(norm.GroupingWindowMinutes);
        bool reachedBatch = working.PendingGrouped.Count >= PerceptionDefaults.GroupingFlushBatchThreshold;

        if (!force && !windowElapsed && !reachedBatch)
        {
            return new BudgetEvaluationOutcome(
                NotificationDispatchDecision.DeferredGrouping,
                working,
                [],
                "GroupingWindowNotElapsed");
        }

        return FlushPendingInternal(working, norm, nowUtc, force ? "ForcedFlush" : "GroupingWindowElapsed");
    }

    public static (string Title, string Summary, bool IsError) FormatBatchForNotification(IReadOnlyList<PerceptionEvent> events)
    {
        if (events.Count == 0)
        {
            return ("Grail", string.Empty, false);
        }

        if (events.Count == 1)
        {
            PerceptionEvent single = events[0];
            return (single.Title, single.Summary, single.Priority >= PerceptionPriority.High);
        }

        var ordered = events.OrderByDescending(e => e.Priority).ThenByDescending(e => e.TimestampUtc).ToList();
        bool isError = ordered[0].Priority >= PerceptionPriority.Critical;
        string title = $"Grail · {ordered.Count} avvisi raggruppati";
        string summary = string.Join(" | ", ordered.Take(3).Select(e => e.Title));
        if (ordered.Count > 3)
        {
            summary += $" (+ altri {ordered.Count - 3})";
        }

        if (summary.Length > PerceptionDefaults.MaxSummaryLength)
        {
            summary = summary[..(PerceptionDefaults.MaxSummaryLength - 1)] + "…";
        }

        return (title, summary, isError);
    }

    private static BudgetEvaluationOutcome FlushPendingInternal(
        NotificationBudgetState working,
        PerceptionSettings norm,
        DateTimeOffset nowUtc,
        string reason)
    {
        var batch = working.PendingGrouped!
            .OrderByDescending(e => e.Priority)
            .ThenBy(e => e.TimestampUtc)
            .ToList();
        working.PendingGrouped!.Clear();

        foreach (PerceptionEvent item in batch)
        {
            string key = string.IsNullOrWhiteSpace(item.DedupKey) ? $"{item.Source}:{item.Category}" : item.DedupKey.Trim();
            working.RecentDedupKeys![key] = nowUtc;
        }

        working = working with
        {
            SentTodayCount = Math.Min(norm.DailyBudget, working.SentTodayCount + 1),
            LastGroupFlushUtc = nowUtc
        };

        return new BudgetEvaluationOutcome(
            NotificationDispatchDecision.DeliverNow,
            working,
            batch,
            reason);
    }

    private static NotificationBudgetState RolloverAndPrune(
        NotificationBudgetState state,
        PerceptionSettings settings,
        DateTimeOffset nowUtc,
        TimeZoneInfo timeZone)
    {
        string today = GetLocalDateKey(nowUtc, timeZone);
        bool isNewDay = !string.Equals(state.LocalDate, today, StringComparison.Ordinal);

        var dedup = new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal);
        TimeSpan window = TimeSpan.FromMinutes(settings.DedupWindowMinutes);
        if (state.RecentDedupKeys is not null)
        {
            foreach (KeyValuePair<string, DateTimeOffset> kv in state.RecentDedupKeys)
            {
                if (nowUtc - kv.Value < window)
                {
                    dedup[kv.Key] = kv.Value;
                }
            }
        }

        return state with
        {
            LocalDate = today,
            SentTodayCount = isNewDay ? 0 : Math.Max(0, state.SentTodayCount),
            RecentDedupKeys = dedup,
            PendingGrouped = state.PendingGrouped is null ? [] : [.. state.PendingGrouped],
            FolderSizeBaselinesMb = state.FolderSizeBaselinesMb is null
                ? new Dictionary<string, double>(StringComparer.Ordinal)
                : new Dictionary<string, double>(state.FolderSizeBaselinesMb, StringComparer.Ordinal)
        };
    }

    private static void EnqueueCapped(List<PerceptionEvent> queue, PerceptionEvent evt)
    {
        if (queue.Count >= 50)
        {
            queue.RemoveAt(0);
        }

        queue.Add(evt);
    }
}
