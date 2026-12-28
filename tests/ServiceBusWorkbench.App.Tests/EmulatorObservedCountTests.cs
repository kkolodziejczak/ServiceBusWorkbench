using Azure.Messaging.ServiceBus;
using Azure.Messaging.ServiceBus.Administration;
using ServiceBusWorkbench.App.Tests.VisualBaselines;
using ServiceBusWorkbench.App.Investigation;
using ServiceBusWorkbench.Core.Connection;
using ServiceBusWorkbench.Core.Investigation;
using ServiceBusWorkbench.Core.ServiceBus;
using ServiceBusWorkbench.Presentation.Investigation;

namespace ServiceBusWorkbench.App.Tests;

public sealed class EmulatorObservedCountTests
{
    [Fact]
    public async Task Opening_an_entity_counts_every_delivery_in_both_buckets_not_just_the_loaded_page()
    {
        var fixture = new Fixture();
        fixture.Set(fixture.Queue, MessageBucket.Active, 1, 2, 3);
        fixture.Set(fixture.Queue, MessageBucket.DeadLetter, 7);
        fixture.Workflow.SetPreferences(new WorkspacePreferences { QueuePageSize = 2 });
        await fixture.Workflow.SelectAsync(fixture.Node(), false);
        Assert.Equal(2, fixture.Workflow.Messages.Count);
        Assert.Equal("3*", fixture.Node().DisplayMessageCount);
        Assert.Equal("1*", fixture.Node().DisplayDlqCount);
        Assert.Equal("—", fixture.Node().DisplayScheduledCount);
        Assert.Contains("Scanned:", fixture.Node().ActiveCountDetail);
        Assert.Contains("UTC", fixture.Node().ActiveCountDetail);
        Assert.Equal(BaselineClock.Instance.GetUtcNow(), fixture.Node().GetObservedCount(MessageBucket.Active)!.CheckedAtUtc);
        Assert.StartsWith("2 loaded · 3 observed · scanned ", fixture.Workflow.CountSummary);
    }

    [Theory]
    [InlineData(999, "999*")]
    [InlineData(1_000, "1k+*")]
    [InlineData(1_234, "1k+*")]
    [InlineData(10_000, "10k+*")]
    public async Task Totals_from_a_thousand_show_a_bracket_and_the_tooltip_keeps_the_exact_total(int total, string display)
    {
        var fixture = new Fixture();
        fixture.Set(fixture.Queue, MessageBucket.Active, Enumerable.Range(1, total).Select(sequence => (long)sequence).ToArray());
        await fixture.Workflow.SelectAsync(fixture.Node(), false);
        Assert.Equal(display, fixture.Node().DisplayMessageCount);
        Assert.StartsWith($"Messages: {total:N0}*", fixture.Node().ActiveCountDetail);
    }

    [Fact]
    public async Task Refresh_recounts_the_full_total()
    {
        var fixture = new Fixture();
        fixture.Workflow.SetPreferences(new WorkspacePreferences { QueuePageSize = 2 });
        fixture.Set(fixture.Queue, MessageBucket.Active, 1, 3);
        await fixture.Workflow.SelectAsync(fixture.Node(), false);
        Assert.Equal("2*", fixture.Node().DisplayMessageCount);
        fixture.Set(fixture.Queue, MessageBucket.Active, 1, 2, 3);
        await fixture.Workflow.RefreshAsync();
        Assert.Equal("3*", fixture.Node().DisplayMessageCount);
    }

    [Fact]
    public async Task Browsing_a_topic_page_keeps_complete_subscription_totals()
    {
        var fixture = new Fixture(topic: true);
        fixture.Set(new EntityAddress(EntityKind.Subscription, "first", "events"), MessageBucket.Active, 1, 2, 3);
        fixture.Set(new EntityAddress(EntityKind.Subscription, "second", "events"), MessageBucket.Active, 1, 2);
        fixture.Workflow.SetPreferences(new WorkspacePreferences { TopicPageSize = 2, SubscriptionPageSize = 2 });
        await fixture.Workflow.SelectAsync(fixture.Node("first"), false);
        await fixture.Workflow.SelectAsync(fixture.Node("events"), false);
        Assert.Equal(2, fixture.Workflow.Messages.Count);
        Assert.Equal("3*", fixture.Node("first").DisplayMessageCount);
        Assert.Equal("2*", fixture.Node("second").DisplayMessageCount);
        Assert.Equal("5*", fixture.Node("events").DisplayMessageCount);
    }

    [Fact]
    public async Task Removing_all_subscriptions_invalidates_previous_topic_aggregate()
    {
        var fixture = new Fixture(topic: true);
        fixture.Set(new EntityAddress(EntityKind.Subscription, "first", "events"), MessageBucket.Active, 1);
        await fixture.Workflow.SelectAsync(fixture.Node("events"), false);
        fixture.Workflow.ApplySnapshot(fixture.Session.Snapshot with
        {
            Entities = fixture.Session.Snapshot.Entities.Where(item => item.Entity.Kind == EntityKind.Topic).ToArray()
        });
        Assert.Equal("—", fixture.Node("events").DisplayMessageCount);
        await fixture.Workflow.SelectAsync(fixture.Node("events"), false);
        Assert.Equal("0*", fixture.Node("events").DisplayMessageCount);
    }

    [Fact]
    public async Task Empty_topic_observation_survives_entity_tree_refresh()
    {
        var fixture = new Fixture(topic: true);
        var snapshot = fixture.Session.Snapshot with
        {
            Entities = fixture.Session.Snapshot.Entities.Where(item => item.Entity.Kind == EntityKind.Topic).ToArray()
        };
        fixture.Workflow.ApplySnapshot(snapshot);
        await fixture.Workflow.SelectAsync(fixture.Node("events"), false);
        Assert.Equal("0*", fixture.Node("events").DisplayMessageCount);
        Assert.Equal(BaselineClock.Instance.GetUtcNow(), fixture.Node("events").GetObservedCount(MessageBucket.Active)!.CheckedAtUtc);
        fixture.Workflow.ApplySnapshot(snapshot);
        Assert.Equal("0*", fixture.Node("events").DisplayMessageCount);
    }

    [Fact]
    public async Task Unopened_entity_shows_no_count_and_an_empty_one_counts_zero()
    {
        var fixture = new Fixture();
        Assert.Equal("—", fixture.Node().DisplayMessageCount);
        await fixture.Workflow.SelectAsync(fixture.Node(), false);
        Assert.Equal("0*", fixture.Node().DisplayMessageCount);
        Assert.Equal("0*", fixture.Node().DisplayDlqCount);
    }

    [Fact]
    public async Task Refresh_replaces_observation_and_excludes_retained_selected_rows()
    {
        var fixture = new Fixture();
        fixture.Set(fixture.Queue, MessageBucket.Active, 1, 2);
        await fixture.Workflow.SelectAsync(fixture.Node(), false);
        fixture.Workflow.Messages[0].IsSelected = true;
        fixture.Set(fixture.Queue, MessageBucket.Active, 2);
        await fixture.Workflow.RefreshAsync();
        Assert.Equal(2, fixture.Workflow.Messages.Count);
        Assert.Equal("1*", fixture.Node().DisplayMessageCount);
        Assert.Contains(fixture.Workflow.Messages, row => row.ObservationDetail.Length > 0);
    }

    [Fact]
    public async Task Buckets_are_independent_and_reconnect_discards_previous_observations()
    {
        var fixture = new Fixture();
        fixture.Set(fixture.Queue, MessageBucket.Active, 1, 2);
        fixture.Set(fixture.Queue, MessageBucket.DeadLetter, 1);
        await fixture.Workflow.SelectAsync(fixture.Node(), false);
        await fixture.Workflow.SelectAsync(fixture.Node(), true);
        Assert.Equal("2*", fixture.Node().DisplayMessageCount);
        Assert.Equal("1*", fixture.Node().DisplayDlqCount);
        fixture.Workflow.SetSession(fixture.Session, 2);
        Assert.Equal("—", fixture.Node().DisplayMessageCount);
        Assert.Equal("—", fixture.Node().DisplayDlqCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Failed_or_canceled_refresh_preserves_last_successful_observation(bool canceled)
    {
        var fixture = new Fixture();
        fixture.Set(fixture.Queue, MessageBucket.Active, 1);
        await fixture.Workflow.SelectAsync(fixture.Node(), false);
        string detail = fixture.Node().ActiveCountDetail;
        fixture.Messages.Failure = canceled ? new OperationCanceledException() : new InvalidOperationException("unavailable");
        await Assert.ThrowsAnyAsync<Exception>(() => fixture.Workflow.RefreshAsync());
        Assert.Equal("1*", fixture.Node().DisplayMessageCount);
        Assert.Equal(detail, fixture.Node().ActiveCountDetail);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Cloud_profiles_never_substitute_observed_counts(bool known)
    {
        var fixture = new Fixture(emulator: false, known: known);
        fixture.Set(fixture.Queue, MessageBucket.Active, 1, 2);
        await fixture.Workflow.SelectAsync(fixture.Node(), false);
        Assert.Equal(known ? "30" : "—", fixture.Node().DisplayMessageCount);
        Assert.DoesNotContain("observed", fixture.Workflow.CountSummary);
    }

    [Fact]
    public async Task Topic_counts_subscription_deliveries_even_with_identical_message_ids_and_sequence_numbers()
    {
        var fixture = new Fixture(topic: true);
        var first = new EntityAddress(EntityKind.Subscription, "first", "events");
        var second = new EntityAddress(EntityKind.Subscription, "second", "events");
        fixture.Set(first, MessageBucket.Active, 1);
        fixture.Set(second, MessageBucket.Active, 1);
        fixture.Workflow.SetPreferences(new WorkspacePreferences { TopicPageSize = 1 });
        await fixture.Workflow.SelectAsync(fixture.Node("events"), false);
        Assert.Single(fixture.Workflow.Messages);
        Assert.Equal("2*", fixture.Node("events").DisplayMessageCount);
        Assert.Equal("1*", fixture.Node("first").DisplayMessageCount);
        Assert.Equal("1*", fixture.Node("second").DisplayMessageCount);
    }

    [Fact]
    public async Task Confirmed_delete_updates_cached_bucket_even_when_another_bucket_is_open()
    {
        var fixture = new Fixture();
        fixture.Set(fixture.Queue, MessageBucket.DeadLetter, 1, 2);
        await fixture.Workflow.SelectAsync(fixture.Node(), true);
        var deleted = fixture.Workflow.Messages[0].Key;
        await fixture.Workflow.SelectAsync(fixture.Node(), false);
        fixture.Workflow.ForgetDeleted(new HashSet<DeliveryIdentity> { deleted });
        Assert.Equal("1*", fixture.Node().DisplayDlqCount);
    }

    [Fact]
    public async Task Removed_and_recreated_entity_does_not_inherit_previous_counts()
    {
        var fixture = new Fixture();
        fixture.Set(fixture.Queue, MessageBucket.Active, 1);
        await fixture.Workflow.SelectAsync(fixture.Node(), false);
        fixture.Workflow.ApplySnapshot(new EntityDiscoverySnapshot([], DateTimeOffset.UtcNow, true, []));
        fixture.Workflow.ApplySnapshot(fixture.Session.Snapshot);
        Assert.Equal("—", fixture.Node().DisplayMessageCount);
    }

    [Fact]
    public async Task Incomplete_discovery_does_not_present_missing_entity_observation_as_current()
    {
        var fixture = new Fixture();
        await fixture.Workflow.SelectAsync(fixture.Node(), false);
        fixture.Workflow.ApplySnapshot(new EntityDiscoverySnapshot([], DateTimeOffset.UtcNow, false, ["Listing failed"]));
        Assert.Equal("—", fixture.Node().DisplayMessageCount);
        Assert.Contains("incomplete", fixture.Node().ActiveCountDetail);
    }

    [Fact]
    public async Task Topic_shows_a_total_only_after_every_subscription_is_counted()
    {
        var fixture = new Fixture(topic: true);
        var first = new EntityAddress(EntityKind.Subscription, "first", "events");
        var second = new EntityAddress(EntityKind.Subscription, "second", "events");
        fixture.Set(first, MessageBucket.Active, 1, 2);
        fixture.Set(second, MessageBucket.Active, 1);
        var gate = fixture.Messages.CountGates[(second, MessageBucket.Active)] = new();
        await fixture.Workflow.SelectAsync(fixture.Node("events"), false);
        Assert.Equal("2*", fixture.Node("first").DisplayMessageCount);
        Assert.Equal("—", fixture.Node("events").DisplayMessageCount);
        Assert.EndsWith("· counting…", fixture.Workflow.CountSummary);
        gate.SetResult();
        Assert.Equal("1*", fixture.Node("second").DisplayMessageCount);
        Assert.Equal("3*", fixture.Node("events").DisplayMessageCount);
    }

    [Fact]
    public async Task Reconnecting_during_a_count_drops_its_result_and_failure()
    {
        var fixture = new Fixture();
        fixture.Set(fixture.Queue, MessageBucket.Active, 1);
        var gate = fixture.Messages.CountGates[(fixture.Queue, MessageBucket.Active)] = new();
        var warnings = new List<string>();
        fixture.Workflow.BackgroundRefreshWarning += warnings.Add;
        await fixture.Workflow.SelectAsync(fixture.Node(), false);
        fixture.Workflow.SetSession(fixture.Session, 2);
        gate.SetException(new InvalidOperationException("old client disposed"));
        Assert.Equal("—", fixture.Node().DisplayMessageCount);
        Assert.Empty(warnings);
    }

    [Fact]
    public async Task Refresh_does_not_requeue_a_count_that_is_still_running()
    {
        var fixture = new Fixture();
        fixture.Set(fixture.Queue, MessageBucket.Active, 1);
        var gate = fixture.Messages.CountGates[(fixture.Queue, MessageBucket.Active)] = new();
        await fixture.Workflow.SelectAsync(fixture.Node(), false);
        await fixture.Workflow.RefreshAsync();
        await fixture.Workflow.RefreshAsync();
        gate.SetResult();
        Assert.Equal("1*", fixture.Node().DisplayMessageCount);
        // One count is two peeks (the message, then the empty end); a re-queued count would add two more.
        Assert.Equal(2, fixture.Messages.CountPeeks[(fixture.Queue, MessageBucket.Active)]);
    }

    [Fact]
    public async Task Refresh_retries_a_failed_first_count_after_another_entity_is_opened()
    {
        var fixture = new Fixture(topic: true);
        var first = new EntityAddress(EntityKind.Subscription, "first", "events");
        fixture.Set(first, MessageBucket.Active, 1);
        fixture.Messages.Failure = new InvalidOperationException("unavailable");
        await Assert.ThrowsAnyAsync<Exception>(() => fixture.Workflow.SelectAsync(fixture.Node("first"), false));
        Assert.Equal("—", fixture.Node("first").DisplayMessageCount);
        fixture.Messages.Failure = null;
        await fixture.Workflow.SelectAsync(fixture.Node("second"), false);
        await fixture.Workflow.RefreshAsync();
        Assert.Equal("1*", fixture.Node("first").DisplayMessageCount);
    }

    [Fact]
    public async Task Removed_subscription_leaves_the_kept_topic_total()
    {
        var fixture = new Fixture(topic: true);
        var first = new EntityAddress(EntityKind.Subscription, "first", "events");
        var second = new EntityAddress(EntityKind.Subscription, "second", "events");
        fixture.Set(first, MessageBucket.Active, 1, 2);
        fixture.Set(second, MessageBucket.Active, 1);
        await fixture.Workflow.SelectAsync(fixture.Node("events"), false);
        Assert.Equal("3*", fixture.Node("events").DisplayMessageCount);
        var third = new DiscoveredEntity(EntityKind.Subscription, "third", "events", new EntityMetadata("third", "Active", null, null, null, null, null, null, null));
        var unknown = new CountObservation(null, CountAvailability.Unavailable);
        fixture.Workflow.ApplySnapshot(fixture.Session.Snapshot with
        {
            Entities = fixture.Session.Snapshot.Entities.Where(item => item.Entity.Name != "second")
                .Append(new EntityObservation(third, new(unknown, unknown, unknown))).ToArray()
        });
        Assert.Equal("2*", fixture.Node("events").DisplayMessageCount);
    }

    [Fact]
    public async Task Incomplete_discovery_missing_a_subscription_clears_the_topic_total()
    {
        var fixture = new Fixture(topic: true);
        fixture.Set(new EntityAddress(EntityKind.Subscription, "first", "events"), MessageBucket.Active, 1);
        await fixture.Workflow.SelectAsync(fixture.Node("events"), false);
        Assert.Equal("1*", fixture.Node("events").DisplayMessageCount);
        fixture.Workflow.ApplySnapshot(fixture.Session.Snapshot with
        {
            Entities = fixture.Session.Snapshot.Entities.Where(item => item.Entity.Name != "second").ToArray(),
            IsComplete = false
        });
        Assert.Equal("—", fixture.Node("events").DisplayMessageCount);
    }

    [Fact]
    public async Task Changing_timestamp_preferences_refreshes_the_count_summary()
    {
        var fixture = new Fixture();
        await fixture.Workflow.SelectAsync(fixture.Node(), false);
        var changed = new List<string?>();
        fixture.Workflow.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        fixture.Workflow.SetPreferences(new WorkspacePreferences { TimestampDisplay = TimestampDisplay.Local });
        Assert.Contains(nameof(MessageBrowseWorkflow.CountSummary), changed);
        Assert.DoesNotContain("UTC", fixture.Workflow.CountSummary);
    }

    private sealed class Fixture
    {
        public EntityAddress Queue { get; } = new(EntityKind.Queue, "orders");
        public FakeMessages Messages { get; } = new();
        public MessageBrowseWorkflow Workflow { get; } = new(BaselineClock.Instance);
        public BrokerSession Session { get; }
        public Fixture(bool emulator = true, bool known = false, bool topic = false)
        {
            var entities = topic
                ? new[] { Entity(EntityKind.Topic, "events", known), Entity(EntityKind.Subscription, "first", known, "events"), Entity(EntityKind.Subscription, "second", known, "events") }
                : new[] { Entity(EntityKind.Queue, "orders", known) };
            var snapshot = new EntityDiscoverySnapshot(entities, DateTimeOffset.UtcNow, true, []);
            Session = new(new FakeFactory(!emulator), new FakeBrowser(snapshot), Messages, snapshot, null);
            Workflow.SetSession(Session, 1);
        }
        public EntityNode Node(string name = "orders") => Workflow.AllEntities().Single(node => node.Name == name);
        public void Set(EntityAddress address, MessageBucket bucket, params long[] sequences) => Messages.Values[(address, bucket)] = sequences.Select(sequence =>
            new ExplorerMessage("same-id", sequence, "{}", 2, null, null, 0, null, null, null, null,
                new Dictionary<string, object?>(), new Dictionary<string, object?>())).ToArray();
        private static EntityObservation Entity(EntityKind kind, string name, bool known, string? topic = null)
        {
            var count = new CountObservation(known ? 30 : null, known ? CountAvailability.Known : CountAvailability.Unavailable);
            return new(new DiscoveredEntity(kind, name, topic, new EntityMetadata(name, "Active", null, null, null, null, null, null, null)), new(count, count, count));
        }
    }
    private sealed class FakeFactory(bool supportsCounts) : IServiceBusClientFactory
    {
        public bool SupportsRuntimeCounts => supportsCounts;
        public ServiceBusAdministrationClient AdministrationClient => null!;
        public ServiceBusClient RuntimeClient => null!;
        public Task ConnectAsync(ConnectionProfile profile, CancellationToken cancellationToken) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
    private sealed class FakeBrowser(EntityDiscoverySnapshot snapshot) : IInvestigationEntityBrowser
    {
        public Task<EntityDiscoverySnapshot> DiscoverAsync(CancellationToken cancellationToken) => Task.FromResult(snapshot);
    }
    private sealed class FakeMessages : IServiceBusMessageService
    {
        public const int CountPeekSize = 100;
        public Dictionary<(EntityAddress, MessageBucket), ExplorerMessage[]> Values { get; } = [];
        // Holds full-count peeks (take 100) for one source until released; page loads (take 50) pass.
        public Dictionary<(EntityAddress, MessageBucket), TaskCompletionSource> CountGates { get; } = [];
        public Dictionary<(EntityAddress, MessageBucket), int> CountPeeks { get; } = [];
        public int Calls { get; private set; }
        public Exception? Failure { get; set; }
        public async Task<IReadOnlyList<ExplorerMessage>> PeekMessagesAsync(EntityAddress address, MessageBucket bucket, int take, long? fromSequenceNumber, CancellationToken cancellationToken)
        {
            Calls++;
            if (take == CountPeekSize)
            {
                CountPeeks[(address, bucket)] = CountPeeks.GetValueOrDefault((address, bucket)) + 1;
                if (CountGates.TryGetValue((address, bucket), out var gate)) await gate.Task;
            }
            if (Failure is not null) throw Failure;
            return Values.GetValueOrDefault((address, bucket), [])
                .Where(message => fromSequenceNumber is null || message.SequenceNumber >= fromSequenceNumber).Take(take).ToArray();
        }
        public Task SendMessageAsync(SendMessageCommand command, CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
