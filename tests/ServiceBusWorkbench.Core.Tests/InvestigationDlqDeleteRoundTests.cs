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
    public async Task A_target_beyond_what_a_round_could_read_is_reached_by_a_wider_round()
    {
        var broker = new Broker(9, 10, 11, 2);
        var result = await new DlqDeliveryDeleter(broker.Open, maxScannedDeliveries: 2).DeleteAsync([Delivery(2)], default);

        Assert.Equal(DlqDeleteStatus.Confirmed, Assert.Single(result.Outcomes).Status);
        Assert.False(result.ScanLimitReached);
        Assert.Equal(2, result.Rounds);
        Assert.Equal(new long[] { 9, 10, 11 }, broker.Remaining);
        Assert.Empty(broker.Locked);
    }

    [Fact]
    public async Task The_delete_ends_when_it_has_read_its_total_limit_and_reports_the_limit()
    {
        var broker = new Broker(9, 10, 11, 12, 13, 2);
        var result = await new DlqDeliveryDeleter(broker.Open, maxScannedDeliveries: 1, maxTotalScanned: 3)
            .DeleteAsync([Delivery(2)], default);

        Assert.Equal(DlqDeleteStatus.Unavailable, Assert.Single(result.Outcomes).Status);
        Assert.True(result.ScanLimitReached);
        Assert.Equal(2, result.Rounds);
        Assert.Equal(3, result.ScannedDeliveries);
        Assert.Empty(broker.Locked);
    }

    [Fact]
    public async Task Each_queue_gets_its_share_of_the_round_read_limit()
    {
        var orders = new Broker(9, 10, 11, 2);
        var billing = new Broker(3);
        var reports = new List<DlqDeleteProgress>();
        var result = await new DlqDeliveryDeleter(Sources((Queue, orders), (Billing, billing)), maxScannedDeliveries: 3)
            .DeleteAsync([Delivery(2), Delivery(3, Billing)], default, new Collect(reports));

        Assert.All(result.Outcomes, outcome => Assert.Equal(DlqDeleteStatus.Confirmed, outcome.Status));
        Assert.Equal(1, Assert.Single(reports, report => report.JustDeleted?.Source == Billing).Round);
    }

    [Fact]
    public async Task A_queue_left_unread_because_the_limit_was_used_up_is_not_attempted()
    {
        var result = await new DlqDeliveryDeleter(Sources((Queue, new Broker(9, 2)), (Billing, new Broker(3))),
                maxScannedDeliveries: 1, maxTotalScanned: 1)
            .DeleteAsync([Delivery(2), Delivery(3, Billing)], default);

        Assert.Equal(new[] { DlqDeleteStatus.Unavailable, DlqDeleteStatus.NotAttempted }, result.Outcomes.Select(outcome => outcome.Status));
        Assert.True(result.ScanLimitReached);
    }

    [Fact]
    public async Task Each_round_and_the_round_after_the_lock_wait_announce_themselves_before_deleting()
    {
        var broker = new Broker(9, 2, 10, 3) { LockedUntilWait = { 3 } };
        var deleter = new DlqDeliveryDeleter(broker.Open, maxScannedDeliveries: 3,
            delay: (_, _) => { broker.LockedUntilWait.Clear(); return Task.CompletedTask; });
        var reports = new List<DlqDeleteProgress>();
        await deleter.DeleteAsync([Delivery(2), Delivery(3)], default, new Collect(reports));

        int waiting = reports.FindIndex(report => report.WaitingForLocks);
        Assert.Equal(new DlqDeleteProgress(0, 2, 1, null), reports[0]);
        Assert.Contains(new DlqDeleteProgress(1, 2, 2, null), reports);
        Assert.Equal(new DlqDeleteProgress(1, 2, 3, null), reports[waiting + 1]);
    }

    [Fact]
    public async Task Stop_lets_a_complete_already_sent_finish()
    {
        using var stop = new CancellationTokenSource();
        var broker = new Broker(9, 2, 3) { BeforeComplete = stop.Cancel };
        var result = await new DlqDeliveryDeleter(broker.Open).DeleteAsync([Delivery(2), Delivery(3)], stop.Token);

        Assert.Equal(new[] { DlqDeleteStatus.Confirmed, DlqDeleteStatus.NotAttempted }, result.Outcomes.Select(outcome => outcome.Status));
        Assert.False(result.CleanupIncomplete);
        Assert.Equal(new long[] { 9, 3 }, broker.Remaining);
    }

    [Fact]
    public async Task Releasing_many_held_messages_gets_time_in_proportion_to_their_number()
    {
        var broker = new Broker([.. Enumerable.Range(100, 64).Select(sequence => (long)sequence), 2]) { AbandonDelay = TimeSpan.FromMilliseconds(30) };
        var result = await new DlqDeliveryDeleter(broker.Open, releaseTime: TimeSpan.FromMilliseconds(100)).DeleteAsync([Delivery(2)], default);

        Assert.Equal(DlqDeleteStatus.Confirmed, Assert.Single(result.Outcomes).Status);
        Assert.False(result.CleanupIncomplete);
        Assert.Empty(broker.Locked);
    }

    [Fact]
    public async Task A_round_that_runs_out_of_time_is_followed_by_another()
    {
        var broker = new Broker(2, 9, 3) { BatchSize = 2, StallAtSequence = 3 };
        var result = await new DlqDeliveryDeleter(broker.Open, roundTime: TimeSpan.FromMilliseconds(300))
            .DeleteAsync([Delivery(2), Delivery(3)], default);

        Assert.All(result.Outcomes, outcome => Assert.Equal(DlqDeleteStatus.Confirmed, outcome.Status));
        Assert.Equal(2, result.Rounds);
    }

    [Fact]
    public async Task A_round_that_runs_out_of_time_before_deleting_anything_is_followed_by_another()
    {
        var broker = new Broker(9, 10, 2) { BatchSize = 2, StallAtSequence = 2 };
        var result = await new DlqDeliveryDeleter(broker.Open, roundTime: TimeSpan.FromMilliseconds(300))
            .DeleteAsync([Delivery(2)], default);

        Assert.Equal(DlqDeleteStatus.Confirmed, Assert.Single(result.Outcomes).Status);
        Assert.Equal(2, result.Rounds);
        Assert.Empty(broker.Locked);
    }

    [Fact]
    public async Task A_slow_queue_uses_only_its_share_of_the_round_time()
    {
        var orders = new Broker(9, 2) { StallAtSequence = 9 };
        var billing = new Broker(3);
        var reports = new List<DlqDeleteProgress>();
        var result = await new DlqDeliveryDeleter(Sources((Queue, orders), (Billing, billing)), roundTime: TimeSpan.FromMilliseconds(400))
            .DeleteAsync([Delivery(2), Delivery(3, Billing)], default, new Collect(reports));

        Assert.All(result.Outcomes, outcome => Assert.Equal(DlqDeleteStatus.Confirmed, outcome.Status));
        Assert.Equal(1, Assert.Single(reports, report => report.JustDeleted?.Source == Billing).Round);
    }

    [Fact]
    public async Task A_delete_that_ends_with_targets_out_of_reach_in_time_reports_the_limit()
    {
        var broker = new Broker(2) { StallAtSequence = 2, Stalls = int.MaxValue };
        var result = await new DlqDeliveryDeleter(broker.Open, roundTime: TimeSpan.FromMilliseconds(100))
            .DeleteAsync([Delivery(2)], default);

        Assert.Equal(DlqDeleteStatus.NotAttempted, Assert.Single(result.Outcomes).Status);
        Assert.True(result.ScanLimitReached);
    }

    [Fact]
    public async Task Three_rounds_in_a_row_cut_by_time_without_a_deletion_end_the_delete_and_report_the_limit()
    {
        // The same prefix of other messages returns to the head of the queue after each release, so further rounds would
        // read it again and stall again until the total read limit.
        var broker = new Broker(9, 10, 2) { BatchSize = 2, StallAtSequence = 2, Stalls = int.MaxValue };
        var result = await new DlqDeliveryDeleter(broker.Open, roundTime: TimeSpan.FromMilliseconds(50), maxTotalScanned: 40)
            .DeleteAsync([Delivery(2)], default);

        Assert.Equal(DlqDeleteStatus.NotAttempted, Assert.Single(result.Outcomes).Status);
        Assert.True(result.ScanLimitReached);
        Assert.Equal(3, result.Rounds);
        Assert.Empty(broker.Locked);
    }

    [Fact]
    public async Task Another_queue_reaching_its_read_share_does_not_add_a_fourth_round_cut_by_time_without_a_deletion()
    {
        // Orders stalls on the same released prefix every round; billing's target lies beyond every read share, so each
        // round would also be widened.
        var orders = new Broker(9, 10, 2) { BatchSize = 2, StallAtSequence = 2, Stalls = int.MaxValue };
        var billing = new Broker([.. Enumerable.Range(100, 1_000).Select(sequence => (long)sequence), 3]);
        var result = await new DlqDeliveryDeleter(Sources((Queue, orders), (Billing, billing)), maxScannedDeliveries: 8,
                roundTime: TimeSpan.FromMilliseconds(50), maxTotalScanned: 1_000)
            .DeleteAsync([Delivery(2), Delivery(3, Billing)], default);

        Assert.Equal(3, result.Rounds);
        Assert.True(result.ScanLimitReached);
        Assert.DoesNotContain(result.Outcomes, outcome => outcome.Status == DlqDeleteStatus.Confirmed);
    }

    [Fact]
    public async Task Every_queue_gets_long_enough_to_find_it_empty_however_many_queues_share_the_round()
    {
        // Seven queues split 700 ms into 100 ms each, shorter than the 250 ms a receive waits before it returns empty.
        var queues = Enumerable.Range(1, 7)
            .Select(index => (Source: new EntityAddress(EntityKind.Queue, "queue-" + index),
                Broker: new Broker(index) { LockedUntilWait = { index }, EmptyReceiveWait = TimeSpan.FromMilliseconds(250) }))
            .ToArray();
        var deleter = new DlqDeliveryDeleter(Sources(queues), roundTime: TimeSpan.FromMilliseconds(700),
            delay: (_, _) => { foreach (var queue in queues) queue.Broker.LockedUntilWait.Clear(); return Task.CompletedTask; });
        var result = await deleter.DeleteAsync([.. queues.Select((queue, index) => Delivery(index + 1, queue.Source))], default);

        Assert.All(result.Outcomes, outcome => Assert.Equal(DlqDeleteStatus.Confirmed, outcome.Status));
        Assert.False(result.ScanLimitReached);
    }

    [Fact]
    public async Task A_queue_that_fails_once_is_read_again_in_the_next_round()
    {
        var broker = new Broker(9, 2) { FailedReceives = 1 };
        var result = await new DlqDeliveryDeleter(broker.Open).DeleteAsync([Delivery(2)], default);

        Assert.Equal(DlqDeleteStatus.Confirmed, Assert.Single(result.Outcomes).Status);
        Assert.Equal(2, result.Rounds);
    }

    [Fact]
    public async Task A_queue_that_fails_twice_leaves_its_targets_unavailable()
    {
        var broker = new Broker(9, 2) { FailedReceives = int.MaxValue };
        var result = await new DlqDeliveryDeleter(broker.Open).DeleteAsync([Delivery(2)], default);

        Assert.Equal(DlqDeleteStatus.Unavailable, Assert.Single(result.Outcomes).Status);
        Assert.Equal(2, result.Rounds);
        Assert.Equal(new long[] { 9, 2 }, broker.Remaining);
    }

    [Fact]
    public async Task An_uncertain_complete_is_not_released_and_not_reported_as_a_lock()
    {
        var broker = new Broker(2) { UncertainCompleteOf = { 2 } };
        var result = await new DlqDeliveryDeleter(broker.Open).DeleteAsync([Delivery(2)], default);

        Assert.Equal(DlqDeleteStatus.Uncertain, Assert.Single(result.Outcomes).Status);
        Assert.Equal(0, broker.AbandonCalls);
        Assert.False(result.CleanupIncomplete);
    }

    [Fact]
    public async Task An_uncertain_complete_is_not_progress_so_the_next_round_reads_wider()
    {
        var broker = new Broker(2, 9, 10, 3) { UncertainCompleteOf = { 2 } };
        var result = await new DlqDeliveryDeleter(broker.Open, maxScannedDeliveries: 2)
            .DeleteAsync([Delivery(2), Delivery(3)], default);

        Assert.Equal(new[] { DlqDeleteStatus.Uncertain, DlqDeleteStatus.Confirmed }, result.Outcomes.Select(outcome => outcome.Status));
        Assert.Equal(2, result.Rounds);
        Assert.Equal(5, result.ScannedDeliveries);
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
    public async Task A_target_still_locked_after_unlocking_ran_out_of_time_is_tried_once_more_and_the_lock_note_stays()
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
        // A lock it could not release may outlast the one-minute wait (a queue's lock can last up to 5 minutes), so the
        // lock note stays.
        Assert.True(result.CleanupIncomplete);
    }

    [Fact]
    public async Task A_target_locked_by_another_client_is_tried_once_more_after_the_lock_wait()
    {
        var broker = new Broker(9, 2) { LockedUntilWait = { 2 } };
        var waits = new List<TimeSpan>();
        var deleter = new DlqDeliveryDeleter(broker.Open,
            delay: (wait, _) => { waits.Add(wait); broker.LockedUntilWait.Clear(); return Task.CompletedTask; });
        var result = await deleter.DeleteAsync([Delivery(2)], default);

        Assert.Equal(DlqDeleteStatus.Confirmed, Assert.Single(result.Outcomes).Status);
        Assert.Equal(new[] { DlqDeliveryDeleter.DefaultLockWait }, waits);
        Assert.False(result.CleanupIncomplete);
    }

    [Fact]
    public async Task A_locked_target_gets_the_lock_wait_while_other_targets_take_more_rounds()
    {
        var orders = new Broker(2) { LockedUntilWait = { 2 } };
        var billing = new Broker(5, 9, 10, 11, 6);
        int waits = 0;
        var deleter = new DlqDeliveryDeleter(Sources((Queue, orders), (Billing, billing)), maxScannedDeliveries: 4,
            delay: (_, _) => { waits++; orders.LockedUntilWait.Clear(); return Task.CompletedTask; });
        var result = await deleter.DeleteAsync([Delivery(2), Delivery(5, Billing), Delivery(6, Billing)], default);

        Assert.All(result.Outcomes, outcome => Assert.Equal(DlqDeleteStatus.Confirmed, outcome.Status));
        Assert.Equal(1, waits);
    }

    [Fact]
    public async Task A_target_that_is_gone_ends_the_delete_without_a_lock_wait()
    {
        var broker = new Broker(9);
        int waits = 0;
        var deleter = new DlqDeliveryDeleter(broker.Open, delay: (_, _) => { waits++; return Task.CompletedTask; });
        var result = await deleter.DeleteAsync([Delivery(2)], default);

        Assert.Equal(DlqDeleteStatus.Unavailable, Assert.Single(result.Outcomes).Status);
        Assert.Equal(0, waits);
        Assert.Equal(1, result.Rounds);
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

    private static readonly EntityAddress Billing = new(EntityKind.Queue, "billing");

    private static MessageDelivery Delivery(long sequence, EntityAddress? source = null) =>
        new(new(1, source ?? Queue, MessageBucket.DeadLetter, sequence), MessageProjection.Create(Message(sequence)));

    /// <summary>Opens each queue's own dead-letter queue.</summary>
    private static Func<EntityAddress, IDlqDeleteReceiver> Sources(params (EntityAddress Source, Broker Broker)[] queues) =>
        source => queues.Single(queue => queue.Source == source).Broker.Open(source);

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
        /// <summary>Completing these removes them, but the response is lost.</summary>
        public HashSet<long> UncertainCompleteOf { get; } = [];
        /// <summary>A receive of a batch holding this message waits until it is cancelled, <see cref="Stalls"/> times.</summary>
        public long? StallAtSequence { get; init; }
        public int Stalls { get; set; } = 1;
        public int FailedReceives { get; set; }
        public Action? BeforeComplete { get; init; }
        public int BatchSize { get; init; } = int.MaxValue;
        public TimeSpan AbandonDelay { get; init; }
        /// <summary>How long a receive waits for a first message before it returns an empty batch.</summary>
        public TimeSpan EmptyReceiveWait { get; init; }
        public int MostConcurrentAbandons { get; private set; }
        public int AbandonCalls { get; private set; }

        public long[] Remaining { get { lock (gate) return [.. messages]; } }

        public IDlqDeleteReceiver Open(EntityAddress source) => new Receiver(this);

        private sealed class Receiver(Broker broker) : IDlqDeleteReceiver
        {
            private readonly List<long> mine = [];

            public async Task<IReadOnlyList<ServiceBusReceivedMessage>> ReceiveAsync(int take, CancellationToken token)
            {
                token.ThrowIfCancellationRequested();
                if (broker.FailedReceives > 0)
                {
                    broker.FailedReceives--;
                    throw new InvalidOperationException("Receive failed.");
                }
                long[] batch;
                lock (broker.gate)
                    batch = broker.messages.Where(sequence => !broker.Locked.Contains(sequence) && !broker.LockedUntilWait.Contains(sequence))
                        .Take(Math.Min(take, broker.BatchSize)).ToArray();
                if (broker.StallAtSequence is { } stall && batch.Contains(stall) && broker.Stalls > 0)
                {
                    broker.Stalls--;
                    await Task.Delay(Timeout.Infinite, token);
                }
                if (batch.Length == 0 && broker.EmptyReceiveWait > TimeSpan.Zero) await Task.Delay(broker.EmptyReceiveWait, token);
                lock (broker.gate) foreach (long sequence in batch) broker.Locked.Add(sequence);
                mine.AddRange(batch);
                return batch.Select(Message).ToArray();
            }

            // A peek sees locked messages too.
            public Task<ServiceBusReceivedMessage?> PeekAsync(long sequenceNumber, CancellationToken token)
            {
                lock (broker.gate)
                    return Task.FromResult(broker.messages.Contains(sequenceNumber) ? Message(sequenceNumber) : null);
            }

            public Task CompleteAsync(ServiceBusReceivedMessage message, CancellationToken token)
            {
                broker.BeforeComplete?.Invoke();
                token.ThrowIfCancellationRequested();
                lock (broker.gate)
                {
                    broker.messages.Remove(message.SequenceNumber);
                    broker.Locked.Remove(message.SequenceNumber);
                }
                if (broker.UncertainCompleteOf.Contains(message.SequenceNumber)) throw new TimeoutException("Settlement outcome unknown.");
                return Task.CompletedTask;
            }

            public async Task AbandonAsync(ServiceBusReceivedMessage message, CancellationToken token)
            {
                lock (broker.gate)
                {
                    broker.AbandonCalls++;
                    broker.MostConcurrentAbandons = Math.Max(broker.MostConcurrentAbandons, ++broker.concurrentAbandons);
                }
                try
                {
                    if (broker.AbandonDelay > TimeSpan.Zero) await Task.Delay(broker.AbandonDelay, token);
                    bool gone;
                    lock (broker.gate) gone = !broker.messages.Contains(message.SequenceNumber);
                    if (gone || broker.FailAbandonOf.Contains(message.SequenceNumber)) throw new InvalidOperationException("Lock lost.");
                    lock (broker.gate) broker.Locked.Remove(message.SequenceNumber);
                }
                finally { lock (broker.gate) broker.concurrentAbandons--; }
            }

            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }
}
