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

    /// <summary>The round times inside <paramref name="range"/> on the smallest step that gives at most <paramref name="maxTicks"/>.</summary>
    /// <remarks>A range longer than the steps reach gets whole multiples of the longest step.</remarks>
    public static IReadOnlyList<DateTimeOffset> Ticks(TimeWindow range, int maxTicks, TimeSpan offset)
    {
        var step = TickSteps.FirstOrDefault(step => CountOf(range, step, offset) <= maxTicks);
        if (step == TimeSpan.Zero)
        {
            long longest = TickSteps[^1].Ticks;
            step = TimeSpan.FromTicks(longest * (long)Math.Ceiling(
                (range.End - range.Start).Ticks / (double)(longest * Math.Max(1, maxTicks - 1))));
        }
        var ticks = new List<DateTimeOffset>();
        for (var tick = FirstTick(range, step, offset); tick <= range.End; tick += step) ticks.Add(tick);
        return ticks;
    }

    // Worked out instead of listed, so a minute step over years costs nothing.
    private static long CountOf(TimeWindow range, TimeSpan step, TimeSpan offset)
    {
        var first = FirstTick(range, step, offset);
        return first > range.End ? 0 : (range.End - first).Ticks / step.Ticks + 1;
    }

    // The first round time of the step at or after the range's start, counted from midnight in the display zone.
    private static DateTimeOffset FirstTick(TimeWindow range, TimeSpan step, TimeSpan offset)
    {
        var start = range.Start.ToOffset(offset);
        var midnight = new DateTimeOffset(start.Date, offset);
        return midnight.AddTicks((long)Math.Ceiling((start - midnight).Ticks / (double)step.Ticks) * step.Ticks);
    }
}
