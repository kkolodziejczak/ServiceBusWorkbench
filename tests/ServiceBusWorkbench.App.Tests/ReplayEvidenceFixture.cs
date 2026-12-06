using ServiceBusWorkbench.Core.Investigation;
using ServiceBusWorkbench.Core.ServiceBus;

namespace ServiceBusWorkbench.App.Tests;

/// <summary>Replay history states reached the way the app reaches them: through status checks.</summary>
internal static class ReplayEvidenceFixture
{
    /// <summary>A complete check saw the copy with a long time to live in a source without one of its own, then
    /// <paramref name="absent"/> found it gone.</summary>
    public static ReplayAttempt GoneBy(this ReplayAttempt attempt, ReplayObservation absent, long sequence = 30)
    {
        var source = attempt.OriginalSource;
        var seen = new ReplayObservation(absent.CheckedAtUtc.AddMinutes(-10), true, 1, 1,
            [new ReplayLocation(source, MessageBucket.Active, "Main queue", sequence, DateTimeOffset.MaxValue)], ReadSources: [source],
            SourceTimeToLive: TimeSpan.MaxValue);
        return attempt.Observed(seen).Observed(absent with
        {
            ReadSources = absent.ReadSources ?? [source], SourceTimeToLive = absent.SourceTimeToLive ?? TimeSpan.MaxValue
        });
    }
}
