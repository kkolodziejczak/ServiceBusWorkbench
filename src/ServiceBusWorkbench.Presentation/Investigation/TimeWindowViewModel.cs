using System.ComponentModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;

namespace ServiceBusWorkbench.Presentation.Investigation;

/// <summary>
/// Selects dead-letter messages by enqueue time (Time windows 1): a chosen window checks exactly the loaded messages
/// inside it, and Select all in window loads pages until one ends after the window.
/// </summary>
public sealed class TimeWindowViewModel : ObservableObject
{
    private readonly InvestigationWorkspace workspace;
    private MessageBrowseWorkflow Browse => workspace.Browse;
    private bool isAvailable, isLoading, stopLoading;
    private int loaded;

    public TimeWindowViewModel(InvestigationWorkspace workspace)
    {
        this.workspace = workspace ?? throw new ArgumentNullException(nameof(workspace));
        Picker = new TimeWindowPicker(Times, () => workspace.Preferences, workspace.Clock,
            count => count.ToString("N0", CultureInfo.CurrentCulture),
            window => Browse.SetChecked(row => Enqueued(row) is { } time && window.Contains(time)));
        Picker.PropertyChanged += PickerChanged;
        Browse.PropertyChanged += BrowseChanged;
        workspace.PropertyChanged += WorkspaceChanged;
        IsAvailable = Times().Count > 0;
    }

    public TimeWindowPicker Picker { get; }

    /// <summary>Only a dead-letter list with loaded messages has time windows.</summary>
    public bool IsAvailable { get => isAvailable; private set => SetProperty(ref isAvailable, value); }

    public bool HasWindow => Picker.HasWindow;

    /// <summary>"40 selected · 10:00–10:39 UTC" while a window is set.</summary>
    public string Summary => Picker.HasWindow
        ? $"{Browse.SelectedCount.ToString("N0", CultureInfo.CurrentCulture)} selected · {Picker.Span}" : "";

    public bool IsLoading { get => isLoading; private set => SetProperty(ref isLoading, value); }

    /// <summary>How many messages are loaded while Select all in window reads more.</summary>
    public int Loaded { get => loaded; private set => SetProperty(ref loaded, value); }

    /// <summary>Loads pages until one has no message at or before the window's end, then checks the window's messages.</summary>
    public async Task SelectAllInWindowAsync()
    {
        if (Picker.Window is not { } window || IsLoading) return;
        IsLoading = true;
        stopLoading = false;
        try
        {
            while (!stopLoading && Browse.CanLoadMore)
            {
                var before = Browse.Messages.Select(row => row.Key).ToHashSet();
                await Browse.LoadMoreAsync();
                Loaded = Browse.Messages.Count;
                if (!Browse.Messages.Any(row => !before.Contains(row.Key) && Enqueued(row) <= window.End)) break;
            }
        }
        finally
        {
            IsLoading = false;
            if (Picker.Window is { } current) Picker.Choose(current);
        }
    }

    /// <summary>Ends Select all in window after the page being read.</summary>
    public void StopLoading() => stopLoading = true;

    private IReadOnlyList<DateTimeOffset> Times() =>
        Browse.IsDeadLetter ? Browse.Messages.Select(Enqueued).OfType<DateTimeOffset>().ToArray() : [];

    private void PickerChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(TimeWindowPicker.HasWindow)) OnPropertyChanged(nameof(HasWindow));
        else if (e.PropertyName == nameof(TimeWindowPicker.Span)) OnPropertyChanged(nameof(Summary));
    }

    private void BrowseChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MessageBrowseWorkflow.CountSummary))
        {
            Picker.Recompute();
            IsAvailable = Times().Count > 0;
        }
        else if (e.PropertyName == nameof(MessageBrowseWorkflow.SelectedCount)) OnPropertyChanged(nameof(Summary));
    }

    private void WorkspaceChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(InvestigationWorkspace.Preferences)) Picker.Recompute();
    }

    private static DateTimeOffset? Enqueued(MessageRow row) => row.Delivery.Message.EnqueuedTime;
}
