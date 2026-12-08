using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using ServiceBusWorkbench.Core.Investigation;
using ServiceBusWorkbench.Core.ServiceBus;

namespace ServiceBusWorkbench.Presentation.Investigation;

/// <summary>What the window does for the message actions: the confirmation dialogs and its closing state.</summary>
public interface IMessageActionsHost
{
    /// <summary>Asks for the typed delete confirmation; returns the deliveries to delete, or <c>null</c> when cancelled.</summary>
    IReadOnlyList<MessageDelivery>? ConfirmDelete(IReadOnlyList<MessageDelivery> targets);

    /// <summary>Shows the replay review; returns the reviewed message ID of each candidate, or <c>null</c> when cancelled.</summary>
    IReadOnlyList<string>? ReviewReplays(IReadOnlyList<PreparedReplay> candidates);

    /// <summary>The window has finished closing.</summary>
    bool IsClosing { get; }

    /// <summary>The window is asking to close and waits for drafts and saves.</summary>
    bool IsClosePending { get; }

    void ShowReplayHistory();
}

/// <summary>The Delete and Replay actions on the message surface: what each button shows and the delete and replay runs.</summary>
public sealed class MessageActionsViewModel : ObservableObject
{
    private readonly InvestigationWorkspace workspace;
    private readonly IMessageActionsHost host;
    private readonly TimeProvider timeProvider;
    private readonly Func<TimeSpan, CancellationToken, Task> wait;
    private CancellationTokenSource? deleteCancellation;
    private DeleteBanner? deleteBanner;
    private CancellationTokenSource? lockTimer;
    private DeleteScope? summaryScope;
    private bool isReplayPending;
    private CancellationTokenSource? batchStop;
    private int batchDone, batchSent, batchTotal;

    /// <param name="wait">Waits for a time span; tests pass one they complete themselves.</param>
    public MessageActionsViewModel(InvestigationWorkspace workspace, IMessageActionsHost host, TimeProvider? timeProvider = null,
        Func<TimeSpan, CancellationToken, Task>? wait = null)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        ArgumentNullException.ThrowIfNull(host);
        this.workspace = workspace;
        this.host = host;
        this.timeProvider = timeProvider ?? TimeProvider.System;
        this.wait = wait ?? ((span, token) => Task.Delay(span, this.timeProvider, token));
        workspace.PropertyChanged += ScopeChanged;
        workspace.Browse.PropertyChanged += ScopeChanged;
        workspace.Search.PropertyChanged += SearchChanged;
    }

    public bool IsDeletePending => deleteCancellation is not null;

    /// <summary>The progress banner of the running delete, or the summary of the last one until it is closed.</summary>
    public DeleteBanner? DeleteBanner
    {
        get => deleteBanner;
        private set
        {
            if (!SetProperty(ref deleteBanner, value)) return;
            // A lock timer belongs to the summary it was started for.
            lockTimer?.Cancel();
            lockTimer = null;
        }
    }

    // A summary describes the list it was shown over; another list or profile closes it.
    private void ScopeChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (DeleteBanner?.Kind == DeleteBannerKind.Finished && CurrentScope() != summaryScope) DeleteBanner = null;
        if (e.PropertyName == nameof(MessageBrowseWorkflow.ListCheck))
        {
            OnPropertyChanged(nameof(Delete));
            OnPropertyChanged(nameof(Replay));
        }
    }

    // Delete and Replay wait for a check of the browsed list only, not while a search shows its results.
    private void SearchChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(MessageSearchWorkflow.IsActive) || workspace.Browse.ListCheck is null) return;
        OnPropertyChanged(nameof(Delete));
        OnPropertyChanged(nameof(Replay));
    }

    /// <summary>Why Delete and Replay wait (List check 1, #5): a listed message may already be gone or handled.</summary>
    public const string WaitsForListCheck = "Available when the list check finishes";

    /// <summary>Why Replay is disabled while nothing is checked: like Delete, it acts on the checked messages (DEC-090).</summary>
    public const string CheckToReplay = "Check the dead-letter messages to replay.";

    private bool WaitsForCheck => workspace.Browse.ListCheck is not null && !workspace.Search.IsActive;

    private static string StartedWhileConfirming(string done, string action) =>
        $"A list check started while you confirmed, so nothing was {done}. {action} again when it finishes.";

    /// <summary>Replaying a message no longer on the broker would send a copy of one already handled.</summary>
    public const string GoneFromBroker = "A checked message is no longer on the broker. Uncheck it to replay the others.";

    private DeleteScope CurrentScope() =>
        new(workspace.SelectedProfile.Id, workspace.Browse.SelectedEntity?.Path, workspace.Browse.IsDeadLetter);

    private sealed record DeleteScope(string ProfileId, string? EntityPath, bool DeadLetter);

    public void CloseDeleteBanner()
    {
        if (DeleteBanner?.Kind == DeleteBannerKind.Finished) DeleteBanner = null;
    }

    public bool IsReplayPending
    {
        get => isReplayPending;
        private set => SetProperty(ref isReplayPending, value);
    }

    /// <summary>The Delete button for the checked messages; while a delete runs it cancels the delete.</summary>
    public MessageActionState Delete
    {
        get
        {
            var selection = CurrentDeleteSelection();
            if (deleteCancellation is { } pending)
                return new("Cancel delete", !pending.IsCancellationRequested,
                    "Stop acquiring further deliveries. Already confirmed deletions remain deleted.");
            string label = selection.Targets.Count > 1 ? $"Delete ({selection.Targets.Count})" : "Delete";
            if (WaitsForCheck) return new(label, false, WaitsForListCheck);
            return new(label, !IsReplayPending && selection.CanDelete,
                selection.Problem ?? "Delete checked dead-letter messages after typed confirmation.");
        }
    }

    /// <summary>
    /// The Replay button and the replay notice for the focused or checked dead-letter messages; while a batch sends it
    /// stops the batch.
    /// </summary>
    public ReplayActionState Replay
    {
        get
        {
            if (batchStop is { } stop)
                return new(true, $"Stop replay ({batchDone} of {batchTotal})", !stop.IsCancellationRequested, null, false, IsStop: true);
            var selection = CurrentReplaySelection();
            bool visible = workspace.Surface.FocusedMessage?.IsDeadLetter == true
                || selection.Targets.Any(delivery => delivery.Identity.Bucket == MessageBucket.DeadLetter);
            string label = IsReplayPending ? "Replaying…" : workspace.Inspector.IsDirty ? "Edit and Replay"
                : selection.Targets.Count > 1 ? $"Replay ({selection.Targets.Count})" : "Replay";
            return new(visible, label, !IsReplayPending && !IsDeletePending && selection.CanReplay && !WaitsForCheck,
                selection.Problem, visible && (workspace.Inspector.IsDirty || selection.Problem is not null),
                ToolTip: WaitsForCheck ? WaitsForListCheck : selection.Targets.Count == 0 ? CheckToReplay : null);
        }
    }

    /// <summary>Deletes the checked dead-letter messages after confirmation, or cancels the delete that is running.</summary>
    public async Task DeleteAsync()
    {
        if (deleteCancellation is not null)
        {
            deleteCancellation.Cancel();
            OnPropertyChanged(nameof(Delete));
            return;
        }
        if (IsReplayPending || WaitsForCheck) return;
        var selection = CurrentDeleteSelection();
        if (!selection.CanDelete) return;
        string profileId = workspace.SelectedProfile.Id;
        long generation = workspace.ConnectionGeneration;
        var confirmed = host.ConfirmDelete(selection.Targets);
        if (confirmed is null || host.IsClosing || host.IsClosePending
            || workspace.SelectedProfile.Id != profileId || workspace.ConnectionGeneration != generation) return;
        if (WaitsForCheck)
        {
            workspace.Log(StartedWhileConfirming("deleted", "Delete"), true);
            return;
        }
        using var cancellation = new CancellationTokenSource();
        SetDeleteCancellation(cancellation);
        bool deletedAny = false;
        long started = timeProvider.GetTimestamp();
        var byIdentity = confirmed.ToDictionary(delivery => delivery.Identity);
        DeleteBanner = DeleteBanner.Running(new(0, confirmed.Count, 1, null));
        // Created here so its reports arrive on the caller's thread; a report that arrives after the delete ended is dropped.
        var reportGate = new object();
        bool ended = false;
        var window = SynchronizationContext.Current;
        var forgetting = new List<MessageDelivery>();
        void Forget(IReadOnlyList<MessageDelivery> deleted)
        {
            if (workspace.SelectedProfile.Id == profileId) workspace.ForgetDeleted(deleted);
        }
        void ForgetQueued()
        {
            var deleted = forgetting.ToArray();
            forgetting.Clear();
            Forget(deleted);
        }
        var progress = new Progress<DlqDeleteProgress>(report =>
        {
            lock (reportGate)
            {
                if (ended) return;
                DeleteBanner = DeleteBanner.Running(report);
            }
            if (report.JustDeleted is not { } deleted) return;
            if (window is null) { Forget([byIdentity[deleted]]); return; }
            // Deletions reported while the window was busy leave the list in one update, not one full update each.
            forgetting.Add(byIdentity[deleted]);
            if (forgetting.Count == 1) window.Post(_ => ForgetQueued(), null);
        });
        void End(DeleteBanner? banner)
        {
            lock (reportGate) { ended = true; DeleteBanner = banner; }
            if (banner is not null) summaryScope = CurrentScope();
        }
        try
        {
            var result = await workspace.DeleteAsync(confirmed, cancellation.Token, progress);
            // Confirmed deletions are facts even when a disconnect or profile switch stopped the delete; the summary
            // only shows over the profile they were made in.
            bool sameSession = workspace.SelectedProfile.Id == profileId && workspace.ConnectionGeneration == generation;
            LogDeletion(result);
            deletedAny = result.Deletion.Outcomes.Any(outcome => outcome.Status == DlqDeleteStatus.Confirmed);
            End(workspace.SelectedProfile.Id != profileId ? null : DeleteBanner.Finished(result.Deletion,
                timeProvider.GetElapsedTime(started), stopped: cancellation.IsCancellationRequested || !sameSession));
        }
        catch (OperationCanceledException) { End(null); }
        catch (Exception)
        {
            End(null);
            if (workspace.SelectedProfile.Id == profileId && workspace.ConnectionGeneration == generation)
                workspace.Log("Delete could not complete. Inspect the DLQ before retrying; no additional deletion is assumed.", true);
        }
        finally
        {
            SetDeleteCancellation(null);
        }
        // The minute starts when the summary appears (DEC-076), not after the list was read again.
        if (DeleteBanner is { Warning: not null } locked) _ = CloseWhenLocksExpireAsync(locked, generation);
        if (deletedAny && !host.IsClosing) await workspace.RefreshAfterDeleteAsync(generation);
    }

    // Locks the delete could not release expire by themselves; then the summary closes and the list shows the result.
    private async Task CloseWhenLocksExpireAsync(DeleteBanner summary, long generation)
    {
        var timer = new CancellationTokenSource();
        lockTimer = timer;
        try
        {
            await wait(DeleteBanner.LockExpiry, timer.Token);
            if (!ReferenceEquals(DeleteBanner, summary) || host.IsClosing) return;
            DeleteBanner = null;
            await workspace.RefreshAfterDeleteAsync(generation);
        }
        catch (Exception exception) when (exception is OperationCanceledException or InvalidOperationException) { }
    }

    /// <summary>
    /// Replays the focused or checked dead-letter messages after review, one at a time while the session lasts. While a
    /// batch sends, it stops the batch instead: the message being sent finishes and no more are sent.
    /// </summary>
    public async Task ReplayAsync()
    {
        if (batchStop is { } stop)
        {
            stop.Cancel();
            OnPropertyChanged(nameof(Replay));
            return;
        }
        if (IsReplayPending || IsDeletePending || WaitsForCheck) return;
        var selection = CurrentReplaySelection();
        if (!selection.CanReplay) return;
        string profileId = workspace.SelectedProfile.Id;
        long generation = workspace.ConnectionGeneration;
        int confirmed = 0, uncertain = 0, notSent = 0, attempted = 0;
        bool outcomesSaved = true;
        bool currentSession() => workspace.SelectedProfile.Id == profileId && workspace.ConnectionGeneration == generation;
        IsReplayPending = true;
        try
        {
            IReadOnlyList<PreparedReplay> candidates;
            // A message that cannot be replayed, such as one without a message ID, says why.
            try { candidates = workspace.PrepareReplays(selection.Targets, selection.EditedBody); }
            catch (ArgumentException exception)
            {
                if (currentSession()) workspace.Log($"Replay review could not be prepared: {exception.Message}", true);
                return;
            }
            var reviewedIds = host.ReviewReplays(candidates);
            if (reviewedIds is null) return;
            if (WaitsForCheck)
            {
                if (currentSession()) workspace.Log(StartedWhileConfirming("sent", "Replay"), true);
                return;
            }
            if (candidates.Count > 1) StartBatch(candidates.Count);
            outcomesSaved = await workspace.SendReplaysAsync(candidates, reviewedIds,
                () => batchStop?.IsCancellationRequested == true
                    || host.IsClosing || host.IsClosePending || !currentSession() || !workspace.IsConnected,
                report =>
                {
                    attempted++;
                    if (!currentSession()) return;
                    var delivery = candidates[report.Index].Delivery;
                    if (report.Outcome is not { } outcome)
                    {
                        notSent++;
                        LogReplay($"Replay of {delivery.Message.MessageId} was not sent: its reservation could not be saved or the delivery is no longer current.", sent: false);
                        return;
                    }
                    if (outcome.Status == ReplaySendStatus.Confirmed) confirmed++;
                    else if (outcome.Status == ReplaySendStatus.Uncertain) uncertain++;
                    else notSent++;
                    string result = outcome.Status switch
                    {
                        ReplaySendStatus.Confirmed => "sent; original DLQ message retained",
                        ReplaySendStatus.Uncertain => "send outcome uncertain; inspect before manually retrying",
                        _ => "not sent; reserved attempt retained"
                    };
                    LogReplay($"Replay {outcome.Reservation.MessageId}: {result}.", sent: outcome.Status == ReplaySendStatus.Confirmed);
                    if (outcome.Status == ReplaySendStatus.Confirmed && selection.EditedBody is not null)
                        workspace.Inspector.DiscardReplayedDraft(delivery.Identity, selection.EditedBody);
                });
        }
        catch (Exception)
        {
            if (currentSession()) workspace.Log("Replay review could not be prepared. Refresh and select current DLQ messages.", true);
        }
        finally
        {
            EndBatch();
            if (currentSession() && !host.IsClosing && selection.Targets.Count > 1)
                workspace.Log($"Replay batch: {confirmed} sent, {uncertain} uncertain, {notSent} not sent, {selection.Targets.Count - attempted} canceled.",
                    uncertain > 0 || notSent > 0 || !outcomesSaved,
                    statusSummary: outcomesSaved ? null : InvestigationWorkspace.OutcomeNotSaved);
            IsReplayPending = false;
            if (attempted > 0 && currentSession() && !host.IsClosing) host.ShowReplayHistory();
        }
    }

    private void StartBatch(int total)
    {
        batchStop = new CancellationTokenSource();
        (batchDone, batchSent, batchTotal) = (0, 0, total);
        workspace.Log($"Replaying {total} messages.", statusSummary: BatchProgress);
        OnPropertyChanged(nameof(Replay));
    }

    private string BatchProgress => $"Replay {batchSent} of {batchTotal} sent; stop to keep the rest unsent.";

    // Logs one replay result, as a warning unless it was sent. In a batch it also counts it: the button shows how many
    // are done, the status line how many were actually sent.
    private void LogReplay(string message, bool sent)
    {
        if (batchStop is null)
        {
            workspace.Log(message, !sent);
            return;
        }
        batchDone++;
        if (sent) batchSent++;
        workspace.Log(message, !sent, statusSummary: BatchProgress);
        OnPropertyChanged(nameof(Replay));
    }

    private void EndBatch()
    {
        if (batchStop is null) return;
        batchStop.Dispose();
        batchStop = null;
        OnPropertyChanged(nameof(Replay));
    }

    private DeleteSelectionState CurrentDeleteSelection() =>
        DeleteSelection.Evaluate(workspace.IsConnected, workspace.Surface.Messages);

    private ReplaySelectionState CurrentReplaySelection()
    {
        var selection = ReplaySelection.Evaluate(workspace.IsConnected, workspace.Surface.Messages,
            workspace.Surface.FocusedMessage, workspace.Inspector);
        return selection.Problem is null && selection.Targets.Any(target => workspace.Browse.IsGone(target.Identity))
            ? selection with { Problem = GoneFromBroker } : selection;
    }

    private void SetDeleteCancellation(CancellationTokenSource? cancellation)
    {
        deleteCancellation = cancellation;
        OnPropertyChanged(nameof(IsDeletePending));
    }

    private void LogDeletion(WorkspaceDeleteResult result)
    {
        workspace.LogAll(result.Deletion.Outcomes.Select(outcome =>
        {
            string description = outcome.Status switch
            {
                DlqDeleteStatus.Confirmed => "deleted",
                DlqDeleteStatus.Uncertain => "outcome uncertain; retained in view until verified",
                DlqDeleteStatus.Unavailable => "could not acquire and verify; retained in view",
                _ => "not attempted; retained in view"
            };
            var source = outcome.Identity.Source;
            string path = source.TopicName is null ? source.Name : $"{source.TopicName}/{source.Name}";
            return ($"DLQ {path} / sequence {outcome.Identity.SequenceNumber}: {description}.", outcome.Status != DlqDeleteStatus.Confirmed);
        }));
        int confirmed = result.Deletion.Outcomes.Count(outcome => outcome.Status == DlqDeleteStatus.Confirmed);
        workspace.Log($"Delete: {confirmed} confirmed, {result.Deletion.Outcomes.Count - confirmed} not confirmed.", confirmed != result.Deletion.Outcomes.Count);
        if (result.Deletion.ScanLimitReached) workspace.Log("Delete scan reached its limit. Unconfirmed deliveries were not removed from the view by this operation.", true);
        if (result.Deletion.CleanupIncomplete) workspace.Log(DeleteBanner.LockWarning, true);
        if (result.CleanupPersistenceFailed) workspace.Log("Deletion is confirmed, but replay-counter cleanup could not be saved. It remains pending in this session.", true);
    }
}

/// <summary>A message action button: its label, whether it can be used, and its tooltip.</summary>
public sealed record MessageActionState(string Label, bool IsEnabled, string ToolTip);

/// <summary>
/// The Replay button and its notice: shown for dead-letter messages, with the reason replay is blocked and whether the
/// replay actions row (edit notice and Discard) shows.
/// </summary>
/// <param name="ToolTip">Why Replay waits, when it does; otherwise the button's usual explanation applies.</param>
public sealed record ReplayActionState(bool IsVisible, string Label, bool IsEnabled, string? Problem, bool ShowsActions,
    bool IsStop = false, string? ToolTip = null);
