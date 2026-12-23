using System.Globalization;

namespace SyncBridge.Core;

/// <summary>Works out when a timed schedule should next run. All times are local.</summary>
public static class ScheduleCalc
{
    static readonly TimeSpan MissedGrace = TimeSpan.FromMinutes(2);

    public static TimeSpan ParseTime(string hhmm) =>
        TimeSpan.TryParseExact(hhmm, ["h\\:mm", "hh\\:mm"], CultureInfo.InvariantCulture, out var t) && t < TimeSpan.FromDays(1)
            ? t : TimeSpan.FromHours(2);

    public static TimeSpan Period(Schedule s)
    {
        int v = Math.Max(1, s.IntervalValue);
        var p = s.IntervalUnit == IntervalUnit.Hours ? TimeSpan.FromHours(v) : TimeSpan.FromMinutes(v);
        return p < TimeSpan.FromMinutes(1) ? TimeSpan.FromMinutes(1) : p;
    }

    /// <summary>The first scheduled time strictly after <paramref name="after"/>, or null for manual/no days.</summary>
    public static DateTime? NextAfter(Schedule s, DateTime after)
    {
        switch (s.Kind)
        {
            case ScheduleKind.Interval:
                return after + Period(s);
            case ScheduleKind.Daily:
            {
                var c = after.Date + ParseTime(s.TimeOfDay);
                return c > after ? c : c.AddDays(1);
            }
            case ScheduleKind.Weekly:
            {
                if (s.Days.Count == 0) return null;
                var t = ParseTime(s.TimeOfDay);
                for (int d = 0; d <= 7; d++)
                {
                    var c = after.Date.AddDays(d) + t;
                    if (c > after && s.Days.Contains(c.DayOfWeek)) return c;
                }
                return null;
            }
            default:
                return null;
        }
    }

    /// <summary>
    /// The next run time to act on, given the last run (or job creation). Can be in the past, which means
    /// "due now". If catch-up is off, a daily/weekly time that was missed is skipped.
    /// </summary>
    public static DateTime? NextRun(Schedule s, DateTime lastRunOrCreated, DateTime now)
    {
        var next = NextAfter(s, lastRunOrCreated);
        if (next == null) return null;
        if (!s.CatchUp && s.Kind is ScheduleKind.Daily or ScheduleKind.Weekly && next < now - MissedGrace)
            next = NextAfter(s, now - MissedGrace);
        return next;
    }

    public static bool IsDue(Schedule s, DateTime lastRunOrCreated, DateTime now) =>
        NextRun(s, lastRunOrCreated, now) is { } n && n <= now;

    public static string Describe(Schedule s)
    {
        var parts = new List<string>();
        switch (s.Kind)
        {
            case ScheduleKind.Interval:
                parts.Add($"Every {Math.Max(1, s.IntervalValue)} {(s.IntervalUnit == IntervalUnit.Hours ? "hour" : "minute")}{(s.IntervalValue == 1 ? "" : "s")}");
                break;
            case ScheduleKind.Daily:
                parts.Add($"Daily at {Fmt(s.TimeOfDay)}"); break;
            case ScheduleKind.Weekly:
                parts.Add($"{string.Join(", ", s.Days.OrderBy(d => ((int)d + 6) % 7).Select(d => d.ToString()[..3]))} at {Fmt(s.TimeOfDay)}"); break;
        }
        if (s.OnStartup) parts.Add("at startup");
        if (s.WhenAvailable) parts.Add("when connected");
        if (s.RealTime) parts.Add("on file changes");
        return parts.Count == 0 ? "Manual" : string.Join(", ", parts);
    }

    static string Fmt(string hhmm) => DateTime.Today.Add(ParseTime(hhmm)).ToString("h:mm tt", CultureInfo.InvariantCulture);
}
