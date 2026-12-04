using System.Runtime.ExceptionServices;
using System.Threading;
using System.Windows.Threading;
using Azure.Messaging.ServiceBus;
using Azure.Messaging.ServiceBus.Administration;
using ServiceBusWorkbench.App.Investigation;
using ServiceBusWorkbench.Core.Connection;
using ServiceBusWorkbench.Core.Investigation;
using ServiceBusWorkbench.Core.ServiceBus;
using ServiceBusWorkbench.Presentation.Investigation;

namespace ServiceBusWorkbench.App.Tests;

/// <summary>
/// A status check started from the main window reads the broker on pool threads; its progress must still reach the
/// window on the UI thread, or the window's handlers touch WPF off-thread and the check ends as unavailable (P2-13).
/// </summary>
[Collection("WPF presentation")]
public sealed class ReplayStatusCheckThreadTests
{
    private static readonly ConnectionProfile Profile = ConnectionProfileDefaults.LocalEmulator;
    private static readonly EntityAddress Orders = new(EntityKind.Queue, "orders");

    [Fact]
    [Trait("TestCategory", "UiRender")]
    public void Status_check_progress_from_pool_threads_reaches_the_main_window_on_its_thread() => OnSta(() =>
    {
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        var original = new MessageDelivery(new DeliveryIdentity(1, Orders, MessageBucket.DeadLetter, 7), new ExplorerMessage(
            "original-order", 7, "{}", 2, null, null, 0, "application/json", null, null, null,
            new Dictionary<string, object?>(), new Dictionary<string, object?>()));
        var family = ReplayLineage.Reserve(original, []).Family;
        var attempt = new ReplayAttempt(Guid.NewGuid(), "profile", ReplayNamespace.Fingerprint(Profile),
            new ReplayReservation(family, "replay-one"), Orders, 7, ReplayLineage.Fingerprint(original), "original-order",
            DateTimeOffset.UtcNow.AddMinutes(-1), ReplaySendStatus.Confirmed, DateTimeOffset.UtcNow.AddSeconds(-50));
        var store = new Store(attempt);
        var workspace = new InvestigationWorkspace(store,
            new BrokerConnectionWorkflow(() => new Factory(), _ => new Browser(), _ => new PoolThreadMessages()), null, null);
        var window = new InvestigationWindow(workspace);
        int uiThread = Environment.CurrentManagedThreadId;
        var reports = new List<(int Thread, bool Running)>();
        workspace.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(InvestigationWorkspace.StatusCheck))
                reports.Add((Environment.CurrentManagedThreadId, workspace.StatusCheck?.IsRunning == true));
        };
        try
        {
            window.Show();
            Complete(workspace.ConnectAsync());

            Complete(workspace.CheckReplayStatusAsync(workspace.CurrentReplayHistory));

            var observation = Assert.Single(store.Saved.ReplayAttempts).Observation!;
            Assert.Null(observation.Limitation);
            Assert.True(observation.IsAbsent);
            Assert.Equal(250, observation.ScannedDeliveries);
            Assert.True(reports.Count(report => report.Running) > 2, "The check reported no progress while reading.");
            Assert.All(reports, report => Assert.Equal(uiThread, report.Thread));
        }
        finally
        {
            Complete(workspace.DisposeAsync().AsTask());
            window.Close();
        }
    });

    private static void OnSta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() => { try { action(); } catch (Exception exception) { failure = exception; } }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(30)), "The status check proof exceeded 30 seconds.");
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private static void Complete(Task task)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!task.IsCompleted)
        {
            if (DateTime.UtcNow > deadline) throw new TimeoutException("The workspace did not finish in time.");
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() => frame.Continue = false));
            Dispatcher.PushFrame(frame);
            Thread.Sleep(5);
        }
        task.GetAwaiter().GetResult();
    }

    private sealed class Store(params ReplayAttempt[] attempts) : IWorkspacePreferencesStore
    {
        public WorkspacePreferences Saved { get; private set; } = new()
        {
            Profiles = [new("profile", Profile)], SelectedProfileId = "profile", CloseToTray = false, WasConnected = false,
            ReplayAttempts = attempts
        };
        public Task<PreferencesLoadResult> LoadAsync(CancellationToken cancellationToken) => Task.FromResult(new PreferencesLoadResult(Saved));
        public Task SaveAsync(WorkspacePreferences preferences, CancellationToken cancellationToken) { Saved = preferences; return Task.CompletedTask; }
    }

    private sealed class Factory : IServiceBusClientFactory
    {
        public ServiceBusAdministrationClient AdministrationClient => throw new InvalidOperationException();
        public ServiceBusClient RuntimeClient => throw new InvalidOperationException();
        public Task ConnectAsync(ConnectionProfile profile, CancellationToken cancellationToken) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class Browser : IInvestigationEntityBrowser
    {
        public Task<EntityDiscoverySnapshot> DiscoverAsync(CancellationToken cancellationToken) => Task.FromResult(
            new EntityDiscoverySnapshot([new(new ServiceBusEntityNode(EntityKind.Queue, "orders", null, new(0, 0, 0, 0),
                new("orders", "Active", null, null, null, null, null, null, null)),
                new(new(0, CountAvailability.Known), new(0, CountAvailability.Known), new(0, CountAvailability.Known)))],
                DateTimeOffset.UtcNow, true, []));
    }

    /// <summary>250 Active messages in "orders"; every peek finishes on a pool thread, as a real broker call does.</summary>
    private sealed class PoolThreadMessages : IServiceBusMessageService
    {
        private static readonly ExplorerMessage[] Active = Enumerable.Range(1, 250).Select(sequence => new ExplorerMessage(
            $"other-{sequence}", sequence, "{}", 2, null, null, 0, "application/json", null, null, null,
            new Dictionary<string, object?>(), new Dictionary<string, object?>())).ToArray();

        public async Task<IReadOnlyList<ExplorerMessage>> PeekMessagesAsync(EntityAddress address, MessageBucket bucket, int take,
            long? fromSequenceNumber, CancellationToken cancellationToken)
        {
            await Task.Delay(1, cancellationToken).ConfigureAwait(false);
            return address == Orders && bucket == MessageBucket.Active
                ? Active.Where(message => fromSequenceNumber is null || message.SequenceNumber >= fromSequenceNumber).Take(take).ToArray()
                : [];
        }

        public Task SendMessageAsync(SendMessageCommand command, CancellationToken cancellationToken) => throw new InvalidOperationException();
    }
}
