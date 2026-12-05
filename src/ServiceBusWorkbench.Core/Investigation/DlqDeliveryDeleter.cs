using Azure.Messaging.ServiceBus;
using ServiceBusWorkbench.Core.ServiceBus;

namespace ServiceBusWorkbench.Core.Investigation;

public enum DlqDeleteStatus { Confirmed, Unavailable, Uncertain, NotAttempted }
public sealed record DlqDeleteOutcome(DeliveryIdentity Identity, DlqDeleteStatus Status);
public sealed record DlqDeleteResult(IReadOnlyList<DlqDeleteOutcome> Outcomes, bool ScanLimitReached, bool CleanupIncomplete,
    int Rounds = 1, int ScannedDeliveries = 0);

/// <summary>
/// Where a delete stands: confirmed deletions of the total, the round and the queue it reads, whether it waits for locks
/// to expire, and the delivery it has just deleted.
/// </summary>
public sealed record DlqDeleteProgress(int Deleted, int Total, int Round, EntityAddress? Source,
    bool WaitingForLocks = false, DeliveryIdentity? JustDeleted = null);

public interface IDlqDeleteReceiver : IAsyncDisposable
{
    Task<IReadOnlyList<ServiceBusReceivedMessage>> ReceiveAsync(int take, CancellationToken cancellationToken);

    /// <summary>The delivery with this sequence number, even while a lock hides it from receiving; <c>null</c> when it is gone.</summary>
    Task<ServiceBusReceivedMessage?> PeekAsync(long sequenceNumber, CancellationToken cancellationToken);

    Task CompleteAsync(ServiceBusReceivedMessage message, CancellationToken cancellationToken);
    Task AbandonAsync(ServiceBusReceivedMessage message, CancellationToken cancellationToken);
}

/// <summary>
/// Targets only captured DLQ deliveries, in rounds: each round reads up to its limit of deliveries for its own time limit,
/// both shared between the queues it reads, and releases every non-target lock it took before the next round starts.
/// Rounds continue while they delete something, run out of time after reading something (at most three times in a row
/// without a deletion), or must read a queue that failed once again; a round that read its whole limit and deleted nothing
/// is followed by one that may read twice as far. All rounds together read at most the total limit.
/// </summary>
public sealed class DlqDeliveryDeleter
{
    public static readonly TimeSpan DefaultRoundTime = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan DefaultLockWait = TimeSpan.FromSeconds(60);
    private const int ReceiveBatch = 100;
    private const int ParallelReleases = 16;
    private const int TotalRoundLimits = 10;
    private const int MaxTimeCutsWithoutDeletion = 3;
    /// <summary>
    /// Every queue gets at least this much of a round, or the whole round when that is shorter: a receive waits up to
    /// 5 seconds for a first message, and only the empty batch that follows lets the round look for locked targets.
    /// </summary>
    private static readonly TimeSpan MinimumQueueTime = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan DefaultReleaseTime = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan ReleaseTimePerMessage = TimeSpan.FromMilliseconds(5);
    private static readonly TimeSpan SettleTime = TimeSpan.FromSeconds(10);

    private readonly Func<EntityAddress, IDlqDeleteReceiver> createReceiver;
    private readonly int maxScannedDeliveries;
    private readonly int maxTotalScanned;
    private readonly TimeSpan roundTime;
    private readonly TimeSpan lockWait;
    private readonly TimeSpan releaseTime;
    private readonly Func<TimeSpan, CancellationToken, Task> delay;

    /// <param name="maxScannedDeliveries">How many deliveries the first round may read.</param>
    /// <param name="maxTotalScanned">How many deliveries all rounds together may read; ten round limits by default.</param>
    /// <param name="releaseTime">How long releasing the held deliveries may take, before the share each held one adds.</param>
    public DlqDeliveryDeleter(Func<EntityAddress, IDlqDeleteReceiver> createReceiver, int maxScannedDeliveries = 10_000,
        TimeSpan? roundTime = null, TimeSpan? lockWait = null, Func<TimeSpan, CancellationToken, Task>? delay = null,
        int? maxTotalScanned = null, TimeSpan? releaseTime = null)
    {
        this.createReceiver = createReceiver ?? throw new ArgumentNullException(nameof(createReceiver));
        if (maxScannedDeliveries < 1) throw new ArgumentOutOfRangeException(nameof(maxScannedDeliveries));
        if (maxTotalScanned < 1) throw new ArgumentOutOfRangeException(nameof(maxTotalScanned));
        this.maxScannedDeliveries = maxScannedDeliveries;
        this.maxTotalScanned = maxTotalScanned ?? (int)Math.Min((long)maxScannedDeliveries * TotalRoundLimits, int.MaxValue);
        this.roundTime = roundTime ?? DefaultRoundTime;
        this.lockWait = lockWait ?? DefaultLockWait;
        this.releaseTime = releaseTime ?? DefaultReleaseTime;
        this.delay = delay ?? Task.Delay;
    }

    public async Task<DlqDeleteResult> DeleteAsync(IReadOnlyList<MessageDelivery> targets, CancellationToken cancellationToken,
        IProgress<DlqDeleteProgress>? progress = null)
    {
        ValidateTargets(targets);
        var run = new DeleteRun(targets, progress);
        var pending = targets.ToList();
        var locked = new List<MessageDelivery>();
        int readLimit = maxScannedDeliveries, timeCutsWithoutDeletion = 0;
        bool cleanupIncomplete = false, limitReached = false, timeRanOut = false, waitedForLocks = false;
        while (!cancellationToken.IsCancellationRequested && run.Scanned < maxTotalScanned)
        {
            if (pending.Count == 0)
            {
                // Targets still in their queue that no round could receive are locked, by this delete or another client.
                if (waitedForLocks || locked.Count == 0) break;
                waitedForLocks = true;
                run.Report(null, waitingForLocks: true);
                try { await delay(lockWait, cancellationToken).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
                (pending, locked) = (locked, []);
            }
            run.Round++;
            run.Report(null);
            var round = await DeleteRoundAsync(run, pending, Math.Min(readLimit, maxTotalScanned - run.Scanned), cancellationToken)
                .ConfigureAwait(false);
            cleanupIncomplete |= round.CleanupIncomplete;
            limitReached = round.LimitReached;
            locked.AddRange(pending.Where(target => round.Locked.Contains(target.Identity)));
            // Released messages return to the head of the queue, so only a wider round reads past them.
            bool widen = round.Deleted == 0 && round.LimitReached;
            if (widen) readLimit = (int)Math.Min(2L * readLimit, int.MaxValue);
            // A round cut by time goes on while it reads something, but only a few times in a row without deleting anything:
            // the released prefix it read returns to the head of the queue, so the next round would read the same prefix.
            // That limit holds whatever else would continue, such as another queue reaching its read share.
            timeCutsWithoutDeletion = round.Deleted > 0 ? 0 : timeCutsWithoutDeletion + (round.OutOfTime ? 1 : 0);
            bool again = round.Deleted > 0 || (timeCutsWithoutDeletion < MaxTimeCutsWithoutDeletion
                && (widen || round.RetryFailed || (round.OutOfTime && round.Scanned > 0)));
            timeRanOut |= !again && round.OutOfTime;
            pending = again ? pending.Where(target => round.CutShort.Contains(target.Identity)).ToList() : [];
        }
        limitReached |= timeRanOut || (run.Scanned >= maxTotalScanned && pending.Count + locked.Count > 0);
        return new(targets.Select(target => new DlqDeleteOutcome(target.Identity, run.Outcomes[target.Identity])).ToArray(),
            limitReached && run.Outcomes.Values.Any(status => status is DlqDeleteStatus.Unavailable or DlqDeleteStatus.NotAttempted),
            cleanupIncomplete, run.Round, run.Scanned);
    }

    private static void ValidateTargets(IReadOnlyList<MessageDelivery> targets)
    {
        ArgumentNullException.ThrowIfNull(targets);
        if (targets.Any(target => target is null || target.Identity.Bucket != MessageBucket.DeadLetter)
            || targets.Select(target => target.Identity.ConnectionGeneration).Distinct().Count() > 1
            || targets.Select(target => target.Identity).Distinct().Count() != targets.Count)
            throw new ArgumentException("Delete requires distinct DLQ deliveries from one connection generation.", nameof(targets));
        foreach (var target in targets) _ = ReplayLineage.Destination(target.Identity.Source);
    }

    private async Task<RoundResult> DeleteRoundAsync(DeleteRun run, IReadOnlyList<MessageDelivery> pending, int readLimit,
        CancellationToken stop)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var result = new RoundResult();
        var sources = pending.GroupBy(target => target.Identity.Source).ToArray();
        for (int index = 0; index < sources.Length; index++)
        {
            var group = sources[index];
            // Each queue gets an equal share of what is left of the limit and the time, so no queue starves another;
            // a queue never gets less time than an equal share of the whole round, even after a slow release, nor less than
            // the minimum, even when many queues then make the round longer.
            int sourcesLeft = sources.Length - index, share = (readLimit - result.Scanned + sourcesLeft - 1) / sourcesLeft;
            var timeShare = TimeSpan.FromTicks(Math.Max(Math.Min(roundTime.Ticks, MinimumQueueTime.Ticks),
                Math.Max(roundTime.Ticks / sources.Length, (roundTime - clock.Elapsed).Ticks / sourcesLeft)));
            using var sourceTime = CancellationTokenSource.CreateLinkedTokenSource(stop);
            sourceTime.CancelAfter(timeShare);
            var remaining = group.ToDictionary(target => target.Identity.SequenceNumber);
            var held = new List<ServiceBusReceivedMessage>();
            var locked = new HashSet<DeliveryIdentity>();
            IDlqDeleteReceiver? receiver = null;
            bool skipped = share == 0, sourceRead = false, failed = false;
            int read = 0;
            try
            {
                stop.ThrowIfCancellationRequested();
                if (skipped) continue;
                receiver = createReceiver(group.Key);
                while (remaining.Count > 0 && read < share)
                {
                    sourceTime.Token.ThrowIfCancellationRequested();
                    var batch = await receiver.ReceiveAsync(Math.Min(ReceiveBatch, share - read), sourceTime.Token).ConfigureAwait(false);
                    // Own every returned lock before cancellation or projection can fail.
                    held.AddRange(batch);
                    read += batch.Count;
                    result.Scanned += batch.Count;
                    run.Scanned += batch.Count;
                    if (batch.Count == 0) { sourceRead = true; break; }
                    foreach (var message in batch)
                    {
                        if (!remaining.TryGetValue(message.SequenceNumber, out var target) || !Matches(target, message)) continue;
                        // Checked right before Complete, so Stop pressed while comparing sends none.
                        sourceTime.Token.ThrowIfCancellationRequested();
                        remaining.Remove(message.SequenceNumber);
                        // Once Complete is sent the message is never abandoned: the broker may have completed it
                        // before its response was lost, and abandoning it would then report a lock that is not there.
                        held.Remove(message);
                        if (await CompleteAsync(receiver, message).ConfigureAwait(false))
                        {
                            result.Deleted++;
                            run.Outcomes[target.Identity] = DlqDeleteStatus.Confirmed;
                            run.Report(group.Key, justDeleted: target.Identity);
                        }
                        else run.Outcomes[target.Identity] = DlqDeleteStatus.Uncertain;
                    }
                }
                if (sourceRead)
                    foreach (var target in remaining.Values)
                        if (await receiver.PeekAsync(target.Identity.SequenceNumber, sourceTime.Token).ConfigureAwait(false) is { } peeked
                            && Matches(target, peeked)) locked.Add(target.Identity);
            }
            catch (OperationCanceledException) when (sourceTime.IsCancellationRequested) { }
            catch (Exception) { failed = true; /* Per-delivery outcomes below retain all completed settlements. */ }
            finally
            {
                bool retry = failed && run.FailedSources.Add(group.Key);
                foreach (var target in remaining.Values)
                    run.Outcomes[target.Identity] = Classify(target.Identity, result, stop.IsCancellationRequested,
                        sourceTime.IsCancellationRequested, skipped, failed, retry, sourceRead, locked);
                if (receiver is not null)
                    result.CleanupIncomplete |= !await ReleaseAsync(receiver, held).ConfigureAwait(false);
            }
        }
        return result;
    }

    private static bool Matches(MessageDelivery target, ServiceBusReceivedMessage message) =>
        ReplayLineage.Fingerprint(target) == ReplayLineage.Fingerprint(new MessageDelivery(target.Identity, MessageProjection.Create(message)));

    // A settlement already sent must not be cancelled by Stop or the queue's time limit, so it gets its own time limit.
    private static async Task<bool> CompleteAsync(IDlqDeleteReceiver receiver, ServiceBusReceivedMessage message)
    {
        using var settle = new CancellationTokenSource(SettleTime);
        try
        {
            await receiver.CompleteAsync(message, settle.Token).ConfigureAwait(false);
            return true;
        }
        catch (Exception) { return false; }
    }

    /// <summary>What a target the round did not settle becomes, and whether a later round may try it again.</summary>
    private static DlqDeleteStatus Classify(DeliveryIdentity target, RoundResult result, bool stopped, bool outOfTime,
        bool skipped, bool failed, bool retry, bool sourceRead, HashSet<DeliveryIdentity> locked)
    {
        if (stopped) return DlqDeleteStatus.NotAttempted;
        if (outOfTime || skipped)
        {
            // A skipped queue got no share of the read limit; the next round may reach it.
            result.CutShort.Add(target);
            result.LimitReached |= skipped;
            result.OutOfTime |= outOfTime;
            return DlqDeleteStatus.NotAttempted;
        }
        if (failed)
        {
            // A queue's first failure may be passing, so a later round reads it once more; its second failure is final.
            if (retry) result.CutShort.Add(target);
            result.RetryFailed |= retry;
            return DlqDeleteStatus.Unavailable;
        }
        if (sourceRead)
        {
            if (locked.Contains(target)) result.Locked.Add(target);
            return DlqDeleteStatus.Unavailable;
        }
        result.CutShort.Add(target);
        result.LimitReached = true;
        return DlqDeleteStatus.Unavailable;
    }

    // Releasing gets more time the more messages it holds, so a full round's locks are not left to expire.
    private async Task<bool> ReleaseAsync(IDlqDeleteReceiver receiver, IReadOnlyList<ServiceBusReceivedMessage> held)
    {
        int failures = 0;
        using var cleanup = new CancellationTokenSource(releaseTime + ReleaseTimePerMessage * held.Count);
        try
        {
            await Parallel.ForEachAsync(held, new ParallelOptions { MaxDegreeOfParallelism = ParallelReleases, CancellationToken = cleanup.Token },
                async (message, token) =>
                {
                    try { await receiver.AbandonAsync(message, token).ConfigureAwait(false); }
                    catch (Exception) { Interlocked.Increment(ref failures); }
                }).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { failures++; }
        try { await receiver.DisposeAsync().AsTask().WaitAsync(cleanup.Token).ConfigureAwait(false); }
        catch (Exception) { failures++; }
        return failures == 0;
    }

    private sealed class DeleteRun(IReadOnlyList<MessageDelivery> targets, IProgress<DlqDeleteProgress>? progress)
    {
        public Dictionary<DeliveryIdentity, DlqDeleteStatus> Outcomes { get; } =
            targets.ToDictionary(target => target.Identity, _ => DlqDeleteStatus.NotAttempted);
        public int Round { get; set; }
        public int Scanned { get; set; }
        /// <summary>Queues that failed once; a second failure is not retried.</summary>
        public HashSet<EntityAddress> FailedSources { get; } = [];

        public void Report(EntityAddress? source, bool waitingForLocks = false, DeliveryIdentity? justDeleted = null) =>
            progress?.Report(new(Outcomes.Values.Count(status => status == DlqDeleteStatus.Confirmed), targets.Count, Round,
                source, waitingForLocks, justDeleted));
    }

    private sealed class RoundResult
    {
        public int Scanned { get; set; }
        /// <summary>Confirmed deletions only; an uncertain Complete is not progress.</summary>
        public int Deleted { get; set; }
        /// <summary>A queue stopped reading at its share of the limit, or got no share, while targets remained.</summary>
        public bool LimitReached { get; set; }
        /// <summary>A queue's share of the round time ended while targets remained.</summary>
        public bool OutOfTime { get; set; }
        /// <summary>A queue failed for the first time; the next round reads it again.</summary>
        public bool RetryFailed { get; set; }
        public bool CleanupIncomplete { get; set; }
        /// <summary>Not settled because the round ran out of time or reads; the next round may reach them.</summary>
        public HashSet<DeliveryIdentity> CutShort { get; } = [];
        /// <summary>Not received although the whole queue was read, yet still in it: a lock hides them until it expires.</summary>
        public HashSet<DeliveryIdentity> Locked { get; } = [];
    }
}
