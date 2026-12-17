using System.Globalization;
using System.Text.RegularExpressions;

namespace Grail.Core.Perception;

public sealed record ReminderParseResult(
    bool Matched,
    string Title,
    DateTimeOffset DueUtc,
    bool HasExplicitTime);

/// <summary>
/// Deterministic zero-LLM parser for Italian/English chat reminder phrases ("ricordami...", "remind me...").
/// Distinct from Task 32 "ricordati..." long-term memory facts.
/// </summary>
public static partial class ReminderParser
{
    [GeneratedRegex(@"^\s*(?:per\s+favore\s+)?(?:ricordami|remind\s+me)(?:\s*[:,\-]\s*|\s+)(?<body>.+)$", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex PrefixRegex();

    [GeneratedRegex(@"^(?:(?:di|che)\s+)?(?:tra|fra|in)\s+(?<num>\d{1,4})\s*(?<unit>minut[oi]|min|ore|ora|h|giorn[oi]|gg)(?:\s*[:,\-]\s*|\s+)(?<rest>.+)$", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex RelativeRegex();

    [GeneratedRegex(@"^(?<day>domani|oggi|tomorrow|today)(?:\s+(?:alle|at)\s+(?<hh>\d{1,2})(?::(?<mm>\d{2}))?)?(?:\s*[:,\-]\s*|\s+)(?<rest>.+)$", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex DayWordRegex();

    [GeneratedRegex(@"^(?:il|on)\s+(?<dd>\d{1,2})/(?<mo>\d{1,2})(?:/(?<yy>\d{4}))?(?:\s+(?:alle|at)\s+(?<hh>\d{1,2})(?::(?<mm>\d{2}))?)?(?:\s*[:,\-]\s*|\s+)(?<rest>.+)$", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex ExplicitDateRegex();

    [GeneratedRegex(@"^(?:alle|at)\s+(?<hh>\d{1,2})(?::(?<mm>\d{2}))?(?:\s*[:,\-]\s*|\s+)(?<rest>.+)$", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex TimeOnlyRegex();

    [GeneratedRegex(@"^(?:di|che|to)\s+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LeadingPrepositionRegex();

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex WhitespaceRegex();

    public static ReminderParseResult TryParse(string? userMessage, DateTimeOffset nowUtc, TimeZoneInfo timeZone)
    {
        if (string.IsNullOrWhiteSpace(userMessage))
        {
            return new ReminderParseResult(false, string.Empty, default, false);
        }

        Match prefix = PrefixRegex().Match(userMessage);
        if (!prefix.Success)
        {
            return new ReminderParseResult(false, string.Empty, default, false);
        }

        string body = WhitespaceRegex().Replace(prefix.Groups["body"].Value.Trim(), " ");
        if (body.Length < 2)
        {
            return new ReminderParseResult(false, string.Empty, default, false);
        }

        DateTimeOffset localNow = TimeZoneInfo.ConvertTime(nowUtc, timeZone);

        // 1. "tra/fra N minuti/ore/giorni ..."
        Match rel = RelativeRegex().Match(body);
        if (rel.Success && int.TryParse(rel.Groups["num"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int num) && num > 0)
        {
            string unit = rel.Groups["unit"].Value.ToLowerInvariant();
            TimeSpan delta = unit.StartsWith("min", StringComparison.Ordinal)
                ? TimeSpan.FromMinutes(Math.Min(num, 10_080))
                : unit.StartsWith('o') || unit == "h"
                    ? TimeSpan.FromHours(Math.Min(num, 720))
                    : TimeSpan.FromDays(Math.Min(num, 365));

            string title = CleanTitle(rel.Groups["rest"].Value);
            if (!string.IsNullOrEmpty(title))
            {
                return new ReminderParseResult(true, title, nowUtc.Add(delta), HasExplicitTime: true);
            }
        }

        // 2. "domani / oggi [alle HH[:mm]] ..."
        Match day = DayWordRegex().Match(body);
        if (day.Success)
        {
            string word = day.Groups["day"].Value.ToLowerInvariant();
            int dayOffset = word is "domani" or "tomorrow" ? 1 : 0;
            int hh = 9;
            int mm = 0;
            if (day.Groups["hh"].Success && TryParseHourMinute(day.Groups["hh"].Value, day.Groups["mm"].Value, out int parsedH, out int parsedM))
            {
                hh = parsedH;
                mm = parsedM;
            }
            else if (dayOffset == 0)
            {
                // "oggi <testo>" without hour -> +1 hour from now (capped within today if possible)
                DateTimeOffset fallback = nowUtc.AddHours(1);
                string fallbackTitle = CleanTitle(day.Groups["rest"].Value);
                if (!string.IsNullOrEmpty(fallbackTitle))
                {
                    return new ReminderParseResult(true, fallbackTitle, fallback, HasExplicitTime: false);
                }
            }

            DateTime targetLocal = new(localNow.Year, localNow.Month, localNow.Day, hh, mm, 0, DateTimeKind.Unspecified);
            targetLocal = targetLocal.AddDays(dayOffset);
            DateTimeOffset dueUtc = ToUtc(targetLocal, timeZone);
            string title = CleanTitle(day.Groups["rest"].Value);
            if (!string.IsNullOrEmpty(title))
            {
                return new ReminderParseResult(true, title, dueUtc, HasExplicitTime: true);
            }
        }

        // 3. "il DD/MM[/YYYY] [alle HH[:mm]] ..."
        Match date = ExplicitDateRegex().Match(body);
        if (date.Success &&
            int.TryParse(date.Groups["dd"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int dd) &&
            int.TryParse(date.Groups["mo"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int mo))
        {
            int yy = date.Groups["yy"].Success && int.TryParse(date.Groups["yy"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsedY)
                ? parsedY
                : localNow.Year;
            int hh = 9;
            int mm = 0;
            if (date.Groups["hh"].Success && TryParseHourMinute(date.Groups["hh"].Value, date.Groups["mm"].Value, out int parsedH, out int parsedM))
            {
                hh = parsedH;
                mm = parsedM;
            }

            if (mo is >= 1 and <= 12 && dd >= 1 && dd <= DateTime.DaysInMonth(Math.Clamp(yy, 2000, 2100), mo))
            {
                var targetLocal = new DateTime(yy, mo, dd, hh, mm, 0, DateTimeKind.Unspecified);
                if (!date.Groups["yy"].Success && ToUtc(targetLocal, timeZone) <= nowUtc)
                {
                    targetLocal = targetLocal.AddYears(1);
                }

                string title = CleanTitle(date.Groups["rest"].Value);
                if (!string.IsNullOrEmpty(title))
                {
                    return new ReminderParseResult(true, title, ToUtc(targetLocal, timeZone), HasExplicitTime: true);
                }
            }
        }

        // 4. "alle HH[:mm] ..."
        Match time = TimeOnlyRegex().Match(body);
        if (time.Success && TryParseHourMinute(time.Groups["hh"].Value, time.Groups["mm"].Value, out int th, out int tm))
        {
            var targetLocal = new DateTime(localNow.Year, localNow.Month, localNow.Day, th, tm, 0, DateTimeKind.Unspecified);
            DateTimeOffset dueUtc = ToUtc(targetLocal, timeZone);
            if (dueUtc <= nowUtc)
            {
                dueUtc = ToUtc(targetLocal.AddDays(1), timeZone);
            }

            string title = CleanTitle(time.Groups["rest"].Value);
            if (!string.IsNullOrEmpty(title))
            {
                return new ReminderParseResult(true, title, dueUtc, HasExplicitTime: true);
            }
        }

        // 5. Fallback: "ricordami di <testo>" -> +1 hour
        string defaultTitle = CleanTitle(body);
        if (string.IsNullOrEmpty(defaultTitle))
        {
            return new ReminderParseResult(false, string.Empty, default, false);
        }

        return new ReminderParseResult(true, defaultTitle, nowUtc.AddHours(1), HasExplicitTime: false);
    }

    private static bool TryParseHourMinute(string hhText, string mmText, out int hh, out int mm)
    {
        hh = 0;
        mm = 0;
        if (!int.TryParse(hhText, NumberStyles.Integer, CultureInfo.InvariantCulture, out hh) || hh is < 0 or > 23)
        {
            return false;
        }

        if (string.IsNullOrEmpty(mmText))
        {
            return true;
        }

        return int.TryParse(mmText, NumberStyles.Integer, CultureInfo.InvariantCulture, out mm) && mm is >= 0 and <= 59;
    }

    private static DateTimeOffset ToUtc(DateTime unspecifiedLocal, TimeZoneInfo tz)
    {
        DateTime local = DateTime.SpecifyKind(unspecifiedLocal, DateTimeKind.Unspecified);
        if (tz.IsInvalidTime(local))
        {
            local = local.AddHours(1);
        }

        TimeSpan offset = tz.GetUtcOffset(local);
        return new DateTimeOffset(local, offset).ToUniversalTime();
    }

    private static string CleanTitle(string raw)
    {
        string cleaned = LeadingPrepositionRegex().Replace(raw.Trim(), string.Empty).Trim();
        cleaned = cleaned.TrimEnd('.', ';', '!');
        if (cleaned.Length > PerceptionDefaults.MaxReminderTitleLength)
        {
            cleaned = cleaned[..(PerceptionDefaults.MaxReminderTitleLength - 1)] + "…";
        }

        return cleaned;
    }
}

