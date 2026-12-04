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
    Task CompleteAsync(ServiceBusReceivedMessage message, CancellationToken cancellationToken);
    Task AbandonAsync(ServiceBusReceivedMessage message, CancellationToken cancellationToken);
}

/// <summary>
/// Targets only captured DLQ deliveries, in rounds: each round reads up to its limit of deliveries for its own time limit,
/// and releases every non-target lock it took before the next round starts. Rounds continue while they delete something.
/// </summary>
public sealed class DlqDeliveryDeleter
{
    public static readonly TimeSpan DefaultRoundTime = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan DefaultLockWait = TimeSpan.FromSeconds(60);
    private const int ReceiveBatch = 100;
    private const int ParallelReleases = 16;
    private static readonly TimeSpan ReleaseTime = TimeSpan.FromSeconds(10);

    private readonly Func<EntityAddress, IDlqDeleteReceiver> createReceiver;
    private readonly int maxScannedDeliveries;
    private readonly TimeSpan roundTime;
    private readonly TimeSpan lockWait;
    private readonly Func<TimeSpan, CancellationToken, Task> delay;

    public DlqDeliveryDeleter(Func<EntityAddress, IDlqDeleteReceiver> createReceiver, int maxScannedDeliveries = 10_000,
        TimeSpan? roundTime = null, TimeSpan? lockWait = null, Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        this.createReceiver = createReceiver ?? throw new ArgumentNullException(nameof(createReceiver));
        if (maxScannedDeliveries < 1) throw new ArgumentOutOfRangeException(nameof(maxScannedDeliveries));
        this.maxScannedDeliveries = maxScannedDeliveries;
        this.roundTime = roundTime ?? DefaultRoundTime;
        this.lockWait = lockWait ?? DefaultLockWait;
        this.delay = delay ?? Task.Delay;
    }

    public async Task<DlqDeleteResult> DeleteAsync(IReadOnlyList<MessageDelivery> targets, CancellationToken cancellationToken,
        IProgress<DlqDeleteProgress>? progress = null)
    {
        ValidateTargets(targets);
        var run = new DeleteRun(targets, progress);
        var pending = targets.ToList();
        bool cleanupIncomplete = false, limitReached = false, waitedForLocks = false;
        while (pending.Count > 0 && !cancellationToken.IsCancellationRequested)
        {
            run.Round++;
            var round = await DeleteRoundAsync(run, pending, cancellationToken).ConfigureAwait(false);
            cleanupIncomplete |= round.CleanupIncomplete;
            limitReached = round.LimitReached;
            if (round.Settled > 0 && round.CutShort.Count > 0)
            {
                pending = pending.Where(target => round.CutShort.Contains(target.Identity)).ToList();
                continue;
            }
            // A target the round could not see may still hold a lock this delete failed to release; that lock expires.
            var hidden = pending.Where(target => round.NotFound.Contains(target.Identity)).ToList();
            if (waitedForLocks || !cleanupIncomplete || hidden.Count == 0) break;
            waitedForLocks = true;
            run.Report(null, waitingForLocks: true);
            try { await delay(lockWait, cancellationToken).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
            pending = hidden;
        }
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

    private async Task<RoundResult> DeleteRoundAsync(DeleteRun run, IReadOnlyList<MessageDelivery> pending, CancellationToken stop)
    {
        using var round = CancellationTokenSource.CreateLinkedTokenSource(stop);
        round.CancelAfter(roundTime);
        var result = new RoundResult();
        foreach (var group in pending.GroupBy(target => target.Identity.Source))
        {
            var remaining = group.ToDictionary(target => target.Identity.SequenceNumber);
            var held = new List<ServiceBusReceivedMessage>();
            IDlqDeleteReceiver? receiver = null;
            bool sourceRead = false, failed = false;
            try
            {
                round.Token.ThrowIfCancellationRequested();
                if (result.Scanned >= maxScannedDeliveries) continue;
                receiver = createReceiver(group.Key);
                while (remaining.Count > 0 && result.Scanned < maxScannedDeliveries)
                {
                    round.Token.ThrowIfCancellationRequested();
                    var batch = await receiver.ReceiveAsync(Math.Min(ReceiveBatch, maxScannedDeliveries - result.Scanned), round.Token)
                        .ConfigureAwait(false);
                    // Own every returned lock before cancellation or projection can fail.
                    held.AddRange(batch);
                    result.Scanned += batch.Count;
                    run.Scanned += batch.Count;
                    if (batch.Count == 0) { sourceRead = true; break; }
                    foreach (var message in batch)
                    {
                        round.Token.ThrowIfCancellationRequested();
                        if (!remaining.TryGetValue(message.SequenceNumber, out var target)) continue;
                        var observed = new MessageDelivery(target.Identity, MessageProjection.Create(message));
                        if (ReplayLineage.Fingerprint(target) != ReplayLineage.Fingerprint(observed)) continue;
                        remaining.Remove(message.SequenceNumber);
                        result.Settled++;
                        try
                        {
                            await receiver.CompleteAsync(message, round.Token).ConfigureAwait(false);
                            run.Outcomes[target.Identity] = DlqDeleteStatus.Confirmed;
                            held.Remove(message);
                            run.Report(group.Key, justDeleted: target.Identity);
                        }
                        catch (Exception)
                        {
                            // The broker may have completed the message before its response was lost.
                            run.Outcomes[target.Identity] = DlqDeleteStatus.Uncertain;
                        }
                    }
                }
            }
            catch (OperationCanceledException) when (round.IsCancellationRequested) { }
            catch (Exception) { failed = true; /* Per-delivery outcomes below retain all completed settlements. */ }
            finally
            {
                foreach (var target in remaining.Values)
                    run.Outcomes[target.Identity] = Classify(target.Identity, result, stop.IsCancellationRequested,
                        round.IsCancellationRequested, failed, sourceRead);
                if (receiver is not null)
                    result.CleanupIncomplete |= !await ReleaseAsync(receiver, held).ConfigureAwait(false);
            }
        }
        result.LimitReached = result.Scanned >= maxScannedDeliveries;
        return result;
    }

    /// <summary>What a target the round did not settle becomes, and whether the next round may try it again.</summary>
    private static DlqDeleteStatus Classify(DeliveryIdentity target, RoundResult result, bool stopped, bool outOfTime,
        bool failed, bool sourceRead)
    {
        if (stopped) return DlqDeleteStatus.NotAttempted;
        if (outOfTime) { result.CutShort.Add(target); return DlqDeleteStatus.NotAttempted; }
        if (failed) return DlqDeleteStatus.Unavailable;
        if (sourceRead) { result.NotFound.Add(target); return DlqDeleteStatus.Unavailable; }
        result.CutShort.Add(target);
        return DlqDeleteStatus.Unavailable;
    }

    private static async Task<bool> ReleaseAsync(IDlqDeleteReceiver receiver, IReadOnlyList<ServiceBusReceivedMessage> held)
    {
        int failures = 0;
        using var cleanup = new CancellationTokenSource(ReleaseTime);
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

        public void Report(EntityAddress? source, bool waitingForLocks = false, DeliveryIdentity? justDeleted = null) =>
            progress?.Report(new(Outcomes.Values.Count(status => status == DlqDeleteStatus.Confirmed), targets.Count, Round,
                source, waitingForLocks, justDeleted));
    }

    private sealed class RoundResult
    {
        public int Scanned { get; set; }
        public int Settled { get; set; }
        public bool LimitReached { get; set; }
        public bool CleanupIncomplete { get; set; }
        /// <summary>Not settled because the round ran out of time or reads; the next round may reach them.</summary>
        public HashSet<DeliveryIdentity> CutShort { get; } = [];
        /// <summary>Not seen although the whole queue was read; only an expiring lock can explain a later sighting.</summary>
        public HashSet<DeliveryIdentity> NotFound { get; } = [];
    }
}
