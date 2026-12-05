using ServiceBusWorkbench.Presentation.Investigation;

namespace ServiceBusWorkbench.Presentation.Tests;

public sealed class TimeWindowsTests
{
    private static readonly DateTimeOffset Day = new(2026, 7, 21, 0, 0, 0, TimeSpan.Zero);

    private static DateTimeOffset At(int hour, int minute, int dayOffset = 0) => Day.AddDays(dayOffset).AddHours(hour).AddMinutes(minute);

    // Central European time: UTC+1, and UTC+2 from the last Sunday of March 02:00 to the last Sunday of October 03:00.
    internal static readonly TimeZoneInfo Central = TimeZoneInfo.CreateCustomTimeZone("Test Central", TimeSpan.FromHours(1),
        "Test Central", "Test Central", "Test Central Summer", [TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(
            DateTime.MinValue.Date, DateTime.MaxValue.Date, TimeSpan.FromHours(1),
            TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, 2, 0, 0), 3, 5, DayOfWeek.Sunday),
            TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, 3, 0, 0), 10, 5, DayOfWeek.Sunday))]);

    // A zone whose clocks change at midnight, like Havana: UTC-5, and UTC-4 from the second Sunday of March, when 00:00
    // is skipped, to the first Sunday of November 01:00, when they go back to 00:00, so that date's midnight comes twice.
    internal static readonly TimeZoneInfo ClocksChangeAtMidnight = TimeZoneInfo.CreateCustomTimeZone("Test Midnight", TimeSpan.FromHours(-5),
        "Test Midnight", "Test Midnight", "Test Midnight Summer", [TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(
            DateTime.MinValue.Date, DateTime.MaxValue.Date, TimeSpan.FromHours(1),
            TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, 0, 0, 0), 3, 2, DayOfWeek.Sunday),
            TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, 1, 0, 0), 11, 1, DayOfWeek.Sunday))]);

    [Fact]
    public void On_the_days_clocks_change_today_has_23_or_25_hours_and_yesterday_ends_at_its_own_midnight()
    {
        // 29 March 2026 starts at UTC+1 and ends at UTC+2.
        var spring = TimeWindows.Presets(new DateTimeOffset(2026, 3, 29, 12, 0, 0, TimeSpan.Zero), Central);
        var springMidnight = new DateTimeOffset(2026, 3, 29, 0, 0, 0, TimeSpan.FromHours(1));
        Assert.Equal(new TimeWindow(springMidnight, new DateTimeOffset(2026, 3, 30, 0, 0, 0, TimeSpan.FromHours(2)).AddTicks(-1)),
            spring.Single(preset => preset.Label == "Today").Window);
        Assert.Equal(TimeSpan.FromHours(23), spring[2].Window.End.AddTicks(1) - spring[2].Window.Start);
        Assert.Equal(new TimeWindow(springMidnight.AddDays(-1), springMidnight.AddTicks(-1)), spring[3].Window);

        // 25 October 2026 starts at UTC+2 and ends at UTC+1; the day after it starts at UTC+1.
        var autumn = TimeWindows.Presets(new DateTimeOffset(2026, 10, 26, 12, 0, 0, TimeSpan.Zero), Central);
        var autumnMidnight = new DateTimeOffset(2026, 10, 25, 0, 0, 0, TimeSpan.FromHours(2));
        Assert.Equal(new TimeWindow(autumnMidnight, new DateTimeOffset(2026, 10, 26, 0, 0, 0, TimeSpan.FromHours(1)).AddTicks(-1)),
            autumn[3].Window);
        Assert.Equal(TimeSpan.FromHours(25), autumn[3].Window.End.AddTicks(1) - autumn[3].Window.Start);
        Assert.Equal(autumn[3].Window, TimeWindows.DayOf(new DateTimeOffset(2026, 10, 25, 22, 30, 0, TimeSpan.Zero), Central));
    }

    [Fact]
    public void Hour_presets_end_now_and_today_and_yesterday_run_midnight_to_midnight_in_the_display_zone()
    {
        var now = At(15, 30);
        var offset = TimeSpan.FromHours(2);

        var presets = TimeWindows.Presets(now, TimeZoneInfo.CreateCustomTimeZone("Plus two", offset, "Plus two", "Plus two"));

        Assert.Equal(["Last 1 h", "Last 4 h", "Today", "Yesterday"], presets.Select(preset => preset.Label));
        Assert.Equal(new TimeWindow(now.AddHours(-1), now), presets[0].Window);
        Assert.Equal(new TimeWindow(now.AddHours(-4), now), presets[1].Window);
        var localMidnight = new DateTimeOffset(2026, 7, 21, 0, 0, 0, offset);
        Assert.Equal(new TimeWindow(localMidnight, localMidnight.AddDays(1).AddTicks(-1)), presets[2].Window);
        Assert.Equal(new TimeWindow(localMidnight.AddDays(-1), localMidnight.AddTicks(-1)), presets[3].Window);
    }

    [Fact]
    public void The_histogram_counts_each_time_in_its_bin_including_the_range_end()
    {
        var range = new TimeWindow(At(8, 0), At(16, 0));

        int[] bins = TimeWindows.Histogram([At(8, 0), At(8, 59), At(9, 0), At(16, 0), At(17, 0)], range, 8);

        Assert.Equal([2, 1, 0, 0, 0, 0, 0, 1], bins);
    }

    [Fact]
    public void Ticks_fall_on_round_steps_that_fit_the_range()
    {
        var ticks = TimeWindows.Axis(new TimeWindow(At(7, 40), At(16, 20)), 5, TimeZoneInfo.Utc).Ticks;

        Assert.Equal([At(8, 0), At(10, 0), At(12, 0), At(14, 0), At(16, 0)], ticks);
    }

    [Fact]
    public void Ticks_over_months_fall_on_whole_days_and_stay_within_the_limit()
    {
        var ticks = TimeWindows.Axis(new TimeWindow(At(9, 0), At(9, 0, 89)), 6, TimeZoneInfo.Utc).Ticks;

        Assert.InRange(ticks.Count, 2, 6);
        Assert.All(ticks, tick => Assert.Equal(TimeSpan.Zero, tick.TimeOfDay));
    }

    [Fact]
    public void Ticks_over_a_decade_stay_within_the_limit_without_listing_every_minute()
    {
        long before = GC.GetAllocatedBytesForCurrentThread();

        var ticks = TimeWindows.Axis(new TimeWindow(At(9, 0), At(9, 0).AddYears(10)), 6, TimeZoneInfo.Utc).Ticks;

        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 64 * 1024);
        Assert.InRange(ticks.Count, 2, 6);
        Assert.All(ticks, tick => Assert.Equal(TimeSpan.Zero, tick.TimeOfDay));
    }

    [Fact]
    public void A_window_contains_both_of_its_ends()
    {
        var window = new TimeWindow(At(10, 0), At(11, 0));

        Assert.True(window.Contains(At(10, 0)));
        Assert.True(window.Contains(At(11, 0)));
        Assert.False(window.Contains(At(11, 0).AddTicks(1)));
        Assert.Throws<ArgumentException>(() => new TimeWindow(At(11, 0), At(10, 0)));
    }

    // 25 October 2026: at 03:00 UTC+2 the clocks go back to 02:00 UTC+1, so 02:00–02:59 comes twice.
    private static DateTimeOffset Summer(int hour, int minute) => new(2026, 10, 25, hour, minute, 0, TimeSpan.FromHours(2));
    private static DateTimeOffset Winter(int hour, int minute) => new(2026, 10, 25, hour, minute, 0, TimeSpan.FromHours(1));

    [Fact]
    public void A_range_across_the_repeated_hour_gets_the_round_times_of_both_passes()
    {
        // Twenty minutes whose clock ends are reversed: 02:50 summer time to 02:10 winter time.
        var ticks = TimeWindows.Axis(new TimeWindow(Summer(2, 50), Winter(2, 10)), 6, Central).Ticks;

        Assert.Equal([Summer(2, 50), Summer(2, 55), Winter(2, 0), Winter(2, 5), Winter(2, 10)], ticks);
        Assert.Equal([TimeSpan.FromHours(2), TimeSpan.FromHours(2), TimeSpan.FromHours(1), TimeSpan.FromHours(1), TimeSpan.FromHours(1)],
            ticks.Select(tick => tick.Offset));
    }

    [Fact]
    public void A_range_wholly_inside_either_pass_of_the_repeated_hour_gets_its_round_times()
    {
        Assert.Equal([Summer(2, 15), Summer(2, 30), Summer(2, 45)],
            TimeWindows.Axis(new TimeWindow(Summer(2, 15), Summer(2, 45)), 6, Central).Ticks);
        Assert.Equal([Winter(2, 15), Winter(2, 30), Winter(2, 45)],
            TimeWindows.Axis(new TimeWindow(Winter(2, 15), Winter(2, 45)), 6, Central).Ticks);
    }

    // 1 November 2026 in ClocksChangeAtMidnight: at 01:00 UTC-4 the clocks go back to 00:00 UTC-5.
    private static readonly TimeSpan Daylight = TimeSpan.FromHours(-4), Standard = TimeSpan.FromHours(-5);
    private static readonly DateTimeOffset FirstMidnight = new(2026, 11, 1, 0, 0, 0, Daylight);
    private static DateTimeOffset November(int day, int hour, int minute, TimeSpan offset) => new(2026, 11, day, hour, minute, 0, offset);

    [Fact]
    public void Day_ticks_mark_a_date_whose_midnight_repeats_once_where_it_starts()
    {
        var ticks = TimeWindows.Axis(new TimeWindow(FirstMidnight.AddHours(-6), November(4, 12, 0, Standard)), 6, ClocksChangeAtMidnight).Ticks;

        Assert.Equal([FirstMidnight, November(2, 0, 0, Standard), November(3, 0, 0, Standard), November(4, 0, 0, Standard)], ticks);
    }

    [Fact]
    public void A_short_range_across_a_repeated_midnight_gets_both_passes()
    {
        var ticks = TimeWindows.Axis(new TimeWindow(FirstMidnight.AddMinutes(-10), November(1, 0, 10, Standard)), 6, ClocksChangeAtMidnight).Ticks;

        Assert.Equal([FirstMidnight, November(1, 0, 15, Daylight), November(1, 0, 30, Daylight), November(1, 0, 45, Daylight),
            November(1, 0, 0, Standard)], ticks);
    }
}
