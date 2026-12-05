using System.Collections.Concurrent;
using Azure.Messaging.ServiceBus;
using ServiceBusWorkbench.Presentation.Investigation;

namespace ServiceBusWorkbench.Presentation.Tests;

public sealed class MessageListLoadingTests
{
    // Dead letters one second apart from 10:00 on 21 July 2026; pages hold 50.
    private static ServiceBusReceivedMessage[] DeadLetters(int count) => Enumerable.Range(1, count)
        .Select(sequence => ServiceBusModelFactory.ServiceBusReceivedMessage(body: BinaryData.FromString("{}"),
            messageId: $"m-{sequence}", sequenceNumber: sequence,
            enqueuedTime: new DateTimeOffset(2026, 7, 21, 10, 0, 0, TimeSpan.Zero).AddSeconds(sequence)))
        .ToArray();

    private static async Task<WorkspaceFixture> OpenAsync(int deadLetters)
    {
        var fixture = await WorkspaceFixture.OpenAsync();
        fixture.Peeks.DeadLetters = DeadLetters(deadLetters);
        await fixture.Workspace.Browse.SelectAsync(fixture.Queue, deadLetter: true);
        return fixture;
    }

    private static long[] Sequences(WorkspaceFixture fixture) => fixture.Rows.Select(row => row.Key.SequenceNumber).ToArray();

    [Fact]
    public async Task A_page_taken_from_the_broker_stays_in_the_list_when_the_read_is_cancelled_before_it_is_shown()
    {
        await using var fixture = await OpenAsync(160);
        var browse = fixture.Workspace.Browse;
        var gate = fixture.Gate();
        fixture.Peeks.BeforePeek = () => gate.Task;
        // Holds the list's continuation the way the window's dispatcher queues it.
        var dispatcher = new HeldContinuations();
        var previous = SynchronizationContext.Current;
        Task reading;
        SynchronizationContext.SetSynchronizationContext(dispatcher);
        try { reading = browse.LoadMoreAsync(); }
        finally { SynchronizationContext.SetSynchronizationContext(previous); }

        gate.SetResult();
        dispatcher.RunNext(); // The broker's answer.
        dispatcher.RunNext(waitOnly: true); // The page is taken from the broker; showing it waits in the queue.
        Assert.Equal(50, fixture.Rows.Count);
        browse.Cancel(); // As a search starting does.
        dispatcher.RunAll();
        await reading;
        fixture.Peeks.BeforePeek = () => Task.CompletedTask;
        await browse.LoadPagesAsync(_ => true, CancellationToken.None);

        Assert.Equal(Enumerable.Range(1, 160).Select(sequence => (long)sequence), Sequences(fixture));
    }

    [Fact]
    public async Task A_page_read_that_ends_cancelled_without_anyone_stopping_it_is_logged_as_a_warning()
    {
        await using var fixture = await OpenAsync(160);
        // The broker call gives up on its own, as a timed out request does.
        fixture.Peeks.BeforePeek = () => Task.FromCanceled(new CancellationToken(canceled: true));
        int logged = fixture.Workspace.Activity.Count;

        await fixture.Workspace.RunReadAsync(fixture.Workspace.Browse.LoadMoreAsync);

        var entry = Assert.Single(fixture.Workspace.Activity.Skip(logged));
        Assert.True(entry.Warning);
        Assert.Contains("The list could not be loaded further: the broker did not send the next page in time.", entry.Message,
            StringComparison.Ordinal);
        Assert.Equal(50, fixture.Rows.Count);
        Assert.False(fixture.Workspace.Browse.IsBusy);
    }

    [Fact]
    public async Task A_read_the_user_stops_logs_nothing()
    {
        await using var fixture = await OpenAsync(160);
        var browse = fixture.Workspace.Browse;
        fixture.Peeks.BeforePeek = () => { browse.Cancel(); return Task.CompletedTask; };
        int logged = fixture.Workspace.Activity.Count;

        await fixture.Workspace.RunReadAsync(browse.LoadMoreAsync);

        Assert.Equal(logged, fixture.Workspace.Activity.Count);
        Assert.Equal(50, fixture.Rows.Count);
    }

    [Fact]
    public async Task Stop_pressed_while_a_slow_page_is_read_stays_a_stop_when_that_page_then_runs_out_of_time()
    {
        await using var fixture = await OpenAsync(160);
        var load = new MessageLoadViewModel(fixture.Workspace);
        // The page in flight ends cancelled after the user pressed Stop, as a page past its read timeout does.
        fixture.Peeks.BeforePeek = () => { load.Stop(); return Task.FromCanceled(new CancellationToken(canceled: true)); };
        int logged = fixture.Workspace.Activity.Count;

        await fixture.Workspace.RunReadAsync(load.LoadAsync);

        Assert.Equal(logged, fixture.Workspace.Activity.Count);
        Assert.Equal(50, fixture.Rows.Count);
        Assert.False(load.IsLoading);
        Assert.True(fixture.Workspace.Browse.CanLoadMore);
    }

    /// <summary>Queues posted continuations, which may come from any thread, until the test runs them.</summary>
    private sealed class HeldContinuations : SynchronizationContext
    {
        private readonly BlockingCollection<(SendOrPostCallback Callback, object? State)> queue = [];

        public override void Post(SendOrPostCallback d, object? state) => queue.Add((d, state));

        /// <summary>Waits for the next continuation and runs it, or with <paramref name="waitOnly"/> leaves it queued.</summary>
        public void RunNext(bool waitOnly = false)
        {
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (queue.Count == 0)
            {
                Assert.True(DateTime.UtcNow < deadline, "No continuation was posted.");
                Thread.Sleep(5);
            }
            if (waitOnly) return;
            var (callback, state) = queue.Take();
            callback(state);
        }

        public void RunAll()
        {
            while (queue.TryTake(out var next)) next.Callback(next.State);
        }
    }
}
