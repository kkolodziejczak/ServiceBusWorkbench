using CommunityToolkit.Mvvm.ComponentModel;
using ServiceBusWorkbench.Core.Connection;
using ServiceBusWorkbench.Core.Investigation;
using ServiceBusWorkbench.Core.ServiceBus;
using ServiceBusWorkbench.Presentation.Investigation;

namespace ServiceBusWorkbench.Presentation.Tests;

public sealed class ReplayHistoryViewModelTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 19, 9, 30, 0, TimeSpan.Zero);
    private const string ObservedNotice = "Last observed state; not proof of API processing.";
    private const string WorkingNotice = "Local history. Observations are last checked states, not proof of API processing.";
    private const string FailedNotice = "Action could not complete. Check the connection, then retry the action.";

    [Fact]
    public void Requires_the_workspace_and_every_action()
    {
        var history = new FakeHistory();
        Func<IReadOnlyList<string>, Task> find = _ => Task.CompletedTask;
        Func<ReplayAttempt, Task> attemptAction = _ => Task.CompletedTask;
        Func<IReadOnlyList<ReplayAttempt>, Task> checkStatus = _ => Task.CompletedTask;

        Assert.Equal("source", Assert.Throws<ArgumentNullException>(() => new ReplayHistoryViewModel(null!, find, attemptAction, attemptAction, checkStatus, _ => { }, run => run())).ParamName);
        Assert.Equal("find", Assert.Throws<ArgumentNullException>(() => new ReplayHistoryViewModel(history, null!, attemptAction, attemptAction, checkStatus, _ => { }, run => run())).ParamName);
        Assert.Equal("checkStatus", Assert.Throws<ArgumentNullException>(() => new ReplayHistoryViewModel(history, find, attemptAction, attemptAction, null!, _ => { }, run => run())).ParamName);
        Assert.Equal("onUiThread", Assert.Throws<ArgumentNullException>(() => new ReplayHistoryViewModel(history, find, attemptAction, attemptAction, checkStatus, _ => { }, null!)).ParamName);
    }

    [Fact]
    public void Opens_with_the_profile_summary_its_colour_and_the_first_attempt_selected()
    {
        var history = new FakeHistory(Attempt(1), Attempt(2));

        var viewModel = Open(history);

        Assert.Equal("Local · 2 attempts", viewModel.Summary);
        Assert.Equal("#0069FA", viewModel.ProfileColorHex);
        Assert.Equal(ObservedNotice, viewModel.Notice);
        Assert.Equal(history.Attempts, viewModel.Rows.Select(row => row.Attempt));
        Assert.Same(viewModel.Rows[0], viewModel.SelectedRow);
        Assert.True(viewModel.HasRows);
        Assert.True(viewModel.IsIdle);
    }

    [Fact]
    public void An_empty_history_says_it_is_local_to_the_profile_and_offers_no_broker_actions()
    {
        var viewModel = Open(new FakeHistory());

        Assert.Equal("Local · 0 attempts", viewModel.Summary);
        Assert.Equal("No replay attempts have been saved for this connection. Replay history is local to this profile.", viewModel.Notice);
        Assert.Null(viewModel.SelectedRow);
        Assert.False(viewModel.HasRows);
        Assert.False(viewModel.FindAllCommand.CanExecute(null));
        Assert.False(viewModel.CheckStatusCommand.CanExecute(null));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Rows_carry_what_the_workspace_allows_and_original_cleanup_needs_a_connection(bool connected)
    {
        ReplayAttempt removable = Attempt(1), cleanable = Attempt(2);
        var history = new FakeHistory(removable, cleanable) { IsConnected = connected };
        history.Removable.Add(removable.AttemptId);
        history.Cleanable.Add(cleanable.AttemptId);

        var viewModel = Open(history);

        Assert.Equal([true, false], viewModel.Rows.Select(row => row.CanRemove));
        Assert.Equal([false, connected], viewModel.Rows.Select(row => row.CanDeleteOriginal));
        Assert.All(viewModel.Rows, row => Assert.Equal(connected, row.BrokerAvailable));
        Assert.Equal(connected, viewModel.FindAllCommand.CanExecute(null));
        Assert.Equal(connected, viewModel.CheckStatusCommand.CanExecute(null));
    }

    [Theory]
    [InlineData(nameof(IReplayHistorySource.Preferences))]
    [InlineData(nameof(IReplayHistorySource.IsConnected))]
    [InlineData(nameof(IReplayHistorySource.SelectedProfile))]
    public void Workspace_changes_rebuild_the_rows_on_the_ui_thread_and_keep_the_selected_attempt(string change)
    {
        ReplayAttempt first = Attempt(1), second = Attempt(2);
        var history = new FakeHistory(first, second);
        var uiThreadRuns = new List<string>();
        var viewModel = Open(history, onUiThread: run => { uiThreadRuns.Add("ui"); run(); });
        viewModel.SelectedRow = viewModel.Rows[1];
        int availabilityChanges = 0;
        viewModel.FindAllCommand.CanExecuteChanged += (_, _) => availabilityChanges++;

        history.Attempts.Insert(0, Attempt(3));
        history.Announce(change);

        Assert.Equal(["ui"], uiThreadRuns);
        Assert.Equal("Local · 3 attempts", viewModel.Summary);
        Assert.Equal(second.AttemptId, viewModel.SelectedRow!.Attempt.AttemptId);
        Assert.Equal(1, availabilityChanges);
    }

    [Fact]
    public void Switching_profile_follows_its_name_colour_and_history()
    {
        var history = new FakeHistory(Attempt(1));
        var viewModel = Open(history);

        history.Select(new InvestigationProfile("payments", ConnectionProfileDefaults.LocalEmulator with { Name = "Payments" }, "#C2185B"));
        history.Attempts.Clear();
        history.Announce(nameof(IReplayHistorySource.SelectedProfile));

        Assert.Equal("#C2185B", viewModel.ProfileColorHex);
        Assert.Equal("Payments · 0 attempts", viewModel.Summary);
        Assert.Empty(viewModel.Rows);
    }

    [Fact]
    public void Other_workspace_changes_are_ignored()
    {
        var history = new FakeHistory(Attempt(1));
        var viewModel = Open(history);
        IReadOnlyList<ReplayHistoryRow> before = viewModel.Rows;

        history.Attempts.Add(Attempt(2));
        history.Announce("Activity");

        Assert.Same(before, viewModel.Rows);
    }

    [Fact]
    public void When_the_selected_attempt_disappears_the_first_attempt_is_selected()
    {
        ReplayAttempt first = Attempt(1), second = Attempt(2);
        var history = new FakeHistory(first, second);
        var viewModel = Open(history);
        viewModel.SelectedRow = viewModel.Rows[1];

        history.Attempts.Remove(second);
        history.Announce(nameof(IReplayHistorySource.Preferences));

        Assert.Equal(first.AttemptId, viewModel.SelectedRow!.Attempt.AttemptId);
    }

    [Fact]
    public void Find_all_searches_every_distinct_replay_id_once_in_history_order()
    {
        var history = new FakeHistory(Attempt(1), Attempt(2), Attempt(1, replayId: "order-2-replay-1"));
        var searches = new List<IReadOnlyList<string>>();
        var viewModel = Open(history, find: ids => { searches.Add(ids); return Task.CompletedTask; });

        viewModel.FindAllCommand.Execute(null);

        Assert.Equal([["order-1-replay-1", "order-2-replay-1"]], searches);
    }

    [Fact]
    public void Row_actions_pass_their_own_replay_id_or_attempt()
    {
        var history = new FakeHistory(Attempt(1), Attempt(2));
        var searches = new List<IReadOnlyList<string>>();
        var originals = new List<ReplayAttempt>();
        var viewModel = Open(history, find: ids => { searches.Add(ids); return Task.CompletedTask; },
            findOriginal: attempt => { originals.Add(attempt); return Task.CompletedTask; });

        viewModel.FindReplayCommand.Execute(viewModel.Rows[1]);
        viewModel.FindOriginalCommand.Execute(viewModel.Rows[0]);

        Assert.Equal([["order-2-replay-1"]], searches);
        Assert.Equal([history.Attempts[0]], originals);
    }

    [Fact]
    public void While_an_action_runs_the_history_is_busy_and_a_second_action_is_ignored()
    {
        var history = new FakeHistory(Attempt(1));
        var running = new TaskCompletionSource();
        int checks = 0, searches = 0;
        var viewModel = Open(history, find: _ => { searches++; return Task.CompletedTask; },
            checkStatus: () => { checks++; return running.Task; });

        viewModel.CheckStatusCommand.Execute(null);

        Assert.False(viewModel.IsIdle);
        Assert.Equal(WorkingNotice, viewModel.Notice);
        Assert.False(viewModel.FindAllCommand.CanExecute(null));
        Assert.False(viewModel.CheckStatusCommand.CanExecute(null));
        viewModel.FindReplayCommand.Execute(viewModel.Rows[0]);
        Assert.Equal(0, searches);

        running.SetResult();

        Assert.True(viewModel.IsIdle);
        Assert.Equal(ObservedNotice, viewModel.Notice);
        Assert.True(viewModel.CheckStatusCommand.CanExecute(null));
        Assert.Equal(1, checks);
    }

    [Fact]
    public void Broker_actions_need_a_connection()
    {
        var history = new FakeHistory(Attempt(1)) { IsConnected = false };
        int calls = 0;
        var viewModel = Open(history, find: _ => { calls++; return Task.CompletedTask; },
            findOriginal: _ => { calls++; return Task.CompletedTask; }, checkStatus: () => { calls++; return Task.CompletedTask; });

        viewModel.FindAllCommand.Execute(null);
        viewModel.CheckStatusCommand.Execute(null);
        viewModel.FindReplayCommand.Execute(viewModel.Rows[0]);
        viewModel.FindOriginalCommand.Execute(viewModel.Rows[0]);

        Assert.Equal(0, calls);
    }

    [Fact]
    public void A_failed_action_is_logged_and_its_notice_stays_until_the_next_action()
    {
        var history = new FakeHistory(Attempt(1));
        bool fail = true;
        var viewModel = Open(history, checkStatus: () => fail ? Task.FromException(new InvalidOperationException("broker down")) : Task.CompletedTask);

        viewModel.CheckStatusCommand.Execute(null);
        history.Announce(nameof(IReplayHistorySource.Preferences));

        Assert.Equal(FailedNotice, viewModel.Notice);
        Assert.Equal([FailedNotice], history.Warnings);
        Assert.True(viewModel.IsIdle);

        fail = false;
        viewModel.CheckStatusCommand.Execute(null);

        Assert.Equal(ObservedNotice, viewModel.Notice);
    }

    [Fact]
    public void A_cancelled_action_is_neither_reported_nor_logged()
    {
        var history = new FakeHistory(Attempt(1));
        var viewModel = Open(history, checkStatus: () => Task.FromCanceled(new CancellationToken(true)));

        viewModel.CheckStatusCommand.Execute(null);

        Assert.Equal(ObservedNotice, viewModel.Notice);
        Assert.Empty(history.Warnings);
        Assert.True(viewModel.IsIdle);
    }

    [Fact]
    public void Copying_an_id_reports_success_or_how_to_copy_it_manually()
    {
        var history = new FakeHistory(Attempt(1));
        var copied = new List<string>();
        bool fail = false;
        var viewModel = Open(history, copyText: text =>
        {
            if (fail) throw new InvalidOperationException("clipboard busy");
            copied.Add(text);
        });

        viewModel.CopyOriginalIdCommand.Execute(viewModel.Rows[0]);
        viewModel.CopyReplayIdCommand.Execute(viewModel.Rows[0]);

        Assert.Equal(["order-1", "order-1-replay-1"], copied);
        Assert.Equal("Message ID copied.", viewModel.Notice);

        fail = true;
        viewModel.CopyReplayIdCommand.Execute(viewModel.Rows[0]);

        Assert.Equal("Could not copy the message ID. Select it and copy manually.", viewModel.Notice);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public void Removing_asks_first_and_removes_only_when_confirmed_even_while_disconnected(bool confirmed, bool removed)
    {
        ReplayAttempt attempt = Attempt(1);
        var history = new FakeHistory(attempt) { IsConnected = false };
        history.Removable.Add(attempt.AttemptId);
        var questions = new List<string>();
        var viewModel = Open(history);
        bool idleWhileAsking = true;
        viewModel.ConfirmRemove = question => { questions.Add(question); idleWhileAsking = viewModel.IsIdle; return confirmed; };

        viewModel.RemoveCommand.Execute(viewModel.Rows[0]);

        Assert.Equal(["Remove this replay from local history?\n\norder-1-replay-1\n\nNo Service Bus messages will be deleted. Internal replay safety records remain."], questions);
        Assert.False(idleWhileAsking);
        Assert.Equal(removed ? [attempt] : [], history.Removed);
        Assert.Equal(removed ? 0 : 1, viewModel.Rows.Count);
        Assert.True(viewModel.IsIdle);
    }

    [Fact]
    public void An_attempt_the_workspace_may_not_remove_is_not_asked_about()
    {
        var history = new FakeHistory(Attempt(1));
        var viewModel = Open(history);
        viewModel.ConfirmRemove = _ => throw new InvalidOperationException("Nothing should be asked.");

        viewModel.RemoveCommand.Execute(viewModel.Rows[0]);

        Assert.Empty(history.Removed);
    }

    [Fact]
    public void A_removal_that_did_not_happen_says_so_after_the_refresh()
    {
        ReplayAttempt attempt = Attempt(1);
        var history = new FakeHistory(attempt) { RemoveResult = false };
        history.Removable.Add(attempt.AttemptId);
        var viewModel = Open(history);
        viewModel.ConfirmRemove = _ => true;

        viewModel.RemoveCommand.Execute(viewModel.Rows[0]);

        Assert.Equal("History entry was not removed. Check status and retry; if saving failed, check storage access.", viewModel.Notice);
    }

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    public void Deleting_an_original_needs_a_connection_and_the_workspaces_approval(bool connected, bool approved, bool deleted)
    {
        ReplayAttempt attempt = Attempt(1);
        var history = new FakeHistory(attempt) { IsConnected = connected };
        if (approved) history.Cleanable.Add(attempt.AttemptId);
        var deletions = new List<ReplayAttempt>();
        var viewModel = Open(history, deleteOriginal: target => { deletions.Add(target); return Task.CompletedTask; });

        viewModel.DeleteOriginalCommand.Execute(viewModel.Rows[0]);

        Assert.Equal(deleted ? [attempt] : [], deletions);
    }

    [Fact]
    public void After_disposing_workspace_changes_are_no_longer_followed()
    {
        var history = new FakeHistory(Attempt(1));
        var viewModel = Open(history);

        viewModel.Dispose();
        history.Attempts.Add(Attempt(2));
        history.Announce(nameof(IReplayHistorySource.Preferences));

        Assert.Single(viewModel.Rows);
    }

    [Fact]
    public void The_notice_shows_how_far_the_status_check_read_and_that_the_next_press_continues()
    {
        var history = new FakeHistory(Attempt(1));
        var viewModel = Open(history);

        history.StatusCheck = new(2_500, 2, true);
        history.Announce(nameof(IReplayHistorySource.StatusCheck));
        Assert.Equal("Checking status · 2,500 messages read in 2 replay destinations so far.", viewModel.Notice);

        history.StatusCheck = new(10_000, 1, false);
        history.Announce(nameof(IReplayHistorySource.StatusCheck));
        Assert.Equal("Status check paused after 10,000 messages in 1 replay destination; Check status continues from there.",
            viewModel.Notice);

        history.StatusCheck = null;
        history.Announce(nameof(IReplayHistorySource.StatusCheck));
        Assert.Equal(ObservedNotice, viewModel.Notice);
    }

    // Yesterday, as Now sees it: three replays sent 10:05–10:30 and two sent 14:12–14:14.
    private static DateTimeOffset At(int hour, int minute) => new(Now.Date.AddDays(-1).AddHours(hour).AddMinutes(minute), TimeSpan.Zero);

    private static readonly EntityAddress Orders = new(EntityKind.Queue, "orders");

    // A complete one-press check of the orders queue, half an hour ago unless given.
    private static ReplayObservation Seen(params ReplayLocation[] locations) => Checked(Now.AddMinutes(-30), locations);

    private static ReplayObservation Checked(DateTimeOffset at, params ReplayLocation[] locations) =>
        new(at, true, 1, 10, locations, ReadSources: [Orders]);

    private static ReplayLocation ActiveCopy(DateTimeOffset? expires) => new(Orders, MessageBucket.Active, "Main queue", 30, expires);

    private static FakeHistory SentYesterday() => new(
        Attempt(1) with { SentAtUtc = At(10, 5), Observation = Seen(new ReplayLocation(Orders, MessageBucket.DeadLetter, "DLQ")) },
        Attempt(2) with { SentAtUtc = At(10, 20), Observation = Seen(ActiveCopy(DateTimeOffset.MaxValue)) },
        // Seen with a long time to live, then found gone.
        (Attempt(3) with { SentAtUtc = At(10, 30) }).Observed(Checked(Now.AddHours(-2), ActiveCopy(DateTimeOffset.MaxValue))).Observed(Seen()),
        Attempt(4) with { SentAtUtc = At(14, 12) },
        Attempt(5) with { SentAtUtc = At(14, 14) });

    private static string[] Ids(IEnumerable<ReplayHistoryRow> rows) => rows.Select(row => row.OriginalMessageId).ToArray();

    [Fact]
    public void A_chosen_window_selects_the_replays_sent_in_it_with_their_states()
    {
        var viewModel = Open(SentYesterday());
        Assert.Equal("", viewModel.WindowSummary);

        viewModel.TimeWindow.Choose(new(At(10, 5), At(10, 30)));

        Assert.Equal(["order-1", "order-2", "order-3"], Ids(viewModel.SelectedRows));
        Assert.Same(viewModel.SelectedRows[0], viewModel.SelectedRow);
        Assert.Equal("3 replays · 1 back in DLQ · 1 still active · 1 not found · checked 09:00 UTC", viewModel.WindowSummary);

        viewModel.TimeWindow.Choose(new(At(14, 12), At(14, 14)));
        Assert.Equal("2 replays · 2 not checked", viewModel.WindowSummary);
    }

    [Fact]
    public void A_window_counts_a_replay_never_seen_in_its_destination_apart_from_one_not_found()
    {
        var history = SentYesterday();
        history.Attempts[2] = (Attempt(3) with { SentAtUtc = At(10, 30) }).Observed(Seen());
        var viewModel = Open(history);

        viewModel.TimeWindow.Choose(new(At(10, 5), At(10, 30)));

        Assert.Equal("3 replays · 1 back in DLQ · 1 still active · 1 never seen · checked 09:00 UTC", viewModel.WindowSummary);
    }

    [Fact]
    public void A_replay_seen_only_by_a_paused_check_says_its_absence_proves_nothing()
    {
        var history = SentYesterday();
        history.Attempts[2] = (Attempt(3) with { SentAtUtc = At(10, 30) })
            .Observed(Checked(Now.AddHours(-2), ActiveCopy(DateTimeOffset.MaxValue)) with { IsComplete = false, Limitation = "Paused." })
            .Observed(Seen());
        var viewModel = Open(history);

        var row = viewModel.Rows.Single(candidate => candidate.OriginalMessageId == "order-3");

        Assert.Equal("Not found", row.Observation);
        Assert.Equal("The replay was not seen by a complete check while it could still be processed, so its absence proves nothing.",
            row.ObservationReason);
        Assert.Contains("Delete original stays unavailable", row.Detail);
        Assert.False(row.CanDeleteOriginal);
    }

    [Theory]
    [InlineData(-60, "Its time to live ended ")]
    [InlineData(null, "It was seen before the app recorded time to live, so its absence does not prove it was processed.")]
    public void A_window_counts_a_replay_whose_seen_copy_may_have_expired_before_the_check_apart_from_one_not_found(
        int? expiresInMinutes, string reason)
    {
        var history = SentYesterday();
        history.Attempts[2] = (Attempt(3) with { SentAtUtc = At(10, 30) })
            .Observed(Checked(Now.AddHours(-2), ActiveCopy(expiresInMinutes is { } minutes ? Now.AddMinutes(minutes) : null)))
            .Observed(Seen());
        var viewModel = Open(history);

        viewModel.TimeWindow.Choose(new(At(10, 5), At(10, 30)));

        Assert.Equal("3 replays · 1 back in DLQ · 1 still active · 1 may have expired · checked 09:00 UTC", viewModel.WindowSummary);
        var row = viewModel.Rows.Single(candidate => candidate.OriginalMessageId == "order-3");
        Assert.Equal("May have expired", row.Observation);
        Assert.StartsWith(reason, row.ObservationReason);
    }

    [Fact]
    public void Find_replays_in_window_and_check_status_of_window_act_on_the_selected_rows_only()
    {
        var history = SentYesterday();
        var searches = new List<IReadOnlyList<string>>();
        var checks = new List<IReadOnlyList<ReplayAttempt>>();
        var viewModel = Open(history, find: ids => { searches.Add(ids); return Task.CompletedTask; },
            checkAttempts: attempts => { checks.Add(attempts); return Task.CompletedTask; });
        Assert.False(viewModel.FindWindowCommand.CanExecute(null));
        Assert.False(viewModel.CheckWindowCommand.CanExecute(null));

        viewModel.TimeWindow.Choose(new(At(10, 5), At(10, 30)));
        viewModel.SelectRows([viewModel.Rows[0], viewModel.Rows[2]]);
        viewModel.FindWindowCommand.Execute(null);
        viewModel.CheckWindowCommand.Execute(null);
        viewModel.CheckStatusCommand.Execute(null);

        Assert.Equal([["order-1-replay-1", "order-3-replay-1"]], searches);
        Assert.Equal([["order-1", "order-3"], ["order-1", "order-2", "order-3", "order-4", "order-5"]],
            checks.Select(attempts => attempts.Select(attempt => attempt.OriginalMessageId)));
        Assert.Equal("2 replays · 1 back in DLQ · 1 not found · checked 09:00 UTC", viewModel.WindowSummary);
    }

    [Fact]
    public void Any_time_removes_the_sent_window_and_keeps_the_rows_it_selected()
    {
        var viewModel = Open(SentYesterday());
        viewModel.TimeWindow.Choose(new(At(10, 5), At(10, 30)));
        var selected = viewModel.SelectedRows;
        Assert.NotEmpty(selected);

        var announced = new List<string?>();
        viewModel.PropertyChanged += (_, e) => announced.Add(e.PropertyName);
        bool commandsChanged = false;
        viewModel.FindWindowCommand.CanExecuteChanged += (_, _) => commandsChanged = true;

        viewModel.TimeWindow.Clear(); // The Any time chip.

        Assert.Contains(nameof(ReplayHistoryViewModel.WindowSummary), announced);
        Assert.True(commandsChanged);
        Assert.False(viewModel.FindWindowCommand.CanExecute(null));
        Assert.True(viewModel.TimeWindow.AnyTime.IsCurrent);
        Assert.Equal("Sent (UTC) : Any time", viewModel.TimeWindowPillLabel);
        Assert.Equal("", viewModel.WindowSummary);
        Assert.Equal(selected, viewModel.SelectedRows);
    }

    [Fact]
    public void Filters_offer_the_replay_properties_hide_other_rows_and_leave_them_out_of_windows_and_actions()
    {
        var history = SentYesterday();
        var checks = new List<IReadOnlyList<ReplayAttempt>>();
        var viewModel = Open(history, checkAttempts: attempts => { checks.Add(attempts); return Task.CompletedTask; });
        viewModel.TimeWindow.Choose(new(At(10, 5), At(10, 30)));
        Assert.Equal("", viewModel.FilterSummary);
        Assert.Equal("Sent (UTC) : 10:05–10:30", viewModel.TimeWindowPillLabel);

        viewModel.Filters.BeginAdd();
        Assert.Equal(["Observed", "Original source", "Send status", "Original"], viewModel.Filters.Properties.Select(property => property.Label));
        viewModel.Filters.EditProperty = viewModel.Filters.Properties[0];
        Assert.Equal([("not checked", 2), ("back in DLQ", 1), ("not found", 1), ("still active", 1)],
            viewModel.Filters.EditValues.Select(value => (value.Value, value.Count)));
        viewModel.Filters.EditValues.Single(value => value.Value == "not checked").IsChecked = true;
        viewModel.Filters.Apply();

        Assert.Equal(["order-4", "order-5"], Ids(viewModel.Rows));
        Assert.Equal("5 replays · 2 match", viewModel.FilterSummary);
        Assert.Empty(viewModel.SelectedRows);
        Assert.True(viewModel.HasRows);

        viewModel.CheckStatusCommand.Execute(null);
        Assert.Equal(["order-4", "order-5"], checks.Single().Select(attempt => attempt.OriginalMessageId));
    }

    [Fact]
    public void Send_and_check_times_show_on_two_lines()
    {
        var viewModel = Open(SentYesterday());

        var row = viewModel.Rows[0];
        string sentDate = DateDisplay.Date(row.Attempt.SentAtUtc!.Value.DateTime, row.Preferences.DateFormat);
        string checkedDate = DateDisplay.Date(row.Attempt.Observation!.CheckedAtUtc.DateTime, row.Preferences.DateFormat);

        Assert.Equal($"Sent {sentDate}\n10:05:00 UTC · Accepted", row.Sent);
        Assert.Equal($"Checked {checkedDate}\n09:00:00 UTC", row.ObservationTime);
    }

    [Fact]
    public void The_selection_survives_a_refreshed_history()
    {
        var history = SentYesterday();
        var viewModel = Open(history);
        viewModel.TimeWindow.Choose(new(At(10, 5), At(10, 30)));
        viewModel.SelectRows([viewModel.Rows[1], viewModel.Rows[2]]);

        history.Attempts[1] = history.Attempts[1] with { Observation = null };
        history.Announce(nameof(IReplayHistorySource.CurrentReplayHistory));

        Assert.Equal(["order-2", "order-3"], Ids(viewModel.SelectedRows));
        Assert.All(viewModel.SelectedRows, row => Assert.Contains(row, viewModel.Rows));
        Assert.Equal("2 replays · 1 not found · 1 not checked · checked 09:00 UTC", viewModel.WindowSummary);
    }

    private static ReplayHistoryViewModel Open(FakeHistory history, Func<IReadOnlyList<string>, Task>? find = null,
        Func<ReplayAttempt, Task>? findOriginal = null, Func<ReplayAttempt, Task>? deleteOriginal = null,
        Func<Task>? checkStatus = null, Action<string>? copyText = null, Action<Action>? onUiThread = null,
        Func<IReadOnlyList<ReplayAttempt>, Task>? checkAttempts = null) =>
        new(history, find ?? (_ => Task.CompletedTask), findOriginal ?? (_ => Task.CompletedTask),
            deleteOriginal ?? (_ => Task.CompletedTask),
            checkAttempts ?? (checkStatus is null ? _ => Task.CompletedTask : _ => checkStatus()), copyText ?? (_ => { }),
            onUiThread ?? (run => run()));

    private static ReplayAttempt Attempt(int number, string? replayId = null)
    {
        var source = new EntityAddress(EntityKind.Queue, "orders");
        var family = new ReplayFamilyState(Guid.NewGuid(), new string('A', 64), $"order-{number}", source, 1);
        return new ReplayAttempt(Guid.NewGuid(), "local", "namespace", new ReplayReservation(family, replayId ?? $"order-{number}-replay-1"),
            source, number, family.RootFingerprint, $"order-{number}", Now, ReplaySendStatus.Confirmed, Now);
    }

    /// <summary>Stands in for the investigation workspace and records the history changes asked of it.</summary>
    private sealed class FakeHistory(params ReplayAttempt[] attempts) : ObservableObject, IReplayHistorySource
    {
        private InvestigationProfile profile = new("local", ConnectionProfileDefaults.LocalEmulator with { Name = "Local" }, "#0069FA");

        public List<ReplayAttempt> Attempts { get; } = [.. attempts];

        public HashSet<Guid> Removable { get; } = [];

        public HashSet<Guid> Cleanable { get; } = [];

        public List<ReplayAttempt> Removed { get; } = [];

        public List<string> Warnings { get; } = [];

        public bool RemoveResult { get; init; } = true;

        public WorkspacePreferences Preferences => new() { Profiles = [profile], SelectedProfileId = profile.Id };

        public InvestigationProfile SelectedProfile => profile;

        public bool IsConnected { get; set; } = true;

        public ReplayStatusCheck? StatusCheck { get; set; }

        public TimeProvider Clock { get; } = new FixedClock(Now);

        public IReadOnlyList<ReplayAttempt> CurrentReplayHistory => Attempts.ToArray();

        public bool CanRemoveReplayHistory(ReplayAttempt requested) => Removable.Contains(requested.AttemptId);

        public bool CanReviewReplayOriginalCleanup(ReplayAttempt requested) => Cleanable.Contains(requested.AttemptId);

        public Task<bool> RemoveReplayHistoryAsync(ReplayAttempt requested, CancellationToken cancellationToken = default)
        {
            if (RemoveResult)
            {
                Removed.Add(requested);
                Attempts.RemoveAll(attempt => attempt.AttemptId == requested.AttemptId);
            }
            return Task.FromResult(RemoveResult);
        }

        public void LogWarning(string message) => Warnings.Add(message);

        public void Select(InvestigationProfile selected) => profile = selected;

        public void Announce(string propertyName) => OnPropertyChanged(propertyName);
    }
}

/// <summary>A clock that always reads the same instant in UTC.</summary>
internal sealed class FixedClock(DateTimeOffset now) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => now;

    public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
}
