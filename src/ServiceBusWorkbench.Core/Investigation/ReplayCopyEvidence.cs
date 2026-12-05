using System.Text.Json;
using System.Text.Json.Serialization;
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

/// <summary>
/// What checks and deletes proved about where an attempt's copies went (DEC-083). Each fact moves in one direction only,
/// and only a check that finds no copy moves Delete original toward allowed.
/// </summary>
/// <param name="Covered">A complete check read in one press listed a copy while every copy it listed, and every source it
/// read by its own time to live, had more than <see cref="ReplayAttempt.ClockMargin"/> to live. A copy it did not list
/// carries the same message time to live, so it had not expired either: it had already left. Never undone.</param>
/// <param name="EarliestExpiryUtc">The earliest time to live end of any Active copy a check listed, by its message or its
/// sources' shortest time to live: <c>null</c> while none was listed, <see cref="UnknownExpiry"/> when one had no recorded
/// expiry. Only ever moves earlier.</param>
/// <param name="SeenSources">Every queue or subscription a check listed a copy in or the app deleted one from. Only grows.</param>
/// <param name="AbsentSinceUtc">When a complete one-press check that read every seen source first found no copy since the
/// last sighting; any sighting clears it.</param>
public sealed record ReplayCopyEvidence(bool Covered, DateTimeOffset? EarliestExpiryUtc, IReadOnlyList<EntityAddress> SeenSources,
    DateTimeOffset? AbsentSinceUtc)
{
    /// <summary>An expiry that may already have passed at any time.</summary>
    public static readonly DateTimeOffset UnknownExpiry = DateTimeOffset.MinValue;

    public static readonly ReplayCopyEvidence None = new(false, null, [], null);

    /// <summary>Written by builds whose covering check counts each source's own time to live (#69). A file without it
    /// was covered by a check that could not, so on load the copies count as covered again only after a new check.</summary>
    public bool CoverCountsSourceTimeToLive { get; init; }

    public bool Equals(ReplayCopyEvidence? other) => other is not null && Covered == other.Covered
        && EarliestExpiryUtc == other.EarliestExpiryUtc && AbsentSinceUtc == other.AbsentSinceUtc
        && SeenSources.SequenceEqual(other.SeenSources);

    public override int GetHashCode() => HashCode.Combine(Covered, EarliestExpiryUtc, AbsentSinceUtc, SeenSources.Count);
}

public sealed partial record ReplayAttempt : IJsonOnDeserialized
{
    /// <summary>Expiry is broker time and checks use the local clock, so a copy whose time to live ends within this margin
    /// of a check counts as possibly expired.</summary>
    public static readonly TimeSpan ClockMargin = TimeSpan.FromMinutes(5);

    private const string DeletedSinceCheck = "A copy was deleted after this check. Check status again to establish absence.";

    /// <summary>What a status check looks for: this attempt's own copies.</summary>
    public ReplayStatusTarget StatusTarget() => new(Reservation.MessageId, ReplayLineage.Destination(OriginalSource),
        new(Reservation.Family.FamilyId, Reservation.Family.LastAttempt));

    private ReplayCopyEvidence evidence = ReplayCopyEvidence.None;

    /// <summary>What checks and deletes proved about this attempt's copies; only <see cref="Observed"/> and
    /// <see cref="CopiesDeleted"/> change it.</summary>
    [JsonInclude]
    public ReplayCopyEvidence Evidence { get => evidence; private init => evidence = value; }

    /// <summary>A check listed a copy or the app deleted one. Display only: it says nothing about where the copies went.</summary>
    [JsonIgnore]
    public bool CopySeen => Evidence.SeenSources.Count > 0;

    /// <summary>
    /// Every copy left its destination without expiring (DEC-083): a covering check saw the copies while they could not
    /// have expired, and since then every check found none, the latest one included, from a time when no Active copy a
    /// check ever listed could have expired yet. A copy never seen may never have arrived, such as a topic replay no
    /// subscription took.
    /// </summary>
    public bool CopyGone => Evidence is { Covered: true, AbsentSinceUtc: { } absent } && Observation is { IsAbsent: true }
        && (Evidence.EarliestExpiryUtc is not { } expires || absent + ClockMargin < expires);

    /// <summary>The latest check finds no copy, but one may have expired unprocessed before the copies were first found
    /// missing: an Active copy's time to live had ended by then, or is unknown.</summary>
    public bool CopyMayHaveExpired => Observation is { IsAbsent: true }
        && Evidence is { AbsentSinceUtc: { } absent, EarliestExpiryUtc: { } expires } && absent + ClockMargin >= expires;

    /// <summary>This attempt with a new observation. A check that lists a copy is a sighting; a complete one-press check
    /// that lists none and read every source a copy was seen in marks the copies absent; any other check proves nothing.</summary>
    public ReplayAttempt Observed(ReplayObservation observation)
    {
        var facts = Evidence;
        if (observation.Locations.Count > 0) facts = Sighted(facts, observation);
        else if (observation.IsAbsent && facts.SeenSources.All((observation.ReadSources ?? []).Contains))
            facts = facts with { AbsentSinceUtc = facts.AbsentSinceUtc ?? observation.CheckedAtUtc };
        return this with { Observation = observation, Evidence = facts };
    }

    // A sighting covers only when the check proves the whole copy set was visible while still alive: a sibling carries the
    // same message time to live as the copies listed, so it had not expired either, and no source's own time to live had
    // ended. A dead-lettered copy keeps its message's expiry, so it counts too. Only a listed Active copy can expire later,
    // by its message's expiry or its source's time to live, whichever comes first.
    private ReplayCopyEvidence Sighted(ReplayCopyEvidence facts, ReplayObservation observation)
    {
        DateTimeOffset? sourceExpiry = SourceExpiry(observation);
        bool covers = sourceExpiry is { } cap && observation.CheckedAtUtc + ClockMargin < cap
            && observation.IsComplete && observation.ReadInOnePress && observation.Locations.All(location =>
                location.ExpiresAtUtc is { } expires && observation.CheckedAtUtc + ClockMargin < expires);
        var earliest = observation.Locations.Where(location => location.Bucket == MessageBucket.Active)
            .Aggregate(facts.EarliestExpiryUtc, (earliest, location) => Earlier(earliest,
                Earlier(sourceExpiry ?? DateTimeOffset.MaxValue, location.ExpiresAtUtc ?? ReplayCopyEvidence.UnknownExpiry)));
        return new(facts.Covered || covers, earliest, SeenAlso(facts, observation.Locations.Select(location => location.Source)), null)
        {
            CoverCountsSourceTimeToLive = true
        };
    }

    // When every copy has expired in its source at the latest: the shortest source time to live from the request, which
    // is before the broker enqueued any copy. MaxValue when no source expires; null when not known.
    private DateTimeOffset? SourceExpiry(ReplayObservation observation) => observation.SourceTimeToLive switch
    {
        null => null,
        { } ttl when ttl >= DateTimeOffset.MaxValue - RequestedAtUtc => DateTimeOffset.MaxValue,
        { } ttl => RequestedAtUtc + ttl
    };

    private static DateTimeOffset Earlier(DateTimeOffset? earliest, DateTimeOffset expires) =>
        earliest is { } known && known < expires ? known : expires;

    private static IReadOnlyList<EntityAddress> SeenAlso(ReplayCopyEvidence facts, IEnumerable<EntityAddress> sources) =>
        facts.SeenSources.Union(sources).ToArray();

    /// <summary>
    /// This attempt after these confirmed DLQ deletes. Deleting one of its own copies is a sighting of that copy, never a
    /// check: it proves nothing about copies elsewhere, so Delete original waits for a later check that finds none. The
    /// row is hidden when the delete removed what the last complete check listed (DEC-070).
    /// </summary>
    public ReplayAttempt CopiesDeleted(IEnumerable<MessageDelivery> deleted)
    {
        var target = StatusTarget();
        var gone = deleted.Where(target.IsCopy).ToArray();
        if (gone.Length == 0) return this;
        var updated = this with
        {
            Evidence = Evidence with { SeenSources = SeenAlso(Evidence, gone.Select(copy => copy.Identity.Source)), AbsentSinceUtc = null }
        };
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

    // A location is the deleted copy when it has its sequence number in its source, in either bucket: a copy seen active
    // may have been dead-lettered since. A location saved without a sequence number is matched by its DLQ source.
    private static bool IsDeletedCopy(ReplayLocation location, MessageDelivery copy) => location.Source == copy.Identity.Source
        && (location.SequenceNumber is { } sequence ? sequence == copy.Identity.SequenceNumber : location.Bucket == MessageBucket.DeadLetter);

    private void ValidateEvidence()
    {
        var destination = ReplayLineage.Destination(OriginalSource);
        if (Evidence.SeenSources is not { } seen || seen.Any(source => source is null || ReplayLineage.Destination(source) != destination)
            || seen.Distinct().Count() != seen.Count)
            throw new ArgumentException("Invalid saved replay evidence.");
    }

    // Histories saved before replay evidence (DEC-083): master's sightings, then this branch's per-copy states. They are
    // read once, where the file enters, and never written again.
    private bool? savedCopySeen;
    private IReadOnlyList<SavedCopy>? savedCopies;
    private JsonElement? savedUnseenCopies;

    [JsonInclude, JsonPropertyName("copySeen"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    private bool? SavedCopySeen { get => savedCopySeen; init => savedCopySeen = value; }

    [JsonInclude, JsonPropertyName("copies"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    private IReadOnlyList<SavedCopy>? SavedCopies { get => savedCopies; init => savedCopies = value; }

    [JsonInclude, JsonPropertyName("unseenCopies"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    private JsonElement? SavedUnseenCopies { get => savedUnseenCopies; init => savedUnseenCopies = value; }

    private sealed record SavedCopy(EntityAddress Source, MessageBucket Bucket, DateTimeOffset? ExpiresAtUtc, SavedCopyState State);

    private enum SavedCopyState { Present, Gone, MayHaveExpired, Deleted }

    // A file written by this version always has evidence other than none: an attempt that listed or deleted a copy saw a
    // source. So an attempt that loads without any is an older file, or one that never saw a copy, which converts to none.
    void IJsonOnDeserialized.OnDeserialized()
    {
        if (evidence == ReplayCopyEvidence.None) evidence = SavedShapeEvidence();
        // A cover saved before #69 did not count the sources' own time to live, so the copies count as covered again only
        // after a new check (limit L1).
        else if (evidence is { Covered: true, CoverCountsSourceTimeToLive: false }) evidence = evidence with { Covered = false };
        savedCopySeen = null;
        savedCopies = null;
        savedUnseenCopies = null;
    }

    // A saved file proves no copy was ever covered. The sources it saw stay seen and its expiries stay known; any saved
    // uncertainty makes the expiry unknown for good, so Delete original stays blocked on that replay (DEC-083 D4).
    private ReplayCopyEvidence SavedShapeEvidence()
    {
        var copies = savedCopies ?? [];
        var locations = Observation?.Locations ?? [];
        var activeExpiries = copies.Where(copy => copy.Bucket == MessageBucket.Active).Select(copy => copy.ExpiresAtUtc)
            .Concat(locations.Where(location => location.Bucket == MessageBucket.Active).Select(location => location.ExpiresAtUtc))
            .ToArray();
        // Older shapes saved no expiry for a DLQ copy; one they did save is known and counts like any other (E5).
        var deadLetterExpiries = copies.Where(copy => copy.Bucket == MessageBucket.DeadLetter).Select(copy => copy.ExpiresAtUtc)
            .Concat(locations.Where(location => location.Bucket == MessageBucket.DeadLetter).Select(location => location.ExpiresAtUtc))
            .OfType<DateTimeOffset>().Cast<DateTimeOffset?>();
        bool unknown = copies.Any(copy => copy.State == SavedCopyState.MayHaveExpired)
            || savedUnseenCopies is { ValueKind: not JsonValueKind.Null }
            || ((savedCopySeen == true || locations.Count > 0) && copies.Count == 0) || activeExpiries.Contains(null);
        return new(false, unknown ? ReplayCopyEvidence.UnknownExpiry : activeExpiries.Concat(deadLetterExpiries).Min(),
            copies.Select(copy => copy.Source).Concat(locations.Select(location => location.Source)).Distinct().ToArray(), null);
    }
}
