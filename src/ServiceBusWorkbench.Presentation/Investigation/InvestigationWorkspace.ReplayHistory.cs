using ServiceBusWorkbench.Core.Investigation;
using ServiceBusWorkbench.Core.ServiceBus;

namespace ServiceBusWorkbench.Presentation.Investigation;

public sealed partial class InvestigationWorkspace : IReplayHistorySource
{
    void IReplayHistorySource.LogWarning(string message) => Log(message, true);

    public IReadOnlyList<ReplayAttempt> CurrentReplayAttempts => ReplayHistory().Attempts;

    public IReadOnlyList<ReplayAttempt> CurrentReplayHistory => ReplayHistory().Visible;

    private ReplayHistorySnapshot? replayHistory;

    // Replay history asks several questions about every attempt, so the lookups are built once per saved history.
    private ReplayHistorySnapshot ReplayHistory()
    {
        var current = preferences;
        if (replayHistory is { } cached && ReferenceEquals(cached.Preferences, current)) return cached;
        var profile = current.Profiles.First(candidate => candidate.Id == current.SelectedProfileId);
        ReplayAttempt[] attempts;
        try
        {
            string broker = ReplayNamespace.Fingerprint(profile.Connection);
            attempts = current.ReplayAttempts.Where(attempt => attempt.ProfileId == profile.Id
                && attempt.NamespaceFingerprint == broker).OrderByDescending(attempt => attempt.RequestedAtUtc).ToArray();
        }
        catch (Exception exception) when (exception is ArgumentException or FormatException) { attempts = []; }
        return replayHistory = new(current, attempts);
    }

    private sealed record ReplayHistorySnapshot(WorkspacePreferences Preferences, IReadOnlyList<ReplayAttempt> Attempts)
    {
        public IReadOnlyList<ReplayAttempt> Visible { get; } = Attempts.Where(attempt => !attempt.HiddenFromHistory).ToArray();
        public ILookup<Guid, ReplayAttempt> ById { get; } = Attempts.ToLookup(attempt => attempt.AttemptId);
        public ILookup<(string, EntityAddress, long), ReplayAttempt> ByOriginal { get; } = Attempts.ToLookup(Original);

        public static (string, EntityAddress, long) Original(ReplayAttempt attempt) =>
            (attempt.OriginalFingerprint, attempt.OriginalSource, attempt.OriginalSequenceNumber);
    }

    public bool CanRemoveReplayHistory(ReplayAttempt requested)
    {
        ArgumentNullException.ThrowIfNull(requested);
        if (!mutationGate.Wait(0)) return false;
        try { return CanRemoveReplayHistoryCore(requested); }
        finally { mutationGate.Release(); }
    }

    public async Task<bool> RemoveReplayHistoryAsync(ReplayAttempt requested, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(requested);
        cancellationToken.ThrowIfCancellationRequested();
        await StopReplayCleanupAsync();
        try { await mutationGate.WaitAsync(cancellationToken); }
        catch { StartReplayCleanup(); throw; }
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var selectedProfileId = SelectedProfile.Id;
            string broker;
            try { broker = ReplayNamespace.Fingerprint(SelectedProfile.Connection); }
            catch (Exception exception) when (exception is ArgumentException or FormatException) { return false; }

            await saveGate.WaitAsync(cancellationToken);
            try
            {
                if (SelectedProfile.Id != selectedProfileId
                    || ReplayNamespace.Fingerprint(SelectedProfile.Connection) != broker
                    || !CanRemoveReplayHistoryCore(requested, selectedProfileId, broker)) return false;
                Guid hiddenId =preferences.ReplayAttempts.Single(attempt => attempt.AttemptId == requested.AttemptId).AttemptId;
                try
                {
                    await SaveChangeAsync(current => current with { ReplayAttempts = current.ReplayAttempts
                        .Select(attempt => attempt.AttemptId == hiddenId ? attempt with { HiddenFromHistory = true } : attempt).ToArray() },
                        cancellationToken);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
                catch (Exception) { return false; }
                return true;
            }
            finally { saveGate.Release(); OnPropertyChanged(nameof(CurrentReplayHistory)); }
        }
        finally { mutationGate.Release(); StartReplayCleanup(); }
    }

    private bool CanRemoveReplayHistoryCore(ReplayAttempt requested, string? profileId = null, string? broker = null)
    {
        if (profileId is null)
        {
            profileId = SelectedProfile.Id;
            try { broker = ReplayNamespace.Fingerprint(SelectedProfile.Connection); }
            catch (Exception exception) when (exception is ArgumentException or FormatException) { return false; }
        }
        var current = ReplayHistory().ById[requested.AttemptId].SingleOrDefault();
        return current is not null && !current.HiddenFromHistory
            && current.ProfileId == profileId && current.NamespaceFingerprint == broker
            && current.SendStatus != ReplaySendStatus.NotSent
            && current.Observation is { IsComplete: true, IsAbsent: true };
    }

    internal const string OutcomeNotSaved = "The replay outcome could not be saved. History remains uncertain; check the broker before retrying.";

    // Records the outcomes of one chunk of replays with one save.
    private async Task<bool> SaveReplayOutcomesAsync(IReadOnlyList<ReplayAttempt> outcomes)
    {
        var byId = outcomes.ToDictionary(attempt => attempt.AttemptId);
        await saveGate.WaitAsync();
        try
        {
            try
            {
                // Outcome recording must survive cancellation of the broker operation.
                await SaveChangeAsync(current => current with { ReplayAttempts = current.ReplayAttempts
                    .Select(existing => byId.TryGetValue(existing.AttemptId, out var attempt)
                        ? attempt with { HiddenFromHistory = existing.HiddenFromHistory } : existing).ToArray() },
                    CancellationToken.None);
                return true;
            }
            catch (Exception)
            {
                // Keep the durable conservative state in memory too; a later unrelated save must not hide uncertainty.
                Log(OutcomeNotSaved, true);
                return false;
            }
        }
        finally { saveGate.Release(); OnPropertyChanged(nameof(CurrentReplayHistory)); }
    }

    private ReplayAttempt[] OriginalDeletionOutcomes(string profileId, string broker,
        IReadOnlyList<MessageDelivery> targets, DlqDeleteResult result)
    {
        var outcomes = result.Outcomes.Where(outcome => outcome.Status != DlqDeleteStatus.NotAttempted)
            .ToDictionary(outcome => outcome.Identity, outcome => OriginalStatusAfterDelete(outcome.Status));
        var originals = new Dictionary<(string, EntityAddress, long), DeliveryIdentity>();
        foreach (var target in targets.Where(target => outcomes.ContainsKey(target.Identity)))
            originals.TryAdd((ReplayLineage.Fingerprint(target), target.Identity.Source, target.Identity.SequenceNumber), target.Identity);
        return preferences.ReplayAttempts.Select(attempt =>
        {
            if (attempt.ProfileId != profileId || attempt.NamespaceFingerprint != broker) return attempt;
            return originals.TryGetValue(ReplayHistorySnapshot.Original(attempt), out var original)
                ? attempt with { OriginalStatus = outcomes[original] } : attempt;
        }).ToArray();
    }

    /// <summary>
    /// A replay whose deleted copy was the last one its latest check saw leaves the history; one whose check saw other
    /// copies stays and stops listing the deleted one. The attempt is only hidden, so its lineage still guards cleanup.
    /// </summary>
    private static ReplayAttempt[] HideDeletedCopies(ReplayAttempt[] attempts, string profileId, string broker,
        IEnumerable<MessageDelivery> deleted)
    {
        var copies = deleted.ToLookup(delivery => delivery.Message.MessageId, StringComparer.Ordinal);
        return attempts.Select(attempt =>
        {
            if (attempt.ProfileId != profileId || attempt.NamespaceFingerprint != broker || attempt.HiddenFromHistory
                || attempt.SendStatus == ReplaySendStatus.NotSent) return attempt;
            var destination = ReplayLineage.Destination(attempt.OriginalSource);
            var sources = copies[attempt.Reservation.MessageId].Select(copy => copy.Identity.Source)
                .Where(source => ReplayLineage.Destination(source) == destination).ToHashSet();
            if (sources.Count == 0) return attempt;
            var remaining = attempt.Observation?.Locations
                .Where(location => location.Bucket != MessageBucket.DeadLetter || !sources.Contains(location.Source)).ToArray() ?? [];
            return remaining.Length == 0 ? attempt with { HiddenFromHistory = true }
                : attempt with { Observation = attempt.Observation! with { Locations = remaining } };
        }).ToArray();
    }

    private static ReplayOriginalStatus OriginalStatusAfterDelete(DlqDeleteStatus status) => status switch
    {
        DlqDeleteStatus.Confirmed => ReplayOriginalStatus.Deleted,
        DlqDeleteStatus.Uncertain => ReplayOriginalStatus.Uncertain,
        DlqDeleteStatus.Unavailable => ReplayOriginalStatus.Unavailable,
        _ => ReplayOriginalStatus.Retained
    };
}
