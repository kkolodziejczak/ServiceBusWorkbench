using ServiceBusWorkbench.Core.Investigation;
using ServiceBusWorkbench.Core.ServiceBus;

namespace ServiceBusWorkbench.Presentation.Investigation;

public sealed partial class InvestigationWorkspace : IReplayHistorySource
{
    void IReplayHistorySource.LogWarning(string message) => Log(message, true);

    public IReadOnlyList<ReplayAttempt> CurrentReplayAttempts => ReplayHistory().Attempts;

    public IReadOnlyList<ReplayAttempt> CurrentReplayHistory => ReplayHistory().Visible;

    /// <summary>The message IDs of every replay sent in this namespace, from any profile; a reviewed ID must not reuse one.</summary>
    public IReadOnlySet<string> ReplayIdsInUse => ReplayHistory().ReplayIds;

    private ReplayHistorySnapshot? replayHistory;

    // Replay history asks several questions about every attempt, so the lookups are built once per saved history.
    private ReplayHistorySnapshot ReplayHistory()
    {
        var current = preferences;
        if (replayHistory is { } cached && ReferenceEquals(cached.Preferences, current)) return cached;
        var profile = current.Profiles.First(candidate => candidate.Id == current.SelectedProfileId);
        ReplayAttempt[] attempts, namespaceAttempts;
        try
        {
            string broker = ReplayNamespace.Fingerprint(profile.Connection);
            namespaceAttempts = current.ReplayAttempts.Where(attempt => attempt.NamespaceFingerprint == broker).ToArray();
            attempts = namespaceAttempts.Where(attempt => attempt.ProfileId == profile.Id)
                .OrderByDescending(attempt => attempt.RequestedAtUtc).ToArray();
        }
        catch (Exception exception) when (exception is ArgumentException or FormatException) { attempts = namespaceAttempts = []; }
        return replayHistory = new(current, attempts, namespaceAttempts);
    }

    /// <param name="Attempts">The selected profile's attempts in its namespace.</param>
    /// <param name="NamespaceAttempts">Every profile's attempts in that namespace: a replay sent from another profile of
    /// the same namespace still guards the original's cleanup and still owns its message ID.</param>
    private sealed record ReplayHistorySnapshot(WorkspacePreferences Preferences, IReadOnlyList<ReplayAttempt> Attempts,
        IReadOnlyList<ReplayAttempt> NamespaceAttempts)
    {
        public IReadOnlyList<ReplayAttempt> Visible { get; } = Attempts.Where(attempt => !attempt.HiddenFromHistory).ToArray();
        public ILookup<Guid, ReplayAttempt> ById { get; } = Attempts.ToLookup(attempt => attempt.AttemptId);
        public ILookup<(string, EntityAddress, long), ReplayAttempt> ByOriginal { get; } = NamespaceAttempts.ToLookup(Original);
        public IReadOnlySet<string> ReplayIds { get; } =
            NamespaceAttempts.Select(attempt => attempt.Reservation.MessageId).ToHashSet(StringComparer.Ordinal);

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
            && current.CopyGone;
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
    /// Records confirmed deletes of replay copies on their own attempts (DEC-070, DEC-083), in every profile of this
    /// namespace and on hidden attempts too, since any of them still guards the original's cleanup. The attempt is only
    /// hidden, so its lineage still guards cleanup; a paused status check forgets the deleted copies, so continuing does
    /// not list them again.
    /// </summary>
    private ReplayAttempt[] HideDeletedCopies(ReplayAttempt[] attempts, string broker,
        IEnumerable<MessageDelivery> deleted)
    {
        var deletedCopies = deleted.ToArray();
        statusScan?.ForgetDeleted(deletedCopies);
        return attempts.Select(attempt => attempt.NamespaceFingerprint != broker || attempt.SendStatus == ReplaySendStatus.NotSent
            ? attempt : attempt.CopiesDeleted(deletedCopies)).ToArray();
    }

    private static ReplayOriginalStatus OriginalStatusAfterDelete(DlqDeleteStatus status) => status switch
    {
        DlqDeleteStatus.Confirmed => ReplayOriginalStatus.Deleted,
        DlqDeleteStatus.Uncertain => ReplayOriginalStatus.Uncertain,
        DlqDeleteStatus.Unavailable => ReplayOriginalStatus.Unavailable,
        _ => ReplayOriginalStatus.Retained
    };
}
