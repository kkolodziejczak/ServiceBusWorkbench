using System.Diagnostics;

namespace ServiceBusWorkbench.Presentation.Investigation;

/// <summary>A period of enqueue times; both ends belong to it.</summary>
public sealed record TimeWindow
{
    public TimeWindow(DateTimeOffset start, DateTimeOffset end)
    {
        if (end < start) throw new ArgumentException("A time window cannot end before it starts.", nameof(end));
        Start = start;
        End = end;
    }

    public DateTimeOffset Start { get; }
    public DateTimeOffset End { get; }

    public bool Contains(DateTimeOffset instant) => instant >= Start && instant <= End;
}

/// <summary>A named period: the last hours up to now, or a whole day.</summary>
public sealed record TimeWindowPreset(string Label, TimeWindow Window);

/// <summary>The strip's axis: its ticks, and whether they are whole days, which show their date instead of 00:00.</summary>
public sealed record TimeAxis(IReadOnlyList<DateTimeOffset> Ticks, bool Dates);

/// <summary>The rules behind time windows: presets, the strip's bars and its axis.</summary>
public static class TimeWindows
{
    // Minutes up to a day, then whole days, so a strip over months still gets a few ticks.
    private static readonly TimeSpan[] TickSteps =
    [
        .. new[] { 1, 5, 15, 30, 60, 120, 180, 360, 720 }.Select(minutes => TimeSpan.FromMinutes(minutes)),
        .. new[] { 1, 2, 7, 14, 28, 91, 182, 364 }.Select(days => TimeSpan.FromDays(days))
    ];

    /// <param name="zone">The display zone, which decides where today and yesterday start.</param>
    public static IReadOnlyList<TimeWindowPreset> Presets(DateTimeOffset now, TimeZoneInfo zone)
    {
        var today = DayOf(now, zone);
        return
        [
            new("Last 1 h", new(now.AddHours(-1), now)),
            new("Last 4 h", new(now.AddHours(-4), now)),
            new("Today", today),
            new("Yesterday", DayOf(today.Start.AddTicks(-1), zone))
        ];
    }

    /// <summary>
    /// The day of <paramref name="instant"/> in <paramref name="zone"/>, from its midnight to the last moment before the
    /// next one, so a day the clocks change has 23 or 25 hours.
    /// </summary>
    public static TimeWindow DayOf(DateTimeOffset instant, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(zone);
        var date = TimeZoneInfo.ConvertTime(instant, zone).Date;
        return new(Midnight(date, zone), Midnight(date.AddDays(1), zone).AddTicks(-1));
    }

    // The date is a wall-clock time of the zone; where the clocks skip its midnight, the zone's standard offset is used.
    private static DateTimeOffset Midnight(DateTime date, TimeZoneInfo zone) => new(date, zone.GetUtcOffset(date));

    /// <summary>Counts the times in each of <paramref name="bins"/> equal parts of <paramref name="range"/>; others are left out.</summary>
    public static int[] Histogram(IEnumerable<DateTimeOffset> times, TimeWindow range, int bins)
    {
        if (bins < 1) throw new ArgumentOutOfRangeException(nameof(bins));
        var counts = new int[bins];
        double span = (range.End - range.Start).Ticks;
        foreach (var time in times.Where(range.Contains))
            counts[span == 0 ? 0 : Math.Min(bins - 1, (int)((time - range.Start).Ticks / span * bins))]++;
        return counts;
    }

    /// <summary>
    /// The round times of <paramref name="zone"/>'s clock inside <paramref name="range"/>, on the smallest step that
    /// gives at most <paramref name="maxTicks"/>, and whether that step is whole days.
    /// </summary>
    /// <remarks>
    /// Steps are counted on the zone's clock from midnight, so hours stay round and days start at midnight also when
    /// the clocks change; a time the clocks skip gets no tick, and a round time of an hour the clocks repeat gets one
    /// in each pass the range covers, except that a date whose midnight repeats gets one day tick, where it starts. A
    /// range longer than the steps reach gets whole multiples of the longest step.
    /// </remarks>
    public static TimeAxis Axis(TimeWindow range, int maxTicks, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(zone);
        if (maxTicks < 1) return new([], false);
        // Counted on a clock that does not change, so a minute step over years is never listed.
        DateTime start = WallClock(range.Start, zone), end = start + (range.End - range.Start);
        foreach (var step in StepsFor(range, maxTicks))
        {
            if (CountOf(start, end, step) > maxTicks) continue;
            bool days = step >= TimeSpan.FromDays(1);
            var ticks = TicksOn(range, step, zone);
            // Each tick carries the offset the zone's clock shows then, so its date is the date on that clock.
            if (days) ticks = [.. ticks.DistinctBy(tick => tick.Date)];
            if (ticks.Count <= maxTicks) return new(ticks, days);
        }
        throw new UnreachableException(); // The steps grow until one is longer than the range, which ticks at most once.
    }

    // The listed steps, then ever longer multiples of the longest one.
    private static IEnumerable<TimeSpan> StepsFor(TimeWindow range, int maxTicks)
    {
        foreach (var step in TickSteps) yield return step;
        long longest = TickSteps[^1].Ticks;
        for (long multiple = Math.Max(2, (long)Math.Ceiling(
                 (range.End - range.Start).Ticks / (double)(longest * Math.Max(1, maxTicks - 1)))); ; multiple++)
            yield return TimeSpan.FromTicks(longest * multiple);
    }

    // The instants in the range whose wall-clock time is a round time of the step: each offset the zone's clock can
    // show offers the round times of its own wall-clock span, and keeps those the clock shows under that offset.
    private static List<DateTimeOffset> TicksOn(TimeWindow range, TimeSpan step, TimeZoneInfo zone)
    {
        var ticks = new List<DateTimeOffset>();
        foreach (var offset in Offsets(zone))
        {
            DateTime end = range.End.ToOffset(offset).DateTime;
            for (var tick = FirstTick(range.Start.ToOffset(offset).DateTime, step); tick <= end; tick += step)
            {
                var instant = new DateTimeOffset(tick, offset);
                if (zone.GetUtcOffset(instant) == offset) ticks.Add(instant);
            }
        }
        ticks.Sort();
        return ticks;
    }

    private static IEnumerable<TimeSpan> Offsets(TimeZoneInfo zone) => zone.GetAdjustmentRules()
        .SelectMany(rule => new[] { rule.BaseUtcOffsetDelta, rule.BaseUtcOffsetDelta + rule.DaylightDelta })
        .Append(TimeSpan.Zero)
        .Select(delta => zone.BaseUtcOffset + delta)
        .Distinct();

    private static DateTime WallClock(DateTimeOffset instant, TimeZoneInfo zone) => TimeZoneInfo.ConvertTime(instant, zone).DateTime;

    // Worked out instead of listed, so a minute step over years costs nothing.
    private static long CountOf(DateTime start, DateTime end, TimeSpan step)
    {
        var first = FirstTick(start, step);
        return first > end ? 0 : (end - first).Ticks / step.Ticks + 1;
    }

    // The first round time of the step at or after the start, counted on the clock from its midnight.
    private static DateTime FirstTick(DateTime start, TimeSpan step) =>
        start.Date.AddTicks((long)Math.Ceiling((start - start.Date).Ticks / (double)step.Ticks) * step.Ticks);
}
