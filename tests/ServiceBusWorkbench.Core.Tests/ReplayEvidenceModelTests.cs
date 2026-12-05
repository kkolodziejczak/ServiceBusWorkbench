namespace ServiceBusWorkbench.Core.Tests;

/// <summary>
/// Model-based test of Delete original (DEC-083): random worlds of processing, dead-lettering, expiry, deletes and checks
/// drive the real <see cref="Investigation.ReplayAttempt"/>, and a simulated broker that keeps the truth judges every
/// unlock. The two limits the owner accepted are left out of these worlds; the property itself is not weakened.
/// </summary>
public sealed class ReplayEvidenceModelTests
{
    [Fact]
    public void Delete_original_is_allowed_only_after_every_copy_left_its_destination_without_expiring()
    {
        var run = ReplayEvidenceRun.Play(runs: 20_000, seed: 4, ReplayEvidenceLimits.Excluded);

        Assert.True(run.UnsafeUnlocks == 0, run.ToString());
        // A gate that never opens would pass the line above, so it must still open in these worlds.
        Assert.True(run.Unlocks > run.Runs / 100, run.ToString());
    }
}
