using Azure.Messaging.ServiceBus;
using ServiceBusWorkbench.Core.Investigation;
using ServiceBusWorkbench.Core.ServiceBus;

namespace ServiceBusWorkbench.Core.Tests;

public sealed class ReplayObservationTests
{
    [Fact]
    public async Task Complete_absence_scans_active_and_dead_letter_for_queues_and_every_subscription()
    {
        EntityAddress queue = new(EntityKind.Queue, "orders");
        EntityAddress billing = new(EntityKind.Subscription, "billing", "events");
        EntityAddress fulfillment = new(EntityKind.Subscription, "fulfillment", "events");
        var browser = new Browser(EntitySnapshot(true, Queue("orders"), Topic("events"),
            Subscription("billing", "events"), Subscription("fulfillment", "events")));
        var service = new InMemoryMessageService();
        ReplayObservationBatch batch = await CheckAsync(browser, service, [("replay-32", queue), ("replay-32", Events)], 100);

        ReplayObservation observation = Assert.Single(batch.Observations).Value;
        Assert.True(observation.IsComplete);
        Assert.Empty(observation.Locations);
        Assert.Null(observation.Limitation);
        Assert.Contains(service.Calls, call => call.Address == queue && call.Bucket == MessageBucket.Active);
        Assert.Contains(service.Calls, call => call.Address == queue && call.Bucket == MessageBucket.DeadLetter);
        Assert.Contains(service.Calls, call => call.Address == billing && call.Bucket == MessageBucket.Active);
        Assert.Contains(service.Calls, call => call.Address == billing && call.Bucket == MessageBucket.DeadLetter);
        Assert.Contains(service.Calls, call => call.Address == fulfillment && call.Bucket == MessageBucket.Active);
        Assert.Contains(service.Calls, call => call.Address == fulfillment && call.Bucket == MessageBucket.DeadLetter);
        Assert.DoesNotContain(service.Calls, call => call.Address.Kind == EntityKind.Topic);
        Assert.True(observation.SourceCount > 0);
    }

    [Theory]
    [InlineData(500)] // The move is first observed in the DLQ.
    [InlineData(100)] // Both phases observe the same delivery.
    public async Task Reports_the_dead_letter_location_for_a_copy_moved_during_the_scan(long sequenceNumber)
    {
        const string replayId = "order-42-replay-3";
        EntityAddress queue = new(EntityKind.Queue, "orders");
        var browser = new Browser(EntitySnapshot(true, Queue("orders")));
        var service = new InMemoryMessageService();
        ExplorerMessage copy = Message(replayId, sequenceNumber);
        ExplorerMessage[] active = Enumerable.Range(1, 600).Select(sequence =>
            sequence == copy.SequenceNumber ? copy : Message($"other-{sequence}", sequence)).ToArray();
        ExplorerMessage[] deadLetters = [Message("already-dead-lettered", 1000)];
        service.Add(queue, MessageBucket.Active, active);
        service.Add(queue, MessageBucket.DeadLetter, deadLetters);
        service.AfterPeek = (address, bucket, cursor) =>
        {
            if (address != queue || bucket != MessageBucket.Active || cursor != 201) return;

            service.Add(queue, MessageBucket.Active, active.Where(message => message != copy).ToArray());
            service.Add(queue, MessageBucket.DeadLetter, [copy, .. deadLetters]);
        };

        ReplayObservation observation = (await CheckAsync(browser, service, [(replayId, queue)], 1000)).Observations[replayId];

        Assert.True(observation.IsComplete);
        ReplayLocation location = Assert.Single(observation.Locations);
        Assert.Equal(queue, location.Source);
        Assert.Equal(MessageBucket.DeadLetter, location.Bucket);
    }


    [Fact]
    public async Task Keeps_active_and_dead_letter_sightings_for_distinct_deliveries_with_the_same_id()
    {
        const string replayId = "order-42-replay-3";
        EntityAddress queue = new(EntityKind.Queue, "orders");
        var browser = new Browser(EntitySnapshot(true, Queue("orders")));
        var service = new InMemoryMessageService();
        service.Add(queue, MessageBucket.Active, Message(replayId, 5));
        service.Add(queue, MessageBucket.DeadLetter, Message(replayId, 9));
        ReplayObservation observation = (await CheckAsync(browser, service, [(replayId, queue)], 100)).Observations[replayId];

        Assert.True(observation.IsComplete);
        Assert.Contains(observation.Locations, location => location.Source == queue && location.Bucket == MessageBucket.Active);
        Assert.Contains(observation.Locations, location => location.Source == queue && location.Bucket == MessageBucket.DeadLetter);
    }


    [Fact]
    public async Task Incomplete_discovery_never_reports_absence()
    {
        var browser = new Browser(EntitySnapshot(false, Queue("orders")), "Subscription discovery was incomplete.");
        ReplayObservation observation = Assert.Single((await CheckAsync(browser, new InMemoryMessageService(),
            [("replay-32", Orders)], 100)).Observations).Value;

        Assert.False(observation.IsComplete);
        Assert.Empty(observation.Locations);
        Assert.False(string.IsNullOrWhiteSpace(observation.Limitation));
    }

    [Fact]
    public async Task Discovery_error_never_reports_absence()
    {
        var browser = new Browser(EntitySnapshot(true, Queue("orders")), "Discovery unavailable.");
        ReplayObservation observation = Assert.Single((await CheckAsync(browser, new InMemoryMessageService(),
            [("replay-32", Orders)], 100)).Observations).Value;

        Assert.False(observation.IsComplete);
        Assert.Empty(observation.Locations);
        Assert.False(string.IsNullOrWhiteSpace(observation.Limitation));
    }

    [Fact]
    public async Task Delivery_budget_exhaustion_never_reports_absence()
    {
        EntityAddress queue = new(EntityKind.Queue, "orders");
        var browser = new Browser(EntitySnapshot(true, Queue("orders")));
        var service = new InMemoryMessageService();
        service.Add(queue, MessageBucket.Active, Message("unrelated-1", 1), Message("unrelated-2", 2));
        ReplayObservation observation = Assert.Single((await CheckAsync(browser, service, [("replay-32", queue)], 1)).Observations).Value;

        Assert.False(observation.IsComplete);
        Assert.Equal(1, observation.ScannedDeliveries);
        Assert.Empty(observation.Locations);
        Assert.False(string.IsNullOrWhiteSpace(observation.Limitation));
    }

    [Fact]
    public async Task Time_budget_exhaustion_never_reports_absence()
    {
        EntityAddress queue = new(EntityKind.Queue, "orders");
        var browser = new Browser(EntitySnapshot(true, Queue("orders")));
        var service = new InMemoryMessageService { Delay = TimeSpan.FromMilliseconds(250) };
        ReplayObservation observation = Assert.Single((await CheckAsync(browser, service, [("replay-32", queue)], 100,
            TimeSpan.FromMilliseconds(30))).Observations).Value;

        Assert.False(observation.IsComplete);
        Assert.Empty(observation.Locations);
        Assert.False(string.IsNullOrWhiteSpace(observation.Limitation));
    }

    [Fact]
    public async Task Source_error_never_reports_absence()
    {
        EntityAddress queue = new(EntityKind.Queue, "orders");
        var browser = new Browser(EntitySnapshot(true, Queue("orders")));
        var service = new InMemoryMessageService { Failure = (queue, MessageBucket.DeadLetter) };
        ReplayObservation observation = Assert.Single((await CheckAsync(browser, service, [("replay-32", queue)], 100)).Observations).Value;

        Assert.False(observation.IsComplete);
        Assert.Empty(observation.Locations);
        Assert.False(string.IsNullOrWhiteSpace(observation.Limitation));
    }

    [Fact]
    public async Task Quoted_requested_ids_match_exact_message_ids_without_query_expansion()
    {
        const string hostileId = "order 42\" OR message:\"fake";
        const string secondId = "invoice 7";
        EntityAddress queue = new(EntityKind.Queue, "orders");
        var browser = new Browser(EntitySnapshot(true, Queue("orders")));
        var service = new InMemoryMessageService();
        service.Add(queue, MessageBucket.Active,
            Message(hostileId, 1),
            Message(hostileId + "-suffix", 2),
            Message("different-id", 3, correlationId: hostileId),
            Message("fake", 4));
        service.Add(queue, MessageBucket.DeadLetter, Message(secondId, 5));
        ReplayObservationBatch batch = await CheckAsync(browser, service, [(hostileId, queue), (secondId, queue)], 100);

        Assert.Equal(2, batch.Observations.Count);
        Assert.True(batch.Observations[hostileId].IsComplete);
        var hostileLocation = Assert.Single(batch.Observations[hostileId].Locations);
        Assert.Equal(queue, hostileLocation.Source);
        Assert.Equal(MessageBucket.Active, hostileLocation.Bucket);
        Assert.True(batch.Observations[secondId].IsComplete);
        var secondLocation = Assert.Single(batch.Observations[secondId].Locations);
        Assert.Equal(queue, secondLocation.Source);
        Assert.Equal(MessageBucket.DeadLetter, secondLocation.Bucket);
        Assert.DoesNotContain(batch.Observations.Keys, id => id == "fake" || id == hostileId + "-suffix");
    }

    [Fact]
    public async Task Found_replay_id_reports_every_queue_subscription_and_bucket_sibling()
    {
        const string replayId = "order-42-replay-3";
        EntityAddress queue = new(EntityKind.Queue, "orders");
        EntityAddress billing = new(EntityKind.Subscription, "billing", "events");
        EntityAddress fulfillment = new(EntityKind.Subscription, "fulfillment", "events");
        var browser = new Browser(EntitySnapshot(true, Queue("orders"), Topic("events"),
            Subscription("billing", "events"), Subscription("fulfillment", "events")));
        var service = new InMemoryMessageService();
        service.Add(queue, MessageBucket.Active, Message(replayId, 1));
        service.Add(billing, MessageBucket.Active, Message(replayId, 2));
        service.Add(fulfillment, MessageBucket.DeadLetter, Message(replayId, 3));
        ReplayObservation observation = Assert.Single((await CheckAsync(browser, service, [(replayId, queue), (replayId, Events)], 100))
            .Observations).Value;

        Assert.True(observation.IsComplete);
        Assert.Equal(3, observation.Locations.Count);
        Assert.Contains(observation.Locations, location => location.Source == queue && location.Bucket == MessageBucket.Active);
        Assert.Contains(observation.Locations, location => location.Source == billing && location.Bucket == MessageBucket.Active);
        Assert.Contains(observation.Locations, location => location.Source == fulfillment && location.Bucket == MessageBucket.DeadLetter);
        Assert.All(observation.Locations.Where(location => location.Bucket == MessageBucket.Active),
            location => Assert.Equal("Main queue", location.State));
        Assert.Equal("Dead letter", observation.Locations.Single(location => location.Bucket == MessageBucket.DeadLetter).State);
    }

    [Theory]
    [InlineData(ServiceBusMessageState.Deferred)]
    [InlineData(ServiceBusMessageState.Scheduled)]
    public void Message_projection_preserves_known_broker_state(ServiceBusMessageState state)
    {
        ServiceBusReceivedMessage received = Received("state-projection", 21, state);

        ExplorerMessage projected = MessageProjection.Create(received);

        Assert.Equal(state, projected.BrokerState);
    }

    [Theory]
    [InlineData(ServiceBusMessageState.Deferred, "Deferred")]
    [InlineData(ServiceBusMessageState.Scheduled, "Scheduled")]
    public async Task Observer_UsesKnownDeferredAndScheduledStateLabels(ServiceBusMessageState state, string expectedLabel)
    {
        EntityAddress queue = new(EntityKind.Queue, "orders");
        var browser = new Browser(EntitySnapshot(true, Queue("orders")));
        var service = new InMemoryMessageService();
        service.Add(queue, MessageBucket.Active, MessageProjection.Create(Received("state-observed", 21, state)));
        ReplayObservation observation = Assert.Single((await CheckAsync(browser, service, [("state-observed", queue)], 100))
            .Observations).Value;

        Assert.True(observation.IsComplete);
        Assert.Equal(expectedLabel, Assert.Single(observation.Locations).State);
    }

    [Fact]
    public async Task A_status_scan_reads_only_the_replay_destinations()
    {
        EntityAddress events = new(EntityKind.Topic, "events");
        var browser = new Browser(EntitySnapshot(true, Queue("orders"), Topic("events"), Subscription("billing", "events"),
            Subscription("shipping", "events"), Topic("audit"), Subscription("archive", "audit")));
        var service = new InMemoryMessageService();
        var scan = new ReplayStatusScan(browser, service, [("replay-1", events)], 12);

        var batch = await scan.ContinueAsync(100, TimeSpan.FromMinutes(1), null, CancellationToken.None);

        Assert.True(Assert.Single(batch.Observations).Value.IsComplete);
        Assert.Equal(2, scan.SourceCount);
        Assert.All(service.Calls, call => Assert.Equal("events", call.Address.TopicName));
        Assert.Equal(4, service.Calls.Select(call => (call.Address, call.Bucket)).Distinct().Count());
    }

    [Fact]
    public async Task A_status_scan_continues_where_the_last_press_stopped_and_keeps_what_it_found()
    {
        EntityAddress orders = new(EntityKind.Queue, "orders");
        var service = new InMemoryMessageService();
        service.Add(orders, MessageBucket.Active, Enumerable.Range(1, 250)
            .Select(sequence => Message(sequence == 50 ? "replay-1" : $"other-{sequence}", sequence)).ToArray());
        service.Add(orders, MessageBucket.DeadLetter, Message("replay-2", 10));
        var starts = new List<long?>();
        service.AfterPeek = (_, bucket, from) => { if (bucket == MessageBucket.Active) starts.Add(from); };
        var scan = new ReplayStatusScan(new Browser(EntitySnapshot(true, Queue("orders"))), service,
            [("replay-1", orders), ("replay-2", orders)], 12);
        var progress = new List<int>();

        var first = await scan.ContinueAsync(200, TimeSpan.FromMinutes(1), new SynchronousProgress(progress.Add), CancellationToken.None);

        Assert.False(first.Observations["replay-1"].IsComplete);
        Assert.Contains("search budgets", first.Observations["replay-1"].Limitation);
        Assert.Single(first.Observations["replay-1"].Locations);
        Assert.Empty(first.Observations["replay-2"].Locations);
        Assert.Equal(200, scan.ScannedDeliveries);
        Assert.True(scan.CanContinue([("replay-2", orders)], 12));
        starts.Clear();

        var second = await scan.ContinueAsync(200, TimeSpan.FromMinutes(1), new SynchronousProgress(progress.Add), CancellationToken.None);

        Assert.All(starts, start => Assert.True(start > 200));
        Assert.True(second.Observations["replay-1"].IsComplete);
        Assert.Equal(MessageBucket.Active, Assert.Single(second.Observations["replay-1"].Locations).Bucket);
        Assert.Equal(MessageBucket.DeadLetter, Assert.Single(second.Observations["replay-2"].Locations).Bucket);
        Assert.Equal(251, second.Observations["replay-2"].ScannedDeliveries);
        Assert.Equal(251, progress[^1]);
        Assert.Equal(progress.Order(), progress);
        Assert.False(scan.CanContinue([("replay-2", orders)], 12));
    }

    [Fact]
    public async Task A_status_scan_cannot_continue_for_another_connection_or_a_new_replay()
    {
        EntityAddress orders = new(EntityKind.Queue, "orders");
        var service = new InMemoryMessageService();
        service.Add(orders, MessageBucket.Active, Enumerable.Range(1, 150).Select(sequence => Message($"m-{sequence}", sequence)).ToArray());
        var scan = new ReplayStatusScan(new Browser(EntitySnapshot(true, Queue("orders"))), service, [("replay-1", orders)], 12);

        await scan.ContinueAsync(100, TimeSpan.FromMinutes(1), null, CancellationToken.None);

        Assert.True(scan.CanContinue([("replay-1", orders)], 12));
        Assert.False(scan.CanContinue([("replay-1", orders)], 13));
        Assert.False(scan.CanContinue([("replay-1", orders), ("replay-9", orders)], 12));
        Assert.False(scan.CanContinue([("replay-1", new EntityAddress(EntityKind.Queue, "payments"))], 12));
    }

    [Fact]
    public async Task An_unavailable_active_source_still_lets_the_press_read_the_dlqs_and_the_next_press_start_again()
    {
        EntityAddress orders = new(EntityKind.Queue, "orders");
        var service = new InMemoryMessageService { Failure = (orders, MessageBucket.Active) };
        service.Add(orders, MessageBucket.DeadLetter, Message("replay-1", 4));
        var scan = new ReplayStatusScan(new Browser(EntitySnapshot(true, Queue("orders"))), service, [("replay-1", orders)], 12);

        var batch = await scan.ContinueAsync(100, TimeSpan.FromMinutes(1), null, CancellationToken.None);

        var observation = batch.Observations["replay-1"];
        Assert.False(observation.IsComplete);
        Assert.Equal(MessageBucket.DeadLetter, Assert.Single(observation.Locations).Bucket);
        Assert.Equal(1, service.Calls.Count(call => call.Bucket == MessageBucket.Active));
        Assert.False(scan.CanContinue([("replay-1", orders)], 12));
    }

    [Fact]
    public async Task A_continued_scan_never_reports_absence_from_reads_taken_in_different_presses()
    {
        var service = new InMemoryMessageService();
        ExplorerMessage[] active = Enumerable.Range(1, 150).Select(sequence => Message($"other-{sequence}", sequence)).ToArray();
        ExplorerMessage[] deadLetters = Enumerable.Range(1, 100).Select(sequence => Message($"dead-{sequence}", sequence)).ToArray();
        service.Add(Orders, MessageBucket.Active, active);
        service.Add(Orders, MessageBucket.DeadLetter, [.. deadLetters, Message("replay-1", 140)]);
        var scan = new ReplayStatusScan(new Browser(EntitySnapshot(true, Queue("orders"))), service, [("replay-1", Orders)], 12);
        // The first press reads all of Active and the start of the DLQ.
        await scan.ContinueAsync(160, TimeSpan.FromMinutes(1), null, CancellationToken.None);
        // Between the presses someone resubmits the copy from the DLQ to Active, which this scan has already read.
        service.Add(Orders, MessageBucket.DeadLetter, deadLetters);
        service.Add(Orders, MessageBucket.Active, [.. active, Message("replay-1", 500)]);

        var observation = (await scan.ContinueAsync(160, TimeSpan.FromMinutes(1), null, CancellationToken.None)).Observations["replay-1"];

        Assert.True(scan.IsFinished);
        Assert.False(observation.IsAbsent);
        Assert.False(observation.IsComplete);
        Assert.Contains("different presses", observation.Limitation);
    }

    [Fact]
    public async Task A_press_that_could_not_discover_does_not_split_the_reads_of_the_next_one()
    {
        var browser = new FlakyBrowser(EntitySnapshot(true, Queue("orders")));
        var scan = new ReplayStatusScan(browser, new InMemoryMessageService(), [("replay-1", Orders)], 12);
        Assert.False((await scan.ContinueAsync(100, TimeSpan.FromMinutes(1), null, CancellationToken.None)).Observations["replay-1"].IsComplete);

        var observation = (await scan.ContinueAsync(100, TimeSpan.FromMinutes(1), null, CancellationToken.None)).Observations["replay-1"];

        Assert.True(observation.IsAbsent);
    }

    private sealed class FlakyBrowser(EntityDiscoverySnapshot snapshot) : IInvestigationEntityBrowser
    {
        private bool failed;

        public Task<EntityDiscoverySnapshot> DiscoverAsync(CancellationToken cancellationToken)
        {
            if (failed) return Task.FromResult(snapshot);
            failed = true;
            return Task.FromException<EntityDiscoverySnapshot>(new InvalidOperationException("Discovery unavailable."));
        }
    }

    [Fact]
    public async Task A_destination_missing_from_a_complete_discovery_is_unavailable_not_absent()
    {
        EntityAddress payments = new(EntityKind.Queue, "payments");
        var scan = new ReplayStatusScan(new Browser(EntitySnapshot(true, Queue("orders"))), new InMemoryMessageService(),
            [("replay-1", payments), ("replay-2", Orders)], 12);

        var batch = await scan.ContinueAsync(100, TimeSpan.FromMinutes(1), null, CancellationToken.None);

        Assert.False(batch.Observations["replay-1"].IsComplete);
        Assert.Contains("payments", batch.Observations["replay-1"].Limitation);
        Assert.True(batch.Observations["replay-2"].IsAbsent);
    }

    [Fact]
    public async Task Two_copies_with_one_id_in_one_destination_are_both_listed()
    {
        var service = new InMemoryMessageService();
        service.Add(Orders, MessageBucket.Active, Message("replay-1", 5), Message("replay-1", 9));

        var observation = (await CheckAsync(new Browser(EntitySnapshot(true, Queue("orders"))), service, [("replay-1", Orders)], 100))
            .Observations["replay-1"];

        Assert.Equal([5L, 9L], observation.Locations.Select(location => location.SequenceNumber));
    }

    [Fact]
    public async Task A_continued_scan_does_not_report_a_copy_deleted_since_it_was_found()
    {
        var service = new InMemoryMessageService();
        service.Add(Orders, MessageBucket.Active, Enumerable.Range(1, 250)
            .Select(sequence => Message(sequence == 50 ? "replay-1" : $"other-{sequence}", sequence)).ToArray());
        var scan = new ReplayStatusScan(new Browser(EntitySnapshot(true, Queue("orders"))), service, [("replay-1", Orders)], 12);
        Assert.Single((await scan.ContinueAsync(200, TimeSpan.FromMinutes(1), null, CancellationToken.None)).Observations["replay-1"].Locations);

        scan.ForgetDeleted([new MessageDelivery(new DeliveryIdentity(12, Orders, MessageBucket.DeadLetter, 50), Message("replay-1", 50))]);
        var observation = (await scan.ContinueAsync(200, TimeSpan.FromMinutes(1), null, CancellationToken.None)).Observations["replay-1"];

        Assert.Empty(observation.Locations);
    }

    private static readonly EntityAddress Orders = new(EntityKind.Queue, "orders");
    private static readonly EntityAddress Events = new(EntityKind.Topic, "events");

    private static Task<ReplayObservationBatch> CheckAsync(Browser browser, InMemoryMessageService service,
        IEnumerable<(string, EntityAddress)> replays, int maxDeliveries, TimeSpan? timeBudget = null) =>
        new ReplayStatusScan(browser, service, replays, 12)
            .ContinueAsync(maxDeliveries, timeBudget ?? TimeSpan.FromMinutes(1), null, CancellationToken.None);

    private sealed class SynchronousProgress(Action<int> report) : IProgress<int>
    {
        public void Report(int value) => report(value);
    }

    private static EntityDiscoverySnapshot EntitySnapshot(bool complete, params EntityObservation[] entities) =>
        new(entities, DateTimeOffset.UtcNow, complete, complete ? [] : ["Incomplete discovery."]);

    private static EntityObservation Queue(string name) => Entity(EntityKind.Queue, name);
    private static EntityObservation Topic(string name) => Entity(EntityKind.Topic, name);
    private static EntityObservation Subscription(string name, string topic) => Entity(EntityKind.Subscription, name, topic);

    private static EntityObservation Entity(EntityKind kind, string name, string? topic = null) =>
        new(new DiscoveredEntity(kind, name, topic,
                new EntityMetadata(name, "Active", null, null, null, null, null, null, null)),
            new EntityCountObservation(new(0, CountAvailability.Known), new(0, CountAvailability.Known),
                new(0, CountAvailability.Known)));

    private static ExplorerMessage Message(string id, long sequence, string? correlationId = null) => new(
        id, sequence, id, id.Length, null, null, 0, "application/json", correlationId, null, id,
        new Dictionary<string, object?>(), new Dictionary<string, object?>());

    private static ServiceBusReceivedMessage Received(string id, long sequence, ServiceBusMessageState state) =>
        ServiceBusModelFactory.ServiceBusReceivedMessage(body: BinaryData.FromString("state"), messageId: id,
            sequenceNumber: sequence, serviceBusMessageState: state);

    private sealed class Browser(EntityDiscoverySnapshot snapshot, string? error = null) : IInvestigationEntityBrowser
    {
        public Task<EntityDiscoverySnapshot> DiscoverAsync(CancellationToken cancellationToken) =>
            error is null ? Task.FromResult(snapshot) : Task.FromException<EntityDiscoverySnapshot>(new InvalidOperationException(error));
    }

    private sealed class InMemoryMessageService : IServiceBusMessageService
    {
        private readonly Dictionary<(EntityAddress Address, MessageBucket Bucket), IReadOnlyList<ExplorerMessage>> messages = [];
        public (EntityAddress Address, MessageBucket Bucket)? Failure { get; init; }
        public TimeSpan Delay { get; init; }
        public Action<EntityAddress, MessageBucket, long?>? AfterPeek { get; set; }
        public List<(EntityAddress Address, MessageBucket Bucket)> Calls { get; } = [];

        public void Add(EntityAddress address, MessageBucket bucket, params ExplorerMessage[] values) => messages[(address, bucket)] = values;

        public async Task<IReadOnlyList<ExplorerMessage>> PeekMessagesAsync(EntityAddress address, MessageBucket bucket,
            int take, long? fromSequenceNumber, CancellationToken cancellationToken)
        {
            Calls.Add((address, bucket));
            if (Failure is { } failure && failure.Address == address && failure.Bucket == bucket)
                throw new InvalidOperationException("simulated peek failure");
            if (Delay > TimeSpan.Zero) await Task.Delay(Delay, cancellationToken);
            IReadOnlyList<ExplorerMessage> result = messages.TryGetValue((address, bucket), out var found)
                ? found.Where(message => fromSequenceNumber is null || message.SequenceNumber >= fromSequenceNumber)
                    .Take(take).ToArray()
                : [];
            AfterPeek?.Invoke(address, bucket, fromSequenceNumber);
            return result;
        }

        public Task SendMessageAsync(SendMessageCommand command, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Observation must use non-consuming peeks only.");
    }
}
