using Azure.Messaging.ServiceBus;
using ServiceBusWorkbench.Core.Investigation;
using ServiceBusWorkbench.Presentation.Investigation;

namespace ServiceBusWorkbench.Presentation.Tests;

public sealed class TimeWindowViewModelTests
{
    private static readonly DateTimeOffset Day = new(2026, 7, 21, 0, 0, 0, TimeSpan.Zero);

    private static DateTimeOffset At(int hour, int minute) => Day.AddHours(hour).AddMinutes(minute);

    // Four runs of 40 or more: 10:00–10:39, 13:00–13:39, 15:00–15:39 and 16:00–16:39; pages hold 50.
    private static ServiceBusReceivedMessage[] Runs(params int[] hours) => hours
        .SelectMany((hour, run) => Enumerable.Range(0, 40).Select(minute => (Sequence: run * 40 + minute + 1, Time: At(hour, minute))))
        .Select(item => ServiceBusModelFactory.ServiceBusReceivedMessage(body: BinaryData.FromString("{}"),
            messageId: $"m-{item.Sequence}", sequenceNumber: item.Sequence, enqueuedTime: item.Time))
        .ToArray();

    private static async Task<(WorkspaceFixture Fixture, TimeWindowViewModel Windows)> OpenAsync(params int[] hours)
    {
        var fixture = await WorkspaceFixture.OpenAsync();
        fixture.Peeks.DeadLetters = Runs(hours.Length == 0 ? [10, 13, 15, 16] : hours);
        await fixture.Workspace.Browse.SelectAsync(fixture.Queue, deadLetter: true);
        return (fixture, new TimeWindowViewModel(fixture.Workspace, new MessageListFilterViewModel(fixture.Workspace)));
    }

    private static long[] Checked(WorkspaceFixture fixture) =>
        fixture.Rows.Where(row => row.IsSelected).Select(row => row.Key.SequenceNumber).Order().ToArray();

    private static string Text(DateTimeOffset instant) => DateDisplay.Timestamp(instant, DateDisplayFormat.Windows, seconds: false);

    [Fact]
    public async Task A_chosen_window_checks_exactly_the_loaded_messages_inside_it()
    {
        var (fixture, windows) = await OpenAsync();
        await using var _ = fixture;

        Assert.True(windows.IsAvailable);

        windows.Picker.Choose(new(At(10, 0), At(10, 39)));

        Assert.Equal(Enumerable.Range(1, 40).Select(sequence => (long)sequence), Checked(fixture));
        Assert.Equal("40 selected · 10:00–10:39 UTC", windows.Summary);
        Assert.Equal("Enqueued (UTC) : 10:00–10:39", windows.PillLabel);
        Assert.Equal((Text(At(10, 0)), Text(At(10, 39))), (windows.Picker.FromText, windows.Picker.ToText));
    }

    [Fact]
    public async Task Typing_from_and_to_selects_that_period_and_text_that_is_not_a_time_changes_nothing()
    {
        var (fixture, windows) = await OpenAsync();
        await using var _ = fixture;

        windows.Picker.FromText = Text(At(10, 10));
        windows.Picker.ToText = Text(At(10, 19));

        Assert.Equal(Enumerable.Range(11, 10).Select(sequence => (long)sequence), Checked(fixture));
        Assert.Null(windows.Picker.InputError);

        windows.Picker.FromText = "soon";

        Assert.NotNull(windows.Picker.InputError);
        Assert.Equal(new TimeWindow(At(10, 10), At(10, 20).AddTicks(-1)), windows.Picker.Window); // To keeps its whole minute.
        Assert.Equal(10, Checked(fixture).Length);
    }

    [Fact]
    public async Task Dragging_a_line_moves_that_end_to_the_nearest_minute_and_updates_the_checks()
    {
        var (fixture, windows) = await OpenAsync();
        await using var _ = fixture;
        windows.Picker.Choose(new(At(10, 0), At(10, 39)));
        double span = (windows.Picker.Range.End - windows.Picker.Range.Start).Ticks;

        windows.Picker.MoveEnd((At(10, 20).AddSeconds(20) - windows.Picker.Range.Start).Ticks / span);
        windows.Picker.MoveStart((At(10, 5) - windows.Picker.Range.Start).Ticks / span);

        Assert.Equal(new TimeWindow(At(10, 5), At(10, 20)), windows.Picker.Window);
        Assert.Equal(Enumerable.Range(6, 16).Select(sequence => (long)sequence), Checked(fixture));
        Assert.InRange(windows.Picker.StartFraction, 0, windows.Picker.EndFraction);
        Assert.InRange(windows.Picker.EndFraction, windows.Picker.StartFraction, 1);
    }

    [Fact]
    public async Task Select_all_in_window_loads_pages_until_one_ends_after_the_window_then_checks_its_rows()
    {
        var (fixture, windows) = await OpenAsync();
        await using var _ = fixture;
        windows.Picker.FromText = Text(At(13, 0));
        windows.Picker.ToText = Text(At(13, 39));

        await windows.SelectAllInWindowAsync();

        Assert.Equal(150, fixture.Rows.Count);
        Assert.True(fixture.Workspace.Browse.CanLoadMore);
        Assert.Equal(Enumerable.Range(41, 40).Select(sequence => (long)sequence), Checked(fixture));
        Assert.False(windows.IsLoading);
    }

    [Fact]
    public async Task Stopping_ends_the_loading_after_the_page_being_read()
    {
        var (fixture, windows) = await OpenAsync();
        await using var _ = fixture;
        windows.Picker.FromText = Text(At(10, 0));
        windows.Picker.ToText = Text(At(16, 39));
        var loading = new List<int>();
        windows.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(windows.Loaded) && windows.IsLoading) loading.Add(windows.Loaded); };
        fixture.Peeks.BeforePeek = () => { windows.StopLoading(); return Task.CompletedTask; };

        await windows.SelectAllInWindowAsync();

        // Stop, pressed while the second page is read, ends after that page.
        Assert.Equal(100, fixture.Rows.Count);
        Assert.Equal(100, Checked(fixture).Length);
        Assert.Equal([100], loading);
    }

    [Fact]
    public async Task Time_windows_are_offered_only_for_a_dead_letter_list_with_messages()
    {
        var (fixture, windows) = await OpenAsync();
        await using var _ = fixture;

        await fixture.Workspace.Browse.SelectAsync(fixture.Queue, deadLetter: false);

        Assert.False(windows.IsAvailable);
        Assert.Empty(windows.Picker.Bars.Where(bar => bar.Height > 0));
    }

    [Fact]
    public async Task A_note_says_only_the_loaded_messages_are_shown_until_the_whole_list_is_loaded()
    {
        var (fixture, windows) = await OpenAsync();
        await using var _ = fixture;

        Assert.Equal("Only the 50 loaded messages are shown. Load and select window loads the rest of the window.", windows.LoadedNote);

        await fixture.Workspace.Browse.LoadMoreAsync();
        Assert.StartsWith("Only the 100 loaded messages", windows.LoadedNote);

        await fixture.Workspace.Browse.LoadPagesAsync(_ => true, CancellationToken.None);
        Assert.Equal(160, fixture.Rows.Count);
        Assert.Null(windows.LoadedNote);
    }

    [Fact]
    public async Task The_strip_has_bars_over_the_loaded_period_and_ticks_inside_it()
    {
        var (fixture, windows) = await OpenAsync();
        await using var _ = fixture;
        windows.Picker.Choose(new(At(13, 0), At(13, 9)));

        Assert.Equal(TimeWindowPicker.BarCount, windows.Picker.Bars.Count);
        Assert.Contains(windows.Picker.Bars, bar => bar.Height == 1);
        Assert.Contains(windows.Picker.Bars, bar => bar.InWindow);
        Assert.NotEmpty(windows.Picker.Ticks);
        Assert.All(windows.Picker.Ticks, tick => Assert.InRange(tick.Fraction, 0, 1));
        Assert.True(windows.Picker.Range.Start <= At(10, 0) && windows.Picker.Range.End >= At(13, 9));
    }
}
