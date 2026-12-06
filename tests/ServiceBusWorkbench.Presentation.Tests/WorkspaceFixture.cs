using Azure.Messaging.ServiceBus;
using Azure.Messaging.ServiceBus.Administration;
using ServiceBusWorkbench.Core.Connection;
using ServiceBusWorkbench.Core.Investigation;
using ServiceBusWorkbench.Core.ServiceBus;
using ServiceBusWorkbench.Presentation.Investigation;

namespace ServiceBusWorkbench.Presentation.Tests;

/// <summary>
/// A connected investigation workspace browsing the queue "orders", whose three messages are all dead-lettered. The
/// namespace also has the empty topic "order-events" with the subscription "billing".
/// </summary>
internal sealed class WorkspaceFixture : IAsyncDisposable
{
    public static readonly ServiceBusReceivedMessage[] BrokerMessages = Enumerable.Range(1, 3).Select(sequence =>
        ServiceBusModelFactory.ServiceBusReceivedMessage(body: BinaryData.FromString("{\"order\":80341}"),
            messageId: "checkout-original-message-" + sequence, sequenceNumber: sequence,
            correlationId: sequence == 1 ? "order-80341" : null,
            properties: sequence == 1 ? new Dictionary<string, object> { ["tenant"] = "contoso", ["Attempt"] = 2 } : null,
            enqueuedTime: new DateTimeOffset(2026, 9, 12, 12, 0, 0, TimeSpan.Zero), contentType: "application/json")).ToArray();

    private readonly List<TaskCompletionSource> gates = [];

    private WorkspaceFixture()
    {
        CreateSender = () => Sender;
        Workspace = new InvestigationWorkspace(Store,
            new BrokerConnectionWorkflow(() => new Factory(this), _ => new Browser(this), _ => Peeks),
            _ => CreateSender(), (_, _) => Receiver);
    }

    public InvestigationWorkspace Workspace { get; }
    public FakeStore Store { get; } = new();
    public FakeSender Sender { get; } = new();

    /// <summary>Creates the replay sender for each send; <see cref="Sender"/> by default.</summary>
    public Func<IReplayCopySender> CreateSender { get; set; }
    public FakeReceiver Receiver { get; } = new();
    public FakeMessages Peeks { get; } = new();

    /// <summary>Whether namespace discovery reaches every source; an incomplete one connects with a warning.</summary>
    public bool DiscoveryComplete { get; set; } = true;

    /// <summary>The DLQ count the broker reports for the orders queue.</summary>
    public long OrdersDeadLetterCount { get; set; } = 3;

    /// <summary>Whether the broker reports message counts; the emulator does not, so the workspace counts deliveries.</summary>
    public bool RuntimeCounts { get; private init; } = true;

    /// <summary>Runs before each namespace discovery; a discovery waits for it.</summary>
    public Func<Task> BeforeDiscovery { get; set; } = () => Task.CompletedTask;

    public IReadOnlyList<MessageRow> Rows => Workspace.Browse.Messages;

    /// <param name="deadLetterCount">The DLQ count the broker reports for the orders queue.</param>
    /// <param name="runtimeCounts">Whether the broker reports counts at all.</param>
    public static async Task<WorkspaceFixture> OpenAsync(long deadLetterCount = 3, bool runtimeCounts = true)
    {
        var fixture = new WorkspaceFixture { OrdersDeadLetterCount = deadLetterCount, RuntimeCounts = runtimeCounts };
        await fixture.Workspace.InitializeAsync();
        if (!fixture.Workspace.IsConnected) await fixture.Workspace.ConnectAsync();
        await fixture.Workspace.Browse.SelectAsync(fixture.Queue, deadLetter: true);
        Assert.Equal(3, fixture.Rows.Count);
        return fixture;
    }

    public EntityNode Queue => Entity(EntityKind.Queue);
    public EntityNode Topic => Entity(EntityKind.Topic);
    public EntityNode Subscription => Entity(EntityKind.Subscription);

    private EntityNode Entity(EntityKind kind) => Workspace.Browse.AllEntities().Single(node => node.Kind == kind.ToString());

    /// <summary>Checks the given rows and focuses and inspects the first of them.</summary>
    public void Check(params int[] indexes)
    {
        foreach (int index in indexes) Rows[index].IsSelected = true;
        Focus(indexes[0]);
    }

    public void Focus(int index)
    {
        Workspace.Browse.FocusedMessage = Rows[index];
        Workspace.Inspector.Select(Rows[index].Delivery);
    }

    public IReadOnlyList<string> Log => Workspace.Activity.Select(entry => entry.Message).ToArray();

    /// <summary>
    /// A gate a fake broker or store call can wait on. Disposing the fixture opens every gate, so a test that fails
    /// before opening its gate cannot hang while the workspace waits for the held operation.
    /// </summary>
    public TaskCompletionSource Gate()
    {
        var gate = new TaskCompletionSource();
        gates.Add(gate);
        return gate;
    }

    public ValueTask DisposeAsync()
    {
        foreach (var gate in gates) gate.TrySetResult();
        return Workspace.DisposeAsync();
    }

    public sealed class FakeStore : IWorkspacePreferencesStore
    {
        public WorkspacePreferences Saved { get; private set; } = new()
        {
            Profiles = [new("profile", ConnectionProfileDefaults.LocalEmulator)],
            SelectedProfileId = "profile", CloseToTray = false, WasConnected = false
        };

        public Task<PreferencesLoadResult> LoadAsync(CancellationToken cancellationToken) =>
            Task.FromResult(new PreferencesLoadResult(Saved));

        /// <summary>Runs before each save; a save waits for it and fails when it throws.</summary>
        public Func<Task> BeforeSave { get; set; } = () => Task.CompletedTask;

        public async Task SaveAsync(WorkspacePreferences preferences, CancellationToken cancellationToken)
        {
            await BeforeSave();
            Saved = preferences;
        }
    }

    public sealed class FakeSender : IReplayCopySender
    {
        public List<ServiceBusMessage> Sends { get; } = [];
        public Func<ServiceBusMessage, Task> OnSend { get; set; } = _ => Task.CompletedTask;

        public Task SendAsync(EntityAddress destination, ServiceBusMessage message, CancellationToken cancellationToken)
        {
            Sends.Add(message);
            return OnSend(message);
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    public sealed class FakeReceiver : IDlqDeleteReceiver
    {
        private bool received;

        public List<long> Completed { get; } = [];
        public Func<ServiceBusReceivedMessage, CancellationToken, Task> Complete { get; set; } = (_, _) => Task.CompletedTask;

        public Task<IReadOnlyList<ServiceBusReceivedMessage>> ReceiveAsync(int take, CancellationToken cancellationToken)
        {
            IReadOnlyList<ServiceBusReceivedMessage> batch = received ? [] : BrokerMessages;
            received = true;
            return Task.FromResult(batch);
        }

        public Task<ServiceBusReceivedMessage?> PeekAsync(long sequenceNumber, CancellationToken cancellationToken) =>
            Task.FromResult<ServiceBusReceivedMessage?>(null);

        public async Task CompleteAsync(ServiceBusReceivedMessage message, CancellationToken cancellationToken)
        {
            await Complete(message, cancellationToken);
            Completed.Add(message.SequenceNumber);
        }

        public Func<ServiceBusReceivedMessage, Task> Abandon { get; set; } = _ => Task.CompletedTask;

        public Task AbandonAsync(ServiceBusReceivedMessage message, CancellationToken cancellationToken) => Abandon(message);
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class Factory(WorkspaceFixture fixture) : IServiceBusClientFactory
    {
        public bool SupportsRuntimeCounts => fixture.RuntimeCounts;
        public ServiceBusAdministrationClient AdministrationClient => throw new InvalidOperationException();
        public ServiceBusClient RuntimeClient => throw new InvalidOperationException();
        public Task ConnectAsync(ConnectionProfile profile, CancellationToken cancellationToken) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class Browser(WorkspaceFixture fixture) : IInvestigationEntityBrowser
    {
        public async Task<EntityDiscoverySnapshot> DiscoverAsync(CancellationToken cancellationToken)
        {
            await fixture.BeforeDiscovery().WaitAsync(cancellationToken);
            return new EntityDiscoverySnapshot([
                Observe(new ServiceBusEntityNode(EntityKind.Queue, "orders", null, new(0, 3, 0, 3),
                    new("orders", "Active", null, null, null, null, null, null, null)), deadLetter: fixture.OrdersDeadLetterCount),
                Observe(new ServiceBusEntityNode(EntityKind.Topic, "order-events", null, new(0, 0, 0, 0),
                    new("order-events", "Active", null, null, null, null, null, null, null)), deadLetter: 0),
                Observe(new ServiceBusEntityNode(EntityKind.Subscription, "billing", "order-events", new(0, 0, 0, 0),
                    new("order-events/subscriptions/billing", "Active", null, null, null, null, null, null, null)), deadLetter: 0)],
                DateTimeOffset.UtcNow, fixture.DiscoveryComplete, []);
        }

        private static EntityObservation Observe(ServiceBusEntityNode node, long deadLetter) => new(node,
            new(new(0, CountAvailability.Known), new(deadLetter, CountAvailability.Known), new(0, CountAvailability.Known)));
    }

    public sealed class FakeMessages : IServiceBusMessageService
    {
        /// <summary>Runs before each peek; a peek waits for it.</summary>
        public Func<Task> BeforePeek { get; set; } = () => Task.CompletedTask;

        /// <summary>How many peeks were made, by entity name.</summary>
        public Dictionary<string, int> Count { get; } = [];

        /// <summary>The dead-letter messages of "orders" that a peek sees; <see cref="BrokerMessages"/> by default.</summary>
        public IReadOnlyList<ServiceBusReceivedMessage> DeadLetters { get; set; } = BrokerMessages;

        public async Task<IReadOnlyList<ExplorerMessage>> PeekMessagesAsync(EntityAddress address, MessageBucket bucket, int take,
            long? fromSequenceNumber, CancellationToken cancellationToken)
        {
            lock (Count) Count[address.Name] = Count.GetValueOrDefault(address.Name) + 1;
            var seen = DeadLetters; // A held peek returns what the broker had when it was made.
            await BeforePeek().WaitAsync(cancellationToken);
            return seen.Where(message => address.Kind == EntityKind.Queue && bucket == MessageBucket.DeadLetter)
                .Where(message => fromSequenceNumber is null || message.SequenceNumber >= fromSequenceNumber)
                .Take(take).Select(MessageProjection.Create).ToArray();
        }

        public Task SendMessageAsync(SendMessageCommand command, CancellationToken cancellationToken) =>
            throw new InvalidOperationException();
    }
}
