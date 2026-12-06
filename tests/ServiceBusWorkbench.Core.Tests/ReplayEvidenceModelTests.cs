namespace ServiceBusWorkbench.Core.Tests;

/// <summary>
/// Model-based test of Delete original (DEC-083): random worlds of processing, dead-lettering, expiry, deletes and checks
/// drive the real <see cref="Investigation.ReplayAttempt"/>, and a simulated broker that keeps the truth judges every
/// unlock. Subscriptions with a shorter time to live of their own (L1, closed by #69) are in these worlds; the
/// remaining accepted limit, L2, is left out. The property itself is not weakened.
/// </summary>
public sealed class ReplayEvidenceModelTests
{
    [Fact]
    public void Delete_original_is_allowed_only_after_every_copy_left_its_destination_without_expiring()
    {
        var run = ReplayEvidenceRun.Play(runs: 20_000, seed: 4,
            new ReplayEvidenceLimits(ShorterSubscriptionTtl: true, UnlistedCopyLeavesOutsideTheApp: false));

        Assert.True(run.UnsafeUnlocks == 0, run.ToString());
        // A gate that never opens would pass the line above, so it must still open in these worlds. A world with a short
        // subscription time to live the copies may have expired in stays closed, so fewer open than without them.
        Assert.True(run.Unlocks > run.Runs / 200, run.ToString());
    }
}
