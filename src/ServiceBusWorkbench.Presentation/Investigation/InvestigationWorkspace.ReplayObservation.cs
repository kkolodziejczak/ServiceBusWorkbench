using ServiceBusWorkbench.Core.Investigation;
using ServiceBusWorkbench.Core.ServiceBus;

namespace ServiceBusWorkbench.Presentation.Investigation;

public sealed record PreparedReplayCleanup(ReplayAttempt Attempt, MessageDelivery Original);

/// <summary>How far a replay status check has read, across the destinations it covers.</summary>
public sealed record ReplayStatusCheck(int ScannedDeliveries, int SourceCount, bool IsRunning);

public sealed partial class InvestigationWorkspace
{
    public Task CheckReplayStatusAsync(CancellationToken cancellationToken = default) =>
        WithReplayHistoryGateAsync(async token =>
        {
            await ObserveReplayAttemptsAsync(CurrentReplayHistory, token);
            return true;
        }, cancellationToken);

    /// <summary>Checks the given attempts that are still in the history, such as one time window's (Time windows 2).</summary>
    public Task CheckReplayStatusAsync(IReadOnlyList<ReplayAttempt> attempts, CancellationToken cancellationToken = default) =>
        WithReplayHistoryGateAsync(async token =>
        {
            var ids = attempts.Select(attempt => attempt.AttemptId).ToHashSet();
            var current = CurrentReplayHistory.Where(attempt => ids.Contains(attempt.AttemptId)).ToArray();
            if (current.Length > 0) await ObserveReplayAttemptsAsync(current, token);
            return true;
        }, cancellationToken);

    private ReplayStatusScan? statusScan;
    private (ReplayStatusCheck Check, long Generation)? statusCheck;

    /// <summary>The status check that is running, or that stopped at its limits and continues on the next press.</summary>
    public ReplayStatusCheck? StatusCheck => statusCheck is { } check && check.Generation == generation ? check.Check : null;

    private void ShowStatusCheck(ReplayStatusCheck? check, long checkGeneration)
    {
        statusCheck = check is null ? null : (check, checkGeneration);
        OnPropertyChanged(nameof(StatusCheck));
    }

    // Each press continues the last check while it covers the same replays on the same connection (DEC-071).
    private async Task ObserveReplayAttemptsAsync(IReadOnlyList<ReplayAttempt> attempts, CancellationToken token)
    {
        var currentSession = session ?? throw new InvalidOperationException("Connect before checking replay status.");
        long observedGeneration = generation;
        var sent = attempts.Where(attempt => attempt.SendStatus != ReplaySendStatus.NotSent).ToArray();
        var ids = sent.Select(attempt => attempt.Reservation.MessageId).Distinct(StringComparer.Ordinal).ToArray();
        if (statusScan is null || !statusScan.CanContinue(ids, observedGeneration))
            statusScan = new ReplayStatusScan(currentSession.Browser, currentSession.Messages, ids,
                sent.Select(attempt => ReplayLineage.Destination(attempt.OriginalSource)), observedGeneration, clock);
        var scan = statusScan;
        ShowStatusCheck(new(scan.ScannedDeliveries, scan.SourceCount, true), observedGeneration);
        ReplayObservationBatch observation;
        try
        {
            observation = await scan.ContinueAsync(preferences.SearchDeliveryBudget,
                TimeSpan.FromSeconds(preferences.SearchTimeBudgetSeconds),
                new ReportNow<int>(read => ShowStatusCheck(new(read, scan.SourceCount, true), observedGeneration)), token);
        }
        finally
        {
            if (scan.IsFinished && ReferenceEquals(statusScan, scan)) statusScan = null;
            ShowStatusCheck(scan.IsFinished ? null : new(scan.ScannedDeliveries, scan.SourceCount, false), observedGeneration);
        }
        if (generation != observedGeneration || !ReferenceEquals(session, currentSession))
            throw new OperationCanceledException("The connection changed during the status check.");
        var attemptIds = attempts.Select(attempt => attempt.AttemptId).ToHashSet();
        await SaveReplayHistoryAsync(existing => attemptIds.Contains(existing.AttemptId)
            && observation.Observations.TryGetValue(existing.Reservation.MessageId, out var result)
                ? existing with { Observation = result } : existing, CancellationToken.None);
    }

    private sealed class ReportNow<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }

    public Task<MessageDelivery?> FindReplayOriginalAsync(ReplayAttempt attempt, CancellationToken cancellationToken = default) =>
        WithReplayHistoryGateAsync(token => FindReplayOriginalCoreAsync(RequireReplayAttempt(attempt), token), cancellationToken);

    private ReplayAttempt RequireReplayAttempt(ReplayAttempt attempt) => CurrentReplayHistory
        .SingleOrDefault(existing => existing.AttemptId == attempt.AttemptId)
        ?? throw new InvalidOperationException("This replay belongs to another connection or is no longer saved.");

    private async Task<MessageDelivery?> FindReplayOriginalCoreAsync(ReplayAttempt attempt, CancellationToken token)
    {
        var currentSession = session ?? throw new InvalidOperationException("Connect before finding the original.");
        long lookupGeneration = generation;
        var messages = await currentSession.Messages.PeekMessagesAsync(attempt.OriginalSource, MessageBucket.DeadLetter,
            1, attempt.OriginalSequenceNumber, token);
        token.ThrowIfCancellationRequested();
        if (generation != lookupGeneration || !ReferenceEquals(session, currentSession)) throw new OperationCanceledException();
        var original = messages.FirstOrDefault(message => message.SequenceNumber == attempt.OriginalSequenceNumber);
        if (original is null) return null;
        var delivery = new MessageDelivery(new(lookupGeneration, attempt.OriginalSource,
            MessageBucket.DeadLetter, original.SequenceNumber), original);
        return ReplayLineage.Fingerprint(delivery) == attempt.OriginalFingerprint ? delivery : null;
    }

    private async Task<T> WithReplayHistoryGateAsync<T>(Func<CancellationToken, Task<T>> action, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await StopReplayCleanupAsync();
        try { await mutationGate.WaitAsync(cancellationToken); }
        catch { StartReplayCleanup(); throw; }
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        operation.CancelAfter(TimeSpan.FromSeconds(preferences.SearchTimeBudgetSeconds + 30));
        mutationCancellation = operation;
        try
        {
            if (session is null || Volatile.Read(ref disposeStarted) != 0) throw new InvalidOperationException("Connect before using replay history actions.");
            return await action(operation.Token);
        }
        finally { mutationCancellation = null; mutationGate.Release(); StartReplayCleanup(); }
    }

    private async Task SaveReplayHistoryAsync(Func<ReplayAttempt, ReplayAttempt> update, CancellationToken token,
        bool preserveSessionFactOnFailure = false)
    {
        await saveGate.WaitAsync(token);
        try
        {
            WorkspacePreferences Change(WorkspacePreferences current) => current with { ReplayAttempts = current.ReplayAttempts.Select(update).ToArray() };
            try { await SaveChangeAsync(Change, token); }
            catch when (preserveSessionFactOnFailure)
            {
                preferences = Change(preferences);
                Log("The original-message outcome could not be saved. Verify the original after reopening history.", true);
            }
        }
        finally { saveGate.Release(); OnPropertyChanged(nameof(CurrentReplayHistory)); }
    }
}
