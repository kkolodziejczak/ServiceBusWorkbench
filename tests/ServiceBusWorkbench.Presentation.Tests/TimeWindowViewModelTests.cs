using Azure.Messaging.ServiceBus;
using ServiceBusWorkbench.Core.Investigation;
using ServiceBusWorkbench.Presentation.Investigation;

namespace ServiceBusWorkbench.Presentation.Tests;

public sealed class TimeWindowViewModelTests
{
    private static readonly DateTimeOffset Day = new(2026, 7, 21, 0, 0, 0, TimeSpan.Zero);

    private static DateTimeOffset At(int hour, int minute) => Day.AddHours(hour).AddMinutes(minute);

    // Four runs of 40: 10:00–10:39, 13:00–13:39, 15:00–15:39 and 16:00–16:39; the list opens with 50.
    private static ServiceBusReceivedMessage[] Runs(params int[] hours) => hours
        .SelectMany((hour, run) => Enumerable.Range(0, 40).Select(minute => (Sequence: run * 40 + minute + 1, Time: At(hour, minute))))
        .Select(item => ServiceBusModelFactory.ServiceBusReceivedMessage(body: BinaryData.FromString("{}"),
            messageId: $"m-{item.Sequence}", sequenceNumber: item.Sequence, enqueuedTime: item.Time))
        .ToArray();

    private static async Task<(WorkspaceFixture Fixture, TimeWindowViewModel Windows)> OpenAsync(long deadLetterCount = 3)
    {
        var fixture = await WorkspaceFixture.OpenAsync(deadLetterCount);
        fixture.Peeks.DeadLetters = Runs(10, 13, 15, 16);
        await fixture.Workspace.Browse.SelectAsync(fixture.Queue, deadLetter: true);
        return (fixture, new TimeWindowViewModel(fixture.Workspace, new MessageListFilterViewModel(fixture.Workspace)));
    }

    private static long[] Checked(WorkspaceFixture fixture) =>
        fixture.Rows.Where(row => row.IsSelected).Select(row => row.Key.SequenceNumber).Order().ToArray();

    private static string Text(DateTimeOffset instant) => DateDisplay.Timestamp(instant, DateDisplayFormat.Windows, seconds: false);

    [Fact]
    public async Task A_window_is_only_a_preview_until_apply_checks_exactly_the_messages_inside_it()
    {
        var (fixture, windows) = await OpenAsync();
        await using var _ = fixture;
        Assert.True(windows.IsAvailable);

        windows.Picker.Choose(new(At(10, 0), At(10, 39)));

        Assert.Empty(Checked(fixture));
        Assert.False(windows.HasWindow);
        Assert.Equal("Enqueued (UTC) : Any time", windows.PillLabel);

        await windows.ApplyAsync();

        Assert.Equal(Enumerable.Range(1, 40).Select(sequence => (long)sequence), Checked(fixture));
        Assert.Equal(160, fixture.Rows.Count); // Apply reads the whole list.
        Assert.True(windows.HasWindow);
        Assert.Equal("40 selected · 10:00–10:39 UTC", windows.Summary);
        Assert.Equal("Enqueued (UTC) : 10:00–10:39", windows.PillLabel);
        Assert.Equal((Text(At(10, 0)), Text(At(10, 39))), (windows.Picker.FromText, windows.Picker.ToText));
    }

    [Fact]
    public async Task Opening_without_an_applied_window_previews_today_when_a_loaded_message_is_from_today()
    {
        var fixture = await WorkspaceFixture.OpenAsync();
        await using var _ = fixture;
        var now = fixture.Workspace.Clock.GetUtcNow();
        var midnight = new DateTimeOffset(now.UtcDateTime.Date, TimeSpan.Zero);
        fixture.Peeks.DeadLetters = [ServiceBusModelFactory.ServiceBusReceivedMessage(body: BinaryData.FromString("{}"),
            messageId: "today", sequenceNumber: 1, enqueuedTime: now.AddMinutes(-5))];
        await fixture.Workspace.Browse.SelectAsync(fixture.Queue, deadLetter: true);
        var windows = new TimeWindowViewModel(fixture.Workspace, new MessageListFilterViewModel(fixture.Workspace));

        windows.Open();

        Assert.Equal(new TimeWindow(midnight, midnight.AddDays(1).AddTicks(-1)), windows.Picker.Window);
        Assert.Empty(Checked(fixture));
        Assert.False(windows.HasWindow);
    }

    [Fact]
    public async Task Opening_without_messages_from_today_previews_the_day_of_the_newest_and_opening_again_keeps_the_window()
    {
        var (fixture, windows) = await OpenAsync();
        await using var _ = fixture;

        windows.Open();

        // The first page reaches 13:09 on the 21st, long before the clock's today.
        Assert.Equal(new TimeWindow(Day, Day.AddDays(1).AddTicks(-1)), windows.Picker.Window);
        Assert.Empty(Checked(fixture));

        windows.Picker.Choose(new(At(10, 0), At(10, 9)));
        await windows.ApplyAsync();
        windows.Open();
        Assert.Equal(new TimeWindow(At(10, 0), At(10, 9)), windows.Picker.Window);
    }

    [Fact]
    public async Task A_strip_spanning_days_labels_its_ticks_with_dates()
    {
        var (fixture, windows) = await OpenAsync();
        await using var _ = fixture;

        windows.Picker.Choose(new(At(10, 0).AddDays(-60), At(10, 0)));

        Assert.InRange(windows.Picker.Ticks.Count, 2, 6);
        Assert.All(windows.Picker.Ticks, tick => Assert.DoesNotContain(":", tick.Label));
        Assert.Equal(windows.Picker.Ticks.Count, windows.Picker.Ticks.Select(tick => tick.Label).Distinct().Count());
    }

    [Fact]
    public async Task A_window_that_is_no_preset_marks_custom_and_a_preset_marks_itself()
    {
        var (fixture, windows) = await OpenAsync();
        await using var _ = fixture;
        Assert.False(windows.Picker.Custom.IsCurrent);

        windows.Picker.Choose(new(At(10, 0), At(10, 9)));
        Assert.True(windows.Picker.Custom.IsCurrent);
        Assert.DoesNotContain(windows.Picker.Presets, preset => preset.IsCurrent);

        windows.Open();
        windows.Picker.Choose(windows.Picker.Today);
        Assert.False(windows.Picker.Custom.IsCurrent);
        Assert.Equal("Today", Assert.Single(windows.Picker.Presets, preset => preset.IsCurrent).Label);
    }

    [Fact]
    public async Task Cancel_puts_back_the_applied_window_and_leaves_the_checks()
    {
        var (fixture, windows) = await OpenAsync();
        await using var _ = fixture;
        windows.Picker.Choose(new(At(10, 0), At(10, 9)));
        await windows.ApplyAsync();

        windows.Picker.Choose(new(At(10, 20), At(10, 39)));
        windows.Cancel();

        Assert.Equal(new TimeWindow(At(10, 0), At(10, 9)), windows.Picker.Window);
        Assert.Equal(Text(At(10, 9)), windows.Picker.ToText);
        Assert.Equal(Enumerable.Range(1, 10).Select(sequence => (long)sequence), Checked(fixture));
    }

    [Fact]
    public async Task Cancel_puts_back_an_applied_preset_as_that_preset_after_time_passed()
    {
        var (fixture, windows) = await OpenAsync();
        await using var _ = fixture;
        windows.Picker.ChoosePreset("Last 1 h");
        await windows.ApplyAsync();

        windows.Picker.Choose(new(At(10, 20), At(10, 39)));
        windows.Cancel();

        Assert.Equal("Last 1 h", windows.Picker.Preset);
        Assert.False(windows.Picker.Custom.IsCurrent);
    }

    [Fact]
    public async Task Any_time_previews_no_window_and_apply_removes_the_applied_one_and_keeps_its_checks()
    {
        var (fixture, windows) = await OpenAsync();
        await using var _ = fixture;
        windows.Picker.Choose(new(At(10, 0), At(10, 9)));
        await windows.ApplyAsync();
        int loaded = fixture.Rows.Count;
        Assert.False(windows.Picker.AnyTime.IsCurrent);

        windows.Picker.Clear(); // The Any time chip.

        Assert.True(windows.Picker.AnyTime.IsCurrent);
        Assert.False(windows.Picker.Custom.IsCurrent);
        Assert.Equal(("", ""), (windows.Picker.FromText, windows.Picker.ToText));
        Assert.All(windows.Picker.Bars, bar => Assert.True(bar.InWindow)); // Every message is in Any time.
        Assert.True(windows.HasWindow); // Only a preview until Apply.
        Assert.True(windows.CanApply);

        Assert.True(await windows.ApplyAsync());

        Assert.False(windows.HasWindow);
        Assert.Equal("Enqueued (UTC) : Any time", windows.PillLabel);
        Assert.Equal(Enumerable.Range(1, 10).Select(sequence => (long)sequence), Checked(fixture));
        Assert.Equal(loaded, fixture.Rows.Count); // Removing a window needs no more messages.
    }

    [Fact]
    public async Task Cancel_after_any_time_puts_back_the_applied_window()
    {
        var (fixture, windows) = await OpenAsync();
        await using var _ = fixture;
        windows.Picker.Choose(new(At(10, 0), At(10, 9)));
        await windows.ApplyAsync();

        windows.Picker.Clear();
        windows.Cancel();

        Assert.Equal(new TimeWindow(At(10, 0), At(10, 9)), windows.Picker.Window);
        Assert.False(windows.Picker.AnyTime.IsCurrent);
        Assert.True(windows.HasWindow);
    }

    [Fact]
    public async Task Cancel_without_an_applied_window_clears_the_preview()
    {
        var (fixture, windows) = await OpenAsync();
        await using var _ = fixture;
        windows.Picker.Choose(new(At(10, 0), At(10, 9)));

        windows.Cancel();

        Assert.Null(windows.Picker.Window);
        Assert.Equal(("", ""), (windows.Picker.FromText, windows.Picker.ToText));
        Assert.Empty(Checked(fixture));
    }

    [Fact]
    public async Task Typing_from_and_to_previews_that_period_and_text_that_is_not_a_time_changes_nothing_and_cannot_be_applied()
    {
        var (fixture, windows) = await OpenAsync();
        await using var _ = fixture;

        windows.Picker.FromText = Text(At(10, 10));
        windows.Picker.ToText = Text(At(10, 19));
        windows.Picker.FromText = "soon";

        Assert.NotNull(windows.Picker.InputError);
        Assert.Equal(new TimeWindow(At(10, 10), At(10, 20).AddTicks(-1)), windows.Picker.Window); // To keeps its whole minute.
        Assert.False(windows.CanApply);
        Assert.False(await windows.ApplyAsync());
        Assert.Empty(Checked(fixture));
        Assert.False(windows.HasWindow);

        windows.Picker.FromText = Text(At(10, 10));
        Assert.True(windows.CanApply);
        await windows.ApplyAsync();
        Assert.Equal(Enumerable.Range(11, 10).Select(sequence => (long)sequence), Checked(fixture));
    }

    [Fact]
    public async Task Dragging_a_line_moves_that_end_to_its_minute()
    {
        var (fixture, windows) = await OpenAsync();
        await using var _ = fixture;
        windows.Picker.Choose(new(At(10, 0), At(10, 39)));
        double span = (windows.Picker.Range.End - windows.Picker.Range.Start).Ticks;

        windows.Picker.MoveEnd((At(10, 20).AddSeconds(20) - windows.Picker.Range.Start).Ticks / span);
        windows.Picker.MoveStart((At(10, 5) - windows.Picker.Range.Start).Ticks / span);
        await windows.ApplyAsync();

        Assert.Equal(new TimeWindow(At(10, 5), At(10, 21).AddTicks(-1)), windows.Picker.Window); // The end keeps its whole minute.
        Assert.Equal(Enumerable.Range(6, 16).Select(sequence => (long)sequence), Checked(fixture));
        Assert.InRange(windows.Picker.StartFraction, 0, windows.Picker.EndFraction);
        Assert.InRange(windows.Picker.EndFraction, windows.Picker.StartFraction, 1);
    }

    [Fact]
    public async Task Apply_loads_the_whole_list_then_checks_the_rows_in_the_window()
    {
        var (fixture, windows) = await OpenAsync();
        await using var _ = fixture;
        windows.Picker.FromText = Text(At(13, 0));
        windows.Picker.ToText = Text(At(13, 39));

        await windows.ApplyAsync();

        Assert.Equal(160, fixture.Rows.Count);
        Assert.False(fixture.Workspace.Browse.CanLoadMore);
        Assert.Null(windows.LoadedNote);
        Assert.Equal(Enumerable.Range(41, 40).Select(sequence => (long)sequence), Checked(fixture));
        Assert.False(windows.IsLoading);
    }

    [Fact]
    public async Task Apply_finds_a_message_of_the_window_that_was_dead_lettered_after_whole_pages_of_later_ones()
    {
        var (fixture, windows) = await OpenAsync();
        await using var _ = fixture;
        // The last message was enqueued at 10:05 but dead-lettered last, after two pages of later messages.
        var late = ServiceBusModelFactory.ServiceBusReceivedMessage(body: BinaryData.FromString("{}"), messageId: "late",
            sequenceNumber: 161, enqueuedTime: At(10, 5));
        fixture.Peeks.DeadLetters = [.. Runs(10, 13, 15, 16), late];
        await fixture.Workspace.Browse.SelectAsync(fixture.Queue, deadLetter: true);
        windows.Picker.Choose(new(At(10, 0), At(10, 39)));

        await windows.ApplyAsync();

        Assert.Equal([.. Enumerable.Range(1, 40).Select(sequence => (long)sequence), 161L], Checked(fixture));
    }

    [Fact]
    public async Task Stopping_ends_the_loading_after_the_page_being_read_and_applies_what_is_loaded()
    {
        var (fixture, windows) = await OpenAsync();
        await using var _ = fixture;
        fixture.Peeks.DeadLetters = Runs([.. Enumerable.Range(0, 24)]);
        await fixture.Workspace.Browse.SelectAsync(fixture.Queue, deadLetter: true);
        windows.Picker.FromText = Text(At(0, 0));
        windows.Picker.ToText = Text(At(23, 39));
        var loading = new List<int>();
        windows.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(windows.Loaded) && windows.IsLoading) loading.Add(windows.Loaded); };
        fixture.Peeks.BeforePeek = () => { windows.StopLoading(); return Task.CompletedTask; };

        await windows.ApplyAsync();

        // Stop, pressed while the first page of Apply is read, ends after that page.
        Assert.Equal(2, loading.Count);
        Assert.Equal(50, loading[0]); // The count starts at what was loaded before Apply.
        Assert.Equal(loading[1], fixture.Rows.Count);
        Assert.InRange(fixture.Rows.Count, 51, 959);
        Assert.Equal(fixture.Rows.Count, Checked(fixture).Length);
        Assert.True(windows.HasWindow);
    }

    [Fact]
    public async Task Cancel_while_applying_stops_after_the_page_being_read_and_applies_nothing()
    {
        var (fixture, windows) = await OpenAsync();
        await using var _ = fixture;
        fixture.Peeks.DeadLetters = Runs([.. Enumerable.Range(0, 24)]);
        await fixture.Workspace.Browse.SelectAsync(fixture.Queue, deadLetter: true);
        windows.Picker.Choose(new(At(0, 0), At(23, 39)));
        fixture.Peeks.BeforePeek = () => { windows.Cancel(); return Task.CompletedTask; };

        await windows.ApplyAsync();

        Assert.InRange(fixture.Rows.Count, 51, 959); // The page being read lands; no more are read.
        Assert.Empty(Checked(fixture));
        Assert.False(windows.HasWindow);
        Assert.Null(windows.Picker.Window);
    }

    [Fact]
    public async Task Stop_while_a_slow_page_runs_out_of_time_applies_what_is_loaded_and_logs_nothing()
    {
        var (fixture, windows) = await OpenAsync();
        await using var _ = fixture;
        windows.Picker.Choose(new(At(10, 0), At(16, 39)));
        // The page in flight ends cancelled after the user pressed Stop, as a page past its read timeout does.
        fixture.Peeks.BeforePeek = () => { windows.StopLoading(); return Task.FromCanceled(new CancellationToken(canceled: true)); };
        int logged = fixture.Workspace.Activity.Count;

        await fixture.Workspace.RunReadAsync(windows.ApplyAsync);

        Assert.Equal(logged, fixture.Workspace.Activity.Count);
        Assert.Equal(50, fixture.Rows.Count);
        Assert.Equal(50, Checked(fixture).Length);
        Assert.True(windows.HasWindow);
        Assert.False(windows.IsLoading);
    }

    [Fact]
    public async Task Cancel_while_a_slow_page_runs_out_of_time_applies_nothing_and_logs_nothing()
    {
        var (fixture, windows) = await OpenAsync();
        await using var _ = fixture;
        windows.Picker.Choose(new(At(10, 0), At(16, 39)));
        fixture.Peeks.BeforePeek = () => { windows.Cancel(); return Task.FromCanceled(new CancellationToken(canceled: true)); };
        int logged = fixture.Workspace.Activity.Count;

        await fixture.Workspace.RunReadAsync(windows.ApplyAsync);

        Assert.Equal(logged, fixture.Workspace.Activity.Count);
        Assert.Equal(50, fixture.Rows.Count);
        Assert.Empty(Checked(fixture));
        Assert.False(windows.HasWindow);
    }

    [Fact]
    public async Task Apply_stops_and_applies_nothing_when_the_list_is_opened_again_between_pages()
    {
        var (fixture, windows) = await OpenAsync();
        await using var _ = fixture;
        windows.Picker.Choose(new(At(10, 0), At(16, 39)));
        Task? reopened = null;
        windows.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(windows.Loaded) && windows.Loaded > 50 && reopened is null)
                reopened = fixture.Workspace.Browse.SelectAsync(fixture.Queue, deadLetter: true);
        };

        await fixture.Workspace.RunReadAsync(windows.ApplyAsync);
        await reopened!;

        Assert.Equal(50, fixture.Rows.Count);
        Assert.Empty(Checked(fixture));
        Assert.False(windows.HasWindow);
    }

    [Fact]
    public async Task Another_bucket_or_connection_drops_the_applied_window_and_the_preview()
    {
        var (fixture, windows) = await OpenAsync();
        await using var _ = fixture;
        windows.Picker.Choose(new(At(10, 0), At(10, 9)));
        await windows.ApplyAsync();

        await fixture.Workspace.Browse.SelectAsync(fixture.Queue, deadLetter: false);

        Assert.False(windows.HasWindow);
        Assert.Equal("Enqueued (UTC) : Any time", windows.PillLabel);
        Assert.Equal("", windows.Summary);
        Assert.Null(windows.Picker.Window);

        await fixture.Workspace.Browse.SelectAsync(fixture.Queue, deadLetter: true);
        windows.Open();
        Assert.Equal(new TimeWindow(Day, Day.AddDays(1).AddTicks(-1)), windows.Picker.Window); // Not the old window.
        windows.Picker.Choose(new(At(10, 0), At(10, 9)));
        await windows.ApplyAsync();

        await fixture.Workspace.DisconnectAsync();

        Assert.False(windows.HasWindow);
        Assert.Null(windows.Picker.Window);
    }

    [Fact]
    public async Task Apply_applies_nothing_when_a_page_fails()
    {
        var (fixture, windows) = await OpenAsync();
        await using var _ = fixture;
        windows.Picker.Choose(new(At(10, 0), At(16, 39)));
        fixture.Peeks.BeforePeek = () => throw new TimeoutException("The broker did not answer.");

        await fixture.Workspace.RunReadAsync(windows.ApplyAsync);

        Assert.Equal(50, fixture.Rows.Count);
        Assert.Empty(Checked(fixture));
        Assert.False(windows.HasWindow);
        Assert.False(windows.IsLoading);
    }

    [Fact]
    public async Task Apply_while_another_read_runs_applies_nothing_and_is_not_offered()
    {
        var (fixture, windows) = await OpenAsync();
        await using var _ = fixture;
        windows.Picker.Choose(new(At(10, 0), At(16, 39)));
        Assert.True(windows.CanApply);
        var gate = fixture.Gate();
        fixture.Peeks.BeforePeek = () => gate.Task;
        var reading = fixture.Workspace.Browse.LoadMoreAsync();

        Assert.False(windows.CanApply);
        await fixture.Workspace.RunReadAsync(windows.ApplyAsync);

        Assert.Empty(Checked(fixture));
        Assert.False(windows.HasWindow);
        gate.SetResult();
        await reading;
        Assert.True(windows.CanApply);
    }

    [Fact]
    public async Task A_page_filters_the_list_and_draws_the_strip_once()
    {
        var fixture = await WorkspaceFixture.OpenAsync();
        await using var _ = fixture;
        fixture.Peeks.DeadLetters = Runs(10, 13, 15, 16);
        await fixture.Workspace.Browse.SelectAsync(fixture.Queue, deadLetter: true);
        var filters = new MessageListFilterViewModel(fixture.Workspace);
        var windows = new TimeWindowViewModel(fixture.Workspace, filters);
        int filtered = 0, drawn = 0;
        filters.Applied += () => filtered++;
        windows.Picker.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(TimeWindowPicker.Bars)) drawn++; };

        await fixture.Workspace.Browse.LoadMoreAsync();
        Assert.Equal((1, 1), (filtered, drawn));

        await fixture.Workspace.Browse.LoadPagesAsync(_ => true, CancellationToken.None);
        Assert.Equal(160, fixture.Rows.Count);
        Assert.Equal((2, 2), (filtered, drawn)); // Two more pages in one load, 100 to 150 and the last 10: once, at its end.
    }

    [Fact]
    public async Task Apply_over_many_pages_filters_and_draws_once_while_its_count_follows_every_page()
    {
        var fixture = await WorkspaceFixture.OpenAsync();
        await using var _ = fixture;
        fixture.Peeks.DeadLetters = Runs([.. Enumerable.Range(0, 24)]); // 960 messages.
        await fixture.Workspace.Browse.SelectAsync(fixture.Queue, deadLetter: true);
        var filters = new MessageListFilterViewModel(fixture.Workspace);
        var windows = new TimeWindowViewModel(fixture.Workspace, filters);
        windows.Picker.Choose(new(At(10, 0), At(10, 39)));
        int filtered = 0, drawn = 0, summarized = 0;
        var loading = new List<int>();
        filters.Applied += () => filtered++;
        windows.Picker.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(TimeWindowPicker.Bars)) drawn++; };
        fixture.Workspace.Browse.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MessageBrowseWorkflow.CountSummary)) summarized++;
        };
        windows.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(windows.Loaded) && windows.IsLoading) loading.Add(windows.Loaded); };

        await windows.ApplyAsync();

        Assert.Equal(960, fixture.Rows.Count);
        Assert.Equal(DeliveryPager.MaximumPageSize, loading[1] - loading[0]); // Each page is as large as a read may be.
        Assert.Equal(loading.Order(), loading);
        Assert.Equal(960, loading[^1]);
        Assert.Equal((1, 1, 1), (filtered, drawn, summarized));
        Assert.Equal(Enumerable.Range(401, 40).Select(sequence => (long)sequence), Checked(fixture)); // The run at 10:00.
    }

    [Fact]
    public async Task Messages_a_filter_hides_stay_hidden_while_a_load_adds_them()
    {
        var fixture = await WorkspaceFixture.OpenAsync();
        await using var _ = fixture;
        fixture.Peeks.DeadLetters = Runs(10, 13, 15, 16);
        await fixture.Workspace.Browse.SelectAsync(fixture.Queue, deadLetter: true);
        var filters = new MessageListFilterViewModel(fixture.Workspace);
        filters.Bar.BeginAdd();
        filters.Bar.EditProperty = filters.Bar.Properties.Single(property => property.Id == "system:MessageId");
        filters.Bar.EditValues.Single(choice => choice.Value == "m-1").IsChecked = true;
        filters.Bar.Apply();
        var shownWhileLoading = new List<int>();

        await fixture.Workspace.Browse.LoadPagesAsync(_ =>
        {
            shownWhileLoading.Add(fixture.Rows.Count(row => !row.IsFilteredOut));
            return true;
        }, CancellationToken.None);

        Assert.Equal([1, 1, 1], shownWhileLoading);
        Assert.Equal("160 loaded · 1 match", filters.Summary);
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
    public async Task A_note_says_how_many_of_the_dlq_are_loaded_until_the_whole_list_is_loaded()
    {
        var (fixture, windows) = await OpenAsync(deadLetterCount: 160);
        await using var _ = fixture;

        Assert.Equal("50 of 160 messages loaded, so this window may be missing some. Apply loads them.", windows.LoadedNote);

        await fixture.Workspace.Browse.LoadMoreAsync();
        Assert.StartsWith("100 of 160 messages loaded", windows.LoadedNote);

        await fixture.Workspace.Browse.LoadPagesAsync(_ => true, CancellationToken.None);
        Assert.Equal(160, fixture.Rows.Count);
        Assert.Null(windows.LoadedNote);
    }

    [Fact]
    public async Task On_the_emulator_the_note_uses_the_counted_dead_letters()
    {
        var fixture = await WorkspaceFixture.OpenAsync(deadLetterCount: 3, runtimeCounts: false);
        await using var _ = fixture;
        fixture.Peeks.DeadLetters = Runs(10, 13, 15, 16);
        // Counts the emulator's dead letters again, and reads a page of those after the 3 loaded ones.
        await fixture.Workspace.Browse.RefreshAsync();
        var windows = new TimeWindowViewModel(fixture.Workspace, new MessageListFilterViewModel(fixture.Workspace));

        for (var waited = 0; windows.LoadedNote?.Contains(" of ") != true && waited < 5_000; waited += 20) await Task.Delay(20);

        Assert.Equal("53 of 160 messages loaded, so this window may be missing some. Apply loads them.", windows.LoadedNote);
    }

    [Fact]
    public async Task Without_a_dlq_count_above_the_loaded_ones_the_note_says_only_how_many_are_loaded()
    {
        var (fixture, windows) = await OpenAsync(deadLetterCount: 3);
        await using var _ = fixture;

        Assert.Equal("50 messages loaded, so this window may be missing some. Apply loads them.", windows.LoadedNote);
    }

    [Fact]
    public async Task The_strip_has_bars_over_the_loaded_period_and_ticks_inside_it()
    {
        var (fixture, windows) = await OpenAsync();
        await using var _ = fixture;
        windows.Picker.Choose(new(At(10, 0), At(10, 9)));

        Assert.Equal(TimeWindowPicker.BarCount, windows.Picker.Bars.Count);
        Assert.Contains(windows.Picker.Bars, bar => bar.Height == 1);
        Assert.Contains(windows.Picker.Bars, bar => bar.InWindow);
        Assert.NotEmpty(windows.Picker.Ticks);
        Assert.All(windows.Picker.Ticks, tick => Assert.InRange(tick.Fraction, 0, 1));
        Assert.True(windows.Picker.Range.Start <= At(10, 0) && windows.Picker.Range.End >= At(13, 9));
    }
}
