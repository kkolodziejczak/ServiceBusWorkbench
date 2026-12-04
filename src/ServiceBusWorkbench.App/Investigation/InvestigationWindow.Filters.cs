using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using ServiceBusWorkbench.Presentation.Investigation;

namespace ServiceBusWorkbench.App.Investigation;

/// <summary>Filters 1: the filter bar above the message list, its counts, and Load all in the list footer.</summary>
public partial class InvestigationWindow
{
    private void InitializeMessageFilters()
    {
        MessageFilterPills.DataContext = messageFilters.Bar;
        FilterSummary.DataContext = messageFilters;
        messageFilters.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(MessageListFilterViewModel.IsLoadingAll) or nameof(MessageListFilterViewModel.Loaded)
                or nameof(MessageListFilterViewModel.CanLoadAll)) UpdateLoadAll();
        };
        // The views the grid shows, browsed or searched, leave out the rows the filters hide and keep the column sort.
        foreach (var rows in new[] { workspace.Browse.Messages, workspace.Search.Messages })
            CollectionViewSource.GetDefaultView(rows).Filter = item => item is not MessageRow { IsFilteredOut: true };
        messageFilters.Applied += () =>
        {
            CollectionViewSource.GetDefaultView(workspace.Surface.Messages).Refresh();
            UpdateFilterBar();
        };
        FooterSummary.SizeChanged += (_, _) => ArrangeFooter();
        UpdateFilterBar();
        UpdateLoadAll();
    }

    // The bar shows for any list with rows, and stays while a filter is set so it can be removed.
    private void UpdateFilterBar() => FilterBarPanel.Visibility =
        workspace.Surface.Messages.Count > 0 || messageFilters.Bar.HasFilters ? Visibility.Visible : Visibility.Collapsed;

    private void UpdateLoadAll()
    {
        string label = messageFilters.IsLoadingAll
            ? $"Stop loading ({messageFilters.Loaded.ToString("N0", CultureInfo.CurrentCulture)} loaded)" : "Load all";
        LoadAllButton.Content = label;
        AutomationProperties.SetName(LoadAllButton, label);
        LoadAllButton.IsEnabled = messageFilters.IsLoadingAll || messageFilters.CanLoadAll;
        // Search results continue with their own button; Load all reads only a browsed list.
        LoadAllButton.Visibility = workspace.Surface.IsSearch ? Visibility.Collapsed : Visibility.Visible;
    }

    private void ListFooter_SizeChanged(object sender, SizeChangedEventArgs e) => ArrangeFooter();

    /// <summary>The counts sit left of the footer buttons, or on their own line above them when both do not fit.</summary>
    private void ArrangeFooter()
    {
        FooterSummary.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double buttons = new FrameworkElement[] { DeleteButton, LoadAllButton, LoadMoreButton }
            .Where(button => button.Visibility != Visibility.Collapsed)
            .Sum(button => button.ActualWidth + button.Margin.Left + button.Margin.Right);
        bool stacked = FooterSummary.DesiredSize.Width + 12 + buttons > ListFooterLayout.ActualWidth;
        DockPanel.SetDock(FooterSummary, stacked ? Dock.Top : Dock.Left);
        FooterSummary.Margin = stacked ? new Thickness(0, 0, 0, 8) : new Thickness(0, 0, 12, 0);
    }

    private async void LoadAll_Click(object sender, RoutedEventArgs e)
    {
        if (messageFilters.IsLoadingAll) messageFilters.StopLoading();
        else await workspace.RunReadAsync(messageFilters.LoadAllAsync);
    }
}
