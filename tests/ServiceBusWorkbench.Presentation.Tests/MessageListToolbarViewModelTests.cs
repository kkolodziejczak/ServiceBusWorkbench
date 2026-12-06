using ServiceBusWorkbench.Core.Investigation;
using ServiceBusWorkbench.Presentation.Investigation;

namespace ServiceBusWorkbench.Presentation.Tests;

public sealed class MessageListToolbarViewModelTests
{
    [Fact]
    public void Requires_a_workspace() =>
        Assert.Equal("workspace", Assert.Throws<ArgumentNullException>(() => new MessageListToolbarViewModel(null!)).ParamName);

    [Fact]
    public async Task The_check_all_box_shows_none_some_or_all_and_toggles_them()
    {
        await using var fixture = await WorkspaceFixture.OpenAsync();
        var toolbar = new MessageListToolbarViewModel(fixture.Workspace);

        Assert.True(toolbar.CanCheckAll);
        Assert.False(toolbar.AllChecked);
        fixture.Rows[0].IsSelected = true;
        Assert.Null(toolbar.AllChecked);

        toolbar.ToggleAll();
        Assert.True(toolbar.AllChecked);
        toolbar.ToggleAll();
        Assert.False(toolbar.AllChecked);

        await fixture.Workspace.Browse.SelectAsync(fixture.Topic, deadLetter: false);
        Assert.False(toolbar.CanCheckAll);
    }

    [Fact]
    public async Task The_check_all_box_counts_only_the_rows_the_filters_show()
    {
        await using var fixture = await WorkspaceFixture.OpenAsync();
        var toolbar = new MessageListToolbarViewModel(fixture.Workspace);
        var filters = new MessageListFilterViewModel(fixture.Workspace);
        filters.Bar.BeginAdd();
        filters.Bar.EditProperty = filters.Bar.Properties.Single(property => property.Id == "application:tenant");
        filters.Bar.EditValues.Single(choice => choice.Value == "contoso").IsChecked = true;
        filters.Bar.Apply(); // Only the first of the three rows is shown.

        toolbar.ToggleAll();
        Assert.True(toolbar.AllChecked);
        toolbar.ToggleAll();
        Assert.False(toolbar.AllChecked);
        Assert.Equal(0, fixture.Workspace.Browse.SelectedCount);
    }

    [Fact]
    public async Task Shift_click_checks_everything_between_two_rows_in_view_order_and_ctrl_click_toggles_one()
    {
        await using var fixture = await WorkspaceFixture.OpenAsync();
        var toolbar = new MessageListToolbarViewModel(fixture.Workspace);
        var viewOrder = fixture.Rows.Reverse().ToArray();
        fixture.Rows[0].IsSelected = true;

        toolbar.CheckRange(viewOrder, viewOrder[0], viewOrder[1]);
        Assert.Equal([false, true, true], fixture.Rows.Select(row => row.IsSelected));

        toolbar.CheckRange(viewOrder, viewOrder[2], viewOrder[1]);
        Assert.Equal([true, true, false], fixture.Rows.Select(row => row.IsSelected));

        toolbar.ToggleChecked(fixture.Rows[1]);
        Assert.Equal([true, false, false], fixture.Rows.Select(row => row.IsSelected));
    }

    [Fact]
    public async Task Checking_all_messages_announces_one_change_for_the_whole_list()
    {
        await using var fixture = await WorkspaceFixture.OpenAsync();
        var toolbar = new MessageListToolbarViewModel(fixture.Workspace);
        int changes = 0;
        fixture.Workspace.Surface.PropertyChanged += (_, _) => changes++;

        toolbar.ToggleAll();
        Assert.Equal((1, 3), (changes, fixture.Workspace.Surface.SelectedCount));

        await fixture.Workspace.Search.StartAsync("checkout*", defaultMessageId: true);
        changes = 0;
        toolbar.ToggleAll();
        Assert.Equal((1, 3), (changes, fixture.Workspace.Surface.SelectedCount));
    }

    [Fact]
    public async Task Many_outcomes_are_logged_with_one_announcement_and_keep_the_latest_hundred()
    {
        await using var fixture = await WorkspaceFixture.OpenAsync();
        int changes = 0;
        fixture.Workspace.Activity.CollectionChanged += (_, _) => changes++;

        fixture.Workspace.LogAll(Enumerable.Range(1, 250).Select(line => ("Line " + line, line % 2 == 0)));

        Assert.Equal(1, changes);
        Assert.Equal(Enumerable.Range(151, 100).Select(line => "Line " + line), fixture.Log);
        Assert.Equal((true, "Line 250"), (fixture.Workspace.Activity[^1].Warning, fixture.Workspace.Status));
        fixture.Workspace.LogAll([("Last", false)]);
        Assert.Equal(("Line 152", "Last", 100), (fixture.Log[0], fixture.Log[^1], fixture.Log.Count));
    }

    [Fact]
    public async Task A_read_saves_only_changed_preferences_and_retries_a_failed_save()
    {
        await using var fixture = await WorkspaceFixture.OpenAsync();
        var workspace = fixture.Workspace;
        await workspace.RunReadAsync(workspace.Browse.RefreshAsync);
        int saves = 0;
        fixture.Store.BeforeSave = () => { saves++; return Task.CompletedTask; };

        await workspace.RunReadAsync(workspace.Browse.RefreshAsync);
        Assert.Equal(0, saves);
        await workspace.RunReadAsync(() => workspace.Browse.SelectAsync(fixture.Topic, deadLetter: false));
        Assert.Equal((1, fixture.Topic.Path), (saves, fixture.Store.Saved.SelectedEntityPath));

        fixture.Store.BeforeSave = () => throw new InvalidOperationException();
        await workspace.RunReadAsync(() => workspace.Browse.SelectAsync(fixture.Queue, deadLetter: true));
        fixture.Store.BeforeSave = () => { saves++; return Task.CompletedTask; };
        await workspace.RunReadAsync(workspace.Browse.RefreshAsync);
        Assert.Equal((2, fixture.Queue.Path), (saves, fixture.Store.Saved.SelectedEntityPath));
    }

    [Fact]
    public async Task The_bucket_tabs_browse_the_selected_entity_but_not_while_searching()
    {
        await using var fixture = await WorkspaceFixture.OpenAsync();
        var toolbar = new MessageListToolbarViewModel(fixture.Workspace);

        Assert.True(await toolbar.SelectBucketAsync(deadLetter: false));
        Assert.False(fixture.Workspace.Surface.IsDeadLetter);

        await fixture.Workspace.Search.StartAsync("checkout*", defaultMessageId: true);
        Assert.False(await toolbar.SelectBucketAsync(deadLetter: true));
        Assert.False(fixture.Workspace.Browse.IsDeadLetter);
    }

    [Fact]
    public async Task Refresh_and_load_more_read_the_browsed_messages_or_the_search()
    {
        await using var fixture = await WorkspaceFixture.OpenAsync();
        var toolbar = new MessageListToolbarViewModel(fixture.Workspace);
        int peeks = fixture.Peeks.Count["orders"];

        await toolbar.RefreshAsync();
        Assert.True(fixture.Peeks.Count["orders"] > peeks);

        await fixture.Workspace.Search.StartAsync("checkout*", defaultMessageId: true);
        long revision = fixture.Workspace.Search.Revision;
        await toolbar.RefreshAsync();
        Assert.True(fixture.Workspace.Search.Revision > revision);

    }

    [Fact]
    public async Task Continuing_a_search_adds_the_new_matches_without_rebuilding_the_list()
    {
        await using var fixture = await WorkspaceFixture.OpenAsync();
        await fixture.Workspace.ApplyPreferencesAsync(fixture.Workspace.Preferences with { SearchDeliveryBudget = 1 });
        var toolbar = new MessageListToolbarViewModel(fixture.Workspace);
        await fixture.Workspace.Search.StartAsync("checkout*", defaultMessageId: true);
        var first = fixture.Workspace.Search.Messages.ToArray();
        var changes = new List<System.Collections.Specialized.NotifyCollectionChangedAction>();
        fixture.Workspace.Search.Messages.CollectionChanged += (_, e) => changes.Add(e.Action);

        while (!fixture.Workspace.Search.IsComplete) await toolbar.LoadMoreAsync();

        Assert.Equal(3, fixture.Workspace.Search.Messages.Count);
        Assert.Equal(first, fixture.Workspace.Search.Messages.Take(first.Length));
        Assert.All(changes, action => Assert.Equal(System.Collections.Specialized.NotifyCollectionChangedAction.Add, action));
    }

    [Fact]
    public async Task Load_more_continues_a_stopped_search()
    {
        await using var fixture = await WorkspaceFixture.OpenAsync();
        var toolbar = new MessageListToolbarViewModel(fixture.Workspace);
        var held = fixture.Gate();
        fixture.Peeks.BeforePeek = () => held.Task;
        Task searching = fixture.Workspace.Search.StartAsync("checkout*", defaultMessageId: true);
        fixture.Workspace.Search.Stop();
        await searching.WaitAsync(TimeSpan.FromSeconds(10));
        fixture.Peeks.BeforePeek = () => Task.CompletedTask;
        Assert.False(fixture.Workspace.Search.IsComplete);

        await toolbar.LoadMoreAsync();

        Assert.True(fixture.Workspace.Search.IsComplete);
        Assert.Equal(3, fixture.Workspace.Search.Messages.Count);
    }

    [Fact]
    public async Task The_interval_is_one_of_the_offered_choices_and_is_saved()
    {
        await using var fixture = await WorkspaceFixture.OpenAsync();
        var toolbar = new MessageListToolbarViewModel(fixture.Workspace);

        await toolbar.SetIntervalAsync(2);

        Assert.Equal(10, fixture.Store.Saved.AutoRefreshSeconds);
        Assert.Equal(2, toolbar.IntervalIndex);
        await toolbar.SetIntervalAsync(0);
        Assert.Equal(0, toolbar.IntervalIndex);
    }

    [Fact]
    public async Task Pausing_stops_automatic_refresh_and_says_how_to_resume()
    {
        await using var fixture = await WorkspaceFixture.OpenAsync();
        var toolbar = new MessageListToolbarViewModel(fixture.Workspace);
        await toolbar.SetIntervalAsync(1);
        Assert.Equal(TimeSpan.FromSeconds(5), toolbar.RefreshInterval(libraryVisible: false));
        Assert.Equal("Pause automatic refresh", toolbar.PauseLabel);

        toolbar.TogglePause();

        Assert.True(toolbar.IsPaused);
        Assert.Equal("Resume automatic refresh", toolbar.PauseLabel);
        Assert.Null(toolbar.RefreshInterval(false));
        toolbar.TogglePause();
        Assert.NotNull(toolbar.RefreshInterval(false));
    }

    [Fact]
    public async Task Automatic_refresh_stops_when_off_disconnected_or_while_an_unwatched_search_shows()
    {
        await using var fixture = await WorkspaceFixture.OpenAsync();
        var toolbar = new MessageListToolbarViewModel(fixture.Workspace);
        await toolbar.SetIntervalAsync(0);
        Assert.Null(toolbar.RefreshInterval(false));
        await toolbar.SetIntervalAsync(3);

        await fixture.Workspace.Search.StartAsync("checkout*", defaultMessageId: true);
        Assert.Null(toolbar.RefreshInterval(libraryVisible: false));
        Assert.Equal(TimeSpan.FromSeconds(30), toolbar.RefreshInterval(libraryVisible: true));

        var rules = new WatchRuleEditor(fixture.Workspace.Browse.Roots, []);
        rules.SetScope(fixture.Queue, deadLetter: true, enabled: true);
        await fixture.Workspace.UpdateWatchRulesAsync("profile", rules.Rules);
        Assert.Equal(TimeSpan.FromSeconds(30), toolbar.RefreshInterval(libraryVisible: false));

        await fixture.Workspace.DisconnectAsync();
        Assert.Null(toolbar.RefreshInterval(true));
    }

    [Fact]
    public async Task Stopping_automatic_refresh_ends_the_running_one_and_keeps_the_list_and_the_discovered_entities()
    {
        await using var fixture = await WorkspaceFixture.OpenAsync();
        var toolbar = new MessageListToolbarViewModel(fixture.Workspace);
        var browse = fixture.Workspace.Browse;
        var rows = fixture.Rows.ToArray();
        fixture.Peeks.BeforePeek = () => fixture.Gate().Task;
        Task refreshing = toolbar.TickAsync(libraryVisible: false);
        Assert.True(browse.IsBusy);

        toolbar.StopAutomaticRefresh();
        await refreshing.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.False(browse.IsBusy);
        Assert.Equal(rows, fixture.Rows);
        Assert.NotNull(browse.DiscoverySnapshot);
        Assert.DoesNotContain(fixture.Workspace.Activity, entry => entry.Warning);

        fixture.Peeks.BeforePeek = () => Task.CompletedTask;
        fixture.Peeks.DeadLetters = WorkspaceFixture.BrokerMessages.Skip(1).ToArray();
        fixture.OrdersDeadLetterCount = 2;
        await toolbar.TickAsync(libraryVisible: false);
        await fixture.Workspace.Browse.CurrentListCheck;
        Assert.Equal(2, fixture.Rows.Count(row => row.ObservationDetail.Length == 0));
    }

    [Fact]
    public async Task Stopping_automatic_refresh_stops_the_list_check_it_started_but_not_one_the_user_started()
    {
        await using var fixture = await WorkspaceFixture.OpenAsync();
        var toolbar = new MessageListToolbarViewModel(fixture.Workspace);
        var browse = fixture.Workspace.Browse;
        var held = fixture.Gate();
        int peeks = 0;
        fixture.Peeks.BeforePeek = () => Interlocked.Increment(ref peeks) % 2 == 1 ? Task.CompletedTask : held.Task;
        fixture.Peeks.DeadLetters = WorkspaceFixture.BrokerMessages.Skip(1).ToArray();
        fixture.OrdersDeadLetterCount = 2;

        await toolbar.RefreshAsync();
        Assert.NotNull(browse.ListCheck);
        toolbar.StopAutomaticRefresh();
        Assert.False(browse.CurrentListCheck.IsCompleted);

        browse.StopListCheck();
        await browse.CurrentListCheck.WaitAsync(TimeSpan.FromSeconds(10));
        fixture.OrdersDeadLetterCount = 1;
        await toolbar.TickAsync(libraryVisible: false);
        Assert.NotNull(browse.ListCheck);
        toolbar.StopAutomaticRefresh();
        await browse.CurrentListCheck.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Null(browse.ListCheck);
    }

    [Fact]
    public async Task Stopping_automatic_refresh_while_it_discovers_entities_keeps_the_known_ones()
    {
        await using var fixture = await WorkspaceFixture.OpenAsync();
        var toolbar = new MessageListToolbarViewModel(fixture.Workspace);
        var known = fixture.Workspace.Browse.DiscoverySnapshot;
        fixture.BeforeDiscovery = () => fixture.Gate().Task;
        Task refreshing = toolbar.TickAsync(libraryVisible: false);
        Assert.Null(fixture.Workspace.Browse.DiscoverySnapshot);

        toolbar.StopAutomaticRefresh();
        await refreshing.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.NotNull(known);
        Assert.Same(known, fixture.Workspace.Browse.DiscoverySnapshot);
        Assert.False(fixture.Workspace.Browse.IsBusy);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task Stopping_automatic_refresh_keeps_the_list_however_far_its_last_page_got(int steps)
    {
        await using var fixture = await WorkspaceFixture.OpenAsync();
        var toolbar = new MessageListToolbarViewModel(fixture.Workspace);
        var held = fixture.Gate();
        fixture.Peeks.DeadLetters = [];
        fixture.Peeks.BeforePeek = () => held.Task;
        var waiting = new WaitingWork();
        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(waiting);
        bool applied;
        try
        {
            Task refreshing = toolbar.TickAsync(libraryVisible: false);
            held.SetResult();
            for (int step = 0; step < steps && waiting.RunNext(); step++) { }
            Thread.Sleep(100); // Lets the page finish reading, so only its continuation waits.
            applied = fixture.Rows.Count(row => row.ObservationDetail.Length == 0) < 3;
            toolbar.StopAutomaticRefresh();
            while (waiting.RunNext()) { }
            Assert.True(refreshing.IsCompleted);
        }
        finally { SynchronizationContext.SetSynchronizationContext(previous); }

        if (!applied) Assert.Equal(3, fixture.Rows.Count(row => row.ObservationDetail.Length == 0));
    }

    /// <summary>Holds continuations until told to run the next one, as the UI thread's queue does.</summary>
    private sealed class WaitingWork : SynchronizationContext
    {
        private readonly System.Collections.Concurrent.BlockingCollection<Action> work = [];

        public override void Post(SendOrPostCallback callback, object? state) => work.Add(() => callback(state));

        public bool RunNext()
        {
            if (!work.TryTake(out var next, TimeSpan.FromMilliseconds(300))) return false;
            next();
            return true;
        }
    }

    [Fact]
    public async Task Browsing_another_entity_during_an_automatic_refresh_keeps_the_known_entities()
    {
        await using var fixture = await WorkspaceFixture.OpenAsync();
        var toolbar = new MessageListToolbarViewModel(fixture.Workspace);
        var known = fixture.Workspace.Browse.DiscoverySnapshot;
        fixture.BeforeDiscovery = () => fixture.Gate().Task;
        Task refreshing = toolbar.TickAsync(libraryVisible: false);

        await fixture.Workspace.Browse.SelectAsync(fixture.Subscription, deadLetter: false);
        toolbar.StopAutomaticRefresh();
        await refreshing.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Same(known, fixture.Workspace.Browse.DiscoverySnapshot);
        Assert.Same(fixture.Subscription, fixture.Workspace.Browse.SelectedEntity);
    }

    [Fact]
    public async Task Stopping_automatic_refresh_leaves_reads_the_user_started_alone()
    {
        await using var fixture = await WorkspaceFixture.OpenAsync();
        var toolbar = new MessageListToolbarViewModel(fixture.Workspace);
        await toolbar.TickAsync(libraryVisible: false);
        var held = fixture.Gate();
        fixture.Peeks.DeadLetters = WorkspaceFixture.BrokerMessages.Skip(1).ToArray();
        fixture.OrdersDeadLetterCount = 2;
        fixture.Peeks.BeforePeek = () => held.Task;
        Task refreshing = toolbar.RefreshAsync();

        toolbar.StopAutomaticRefresh();
        Assert.True(fixture.Workspace.Browse.IsBusy);
        held.SetResult();
        await refreshing.WaitAsync(TimeSpan.FromSeconds(10));
        await fixture.Workspace.Browse.CurrentListCheck;

        Assert.Equal(2, fixture.Rows.Count(row => row.ObservationDetail.Length == 0));
    }

    [Fact]
    public async Task A_tick_refreshes_the_browsed_messages_but_not_an_investigation_search()
    {
        await using var fixture = await WorkspaceFixture.OpenAsync();
        var toolbar = new MessageListToolbarViewModel(fixture.Workspace);
        int peeks = fixture.Peeks.Count["orders"];

        await toolbar.TickAsync(libraryVisible: false);
        Assert.True(fixture.Peeks.Count["orders"] > peeks);

        await fixture.Workspace.Search.StartAsync("checkout*", defaultMessageId: true);
        peeks = fixture.Peeks.Count["orders"];
        await toolbar.TickAsync(libraryVisible: false);
        Assert.Equal(peeks, fixture.Peeks.Count["orders"]);
        await toolbar.TickAsync(libraryVisible: true);
        Assert.True(fixture.Peeks.Count["orders"] > peeks);
    }
}
