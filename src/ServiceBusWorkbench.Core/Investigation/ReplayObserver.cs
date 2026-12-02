using ServiceBusWorkbench.Core.ServiceBus;

namespace ServiceBusWorkbench.Core.Investigation;

/// <summary>Fresh, bounded, non-consuming namespace observations for exact replay IDs.</summary>
public sealed class ReplayObserver(IInvestigationEntityBrowser browser, IServiceBusMessageService messages,
    TimeProvider? timeProvider = null)
{
    public async Task<ReplayObservationBatch> ObserveAsync(IReadOnlyList<string> ids, long generation,
        int maxDeliveries, TimeSpan timeBudget, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(ids);
        if (maxDeliveries < 1 || timeBudget <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(maxDeliveries));
        var exactIds = ids.ToHashSet(StringComparer.Ordinal);
        if (exactIds.Count == 0) return new(new Dictionary<string, ReplayObservation>());
        if (exactIds.Contains(null!)) throw new ArgumentNullException(nameof(ids), "Replay IDs cannot be null.");

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(timeBudget);
        int sourceCount = 0;
        var scan = new ObservationScan();
        string? limitation;
        try
        {
            var snapshot = await browser.DiscoverAsync(deadline.Token);
            var sources = snapshot.Entities.Where(entity => entity.Entity.Kind != EntityKind.Topic)
                .Select(entity => new EntityAddress(entity.Entity.Kind, entity.Entity.Name, entity.Entity.TopicName)).Distinct().ToArray();
            sourceCount = sources.Length;
            await ScanBucketsAsync(scan, exactIds, sources, generation, maxDeliveries, timeBudget, deadline.Token);
            limitation = GetLimitation(snapshot, scan, deadline.Token);
        }
        catch (OperationCanceledException) { limitation = "The scan was canceled or reached its time limit."; }
        catch (Exception) { limitation = "The namespace or a receiving source was unavailable."; }

        var checkedAt = (timeProvider ?? TimeProvider.System).GetUtcNow();
        var locations = LatestLocations(scan.Matches).ToLookup(
            delivery => delivery.Message.MessageId, ToReplayLocation, StringComparer.Ordinal);
        return new(exactIds.ToDictionary(id => id, id => new ReplayObservation(checkedAt, limitation is null,
            sourceCount, scan.ScannedDeliveries, locations[id].Distinct().ToArray(), limitation), StringComparer.Ordinal));
    }

    private async Task ScanBucketsAsync(ObservationScan scan, HashSet<string> ids, EntityAddress[] sources,
        long generation, int maxDeliveries, TimeSpan timeBudget, CancellationToken cancellationToken)
    {
        var search = new DeliverySearch(messages);
        // Finish Active before starting any DLQ peek, so a copy moved before its Active page can still be found.
        foreach (MessageBucket bucket in new[] { MessageBucket.Active, MessageBucket.DeadLetter })
        {
            cancellationToken.ThrowIfCancellationRequested();
            int remaining = maxDeliveries - scan.ScannedDeliveries;
            if (remaining == 0)
            {
                scan.IncompleteReason ??= DeliverySearchStopReason.MaxDeliveries;
                return;
            }

            search.ResetBucket(generation, sources, bucket, delivery => ids.Contains(delivery.Message.MessageId));
            var result = await search.ScanNextAsync(remaining, timeBudget, cancellationToken);
            scan.ScannedDeliveries += result.ScannedDeliveries;
            scan.Matches.AddRange(result.Matches);
            if (!result.IsComplete) scan.IncompleteReason ??= result.StopReason;
        }
    }

    private static string? GetLimitation(EntityDiscoverySnapshot snapshot, ObservationScan scan, CancellationToken token)
    {
        if (!snapshot.IsComplete || snapshot.Issues.Count > 0) return "Namespace discovery was incomplete.";
        if (token.IsCancellationRequested) return "The scan was canceled or reached its time limit.";
        return scan.IncompleteReason is { } reason ? $"Scan incomplete: {reason}." : null;
    }

    private static IEnumerable<MessageDelivery> LatestLocations(IReadOnlyList<MessageDelivery> deliveries)
    {
        var deadLetters = deliveries
            .Where(delivery => delivery.Identity.Bucket == MessageBucket.DeadLetter)
            .Select(ObservedDeliveryKey).ToHashSet();
        return deliveries.Where(delivery =>
            delivery.Identity.Bucket == MessageBucket.DeadLetter || !deadLetters.Contains(ObservedDeliveryKey(delivery)));
    }

    private static (string Id, EntityAddress Source, long SequenceNumber) ObservedDeliveryKey(MessageDelivery delivery) =>
        (delivery.Message.MessageId, delivery.Identity.Source, delivery.Identity.SequenceNumber);

    private static ReplayLocation ToReplayLocation(MessageDelivery delivery) =>
        new(delivery.Identity.Source, delivery.Identity.Bucket,
            delivery.Identity.Bucket == MessageBucket.DeadLetter ? "Dead letter" : delivery.Message.BrokerState?.ToString() ?? "Main queue");

    private sealed class ObservationScan
    {
        public List<MessageDelivery> Matches { get; } = [];
        public int ScannedDeliveries { get; set; }
        public DeliverySearchStopReason? IncompleteReason { get; set; }
    }
}
