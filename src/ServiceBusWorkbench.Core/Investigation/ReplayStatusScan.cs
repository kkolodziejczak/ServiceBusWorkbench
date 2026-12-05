using System.Globalization;
using ServiceBusWorkbench.Core.ServiceBus;

namespace ServiceBusWorkbench.Core.Investigation;

/// <summary>
/// A non-consuming check of where replay copies are, read in presses: each press reads up to its limits and the next one
/// continues where it stopped, keeping every copy found so far. It reads only the replay destinations (a queue, or every
/// subscription of a topic), the Active messages of all of them before any DLQ, so a copy moved to a DLQ is still found.
/// Absence is reported only when one press read every bucket: reads from different presses can miss a copy that moved
/// back into a bucket already read.
/// </summary>
public sealed class ReplayStatusScan
{
    private static readonly MessageBucket[] Buckets = [MessageBucket.Active, MessageBucket.DeadLetter];

    private readonly IInvestigationEntityBrowser browser;
    private readonly HashSet<(string MessageId, EntityAddress Destination)> replays;
    private readonly HashSet<string> ids;
    private readonly long generation;
    private readonly TimeProvider clock;
    private readonly DeliverySearch search;
    private readonly List<MessageDelivery> matches = [];
    private EntityAddress[]? sources;
    private HashSet<EntityAddress> missingDestinations = [];
    private bool discoveryIncomplete;
    private bool sourceFailed;
    private int bucket;
    private int readingPresses;

    /// <param name="replays">Each replay's message ID and where it was sent.</param>
    public ReplayStatusScan(IInvestigationEntityBrowser browser, IServiceBusMessageService messages,
        IEnumerable<(string MessageId, EntityAddress Destination)> replays, long generation, TimeProvider? clock = null)
    {
        this.browser = browser ?? throw new ArgumentNullException(nameof(browser));
        ArgumentNullException.ThrowIfNull(replays);
        this.replays = replays.ToHashSet();
        if (this.replays.Any(replay => replay.MessageId is null || replay.Destination is null))
            throw new ArgumentNullException(nameof(replays), "Replay IDs and destinations cannot be null.");
        ids = this.replays.Select(replay => replay.MessageId).ToHashSet(StringComparer.Ordinal);
        this.generation = generation;
        this.clock = clock ?? TimeProvider.System;
        search = new DeliverySearch(messages, this.clock);
    }

    public int ScannedDeliveries { get; private set; }

    public int SourceCount => sources?.Length ?? 0;

    /// <summary>Every destination was read to its end; the next check starts again.</summary>
    public bool IsFinished => bucket == Buckets.Length;

    /// <summary>Whether a check of <paramref name="checkedReplays"/> on this connection can continue this scan: every one of
    /// them is a replay this scan reads, in the same destination.</summary>
    public bool CanContinue(IEnumerable<(string MessageId, EntityAddress Destination)> checkedReplays, long connectionGeneration) =>
        !IsFinished && connectionGeneration == generation && checkedReplays.All(replays.Contains);

    /// <summary>Drops the copies found so far that were deleted since, so a continued press does not report them again.</summary>
    public void ForgetDeleted(IEnumerable<MessageDelivery> deleted)
    {
        var gone = deleted.Select(delivery => (delivery.Identity.Source, delivery.Identity.SequenceNumber)).ToHashSet();
        matches.RemoveAll(match => gone.Contains((match.Identity.Source, match.Identity.SequenceNumber)));
    }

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
        var destinations = replays.Select(replay => replay.Destination).ToHashSet();
        var discovered = snapshot.Entities.Select(entity => new EntityAddress(entity.Entity.Kind, entity.Entity.Name, entity.Entity.TopicName)).ToArray();
        // A destination missing from a complete discovery was deleted, or discovery read another namespace.
        missingDestinations = destinations.Except(discovered).ToHashSet();
        sources = discovered.Where(source => source.Kind != EntityKind.Topic && destinations.Contains(ReplayLineage.Destination(source)))
            .Distinct().ToArray();
        StartBucket();
    }

    private void StartBucket() => search.ResetBucket(generation, sources!, Buckets[bucket], delivery => ids.Contains(delivery.Message.MessageId));

    // Reads each bucket in one call, as a search does, so an unavailable source is tried once per press; returns why the
    // press stopped early, or null when every bucket was read.
    private async Task<string?> ReadAsync(int maxDeliveries, long startedAt, TimeSpan timeBudget, IProgress<int>? progress,
        CancellationToken cancellationToken)
    {
        readingPresses++;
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
        $"Checked {ScannedDeliveries.ToString("N0", CultureInfo.InvariantCulture)} messages so far; the check stopped at its search budgets.";

    private const string ReadInSeveralPresses = "Not found, but Active messages and the DLQ were read in different presses, "
        + "so a copy that moved between them could be missed. Check status again; absence needs one press to read both "
        + "(raise the Search budgets in Settings if it never fits).";

    private ReplayObservationBatch Observations(string? limitation)
    {
        var checkedAt = clock.GetUtcNow();
        var locations = LatestLocations(matches).ToLookup(delivery => delivery.Message.MessageId, ToReplayLocation, StringComparer.Ordinal);
        var unavailable = replays.Where(replay => missingDestinations.Contains(replay.Destination))
            .ToLookup(replay => replay.MessageId, replay => replay.Destination, StringComparer.Ordinal);
        return new(ids.ToDictionary(id => id, id => Observation(locations[id].ToArray(), Limitation(id)), StringComparer.Ordinal));

        string? Limitation(string id) =>
            limitation ?? (unavailable[id].FirstOrDefault() is { } missing ? $"The replay destination {missing.Name} was not found in the namespace."
                : locations[id].Any() || readingPresses == 1 ? null : ReadInSeveralPresses);

        ReplayObservation Observation(ReplayLocation[] found, string? reason) =>
            new(checkedAt, reason is null, SourceCount, ScannedDeliveries, found, reason);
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
            delivery.Identity.Bucket == MessageBucket.DeadLetter ? "Dead letter" : delivery.Message.BrokerState?.ToString() ?? "Main queue",
            delivery.Identity.SequenceNumber,
            delivery.Identity.Bucket == MessageBucket.DeadLetter ? null : delivery.Message.ExpiresAt?.ToUniversalTime());
}
