using System.Text.Json;
using System.Text.Json.Serialization;
using ServiceBusWorkbench.Core.Investigation;
using ServiceBusWorkbench.Core.ServiceBus;

namespace ServiceBusWorkbench.Core.Tests;

/// <summary>
/// Whether Delete original is allowed after a sequence of status checks and app deletes (DEC-083): the sequences that
/// open the gate, then every unsafe sequence review rounds 2-4 found, which must keep it closed.
/// </summary>
public sealed class ReplayCopyEvidenceTests
{
    private static readonly EntityAddress Orders = new(EntityKind.Queue, "orders");
    private static readonly EntityAddress Billing = new(EntityKind.Subscription, "billing", "events");
    private static readonly EntityAddress Shipping = new(EntityKind.Subscription, "shipping", "events");
    private static readonly DateTimeOffset T = new(2026, 12, 5, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Long = T.AddDays(2);

    private static readonly Dictionary<string, (ReplayAttempt Attempt, bool Allowed)> Table = new()
    {
        // Opening sequences.
        ["queue: copy seen, later gone"] = (Queue(Check(T, Active(Orders, 1, Long)), Check(T.AddHours(1))), true),
        ["topic: each subscription's copy seen, later gone"] =
            (Topic(Check(T, Active(Billing, 1, Long), DeadLetter(Shipping, 2, Long)), Check(T.AddHours(1))), true),
        ["DLQ copy deleted by the app after a covering check"] =
            (Queue(Check(T, DeadLetter(Orders, 1, Long)), Delete(Orders, 1), Check(T.AddHours(1))), true),

        // Blocked sequences.
        ["never seen"] = (Queue(Check(T)), false),
        ["seen copy expired before the absence"] = (Queue(Check(T, Active(Orders, 1, T.AddMinutes(30))), Check(T.AddHours(1))), false),
        ["seen copy expires within the clock margin of the absence"] =
            (Queue(Check(T, Active(Orders, 1, T.AddHours(1).AddMinutes(5))), Check(T.AddHours(1))), false),
        ["seen copy has no recorded expiry"] = (Queue(Check(T, Active(Orders, 1, null)), Check(T.AddHours(1))), false),
        ["queue: a delete past a copy the check still lists (Codex P1-1)"] =
            (Queue(Check(T, Active(Orders, 1, Long), DeadLetter(Orders, 2, Long)), Delete(Orders, 2), Check(T.AddHours(1), Active(Orders, 1, Long))), false),
        ["queue: the app deleted the copy before any check (D1)"] = (Queue(Delete(Orders, 1), Check(T.AddHours(1))), false),
        ["topic: seen by a check finished over several presses, then deleted (Codex P1-2)"] =
            (Topic(Check(T, Active(Billing, 1, Long)) with { ReadInOnePress = false }, Delete(Billing, 1), Check(T.AddHours(1))), false),
        ["topic: seen only by a paused check"] =
            (Topic(Check(T, Active(Billing, 1, Long)) with { IsComplete = false, Limitation = "Paused." }, Check(T.AddHours(1))), false),
        ["topic: a subscription that held a copy was deleted and not read (C2)"] =
            (Topic(Check(T, Active(Billing, 1, Long), Active(Shipping, 2, Long)), Check(T.AddHours(1)) with { ReadSources = [Billing] }), false),
        ["topic: copy seen only in the DLQ after its message expired, siblings unseen"] =
            (Topic(Check(T.AddHours(1), DeadLetter(Billing, 1, T.AddMinutes(30))), Check(T.AddHours(2))), false),
        ["topic: a listed copy expires within the margin, so unseen siblings may have expired"] =
            (Topic(Check(T, Active(Billing, 1, Long), DeadLetter(Shipping, 2, T.AddMinutes(3))), Check(T.AddHours(1))), false),
        ["absence read in several presses"] =
            (Queue(Check(T, Active(Orders, 1, Long)), Check(T.AddHours(1)) with { ReadInOnePress = false }), false),
        ["a copy listed again after the absence"] =
            (Queue(Check(T, Active(Orders, 1, Long)), Check(T.AddHours(1)), Check(T.AddHours(2), Active(Orders, 1, Long))), false),
        ["a copy deleted after the absence, before the next check"] =
            (Queue(Check(T, Active(Orders, 1, Long)), Check(T.AddHours(1)), Delete(Orders, 2)), false),
        // The replay was requested at T - 1 day, so a source time to live of a day or less had ended by the first check.
        ["topic: a subscription's own time to live had ended by the covering check (L1)"] =
            (Topic(Check(T, Active(Billing, 1, Long)) with { SourceTimeToLive = TimeSpan.FromHours(20) }, Check(T.AddHours(1))), false),
        ["topic: a subscription's own time to live ends before the absence (L1)"] =
            (Topic(Check(T, Active(Billing, 1, Long)) with { SourceTimeToLive = TimeSpan.FromHours(24.5) }, Check(T.AddHours(1))), false),
        ["topic: the covering check did not know a subscription's time to live"] =
            (Topic(Unknown(Check(T, Active(Billing, 1, Long))), Check(T.AddHours(1))), false),
    };

    public static TheoryData<string> Scenarios => new(Table.Keys);

    [Theory]
    [MemberData(nameof(Scenarios))]
    public void Delete_original_is_allowed_only_after_a_covering_check_and_a_clean_absence(string scenario)
    {
        var (attempt, allowed) = Table[scenario];

        Assert.Equal(allowed, attempt.CopyGone);
    }

    [Fact]
    public void A_replay_covered_before_checks_recorded_a_source_time_to_live_needs_a_new_covering_check()
    {
        var attempt = Queue(Check(T, Active(Orders, 1, Long)), Check(T.AddHours(1)));
        Assert.True(attempt.CopyGone);
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };
        var saved = JsonSerializer.SerializeToNode(attempt, options)!.AsObject();
        saved["observation"]!.AsObject().Remove("sourceTimeToLive"); // As a build before #69 saved it.
        saved["evidence"]!.AsObject().Remove("coverCountsSourceTimeToLive");

        var loaded = saved.Deserialize<ReplayAttempt>(options)!;

        // Its covering check may have missed a subscription whose own time to live had ended (L1).
        Assert.False(loaded.CopyGone);
        var checkedAgain = Play(loaded, [Orders], [Check(T.AddHours(2), Active(Orders, 1, Long)), Check(T.AddHours(3))]);
        Assert.True(checkedAgain.CopyGone);
    }

    [Fact]
    public void A_cover_stays_after_reload_when_a_later_check_lacked_a_source_time_to_live()
    {
        var attempt = Queue(Check(T, Active(Orders, 1, Long)), Unknown(Check(T.AddHours(1))));
        Assert.True(attempt.CopyGone);
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

        var loaded = JsonSerializer.Deserialize<ReplayAttempt>(JsonSerializer.Serialize(attempt, options), options)!;

        Assert.True(loaded.CopyGone); // Covered is never undone.
    }

    // A step is a status check or an app delete of a DLQ copy.
    private abstract record Step
    {
        public static implicit operator Step(ReplayObservation observation) => new CheckStep(observation);
    }

    private sealed record CheckStep(ReplayObservation Observation, bool TimeToLiveKnown = true) : Step;

    private sealed record DeleteStep(EntityAddress Source, long Sequence) : Step;

    // A complete check read in one press.
    private static ReplayObservation Check(DateTimeOffset at, params ReplayLocation[] locations) => new(at, true, 2, 10, locations);

    // A check whose discovery did not give every source's time to live.
    private static CheckStep Unknown(ReplayObservation observation) => new(observation, TimeToLiveKnown: false);

    private static DeleteStep Delete(EntityAddress source, long sequence) => new(source, sequence);

    private static ReplayAttempt Queue(params Step[] steps) => Play(Orders, [Orders], steps);

    private static ReplayAttempt Topic(params Step[] steps) => Play(Billing, [Billing, Shipping], steps);

    // A check reads every source of the destination unless it says otherwise; their time to live is the broker's
    // default of 14 days unless it says otherwise.
    private static ReplayAttempt Play(EntityAddress original, EntityAddress[] sources, Step[] steps) => Play(Attempt(original), sources, steps);

    private static ReplayAttempt Play(ReplayAttempt start, EntityAddress[] sources, Step[] steps) => steps.Aggregate(start,
        (attempt, step) => step switch
        {
            CheckStep check => attempt.Observed(check.Observation with
            {
                ReadSources = check.Observation.ReadSources ?? sources,
                SourceTimeToLive = check.TimeToLiveKnown ? check.Observation.SourceTimeToLive ?? TimeSpan.FromDays(14) : null
            }),
            DeleteStep delete => attempt.CopiesDeleted([Copy(attempt, delete.Source, delete.Sequence)]),
            _ => throw new ArgumentOutOfRangeException(nameof(step))
        });

    private static ReplayLocation Active(EntityAddress source, long sequence, DateTimeOffset? expires) =>
        new(source, MessageBucket.Active, "Main queue", sequence, expires);

    private static ReplayLocation DeadLetter(EntityAddress source, long sequence, DateTimeOffset expires) =>
        new(source, MessageBucket.DeadLetter, "Dead letter", sequence, expires);

    private static MessageDelivery Copy(ReplayAttempt attempt, EntityAddress source, long sequence)
    {
        var family = attempt.Reservation.Family;
        var properties = new Dictionary<string, object?>
        {
            [ReplayLineage.FamilyProperty] = family.FamilyId.ToString("N"),
            [ReplayLineage.RootProperty] = family.RootFingerprint,
            [ReplayLineage.OriginalIdProperty] = family.OriginalMessageId,
            [ReplayLineage.SourceProperty] = System.Text.Json.JsonSerializer.Serialize(family.OriginalSource),
            [ReplayLineage.AttemptProperty] = family.LastAttempt,
        };
        var message = new ExplorerMessage(attempt.Reservation.MessageId, sequence, "{}", 2, null, Long, 0, "application/json",
            null, null, null, properties, new Dictionary<string, object?>());
        return new(new DeliveryIdentity(1, source, MessageBucket.DeadLetter, sequence), message);
    }

    private static ReplayAttempt Attempt(EntityAddress original)
    {
        var family = new ReplayFamilyState(Guid.NewGuid(), new string('A', 64), "order-1", original, 1);
        return new(Guid.NewGuid(), "profile", new string('B', 64), new ReplayReservation(family, "order-1-replay-1"), original, 7,
            new string('C', 64), "order-1", T.AddDays(-1), ReplaySendStatus.Confirmed, T.AddDays(-1));
    }
}
