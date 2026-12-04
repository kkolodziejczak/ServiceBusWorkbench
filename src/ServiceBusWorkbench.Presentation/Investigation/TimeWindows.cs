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

/// <summary>A run of messages with no gap longer than the setting between them (Time windows 1).</summary>
public sealed record FoundTimeWindow(TimeWindow Window, int Count);

/// <summary>A named period that ends now.</summary>
public sealed record TimeWindowPreset(string Label, TimeWindow Window);

/// <summary>The rules behind time windows: found runs, presets, the strip's bars and its axis.</summary>
public static class TimeWindows
{
    private static readonly TimeSpan[] TickSteps =
        [.. new[] { 1, 5, 15, 30, 60, 120, 180, 360, 720, 1440 }.Select(minutes => TimeSpan.FromMinutes(minutes))];

    /// <summary>Splits the times into runs wherever two neighbours are more than <paramref name="gap"/> apart, newest first.</summary>
    public static IReadOnlyList<FoundTimeWindow> Found(IEnumerable<DateTimeOffset> times, TimeSpan gap)
    {
        var found = new List<FoundTimeWindow>();
        DateTimeOffset? start = null, last = null;
        int count = 0;
        foreach (var time in times.Order())
        {
            if (last is { } previous && time - previous > gap)
            {
                found.Add(new(new(start!.Value, previous), count));
                start = null;
                count = 0;
            }
            start ??= time;
            last = time;
            count++;
        }
        if (last is { } end) found.Add(new(new(start!.Value, end), count));
        found.Reverse();
        return found;
    }

    /// <param name="offset">The display zone's offset from UTC, which decides where today and yesterday start.</param>
    public static IReadOnlyList<TimeWindowPreset> Presets(DateTimeOffset now, TimeSpan offset)
    {
        var local = now.ToOffset(offset);
        var midnight = new DateTimeOffset(local.Date, offset);
        return
        [
            new("Last 1 h", new(now.AddHours(-1), now)),
            new("Last 4 h", new(now.AddHours(-4), now)),
            new("Today", new(midnight, now)),
            new("Yesterday", new(midnight.AddDays(-1), midnight.AddTicks(-1)))
        ];
    }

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
    public static IReadOnlyList<DateTimeOffset> Ticks(TimeWindow range, int maxTicks, TimeSpan offset)
    {
        foreach (var step in TickSteps)
        {
            var ticks = TicksOf(range, step, offset);
            if (ticks.Count <= maxTicks) return ticks;
        }
        return TicksOf(range, TickSteps[^1], offset);
    }

    private static List<DateTimeOffset> TicksOf(TimeWindow range, TimeSpan step, TimeSpan offset)
    {
        var start = range.Start.ToOffset(offset);
        var midnight = new DateTimeOffset(start.Date, offset);
        var tick = midnight.AddTicks((long)Math.Ceiling((start - midnight).Ticks / (double)step.Ticks) * step.Ticks);
        var ticks = new List<DateTimeOffset>();
        for (; tick <= range.End; tick += step) ticks.Add(tick);
        return ticks;
    }
}
