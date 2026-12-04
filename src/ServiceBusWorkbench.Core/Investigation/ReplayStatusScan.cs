using System.Globalization;
using ServiceBusWorkbench.Core.ServiceBus;

namespace ServiceBusWorkbench.Core.Investigation;

/// <summary>
/// A non-consuming check of where replay copies are, read in presses: each press reads up to its limits and the next one
/// continues where it stopped, keeping every copy found so far. It reads only the replay destinations (a queue, or every
/// subscription of a topic), the Active messages of all of them before any DLQ, so a copy moved to a DLQ is still found.
/// </summary>
public sealed class ReplayStatusScan
{
    private static readonly MessageBucket[] Buckets = [MessageBucket.Active, MessageBucket.DeadLetter];

    private readonly IInvestigationEntityBrowser browser;
    private readonly HashSet<string> ids;
    private readonly HashSet<EntityAddress>? destinations;
    private readonly long generation;
    private readonly TimeProvider clock;
    private readonly DeliverySearch search;
    private readonly List<MessageDelivery> matches = [];
    private EntityAddress[]? sources;
    private bool discoveryIncomplete;
    private bool sourceFailed;
    private int bucket;

    /// <param name="destinations">Where the replays were sent; <c>null</c> reads every receiving source.</param>
    public ReplayStatusScan(IInvestigationEntityBrowser browser, IServiceBusMessageService messages, IEnumerable<string> ids,
        IEnumerable<EntityAddress>? destinations, long generation, TimeProvider? clock = null)
    {
        this.browser = browser ?? throw new ArgumentNullException(nameof(browser));
        ArgumentNullException.ThrowIfNull(ids);
        this.ids = ids.ToHashSet(StringComparer.Ordinal);
        if (this.ids.Contains(null!)) throw new ArgumentNullException(nameof(ids), "Replay IDs cannot be null.");
        this.destinations = destinations?.ToHashSet();
        this.generation = generation;
        this.clock = clock ?? TimeProvider.System;
        search = new DeliverySearch(messages, this.clock);
    }

    public int ScannedDeliveries { get; private set; }

    public int SourceCount => sources?.Length ?? 0;

    /// <summary>Every destination was read to its end; the next check starts again.</summary>
    public bool IsFinished => bucket == Buckets.Length;

    /// <summary>Whether a check of <paramref name="replayIds"/> on this connection can continue this scan.</summary>
    public bool CanContinue(IEnumerable<string> replayIds, long connectionGeneration) =>
        !IsFinished && connectionGeneration == generation && replayIds.All(ids.Contains);

    /// <summary>Reads up to <paramref name="maxDeliveries"/> messages within <paramref name="timeBudget"/>, reporting the
    /// total read so far, and returns what is known about every replay ID.</summary>
    public async Task<ReplayObservationBatch> ContinueAsync(int maxDeliveries, TimeSpan timeBudget, IProgress<int>? progress,
        CancellationToken cancellationToken)
    {
        if (maxDeliveries < 1 || timeBudget <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(maxDeliveries));
        if (ids.Count == 0) return new(new Dictionary<string, ReplayObservation>());
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(timeBudget);
        long startedAt = clock.GetTimestamp();
        string? stopped;
        try
        {
            if (sources is null) await DiscoverAsync(deadline.Token);
            stopped = await ReadAsync(maxDeliveries, startedAt, timeBudget, progress, deadline.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { stopped = Paused(); }
        catch (OperationCanceledException) { stopped = "The check was stopped."; }
        catch (Exception) { stopped = "The namespace or a receiving source was unavailable."; }
        if (stopped is null && discoveryIncomplete) stopped = "Namespace discovery was incomplete.";
        return Observations(stopped);
    }

    private async Task DiscoverAsync(CancellationToken cancellationToken)
    {
        var snapshot = await browser.DiscoverAsync(cancellationToken);
        discoveryIncomplete = !snapshot.IsComplete || snapshot.Issues.Count > 0;
        sources = snapshot.Entities.Where(entity => entity.Entity.Kind != EntityKind.Topic)
            .Select(entity => new EntityAddress(entity.Entity.Kind, entity.Entity.Name, entity.Entity.TopicName))
            .Where(source => destinations is null || destinations.Contains(ReplayLineage.Destination(source)))
            .Distinct().ToArray();
        StartBucket();
    }

    private void StartBucket() => search.ResetBucket(generation, sources!, Buckets[bucket], delivery => ids.Contains(delivery.Message.MessageId));

    // Reads each bucket in one call, as a search does, so an unavailable source is tried once per press; returns why the
    // press stopped early, or null when every bucket was read.
    private async Task<string?> ReadAsync(int maxDeliveries, long startedAt, TimeSpan timeBudget, IProgress<int>? progress,
        CancellationToken cancellationToken)
    {
        int read = 0;
        while (!IsFinished)
        {
            TimeSpan left = timeBudget - clock.GetElapsedTime(startedAt);
            if (read == maxDeliveries || left <= TimeSpan.Zero) return Paused();
            int before = ScannedDeliveries;
            var result = await search.ScanNextAsync(maxDeliveries - read, left, cancellationToken,
                progress is null ? null : new ReportNow(scanned => progress.Report(before + scanned)));
            read += result.ScannedDeliveries;
            ScannedDeliveries += result.ScannedDeliveries;
            matches.AddRange(result.Matches);
            progress?.Report(ScannedDeliveries);
            cancellationToken.ThrowIfCancellationRequested();
            // A source failure ends a bucket only after every other source of it was read.
            if (!result.IsComplete && result.StopReason != DeliverySearchStopReason.SourceFailure) return Paused();
            if (!result.IsComplete) sourceFailed = true;
            if (++bucket < Buckets.Length) StartBucket();
        }
        return sourceFailed ? $"Scan incomplete: {DeliverySearchStopReason.SourceFailure}." : null;
    }

    private sealed class ReportNow(Action<int> report) : IProgress<int>
    {
        public void Report(int value) => report(value);
    }

    private string Paused() =>
        $"Checked {ScannedDeliveries.ToString("N0", CultureInfo.InvariantCulture)} messages so far; Check status continues from here.";

    private ReplayObservationBatch Observations(string? limitation)
    {
        var checkedAt = clock.GetUtcNow();
        var locations = LatestLocations(matches).ToLookup(delivery => delivery.Message.MessageId, ToReplayLocation, StringComparer.Ordinal);
        return new(ids.ToDictionary(id => id, id => new ReplayObservation(checkedAt, limitation is null, SourceCount,
            ScannedDeliveries, locations[id].Distinct().ToArray(), limitation), StringComparer.Ordinal));
    }

    // A delivery seen in Active and then in the DLQ is listed once, where it was seen last.
    private static IEnumerable<MessageDelivery> LatestLocations(IReadOnlyList<MessageDelivery> deliveries)
    {
        var deadLetters = deliveries.Where(delivery => delivery.Identity.Bucket == MessageBucket.DeadLetter)
            .Select(ObservedDeliveryKey).ToHashSet();
        return deliveries.Where(delivery =>
            delivery.Identity.Bucket == MessageBucket.DeadLetter || !deadLetters.Contains(ObservedDeliveryKey(delivery)));
    }

    private static (string Id, EntityAddress Source, long SequenceNumber) ObservedDeliveryKey(MessageDelivery delivery) =>
        (delivery.Message.MessageId, delivery.Identity.Source, delivery.Identity.SequenceNumber);

    private static ReplayLocation ToReplayLocation(MessageDelivery delivery) =>
        new(delivery.Identity.Source, delivery.Identity.Bucket,
            delivery.Identity.Bucket == MessageBucket.DeadLetter ? "Dead letter" : delivery.Message.BrokerState?.ToString() ?? "Main queue");
}
