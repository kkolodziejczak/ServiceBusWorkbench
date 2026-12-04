using System.ComponentModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;

namespace ServiceBusWorkbench.Presentation.Investigation;

/// <summary>
/// Filters the shown message list, browsed or searched, by any system or application property (Filters 1). Rows that
/// do not match are hidden and unchecked; only loaded messages are filtered, and Load all reads every page.
/// </summary>
public sealed class MessageListFilterViewModel : ObservableObject
{
    private readonly InvestigationWorkspace workspace;
    private CancellationTokenSource? loading;
    private string summary = "";
    private bool applying;
    private int loaded;

    public MessageListFilterViewModel(InvestigationWorkspace workspace)
    {
        this.workspace = workspace ?? throw new ArgumentNullException(nameof(workspace));
        Bar = new FilterBarViewModel(Properties, id => Surface.Messages.Select(row => Text(row, id)));
        Bar.Changed += Apply;
        workspace.Browse.PropertyChanged += ListChanged;
        workspace.Search.PropertyChanged += ListChanged;
        workspace.PropertyChanged += WorkspaceChanged;
    }

    /// <summary>Raised after the rows' visibility was worked out again.</summary>
    public event Action? Applied;

    public FilterBarViewModel Bar { get; }

    /// <summary>"120 loaded · 33 match" while a filter is set.</summary>
    public string Summary { get => summary; private set => SetProperty(ref summary, value); }

    public bool IsLoadingAll => loading is not null;

    /// <summary>How many messages are loaded while Load all reads more.</summary>
    public int Loaded { get => loaded; private set => SetProperty(ref loaded, value); }

    /// <summary>Load all is offered for a browsed list with more pages.</summary>
    public bool CanLoadAll => !Surface.IsSearch && workspace.Browse.CanLoadMore;

    private InvestigationSurface Surface => workspace.Surface;

    /// <summary>Reads every remaining page of the browsed list until there are no more or <see cref="StopLoading"/>.</summary>
    public async Task LoadAllAsync()
    {
        if (loading is not null || !CanLoadAll) return;
        using var stop = new CancellationTokenSource();
        loading = stop;
        OnPropertyChanged(nameof(IsLoadingAll));
        try
        {
            await workspace.Browse.LoadPagesAsync(_ =>
            {
                Loaded = workspace.Browse.Messages.Count;
                return true;
            }, stop.Token);
        }
        finally
        {
            loading = null;
            OnPropertyChanged(nameof(IsLoadingAll));
            OnPropertyChanged(nameof(CanLoadAll));
        }
    }

    /// <summary>Ends Load all after the page being read.</summary>
    public void StopLoading() => loading?.Cancel();

    /// <summary>
    /// The standard properties and the application properties loaded rows have; Event shows Subject again, and the
    /// enqueue time has the time window.
    /// </summary>
    private IReadOnlyList<FilterProperty> Properties() => MessageColumnCatalog.Discover(Surface.Messages, [])
        .Where(column => column.Id is not (MessageColumnCatalog.Event or MessageColumnCatalog.Enqueued))
        .Select(column => new FilterProperty(column.Id, column.Label, column.Section)).ToArray();

    private string? Text(MessageRow row, string id) => MessageColumnCatalog.Value(row.Delivery.Message, id) is { } value
        ? MessageColumnCatalog.Format(value, workspace.Preferences) : null;

    private void Apply()
    {
        if (applying) return;
        applying = true;
        try { ApplyToRows(); }
        finally { applying = false; }
        Applied?.Invoke();
    }

    private void ApplyToRows()
    {
        var rows = Surface.Messages;
        int matching = 0;
        foreach (var row in rows)
        {
            bool shown = Bar.Matches(id => Text(row, id));
            row.IsFilteredOut = !shown;
            if (shown) matching++;
        }
        // Unchecks the rows just hidden and announces the checked count once.
        Surface.SetChecked(row => row.IsSelected);
        Summary = Bar.HasFilters
            ? $"{rows.Count.ToString("N0", CultureInfo.CurrentCulture)} loaded · {matching.ToString("N0", CultureInfo.CurrentCulture)} match"
            : "";
    }

    // The workflows announce their count summary once per page, refresh or search update, not once per row.
    private void ListChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(InvestigationSurface.CountSummary) or nameof(MessageSearchWorkflow.IsActive)) Apply();
        if (e.PropertyName is nameof(MessageBrowseWorkflow.CanLoadMore) or nameof(MessageSearchWorkflow.IsActive))
            OnPropertyChanged(nameof(CanLoadAll));
    }

    private void WorkspaceChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(InvestigationWorkspace.Preferences)) Apply();
    }
}
