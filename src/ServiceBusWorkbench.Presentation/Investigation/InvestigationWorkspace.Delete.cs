using ServiceBusWorkbench.Core.Investigation;

namespace ServiceBusWorkbench.Presentation.Investigation;

public sealed record WorkspaceDeleteResult(DlqDeleteResult Deletion, bool CleanupPersistenceFailed);

public sealed partial class InvestigationWorkspace
{
    public async Task<WorkspaceDeleteResult> DeleteAsync(IReadOnlyList<MessageDelivery> targets, CancellationToken cancellationToken = default,
        IProgress<DlqDeleteProgress>? progress = null)
    {
        ArgumentNullException.ThrowIfNull(targets);
        cancellationToken.ThrowIfCancellationRequested();
        await StopReplayCleanupAsync();
        try { await mutationGate.WaitAsync(cancellationToken); }
        catch { StartReplayCleanup(); throw; }
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        mutationCancellation = operation;
        try
        {
            return await DeleteCapturedAsync(targets, operation.Token, progress);
        }
        finally
        {
            mutationCancellation = null;
            mutationGate.Release();
            StartReplayCleanup();
            OnPropertyChanged(nameof(CurrentReplayHistory));
        }
    }

    // Both deletion entry points hold mutationGate; all settlement and presentation updates stay canonical here.
    private async Task<WorkspaceDeleteResult> DeleteCapturedAsync(IReadOnlyList<MessageDelivery> targets, CancellationToken cancellationToken,
        IProgress<DlqDeleteProgress>? progress = null)
    {
        if (session is null || Volatile.Read(ref disposeStarted) != 0 || targets.Any(target => target.Identity.ConnectionGeneration != generation))
            throw new InvalidOperationException("Reconnect and select current DLQ deliveries before deleting.");
        var profile = SelectedProfile;
        long deleteGeneration = generation;
        string broker = ReplayNamespace.Fingerprint(profile.Connection);
        var deleter = new DlqDeliveryDeleter(source => createDeleteReceiver(profile.Connection, source));
        var result = await deleter.DeleteAsync(targets, cancellationToken, progress);
        var confirmed = result.Outcomes.Where(outcome => outcome.Status == DlqDeleteStatus.Confirmed).Select(outcome => outcome.Identity).ToHashSet();
        if (SelectedProfile.Id == profile.Id) ForgetDeleted(targets.Where(target => confirmed.Contains(target.Identity)).ToArray());
        bool saveFailed = await MarkReplayCleanupAsync(profile.Id, broker, targets, result);
        return new(result, saveFailed);
    }

    /// <summary>Removes deleted deliveries of the current connection from every list and the inspector; others are ignored.</summary>
    public void ForgetDeleted(IReadOnlyList<MessageDelivery> deleted)
    {
        var current = deleted.Where(delivery => delivery.Identity.ConnectionGeneration == generation).ToArray();
        if (current.Length == 0) return;
        var identities = current.Select(delivery => delivery.Identity).ToHashSet();
        Browse.ForgetDeleted(identities);
        Search.ForgetDeleted(identities);
        Watch.ForgetDeleted(current);
        Inspector.ForgetDeleted(identities);
        Inspector.Select(Surface.FocusedMessage?.Delivery);
    }

    private async Task<bool> MarkReplayCleanupAsync(string profileId, string broker, IReadOnlyList<MessageDelivery> targets, DlqDeleteResult result)
    {
        var confirmedIds = result.Outcomes.Where(outcome => outcome.Status == DlqDeleteStatus.Confirmed).Select(outcome => outcome.Identity).ToHashSet();
        var confirmed = new ReplayFamilyMembers(targets.Where(target => confirmedIds.Contains(target.Identity)));
        await saveGate.WaitAsync();
        try
        {
            var families = preferences.ReplayFamilies.GetValueOrDefault(profileId) ?? [];
            var updated = families.Select(family => confirmed.Include(family)
                ? family with { CleanupNamespace = broker } : family).ToArray();
            var attempts = HideDeletedCopies(OriginalDeletionOutcomes(profileId, broker, targets, result), profileId, broker,
                targets.Where(target => confirmedIds.Contains(target.Identity)));
            if (updated.SequenceEqual(families) && attempts.SequenceEqual(preferences.ReplayAttempts)) return false;
            var map = preferences.ReplayFamilies.ToDictionary(pair => pair.Key, pair => pair.Value);
            if (updated.Length > 0) map[profileId] = updated;
            // A confirmed broker mutation remains a session fact even if persisting its cleanup marker fails.
            preferences = preferences with { ReplayFamilies = map, ReplayAttempts = attempts };
            cleanupMarkersUnsaved = true;
            try { await StoreAsync(preferences, CancellationToken.None); cleanupMarkersUnsaved = false; return false; }
            catch (Exception) { return true; }
        }
        finally { saveGate.Release(); OnPropertyChanged(nameof(CurrentReplayHistory)); }
    }
}
