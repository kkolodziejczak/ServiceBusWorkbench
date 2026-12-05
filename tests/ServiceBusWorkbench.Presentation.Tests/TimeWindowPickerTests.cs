using ServiceBusWorkbench.Core.Investigation;
using ServiceBusWorkbench.Presentation.Investigation;

namespace ServiceBusWorkbench.Presentation.Tests;

public sealed class TimeWindowPickerTests
{
    private static readonly DateTimeOffset Day = new(2026, 7, 21, 0, 0, 0, TimeSpan.Zero);

    private static DateTimeOffset At(int hour, int minute) => Day.AddHours(hour).AddMinutes(minute);

    private static (TimeWindowPicker Picker, MovingClock Clock) Create(params DateTimeOffset[] times)
    {
        var clock = new MovingClock(At(15, 0));
        return (new TimeWindowPicker(() => times, () => new WorkspacePreferences(), clock, _ => { }), clock);
    }

    private static string? Current(TimeWindowPicker picker) =>
        picker.Presets.SingleOrDefault(preset => preset.IsCurrent)?.Label ?? (picker.Custom.IsCurrent ? "Custom" : null);

    [Fact]
    public void A_chosen_preset_stays_current_while_time_passes_until_the_window_is_set_another_way()
    {
        var (picker, clock) = Create(At(14, 30));

        picker.ChoosePreset("Last 1 h");
        clock.Now = At(15, 10);
        picker.Recompute();

        Assert.Equal("Last 1 h", Current(picker));
        Assert.Equal(new TimeWindow(At(14, 0), At(15, 0)), picker.Window);

        picker.FromText = picker.FromText; // Unchanged text sets nothing.
        Assert.Equal("Last 1 h", Current(picker));
        picker.Choose(new(At(14, 0), At(14, 59)));
        Assert.Equal("Custom", Current(picker));
    }

    [Fact]
    public void A_preset_takes_its_window_from_the_clock_when_it_is_chosen()
    {
        var (picker, clock) = Create(At(14, 30));

        clock.Now = At(16, 20); // Later than the presets the picker last worked out.
        picker.ChoosePreset("Last 4 h");

        Assert.Equal(new TimeWindow(At(12, 20), At(16, 20)), picker.Window);
        Assert.Equal("Last 4 h", Current(picker));
    }

    [Fact]
    public void From_and_to_follow_a_change_of_display_zone_or_date_format()
    {
        var clock = new MovingClock(At(15, 0)) { Zone = TimeWindowsTests.Central };
        var preferences = new WorkspacePreferences { DateFormat = DateDisplayFormat.Iso };
        var picker = new TimeWindowPicker(() => [], () => preferences, clock, _ => { });
        picker.Choose(new(At(10, 0), At(10, 39)));
        Assert.Equal(("2026-07-21 10:00", "2026-07-21 10:39"), (picker.FromText, picker.ToText));

        preferences = preferences with { TimestampDisplay = TimestampDisplay.Local };
        picker.Recompute();
        Assert.Equal(("2026-07-21 12:00", "2026-07-21 12:39"), (picker.FromText, picker.ToText)); // Summer time, UTC+2.

        preferences = preferences with { DateFormat = DateDisplayFormat.Windows };
        picker.Recompute();
        Assert.Equal((DateDisplay.Timestamp(At(10, 0).ToOffset(TimeSpan.FromHours(2)), DateDisplayFormat.Windows, seconds: false),
            DateDisplay.Timestamp(At(10, 39).ToOffset(TimeSpan.FromHours(2)), DateDisplayFormat.Windows, seconds: false)),
            (picker.FromText, picker.ToText));
        Assert.Equal(new TimeWindow(At(10, 0), At(10, 39)), picker.Window);
    }

    [Fact]
    public void Holding_a_line_at_the_strip_edge_keeps_the_window_where_it_is()
    {
        var (picker, _) = Create(At(10, 0), At(10, 30), At(11, 0));
        picker.Choose(new(At(10, 10), At(10, 20)));

        picker.MoveEnd(1);
        var first = picker.Window;
        picker.MoveEnd(1);
        picker.MoveEnd(1);
        picker.MoveStart(0);
        var start = picker.Window!.Start;
        picker.MoveStart(0);

        Assert.Equal(first!.End, picker.Window!.End);
        Assert.Equal(start, picker.Window.Start);
    }

    [Fact]
    public void A_dragged_end_takes_its_whole_minute_and_lines_on_one_minute_keep_that_minute()
    {
        var (picker, _) = Create(At(10, 0), At(11, 0));
        picker.Choose(new(At(10, 0), At(10, 59)));
        double span = (picker.Range.End - picker.Range.Start).Ticks;
        double FractionOf(DateTimeOffset time) => (time - picker.Range.Start).Ticks / span;

        picker.MoveEnd(FractionOf(At(10, 20).AddSeconds(20)));
        Assert.Equal(new TimeWindow(At(10, 0), At(10, 21).AddTicks(-1)), picker.Window); // Like a typed To.

        picker.MoveStart(FractionOf(At(10, 20).AddSeconds(20)));
        Assert.Equal(new TimeWindow(At(10, 20), At(10, 21).AddTicks(-1)), picker.Window);
        picker.MoveEnd(FractionOf(At(10, 20).AddSeconds(20)));
        Assert.Equal(new TimeWindow(At(10, 20), At(10, 21).AddTicks(-1)), picker.Window);
        Assert.Equal(("10:20", "10:20"), (picker.StartLabel, picker.EndLabel));
    }

    private static TimeWindowPicker LocalCentral(params DateTimeOffset[] times) => LocalIn(TimeWindowsTests.Central, times);

    private static TimeWindowPicker LocalIn(TimeZoneInfo zone, params DateTimeOffset[] times) => new(() => times,
        () => new WorkspacePreferences { TimestampDisplay = TimestampDisplay.Local, DateFormat = DateDisplayFormat.Iso },
        new MovingClock(At(15, 0)) { Zone = zone }, _ => { });

    [Fact]
    public void Hour_ticks_stay_on_round_local_hours_after_the_clocks_go_forward()
    {
        // 29 March 2026, 00:30 at UTC+1 to 10:30 at UTC+2; 02:00 does not exist that night.
        var picker = LocalCentral(new(2026, 3, 29, 0, 30, 0, TimeSpan.FromHours(1)), new(2026, 3, 29, 10, 30, 0, TimeSpan.FromHours(2)));

        Assert.Equal(["04:00", "06:00", "08:00", "10:00"], picker.Ticks.Select(tick => tick.Label));
    }

    [Fact]
    public void Day_ticks_fall_on_local_midnights_and_name_each_date_once_after_the_clocks_go_back()
    {
        // 25 October 2026 has 25 hours: the clocks go back from UTC+2 to UTC+1.
        var picker = LocalCentral(new(2026, 10, 23, 12, 0, 0, TimeSpan.Zero), new(2026, 10, 27, 12, 0, 0, TimeSpan.Zero));

        Assert.Equal(["2026-10-24", "2026-10-25", "2026-10-26", "2026-10-27"], picker.Ticks.Select(tick => tick.Label));
    }

    [Fact]
    public void Day_ticks_name_each_date_once_when_the_clocks_go_back_at_midnight()
    {
        // 1 November 2026 starts twice: at 01:00 UTC-4 the clocks go back to 00:00 UTC-5.
        var picker = LocalIn(TimeWindowsTests.ClocksChangeAtMidnight,
            new(2026, 10, 31, 23, 0, 0, TimeSpan.FromHours(-4)), new(2026, 11, 4, 12, 0, 0, TimeSpan.FromHours(-5)));

        Assert.Equal(["2026-11-01", "2026-11-02", "2026-11-03", "2026-11-04"], picker.Ticks.Select(tick => tick.Label));
    }

    [Fact]
    public void Ticks_within_the_night_the_clocks_go_back_at_midnight_show_the_times_of_both_passes()
    {
        // 23:50 UTC-4 to 00:10 UTC-5 is 80 minutes; the strip adds five on each side.
        var picker = LocalIn(TimeWindowsTests.ClocksChangeAtMidnight,
            new(2026, 10, 31, 23, 50, 0, TimeSpan.FromHours(-4)), new(2026, 11, 1, 0, 10, 0, TimeSpan.FromHours(-5)));

        Assert.Equal(["00:00", "00:30", "00:00"], picker.Ticks.Select(tick => tick.Label));
    }

    [Fact]
    public void Half_day_ticks_show_times_when_the_clocks_skip_midnight_between_them()
    {
        // 8 March 2026 has no midnight: at 00:00 UTC-5 the clocks go forward to 01:00 UTC-4, so two ticks are a day apart.
        var picker = LocalIn(TimeWindowsTests.ClocksChangeAtMidnight,
            new(2026, 3, 7, 9, 0, 0, TimeSpan.FromHours(-5)), new(2026, 3, 9, 15, 0, 0, TimeSpan.FromHours(-4)));

        Assert.Equal(["12:00", "12:00", "00:00", "12:00"], picker.Ticks.Select(tick => tick.Label));
    }

    /// <summary>A clock the test moves; its local zone is UTC unless set.</summary>
    internal sealed class MovingClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public TimeZoneInfo Zone { get; set; } = TimeZoneInfo.Utc;

        public override DateTimeOffset GetUtcNow() => Now;

        public override TimeZoneInfo LocalTimeZone => Zone;
    }
}
