using System.Collections.Specialized;
using ServiceBusWorkbench.App.Investigation;
using ServiceBusWorkbench.Core.Investigation;
using ServiceBusWorkbench.Core.ServiceBus;
using ServiceBusWorkbench.Presentation.Investigation;

namespace ServiceBusWorkbench.App.Tests;

public sealed class InvestigationBrowseTests
{
    [Fact]
    public void SetSession_exposes_connection_state_and_notifies_bindings()
    {
        EntityDiscoverySnapshot snapshot = Snapshot(Queue("orders"));
        var workflow = new MessageBrowseWorkflow();
        var changes = new List<string?>();
        workflow.PropertyChanged += (_, args) => changes.Add(args.PropertyName);

        workflow.SetSession(Session(new FakeBrowser(snapshot), new FakeMessages(), snapshot), 1);

        Assert.True(workflow.IsConnected);
        Assert.Contains(nameof(MessageBrowseWorkflow.IsConnected), changes);

        changes.Clear();
        workflow.SetSession(null, 2);

        Assert.False(workflow.IsConnected);
        Assert.Contains(nameof(MessageBrowseWorkflow.IsConnected), changes);
    }

    [Fact]
    public async Task Refresh_preserves_checked_and_focused_delivery_references_by_identity()
    {
        EntityDiscoverySnapshot snapshot = Snapshot(Queue("orders"));
        var browser = new FakeBrowser(snapshot, snapshot);
        var messages = new FakeMessages();
        messages.Set(new EntityAddress(EntityKind.Queue, "orders"), Message(1), Message(2));
        var workflow = new MessageBrowseWorkflow();
        workflow.SetSession(Session(browser, messages, snapshot), 1);
        EntityNode queue = workflow.AllEntities().Single(node => node.Name == "orders");
        await workflow.SelectAsync(queue, deadLetter: false);

        MessageRow selected = workflow.Messages.Single(row => row.Key.SequenceNumber == 1);
        MessageRow focused = workflow.Messages.Single(row => row.Key.SequenceNumber == 2);
        selected.IsSelected = true;
        workflow.FocusedMessage = focused;

        await workflow.RefreshAsync();

        Assert.Same(selected, workflow.Messages.Single(row => row.Key.SequenceNumber == 1));
        Assert.True(selected.IsSelected);
        Assert.Same(focused, workflow.Messages.Single(row => row.Key.SequenceNumber == 2));
        Assert.Equal(focused.Key, workflow.FocusedMessage?.Key);
        Assert.Same(focused, workflow.FocusedMessage);
    }

    [Fact]
    public async Task Refresh_reconciles_entity_nodes_and_preserves_expansion_filter_and_selection()
    {
        EntityDiscoverySnapshot initial = Snapshot(Queue("orders", 4), Queue("audit", 2));
        EntityDiscoverySnapshot refreshed = Snapshot(Queue("orders", 12), Queue("audit", 5));
        var browser = new FakeBrowser(refreshed);
        var workflow = new MessageBrowseWorkflow();
        workflow.SetSession(Session(browser, new FakeMessages(), initial), 1);
        EntityNode orders = workflow.AllEntities().Single(node => node.Name == "orders");
        orders.IsExpanded = false;
        workflow.FilterEntities("orders");
        await workflow.SelectAsync(orders, deadLetter: false);

        await workflow.RefreshAsync();

        EntityNode currentOrders = workflow.AllEntities().Single(node => node.Name == "orders");
        EntityNode audit = workflow.AllEntities().Single(node => node.Name == "audit");
        Assert.Same(orders, currentOrders);
        Assert.Same(currentOrders, workflow.SelectedEntity);
        Assert.False(currentOrders.IsExpanded);
        Assert.True(currentOrders.IsVisible);
        Assert.False(audit.IsVisible);
        Assert.Equal("12", currentOrders.DisplayMessageCount);
    }

    [Fact]
    public async Task Refresh_retains_checked_or_focused_deliveries_as_explicitly_unobserved()
    {
        EntityDiscoverySnapshot snapshot = Snapshot(Queue("orders", 2));
        var messages = new FakeMessages();
        var address = new EntityAddress(EntityKind.Queue, "orders");
        messages.Set(address, Message(1), Message(2));
        var workflow = new MessageBrowseWorkflow();
        workflow.SetSession(Session(new CountingBrowser(messages), messages, snapshot), 1);
        EntityNode queue = workflow.AllEntities().Single(node => node.Name == "orders");
        await workflow.SelectAsync(queue, deadLetter: false);
        MessageRow checkedRow = workflow.Messages.Single(row => row.Key.SequenceNumber == 1);
        MessageRow focusedRow = workflow.Messages.Single(row => row.Key.SequenceNumber == 2);
        checkedRow.IsSelected = true;
        workflow.FocusedMessage = focusedRow;
        messages.Set(address, Message(2));

        await workflow.RefreshAsync();
        await workflow.CurrentListCheck;

        Assert.Same(checkedRow, workflow.Messages.Single(row => row.Key.SequenceNumber == 1));
        Assert.True(checkedRow.IsSelected);
        Assert.Equal("Active", checkedRow.StateLabel);
        Assert.Contains("not returned by the broker", checkedRow.ObservationDetail, StringComparison.Ordinal);
        Assert.Same(focusedRow, workflow.FocusedMessage);
        Assert.Same(focusedRow, workflow.Messages.Single(row => row.Key.SequenceNumber == 2));
        Assert.Empty(focusedRow.ObservationDetail);
    }

    [Fact]
    public async Task Refresh_clears_deliveries_when_the_selected_entity_is_gone()
    {
        EntityDiscoverySnapshot initial = Snapshot(Queue("orders"));
        EntityDiscoverySnapshot afterRemoval = Snapshot();
        var browser = new FakeBrowser(afterRemoval);
        var messages = new FakeMessages();
        messages.Set(new EntityAddress(EntityKind.Queue, "orders"), Message(1));
        var workflow = new MessageBrowseWorkflow();
        workflow.SetSession(Session(browser, messages, initial), 1);
        EntityNode queue = workflow.AllEntities().Single(node => node.Name == "orders");
        await workflow.SelectAsync(queue, deadLetter: false);
        workflow.FocusedMessage = workflow.Messages.Single();

        await workflow.RefreshAsync();

        Assert.Null(workflow.SelectedEntity);
        Assert.Null(workflow.FocusedMessage);
        Assert.Empty(workflow.Messages);
        Assert.False(workflow.CanLoadMore);
    }

    [Fact]
    public async Task Incomplete_refresh_retains_selected_scope_and_rows_with_stale_counts()
    {
        EntityDiscoverySnapshot initial = Snapshot(Queue("orders", 4));
        EntityDiscoverySnapshot incomplete = SnapshotWithStatus(false);
        var browser = new FakeBrowser(incomplete);
        var messages = new FakeMessages();
        var address = new EntityAddress(EntityKind.Queue, "orders");
        messages.Set(address, Message(1));
        var workflow = new MessageBrowseWorkflow();
        workflow.SetSession(Session(browser, messages, initial), 1);
        EntityNode orders = workflow.AllEntities().Single(node => node.Name == "orders");
        await workflow.SelectAsync(orders, deadLetter: false);
        MessageRow row = Assert.Single(workflow.Messages);
        row.IsSelected = true;
        workflow.FocusedMessage = row;

        await workflow.RefreshAsync();

        Assert.Same(orders, workflow.SelectedEntity);
        Assert.Same(row, workflow.FocusedMessage);
        Assert.Same(row, Assert.Single(workflow.Messages));
        Assert.True(row.IsSelected);
        Assert.Equal("—", orders.DisplayMessageCount);
        Assert.Contains("Discovery incomplete", orders.ActiveCountDetail, StringComparison.Ordinal);
        Assert.Contains("not returned", orders.DlqCountDetail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Scope_switch_prevents_a_late_refresh_from_replacing_new_rows()
    {
        EntityAddress oldAddress = new(EntityKind.Queue, "old");
        EntityAddress newAddress = new(EntityKind.Queue, "new");
        EntityDiscoverySnapshot snapshot = Snapshot(Queue("old"), Queue("new"));
        var browser = new FakeBrowser(snapshot, snapshot);
        var messages = new FakeMessages();
        messages.Set(oldAddress, Message(1));
        messages.Set(newAddress, Message(2));
        var oldPeekStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseOldPeek = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var workflow = new MessageBrowseWorkflow();
        workflow.SetSession(Session(browser, messages, snapshot), 1);
        EntityNode oldNode = workflow.AllEntities().Single(node => node.Name == "old");
        EntityNode newNode = workflow.AllEntities().Single(node => node.Name == "new");
        await workflow.SelectAsync(oldNode, deadLetter: false);
        messages.BlockNext(oldAddress, oldPeekStarted, releaseOldPeek);

        Task refresh = workflow.RefreshAsync();
        await oldPeekStarted.Task;
        Task select = workflow.SelectAsync(newNode, deadLetter: false);
        await select;
        releaseOldPeek.SetResult(true);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await refresh);

        Assert.Equal(newAddress, workflow.SelectedEntity?.Address);
        Assert.Equal(new[] { 2L }, workflow.Messages.Select(row => row.Key.SequenceNumber));
    }

    [Fact]
    public async Task Refresh_changes_only_the_rows_that_left_arrived_or_are_kept_unobserved()
    {
        var (workflow, messages, _) = await BrowsingAsync(Sequence(1, 40), countsFollowMessages: true);
        workflow.Messages[2].IsSelected = true;
        MessageRow stays = workflow.Messages[20];
        messages.Set(Orders, Sequence(6, 45));
        workflow.FocusedMessage = workflow.Messages[10];
        var changes = new List<NotifyCollectionChangedAction>();
        workflow.Messages.CollectionChanged += (_, e) => changes.Add(e.Action);

        await workflow.RefreshAsync();
        await workflow.CurrentListCheck;

        // The checked row that left stays where it was, marked as no longer observed.
        Assert.Equal([3L, .. Enumerable.Range(6, 40).Select(value => (long)value)], workflow.Messages.Select(row => row.Key.SequenceNumber));
        Assert.NotEmpty(workflow.Messages[0].ObservationDetail);
        Assert.Same(stays, workflow.Messages.Single(row => row.Key.SequenceNumber == 21));
        Assert.Equal((4, 5), (changes.Count(action => action == NotifyCollectionChangedAction.Remove),
            changes.Count(action => action == NotifyCollectionChangedAction.Add)));
        Assert.Equal(9, changes.Count);
    }

    [Fact]
    public async Task Refresh_follows_removals_and_arrivals_and_keeps_listening_to_exactly_the_listed_rows()
    {
        var random = new Random(7);
        for (int round = 0; round < 200; round++)
        {
            var (workflow, messages, _) = await BrowsingAsync(Sequence(1, 12).Where(_ => random.Next(3) > 0).ToArray(),
                countsFollowMessages: true);
            var before = workflow.Messages.ToArray();
            var after = before.Select(row => row.Delivery.Message).Where(_ => random.Next(3) > 0)
                .Concat(Sequence(13, 20).Where(_ => random.Next(2) > 0)).ToArray();
            messages.Set(Orders, after);
            workflow.FocusedMessage = null;

            await workflow.RefreshAsync();
            await workflow.CurrentListCheck;

            Assert.Equal(after.Select(message => message.SequenceNumber),
                workflow.Messages.Where(row => row.ObservationDetail.Length == 0).Select(row => row.Key.SequenceNumber));
            // Nothing is checked, so only the row focused on its own may stay after leaving the broker.
            Assert.All(workflow.Messages.Where(row => row.ObservationDetail.Length > 0),
                row => Assert.Same(workflow.FocusedMessage, row));
            int announced = 0;
            workflow.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(workflow.SelectedCount)) announced++; };
            foreach (var row in workflow.Messages) row.IsSelected = true;
            Assert.Equal(workflow.Messages.Count, announced);
            foreach (var row in before.Except(workflow.Messages)) row.IsSelected = true;
            Assert.Equal(workflow.Messages.Count, announced);
        }
    }

    [Fact]
    public async Task Thousands_of_removed_rows_leave_without_redrawing_the_list_and_keep_the_focus()
    {
        var (workflow, messages, _) = await BrowsingAsync(Sequence(1, 3000), countsFollowMessages: true);
        while (workflow.Messages.Count < 3000) await workflow.LoadMoreAsync();
        MessageRow kept = workflow.Messages[2500], left = workflow.Messages[0];
        workflow.FocusedMessage = kept;
        var changes = new List<NotifyCollectionChangedAction>();
        workflow.Messages.CollectionChanged += (_, e) => changes.Add(e.Action);
        messages.Set(Orders, Sequence(1001, 3000));

        await workflow.RefreshAsync();
        await workflow.CurrentListCheck;

        Assert.Equal(Enumerable.Repeat(NotifyCollectionChangedAction.Remove, 1000), changes);
        Assert.Equal(Enumerable.Range(1001, 2000).Select(value => (long)value), workflow.Messages.Select(row => row.Key.SequenceNumber));
        Assert.Same(kept, workflow.FocusedMessage);
        int announced = 0;
        workflow.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(workflow.SelectedCount)) announced++; };
        left.IsSelected = true;
        kept.IsSelected = true;
        workflow.Messages[^1].IsSelected = true;
        Assert.Equal(2, announced);

        changes.Clear();
        workflow.ForgetDeleted(workflow.Messages.Take(1500).Select(row => row.Key).ToHashSet());
        Assert.Equal([NotifyCollectionChangedAction.Reset], changes);
        Assert.Equal(500, workflow.Messages.Count);
        Assert.Equal(2501L, workflow.FocusedMessage!.Key.SequenceNumber);
    }

    [Fact]
    public async Task A_long_refresh_gives_each_page_its_own_timeout()
    {
        var clock = new AdvancingClock();
        var (workflow, messages, _) = await BrowsingAsync(Sequence(1, 600), clock);
        while (workflow.Messages.Count < 600) await workflow.LoadMoreAsync();
        messages.BeforePeek = () => clock.Advance(TimeSpan.FromSeconds(14));
        messages.Set(Orders, Sequence(1, 601));

        await workflow.RefreshAsync();
        Assert.Equal(600, workflow.Messages.Count);
        Assert.True(workflow.CanLoadMore);
    }

    [Fact]
    public async Task A_refresh_stops_when_one_page_takes_longer_than_its_timeout()
    {
        var clock = new AdvancingClock();
        var (workflow, messages, _) = await BrowsingAsync(Sequence(1, 3), clock);
        messages.BeforePeek = () => clock.Advance(TimeSpan.FromSeconds(31));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(workflow.RefreshAsync);
        Assert.Equal(3, workflow.Messages.Count);
        Assert.False(workflow.IsBusy);
    }

    [Fact]
    public async Task Loading_fails_with_a_timeout_that_says_why_when_one_page_takes_longer_than_its_timeout()
    {
        var clock = new AdvancingClock();
        var (workflow, messages, _) = await BrowsingAsync(Sequence(1, 300), clock);
        messages.BeforePeek = () => clock.Advance(TimeSpan.FromSeconds(31));

        var failure = await Assert.ThrowsAsync<TimeoutException>(
            () => workflow.LoadPagesAsync(_ => true, CancellationToken.None));
        Assert.Equal("The list could not be loaded further: the broker did not send the next page in time.", failure.Message);
        Assert.Equal(200, workflow.Messages.Count);
        Assert.False(workflow.IsBusy);
    }

    [Fact]
    public async Task A_background_refresh_skips_only_the_watched_entity_whose_page_takes_too_long()
    {
        var clock = new AdvancingClock();
        EntityDiscoverySnapshot snapshot = Snapshot(Queue("slow"), Queue("orders"));
        var messages = new FakeMessages();
        messages.Set(Orders, Sequence(1, 3));
        var workflow = new MessageBrowseWorkflow(clock);
        workflow.SetSession(Session(new FakeBrowser(snapshot), messages, snapshot), 1);
        workflow.SetWatchRules([new(WatchScopeResolver.QueueScopeKey("slow"), true, false),
            new(WatchScopeResolver.QueueScopeKey("orders"), true, false)]);
        var warnings = new List<string>();
        workflow.BackgroundRefreshWarning += warnings.Add;
        int peeks = 0;
        messages.BeforePeek = () => { if (++peeks == 1) clock.Advance(TimeSpan.FromSeconds(31)); };

        await workflow.RefreshBackgroundAsync(refreshSelected: false);

        Assert.Contains("failed for slow", Assert.Single(warnings), StringComparison.Ordinal);
        int afterRefresh = peeks;
        await workflow.SelectAsync(workflow.AllEntities().Single(node => node.Name == "orders"), deadLetter: false);
        Assert.Equal(3, workflow.Messages.Count);
        Assert.Equal(afterRefresh, peeks);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Stopping_a_background_refresh_reads_no_further_entity_and_warns_about_none(bool brokerFails)
    {
        EntityDiscoverySnapshot snapshot = Snapshot(Queue("first"), Queue("orders"));
        var messages = new FakeMessages();
        var workflow = new MessageBrowseWorkflow();
        workflow.SetSession(Session(new FakeBrowser(snapshot), messages, snapshot), 1);
        workflow.SetWatchRules([new(WatchScopeResolver.QueueScopeKey("first"), true, false),
            new(WatchScopeResolver.QueueScopeKey("orders"), true, false)]);
        var warnings = new List<string>();
        workflow.BackgroundRefreshWarning += warnings.Add;
        int peeks = 0;
        messages.BeforePeek = () =>
        {
            peeks++;
            workflow.CancelBackgroundRefresh();
            if (brokerFails) throw new InvalidOperationException("The connection closed.");
        };

        await workflow.RefreshBackgroundAsync(refreshSelected: false);

        Assert.Equal(1, peeks);
        Assert.Empty(warnings);
    }

    private static readonly EntityAddress Orders = new(EntityKind.Queue, "orders");

    private static ExplorerMessage[] Sequence(int first, int last) =>
        Enumerable.Range(first, last - first + 1).Select(sequence => Message(sequence)).ToArray();

    /// <param name="countsFollowMessages">Discovery reports the queue's Active count from its messages, as Azure does.</param>
    private static async Task<(MessageBrowseWorkflow Workflow, FakeMessages Messages, EntityNode Queue)> BrowsingAsync(
        ExplorerMessage[] initial, TimeProvider? clock = null, bool countsFollowMessages = false)
    {
        var messages = new FakeMessages();
        messages.Set(Orders, initial);
        EntityDiscoverySnapshot snapshot = Snapshot(Queue("orders", countsFollowMessages ? initial.Length : 0));
        IInvestigationEntityBrowser browser = countsFollowMessages ? new CountingBrowser(messages) : new FakeBrowser(snapshot);
        var workflow = new MessageBrowseWorkflow(clock);
        workflow.SetPreferences(new WorkspacePreferences { QueuePageSize = 200 });
        workflow.SetSession(Session(browser, messages, snapshot), 1);
        EntityNode queue = workflow.AllEntities().Single(node => node.Name == "orders");
        await workflow.SelectAsync(queue, deadLetter: false);
        return (workflow, messages, queue);
    }

    /// <summary>A clock that moves only when told to, firing the timers that came due.</summary>
    private sealed class AdvancingClock : TimeProvider
    {
        private readonly List<Timer> timers = [];
        private DateTimeOffset now = DateTimeOffset.UnixEpoch;

        public override DateTimeOffset GetUtcNow() => now;

        public void Advance(TimeSpan time)
        {
            now += time;
            foreach (var timer in timers.Where(timer => timer.DueAt <= now).ToArray()) timer.Fire();
        }

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new Timer(this, () => callback(state));
            timer.Change(dueTime, period);
            timers.Add(timer);
            return timer;
        }

        private sealed class Timer(AdvancingClock clock, Action callback) : ITimer
        {
            public DateTimeOffset? DueAt { get; private set; }

            public void Fire()
            {
                DueAt = null;
                callback();
            }

            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                DueAt = dueTime == Timeout.InfiniteTimeSpan ? null : clock.now + dueTime;
                return true;
            }

            public void Dispose() => DueAt = null;

            public ValueTask DisposeAsync()
            {
                Dispose();
                return ValueTask.CompletedTask;
            }
        }
    }

    private static BrokerSession Session(
        IInvestigationEntityBrowser browser,
        FakeMessages messages,
        EntityDiscoverySnapshot snapshot)
        => new(null!, browser, messages, snapshot, null);

    private static EntityDiscoverySnapshot Snapshot(params ServiceBusEntityNode[] entities)
        => SnapshotWithStatus(true, entities);

    private static EntityDiscoverySnapshot SnapshotWithStatus(bool isComplete, params ServiceBusEntityNode[] entities)
        => new(
            entities.Select(entity => new EntityObservation(
                entity,
                new EntityCountObservation(
                    new(entity.Counts.ActiveMessageCount, CountAvailability.Known),
                    new(entity.Counts.DeadLetterMessageCount, CountAvailability.Known),
                    new(entity.Counts.ScheduledMessageCount, CountAvailability.Known)))).ToArray(),
            DateTimeOffset.UtcNow,
            IsComplete: isComplete,
            Issues: []);

    private static ServiceBusEntityNode Queue(string name, long active = 0)
        => new(
            EntityKind.Queue,
            name,
            null,
            new EntityRuntimeCounts(active, 0, 0, active),
            new EntityMetadata(name, "Active", null, null, null, null, null, null, null));

    private static ExplorerMessage Message(long sequence)
        => new(
            $"message-{sequence}",
            sequence,
            $"body-{sequence}",
            7,
            null,
            null,
            0,
            null,
            null,
            null,
            null,
            new Dictionary<string, object?>(),
            new Dictionary<string, object?>());

    private sealed class CountingBrowser(FakeMessages messages) : IInvestigationEntityBrowser
    {
        public Task<EntityDiscoverySnapshot> DiscoverAsync(CancellationToken cancellationToken) =>
            Task.FromResult(Snapshot(Queue("orders", messages.CountOf(Orders))));
    }

    private sealed class FakeBrowser(params EntityDiscoverySnapshot[] snapshots) : IInvestigationEntityBrowser
    {
        private int index;

        public Task<EntityDiscoverySnapshot> DiscoverAsync(CancellationToken cancellationToken)
        {
            int current = Math.Min(index++, snapshots.Length - 1);
            return Task.FromResult(snapshots[current]);
        }
    }

    private sealed class FakeMessages : IServiceBusMessageService
    {
        private readonly Dictionary<EntityAddress, IReadOnlyList<ExplorerMessage>> messages = [];
        private EntityAddress? blockedAddress;
        private TaskCompletionSource<bool>? blockedStarted;
        private TaskCompletionSource<bool>? releaseBlocked;

        /// <summary>Runs before each peek.</summary>
        public Action BeforePeek { get; set; } = () => { };

        public void Set(EntityAddress address, params ExplorerMessage[] values) => messages[address] = values;

        public int CountOf(EntityAddress address) => messages.TryGetValue(address, out var values) ? values.Count : 0;

        public void BlockNext(
            EntityAddress address,
            TaskCompletionSource<bool> started,
            TaskCompletionSource<bool> release)
        {
            blockedAddress = address;
            blockedStarted = started;
            releaseBlocked = release;
        }

        public async Task<IReadOnlyList<ExplorerMessage>> PeekMessagesAsync(
            EntityAddress address,
            MessageBucket bucket,
            int take,
            long? fromSequenceNumber,
            CancellationToken cancellationToken)
        {
            if (address == blockedAddress)
            {
                blockedAddress = null;
                blockedStarted!.SetResult(true);
                await releaseBlocked!.Task;
            }

            BeforePeek();
            cancellationToken.ThrowIfCancellationRequested();
            return messages.TryGetValue(address, out IReadOnlyList<ExplorerMessage>? source)
                ? source.Where(message => fromSequenceNumber is null || message.SequenceNumber >= fromSequenceNumber.Value).Take(take).ToList()
                : [];
        }

        public Task SendMessageAsync(SendMessageCommand command, CancellationToken cancellationToken)
            => Task.CompletedTask;
    }
}
