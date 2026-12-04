using Azure.Messaging.ServiceBus;
using ServiceBusWorkbench.Core.Investigation;
using ServiceBusWorkbench.Core.ServiceBus;

namespace ServiceBusWorkbench.Core.Tests;

/// <summary>Deleting in rounds: each round has its own read and time limit, and the next round starts by itself.</summary>
public sealed class InvestigationDlqDeleteRoundTests
{
    private static readonly EntityAddress Queue = new(EntityKind.Queue, "orders");

    [Fact]
    public async Task A_round_that_reaches_its_read_limit_is_followed_by_another_until_every_target_is_deleted()
    {
        var broker = new Broker(9, 2, 10, 3);
        var result = await new DlqDeliveryDeleter(broker.Open, maxScannedDeliveries: 3)
            .DeleteAsync([Delivery(2), Delivery(3)], default);

        Assert.All(result.Outcomes, outcome => Assert.Equal(DlqDeleteStatus.Confirmed, outcome.Status));
        Assert.Equal(new long[] { 9, 10 }, broker.Remaining);
        Assert.Equal(2, result.Rounds);
        Assert.False(result.ScanLimitReached);
    }

    [Fact]
    public async Task A_round_that_deletes_nothing_ends_the_delete_and_reports_the_limit()
    {
        var broker = new Broker(9, 10, 11, 2);
        var result = await new DlqDeliveryDeleter(broker.Open, maxScannedDeliveries: 2).DeleteAsync([Delivery(2)], default);

        Assert.Equal(DlqDeleteStatus.Unavailable, Assert.Single(result.Outcomes).Status);
        Assert.True(result.ScanLimitReached);
        Assert.Equal(1, result.Rounds);
        Assert.Equal(new long[] { 9, 10, 11, 2 }, broker.Remaining);
    }

    [Fact]
    public async Task A_round_that_runs_out_of_time_is_followed_by_another()
    {
        var broker = new Broker(2, 9, 3) { BatchSize = 2, StallOnceAtSequence = 3 };
        var result = await new DlqDeliveryDeleter(broker.Open, roundTime: TimeSpan.FromMilliseconds(300))
            .DeleteAsync([Delivery(2), Delivery(3)], default);

        Assert.All(result.Outcomes, outcome => Assert.Equal(DlqDeleteStatus.Confirmed, outcome.Status));
        Assert.Equal(2, result.Rounds);
    }

    [Fact]
    public async Task Progress_counts_every_deletion_with_its_round_and_queue()
    {
        var broker = new Broker(9, 2, 10, 3);
        var reports = new List<DlqDeleteProgress>();
        await new DlqDeliveryDeleter(broker.Open, maxScannedDeliveries: 3)
            .DeleteAsync([Delivery(2), Delivery(3)], default, new Collect(reports));

        var deletions = reports.Where(report => report.JustDeleted is not null).ToArray();
        Assert.Equal(new[] { (1, 1, 2L), (2, 2, 3L) },
            deletions.Select(report => (report.Deleted, report.Round, report.JustDeleted!.SequenceNumber)));
        Assert.All(reports, report => Assert.Equal(2, report.Total));
        Assert.All(deletions, report => Assert.Equal(Queue, report.Source));
    }

    [Fact]
    public async Task Stop_ends_the_delete_after_the_current_message_and_starts_no_new_round()
    {
        using var stop = new CancellationTokenSource();
        var broker = new Broker(9, 2, 10, 3);
        var reports = new Collect([], report => { if (report.JustDeleted is not null) stop.Cancel(); });
        var result = await new DlqDeliveryDeleter(broker.Open, maxScannedDeliveries: 3)
            .DeleteAsync([Delivery(2), Delivery(3)], stop.Token, reports);

        Assert.Equal(new[] { DlqDeleteStatus.Confirmed, DlqDeleteStatus.NotAttempted }, result.Outcomes.Select(outcome => outcome.Status));
        Assert.Equal(1, result.Rounds);
        Assert.Equal(new long[] { 9, 10, 3 }, broker.Remaining);
        Assert.Empty(broker.Locked);
    }

    [Fact]
    public async Task Other_messages_read_to_find_the_targets_are_released_in_parallel()
    {
        var broker = new Broker([.. Enumerable.Range(100, 40).Select(sequence => (long)sequence), 2]) { AbandonDelay = TimeSpan.FromMilliseconds(20) };
        var result = await new DlqDeliveryDeleter(broker.Open).DeleteAsync([Delivery(2)], default);

        Assert.Equal(DlqDeleteStatus.Confirmed, Assert.Single(result.Outcomes).Status);
        Assert.Empty(broker.Locked);
        Assert.True(broker.MostConcurrentAbandons > 1);
        Assert.Equal(41, result.ScannedDeliveries);
        Assert.False(result.CleanupIncomplete);
    }

    [Fact]
    public async Task A_target_still_locked_after_unlocking_ran_out_of_time_is_tried_once_more_after_the_lock_wait()
    {
        var broker = new Broker(9, 2) { LockedUntilWait = { 2 }, FailAbandonOf = { 9 } };
        var waits = new List<TimeSpan>();
        var deleter = new DlqDeliveryDeleter(broker.Open, lockWait: TimeSpan.FromSeconds(60),
            delay: (wait, _) => { waits.Add(wait); broker.LockedUntilWait.Clear(); return Task.CompletedTask; });
        var reports = new List<DlqDeleteProgress>();
        var result = await deleter.DeleteAsync([Delivery(2)], default, new Collect(reports));

        Assert.Equal(DlqDeleteStatus.Confirmed, Assert.Single(result.Outcomes).Status);
        Assert.Equal(new[] { TimeSpan.FromSeconds(60) }, waits);
        Assert.Contains(reports, report => report.WaitingForLocks);
        Assert.True(result.CleanupIncomplete);
    }

    [Fact]
    public async Task The_lock_wait_happens_at_most_once()
    {
        var broker = new Broker(9, 2) { LockedUntilWait = { 2 }, FailAbandonOf = { 9 } };
        int waits = 0;
        var deleter = new DlqDeliveryDeleter(broker.Open, delay: (_, _) => { waits++; return Task.CompletedTask; });
        var result = await deleter.DeleteAsync([Delivery(2)], default);

        Assert.Equal(DlqDeleteStatus.Unavailable, Assert.Single(result.Outcomes).Status);
        Assert.Equal(1, waits);
    }

    private static MessageDelivery Delivery(long sequence) =>
        new(new(1, Queue, MessageBucket.DeadLetter, sequence), MessageProjection.Create(Message(sequence)));

    private static ServiceBusReceivedMessage Message(long sequence) =>
        ServiceBusModelFactory.ServiceBusReceivedMessage(body: BinaryData.FromString("payload"),
            messageId: "id-" + sequence, sequenceNumber: sequence,
            enqueuedTime: DateTimeOffset.Parse("2026-09-12T12:00:00Z"));

    private sealed class Collect(List<DlqDeleteProgress> reports, Action<DlqDeleteProgress>? onReport = null) : IProgress<DlqDeleteProgress>
    {
        public void Report(DlqDeleteProgress value)
        {
            reports.Add(value);
            onReport?.Invoke(value);
        }
    }

    /// <summary>A dead-letter queue in sequence order: receiving locks, completing removes, abandoning unlocks.</summary>
    private sealed class Broker(params long[] sequences)
    {
        private readonly object gate = new();
        private readonly List<long> messages = [.. sequences];
        private int concurrentAbandons;

        public HashSet<long> Locked { get; } = [];
        public HashSet<long> LockedUntilWait { get; } = [];
        public HashSet<long> FailAbandonOf { get; } = [];
        public long? StallOnceAtSequence { get; set; }
        public int BatchSize { get; init; } = int.MaxValue;
        public TimeSpan AbandonDelay { get; init; }
        public int MostConcurrentAbandons { get; private set; }

        public long[] Remaining { get { lock (gate) return [.. messages]; } }

        public IDlqDeleteReceiver Open(EntityAddress source) => new Receiver(this);

        private sealed class Receiver(Broker broker) : IDlqDeleteReceiver
        {
            private readonly List<long> mine = [];

            public async Task<IReadOnlyList<ServiceBusReceivedMessage>> ReceiveAsync(int take, CancellationToken token)
            {
                token.ThrowIfCancellationRequested();
                long[] batch;
                lock (broker.gate)
                    batch = broker.messages.Where(sequence => !broker.Locked.Contains(sequence) && !broker.LockedUntilWait.Contains(sequence))
                        .Take(Math.Min(take, broker.BatchSize)).ToArray();
                if (broker.StallOnceAtSequence is { } stall && batch.Contains(stall))
                {
                    broker.StallOnceAtSequence = null;
                    await Task.Delay(Timeout.Infinite, token);
                }
                lock (broker.gate) foreach (long sequence in batch) broker.Locked.Add(sequence);
                mine.AddRange(batch);
                return batch.Select(Message).ToArray();
            }

            public Task CompleteAsync(ServiceBusReceivedMessage message, CancellationToken token)
            {
                token.ThrowIfCancellationRequested();
                lock (broker.gate)
                {
                    broker.messages.Remove(message.SequenceNumber);
                    broker.Locked.Remove(message.SequenceNumber);
                }
                return Task.CompletedTask;
            }

            public async Task AbandonAsync(ServiceBusReceivedMessage message, CancellationToken token)
            {
                lock (broker.gate) broker.MostConcurrentAbandons = Math.Max(broker.MostConcurrentAbandons, ++broker.concurrentAbandons);
                try
                {
                    if (broker.AbandonDelay > TimeSpan.Zero) await Task.Delay(broker.AbandonDelay, token);
                    if (broker.FailAbandonOf.Contains(message.SequenceNumber)) throw new InvalidOperationException("Lock lost.");
                    lock (broker.gate) broker.Locked.Remove(message.SequenceNumber);
                }
                finally { lock (broker.gate) broker.concurrentAbandons--; }
            }

            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }
}
