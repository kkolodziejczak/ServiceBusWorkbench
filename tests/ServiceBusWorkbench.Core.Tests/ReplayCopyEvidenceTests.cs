using ServiceBusWorkbench.Core.Investigation;
using ServiceBusWorkbench.Core.ServiceBus;

namespace ServiceBusWorkbench.Core.Tests;

public sealed class ReplayCopyEvidenceTests
{
    private static readonly EntityAddress Billing = new(EntityKind.Subscription, "billing", "events");
    private static readonly EntityAddress Shipping = new(EntityKind.Subscription, "shipping", "events");
    private static readonly DateTimeOffset Expires = new(2026, 12, 5, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Each_copy_keeps_its_own_expiry_so_a_copy_that_vanished_after_it_still_blocks_after_a_later_copy_goes()
    {
        var attempt = Attempt()
            .Observed(Complete(Expires.AddHours(-2), Active(Billing, 1, Expires), DeadLetter(Shipping, 2)))
            .Observed(Complete(Expires.AddHours(1), DeadLetter(Shipping, 2)))
            .Observed(Complete(Expires.AddHours(2)));

        Assert.True(attempt.CopyMayHaveExpired);
        Assert.False(attempt.CopyGone);
    }

    [Theory]
    [InlineData(0, true)] // Expiry exactly at the check time plus the 5-minute clock margin.
    [InlineData(-1, false)] // One tick before that, the copy's time to live had not ended in any clock.
    public void A_copy_whose_time_to_live_ends_within_the_clock_margin_of_the_check_may_have_expired(long ticksBefore,
        bool mayHaveExpired)
    {
        var checkedAt = Expires - TimeSpan.FromMinutes(5) + TimeSpan.FromTicks(ticksBefore);
        var attempt = Attempt()
            .Observed(Complete(Expires.AddHours(-2), Active(Billing, 1, Expires)))
            .Observed(Complete(checkedAt));

        Assert.Equal(mayHaveExpired, attempt.CopyMayHaveExpired);
        Assert.Equal(!mayHaveExpired, attempt.CopyGone);
    }

    [Fact]
    public void An_incomplete_check_without_the_copy_changes_no_copy_and_a_complete_one_then_finds_it_gone()
    {
        var seen = Attempt().Observed(Complete(Expires.AddHours(-2), Active(Billing, 1, Expires)));

        var paused = seen.Observed(new(Expires.AddHours(-1), false, 1, 10, [], "Paused."));
        var gone = paused.Observed(Complete(Expires.AddHours(-1)));

        Assert.Equal(ReplayCopyState.Present, Assert.Single(paused.Copies).State);
        Assert.Equal(ReplayCopyState.Gone, Assert.Single(gone.Copies).State);
        Assert.True(gone.CopyGone);
    }

    [Fact]
    public void A_copy_seen_without_a_time_to_live_may_have_expired_when_it_is_gone()
    {
        var attempt = Attempt()
            .Observed(Complete(Expires.AddHours(-2), Active(Billing, 1, null)))
            .Observed(Complete(Expires));

        Assert.True(attempt.CopyMayHaveExpired);
    }

    [Fact]
    public void A_listed_copy_does_not_clear_unseen_siblings_whose_time_to_live_ended_before_the_check()
    {
        // A billing copy was deleted before any check; a third subscription's copy no check saw expired with it.
        var attempt = Attempt() with { CopySeen = true, UnseenCopies = new(Expires) };

        var stillListed = attempt.Observed(Complete(Expires.AddHours(1), DeadLetter(Shipping, 2)));
        var gone = stillListed.Observed(Complete(Expires.AddHours(2)));

        Assert.True(gone.CopyMayHaveExpired);
        Assert.False(gone.CopyGone);
    }

    [Fact]
    public void A_check_before_the_unseen_siblings_expire_resolves_them_even_when_it_lists_a_copy()
    {
        var attempt = Attempt() with { CopySeen = true, UnseenCopies = new(Expires) };

        var gone = attempt.Observed(Complete(Expires.AddHours(-1), DeadLetter(Shipping, 2))).Observed(Complete(Expires.AddHours(2)));

        Assert.Null(gone.UnseenCopies);
        Assert.True(gone.CopyGone);
    }

    [Fact]
    public void Deleting_the_only_copy_of_a_queue_replay_proves_it_gone_but_a_topic_copy_needs_a_check()
    {
        var queue = new EntityAddress(EntityKind.Queue, "orders");
        var queueReplay = Attempt(queue).Observed(Complete(Expires.AddHours(-2), Active(queue, 1, Expires)));
        var topicReplay = Attempt().Observed(Complete(Expires.AddHours(-2), Active(Billing, 1, Expires)));

        Assert.True(queueReplay.CopiesDeleted([Copy(queueReplay, queue, 1)]).CopyGone);
        Assert.False(topicReplay.CopiesDeleted([Copy(topicReplay, Billing, 1)]).CopyGone);
    }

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
        var message = new ExplorerMessage(attempt.Reservation.MessageId, sequence, "{}", 2, null, Expires, 0, "application/json",
            null, null, null, properties, new Dictionary<string, object?>());
        return new(new DeliveryIdentity(1, source, MessageBucket.DeadLetter, sequence), message);
    }

    private static ReplayObservation Complete(DateTimeOffset checkedAt, params ReplayLocation[] locations) =>
        new(checkedAt, true, 2, 10, locations);

    private static ReplayLocation Active(EntityAddress source, long sequence, DateTimeOffset? expires) =>
        new(source, MessageBucket.Active, "Main queue", sequence, expires);

    private static ReplayLocation DeadLetter(EntityAddress source, long sequence) =>
        new(source, MessageBucket.DeadLetter, "Dead letter", sequence);

    private static ReplayAttempt Attempt(EntityAddress? source = null)
    {
        var original = source ?? Billing;
        var family = new ReplayFamilyState(Guid.NewGuid(), new string('A', 64), "order-1", original, 1);
        return new(Guid.NewGuid(), "profile", new string('B', 64), new ReplayReservation(family, "order-1-replay-1"), original, 7,
            new string('C', 64), "order-1", Expires.AddDays(-1), ReplaySendStatus.Confirmed, Expires.AddDays(-1));
    }
}
