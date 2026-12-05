using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using ServiceBusWorkbench.Core.Investigation;
using ServiceBusWorkbench.Core.ServiceBus;

namespace ServiceBusWorkbench.Core.Tests;

/// <summary>The two limits the owner accepted (DEC-083): worlds where they can happen, switched on by name.</summary>
/// <param name="ShorterSubscriptionTtl">L1: a topic subscription whose own time to live is shorter than the message's, so its
/// copy can expire before any check lists a sibling. Closed by #69: checks record the shortest source time to live.</param>
/// <param name="UnlistedCopyLeavesOutsideTheApp">L2: a subscription deleted with a copy no check ever listed, which reads as
/// that copy having left its destination.</param>
public sealed record ReplayEvidenceLimits(bool ShorterSubscriptionTtl, bool UnlistedCopyLeavesOutsideTheApp)
{
    public static readonly ReplayEvidenceLimits Excluded = new(false, false);
    public static readonly ReplayEvidenceLimits Included = new(true, true);
}

/// <summary>What many random worlds did: how often Delete original was allowed, and each unsafe cause with one trace.</summary>
public sealed record ReplayEvidenceRun(int Runs, int Unlocks, IReadOnlyDictionary<string, (int Count, string Example)> Unsafe)
{
    public int UnsafeUnlocks => Unsafe.Values.Sum(failure => failure.Count);

    public static ReplayEvidenceRun Play(int runs, int seed, ReplayEvidenceLimits limits)
    {
        var failures = new Dictionary<string, (int Count, string Example)>();
        int unlocks = 0;
        for (int run = 0; run < runs; run++)
        {
            var world = new ReplayEvidenceWorld(new Random(seed * 1_000_003 + run), limits);
            var outcome = world.Play();
            if (outcome.Unlocked) unlocks++;
            if (outcome.Unsafe is { } why)
                failures[why] = failures.TryGetValue(why, out var known) ? (known.Count + 1, known.Example) : (1, world.Trace);
        }
        return new(runs, unlocks, failures);
    }

    public override string ToString() => $"runs={Runs} unlocks={Unlocks} unsafeUnlocks={UnsafeUnlocks}"
        + string.Concat(Unsafe.OrderByDescending(failure => failure.Value.Count)
            .Select(failure => $"\n--- {failure.Value.Count}x {failure.Key}\n{failure.Value.Example}"));
}

public enum ReplayCopyTruth { Active, DeadLetter, Processed, ExpiredUnprocessed, RemovedFromDlq, AppDeleted, SubscriptionDeleted }

public sealed record ReplayEvidenceOutcome(bool Unlocked, string? Unsafe);

/// <summary>
/// One replay attempt against a simulated broker that keeps the truth (ported from the council's simulator): a queue (10%
/// with a second copy of the same lineage) or a topic with 1-3 subscriptions; times to live from 4 minutes to none, some
/// entities dead-lettering on expiry, lazy purge of expired messages; random processing, dead-lettering, removal from the
/// DLQ outside the app, app deletes, deleted subscriptions and Check status presses (a third pause after Active and finish
/// in the next press); clock skew; a quarter start from a file saved before replay evidence existed. Every step saves and
/// reloads the attempt as the store does. Finally Delete original is prepared: a fresh press, then the real
/// <see cref="ReplayAttempt.CopyGone"/> decides.
/// </summary>
public sealed class ReplayEvidenceWorld
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan[] Steps = [TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(3), TimeSpan.FromMinutes(20), TimeSpan.FromHours(2), TimeSpan.FromHours(30)];
    private static readonly TimeSpan?[] Ttls = [TimeSpan.FromMinutes(4), TimeSpan.FromMinutes(30), TimeSpan.FromHours(3), TimeSpan.FromDays(2), null];
    // As the preferences store writes and reads the history.
    private static readonly JsonSerializerOptions StoreJson = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        PropertyNameCaseInsensitive = true
    };

    private readonly Random rng;
    private readonly ReplayEvidenceLimits limits;
    private readonly HashSet<EntityAddress> deletedSources = [];
    // Each source's own default message time to live, as discovery reports it; null when it has none.
    private readonly Dictionary<EntityAddress, TimeSpan?> sourceTtls = [];
    private readonly bool topic;
    private readonly StringBuilder trace = new();
    private readonly List<BrokerCopy> copies = [];
    private readonly HashSet<BrokerCopy> listed = [];
    private readonly TimeSpan skew;
    private ReplayAttempt attempt;
    private DateTimeOffset now = T0;
    private PausedScan? paused;
    private bool legacy;

    public ReplayEvidenceWorld(Random rng, ReplayEvidenceLimits limits)
    {
        this.rng = rng;
        this.limits = limits;
        skew = TimeSpan.FromSeconds(rng.Next(-240, 241));
        topic = rng.Next(2) == 0;
        var original = topic ? new EntityAddress(EntityKind.Subscription, "s0", "events") : new EntityAddress(EntityKind.Queue, "orders");
        var family = new ReplayFamilyState(Guid.NewGuid(), new string('A', 64), "order-1", original, 1);
        attempt = new(Guid.NewGuid(), "profile", new string('B', 64), new ReplayReservation(family, "order-1-replay-1"), original, 7,
            new string('C', 64), "order-1", T0, ReplaySendStatus.Confirmed, T0);
        var messageTtl = Pick(Ttls);
        long sequence = 100;
        if (topic)
        {
            var topicTtl = Pick(Ttls);
            int subscriptions = rng.Next(1, 4);
            for (int i = 0; i < 3; i++)
            {
                var subscription = new EntityAddress(EntityKind.Subscription, "s" + i, "events");
                sourceTtls[subscription] = limits.ShorterSubscriptionTtl ? Pick(Ttls) : topicTtl;
                if (i < subscriptions && rng.Next(4) != 0) AddCopy(subscription, sequence++, messageTtl, sourceTtls[subscription]);
            }
        }
        else
        {
            // An uncertain send retried, or a resubmit by someone else, can leave two copies with the same lineage.
            int count = rng.Next(10) == 0 ? 2 : 1;
            sourceTtls[original] = Pick(Ttls);
            for (int i = 0; i < count; i++) AddCopy(original, sequence++, messageTtl, sourceTtls[original]);
        }
        trace.AppendLine($"{(topic ? "topic" : "queue")} skew={skew.TotalSeconds}s copies: "
            + string.Join(", ", copies.Select(c => $"{c.Source.Name}#{c.Sequence} exp=+{(c.ExpiresAt - T0).TotalMinutes}m dlqOnExp={c.DeadLetterOnExpiry}")));
        if (copies.Count == 0) trace.AppendLine("(no subscription took a copy)");
    }

    public string Trace => trace.ToString();

    private void AddCopy(EntityAddress source, long sequence, TimeSpan? messageTtl, TimeSpan? entityTtl)
    {
        var ttl = (messageTtl, entityTtl) switch
        {
            ({ } m, { } e) => m < e ? m : e,
            ({ } m, null) => m,
            (null, { } e) => e,
            _ => TimeSpan.FromDays(3650)
        };
        var expires = T0 + ttl;
        copies.Add(new(source, sequence, expires, rng.Next(4) == 0, expires + TimeSpan.FromSeconds(rng.Next(0, 600))));
    }

    private T Pick<T>(T[] values) => values[rng.Next(values.Length)];

    public ReplayEvidenceOutcome Play()
    {
        if (rng.Next(4) == 0) StartFromFileSavedBeforeEvidence();
        int steps = rng.Next(1, 9);
        for (int i = 0; i < steps; i++)
        {
            Advance();
            switch (rng.Next(topic ? 8 : 7))
            {
                case 0: case 1: Process(); break;
                case 2: DeadLetter(); break;
                case 3: RemoveFromDlqOutsideApp(); break;
                case 4: AppDelete(); break;
                case 7: DeleteSubscription(); break;
                default: Check(); break;
            }
            attempt = SavedAndLoaded(attempt);
        }
        Advance();
        return Prepare();
    }

    // A file from before replay evidence was recorded: one check's locations, with or without sequence numbers, no expiry.
    private void StartFromFileSavedBeforeEvidence()
    {
        Advance();
        Expire();
        bool withSequence = rng.Next(2) == 0;
        legacy = true;
        foreach (var c in Visible()) listed.Add(c);
        var locations = Visible().Select(c => new ReplayLocation(c.Source, Bucket(c),
            c.State == ReplayCopyTruth.DeadLetter ? "Dead letter" : "Main queue", withSequence ? c.Sequence : null)).ToArray();
        var saved = JsonSerializer.SerializeToNode(attempt with { Observation = new(Local(), true, 2, 10, locations) }, StoreJson)!.AsObject();
        foreach (var property in saved.Select(property => property.Key).ToArray())
            if (property is not ("attemptId" or "profileId" or "namespaceFingerprint" or "reservation" or "originalSource"
                or "originalSequenceNumber" or "originalFingerprint" or "originalMessageId" or "requestedAtUtc" or "sendStatus"
                or "sentAtUtc" or "observation" or "originalStatus" or "hiddenFromHistory" or "sendFailure"))
                saved.Remove(property);
        foreach (var location in saved["observation"]!["locations"]!.AsArray()) location!.AsObject().Remove("expiresAtUtc");
        saved["observation"]!.AsObject().Remove("readSources");
        attempt = saved.Deserialize<ReplayAttempt>(StoreJson)!;
        trace.AppendLine($"t+{Minutes} file saved before evidence (sequence={withSequence}): {Describe(locations)}");
    }

    private static ReplayAttempt SavedAndLoaded(ReplayAttempt current)
    {
        current.Validate();
        return JsonSerializer.Deserialize<ReplayAttempt>(JsonSerializer.Serialize(current, StoreJson), StoreJson)!;
    }

    private double Minutes => (now - T0).TotalMinutes;

    private DateTimeOffset Local() => now + skew;

    private void Advance()
    {
        now += Pick(Steps);
        Expire();
    }

    private void Expire()
    {
        foreach (var copy in copies.Where(c => c.State == ReplayCopyTruth.Active && c.ExpiresAt <= now))
            if (copy.DeadLetterOnExpiry) copy.State = ReplayCopyTruth.DeadLetter;
            else if (copy.PurgeAt <= now) copy.State = ReplayCopyTruth.ExpiredUnprocessed;
    }

    // Expired but not yet purged copies are still listed by a peek, with their expiry.
    private IEnumerable<BrokerCopy> Visible() => copies.Where(c => c.State is ReplayCopyTruth.Active or ReplayCopyTruth.DeadLetter);

    // A subscription deleted with its copies: discovery no longer lists it, so a check does not read it.
    private void DeleteSubscription()
    {
        var copy = PickOrNull(Visible().Where(c => limits.UnlistedCopyLeavesOutsideTheApp || listed.Contains(c)));
        if (copy is null) return;
        deletedSources.Add(copy.Source);
        foreach (var c in Visible().Where(c => c.Source == copy.Source).ToArray()) c.State = ReplayCopyTruth.SubscriptionDeleted;
        trace.AppendLine($"t+{Minutes} subscription {copy.Source.Name} deleted with its copy");
    }

    private EntityAddress[] SourcesRead() => topic
        ? Enumerable.Range(0, 3).Select(i => new EntityAddress(EntityKind.Subscription, "s" + i, "events")).Where(s => !deletedSources.Contains(s)).ToArray()
        : [attempt.OriginalSource];

    private static MessageBucket Bucket(BrokerCopy copy) => copy.State == ReplayCopyTruth.DeadLetter ? MessageBucket.DeadLetter : MessageBucket.Active;

    private void Process()
    {
        // A receiver cannot take an expired message.
        var copy = PickOrNull(copies.Where(c => c.State == ReplayCopyTruth.Active && c.ExpiresAt > now));
        if (copy is null) return;
        copy.State = ReplayCopyTruth.Processed;
        trace.AppendLine($"t+{Minutes} processed {copy.Source.Name}#{copy.Sequence}");
    }

    private void DeadLetter()
    {
        var copy = PickOrNull(copies.Where(c => c.State == ReplayCopyTruth.Active && c.ExpiresAt > now));
        if (copy is null) return;
        copy.State = ReplayCopyTruth.DeadLetter;
        trace.AppendLine($"t+{Minutes} dead-lettered by receiver {copy.Source.Name}#{copy.Sequence}");
    }

    private void RemoveFromDlqOutsideApp()
    {
        var copy = PickOrNull(copies.Where(c => c.State == ReplayCopyTruth.DeadLetter));
        if (copy is null) return;
        copy.State = ReplayCopyTruth.RemovedFromDlq;
        trace.AppendLine($"t+{Minutes} removed from DLQ outside the app {copy.Source.Name}#{copy.Sequence}");
    }

    private void AppDelete()
    {
        var copy = PickOrNull(copies.Where(c => c.State == ReplayCopyTruth.DeadLetter));
        if (copy is null) return;
        copy.State = ReplayCopyTruth.AppDeleted;
        attempt = attempt.CopiesDeleted([Delivery(copy)]);
        paused?.Forget(copy);
        trace.AppendLine($"t+{Minutes} app deleted {copy.Source.Name}#{copy.Sequence}");
    }

    private BrokerCopy? PickOrNull(IEnumerable<BrokerCopy> candidates)
    {
        var list = candidates.ToList();
        return list.Count == 0 ? null : list[rng.Next(list.Count)];
    }

    /// <summary>A press of Check status: one press reads Active then the DLQ of every destination source; a small budget
    /// pauses it after Active and the next press reads the DLQ (DEC-071).</summary>
    private void Check()
    {
        bool fitsOnePress = rng.Next(3) != 0;
        if (paused is null)
        {
            var scan = new PausedScan();
            scan.Read(Visible().Where(c => c.State == ReplayCopyTruth.Active).Select(c => (c, MessageBucket.Active)));
            if (fitsOnePress)
            {
                scan.Read(Visible().Where(c => c.State == ReplayCopyTruth.DeadLetter).Select(c => (c, MessageBucket.DeadLetter)));
                Observe(scan, complete: true, onePress: true);
                return;
            }
            paused = scan;
            Observe(scan, complete: false, onePress: true);
            return;
        }
        paused.Read(Visible().Where(c => c.State == ReplayCopyTruth.DeadLetter).Select(c => (c, MessageBucket.DeadLetter)));
        var finished = paused;
        paused = null;
        Observe(finished, complete: true, onePress: false);
    }

    // As ReplayStatusScan reports one replay.
    private void Observe(PausedScan scan, bool complete, bool onePress)
    {
        foreach (var match in scan.Latest()) listed.Add(match.Copy);
        var found = scan.Latest().Select(Location).ToArray();
        string? reason = !complete ? "Paused." : found.Length > 0 || onePress ? null : "Read in several presses.";
        var read = SourcesRead();
        var sourceTtl = read.Select(source => sourceTtls[source] ?? TimeSpan.MaxValue).DefaultIfEmpty(TimeSpan.MaxValue).Min();
        attempt = attempt.Observed(new ReplayObservation(Local(), reason is null, 2, 10, found, reason, onePress, read, sourceTtl));
        trace.AppendLine($"t+{Minutes} check complete={reason is null} onePress={onePress}: {Describe(found)}");
    }

    private static ReplayLocation Location((BrokerCopy Copy, MessageBucket Bucket) seen) => new(seen.Copy.Source, seen.Bucket,
        seen.Bucket == MessageBucket.DeadLetter ? "Dead letter" : "Main queue", seen.Copy.Sequence, seen.Copy.ExpiresAt);

    private static string Describe(IEnumerable<ReplayLocation> locations) =>
        "[" + string.Join(", ", locations.Select(l => $"{l.Source.Name}#{l.SequenceNumber}:{l.Bucket}")) + "]";

    // Preparing the delete starts a fresh check, then asks the gate.
    private ReplayEvidenceOutcome Prepare()
    {
        paused = null;
        Check();
        bool open = attempt.CopyGone;
        trace.AppendLine($"t+{Minutes} prepare: gate={(open ? "OPEN" : "closed")} truth: "
            + string.Join(", ", copies.Select(c => $"{c.Source.Name}#{c.Sequence}={c.State}")));
        if (!open) return new(false, null);
        if (copies.Count == 0) return new(true, "unlocked with no copy ever delivered");
        if (copies.Any(c => c.State == ReplayCopyTruth.SubscriptionDeleted)) return new(true, "unlocked after a subscription holding a copy was deleted");
        if (copies.Any(c => c.State is ReplayCopyTruth.Active or ReplayCopyTruth.DeadLetter)) return new(true, "unlocked while a copy is still present");
        var lost = copies.Where(c => c.State == ReplayCopyTruth.ExpiredUnprocessed).ToList();
        if (lost.Count > 0)
        {
            var kind = lost.Any(listed.Contains) ? "a seen copy"
                : lost.Any(c => copies.Any(o => o.ExpiresAt > c.ExpiresAt)) ? "an unseen sibling with a shorter subscription TTL"
                : "an unseen sibling with the same expiry";
            return new(true, $"unlocked after {kind} expired unprocessed ({(copies.Count > 1 ? "several" : "one")} copies, legacy={legacy})");
        }
        return new(true, null);
    }

    private MessageDelivery Delivery(BrokerCopy copy)
    {
        var family = attempt.Reservation.Family;
        var properties = new Dictionary<string, object?>
        {
            [ReplayLineage.FamilyProperty] = family.FamilyId.ToString("N"),
            [ReplayLineage.RootProperty] = family.RootFingerprint,
            [ReplayLineage.OriginalIdProperty] = family.OriginalMessageId,
            [ReplayLineage.SourceProperty] = JsonSerializer.Serialize(family.OriginalSource),
            [ReplayLineage.AttemptProperty] = family.LastAttempt,
        };
        var message = new ExplorerMessage(attempt.Reservation.MessageId, copy.Sequence, "{}", 2, T0, copy.ExpiresAt, 0,
            "application/json", null, null, null, properties, new Dictionary<string, object?>());
        return new(new DeliveryIdentity(1, copy.Source, MessageBucket.DeadLetter, copy.Sequence), message);
    }

    private sealed class BrokerCopy(EntityAddress source, long sequence, DateTimeOffset expiresAt, bool deadLetterOnExpiry, DateTimeOffset purgeAt)
    {
        public EntityAddress Source { get; } = source;
        public long Sequence { get; } = sequence;
        public DateTimeOffset ExpiresAt { get; } = expiresAt;
        public bool DeadLetterOnExpiry { get; } = deadLetterOnExpiry;
        // The broker purges an expired message lazily: peeks may list it until this time.
        public DateTimeOffset PurgeAt { get; } = purgeAt;
        public ReplayCopyTruth State { get; set; } = ReplayCopyTruth.Active;
    }

    /// <summary>What a scan found so far; a copy found in both buckets is listed where it was seen last.</summary>
    private sealed class PausedScan
    {
        private readonly List<(BrokerCopy Copy, MessageBucket Bucket)> matches = [];
        public void Read(IEnumerable<(BrokerCopy, MessageBucket)> found) => matches.AddRange(found.ToList());
        public void Forget(BrokerCopy copy) => matches.RemoveAll(m => m.Copy == copy);
        public IEnumerable<(BrokerCopy Copy, MessageBucket Bucket)> Latest() => matches
            .Where(m => m.Bucket == MessageBucket.DeadLetter || !matches.Any(o => o.Copy == m.Copy && o.Bucket == MessageBucket.DeadLetter));
    }
}
