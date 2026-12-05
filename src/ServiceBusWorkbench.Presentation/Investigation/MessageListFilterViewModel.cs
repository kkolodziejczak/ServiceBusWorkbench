using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;

namespace ServiceBusWorkbench.Presentation.Investigation;

/// <summary>
/// Filters the shown message list, browsed or searched, by any system or application property (Filters 1). Rows that
/// do not match are hidden and unchecked; only loaded messages are filtered, and the Load button reads more.
/// </summary>
public sealed class MessageListFilterViewModel : ObservableObject
{
    private readonly InvestigationWorkspace workspace;
    private string summary = "";
    private bool applying;

    public MessageListFilterViewModel(InvestigationWorkspace workspace)
    {
        this.workspace = workspace ?? throw new ArgumentNullException(nameof(workspace));
        Bar = new FilterBarViewModel(Properties, id => Surface.Messages.Select(row => Text(row, id)));
        Bar.Changed += Apply;
        workspace.Browse.PropertyChanged += ListChanged;
        workspace.Search.PropertyChanged += ListChanged;
        workspace.Browse.Messages.CollectionChanged += RowsAdded;
        workspace.Search.Messages.CollectionChanged += RowsAdded;
        workspace.PropertyChanged += WorkspaceChanged;
    }

    /// <summary>Raised after the rows' visibility was worked out again.</summary>
    public event Action? Applied;

    public FilterBarViewModel Bar { get; }

    /// <summary>"120 loaded · 33 match" while a filter is set.</summary>
    public string Summary { get => summary; private set => SetProperty(ref summary, value); }

    private InvestigationSurface Surface => workspace.Surface;

    /// <summary>
    /// The standard properties and every application property loaded rows have, also beyond the column limit; Event
    /// shows Subject again, and the enqueue time has the time window.
    /// </summary>
    private IReadOnlyList<FilterProperty> Properties() => MessageColumnCatalog.Discover(Surface.Messages, [], int.MaxValue)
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

    // The workflows announce their count summary once per read, refresh or search update, not once per row.
    private void ListChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(InvestigationSurface.CountSummary) or nameof(MessageSearchWorkflow.IsActive)) Apply();
    }

    // A load of many pages announces the list only when it ends; until then each row it adds is hidden as it arrives.
    private void RowsAdded(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.NewItems is null || !Bar.HasFilters) return;
        foreach (MessageRow row in e.NewItems) row.IsFilteredOut = !Bar.Matches(id => Text(row, id));
    }

    private void WorkspaceChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(InvestigationWorkspace.Preferences)) Apply();
    }
}
