using ServiceBusWorkbench.Presentation.Investigation;

namespace ServiceBusWorkbench.Presentation.Tests;

public sealed class TimeWindowsTests
{
    private static readonly DateTimeOffset Day = new(2026, 7, 21, 0, 0, 0, TimeSpan.Zero);

    private static DateTimeOffset At(int hour, int minute, int dayOffset = 0) => Day.AddDays(dayOffset).AddHours(hour).AddMinutes(minute);

    [Fact]
    public void Found_windows_are_runs_split_by_gaps_longer_than_the_setting_newest_first()
    {
        DateTimeOffset[] times = [At(10, 2), At(10, 40), At(11, 58), At(14, 10), At(14, 35), At(22, 40, -1), At(23, 5, -1)];

        var found = TimeWindows.Found(times, TimeSpan.FromMinutes(90));

        Assert.Equal(
            [(At(14, 10), At(14, 35), 2), (At(10, 2), At(11, 58), 3), (At(22, 40, -1), At(23, 5, -1), 2)],
            found.Select(window => (window.Window.Start, window.Window.End, window.Count)));
    }

    [Fact]
    public void A_gap_exactly_the_setting_keeps_the_run_together()
    {
        var found = TimeWindows.Found([At(10, 0), At(10, 15), At(10, 31)], TimeSpan.FromMinutes(15));

        Assert.Equal([(At(10, 31), At(10, 31), 1), (At(10, 0), At(10, 15), 2)],
            found.Select(window => (window.Window.Start, window.Window.End, window.Count)));
    }

    [Fact]
    public void Presets_end_now_and_use_the_display_zone_for_today_and_yesterday()
    {
        var now = At(15, 30);
        var offset = TimeSpan.FromHours(2);

        var presets = TimeWindows.Presets(now, offset);

        Assert.Equal(["Last 1 h", "Last 4 h", "Today", "Yesterday"], presets.Select(preset => preset.Label));
        Assert.Equal(new TimeWindow(now.AddHours(-1), now), presets[0].Window);
        Assert.Equal(new TimeWindow(now.AddHours(-4), now), presets[1].Window);
        var localMidnight = new DateTimeOffset(2026, 7, 21, 0, 0, 0, offset);
        Assert.Equal(new TimeWindow(localMidnight, now), presets[2].Window);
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
        var ticks = TimeWindows.Ticks(new TimeWindow(At(7, 40), At(16, 20)), 5, TimeSpan.Zero);

        Assert.Equal([At(8, 0), At(10, 0), At(12, 0), At(14, 0), At(16, 0)], ticks);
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
}
