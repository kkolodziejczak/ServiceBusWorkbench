using System.Globalization;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ServiceBusWorkbench.Core.Investigation;

namespace ServiceBusWorkbench.Presentation.Investigation;

/// <summary>
/// The modeless Replay history list (Replay 32, 45 and 47). Rows are rebuilt from the workspace whenever its
/// preferences, connection or profile change, keeping the selected attempt. One action runs at a time; searching,
/// checking status and deleting an original are done by the caller.
/// </summary>
public sealed class ReplayHistoryViewModel : ObservableObject, IDisposable
{
    private const string WorkingNotice = "Local history. Observations are last checked states, not proof of API processing.";
    private const string ObservedNotice = "Last observed state; not proof of API processing.";
    private const string EmptyNotice = "No replay attempts have been saved for this connection. Replay history is local to this profile.";
    private const string FailedNotice = "Action could not complete. Check the connection, then retry the action.";
    private const string NotRemovedNotice = "History entry was not removed. Check status and retry; if saving failed, check storage access.";

    private readonly IReplayHistorySource source;
    private readonly Func<IReadOnlyList<string>, Task> find;
    private readonly Func<ReplayAttempt, Task> findOriginal;
    private readonly Func<ReplayAttempt, Task> deleteOriginal;
    private readonly Func<IReadOnlyList<ReplayAttempt>, Task> checkStatus;
    private readonly Action<string> copyText;
    private readonly Action<Action> onUiThread;
    private const string ObservedProperty = "history:observed";
    private const string SourceProperty = "history:source";
    private const string SendProperty = "history:send";
    private const string OriginalProperty = "history:original";

    private static readonly IReadOnlyList<FilterProperty> FilterProperties =
    [
        new(ObservedProperty, "Observed", "Replay"), new(SourceProperty, "Original source", "Replay"),
        new(SendProperty, "Send status", "Replay"), new(OriginalProperty, "Original", "Replay")
    ];

    private IReadOnlyList<ReplayHistoryRow> allRows = [];
    private IReadOnlyList<ReplayHistoryRow> rows = [];
    private string filterSummary = "";
    private ReplayHistoryRow? selectedRow;
    private IReadOnlyList<ReplayHistoryRow> selectedRows = [];
    private string summary = string.Empty;
    private string notice = WorkingNotice;
    private string profileColorHex = string.Empty;
    private bool isIdle = true;
    private string? actionNotice;

    /// <param name="checkStatus">Checks the status of the given attempts.</param>
    /// <param name="onUiThread">Runs an action on the UI thread, at once when already on it.</param>
    public ReplayHistoryViewModel(IReplayHistorySource source, Func<IReadOnlyList<string>, Task> find,
        Func<ReplayAttempt, Task> findOriginal, Func<ReplayAttempt, Task> deleteOriginal,
        Func<IReadOnlyList<ReplayAttempt>, Task> checkStatus,
        Action<string> copyText, Action<Action> onUiThread)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(find);
        ArgumentNullException.ThrowIfNull(findOriginal);
        ArgumentNullException.ThrowIfNull(deleteOriginal);
        ArgumentNullException.ThrowIfNull(checkStatus);
        ArgumentNullException.ThrowIfNull(copyText);
        ArgumentNullException.ThrowIfNull(onUiThread);
        this.source = source;
        this.find = find;
        this.findOriginal = findOriginal;
        this.deleteOriginal = deleteOriginal;
        this.checkStatus = checkStatus;
        this.copyText = copyText;
        this.onUiThread = onUiThread;
        // Async lambdas, like the event handlers they replace: an unexpected failure outside RunAsync's own handling
        // surfaces on the UI thread instead of disappearing with a discarded task.
        FindAllCommand = new RelayCommand(async () => await RunAsync(FindAllAsync), CanUseBroker);
        CheckStatusCommand = new RelayCommand(async () => await RunAsync(() => this.checkStatus(Rows.Select(row => row.Attempt).ToArray())),
            CanUseBroker);
        FindWindowCommand = new RelayCommand(async () => await RunAsync(() => this.find(
            SelectedRows.Select(row => row.MessageId).Distinct(StringComparer.Ordinal).ToArray())), CanUseWindow);
        CheckWindowCommand = new RelayCommand(async () => await RunAsync(() => this.checkStatus(
            SelectedRows.Select(row => row.Attempt).ToArray())), CanUseWindow);
        FindReplayCommand = new RelayCommand<ReplayHistoryRow>(async row => await FindReplayAsync(row));
        FindOriginalCommand = new RelayCommand<ReplayHistoryRow>(async row => await FindOriginalAsync(row));
        CopyOriginalIdCommand = new RelayCommand<ReplayHistoryRow>(row => CopyId(row?.OriginalMessageId));
        CopyReplayIdCommand = new RelayCommand<ReplayHistoryRow>(row => CopyId(row?.MessageId));
        RemoveCommand = new RelayCommand<ReplayHistoryRow>(async row => await RemoveAsync(row));
        DeleteOriginalCommand = new RelayCommand<ReplayHistoryRow>(async row => await DeleteOriginalAsync(row));
        Filters = new FilterBarViewModel(() => FilterProperties, id => allRows.Select(row => Text(row, id)));
        Filters.Changed += ShowFiltered;
        TimeWindow = new TimeWindowPicker(() => Rows.Select(Sent).ToArray(), () => source.Preferences, source.Clock,
            SelectWindow);
        TimeWindow.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(TimeWindowPicker.Span)) OnPropertyChanged(nameof(TimeWindowPillLabel));
            // Any time removes the window without choosing one, so the window's summary and actions follow here.
            if (e.PropertyName == nameof(TimeWindowPicker.Window))
            {
                OnPropertyChanged(nameof(WindowSummary));
                UpdateActions();
            }
        };
        source.PropertyChanged += SourceChanged;
        Refresh();
    }

    /// <summary>Asks whether to remove an attempt from local history; the argument is the question to show.</summary>
    public Func<string, bool> ConfirmRemove { get; set; } = _ => false;

    /// <summary>The saved attempts the filters show.</summary>
    public IReadOnlyList<ReplayHistoryRow> Rows { get => rows; private set => SetProperty(ref rows, value); }

    /// <summary>Time windows and filters are offered only when there are replays to pick from, shown or not.</summary>
    public bool HasRows => allRows.Count > 0;

    /// <summary>Filters 1: pills on observed state, original source, send status and original.</summary>
    public FilterBarViewModel Filters { get; }

    /// <summary>"412 replays · 318 match" while a filter is set.</summary>
    public string FilterSummary { get => filterSummary; private set => SetProperty(ref filterSummary, value); }

    /// <summary>The time window pill: "Sent (UTC) : 10:05–11:52", or "Any time" without a window.</summary>
    public string TimeWindowPillLabel => $"Sent ({TimeWindow.Zone}) : "
        + (TimeWindow.HasWindow ? $"{TimeWindow.StartLabel}–{TimeWindow.EndLabel}" : "Any time");

    public ReplayHistoryRow? SelectedRow
    {
        get => selectedRow;
        set => SetProperty(ref selectedRow, value);
    }

    /// <summary>The rows selected in the list: the chosen time window's, then as Shift+click and Ctrl+click change them.</summary>
    public IReadOnlyList<ReplayHistoryRow> SelectedRows
    {
        get => selectedRows;
        private set
        {
            if (SetProperty(ref selectedRows, value)) OnPropertyChanged(nameof(WindowSummary));
        }
    }

    /// <summary>Time windows 2: replays grouped by when they were sent, presets and From/To.</summary>
    public TimeWindowPicker TimeWindow { get; }

    /// <summary>"412 replays · 318 back in DLQ · 47 still active · checked 11:58 UTC" for the selected rows while a window is set.</summary>
    public string WindowSummary
    {
        get
        {
            if (!TimeWindow.HasWindow) return "";
            var parts = SelectedRows.Select(StateOf).GroupBy(state => state).OrderBy(group => group.Key)
                .Select(group => $"{group.Count().ToString("N0", CultureInfo.CurrentCulture)} {Describe(group.Key)}")
                .Prepend(Replays(SelectedRows.Count));
            if (SelectedRows.Select(row => row.Attempt.Observation?.CheckedAtUtc).Max() is { } checkedAt)
                parts = parts.Append($"checked {TimeWindow.Clock(checkedAt)} {TimeWindow.Zone}");
            return string.Join(" · ", parts);
        }
    }

    /// <summary>The profile name and the number of saved attempts.</summary>
    public string Summary
    {
        get => summary;
        private set => SetProperty(ref summary, value);
    }

    public string Notice
    {
        get => notice;
        private set => SetProperty(ref notice, value);
    }

    public string ProfileColorHex
    {
        get => profileColorHex;
        private set => SetProperty(ref profileColorHex, value);
    }

    /// <summary><c>false</c> while an action runs; the list and its actions are unavailable until it ends.</summary>
    public bool IsIdle
    {
        get => isIdle;
        private set => SetProperty(ref isIdle, value);
    }

    public RelayCommand FindAllCommand { get; }

    public RelayCommand CheckStatusCommand { get; }

    /// <summary>Find replays in window: shows the selected rows' replays in the main list.</summary>
    public RelayCommand FindWindowCommand { get; }

    /// <summary>Check status of window: checks the selected rows only.</summary>
    public RelayCommand CheckWindowCommand { get; }

    public RelayCommand<ReplayHistoryRow> FindReplayCommand { get; }

    public RelayCommand<ReplayHistoryRow> FindOriginalCommand { get; }

    public RelayCommand<ReplayHistoryRow> CopyOriginalIdCommand { get; }

    public RelayCommand<ReplayHistoryRow> CopyReplayIdCommand { get; }

    public RelayCommand<ReplayHistoryRow> RemoveCommand { get; }

    public RelayCommand<ReplayHistoryRow> DeleteOriginalCommand { get; }

    /// <summary>Takes the list's selection, as Shift+click and Ctrl+click leave it.</summary>
    public void SelectRows(IEnumerable<ReplayHistoryRow> selection)
    {
        var ids = selection.Select(row => row.Attempt.AttemptId).ToHashSet();
        SelectedRows = Rows.Where(row => ids.Contains(row.Attempt.AttemptId)).ToArray();
        UpdateActions();
    }

    /// <summary>Stops following the workspace; call it when the window closes.</summary>
    public void Dispose() => source.PropertyChanged -= SourceChanged;

    private bool CanUseBroker() => IsIdle && source.IsConnected && Rows.Count > 0;

    private ReplayHistoryRow[] Shown(IReadOnlyList<ReplayHistoryRow> all)
    {
        var shown = all.Where(row => Filters.Matches(id => Text(row, id))).ToArray();
        FilterSummary = Filters.HasFilters ? $"{Replays(all.Count)} · {shown.Length.ToString("N0", CultureInfo.CurrentCulture)} match" : "";
        return shown;
    }

    // A filter change shows fewer or more rows; the selection keeps only rows still shown.
    private void ShowFiltered()
    {
        Rows = Shown(allRows);
        SelectRows(SelectedRows);
        if (SelectedRow is { } focused && !Rows.Contains(focused)) SelectedRow = SelectedRows.FirstOrDefault() ?? Rows.FirstOrDefault();
        TimeWindow.Recompute();
        OnPropertyChanged(nameof(WindowSummary));
    }

    private static string? Text(ReplayHistoryRow row, string id) => id switch
    {
        ObservedProperty => Describe(StateOf(row)),
        SourceProperty => row.OriginalSourceText,
        SendProperty => row.SendText,
        OriginalProperty => row.Original,
        _ => null
    };

    private bool CanUseWindow() => CanUseBroker() && TimeWindow.HasWindow && SelectedRows.Count > 0;

    private void SelectWindow(TimeWindow window)
    {
        SelectRows(Rows.Where(row => window.Contains(Sent(row))));
        if (SelectedRow is null || !SelectedRows.Contains(SelectedRow)) SelectedRow = SelectedRows.FirstOrDefault();
    }

    private static DateTimeOffset Sent(ReplayHistoryRow row) => row.Attempt.SentAtUtc ?? row.Attempt.RequestedAtUtc;

    private static string Replays(int count) => count == 1 ? "1 replay" : count.ToString("N0", CultureInfo.CurrentCulture) + " replays";

    /// <summary>What a replay's last check saw, in the order the window summary lists them.</summary>
    private enum ObservedState { BackInDeadLetter, StillActive, NotFound, MayHaveExpired, NeverSeen, NotChecked, Unavailable }

    private static ObservedState StateOf(ReplayHistoryRow row) => row.Attempt.Observation switch
    {
        null => ObservedState.NotChecked,
        _ when row.HasDeadLetterCopy => ObservedState.BackInDeadLetter,
        { Locations.Count: > 0 } => ObservedState.StillActive,
        { IsAbsent: true } when row.Attempt.CopyMayHaveExpired => ObservedState.MayHaveExpired,
        { IsAbsent: true } when row.Attempt.CopySeen => ObservedState.NotFound,
        { IsAbsent: true } => ObservedState.NeverSeen,
        _ => ObservedState.Unavailable
    };

    private static string Describe(ObservedState state) => state switch
    {
        ObservedState.BackInDeadLetter => "back in DLQ",
        ObservedState.StillActive => "still active",
        ObservedState.NotFound => "not found",
        ObservedState.MayHaveExpired => "may have expired",
        ObservedState.NeverSeen => "never seen",
        ObservedState.NotChecked => "not checked",
        _ => "unavailable"
    };

    private void SourceChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(IReplayHistorySource.Preferences) or nameof(IReplayHistorySource.IsConnected)
            or nameof(IReplayHistorySource.SelectedProfile) or nameof(IReplayHistorySource.CurrentReplayHistory)) onUiThread(Refresh);
        else if (e.PropertyName == nameof(IReplayHistorySource.StatusCheck)) onUiThread(ShowStatusCheck);
    }

    private void Refresh()
    {
        Guid? selectedId = SelectedRow?.Attempt.AttemptId;
        bool connected = source.IsConnected;
        ReplayHistoryRow[] refreshed = source.CurrentReplayHistory.Select(attempt => new ReplayHistoryRow(attempt,
            source.Preferences, source.CanRemoveReplayHistory(attempt), connected,
            connected && source.CanReviewReplayOriginalCleanup(attempt))).ToArray();
        InvestigationProfile profile = source.SelectedProfile;
        ProfileColorHex = profile.ColorHex;
        Summary = $"{profile.Connection.Name} · {refreshed.Length} attempts";
        Notice = actionNotice ?? StatusCheckNotice() ?? (refreshed.Length == 0 ? EmptyNotice : ObservedNotice);
        var selectedIds = SelectedRows.Select(row => row.Attempt.AttemptId).ToHashSet();
        allRows = refreshed;
        OnPropertyChanged(nameof(HasRows));
        Rows = Shown(refreshed);
        refreshed = Rows.ToArray();
        SelectedRow = refreshed.FirstOrDefault(row => row.Attempt.AttemptId == selectedId) ?? refreshed.FirstOrDefault();
        SelectedRows = selectedIds.Count == 0 ? SelectedRow is { } only ? [only] : []
            : refreshed.Where(row => selectedIds.Contains(row.Attempt.AttemptId)).ToArray();
        TimeWindow.Recompute();
        OnPropertyChanged(nameof(WindowSummary));
        OnPropertyChanged(nameof(TimeWindowPillLabel));
        UpdateActions();
    }

    private void ShowStatusCheck()
    {
        if (actionNotice is null) Notice = StatusCheckNotice() ?? (Rows.Count == 0 ? EmptyNotice : ObservedNotice);
    }

    private string? StatusCheckNotice()
    {
        if (source.StatusCheck is not { } check) return null;
        string read = check.ScannedDeliveries.ToString("N0", CultureInfo.InvariantCulture);
        string destinations = check.SourceCount == 1 ? "1 replay destination" : $"{check.SourceCount} replay destinations";
        return check.IsRunning ? $"Checking status · {read} messages read in {destinations} so far."
            : $"Status check paused after {read} messages in {destinations}; Check status continues from there.";
    }

    private void UpdateActions()
    {
        FindAllCommand.NotifyCanExecuteChanged();
        CheckStatusCommand.NotifyCanExecuteChanged();
        FindWindowCommand.NotifyCanExecuteChanged();
        CheckWindowCommand.NotifyCanExecuteChanged();
    }

    private Task FindAllAsync() =>
        find(Rows.Select(row => row.MessageId).Distinct(StringComparer.Ordinal).ToArray());

    private async Task RunAsync(Func<Task> action, bool requireConnection = true)
    {
        if (!IsIdle || (requireConnection && !source.IsConnected)) return;
        IsIdle = false;
        actionNotice = null;
        Notice = WorkingNotice;
        UpdateActions();
        try { await action(); }
        catch (OperationCanceledException) { }
        catch (Exception)
        {
            actionNotice = Notice = FailedNotice;
            source.LogWarning(FailedNotice);
        }
        finally
        {
            IsIdle = true;
            onUiThread(Refresh);
        }
    }

    private async Task FindReplayAsync(ReplayHistoryRow? row)
    {
        if (row is not null) await RunAsync(() => find([row.MessageId]));
    }

    private async Task FindOriginalAsync(ReplayHistoryRow? row)
    {
        if (row is not null) await RunAsync(() => findOriginal(row.Attempt));
    }

    private void CopyId(string? id)
    {
        if (id is null) return;
        try
        {
            copyText(id);
            Notice = "Message ID copied.";
        }
        catch (Exception)
        {
            Notice = "Could not copy the message ID. Select it and copy manually.";
        }
    }

    private async Task RemoveAsync(ReplayHistoryRow? row)
    {
        if (row is null || !IsIdle || !source.CanRemoveReplayHistory(row.Attempt)) return;
        await RunAsync(async () =>
        {
            if (!ConfirmRemove(RemoveQuestion(row))) return;
            if (!await source.RemoveReplayHistoryAsync(row.Attempt)) actionNotice = Notice = NotRemovedNotice;
        }, requireConnection: false);
    }

    private static string RemoveQuestion(ReplayHistoryRow row) => "Remove this replay from local history?\n\n" + row.MessageId
        + "\n\nNo Service Bus messages will be deleted. Internal replay safety records remain.";

    private async Task DeleteOriginalAsync(ReplayHistoryRow? row)
    {
        if (row is not null && source.IsConnected && source.CanReviewReplayOriginalCleanup(row.Attempt))
            await RunAsync(() => deleteOriginal(row.Attempt));
    }
}
