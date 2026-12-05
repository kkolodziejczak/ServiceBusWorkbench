using System.ComponentModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using ServiceBusWorkbench.Core.Investigation;

namespace ServiceBusWorkbench.Presentation.Investigation;

/// <summary>
/// Selects dead-letter messages by enqueue time (Time windows 1 v8): the picker only previews a window; Apply loads the
/// pages the window may be missing, checks exactly the messages inside it and makes it the list's window, and Cancel
/// puts back the window applied before. Any time previews no window, and Apply then removes the applied one and keeps
/// its checks (Time windows 3). While the list has more messages than are loaded, a note says so. Only the rows the
/// list's filters show count.
/// </summary>
public sealed class TimeWindowViewModel : ObservableObject
{
    private readonly InvestigationWorkspace workspace;
    private MessageBrowseWorkflow Browse => workspace.Browse;
    private CancellationTokenSource? loading;
    private TimeWindow? applied;
    private string? appliedPreset;
    private (EntityNode? Entity, bool DeadLetter, long Connection) scope;
    private bool cancelled;
    private bool isAvailable;
    private int loaded;

    public TimeWindowViewModel(InvestigationWorkspace workspace, MessageListFilterViewModel filters)
    {
        this.workspace = workspace ?? throw new ArgumentNullException(nameof(workspace));
        ArgumentNullException.ThrowIfNull(filters);
        // Choosing in the picker is a preview; the list changes only on Apply.
        Picker = new TimeWindowPicker(Times, () => workspace.Preferences, workspace.Clock, _ => { });
        Picker.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(TimeWindowPicker.Window) or nameof(TimeWindowPicker.HasInputError))
                OnPropertyChanged(nameof(CanApply));
        };
        Browse.PropertyChanged += BrowseChanged;
        workspace.PropertyChanged += WorkspaceChanged;
        filters.Applied += Recompute;
        scope = ListScope();
        IsAvailable = Times().Count > 0;
    }

    public TimeWindowPicker Picker { get; }

    /// <summary>Only a dead-letter list with loaded messages has time windows.</summary>
    public bool IsAvailable { get => isAvailable; private set => SetProperty(ref isAvailable, value); }

    /// <summary>Whether a window has been applied to the list.</summary>
    public bool HasWindow => applied is not null;

    /// <summary>"40 selected · 10:00–10:39 UTC" while a window is applied.</summary>
    public string Summary => applied is null ? ""
        : $"{Browse.SelectedCount.ToString("N0", CultureInfo.CurrentCulture)} selected · {Span(applied)}";

    /// <summary>The time window pill: "Enqueued (UTC) : 10:02–10:21", or "Any time" without an applied window.</summary>
    public string PillLabel => $"Enqueued ({Picker.Zone}) : "
        + (applied is null ? "Any time" : $"{Picker.Clock(applied.Start)}–{Picker.Clock(applied.End)}");

    /// <summary>
    /// "50 of 412 messages loaded, so this window may be missing some. Apply loads them." while the list has more
    /// messages than are loaded; without a DLQ count above the loaded ones it gives only the loaded count. Null once
    /// everything is loaded.
    /// </summary>
    public string? LoadedNote
    {
        get
        {
            if (!Browse.HasMore) return null;
            int count = Browse.Messages.Count;
            string total = Browse.DeadLetterTotal is { } dlq && dlq > count
                ? $" of {dlq.ToString("N0", CultureInfo.CurrentCulture)}" : "";
            return $"{count.ToString("N0", CultureInfo.CurrentCulture)}{total} messages loaded, so this window may be missing some. Apply loads them.";
        }
    }

    public bool IsLoading => loading is not null;

    /// <summary>How many messages are loaded while Apply reads more.</summary>
    public int Loaded { get => loaded; private set => SetProperty(ref loaded, value); }

    /// <summary>
    /// The panel opens on the applied window. Without one it previews today, or, when no loaded message is from today,
    /// the day of the newest loaded message, so the strip is not stretched over empty days.
    /// </summary>
    public void Open()
    {
        if (applied is not null) return;
        var today = Picker.Today;
        var times = Times();
        Picker.Choose(times.Count == 0 || times.Any(today.Contains) ? today : Picker.DayOf(times.Max()));
    }

    /// <summary>Apply is offered for a window while From and To are times, or for Any time while a window is applied,
    /// and no other read of the list runs.</summary>
    public bool CanApply => loading is null && (Picker.Window is not null || applied is not null) && !Picker.HasInputError
        && !Browse.IsBusy;

    /// <summary>
    /// Loads the rest of the list, then checks the window's messages and makes it the list's window. A DLQ is in
    /// dead-letter order, not enqueue order: a message enqueued inside the window can be dead-lettered after any number
    /// of later ones, so only the whole list proves the window complete. Stopped, it applies the window to what is
    /// loaded and the loaded note stays. It applies
    /// nothing when cancelled, when a page fails or when the list changes while it loads, and it does not start while
    /// another read runs. The window is read after each page, so the one shown when loading ends is applied.
    /// </summary>
    /// <returns>Whether the window was applied.</returns>
    public async Task<bool> ApplyAsync()
    {
        if (!CanApply) return false;
        if (Picker.Window is null)
        {
            RemoveWindow();
            return true;
        }
        using var stop = new CancellationTokenSource();
        loading = stop;
        cancelled = false;
        Loaded = Browse.Messages.Count;
        AnnounceLoading();
        PagesLoaded end;
        try
        {
            // The whole list is read, so each page is as large as a read may be.
            end = await Browse.LoadPagesAsync(_ =>
            {
                Loaded = Browse.Messages.Count;
                return true;
            }, stop.Token, () => DeliveryPager.MaximumPageSize);
        }
        finally
        {
            loading = null;
            AnnounceLoading();
        }
        if (cancelled || end == PagesLoaded.Interrupted || Picker.Window is not { } window || Picker.HasInputError) return false;
        Apply(window);
        return true;
    }

    private void AnnounceLoading()
    {
        OnPropertyChanged(nameof(IsLoading));
        OnPropertyChanged(nameof(CanApply));
    }

    /// <summary>Ends Apply after the page being read.</summary>
    public void StopLoading() => loading?.Cancel();

    /// <summary>Stops any loading without applying, and puts back the window applied before, or none.</summary>
    public void Cancel()
    {
        cancelled = true;
        StopLoading();
        if (applied is null) Picker.Clear();
        else Picker.Choose(applied, appliedPreset);
    }

    private void Apply(TimeWindow window)
    {
        applied = window;
        appliedPreset = Picker.Preset;
        Browse.SetChecked(row => Enqueued(row) is { } time && window.Contains(time));
        OnPropertyChanged(nameof(HasWindow));
        OnPropertyChanged(nameof(Summary));
        OnPropertyChanged(nameof(PillLabel));
    }

    // Any time: the list has no window any more, and the messages it checked stay checked.
    private void RemoveWindow()
    {
        applied = null;
        appliedPreset = null;
        OnPropertyChanged(nameof(HasWindow));
        OnPropertyChanged(nameof(Summary));
        OnPropertyChanged(nameof(PillLabel));
        OnPropertyChanged(nameof(CanApply));
    }

    private string Span(TimeWindow window) => $"{Picker.Clock(window.Start)}–{Picker.Clock(window.End)} {Picker.Zone}";

    private IReadOnlyList<DateTimeOffset> Times() => Browse.IsDeadLetter
        ? Browse.Messages.Where(row => !row.IsFilteredOut).Select(Enqueued).OfType<DateTimeOffset>().ToArray() : [];

    private void Recompute()
    {
        Picker.Recompute();
        IsAvailable = Times().Count > 0;
    }

    // The list's entity, bucket and connection; disconnecting, also to switch profile, leaves no entity.
    private (EntityNode? Entity, bool DeadLetter, long Connection) ListScope() =>
        (Browse.SelectedEntity, Browse.IsDeadLetter, Browse.DiscoveryGeneration);

    /// <summary>Another list forgets the window applied to the last one and its preview.</summary>
    private void ForgetWindowOfOtherList()
    {
        var current = ListScope();
        if (current == scope) return;
        scope = current;
        if (applied is null && Picker.Window is null) return;
        applied = null;
        Picker.Clear();
        OnPropertyChanged(nameof(HasWindow));
        OnPropertyChanged(nameof(Summary));
        OnPropertyChanged(nameof(PillLabel));
    }

    private void BrowseChanged(object? sender, PropertyChangedEventArgs e)
    {
        ForgetWindowOfOtherList();
        // A changed list is filtered first; the strip follows on the filters' Applied, once per read.
        if (e.PropertyName == nameof(MessageBrowseWorkflow.SelectedCount)) OnPropertyChanged(nameof(Summary));
        else if (e.PropertyName == nameof(MessageBrowseWorkflow.IsBusy)) OnPropertyChanged(nameof(CanApply));
        if (e.PropertyName is nameof(MessageBrowseWorkflow.CountSummary) or nameof(MessageBrowseWorkflow.CanLoadMore))
            OnPropertyChanged(nameof(LoadedNote));
    }

    private void WorkspaceChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(InvestigationWorkspace.Preferences)) return;
        Picker.Recompute();
        OnPropertyChanged(nameof(Summary));
        OnPropertyChanged(nameof(PillLabel));
    }

    private static DateTimeOffset? Enqueued(MessageRow row) => row.Delivery.Message.EnqueuedTime;
}
