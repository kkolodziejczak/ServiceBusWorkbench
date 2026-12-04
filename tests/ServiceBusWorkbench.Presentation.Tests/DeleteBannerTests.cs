using ServiceBusWorkbench.Core.Investigation;
using ServiceBusWorkbench.Core.ServiceBus;
using ServiceBusWorkbench.Presentation.Investigation;

namespace ServiceBusWorkbench.Presentation.Tests;

public sealed class DeleteBannerTests
{
    private static readonly EntityAddress Fulfillment = new(EntityKind.Subscription, "fulfillment", "order-events");

    [Fact]
    public void While_deleting_it_shows_the_count_the_round_and_the_queue()
    {
        var banner = DeleteBanner.Running(new DlqDeleteProgress(270, 318, 3, Fulfillment));

        Assert.Equal(DeleteBannerKind.Running, banner.Kind);
        Assert.Equal("Deleting 270 of 318 · round 3 · order-events / fulfillment DLQ", banner.Title);
        Assert.Equal(270 / 318.0, banner.Fraction, 3);
        Assert.Null(banner.Warning);
    }

    [Fact]
    public void While_waiting_for_locks_it_says_so()
    {
        var banner = DeleteBanner.Running(new DlqDeleteProgress(317, 318, 4, null, WaitingForLocks: true));

        Assert.Equal("Waiting up to 1 min for locked messages · 317 of 318 deleted", banner.Title);
    }

    [Fact]
    public void When_done_it_sums_up_the_count_rounds_and_time()
    {
        var banner = DeleteBanner.Finished(Result(318, 318, rounds: 4, scanned: 1_524), TimeSpan.FromSeconds(130), stopped: false);

        Assert.Equal(DeleteBannerKind.Finished, banner.Kind);
        Assert.Equal("Deleted 318 of 318 in 4 rounds · 2 min 10 s", banner.Title);
        Assert.Null(banner.Warning);
    }

    [Fact]
    public void A_stopped_or_partial_delete_says_how_many_are_left()
    {
        var banner = DeleteBanner.Finished(Result(270, 318, rounds: 1, scanned: 400), TimeSpan.FromSeconds(31), stopped: true);

        Assert.Equal("Stopped: deleted 270 of 318 in 1 round · 31 s", banner.Title);
        Assert.Null(banner.Warning);
    }

    [Fact]
    public void Locks_left_after_unlocking_ran_out_of_time_are_explained_in_plain_words()
    {
        var banner = DeleteBanner.Finished(Result(2, 2, rounds: 1, scanned: 9, cleanupIncomplete: true), TimeSpan.FromSeconds(3), stopped: false);

        Assert.Equal("Some messages are still locked. They will be available again in about a minute.", banner.Warning);
    }

    [Fact]
    public void Deletions_whose_outcome_is_uncertain_are_counted_in_the_summary()
    {
        var partial = Result(4, 5, rounds: 1, scanned: 5);
        var result = partial with { Outcomes = [.. partial.Outcomes.Take(4),
            new DlqDeleteOutcome(new(1, Fulfillment, MessageBucket.DeadLetter, 5), DlqDeleteStatus.Uncertain)] };

        var banner = DeleteBanner.Finished(result, TimeSpan.FromSeconds(3), stopped: false);

        Assert.Equal("Deleted 4 of 5 in 1 round · 3 s · 1 uncertain", banner.Title);
    }

    private static DlqDeleteResult Result(int confirmed, int total, int rounds, int scanned, bool cleanupIncomplete = false) =>
        new(Enumerable.Range(1, total).Select(sequence => new DlqDeleteOutcome(
                new(1, Fulfillment, MessageBucket.DeadLetter, sequence),
                sequence <= confirmed ? DlqDeleteStatus.Confirmed : DlqDeleteStatus.NotAttempted)).ToArray(),
            false, cleanupIncomplete, rounds, scanned);
}
