using ServiceBusWorkbench.Core.Investigation;
using ServiceBusWorkbench.Core.ServiceBus;

namespace ServiceBusWorkbench.Presentation.Investigation;

public sealed record PreparedReplayCleanup(ReplayAttempt Attempt, MessageDelivery Original);

/// <summary>How far a replay status check has read, across the destinations it covers.</summary>
public sealed record ReplayStatusCheck(int ScannedDeliveries, int SourceCount, bool IsRunning);

public sealed partial class InvestigationWorkspace
{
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

    /// <summary>
    /// The status check that is running, or that stopped at its limits while the next press can still continue it for the
    /// replays in history: new replays, an emptied history or a reconnect end the paused notice.
    /// </summary>
    public ReplayStatusCheck? StatusCheck => statusCheck is { } check && check.Generation == generation
        && (check.Check.IsRunning || CanContinueStatusCheck()) ? check.Check : null;

    private bool CanContinueStatusCheck()
    {
        var targets = StatusTargets(CurrentReplayHistory);
        return targets.Length > 0 && statusScan?.CanContinue(targets, generation) == true;
    }

    private void ShowStatusCheck(ReplayStatusCheck? check, long checkGeneration)
    {
        statusCheck = check is null ? null : (check, checkGeneration);
        OnPropertyChanged(nameof(StatusCheck));
    }

    // What a check reads: each sent replay's message ID in its destination.
    private static (string MessageId, EntityAddress Destination)[] StatusTargets(IEnumerable<ReplayAttempt> attempts) => attempts
        .Where(attempt => attempt.SendStatus != ReplaySendStatus.NotSent)
        .Select(attempt => (attempt.Reservation.MessageId, ReplayLineage.Destination(attempt.OriginalSource))).Distinct().ToArray();

    // Each press continues the last check while it covers the same replays in the same destinations on the same
    // connection (DEC-071).
    private async Task ObserveReplayAttemptsAsync(IReadOnlyList<ReplayAttempt> attempts, CancellationToken token)
    {
        var currentSession = session ?? throw new InvalidOperationException("Connect before checking replay status.");
        long observedGeneration = generation;
        var targets = StatusTargets(attempts);
        if (targets.Length == 0) return;
        if (statusScan is null || !statusScan.CanContinue(targets, observedGeneration))
            statusScan = new ReplayStatusScan(currentSession.Browser, currentSession.Messages, targets, observedGeneration, clock);
        var scan = statusScan;
        ShowStatusCheck(new(scan.ScannedDeliveries, scan.SourceCount, true), observedGeneration);
        var context = SynchronizationContext.Current;
        ReplayObservationBatch observation;
        try
        {
            observation = await scan.ContinueAsync(preferences.SearchDeliveryBudget,
                TimeSpan.FromSeconds(preferences.SearchTimeBudgetSeconds),
                new ReportNow<int>(read => OnContext(context, () =>
                {
                    if (statusCheck?.Check.IsRunning == true) ShowStatusCheck(new(read, scan.SourceCount, true), observedGeneration);
                })), token);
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
                ? existing.Observed(result) : existing, CancellationToken.None);
    }

    // Progress arrives on the scan's pool threads; like Progress<T>, it is handed to the context the check started on, so
    // views bound to StatusCheck hear it on the UI thread.
    private static void OnContext(SynchronizationContext? context, Action action)
    {
        if (context is null || SynchronizationContext.Current == context) action();
        else context.Post(_ => action(), null);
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
