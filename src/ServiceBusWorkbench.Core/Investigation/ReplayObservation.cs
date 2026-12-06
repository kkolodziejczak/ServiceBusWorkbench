using ServiceBusWorkbench.Core.ServiceBus;

namespace ServiceBusWorkbench.Core.Investigation;

/// <param name="SequenceNumber">The copy's sequence number; <c>null</c> in histories saved before it was recorded.</param>
/// <param name="ExpiresAtUtc">When the copy's message time to live ends. A dead-lettered copy keeps its message's expiry
/// though it no longer expires in the DLQ. <c>null</c> in histories saved before it was recorded, and for DLQ copies in
/// histories saved before replay evidence (DEC-083).</param>
public sealed record ReplayLocation(EntityAddress Source, MessageBucket Bucket, string State, long? SequenceNumber = null,
    DateTimeOffset? ExpiresAtUtc = null);
/// <param name="ReadInOnePress">Every bucket was read in one press, so a copy it does not list was not there. A check
/// finished over several presses is complete about what it found, but may have missed a copy that moved meanwhile.</param>
/// <param name="ReadSources">The destination's queue or subscriptions the check read; <c>null</c> when not recorded, which
/// proves no source was read.</param>
/// <param name="SourceTimeToLive">The shortest default message time to live of the sources the check read: a copy expires
/// in its source by then even when its message lives longer (limit L1 before #69). <see cref="TimeSpan.MaxValue"/> when
/// none expires; <c>null</c> when discovery did not give every source's, or in histories saved before it was recorded.</param>
public sealed record ReplayObservation(DateTimeOffset CheckedAtUtc, bool IsComplete, int SourceCount,
    int ScannedDeliveries, IReadOnlyList<ReplayLocation> Locations, string? Limitation = null, bool ReadInOnePress = true,
    IReadOnlyList<EntityAddress>? ReadSources = null, TimeSpan? SourceTimeToLive = null)
{
    /// <summary>One press read every bucket of the destination to its end and found no copy.</summary>
    public bool IsAbsent => IsComplete && ReadInOnePress && Locations.Count == 0;

    public void Validate()
    {
        if (CheckedAtUtc == default || SourceCount < 0 || ScannedDeliveries < 0 || Locations is null
            || (IsComplete && Limitation is not null) || SourceTimeToLive <= TimeSpan.Zero)
            throw new ArgumentException("Invalid saved replay observation.");
        foreach (var location in Locations)
        {
            if (location is null || !Enum.IsDefined(location.Bucket) || string.IsNullOrWhiteSpace(location.State) || location.SequenceNumber < 0)
                throw new ArgumentException("Invalid saved replay location.");
            _ = ReplayLineage.Destination(location.Source);
        }
        foreach (var source in ReadSources ?? []) _ = ReplayLineage.Destination(source);
    }
}
public sealed record ReplayObservationBatch(IReadOnlyDictionary<ReplayStatusTarget, ReplayObservation> Observations);
public enum ReplayOriginalStatus { Retained, Deleted, Unavailable, Uncertain }
