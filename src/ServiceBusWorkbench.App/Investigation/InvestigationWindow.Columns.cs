using System.Collections;
using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using ServiceBusWorkbench.Core.Investigation;
using ServiceBusWorkbench.Presentation.Investigation;

namespace ServiceBusWorkbench.App.Investigation;

public partial class InvestigationWindow
{
    private readonly Dictionary<string, DataGridTextColumn> propertyColumns = new(StringComparer.Ordinal);
    private ICollectionView? columnChoicesView;

    private void UpdateMessageColumns()
    {
        if (ColumnsButton is null) return;
        bool fixedLayout = columns.IsFixedLayout;
        MessageGrid.CanUserReorderColumns = !fixedLayout;
        ColumnsButton.Visibility = fixedLayout ? Visibility.Collapsed : Visibility.Visible;
        if (fixedLayout) ColumnsPopup.IsOpen = false;
        EventColumn.SortMemberPath = MessageColumnCatalog.Event;
        CorrelationColumn.SortMemberPath = MessageColumnCatalog.Correlation;
        EnqueuedColumn.SortMemberPath = MessageColumnCatalog.Enqueued;
        var layout = columns.Refresh(ColumnsPopup.IsOpen, narrow: ActualWidth < 1200);
        SourceColumn.Visibility = layout.IsFixed ? Visibility.Visible : Visibility.Collapsed;
        EventColumn.Visibility = layout.ShowsEvent ? Visibility.Visible : Visibility.Collapsed;
        CorrelationColumn.Visibility = layout.ShowsCorrelation ? Visibility.Visible : Visibility.Collapsed;
        EnqueuedColumn.Visibility = layout.ShowsEnqueued ? Visibility.Visible : Visibility.Collapsed;
        RemoveStalePropertyColumns(layout.PropertyColumns);
        foreach (var definition in layout.PropertyColumns)
        {
            if (propertyColumns.ContainsKey(definition.Id)) continue;
            var textStyle = (Style)FindResource("CompactDataGridText");
            var valueBinding = new MultiBinding { Converter = new MessagePropertyConverter(definition.Id) };
            valueBinding.Bindings.Add(new Binding("Delivery"));
            valueBinding.Bindings.Add(new Binding(nameof(InvestigationWorkspace.Preferences)) { Source = workspace });
            var column = new DataGridTextColumn
            {
                Header = definition.Label, SortMemberPath = definition.Id, Width = 160, MinWidth = 100,
                Binding = valueBinding,
                ElementStyle = textStyle
            };
            propertyColumns.Add(definition.Id, column);
            MessageGrid.Columns.Add(column);
        }
        columnChoicesView?.Refresh();
        foreach (var (id, column) in propertyColumns)
            column.Visibility = layout.Shown.Contains(id) ? Visibility.Visible : Visibility.Collapsed;
        ApplyColumnOrder(layout.Order, layout.IsFixed);
        FitMessageIdentityColumns();
    }

    // Keeps the grid's property columns to the ones the listed messages still have, so columns do not pile up page after page.
    private void RemoveStalePropertyColumns(IReadOnlyList<MessageColumnDefinition> current)
    {
        var currentIds = current.Select(definition => definition.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var id in propertyColumns.Keys.Where(id => !currentIds.Contains(id)).ToArray())
        {
            MessageGrid.Columns.Remove(propertyColumns[id]);
            propertyColumns.Remove(id);
        }
    }

    private void ColumnsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MessageColumnsViewModel.Selected)) UpdateMessageColumns();
    }

    private void Columns_Click(object sender, RoutedEventArgs e)
    {
        UpdateMessageColumns();
        if (columnChoicesView is null)
        {
            columnChoicesView = new ListCollectionView(columns.Options);
            columnChoicesView.GroupDescriptions.Add(new PropertyGroupDescription(nameof(MessageColumnOption.Section)));
            columnChoicesView.Filter = item => item is MessageColumnOption option &&
                (string.IsNullOrWhiteSpace(ColumnsSearchBox.Text) || option.Label.Contains(ColumnsSearchBox.Text.Trim(), StringComparison.CurrentCultureIgnoreCase));
            ColumnsChoices.ItemsSource = columnChoicesView;
        }
        ColumnsSearchBox.Clear();
        ColumnsPopup.IsOpen = true;
        _ = Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() => ColumnsSearchBox.Focus()));
    }

    private void ColumnsSearch_Changed(object sender, TextChangedEventArgs e)
    {
        columnChoicesView?.Refresh();
        if (ColumnsEmpty is not null) ColumnsEmpty.Visibility = columnChoicesView?.IsEmpty == true ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void ColumnChoice_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox { DataContext: MessageColumnOption option } checkBox) return;
        await columns.ToggleAsync(option, checkBox.IsChecked == true);
    }

    private async void ColumnsReset_Click(object sender, RoutedEventArgs e) => await columns.ResetAsync();
    private void ColumnsDone_Click(object sender, RoutedEventArgs e) => ColumnsPopup.IsOpen = false;
    private void Columns_Closed(object? sender, EventArgs e) { if (ColumnsButton.IsVisible) ColumnsButton.Focus(); }
    private void Columns_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        ColumnsPopup.IsOpen = false;
        e.Handled = true;
    }

    private void MessageColumns_Sorting(object sender, DataGridSortingEventArgs e)
    {
        if (string.IsNullOrEmpty(e.Column.SortMemberPath)) return;
        e.Handled = true;
        var direction = e.Column.SortDirection == ListSortDirection.Ascending ? ListSortDirection.Descending : ListSortDirection.Ascending;
        foreach (var column in MessageGrid.Columns) column.SortDirection = null;
        e.Column.SortDirection = direction;
        if (CollectionViewSource.GetDefaultView(MessageGrid.ItemsSource) is ListCollectionView view)
            view.CustomSort = new MessagePropertyComparer(e.Column.SortMemberPath, direction);
    }

    // A read can change the sorted value of browsed rows. WPF's live sorting would follow each row on its own, which
    // freezes the window for minutes at 60,000 rows, so the list is sorted once after the read, and only if needed.
    private void RestoreSortOrder()
    {
        if (CollectionViewSource.GetDefaultView(workspace.Browse.Messages) is not ListCollectionView { CustomSort: { } order } view) return;
        object? previous = null;
        foreach (object row in view)
        {
            if (previous is not null && order.Compare(previous, row) > 0)
            {
                view.Refresh();
                return;
            }
            previous = row;
        }
    }

    private sealed class MessagePropertyConverter(string id) : IMultiValueConverter
    {
        public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture) =>
            values is [MessageDelivery delivery, WorkspacePreferences preferences] ? MessageColumnCatalog.FormatCell(MessageColumnCatalog.Value(delivery.Message, id), preferences) : "—";
        public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) => throw new NotSupportedException();
    }

    private sealed class MessagePropertyComparer(string id, ListSortDirection direction) : IComparer
    {
        public int Compare(object? x, object? y)
        {
            object? Value(object? row) => row is MessageRow message
                ? id == MessageColumnCatalog.Event ? message.EventName : MessageColumnCatalog.Value(message.Delivery.Message, id) : null;
            int result = MessageColumnCatalog.Compare(Value(x), Value(y));
            return direction == ListSortDirection.Descending ? -Math.Sign(result) : result;
        }
    }
}
