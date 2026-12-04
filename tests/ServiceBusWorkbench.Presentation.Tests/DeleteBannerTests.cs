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
        Assert.Equal("Each round reads up to 10,000 messages for 30 s, then continues by itself.", banner.Detail);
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
    public void When_done_it_sums_up_rounds_time_and_what_else_was_read()
    {
        var banner = DeleteBanner.Finished(Result(318, 318, rounds: 4, scanned: 1_524), TimeSpan.FromSeconds(130), stopped: false);

        Assert.Equal(DeleteBannerKind.Finished, banner.Kind);
        Assert.Equal("Deleted 318 of 318 in 4 rounds · 2 min 10 s", banner.Title);
        Assert.Equal("1,524 DLQ messages were read to find these; the others were released unchanged.", banner.Detail);
        Assert.Null(banner.Warning);
    }

    [Fact]
    public void A_stopped_or_partial_delete_says_how_many_are_left()
    {
        var banner = DeleteBanner.Finished(Result(270, 318, rounds: 1, scanned: 400), TimeSpan.FromSeconds(31), stopped: true);

        Assert.Equal("Stopped: deleted 270 of 318 in 1 round · 31 s", banner.Title);
        Assert.Equal("48 not deleted; the Activity log lists each one. 400 DLQ messages were read to find these; the others were released unchanged.",
            banner.Detail);
    }

    [Fact]
    public void Locks_left_after_unlocking_ran_out_of_time_are_explained_in_plain_words()
    {
        var banner = DeleteBanner.Finished(Result(2, 2, rounds: 1, scanned: 9, cleanupIncomplete: true), TimeSpan.FromSeconds(3), stopped: false);

        Assert.Equal("Some other DLQ messages stay locked until their lock expires, usually within 1 min. Nothing was changed; "
            + "they become available again by themselves.", banner.Warning);
    }

    private static DlqDeleteResult Result(int confirmed, int total, int rounds, int scanned, bool cleanupIncomplete = false) =>
        new(Enumerable.Range(1, total).Select(sequence => new DlqDeleteOutcome(
                new(1, Fulfillment, MessageBucket.DeadLetter, sequence),
                sequence <= confirmed ? DlqDeleteStatus.Confirmed : DlqDeleteStatus.NotAttempted)).ToArray(),
            false, cleanupIncomplete, rounds, scanned);
}
