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

    /// <summary>A clock the test moves; its local zone is UTC unless set.</summary>
    internal sealed class MovingClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public TimeZoneInfo Zone { get; set; } = TimeZoneInfo.Utc;

        public override DateTimeOffset GetUtcNow() => Now;

        public override TimeZoneInfo LocalTimeZone => Zone;
    }
}
