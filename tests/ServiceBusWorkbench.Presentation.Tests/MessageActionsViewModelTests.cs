using Azure.Messaging.ServiceBus;
using ServiceBusWorkbench.Core.Investigation;
using ServiceBusWorkbench.Presentation.Investigation;

namespace ServiceBusWorkbench.Presentation.Tests;

public sealed class MessageActionsViewModelTests
{
    [Fact]
    public async Task Requires_a_workspace_and_a_host()
    {
        await using var fixture = await WorkspaceFixture.OpenAsync();
        Assert.Equal("workspace", Assert.Throws<ArgumentNullException>(() => new MessageActionsViewModel(null!, new Host())).ParamName);
        Assert.Equal("host", Assert.Throws<ArgumentNullException>(() => new MessageActionsViewModel(fixture.Workspace, null!)).ParamName);
    }

    [Fact]
    public async Task Delete_counts_checked_dead_letter_messages_and_explains_why_it_is_unavailable()
    {
        await using var fixture = await WorkspaceFixture.OpenAsync();
        var actions = new MessageActionsViewModel(fixture.Workspace, new Host());

        Assert.Equal(new MessageActionState("Delete", false, "Check dead-letter messages to delete."), actions.Delete);
        fixture.Check(0);
        Assert.Equal(new MessageActionState("Delete", true, "Delete checked dead-letter messages after typed confirmation."), actions.Delete);
        fixture.Check(1);
        Assert.Equal(new MessageActionState("Delete (2)", true, "Delete checked dead-letter messages after typed confirmation."), actions.Delete);

        await fixture.Workspace.DisconnectAsync();

        Assert.Equal(new MessageActionState("Delete", false, "Connect before deleting dead-letter messages."), actions.Delete);
    }

    [Fact]
    public async Task Delete_and_Replay_wait_while_the_list_is_checked_for_removed_messages()
    {
        await using var fixture = await WorkspaceFixture.OpenAsync();
        var host = new Host();
        var actions = new MessageActionsViewModel(fixture.Workspace, host);
        var changed = new List<string?>();
        actions.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        fixture.Check(0, 1);
        var held = fixture.Gate();
        int peeks = 0;
        fixture.Peeks.BeforePeek = () => Interlocked.Increment(ref peeks) == 1 ? Task.CompletedTask : held.Task;
        fixture.Peeks.DeadLetters = WorkspaceFixture.BrokerMessages.Skip(1).ToArray();
        fixture.OrdersDeadLetterCount = 2;

        await fixture.Workspace.Browse.RefreshAsync();

        Assert.NotNull(fixture.Workspace.Browse.ListCheck);
        Assert.Contains(nameof(actions.Delete), changed);
        Assert.Contains(nameof(actions.Replay), changed);
        Assert.Equal(new MessageActionState("Delete (2)", false, MessageActionsViewModel.WaitsForListCheck), actions.Delete);
        Assert.False(actions.Replay.IsEnabled);
        Assert.Equal(MessageActionsViewModel.WaitsForListCheck, actions.Replay.ToolTip);
        await actions.DeleteAsync();
        await actions.ReplayAsync();
        Assert.Empty(host.DeleteRequests);
        Assert.Empty(host.ReviewRequests);

        changed.Clear();
        held.SetResult();
        await fixture.Workspace.Browse.CurrentListCheck.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Null(fixture.Workspace.Browse.ListCheck);
        Assert.Contains(nameof(actions.Delete), changed);
        Assert.True(actions.Delete.IsEnabled);
        Assert.Null(actions.Replay.ToolTip);
        // The check found the first checked message gone; replaying it would copy a message already handled.
        Assert.False(actions.Replay.IsEnabled);
        Assert.Equal(MessageActionsViewModel.GoneFromBroker, actions.Replay.Problem);
        fixture.Rows[0].IsSelected = false;
        Assert.True(actions.Replay.IsEnabled);
    }

    [Fact]
    public Task Confirmed_delete_runs_for_the_confirmed_messages_and_logs_each_outcome() => OneThread.RunAsync(async () =>
    {
        await using var fixture = await WorkspaceFixture.OpenAsync();
        var host = new Host();
        var actions = new MessageActionsViewModel(fixture.Workspace, host);
        var pending = new List<bool>();
        actions.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(actions.IsDeletePending)) pending.Add(actions.IsDeletePending); };
        fixture.Check(0, 1);

        await actions.DeleteAsync();

        Assert.Equal([1L, 2L], Assert.Single(host.DeleteRequests).Select(delivery => delivery.Identity.SequenceNumber));
        Assert.Equal([1L, 2L], fixture.Receiver.Completed);
        Assert.Equal([true, false], pending);
        Assert.Contains("DLQ orders / sequence 1: deleted.", fixture.Log);
        Assert.Contains("Delete: 2 confirmed, 0 not confirmed.", fixture.Log);
    });

    [Fact]
    public Task A_delete_ends_with_a_summary_banner_that_can_be_closed() => OneThread.RunAsync(async () =>
    {
        await using var fixture = await WorkspaceFixture.OpenAsync();
        var actions = new MessageActionsViewModel(fixture.Workspace, new Host());
        var shown = new List<DeleteBannerKind?>();
        actions.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(actions.DeleteBanner)) shown.Add(actions.DeleteBanner?.Kind); };
        Assert.Null(actions.DeleteBanner);
        fixture.Check(0, 1);

        await actions.DeleteAsync();

        Assert.Equal(DeleteBannerKind.Running, shown[0]);
        Assert.Equal(DeleteBannerKind.Finished, actions.DeleteBanner!.Kind);
        Assert.StartsWith("Deleted 2 of 2 in 1 round · ", actions.DeleteBanner.Title);
        actions.CloseDeleteBanner();
        Assert.Null(actions.DeleteBanner);
    });

    [Fact]
    public Task Cancelling_the_next_confirmation_keeps_the_last_summary() => OneThread.RunAsync(async () =>
    {
        await using var fixture = await WorkspaceFixture.OpenAsync();
        var host = new Host();
        var actions = new MessageActionsViewModel(fixture.Workspace, host);
        fixture.Check(0);
        await actions.DeleteAsync();
        host.Confirm = _ => null;
        fixture.Check(0);

        await actions.DeleteAsync();

        Assert.StartsWith("Deleted 1 of 1", actions.DeleteBanner!.Title);
    });

    [Fact]
    public Task A_confirmed_delete_reads_the_list_again_so_it_shows_what_the_broker_has_now() => OneThread.RunAsync(async () =>
    {
        await using var fixture = await WorkspaceFixture.OpenAsync();
        var actions = new MessageActionsViewModel(fixture.Workspace, new Host());
        var arrivedLater = Azure.Messaging.ServiceBus.ServiceBusModelFactory.ServiceBusReceivedMessage(
            body: BinaryData.FromString("{}"), messageId: "arrived-later", sequenceNumber: 4);
        fixture.Peeks.DeadLetters = [arrivedLater];
        Assert.False(fixture.Workspace.Surface.CanLoadMore);
        var pendingWhileReading = new List<bool>();
        fixture.Peeks.BeforePeek = () => { pendingWhileReading.Add(actions.IsDeletePending); return Task.CompletedTask; };
        fixture.Check(0, 1, 2);

        await actions.DeleteAsync();

        Assert.Equal(["arrived-later"], fixture.Rows.Select(row => row.Delivery.Message.MessageId));
        Assert.NotEmpty(pendingWhileReading);
        Assert.DoesNotContain(true, pendingWhileReading);
    });

    [Fact]
    public Task A_read_that_started_before_the_delete_is_replaced_by_a_fresh_one() => OneThread.RunAsync(async () =>
    {
        await using var fixture = await WorkspaceFixture.OpenAsync();
        var actions = new MessageActionsViewModel(fixture.Workspace, new Host());
        var hold = fixture.Gate();
        int peeks = 0;
        bool deleted = false, readAfterDelete = false;
        fixture.Receiver.Complete = (_, _) => { deleted = true; return Task.CompletedTask; };
        fixture.Peeks.BeforePeek = () =>
        {
            readAfterDelete |= deleted;
            return Interlocked.Increment(ref peeks) == 1 ? hold.Task : Task.CompletedTask;
        };
        Task earlierRead = fixture.Workspace.RunReadAsync(fixture.Workspace.Browse.RefreshAsync);
        fixture.Peeks.DeadLetters = [Azure.Messaging.ServiceBus.ServiceBusModelFactory.ServiceBusReceivedMessage(
            body: BinaryData.FromString("{}"), messageId: "arrived-later", sequenceNumber: 4)];
        fixture.Check(0, 1, 2);

        await actions.DeleteAsync();

        Assert.True(readAfterDelete, "No broker read started after the delete.");
        Assert.Equal(["arrived-later"], fixture.Rows.Select(row => row.Delivery.Message.MessageId));
        hold.SetResult();
        await earlierRead;
        Assert.Equal(["arrived-later"], fixture.Rows.Select(row => row.Delivery.Message.MessageId));
    });

    [Fact]
    public Task A_delete_that_ends_after_the_window_closed_reads_nothing() => OneThread.RunAsync(async () =>
    {
        await using var fixture = await WorkspaceFixture.OpenAsync();
        var host = new Host();
        var actions = new MessageActionsViewModel(fixture.Workspace, host);
        fixture.Receiver.Complete = (_, _) => { host.IsClosing = true; return Task.CompletedTask; };
        int peeks = fixture.Peeks.Count["orders"];
        fixture.Check(0);

        await actions.DeleteAsync();

        Assert.Equal([1L], fixture.Receiver.Completed);
        Assert.Equal(peeks, fixture.Peeks.Count["orders"]);
    });

    [Fact]
    public Task A_delete_that_confirms_nothing_leaves_the_list_as_it_was() => OneThread.RunAsync(async () =>
    {
        await using var fixture = await WorkspaceFixture.OpenAsync();
        var actions = new MessageActionsViewModel(fixture.Workspace, new Host());
        fixture.Receiver.Complete = (_, _) => throw new TimeoutException();
        int peeks = fixture.Peeks.Count["orders"];
        fixture.Check(0);

        await actions.DeleteAsync();

        Assert.Equal(peeks, fixture.Peeks.Count["orders"]);
        Assert.Equal(3, fixture.Rows.Count);
    });

    [Fact]
    public Task Nothing_is_deleted_when_the_confirmation_is_cancelled_or_the_window_is_closing() => OneThread.RunAsync(async () =>
    {
        await using var fixture = await WorkspaceFixture.OpenAsync();
        var host = new Host { Confirm = _ => null };
        var actions = new MessageActionsViewModel(fixture.Workspace, host);
        fixture.Check(0);

        await actions.DeleteAsync();
        host.Confirm = targets => targets;
        host.IsClosePending = true;
        await actions.DeleteAsync();
        host.IsClosePending = false;
        host.IsClosing = true;
        await actions.DeleteAsync();

        Assert.Equal(3, host.DeleteRequests.Count);
        Assert.Empty(fixture.Receiver.Completed);
        Assert.DoesNotContain(fixture.Log, message => message.StartsWith("Delete", StringComparison.Ordinal));
    });

    [Fact]
    public async Task Delete_is_dropped_when_the_connection_changes_during_confirmation()
    {
        await using var fixture = await WorkspaceFixture.OpenAsync();
        var workspace = fixture.Workspace;
        var host = new Host
        {
            Confirm = targets =>
            {
                Task.Run(async () => { await workspace.DisconnectAsync(); await workspace.ConnectAsync(); }).GetAwaiter().GetResult();
                return targets;
            }
        };
        var actions = new MessageActionsViewModel(workspace, host);
        bool pendingAnnounced = false;
        actions.PropertyChanged += (_, e) => pendingAnnounced |= e.PropertyName == nameof(actions.IsDeletePending);
        fixture.Check(0);

        await actions.DeleteAsync();

        Assert.True(workspace.IsConnected);
        Assert.Empty(fixture.Receiver.Completed);
        Assert.False(pendingAnnounced);
        Assert.DoesNotContain(fixture.Log, message => message.StartsWith("Delete", StringComparison.Ordinal));
    }

    [Fact]
    public Task Delete_turns_into_cancel_while_it_runs_and_a_cancelled_delete_logs_no_failure() => OneThread.RunAsync(async () =>
    {
        await using var fixture = await WorkspaceFixture.OpenAsync();
        var actions = new MessageActionsViewModel(fixture.Workspace, new Host());
        var hold = fixture.Gate();
        fixture.Receiver.Complete = (_, _) => hold.Task;
        fixture.Check(0, 1);

        Task deleting = actions.DeleteAsync();

        Assert.True(actions.IsDeletePending);
        Assert.Equal(new MessageActionState("Cancel delete", true,
            "Stop acquiring further deliveries. Already confirmed deletions remain deleted."), actions.Delete);
        Assert.False(actions.Replay.IsEnabled);
        var announced = new List<string?>();
        actions.PropertyChanged += (_, e) => announced.Add(e.PropertyName);

        await actions.DeleteAsync();

        Assert.Equal([nameof(actions.Delete)], announced);
        Assert.False(actions.Delete.IsEnabled);
        Assert.True(actions.IsDeletePending);
        hold.SetResult();
        await deleting.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.False(actions.IsDeletePending);
        // The complete already sent finishes; no further one starts.
        Assert.Equal([1L], fixture.Receiver.Completed);
        Assert.DoesNotContain(fixture.Log, message => message.StartsWith("Delete could not complete", StringComparison.Ordinal));
    });

    [Fact]
    public Task A_delete_cancelled_while_it_waits_for_another_operation_logs_nothing() => OneThread.RunAsync(async () =>
    {
        await using var fixture = await WorkspaceFixture.OpenAsync();
        var release = fixture.Gate();
        fixture.Sender.OnSend = _ => release.Task;
        Task replaying = fixture.Workspace.ReplayAsync(fixture.Rows[2].Delivery);
        await WaitUntil(() => fixture.Sender.Sends.Count == 1);
        var actions = new MessageActionsViewModel(fixture.Workspace, new Host());
        fixture.Check(0);

        Task deleting = actions.DeleteAsync();
        await actions.DeleteAsync();
        await deleting.WaitAsync(TimeSpan.FromSeconds(10));
        release.SetResult();
        await replaying;

        Assert.Empty(fixture.Receiver.Completed);
        Assert.False(actions.IsDeletePending);
        Assert.DoesNotContain(fixture.Log, message => message.StartsWith("Delete", StringComparison.Ordinal));
    });

    [Fact]
    public Task A_delete_that_cannot_run_tells_the_user_to_inspect_before_retrying() => OneThread.RunAsync(async () =>
    {
        await using var fixture = await WorkspaceFixture.OpenAsync();
        var current = fixture.Rows[0].Delivery;
        var stale = new MessageDelivery(current.Identity with { ConnectionGeneration = -1 }, current.Message);
        var actions = new MessageActionsViewModel(fixture.Workspace, new Host { Confirm = _ => [stale] });
        fixture.Check(0);

        await actions.DeleteAsync();

        Assert.Contains("Delete could not complete. Inspect the DLQ before retrying; no additional deletion is assumed.", fixture.Log);
        Assert.Empty(fixture.Receiver.Completed);
        Assert.False(actions.IsDeletePending);
    });

    [Fact]
    public async Task Replay_shows_for_dead_letter_messages_and_needs_them_checked_like_Delete()
    {
        await using var fixture = await WorkspaceFixture.OpenAsync();
        var actions = new MessageActionsViewModel(fixture.Workspace, new Host());
        fixture.Workspace.Browse.FocusedMessage = null;
        Assert.Equal(new ReplayActionState(false, "Replay", false, null, false, ToolTip: CheckToReplay), actions.Replay);

        // A focused message alone shows Replay, disabled until a message is checked.
        fixture.Focus(0);
        Assert.Equal(new ReplayActionState(true, "Replay", false, null, false, ToolTip: CheckToReplay), actions.Replay);

        fixture.Check(0);
        Assert.Equal(new ReplayActionState(true, "Replay", true, null, false), actions.Replay);
        fixture.Check(0, 2);
        Assert.Equal("Replay (2)", actions.Replay.Label);

        fixture.Workspace.Inspector.Document.Text = "{\"edited\":true}";
        Assert.Equal("Edit and Replay", actions.Replay.Label);
        Assert.True(actions.Replay.ShowsActions);
        Assert.Equal("Select only this message to replay its edited JSON.", actions.Replay.Problem);
        Assert.False(actions.Replay.IsEnabled);

        fixture.Workspace.Surface.SetAllChecked(false);
        Assert.Equal("Check this message to replay its edited JSON.", actions.Replay.Problem);
        Assert.False(actions.Replay.IsEnabled);
    }

    private const string CheckToReplay = "Check the dead-letter messages to replay.";

    [Fact]
    public async Task A_message_that_cannot_be_replayed_says_why_instead_of_opening_the_review()
    {
        await using var fixture = await WorkspaceFixture.OpenAsync();
        fixture.Peeks.DeadLetters = [ServiceBusModelFactory.ServiceBusReceivedMessage(body: BinaryData.FromString("{}"),
            messageId: null, sequenceNumber: 9, enqueuedTime: new DateTimeOffset(2026, 9, 12, 12, 0, 0, TimeSpan.Zero))];
        await fixture.Workspace.Browse.SelectAsync(fixture.Queue, deadLetter: true);
        var host = new Host();
        var actions = new MessageActionsViewModel(fixture.Workspace, host);
        fixture.Check(0);

        await actions.ReplayAsync();

        Assert.Empty(host.ReviewRequests);
        Assert.Contains("Replay review could not be prepared: This message has no message ID, so a replay copy could not be told apart from other messages.",
            fixture.Log);
    }

    [Fact]
    public async Task A_check_that_starts_while_the_replay_review_is_open_stops_the_replay()
    {
        await using var fixture = await WorkspaceFixture.OpenAsync();
        var held = fixture.Gate();
        int peeks = 0;
        Task? refresh = null;
        var host = new Host
        {
            Review = candidates =>
            {
                // Automatic refresh finds a message gone while the review is open.
                fixture.Peeks.BeforePeek = () => Interlocked.Increment(ref peeks) == 1 ? Task.CompletedTask : held.Task;
                fixture.Peeks.DeadLetters = WorkspaceFixture.BrokerMessages.Skip(1).ToArray();
                fixture.OrdersDeadLetterCount = 2;
                refresh = fixture.Workspace.Browse.RefreshAsync();
                return candidates.Select(candidate => candidate.Reservation.MessageId).ToArray();
            }
        };
        var actions = new MessageActionsViewModel(fixture.Workspace, host);
        fixture.Check(1, 2);

        await actions.ReplayAsync();

        Assert.NotNull(fixture.Workspace.Browse.ListCheck);
        Assert.Empty(fixture.Sender.Sends);
        Assert.Contains("A list check started while you confirmed, so nothing was sent. Replay again when it finishes.", fixture.Log);
        held.SetResult();
        await refresh!;
    }

    [Fact]
    public async Task Reviewed_replay_sends_each_reviewed_id_logs_the_batch_and_opens_history()
    {
        await using var fixture = await WorkspaceFixture.OpenAsync();
        var host = new Host { Review = candidates => candidates.Select((_, index) => "reviewed-" + index).ToArray() };
        var actions = new MessageActionsViewModel(fixture.Workspace, host);
        var pending = new List<bool>();
        actions.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(actions.IsReplayPending)) pending.Add(actions.IsReplayPending); };
        fixture.Check(0, 1);

        await actions.ReplayAsync();

        Assert.Equal(2, Assert.Single(host.ReviewRequests).Count);
        Assert.Equal(["reviewed-0", "reviewed-1"], fixture.Sender.Sends.Select(message => message.MessageId));
        Assert.Contains("Replay reviewed-0: sent; original DLQ message retained.", fixture.Log);
        Assert.Contains("Replay batch: 2 sent, 0 uncertain, 0 not sent, 0 canceled.", fixture.Log);
        Assert.Equal([true, false], pending);
        Assert.Equal(1, host.HistoryShown);
    }

    [Fact]
    public Task Replay_shows_replaying_and_blocks_delete_until_the_review_ends() => OneThread.RunAsync(async () =>
    {
        await using var fixture = await WorkspaceFixture.OpenAsync();
        MessageActionsViewModel? actions = null;
        ReplayActionState? during = null;
        MessageActionState? deleteDuring = null;
        Task? deleteDuringReplay = null;
        var host = new Host
        {
            Review = _ =>
            {
                during = actions!.Replay;
                deleteDuring = actions.Delete;
                deleteDuringReplay = actions.DeleteAsync();
                return null;
            }
        };
        actions = new MessageActionsViewModel(fixture.Workspace, host);
        fixture.Check(0);

        await actions.ReplayAsync();

        Assert.Equal("Replaying…", during!.Label);
        Assert.False(during.IsEnabled);
        Assert.False(deleteDuring!.IsEnabled);
        Assert.True(deleteDuringReplay!.IsCompletedSuccessfully);
        Assert.Empty(host.DeleteRequests);
        Assert.Empty(fixture.Sender.Sends);
        Assert.False(actions.IsReplayPending);
        Assert.Equal(0, host.HistoryShown);
    });

    [Fact]
    public async Task A_running_batch_shows_its_progress_and_stops_after_the_message_being_sent()
    {
        await using var fixture = await WorkspaceFixture.OpenAsync();
        var host = new Host();
        var actions = new MessageActionsViewModel(fixture.Workspace, host);
        var during = new List<ReplayActionState>();
        var statuses = new List<string>();
        fixture.Sender.OnSend = async _ =>
        {
            during.Add(actions.Replay);
            statuses.Add(fixture.Workspace.Status);
            if (fixture.Sender.Sends.Count == 2) await actions.ReplayAsync();
        };
        fixture.Check(0, 1, 2);

        await actions.ReplayAsync();

        Assert.Equal(2, fixture.Sender.Sends.Count);
        Assert.Equal(new ReplayActionState(true, "Stop replay (0 of 3)", true, null, false, IsStop: true), during[0]);
        Assert.Equal(new ReplayActionState(true, "Stop replay (1 of 3)", true, null, false, IsStop: true), during[1]);
        Assert.Equal("Replay 0 of 3 sent; stop to keep the rest unsent.", statuses[0]);
        Assert.Equal("Replay 1 of 3 sent; stop to keep the rest unsent.", statuses[1]);
        Assert.Contains("Replay batch: 2 sent, 0 uncertain, 0 not sent, 1 canceled.", fixture.Log);
        Assert.Equal(new ReplayActionState(true, "Replay (3)", true, null, false), actions.Replay);
        Assert.False(actions.IsReplayPending);
    }

    [Fact]
    public async Task Stop_cannot_be_pressed_twice_and_keeps_its_label_until_the_send_finishes()
    {
        await using var fixture = await WorkspaceFixture.OpenAsync();
        var actions = new MessageActionsViewModel(fixture.Workspace, new Host());
        ReplayActionState? afterStop = null;
        fixture.Sender.OnSend = async _ =>
        {
            if (afterStop is not null) return;
            await actions.ReplayAsync();
            afterStop = actions.Replay;
        };
        fixture.Check(0, 1);

        await actions.ReplayAsync();

        Assert.Equal(new ReplayActionState(true, "Stop replay (0 of 2)", false, null, false, IsStop: true), afterStop);
        Assert.Single(fixture.Sender.Sends);
    }

    [Fact]
    public async Task A_batch_saves_its_reservations_before_sending_and_saves_twice_per_chunk_through_one_sender()
    {
        await using var fixture = await WorkspaceFixture.OpenAsync();
        int saves = 0, senders = 0;
        fixture.Store.BeforeSave = () => { saves++; return Task.CompletedTask; };
        var createSender = fixture.CreateSender;
        fixture.CreateSender = () => { senders++; return createSender(); };
        var reservedAtFirstSend = new List<ReplaySendStatus>();
        fixture.Sender.OnSend = _ =>
        {
            if (fixture.Sender.Sends.Count == 1) reservedAtFirstSend.AddRange(fixture.Store.Saved.ReplayAttempts.Select(attempt => attempt.SendStatus));
            return Task.CompletedTask;
        };
        var actions = new MessageActionsViewModel(fixture.Workspace, new Host());
        fixture.Check(0, 1, 2);

        await actions.ReplayAsync();

        Assert.Equal(3, fixture.Sender.Sends.Count);
        Assert.Equal([ReplaySendStatus.Uncertain, ReplaySendStatus.Uncertain, ReplaySendStatus.Uncertain], reservedAtFirstSend);
        Assert.All(fixture.Store.Saved.ReplayAttempts, attempt => Assert.Equal(ReplaySendStatus.Confirmed, attempt.SendStatus));
        Assert.Equal((2, 1), (saves, senders));
    }

    [Fact]
    public async Task A_stopped_batch_records_the_reserved_rest_of_its_chunk_as_not_sent()
    {
        await using var fixture = await WorkspaceFixture.OpenAsync();
        var actions = new MessageActionsViewModel(fixture.Workspace, new Host());
        fixture.Sender.OnSend = _ => actions.ReplayAsync();
        fixture.Check(0, 1, 2);

        await actions.ReplayAsync();

        Assert.Equal([ReplaySendStatus.Confirmed, ReplaySendStatus.NotSent, ReplaySendStatus.NotSent],
            fixture.Store.Saved.ReplayAttempts.Select(attempt => attempt.SendStatus));
        Assert.Contains("Replay batch: 1 sent, 0 uncertain, 0 not sent, 2 canceled.", fixture.Log);
    }

    [Fact]
    public async Task A_batch_whose_outcomes_cannot_be_saved_reserves_no_further_chunk()
    {
        await using var fixture = await WorkspaceFixture.OpenAsync();
        fixture.Peeks.DeadLetters = Enumerable.Range(1, InvestigationWorkspace.ReplayChunkSize + 1).Select(sequence =>
            Azure.Messaging.ServiceBus.ServiceBusModelFactory.ServiceBusReceivedMessage(body: BinaryData.FromString("{}"),
                messageId: "dead-" + sequence, sequenceNumber: sequence)).ToArray();
        await fixture.Workspace.Browse.RefreshAsync();
        int saves = 0;
        fixture.Store.BeforeSave = () => ++saves == 2 ? throw new IOException("disk full") : Task.CompletedTask;
        var candidates = fixture.Workspace.PrepareReplays(fixture.Rows.Select(row => row.Delivery).ToArray());

        bool persisted = await fixture.Workspace.SendReplaysAsync(candidates,
            candidates.Select(candidate => candidate.Reservation.MessageId).ToArray(), () => false, _ => { });

        Assert.False(persisted);
        Assert.Equal(InvestigationWorkspace.ReplayChunkSize, fixture.Sender.Sends.Count);
        Assert.Equal(2, saves);
    }

    [Fact]
    public async Task The_same_review_twice_in_a_batch_is_sent_once()
    {
        await using var fixture = await WorkspaceFixture.OpenAsync();
        var candidate = fixture.Workspace.PrepareReplay(fixture.Rows[0].Delivery);
        var reports = new List<ReplaySendReport>();

        await fixture.Workspace.SendReplaysAsync([candidate, candidate],
            [candidate.Reservation.MessageId, candidate.Reservation.MessageId], () => false, reports.Add);

        Assert.Single(fixture.Sender.Sends);
        Assert.NotNull(Assert.Single(reports, report => report.Index == 1).Failure);
        Assert.NotNull(Assert.Single(reports, report => report.Index == 0).Outcome);
    }

    [Fact]
    public async Task A_batch_started_while_the_workspace_closes_sends_nothing()
    {
        await using var fixture = await WorkspaceFixture.OpenAsync();
        var hold = fixture.Gate();
        fixture.Store.BeforeSave = () => hold.Task;
        var candidate = fixture.Workspace.PrepareReplay(fixture.Rows[0].Delivery);
        Task<bool> sending = fixture.Workspace.SendReplaysAsync([candidate], [candidate.Reservation.MessageId], () => false, _ => { });

        Task closing = fixture.Workspace.DisposeAsync().AsTask();
        hold.SetResult();
        await sending.WaitAsync(TimeSpan.FromSeconds(10)).ContinueWith(_ => { });
        await closing.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Empty(fixture.Sender.Sends);
    }

    [Fact]
    public async Task Switching_profile_while_a_replay_outcome_is_saved_keeps_the_new_profile()
    {
        await using var fixture = await WorkspaceFixture.OpenAsync();
        var other = new InvestigationProfile("other", fixture.Workspace.SelectedProfile.Connection with { Name = "Other" });
        await fixture.Workspace.ApplyPreferencesAsync(fixture.Workspace.Preferences with
        {
            Profiles = [.. fixture.Workspace.Preferences.Profiles, other], AutoConnectOnSwitch = false
        });
        var hold = fixture.Gate();
        int saves = 0;
        fixture.Store.BeforeSave = () => ++saves == 2 ? hold.Task : Task.CompletedTask;
        Task replaying = fixture.Workspace.ReplayAsync(fixture.Rows[0].Delivery);
        while (saves < 2) await Task.Delay(10);

        Task<bool> switching = fixture.Workspace.SwitchProfileAsync(other);
        await WaitUntil(() => fixture.Workspace.SelectedProfile.Id == "other");
        hold.SetResult();
        await replaying.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(await switching.WaitAsync(TimeSpan.FromSeconds(10)));

        Assert.Equal("other", fixture.Workspace.SelectedProfile.Id);
        Assert.Equal("other", fixture.Store.Saved.SelectedProfileId);
        Assert.Single(fixture.Store.Saved.ReplayAttempts);
    }

    [Fact]
    public async Task Closing_the_window_while_a_reservation_is_saved_sends_nothing()
    {
        await using var fixture = await WorkspaceFixture.OpenAsync();
        var hold = fixture.Gate();
        fixture.Store.BeforeSave = () => hold.Task;
        var candidate = fixture.Workspace.PrepareReplay(fixture.Rows[0].Delivery);
        Task<bool> sending = fixture.Workspace.SendReplaysAsync([candidate], [candidate.Reservation.MessageId], () => false, _ => { });

        Task closing = new WindowCloseViewModel(fixture.Workspace).ShutDownAsync(1500, 1000);
        hold.SetResult();
        await sending.WaitAsync(TimeSpan.FromSeconds(10)).ContinueWith(_ => { });
        await closing.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Empty(fixture.Sender.Sends);
    }

    [Fact]
    public async Task Closing_while_a_chunk_waits_for_another_save_is_not_reported_as_a_failed_replay()
    {
        await using var fixture = await WorkspaceFixture.OpenAsync();
        var hold = fixture.Gate();
        fixture.Store.BeforeSave = () => hold.Task;
        Task columns = fixture.Workspace.UpdateMessageColumnsAsync(["default:event"]);
        var actions = new MessageActionsViewModel(fixture.Workspace, new Host());
        fixture.Check(0, 1);
        Task replaying = actions.ReplayAsync();

        fixture.Workspace.BeginShutDown();
        await replaying.WaitAsync(TimeSpan.FromSeconds(10));
        hold.SetResult();
        await columns;

        Assert.Empty(fixture.Sender.Sends);
        Assert.Contains("Replay batch: 0 sent, 0 uncertain, 0 not sent, 2 canceled.", fixture.Log);
        Assert.DoesNotContain(fixture.Workspace.Activity, entry => entry.Warning && entry.Message.StartsWith("Replay", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_failed_outcome_save_stays_in_the_status_line_after_the_batch_summary()
    {
        await using var fixture = await WorkspaceFixture.OpenAsync();
        int saves = 0;
        fixture.Store.BeforeSave = () => ++saves == 2 ? throw new IOException("disk full") : Task.CompletedTask;
        var actions = new MessageActionsViewModel(fixture.Workspace, new Host());
        fixture.Check(0, 1);

        await actions.ReplayAsync();

        AssertWarning(fixture, "Replay batch: 2 sent, 0 uncertain, 0 not sent, 0 canceled.");
        Assert.StartsWith("The replay outcome could not be saved.", fixture.Workspace.Status);
    }

    [Fact]
    public async Task A_finished_replay_announces_its_history_when_history_actions_are_available_again()
    {
        await using var fixture = await WorkspaceFixture.OpenAsync();
        bool lastAnnouncedIdle = false;
        fixture.Workspace.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(InvestigationWorkspace.CurrentReplayHistory)) return;
            var attempt = fixture.Workspace.CurrentReplayHistory.Single();
            bool absent = attempt.Observation is { IsComplete: true, IsAbsent: true };
            lastAnnouncedIdle = !absent && !fixture.Workspace.IsMutating;
        };

        await fixture.Workspace.ReplayAsync(fixture.Rows[0].Delivery);

        Assert.True(lastAnnouncedIdle, "The last history announcement came while the replay still held the history actions.");
    }

    [Fact]
    public async Task The_batch_status_counts_only_replays_that_were_sent()
    {
        await using var fixture = await WorkspaceFixture.OpenAsync();
        var actions = new MessageActionsViewModel(fixture.Workspace, new Host());
        var statuses = new List<string>();
        fixture.Sender.OnSend = _ =>
        {
            statuses.Add(fixture.Workspace.Status);
            return fixture.Sender.Sends.Count == 1 ? throw new TimeoutException() : Task.CompletedTask;
        };
        fixture.Check(0, 1, 2);

        await actions.ReplayAsync();

        Assert.Equal("Replay 0 of 3 sent; stop to keep the rest unsent.", statuses[1]);
    }

    [Fact]
    public async Task A_prepared_replay_sent_after_the_workspace_closed_reports_that_it_was_not_sent()
    {
        var fixture = await WorkspaceFixture.OpenAsync();
        var candidate = fixture.Workspace.PrepareReplay(fixture.Rows[0].Delivery);
        await fixture.DisposeAsync();

        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            fixture.Workspace.SendReplayAsync(candidate, candidate.Reservation.MessageId));
        Assert.Empty(fixture.Sender.Sends);
    }

    [Fact]
    public async Task Replaying_announces_the_replay_history_and_not_every_preference()
    {
        await using var fixture = await WorkspaceFixture.OpenAsync();
        var announced = new List<string?>();
        fixture.Workspace.PropertyChanged += (_, e) => announced.Add(e.PropertyName);
        var actions = new MessageActionsViewModel(fixture.Workspace, new Host());
        fixture.Check(0, 1);

        await actions.ReplayAsync();

        Assert.Contains(nameof(InvestigationWorkspace.CurrentReplayHistory), announced);
        Assert.DoesNotContain(nameof(InvestigationWorkspace.Preferences), announced);
    }

    [Fact]
    public async Task A_confirmed_edited_replay_discards_the_draft_it_sent()
    {
        await using var fixture = await WorkspaceFixture.OpenAsync();
        var actions = new MessageActionsViewModel(fixture.Workspace, new Host());
        fixture.Check(0);
        fixture.Workspace.Inspector.Document.Text = "{\"edited\":true}";
        Assert.Equal(new ReplayActionState(true, "Edit and Replay", true, null, true), actions.Replay);

        await actions.ReplayAsync();

        Assert.Equal("{\"edited\":true}", Assert.Single(fixture.Sender.Sends).Body.ToString());
        Assert.False(fixture.Workspace.Inspector.IsDirty);
        Assert.DoesNotContain(fixture.Log, message => message.StartsWith("Replay batch", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_batch_stops_when_the_window_starts_closing_and_counts_the_rest_as_canceled()
    {
        await using var fixture = await WorkspaceFixture.OpenAsync();
        var host = new Host();
        fixture.Sender.OnSend = _ => { host.IsClosePending = true; return Task.CompletedTask; };
        var actions = new MessageActionsViewModel(fixture.Workspace, host);
        fixture.Check(0, 1, 2);

        await actions.ReplayAsync();

        Assert.Single(fixture.Sender.Sends);
        Assert.Contains("Replay batch: 1 sent, 0 uncertain, 0 not sent, 2 canceled.", fixture.Log);
        Assert.Equal(1, host.HistoryShown);
    }

    [Fact]
    public async Task A_replay_that_cannot_be_prepared_is_reported()
    {
        await using var fixture = await WorkspaceFixture.OpenAsync();
        var host = new Host { Review = _ => throw new InvalidOperationException("dialog failed") };
        var actions = new MessageActionsViewModel(fixture.Workspace, host);
        fixture.Check(0);

        await actions.ReplayAsync();

        Assert.Contains("Replay review could not be prepared. Refresh and select current DLQ messages.", fixture.Log);
        Assert.False(actions.IsReplayPending);
    }

    [Fact]
    public Task Nothing_starts_without_a_usable_selection_or_while_the_other_action_runs() => OneThread.RunAsync(async () =>
    {
        await using var fixture = await WorkspaceFixture.OpenAsync();
        var host = new Host();
        var actions = new MessageActionsViewModel(fixture.Workspace, host);
        fixture.Workspace.Browse.FocusedMessage = null;

        await actions.DeleteAsync();
        await actions.ReplayAsync();

        var hold = fixture.Gate();
        fixture.Receiver.Complete = (_, _) => hold.Task;
        fixture.Check(0);
        Task deleting = actions.DeleteAsync();
        Assert.True(actions.ReplayAsync().IsCompletedSuccessfully);
        hold.SetResult();
        await deleting.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Single(host.DeleteRequests);
        Assert.Empty(host.ReviewRequests);
    });

    [Fact]
    public Task Delete_logs_uncertain_outcomes_and_locks_it_could_not_release_as_warnings() => OneThread.RunAsync(async () =>
    {
        await using var fixture = await WorkspaceFixture.OpenAsync();
        var actions = new MessageActionsViewModel(fixture.Workspace, new Host());
        fixture.Receiver.Complete = (_, _) => throw new TimeoutException();
        fixture.Receiver.Abandon = _ => throw new TimeoutException();
        fixture.Check(0);

        await actions.DeleteAsync();

        AssertWarning(fixture, "DLQ orders / sequence 1: outcome uncertain; retained in view until verified.");
        AssertWarning(fixture, "Delete: 0 confirmed, 1 not confirmed.");
        AssertWarning(fixture, DeleteBanner.LockWarning);
    });

    [Fact]
    public Task Locks_left_close_the_summary_and_refresh_the_list_once_they_expire() => OneThread.RunAsync(async () =>
    {
        await using var fixture = await WorkspaceFixture.OpenAsync();
        var waits = new List<TimeSpan>();
        var expired = new TaskCompletionSource();
        var actions = new MessageActionsViewModel(fixture.Workspace, new Host(), wait: (span, _) => { waits.Add(span); return expired.Task; });
        fixture.Receiver.Abandon = _ => throw new TimeoutException();
        fixture.Check(0);

        await actions.DeleteAsync();

        Assert.Equal(DeleteBanner.LockWarning, actions.DeleteBanner!.Warning);
        Assert.Equal([TimeSpan.FromMinutes(1)], waits);
        int peeks = fixture.Peeks.Count["orders"];
        expired.SetResult();
        for (int tries = 0; tries < 200 && (actions.DeleteBanner is not null || fixture.Peeks.Count["orders"] == peeks); tries++)
            await Task.Delay(10);
        Assert.Null(actions.DeleteBanner);
        Assert.True(fixture.Peeks.Count["orders"] > peeks, "The list should be read again after the locks expire.");
    });

    [Fact]
    public Task A_summary_closed_before_the_locks_expire_stays_closed() => OneThread.RunAsync(async () =>
    {
        await using var fixture = await WorkspaceFixture.OpenAsync();
        var expired = new TaskCompletionSource();
        var actions = new MessageActionsViewModel(fixture.Workspace, new Host(), wait: (_, _) => expired.Task);
        fixture.Receiver.Abandon = _ => throw new TimeoutException();
        fixture.Check(0);
        await actions.DeleteAsync();
        actions.CloseDeleteBanner();
        int peeks = fixture.Peeks.Count["orders"];

        expired.SetResult();
        await Task.Delay(50);

        Assert.Null(actions.DeleteBanner);
        Assert.Equal(peeks, fixture.Peeks.Count["orders"]);
    });

    [Fact]
    public Task Delete_of_a_replayed_original_warns_when_its_cleanup_cannot_be_saved() => OneThread.RunAsync(async () =>
    {
        await using var fixture = await WorkspaceFixture.OpenAsync();
        var actions = new MessageActionsViewModel(fixture.Workspace, new Host());
        await fixture.Workspace.ReplayAsync(fixture.Rows[0].Delivery);
        fixture.Store.BeforeSave = () => throw new IOException("disk full");
        fixture.Check(0);

        await actions.DeleteAsync();

        Assert.Contains("Delete: 1 confirmed, 0 not confirmed.", fixture.Log);
        AssertWarning(fixture, "Deletion is confirmed, but replay-counter cleanup could not be saved. It remains pending in this session.");
    });

    [Fact]
    public Task A_delete_interrupted_by_a_disconnect_still_logs_and_sums_up_what_it_deleted() => OneThread.RunAsync(async () =>
    {
        await using var fixture = await WorkspaceFixture.OpenAsync();
        var actions = new MessageActionsViewModel(fixture.Workspace, new Host());
        Task? disconnecting = null;
        fixture.Receiver.Complete = (_, _) => { disconnecting ??= fixture.Workspace.DisconnectAsync(); return Task.CompletedTask; };
        fixture.Check(0, 1);

        await actions.DeleteAsync();
        await disconnecting!;

        Assert.Contains("DLQ orders / sequence 1: deleted.", fixture.Log);
        Assert.Contains("Delete: 1 confirmed, 1 not confirmed.", fixture.Log);
        Assert.StartsWith("Stopped: deleted 1 of 2 in 1 round", actions.DeleteBanner!.Title);
        Assert.False(actions.IsDeletePending);
    });

    [Fact]
    public Task A_delete_interrupted_by_a_profile_switch_logs_what_it_deleted_but_shows_no_summary_over_the_other_profile() =>
        OneThread.RunAsync(async () =>
    {
        await using var fixture = await WorkspaceFixture.OpenAsync();
        var other = await AddProfileAsync(fixture);
        var actions = new MessageActionsViewModel(fixture.Workspace, new Host());
        Task<bool>? switching = null;
        fixture.Receiver.Complete = (_, _) => { switching ??= fixture.Workspace.SwitchProfileAsync(other); return Task.CompletedTask; };
        fixture.Check(0);

        await actions.DeleteAsync();
        Assert.True(await switching!);

        Assert.Contains("DLQ orders / sequence 1: deleted.", fixture.Log);
        Assert.Contains("Delete: 1 confirmed, 0 not confirmed.", fixture.Log);
        Assert.Null(actions.DeleteBanner);
    });

    [Fact]
    public Task Rows_deleted_while_the_window_is_busy_leave_the_list_in_one_update() => OneThread.RunAsync(async () =>
    {
        await using var fixture = await WorkspaceFixture.OpenAsync();
        var host = new Host();
        var actions = new MessageActionsViewModel(fixture.Workspace, host);
        // A closing window reads nothing afterwards, so every list update counted below comes from the delete itself.
        fixture.Receiver.Complete = (_, _) => { host.IsClosing = true; return Task.CompletedTask; };
        fixture.Check(0, 1, 2);
        int updates = 0;
        fixture.Workspace.Browse.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(MessageBrowseWorkflow.CountSummary)) updates++; };

        await actions.DeleteAsync();
        for (int turn = 0; turn < 5; turn++) await Task.Yield();

        Assert.Empty(fixture.Rows);
        // One update for the three deletions reported while the window was busy, one when the delete ends.
        Assert.Equal(2, updates);
    });

    [Fact]
    public Task The_lock_note_minute_starts_when_the_summary_appears_not_after_the_list_is_read_again() => OneThread.RunAsync(async () =>
    {
        await using var fixture = await WorkspaceFixture.OpenAsync();
        var events = new List<string>();
        var actions = new MessageActionsViewModel(fixture.Workspace, new Host(),
            wait: (_, token) => { events.Add("wait"); return Task.Delay(Timeout.Infinite, token); });
        fixture.Receiver.Abandon = _ => throw new TimeoutException();
        fixture.Peeks.BeforePeek = () => { events.Add("read"); return Task.CompletedTask; };
        fixture.Check(0);

        await actions.DeleteAsync();

        Assert.Equal("wait", events[0]);
        Assert.Contains("read", events);
    });

    [Fact]
    public Task The_summary_closes_and_its_lock_timer_stops_when_another_list_is_shown() => OneThread.RunAsync(async () =>
    {
        await using var fixture = await WorkspaceFixture.OpenAsync();
        var timers = new List<CancellationToken>();
        var actions = new MessageActionsViewModel(fixture.Workspace, new Host(),
            wait: (_, token) => { timers.Add(token); return Task.Delay(Timeout.Infinite, token); });
        fixture.Receiver.Abandon = _ => throw new TimeoutException();
        fixture.Check(0);
        await actions.DeleteAsync();
        Assert.NotNull(actions.DeleteBanner);

        await fixture.Workspace.Browse.SelectAsync(fixture.Queue, deadLetter: false);

        Assert.Null(actions.DeleteBanner);
        Assert.True(Assert.Single(timers).IsCancellationRequested);
    });

    [Fact]
    public Task Closing_the_summary_stops_its_lock_timer() => OneThread.RunAsync(async () =>
    {
        await using var fixture = await WorkspaceFixture.OpenAsync();
        var timers = new List<CancellationToken>();
        var actions = new MessageActionsViewModel(fixture.Workspace, new Host(),
            wait: (_, token) => { timers.Add(token); return Task.Delay(Timeout.Infinite, token); });
        fixture.Receiver.Abandon = _ => throw new TimeoutException();
        fixture.Check(0);
        await actions.DeleteAsync();

        actions.CloseDeleteBanner();

        Assert.True(Assert.Single(timers).IsCancellationRequested);
    });

    private static async Task<InvestigationProfile> AddProfileAsync(WorkspaceFixture fixture)
    {
        var other = new InvestigationProfile("other", fixture.Workspace.SelectedProfile.Connection with { Name = "Other" });
        await fixture.Workspace.ApplyPreferencesAsync(fixture.Workspace.Preferences with
        {
            Profiles = [.. fixture.Workspace.Preferences.Profiles, other], AutoConnectOnSwitch = false
        });
        return other;
    }

    [Fact]
    public async Task A_replay_that_was_not_sent_continues_with_the_next_and_counts_every_result()
    {
        await using var fixture = await WorkspaceFixture.OpenAsync();
        var host = new Host { Review = candidates => ["", candidates[1].Reservation.MessageId] };
        fixture.Sender.OnSend = _ => throw new TimeoutException();
        var actions = new MessageActionsViewModel(fixture.Workspace, host);
        fixture.Check(0, 1);

        await actions.ReplayAsync();

        AssertWarning(fixture, "Replay of checkout-original-message-1 was not sent: its reservation could not be saved or the delivery is no longer current.");
        Assert.Contains(fixture.Workspace.Activity, entry => entry.Warning
            && entry.Message.EndsWith(": send outcome uncertain; inspect before manually retrying.", StringComparison.Ordinal));
        AssertWarning(fixture, "Replay batch: 0 sent, 1 uncertain, 1 not sent, 0 canceled.");
        Assert.Equal(1, host.HistoryShown);
    }

    [Fact]
    public async Task A_replay_whose_sender_cannot_start_is_logged_as_not_sent()
    {
        await using var fixture = await WorkspaceFixture.OpenAsync();
        fixture.CreateSender = () => throw new InvalidOperationException("no client");
        var actions = new MessageActionsViewModel(fixture.Workspace, new Host());
        fixture.Check(0);

        await actions.ReplayAsync();

        Assert.Contains(fixture.Workspace.Activity, entry => entry.Warning
            && entry.Message.EndsWith(": not sent; reserved attempt retained.", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_batch_stops_without_a_summary_or_history_when_the_window_closes()
    {
        await using var fixture = await WorkspaceFixture.OpenAsync();
        var host = new Host();
        fixture.Sender.OnSend = _ => { host.IsClosing = true; return Task.CompletedTask; };
        var actions = new MessageActionsViewModel(fixture.Workspace, host);
        fixture.Check(0, 1);

        await actions.ReplayAsync();

        Assert.Single(fixture.Sender.Sends);
        Assert.DoesNotContain(fixture.Log, message => message.StartsWith("Replay batch", StringComparison.Ordinal));
        Assert.Equal(0, host.HistoryShown);
    }

    [Fact]
    public async Task A_batch_stops_without_a_summary_or_history_when_the_connection_changes()
    {
        await using var fixture = await WorkspaceFixture.OpenAsync();
        var host = new Host();
        Task? disconnecting = null;
        fixture.Sender.OnSend = _ => { disconnecting ??= fixture.Workspace.DisconnectAsync(); return Task.CompletedTask; };
        var actions = new MessageActionsViewModel(fixture.Workspace, host);
        fixture.Check(0, 1);

        await actions.ReplayAsync();
        await disconnecting!;

        Assert.Single(fixture.Sender.Sends);
        Assert.DoesNotContain(fixture.Log, message => message.StartsWith("Replay ", StringComparison.Ordinal));
        Assert.Equal(0, host.HistoryShown);
        Assert.False(actions.IsReplayPending);
    }

    private static void AssertWarning(WorkspaceFixture fixture, string message) =>
        Assert.Contains(fixture.Workspace.Activity, entry => entry.Message == message && entry.Warning);

    private static async Task WaitUntil(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "The expected state was not reached.");
            await Task.Delay(10);
        }
    }

    private sealed class Host : IMessageActionsHost
    {
        public Func<IReadOnlyList<MessageDelivery>, IReadOnlyList<MessageDelivery>?> Confirm { get; set; } = targets => targets;
        public Func<IReadOnlyList<PreparedReplay>, IReadOnlyList<string>?> Review { get; set; } =
            candidates => candidates.Select(candidate => candidate.Reservation.MessageId).ToArray();
        public List<IReadOnlyList<MessageDelivery>> DeleteRequests { get; } = [];
        public List<IReadOnlyList<PreparedReplay>> ReviewRequests { get; } = [];
        public int HistoryShown { get; private set; }
        public bool IsClosing { get; set; }
        public bool IsClosePending { get; set; }

        public IReadOnlyList<MessageDelivery>? ConfirmDelete(IReadOnlyList<MessageDelivery> targets)
        {
            DeleteRequests.Add(targets);
            return Confirm(targets);
        }

        public IReadOnlyList<string>? ReviewReplays(IReadOnlyList<PreparedReplay> candidates)
        {
            ReviewRequests.Add(candidates);
            return Review(candidates);
        }

        public void ShowReplayHistory() => HistoryShown++;
    }
}
