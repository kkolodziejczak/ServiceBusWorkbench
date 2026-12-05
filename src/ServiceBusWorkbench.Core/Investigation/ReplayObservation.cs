using ServiceBusWorkbench.Core.ServiceBus;

namespace ServiceBusWorkbench.Core.Investigation;

/// <param name="SequenceNumber">The copy's sequence number; <c>null</c> in histories saved before it was recorded.</param>
/// <param name="ExpiresAtUtc">When an active copy's time to live ends; <c>null</c> for a DLQ copy, which does not expire,
/// and in histories saved before it was recorded.</param>
public sealed record ReplayLocation(EntityAddress Source, MessageBucket Bucket, string State, long? SequenceNumber = null,
    DateTimeOffset? ExpiresAtUtc = null);
/// <param name="ReadInOnePress">Every bucket was read in one press, so a copy it does not list was not there. A check
/// finished over several presses is complete about what it found, but may have missed a copy that moved meanwhile.</param>
public sealed record ReplayObservation(DateTimeOffset CheckedAtUtc, bool IsComplete, int SourceCount,
    int ScannedDeliveries, IReadOnlyList<ReplayLocation> Locations, string? Limitation = null, bool ReadInOnePress = true)
{
    public bool IsAbsent => IsComplete && Locations.Count == 0;

    public void Validate()
    {
        if (CheckedAtUtc == default || SourceCount < 0 || ScannedDeliveries < 0 || Locations is null
            || (IsComplete && Limitation is not null))
            throw new ArgumentException("Invalid saved replay observation.");
        foreach (var location in Locations)
        {
            if (location is null || !Enum.IsDefined(location.Bucket) || string.IsNullOrWhiteSpace(location.State) || location.SequenceNumber < 0)
                throw new ArgumentException("Invalid saved replay location.");
            _ = ReplayLineage.Destination(location.Source);
        }
    }
}
public sealed record ReplayObservationBatch(IReadOnlyDictionary<ReplayStatusTarget, ReplayObservation> Observations);
public enum ReplayOriginalStatus { Retained, Deleted, Unavailable, Uncertain }
