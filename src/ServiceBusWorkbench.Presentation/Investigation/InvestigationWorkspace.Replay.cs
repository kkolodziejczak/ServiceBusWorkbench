using ServiceBusWorkbench.Core.Connection;
using ServiceBusWorkbench.Core.Investigation;
using ServiceBusWorkbench.Core.ServiceBus;

namespace ServiceBusWorkbench.Presentation.Investigation;

public sealed record ReplayCopyOutcome(ReplayReservation Reservation, ReplaySendStatus Status, bool HistoryPersistenceFailed = false);

public sealed partial class InvestigationWorkspace
{
    private readonly SemaphoreSlim mutationGate = new(1, 1);
    private CancellationTokenSource? mutationCancellation;

    public PreparedReplay PrepareReplay(MessageDelivery delivery, string? editedBody = null) =>
        PrepareReplays([delivery], editedBody).Single();

    public IReadOnlyList<PreparedReplay> PrepareReplays(IReadOnlyList<MessageDelivery> deliveries, string? editedBody = null)
    {
        if (deliveries.Count > 1 && editedBody is not null)
            throw new ArgumentException("A body draft applies to one message only.");
        var families = preferences.ReplayFamilies.TryGetValue(SelectedProfile.Id, out var saved) ? saved.ToList() : [];
        var result = new List<PreparedReplay>();
        foreach (var delivery in deliveries)
        {
            RequireCurrentReplay(delivery);
            var reservation = ReplayLineage.Reserve(delivery, families, newReplayId);
            // Freeze payload bytes and metadata at review time, rather than rereading an editor on send.
            var original = delivery.Message;
            var snapshot = original with
            {
                RawBody = new BinaryData((original.RawBody ?? BinaryData.FromString(original.Body)).ToArray()),
                SystemProperties = new System.Collections.ObjectModel.ReadOnlyDictionary<string, object?>(original.SystemProperties.ToDictionary()),
                ApplicationProperties = new System.Collections.ObjectModel.ReadOnlyDictionary<string, object?>(original.ApplicationProperties.ToDictionary())
            };
            result.Add(new(SelectedProfile.Id, ReplayNamespace.Fingerprint(SelectedProfile.Connection),
                new(delivery.Identity, snapshot), reservation, editedBody));
            families.RemoveAll(family => family.FamilyId == reservation.Family.FamilyId);
            families.Add(reservation.Family);
        }
        return result;
    }

    private void RequireCurrentReplay(MessageDelivery delivery)
    {
        if (session is null || generation != delivery.Identity.ConnectionGeneration || Volatile.Read(ref disposeStarted) != 0)
            throw new InvalidOperationException("Reconnect and select a current DLQ delivery before replaying.");
    }

    public Task<ReplayCopyOutcome> ReplayAsync(MessageDelivery delivery, string? editedBody = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var prepared = PrepareReplay(delivery, editedBody);
        return SendReplayAsync(prepared, prepared.Reservation.MessageId, cancellationToken);
    }

    public async Task<ReplayCopyOutcome> SendReplayAsync(PreparedReplay prepared, string reviewedMessageId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(prepared);
        ReplaySendReport? report = null;
        bool persisted = await SendReplaysAsync([prepared], [reviewedMessageId], () => false, sent => report = sent, cancellationToken);
        if (report?.Failure is { } failure) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        if (report?.Outcome is not { } outcome)
            throw new OperationCanceledException("The replay was not sent: the workspace closed before it could start.");
        return outcome with { HistoryPersistenceFailed = !persisted };
    }

    /// <summary>How many reviewed replays are reserved, and later recorded, with one save.</summary>
    public const int ReplayChunkSize = 20;

    /// <summary>
    /// Sends reviewed replays in order through one sender. Each chunk's reservations are saved together before any of
    /// them is sent, and their outcomes together afterwards, so a crash leaves at most one chunk uncertain.
    /// <paramref name="shouldStop"/> is asked before each send; the reserved rest of the chunk is then recorded as not
    /// sent. <paramref name="report"/> hears each replay that could not be reserved, and each attempted replay right
    /// after its send, before its outcome is saved. Returns <c>false</c> when an outcome could not be saved.
    /// </summary>
    public async Task<bool> SendReplaysAsync(IReadOnlyList<PreparedReplay> candidates, IReadOnlyList<string> reviewedIds,
        Func<bool> shouldStop, Action<ReplaySendReport> report, CancellationToken cancellationToken = default)
    {
        if (candidates.Count != reviewedIds.Count) throw new ArgumentException("Every replay needs its reviewed message ID.");
        cancellationToken.ThrowIfCancellationRequested();
        Interlocked.Increment(ref replayBatches);
        var run = new ReplayRun(shouldStop, report);
        try
        {
            await StopReplayCleanupAsync();
            // A failed outcome save stops the batch, so no more than one chunk is ever left uncertain.
            for (int start = 0; start < candidates.Count && run.Persisted && !shouldStop(); start += ReplayChunkSize)
            {
                await mutationGate.WaitAsync(cancellationToken);
                // Disconnecting or closing cancels this, from the reservation wait to the last send of the chunk.
                using var chunk = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                mutationCancellation = chunk;
                try
                {
                    if (shouldStop() || IsShuttingDown) break;
                    var reserved = await ReserveReplaysAsync(candidates, reviewedIds, start, run, chunk.Token);
                    if (reserved.Count == 0) continue;
                    OnPropertyChanged(nameof(CurrentReplayHistory));
                    var outcomes = new List<ReplayAttempt>(reserved.Count);
                    foreach (var replay in reserved) outcomes.Add(await SendReservedReplayAsync(replay, run, chunk.Token));
                    run.Persisted &= await SaveReplayOutcomesAsync(outcomes);
                }
                // Disconnecting or closing while the chunk waited to reserve: nothing was sent, so nothing failed.
                catch (OperationCanceledException) when (chunk.IsCancellationRequested && !cancellationToken.IsCancellationRequested) { break; }
                finally { mutationCancellation = null; mutationGate.Release(); }
            }
            return run.Persisted;
        }
        finally
        {
            if (run.Sender is not null)
            {
                try { await run.Sender.DisposeAsync(); }
                catch (Exception) { }
            }
            Interlocked.Decrement(ref replayBatches);
            StartReplayCleanup();
            // Announced again without the mutation gate, so history actions that were unavailable return.
            OnPropertyChanged(nameof(CurrentReplayHistory));
        }
    }

    // Replay cleanup stays paused while a batch runs, even when another history action ends in between its chunks.
    private int replayBatches;

    private sealed class ReplayRun(Func<bool> shouldStop, Action<ReplaySendReport> report)
    {
        public Func<bool> ShouldStop { get; } = shouldStop;
        public Action<ReplaySendReport> Report { get; } = report;
        public IReplayCopySender? Sender { get; set; }
        public bool Persisted { get; set; } = true;
    }

    private sealed record ReservedReplay(int Index, MessageDelivery Delivery, ReplayReservation Reservation,
        ReplayAttempt Attempt, Azure.Messaging.ServiceBus.ServiceBusMessage Message, ConnectionProfile Profile, long Generation);

    // Checks each replay of the chunk is still current and saves all their reservations in one save. A replay that is
    // not current, or a failed save, is reported as a failure and not sent.
    private async Task<List<ReservedReplay>> ReserveReplaysAsync(IReadOnlyList<PreparedReplay> candidates,
        IReadOnlyList<string> reviewedIds, int start, ReplayRun run, CancellationToken cancellationToken)
    {
        var reserved = new List<ReservedReplay>();
        var profile = SelectedProfile;
        long replayGeneration = generation;
        await saveGate.WaitAsync(cancellationToken);
        try
        {
            // Stop may have been pressed while this chunk waited for the gates; nothing is reserved then.
            if (run.ShouldStop()) return reserved;
            var families = (preferences.ReplayFamilies.TryGetValue(profile.Id, out var saved) ? saved : []).ToList();
            for (int index = start; index < Math.Min(start + ReplayChunkSize, candidates.Count); index++)
            {
                try
                {
                    if (reserved.Any(replay => replay.Attempt.AttemptId == candidates[index].AttemptId))
                        throw new InvalidOperationException("This replay review is no longer current. Review the message again.");
                    if (reserved.Any(replay => replay.Reservation.MessageId == reviewedIds[index]))
                        throw new ArgumentException(ReplayIdInUse);
                    reserved.Add(Reserve(candidates[index], reviewedIds[index], index, profile, replayGeneration, families));
                }
                catch (Exception exception) { run.Report(new(index, null, exception)); }
            }
            if (reserved.Count == 0) return reserved;
            var reservedFamilies = families.ToArray();
            var attempts = reserved.Select(replay => replay.Attempt).ToArray();
            try
            {
                await SaveChangeAsync(current =>
                {
                    var updatedFamilies = current.ReplayFamilies.ToDictionary(pair => pair.Key, pair => pair.Value);
                    updatedFamilies[profile.Id] = reservedFamilies;
                    return current with { ReplayFamilies = updatedFamilies, ReplayAttempts = current.ReplayAttempts.Concat(attempts).ToArray() };
                }, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception exception)
            {
                foreach (var replay in reserved) run.Report(new(replay.Index, null, exception));
                return [];
            }
            return reserved;
        }
        finally { saveGate.Release(); }
    }

    private ReservedReplay Reserve(PreparedReplay prepared, string reviewedMessageId, int index, InvestigationProfile profile,
        long replayGeneration, List<ReplayFamilyState> families)
    {
        ArgumentNullException.ThrowIfNull(prepared);
        if (ReplayAttempt.MessageIdProblem(reviewedMessageId) is { } problem) throw new ArgumentException(problem);
        var delivery = prepared.Delivery;
        RequireCurrentReplay(delivery);
        if (session is null || generation != replayGeneration) throw new OperationCanceledException();
        var reservation = prepared.Reservation with { MessageId = reviewedMessageId };
        if (profile.Id != prepared.ProfileId || ReplayNamespace.Fingerprint(profile.Connection) != prepared.NamespaceFingerprint
            || ReplayLineage.Fingerprint(delivery) != prepared.OriginalFingerprint
            || preferences.ReplayAttempts.Any(item => item.AttemptId == prepared.AttemptId)
            || ReplayLineage.Reserve(delivery, families).Family != reservation.Family)
            throw new InvalidOperationException("This replay review is no longer current. Review the message again.");
        if (reviewedMessageId == delivery.Message.MessageId || ReplayIdsInUse.Contains(reviewedMessageId))
            throw new ArgumentException(ReplayIdInUse);
        var message = ReplayLineage.CreateMessage(delivery, reservation, prepared.EditedBody);
        families.RemoveAll(family => family.FamilyId == reservation.Family.FamilyId);
        families.Add(reservation.Family);
        var attempt = new ReplayAttempt(prepared.AttemptId, profile.Id, prepared.NamespaceFingerprint, reservation,
            delivery.Identity.Source, delivery.Identity.SequenceNumber, prepared.OriginalFingerprint,
            delivery.Message.MessageId, clock.GetUtcNow(), ReplaySendStatus.Uncertain);
        return new(index, delivery, reservation, attempt, message, profile.Connection, replayGeneration);
    }

    private const string ReplayIdInUse = "This message ID belongs to the original or to another replay. Review the message again with a new ID.";

    // Sends one reserved replay unless the run stops first, and returns its outcome to save.
    private async Task<ReplayAttempt> SendReservedReplayAsync(ReservedReplay replay, ReplayRun run, CancellationToken cancellationToken)
    {
        var status = ReplaySendStatus.NotSent;
        var sendFailure = ReplaySendFailure.Cancelled;
        if (run.ShouldStop()) return Outcome();
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        operation.CancelAfter(TimeSpan.FromSeconds(30));
        bool sendStarted = false;
        bool Current() => !operation.IsCancellationRequested && !IsShuttingDown
            && session is not null && generation == replay.Generation;
        try
        {
            if (Current())
            {
                run.Sender ??= createReplaySender(replay.Profile);
                if (Current())
                {
                    sendStarted = true;
                    await run.Sender.SendAsync(ReplayLineage.Destination(replay.Delivery.Identity.Source), replay.Message, operation.Token);
                    status = ReplaySendStatus.Confirmed;
                    sendFailure = ReplaySendFailure.None;
                }
            }
        }
        catch (Exception exception)
        {
            status = sendStarted ? ReplaySendStatus.Uncertain : ReplaySendStatus.NotSent;
            sendFailure = ReplaySendDiagnostics.Classify(exception);
            await DropSenderAsync(run);
        }
        run.Report(new(replay.Index, new(replay.Reservation, status), null));
        return Outcome();

        ReplayAttempt Outcome() => replay.Attempt with { SendStatus = status, SendFailure = sendFailure,
            SentAtUtc = status == ReplaySendStatus.Confirmed ? clock.GetUtcNow() : null };
    }

    // A failed send may leave the connection broken, so the next send starts a fresh sender.
    private static async Task DropSenderAsync(ReplayRun run)
    {
        if (run.Sender is not { } sender) return;
        run.Sender = null;
        try { await sender.DisposeAsync(); }
        catch (Exception) { }
    }
}

/// <summary>One replay of a run: its outcome after the send, or why it was not sent before it could start.</summary>
public sealed record ReplaySendReport(int Index, ReplayCopyOutcome? Outcome, Exception? Failure);
