using System.ComponentModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;

namespace ServiceBusWorkbench.Presentation.Investigation;

/// <summary>
/// Selects dead-letter messages by enqueue time (Time windows 1): a chosen window checks exactly the loaded messages
/// inside it, and Load and select window loads pages until one ends after the window. While more messages can be
/// loaded, a note says only the loaded ones are shown. Only the rows the list's filters show count.
/// </summary>
public sealed class TimeWindowViewModel : ObservableObject
{
    private readonly InvestigationWorkspace workspace;
    private MessageBrowseWorkflow Browse => workspace.Browse;
    private CancellationTokenSource? loading;
    private bool isAvailable;
    private int loaded;

    public TimeWindowViewModel(InvestigationWorkspace workspace, MessageListFilterViewModel filters)
    {
        this.workspace = workspace ?? throw new ArgumentNullException(nameof(workspace));
        ArgumentNullException.ThrowIfNull(filters);
        Picker = new TimeWindowPicker(Times, () => workspace.Preferences, workspace.Clock,
            window => Browse.SetChecked(row => Enqueued(row) is { } time && window.Contains(time)));
        Picker.PropertyChanged += PickerChanged;
        Browse.PropertyChanged += BrowseChanged;
        workspace.PropertyChanged += WorkspaceChanged;
        filters.Applied += Recompute;
        IsAvailable = Times().Count > 0;
    }

    public TimeWindowPicker Picker { get; }

    /// <summary>Only a dead-letter list with loaded messages has time windows.</summary>
    public bool IsAvailable { get => isAvailable; private set => SetProperty(ref isAvailable, value); }

    public bool HasWindow => Picker.HasWindow;

    /// <summary>"40 selected · 10:00–10:39 UTC" while a window is set.</summary>
    public string Summary => Picker.HasWindow
        ? $"{Browse.SelectedCount.ToString("N0", CultureInfo.CurrentCulture)} selected · {Picker.Span}" : "";

    /// <summary>The time window pill: "Enqueued (UTC) : 10:02–10:21", or "Any time" without a window.</summary>
    public string PillLabel => $"Enqueued ({Picker.Zone}) : "
        + (Picker.HasWindow ? $"{Picker.StartLabel}–{Picker.EndLabel}" : "Any time");

    /// <summary>
    /// "Only the 25 loaded messages are shown. …" while the list can load more, so the strip and a chosen window are not
    /// taken for the whole queue; null once everything is loaded.
    /// </summary>
    public string? LoadedNote => Browse.HasMore
        ? $"Only the {Browse.Messages.Count.ToString("N0", CultureInfo.CurrentCulture)} loaded messages are shown. Load and select window loads the rest of the window."
        : null;

    public bool IsLoading => loading is not null;

    /// <summary>How many messages are loaded while Load and select window reads more.</summary>
    public int Loaded { get => loaded; private set => SetProperty(ref loaded, value); }

    /// <summary>Loads pages until one has no message at or before the window's end, then checks the window's messages.</summary>
    public async Task SelectAllInWindowAsync()
    {
        if (Picker.Window is not { } window || loading is not null) return;
        using var stop = new CancellationTokenSource();
        loading = stop;
        OnPropertyChanged(nameof(IsLoading));
        try
        {
            await Browse.LoadPagesAsync(added =>
            {
                Loaded = Browse.Messages.Count;
                return added.Any(row => Enqueued(row) <= window.End);
            }, stop.Token);
        }
        finally
        {
            loading = null;
            OnPropertyChanged(nameof(IsLoading));
            if (Picker.Window is { } current) Picker.Choose(current);
        }
    }

    /// <summary>Ends Load and select window after the page being read.</summary>
    public void StopLoading() => loading?.Cancel();

    private IReadOnlyList<DateTimeOffset> Times() => Browse.IsDeadLetter
        ? Browse.Messages.Where(row => !row.IsFilteredOut).Select(Enqueued).OfType<DateTimeOffset>().ToArray() : [];

    private void Recompute()
    {
        Picker.Recompute();
        IsAvailable = Times().Count > 0;
    }

    private void PickerChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(TimeWindowPicker.HasWindow)) OnPropertyChanged(nameof(HasWindow));
        else if (e.PropertyName == nameof(TimeWindowPicker.Span))
        {
            OnPropertyChanged(nameof(Summary));
            OnPropertyChanged(nameof(PillLabel));
        }
    }

    private void BrowseChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MessageBrowseWorkflow.CountSummary)) Recompute();
        if (e.PropertyName is nameof(MessageBrowseWorkflow.CountSummary) or nameof(MessageBrowseWorkflow.CanLoadMore))
            OnPropertyChanged(nameof(LoadedNote));
        else if (e.PropertyName == nameof(MessageBrowseWorkflow.SelectedCount)) OnPropertyChanged(nameof(Summary));
    }

    private void WorkspaceChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(InvestigationWorkspace.Preferences)) Picker.Recompute();
    }

    private static DateTimeOffset? Enqueued(MessageRow row) => row.Delivery.Message.EnqueuedTime;
}
