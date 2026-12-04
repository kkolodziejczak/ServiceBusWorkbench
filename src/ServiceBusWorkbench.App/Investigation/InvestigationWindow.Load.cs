using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using ServiceBusWorkbench.Presentation.Investigation;

namespace ServiceBusWorkbench.App.Investigation;

/// <summary>
/// Load 1: the footer's split button. For a browsed list its left part loads the remembered amount and becomes Stop
/// while it reads, and its chevron offers the amounts; for search results it is Continue without a chevron.
/// </summary>
public partial class InvestigationWindow
{
    private void InitializeLoad()
    {
        load.PropertyChanged += (_, _) => UpdateLoad();
        workspace.Surface.PropertyChanged += (_, _) => UpdateLoad();
        UpdateLoad();
    }

    private void UpdateLoad()
    {
        bool search = workspace.Surface.IsSearch;
        var chevron = search ? Visibility.Collapsed : Visibility.Visible;
        LoadAmountButton.Visibility = chevron;
        LoadAmountDivider.Visibility = chevron;
        if (search)
        {
            LoadMoreButton.IsEnabled = workspace.Surface.CanLoadMore;
            AutomationProperties.SetName(LoadMoreButton, LoadMoreButton.Content as string ?? "Continue");
            return;
        }
        LoadMoreButton.Content = load.Label;
        AutomationProperties.SetName(LoadMoreButton, load.Label);
        LoadMoreButton.IsEnabled = load.IsLoading || load.CanLoad;
        LoadAmountButton.IsEnabled = !load.IsLoading && load.CanLoad;
    }

    private async void LoadMore_Click(object sender, RoutedEventArgs e)
    {
        if (workspace.Surface.IsSearch) await listToolbar.LoadMoreAsync();
        else if (load.IsLoading) load.Stop();
        else await workspace.RunReadAsync(load.LoadAsync);
    }

    private void LoadAmount_Click(object sender, RoutedEventArgs e)
    {
        // The app's menu card, as the Watch overview uses it, narrowed to the short amounts.
        var menu = new ContextMenu { PlacementTarget = LoadAmountButton, Placement = PlacementMode.Bottom,
            Style = (Style)FindResource("WatchOverviewMenuStyle"), MinWidth = 160 };
        foreach (var choice in load.Choices)
        {
            var item = new MenuItem { Header = choice.Label, IsChecked = choice.IsCurrent,
                Style = (Style)FindResource("MenuChoiceItemStyle") };
            AutomationProperties.SetName(item, choice.Label);
            item.Click += async (_, _) => await workspace.RunReadAsync(() => load.ChooseAsync(choice.Amount));
            menu.Items.Add(item);
        }
        LoadAmountButton.ContextMenu = menu;
        menu.IsOpen = true;
    }
}
