using System.Collections.Specialized;
using System.ComponentModel;
using ServiceBusWorkbench.Core.Investigation;

namespace ServiceBusWorkbench.Presentation.Investigation;

public sealed partial class InvestigationWorkspace
{
    private void ReplayRowsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.NewItems is not null) UpdateReplayLabels(e.NewItems.Cast<MessageRow>());
        else if (e.Action == NotifyCollectionChangedAction.Reset) UpdateReplayLabels((IEnumerable<MessageRow>)sender!);
    }

    private void ReplayRowPreferencesChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(Preferences) or nameof(SelectedProfile) or nameof(CurrentReplayHistory))
            UpdateReplayLabels(Browse.Messages.Concat(Search.Messages));
    }

    private void UpdateReplayLabels(IEnumerable<MessageRow> rows)
    {
        var attempts = ReplayLabelLookup();
        foreach (var row in rows)
            row.SetReplay(row.MessageId is { } id ? attempts.GetValueOrDefault(id) : null, preferences); // A message may have no ID.
    }

    private (WorkspacePreferences Preferences, InvestigationProfile Profile, Dictionary<string, ReplayAttempt> Lookup)? replayLabels;

    // Rows are labelled as they arrive, one at a time, so the lookup is built once per saved history, not per row.
    private Dictionary<string, ReplayAttempt> ReplayLabelLookup()
    {
        if (replayLabels is { } cached && ReferenceEquals(cached.Preferences, preferences) && ReferenceEquals(cached.Profile, SelectedProfile))
            return cached.Lookup;
        var lookup = CurrentReplayAttempts.Where(attempt => attempt.SendStatus != ReplaySendStatus.NotSent)
            .GroupBy(attempt => attempt.Reservation.MessageId, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
        replayLabels = (preferences, SelectedProfile, lookup);
        return lookup;
    }
}
