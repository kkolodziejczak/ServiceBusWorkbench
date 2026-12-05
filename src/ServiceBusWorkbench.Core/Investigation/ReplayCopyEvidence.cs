using ServiceBusWorkbench.Core.ServiceBus;

namespace ServiceBusWorkbench.Core.Investigation;

/// <summary>The family and attempt number a replay copy's lineage properties carry.</summary>
public sealed record ReplayCopyLineage(Guid FamilyId, long Attempt);

/// <summary>
/// What a status check looks for: messages with this ID in this destination. With a lineage, only a message whose replay
/// lineage names that family and attempt is a copy, so a message that only shares the ID is not.
/// </summary>
public sealed record ReplayStatusTarget(string MessageId, EntityAddress Destination, ReplayCopyLineage? Lineage = null)
{
    public bool IsCopy(MessageDelivery delivery)
    {
        if (!string.Equals(delivery.Message.MessageId, MessageId, StringComparison.Ordinal)) return false;
        try
        {
            return ReplayLineage.Destination(delivery.Identity.Source) == Destination
                && (Lineage is null || ReplayLineage.ReadLineage(delivery.Message.ApplicationProperties) is { } lineage
                    && lineage.FamilyId == Lineage.FamilyId && lineage.LastAttempt == Lineage.Attempt);
        }
        // Invalid lineage, or a source no replay is sent to, is not a copy.
        catch (ArgumentException) { return false; }
    }
}

public enum ReplayCopyState { Present, Gone, MayHaveExpired, Deleted }

/// <summary>
/// One copy of a replay that a check or a delete saw. A copy is its source and sequence number: the same sequence number
/// in either bucket is the same copy, moved to the DLQ.
/// </summary>
/// <param name="ExpiresAtUtc">When an active copy's time to live ends; DLQ and deleted copies have none.</param>
public sealed record ReplayCopy(EntityAddress Source, long SequenceNumber, MessageBucket Bucket, DateTimeOffset? ExpiresAtUtc,
    ReplayCopyState State);

/// <summary>
/// The copies of a topic replay that no check has seen, remembered when a subscription copy was deleted before any
/// complete check: they expire when the deleted copy did (<c>null</c> when unknown).
/// </summary>
/// <param name="MayHaveExpired">The next complete check found no copy after that time, so one may have expired
/// unprocessed; until then the expiry waits for that check.</param>
public sealed record ReplayUnseenCopies(DateTimeOffset? ExpiresAtUtc, bool MayHaveExpired = false);

/// <summary>What checks and deletes proved about where an attempt's copies went (DEC-083).</summary>
public sealed partial record ReplayAttempt
{
    /// <summary>Expiry is broker time and checks use the local clock, so a copy whose time to live ends within this margin
    /// of a check counts as possibly expired.</summary>
    public static readonly TimeSpan ClockMargin = TimeSpan.FromMinutes(5);

    private const string DeletedSinceCheck = "A copy was deleted after this check. Check status again to establish absence.";

    /// <summary>What a status check looks for: this attempt's own copies.</summary>
    public ReplayStatusTarget StatusTarget() => new(Reservation.MessageId, ReplayLineage.Destination(OriginalSource),
        new(Reservation.Family.FamilyId, Reservation.Family.LastAttempt));

    private readonly IReadOnlyList<ReplayCopy> copies = Array.Empty<ReplayCopy>();

    /// <summary>Every copy a check or a delete saw, one per source and sequence number.</summary>
    public IReadOnlyList<ReplayCopy> Copies { get => copies; init => copies = value is { Count: 0 } ? Array.Empty<ReplayCopy>() : value; }

    /// <summary>When copies of a topic replay that no check saw expire, or that one may have expired; see
    /// <see cref="ReplayUnseenCopies"/>.</summary>
    public ReplayUnseenCopies? UnseenCopies { get; init; }

    /// <summary>
    /// The copy was seen once and the latest complete check no longer finds any copy, none of which may have expired, so
    /// they left their destination. A copy never seen may never have arrived, such as a topic replay no subscription took.
    /// A queue replay has one copy, so deleting it proves it gone without a check; a topic replay may have copies in
    /// subscriptions no delete touched.
    /// </summary>
    public bool CopyGone => CopySeen && !CopyMayHaveExpired && (Observation is { IsAbsent: true }
        || (OriginalSource.Kind != EntityKind.Subscription && Copies.Any(copy => copy.State == ReplayCopyState.Deleted)));

    /// <summary>
    /// The latest complete check finds no copy, but one may have expired unprocessed: a copy's time to live had ended by
    /// then, a subscription copy no check saw may have, or the copy was seen before copies were recorded, so its expiry is
    /// unknown.
    /// </summary>
    public bool CopyMayHaveExpired => Observation is { IsAbsent: true }
        && (Copies.Any(copy => copy.State == ReplayCopyState.MayHaveExpired) || UnseenCopies is not null
            || (CopySeen && Copies.Count == 0));

    /// <summary>
    /// This attempt with a new observation. Each listed copy is present, with its bucket and expiry. A check that read
    /// every bucket in one press decides every present copy it no longer lists, and the expiry of unseen copies; gone and
    /// may-have-expired are final. An attempt seen before copies were recorded first takes its saved sightings as copies
    /// of unknown expiry, so a new sighting of one copy cannot erase what is unknown about the others.
    /// </summary>
    public ReplayAttempt Observed(ReplayObservation observation)
    {
        var (known, unseen) = Copies.Count == 0 && CopySeen ? SeenBeforeCopiesWereRecorded() : (Copies.ToDictionary(Key), UnseenCopies);
        foreach (var location in observation.Locations)
        {
            if (location.SequenceNumber is not { } sequence) continue;
            if (known.TryGetValue((location.Source, sequence), out var copy) && copy.State != ReplayCopyState.Present) continue;
            known[(location.Source, sequence)] = new(location.Source, sequence, location.Bucket,
                location.Bucket == MessageBucket.DeadLetter ? null : location.ExpiresAtUtc, ReplayCopyState.Present);
        }
        if (observation.IsComplete && observation.ReadInOnePress)
        {
            var listed = observation.Locations.Select(location => (location.Source, location.SequenceNumber)).ToHashSet();
            foreach (var copy in known.Values.Where(copy => copy.State == ReplayCopyState.Present
                         && !listed.Contains((copy.Source, copy.SequenceNumber))).ToArray())
                known[Key(copy)] = copy with
                {
                    State = copy.Bucket == MessageBucket.DeadLetter || !MayHaveExpiredBy(copy.ExpiresAtUtc, observation.CheckedAtUtc)
                        ? ReplayCopyState.Gone : ReplayCopyState.MayHaveExpired
                };
            // A listed copy says nothing about a sibling in another subscription, so only the check time decides.
            if (unseen is { MayHaveExpired: false } pending)
                unseen = MayHaveExpiredBy(pending.ExpiresAtUtc, observation.CheckedAtUtc) ? pending with { MayHaveExpired = true } : null;
        }
        return this with { CopySeen = CopySeen, Observation = observation, Copies = known.Values.ToArray(), UnseenCopies = unseen };
    }

    // Saved sightings with a sequence number become present copies whose expiry is unknown until a check lists them again;
    // a topic replay whose sightings cannot be told apart keeps an unknown expiry for the copies behind them.
    private (Dictionary<(EntityAddress, long), ReplayCopy>, ReplayUnseenCopies?) SeenBeforeCopiesWereRecorded()
    {
        var saved = Observation?.Locations ?? [];
        var known = new Dictionary<(EntityAddress, long), ReplayCopy>();
        foreach (var location in saved)
            if (location.SequenceNumber is { } sequence)
                known[(location.Source, sequence)] = new(location.Source, sequence, location.Bucket,
                    location.Bucket == MessageBucket.DeadLetter ? null : location.ExpiresAtUtc, ReplayCopyState.Present);
        bool untold = known.Count == 0 || saved.Any(location => location.SequenceNumber is null);
        return (known, untold && OriginalSource.Kind == EntityKind.Subscription ? UnseenCopies ?? new(null) : UnseenCopies);
    }

    // An unknown expiry may have passed.
    private static bool MayHaveExpiredBy(DateTimeOffset? expiresAtUtc, DateTimeOffset checkedAtUtc) =>
        expiresAtUtc is not { } expires || expires <= checkedAtUtc + ClockMargin;

    /// <summary>
    /// This attempt after these confirmed DLQ deletes: each of its own copies among them is deleted and stops being listed.
    /// A topic replay deleted before any complete check remembers when its unseen copies expire. Only a check establishes
    /// absence, so an observation left without locations no longer counts as complete; the row is hidden when the delete
    /// removed what the last complete check listed (DEC-070).
    /// </summary>
    public ReplayAttempt CopiesDeleted(IEnumerable<MessageDelivery> deleted)
    {
        var target = StatusTarget();
        var gone = deleted.Where(target.IsCopy).ToArray();
        if (gone.Length == 0) return this;
        // Saved sightings of an attempt seen before copies were recorded are kept, as a check would keep them.
        var (known, unseen) = Copies.Count == 0 && CopySeen ? SeenBeforeCopiesWereRecorded() : (Copies.ToDictionary(Key), UnseenCopies);
        foreach (var copy in gone)
            known[(copy.Identity.Source, copy.Identity.SequenceNumber)] = new(copy.Identity.Source, copy.Identity.SequenceNumber,
                copy.Identity.Bucket, null, ReplayCopyState.Deleted);
        var updated = this with { CopySeen = true, Copies = known.Values.ToArray(), UnseenCopies = UnseenAfterDelete(gone, unseen) };
        if (Observation is not { } observation) return updated;
        var remaining = observation.Locations.Where(location => !gone.Any(copy => IsDeletedCopy(location, copy))).ToArray();
        if (remaining.Length == observation.Locations.Count) return updated;
        return updated with
        {
            Observation = remaining.Length > 0 ? observation with { Locations = remaining }
                : observation with { Locations = remaining, IsComplete = false, Limitation = observation.Limitation ?? DeletedSinceCheck },
            HiddenFromHistory = HiddenFromHistory || (observation.IsComplete && remaining.Length == 0)
        };
    }

    // A subscription copy deleted before any complete check may have siblings in subscriptions no check read; they
    // expire with it, so the earliest such expiry is kept until a complete check resolves it.
    private ReplayUnseenCopies? UnseenAfterDelete(IReadOnlyList<MessageDelivery> gone, ReplayUnseenCopies? unseen)
    {
        if (OriginalSource.Kind != EntityKind.Subscription || Observation is { IsComplete: true } || unseen is { MayHaveExpired: true })
            return unseen;
        var expiries = gone.Select(copy => copy.Message.ExpiresAt?.ToUniversalTime()).ToList();
        if (unseen is { } pending) expiries.Add(pending.ExpiresAtUtc);
        return new(expiries.Contains(null) ? null : expiries.Min());
    }

    // A location is the deleted copy when it has its sequence number in its source, in either bucket: a copy seen active
    // may have been dead-lettered since. A location saved without a sequence number is matched by its DLQ source.
    private static bool IsDeletedCopy(ReplayLocation location, MessageDelivery copy) => location.Source == copy.Identity.Source
        && (location.SequenceNumber is { } sequence ? sequence == copy.Identity.SequenceNumber : location.Bucket == MessageBucket.DeadLetter);

    private static (EntityAddress Source, long SequenceNumber) Key(ReplayCopy copy) => (copy.Source, copy.SequenceNumber);

    private void ValidateCopies()
    {
        if (Copies is null || Copies.Any(copy => copy is null || copy.Source is null || copy.SequenceNumber < 0
                || !Enum.IsDefined(copy.Bucket) || !Enum.IsDefined(copy.State)
                || (copy.Bucket == MessageBucket.DeadLetter && copy.ExpiresAtUtc is not null))
            || Copies.Select(Key).Distinct().Count() != Copies.Count
            || Copies.Any(copy => ReplayLineage.Destination(copy.Source) != ReplayLineage.Destination(OriginalSource))
            || (UnseenCopies is not null && OriginalSource.Kind != EntityKind.Subscription))
            throw new ArgumentException("Invalid saved replay copies.");
    }
}
