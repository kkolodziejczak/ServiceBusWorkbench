using System.ComponentModel;
using ServiceBusWorkbench.Core.Investigation;

namespace ServiceBusWorkbench.Presentation.Investigation;

/// <summary>
/// What Replay history reads from the investigation workspace and the one history change it makes. Changes to
/// <see cref="Preferences"/>, <see cref="IsConnected"/>, <see cref="SelectedProfile"/> and
/// <see cref="CurrentReplayHistory"/> are announced, possibly from a background thread. Replay history saves announce
/// only <see cref="CurrentReplayHistory"/>.
/// </summary>
public interface IReplayHistorySource : INotifyPropertyChanged
{
    WorkspacePreferences Preferences { get; }

    InvestigationProfile SelectedProfile { get; }

    bool IsConnected { get; }

    /// <summary>Decides now, today and the local zone for time windows.</summary>
    TimeProvider Clock { get; }

    /// <summary>The selected profile's saved replay attempts.</summary>
    IReadOnlyList<ReplayAttempt> CurrentReplayHistory { get; }

    /// <summary>The status check that is running or can continue; announced as it reads.</summary>
    ReplayStatusCheck? StatusCheck { get; }

    bool CanRemoveReplayHistory(ReplayAttempt requested);

    bool CanReviewReplayOriginalCleanup(ReplayAttempt requested);

    /// <summary>Removes an attempt from local history only; returns <c>false</c> when it was not removed.</summary>
    Task<bool> RemoveReplayHistoryAsync(ReplayAttempt requested, CancellationToken cancellationToken = default);

    void LogWarning(string message);
}
