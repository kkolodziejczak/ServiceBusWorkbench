using Azure.Messaging.ServiceBus;
using Azure.Messaging.ServiceBus.Administration;
using ServiceBusWorkbench.Core.Connection;
using ServiceBusWorkbench.Core.Investigation;
using ServiceBusWorkbench.Core.ServiceBus;
using ServiceBusWorkbench.Presentation.Investigation;

namespace ServiceBusWorkbench.Presentation.Tests;

// #71, List check 1 v1: a refresh reads only the messages after the last loaded one, and a check of the loaded list runs
// in the background only when the broker's count says the list is out of date.
public sealed class LargeListRefreshTests
{
    private static readonly EntityAddress Orders = new(EntityKind.Queue, "orders");

    [Fact]
    public async Task Refresh_of_a_fully_loaded_list_reads_only_the_messages_after_the_last_loaded_one()
    {
        var broker = new Broker();
        broker.Put(Orders, Range(1, 300));
        var workflow = await LoadAllAsync(broker);
        broker.Put(Orders, 301, 302);
        broker.Requests.Clear();

        await workflow.RefreshAsync();
        await workflow.CurrentListCheck;

        Assert.Equal(Range(1, 302), Sequences(workflow));
        Assert.All(broker.Requests, request => Assert.True(request.From >= 301, $"Read from {request.From}."));
        Assert.Null(workflow.ListCheck);
    }

    [Fact]
    public async Task A_message_removed_elsewhere_leaves_the_list_when_the_check_reaches_it()
    {
        var broker = new Broker();
        broker.Put(Orders, Range(1, 300));
        var workflow = await LoadAllAsync(broker);
        broker.Remove(Orders, 150);

        await workflow.RefreshAsync();
        await workflow.CurrentListCheck;

        Assert.Equal(Range(1, 300).Where(sequence => sequence != 150), Sequences(workflow));
        Assert.Null(workflow.ListCheck);
    }

    [Fact]
    public async Task A_message_dead_lettered_into_the_middle_of_the_list_appears_in_place_after_the_check()
    {
        // A dead-lettered message keeps the sequence number it had in the queue, so it can land before loaded ones.
        var broker = new Broker();
        broker.Put(Orders, Range(1, 300).Where(sequence => sequence != 150).ToArray());
        var workflow = await LoadAllAsync(broker);
        broker.Put(Orders, 150);

        await workflow.RefreshAsync();
        await workflow.CurrentListCheck;

        Assert.Equal(Range(1, 300), Sequences(workflow));
    }

    [Fact]
    public async Task As_many_removed_as_arrived_still_starts_a_check()
    {
        var broker = new Broker();
        broker.Put(Orders, Range(1, 300));
        var workflow = await LoadAllAsync(broker);
        broker.Remove(Orders, Range(1, 60));
        broker.Put(Orders, Range(301, 360));

        await workflow.RefreshAsync();
        await workflow.CurrentListCheck;

        // The focused first message stays, marked as no longer observed, as a refresh always kept it.
        Assert.Equal([1L, .. Range(61, 350)], Sequences(workflow));
        Assert.NotEmpty(workflow.Messages[0].ObservationDetail);
        Assert.True(workflow.CanLoadMore);
    }

    [Fact]
    public async Task A_finished_check_does_not_start_again_while_the_count_stays_the_same()
    {
        // The count can differ from what a peek lists for good, as deferred messages make it for a main queue.
        var broker = new Broker { CountOffset = 1 };
        broker.Put(Orders, Range(1, 300));
        var workflow = await LoadAllAsync(broker);
        await workflow.RefreshAsync();
        await workflow.CurrentListCheck;
        broker.Requests.Clear();

        await workflow.RefreshAsync();

        Assert.Null(workflow.ListCheck);
        Assert.All(broker.Requests, request => Assert.True(request.From >= 301, $"Read from {request.From}."));
    }

    [Fact]
    public async Task A_gone_row_kept_while_checked_leaves_at_the_next_refresh_once_unchecked()
    {
        var broker = new Broker();
        broker.Put(Orders, Range(1, 300));
        var workflow = await LoadAllAsync(broker);
        var row = workflow.Messages.Single(candidate => candidate.Key.SequenceNumber == 150);
        row.IsSelected = true;
        broker.Remove(Orders, 150);
        await workflow.RefreshAsync();
        await workflow.CurrentListCheck;
        Assert.Contains(row, workflow.Messages);

        row.IsSelected = false;
        await workflow.RefreshAsync();

        Assert.DoesNotContain(row, workflow.Messages);
    }

    [Fact]
    public async Task A_broker_that_sends_older_messages_again_cannot_keep_the_check_reading()
    {
        var broker = new Broker();
        broker.Put(Orders, Range(1, 300));
        var workflow = await LoadAllAsync(broker);
        broker.Remove(Orders, 290);
        broker.IgnoresFrom = true;

        await workflow.RefreshAsync();
        await workflow.CurrentListCheck.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Null(workflow.ListCheck);
    }

    [Fact]
    public async Task A_message_dead_lettered_before_a_removed_last_one_is_still_found()
    {
        var broker = new Broker();
        broker.Put(Orders, 10, 30);
        var workflow = await LoadAllAsync(broker);
        broker.Remove(Orders, 30);
        await workflow.RefreshAsync();
        await workflow.CurrentListCheck;
        Assert.Equal([10L], Sequences(workflow));

        broker.Put(Orders, 20);
        await workflow.RefreshAsync();
        await workflow.CurrentListCheck;

        Assert.Equal([10L, 20L], Sequences(workflow));
    }

    [Fact]
    public async Task Stop_ends_the_check_and_keeps_the_list()
    {
        var broker = new Broker();
        broker.Put(Orders, Range(1, 300));
        var workflow = await LoadAllAsync(broker);
        broker.Remove(Orders, 290);
        var reached = broker.BlockFrom(Orders, 201);

        Task refresh = workflow.RefreshAsync();
        try
        {
            await reached.WaitAsync(TimeSpan.FromSeconds(5));
            workflow.StopListCheck();
            await workflow.CurrentListCheck.WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally { broker.Release(); }
        await refresh;

        Assert.Null(workflow.ListCheck);
        Assert.Contains(290L, Sequences(workflow));
        Assert.Equal(300, workflow.Messages.Count);
    }

    [Fact]
    public async Task A_stopped_check_starts_again_only_when_the_count_changes()
    {
        var broker = new Broker();
        broker.Put(Orders, Range(1, 300));
        var workflow = await LoadAllAsync(broker);
        broker.Remove(Orders, 290);
        var reached = broker.BlockFrom(Orders, 201);
        Task refresh = workflow.RefreshAsync();
        try
        {
            await reached.WaitAsync(TimeSpan.FromSeconds(5));
            workflow.StopListCheck();
        }
        finally { broker.Release(); }
        await refresh;
        await workflow.CurrentListCheck;

        broker.Requests.Clear();
        await workflow.RefreshAsync();
        await workflow.CurrentListCheck;
        Assert.Contains(290L, Sequences(workflow));
        Assert.All(broker.Requests, request => Assert.True(request.From >= 301, $"Read from {request.From}."));

        broker.Remove(Orders, 10);
        await workflow.RefreshAsync();
        await workflow.CurrentListCheck;
        Assert.DoesNotContain(10L, Sequences(workflow));
        Assert.DoesNotContain(290L, Sequences(workflow));
    }

    [Fact]
    public async Task The_check_reports_how_far_it_has_read()
    {
        var broker = new Broker();
        broker.Put(Orders, Range(1, 300));
        var workflow = await LoadAllAsync(broker);
        broker.Remove(Orders, 290);
        var reached = broker.BlockFrom(Orders, 201);

        Task refresh = workflow.RefreshAsync();
        try
        {
            await reached.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(new ListCheckProgress(200, 299), workflow.ListCheck);
        }
        finally { broker.Release(); }
        await refresh;
        await workflow.CurrentListCheck;
    }

    [Fact]
    public async Task Deleting_through_the_app_does_not_start_a_check()
    {
        var broker = new Broker();
        broker.Put(Orders, Range(1, 300));
        var workflow = await LoadAllAsync(broker);
        var deleted = workflow.Messages.Where(row => row.Key.SequenceNumber is 10 or 20).Select(row => row.Key).ToHashSet();
        broker.Remove(Orders, 10, 20);
        workflow.ForgetDeleted(deleted);
        broker.Requests.Clear();

        await workflow.RefreshAsync();

        Assert.Null(workflow.ListCheck);
        Assert.All(broker.Requests, request => Assert.True(request.From >= 301));
    }

    [Fact]
    public async Task A_partly_loaded_list_is_checked_only_when_its_count_changes()
    {
        var broker = new Broker();
        broker.Put(Orders, Range(1, 300));
        var workflow = await OpenAsync(broker);
        Assert.Equal(50, workflow.Messages.Count);
        broker.Requests.Clear();

        await workflow.RefreshAsync();
        Assert.Null(workflow.ListCheck);
        Assert.Empty(broker.Requests);

        broker.Remove(Orders, 20);
        await workflow.RefreshAsync();
        await workflow.CurrentListCheck;

        Assert.DoesNotContain(20L, Sequences(workflow));
        Assert.True(workflow.CanLoadMore);
        // The check reads the loaded part, one page of 200, not the whole queue.
        Assert.All(broker.Requests, request => Assert.True(request.From is null or <= 200, $"Read from {request.From}."));
    }

    [Fact]
    public async Task On_the_emulator_the_count_removes_messages_that_are_gone_without_a_check()
    {
        var broker = new Broker();
        broker.Put(Orders, Range(1, 300));
        var workflow = await LoadAllAsync(broker, runtimeCounts: false);
        broker.Remove(Orders, 150);

        await workflow.RefreshAsync();
        Assert.Null(workflow.ListCheck);
        await workflow.CountsIdle;

        Assert.DoesNotContain(150L, Sequences(workflow));
    }

    [Fact]
    public async Task On_the_emulator_the_count_adds_a_message_dead_lettered_into_the_middle()
    {
        var broker = new Broker();
        broker.Put(Orders, Range(1, 300).Where(sequence => sequence != 150).ToArray());
        var workflow = await LoadAllAsync(broker, runtimeCounts: false);
        broker.Put(Orders, 150);

        await workflow.RefreshAsync();
        await workflow.CountsIdle;

        Assert.Equal(Range(1, 300), Sequences(workflow));
    }

    private static async Task<MessageBrowseWorkflow> OpenAsync(Broker broker, bool runtimeCounts = true)
    {
        var workflow = new MessageBrowseWorkflow();
        workflow.SetSession(new BrokerSession(new Factory(runtimeCounts), broker, broker, broker.Snapshot(), null), 1);
        await workflow.SelectAsync(workflow.AllEntities().Single(node => node.Address == Orders), deadLetter: true);
        await workflow.CountsIdle;
        return workflow;
    }

    private static async Task<MessageBrowseWorkflow> LoadAllAsync(Broker broker, bool runtimeCounts = true)
    {
        var workflow = await OpenAsync(broker, runtimeCounts);
        await workflow.LoadPagesAsync(_ => true, CancellationToken.None, () => DeliveryPager.MaximumPageSize);
        Assert.False(workflow.CanLoadMore);
        return workflow;
    }

    private static long[] Range(int first, int last) => Enumerable.Range(first, last - first + 1).Select(value => (long)value).ToArray();

    private static long[] Sequences(MessageBrowseWorkflow workflow) => workflow.Messages.Select(row => row.Key.SequenceNumber).ToArray();

    /// <summary>One namespace with dead-lettered messages, whose discovery counts what it holds, as Azure does.</summary>
    private sealed class Broker : IInvestigationEntityBrowser, IServiceBusMessageService
    {
        private readonly Dictionary<EntityAddress, SortedDictionary<long, ExplorerMessage>> deadLetters = [];
        private (EntityAddress Address, long From, TaskCompletionSource Reached)? block;
        private readonly TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public List<(EntityAddress Address, long? From)> Requests { get; } = [];

        /// <summary>Peeks from the first message whatever sequence number they are asked to start from.</summary>
        public bool IgnoresFrom { get; set; }

        /// <summary>Added to the count discovery reports, for messages a peek does not list.</summary>
        public long CountOffset { get; init; }

        public void Put(EntityAddress address, params long[] sequences)
        {
            var messages = Messages(address);
            foreach (long sequence in sequences) messages[sequence] = Message(sequence);
        }

        public void Remove(EntityAddress address, params long[] sequences)
        {
            foreach (long sequence in sequences) Messages(address).Remove(sequence);
        }

        public Task BlockFrom(EntityAddress address, long from)
        {
            var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            block = (address, from, reached);
            return reached.Task;
        }

        public void Release() => release.TrySetResult();

        private SortedDictionary<long, ExplorerMessage> Messages(EntityAddress address) =>
            deadLetters.TryGetValue(address, out var messages) ? messages : deadLetters[address] = [];

        public EntityDiscoverySnapshot Snapshot() => new(
            deadLetters.Keys.DefaultIfEmpty(Orders).Select(address => new EntityObservation(
                new ServiceBusEntityNode(EntityKind.Queue, address.Name, null, new(0, 0, 0, 0),
                    new(address.Name, "Active", null, null, null, null, null, null, null)),
                new EntityCountObservation(new(0, CountAvailability.Known),
                    new(Messages(address).Count + CountOffset, CountAvailability.Known), new(0, CountAvailability.Known)))).ToArray(),
            DateTimeOffset.UtcNow, IsComplete: true, Issues: []);

        public Task<EntityDiscoverySnapshot> DiscoverAsync(CancellationToken cancellationToken) => Task.FromResult(Snapshot());

        public async Task<IReadOnlyList<ExplorerMessage>> PeekMessagesAsync(EntityAddress address, MessageBucket bucket, int take,
            long? fromSequenceNumber, CancellationToken cancellationToken)
        {
            Requests.Add((address, fromSequenceNumber));
            if (block is { } blocked && blocked.Address == address && fromSequenceNumber == blocked.From)
            {
                block = null;
                blocked.Reached.TrySetResult();
                await release.Task.WaitAsync(cancellationToken);
            }
            if (bucket != MessageBucket.DeadLetter) return [];
            return Messages(address).Values.Where(message => IgnoresFrom || fromSequenceNumber is null || message.SequenceNumber >= fromSequenceNumber)
                .Take(take).ToArray();
        }

        public Task SendMessageAsync(SendMessageCommand command, CancellationToken cancellationToken) => Task.CompletedTask;

        private static ExplorerMessage Message(long sequence) => new($"message-{sequence}", sequence, $"body-{sequence}", 7,
            null, null, 0, null, null, null, null, new Dictionary<string, object?>(), new Dictionary<string, object?>());
    }

    private sealed class Factory(bool supportsRuntimeCounts) : IServiceBusClientFactory
    {
        public bool SupportsRuntimeCounts => supportsRuntimeCounts;
        public ServiceBusAdministrationClient AdministrationClient => null!;
        public ServiceBusClient RuntimeClient => null!;
        public Task ConnectAsync(ConnectionProfile profile, CancellationToken cancellationToken) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
