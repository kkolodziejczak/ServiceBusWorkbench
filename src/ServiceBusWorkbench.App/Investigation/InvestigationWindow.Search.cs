using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using ServiceBusWorkbench.Core.Investigation;
using ServiceBusWorkbench.Presentation.Investigation;

namespace ServiceBusWorkbench.App.Investigation;

public partial class InvestigationWindow
{
    private readonly SearchSuggestions suggestions = new();
    private double browseScrollOffset;
    private long? suggestionGeneration;

    /// <param name="listChanged">The message list may have new rows, so the suggestions track it again.</param>
    private void UpdateSearchSurface(bool listChanged = true)
    {
        if (!workspace.IsConnected)
        {
            suggestions.Clear();
            suggestionGeneration = null;
            SuggestionsPopup.IsOpen = false;
            MessageLibraryPrototype.CloseLibrarySearchSuggestions();
        }
        var generation = workspace.Surface.Messages.FirstOrDefault()?.Key.ConnectionGeneration;
        if (generation is not null && generation != suggestionGeneration)
        {
            suggestions.Clear();
            suggestionGeneration = generation;
            SuggestionsPopup.IsOpen = false;
            MessageLibraryPrototype.CloseLibrarySearchSuggestions();
        }
        if (listChanged) suggestions.Track(workspace.Surface.Messages);
        var state = searchSurface.StateFor(ActualWidth >= 1200, SearchBox.Text,
            MessageLibraryPrototype.Visibility == Visibility.Visible);
        SearchStatusPanel.Visibility = state.IsSearching ? Visibility.Visible : Visibility.Collapsed;
        SearchStatusText.Text = state.Status;
        bool complete = state.IsComplete;
        SearchStatusPanel.Background = complete ? Brushes.Transparent : (Brush)FindResource("NeutralHoverBrush");
        SearchStatusPanel.BorderThickness = new Thickness(complete ? 0 : 1);
        SearchStatusPanel.Padding = complete ? new Thickness(0, 3, 0, 8) : new Thickness(10, 8, 10, 8);
        StopSearchButton.IsEnabled = state.CanStop;
        StopSearchButton.Visibility = state.CanStop ? Visibility.Visible : Visibility.Collapsed;
        BrowseTabs.Visibility = state.IsSearching ? Visibility.Collapsed : Visibility.Visible;
        SearchSummary.Visibility = state.ShowsSummary ? Visibility.Visible : Visibility.Collapsed;
        SearchSummary.Text = state.Summary;
        SearchSummary.TextWrapping = state.IsReplaySearch ? TextWrapping.Wrap : TextWrapping.NoWrap;
        SearchSummary.ToolTip = state.QueryText;
        if (state.IsReplaySearch && ListHeading.Visibility != Visibility.Visible)
            SearchStatusText.Text = state.StatusWithSummary;
        ListToolbar.Visibility = state.IsSearching ? Visibility.Collapsed : Visibility.Visible;
        NamespaceTree.ToolTip = state.NamespaceToolTip;
        UpdateNamespaceEmptyState();
        if (state.IsSearching) LoadMoreButton.Content = state.LoadMoreLabel;
        UpdateLoad();
        FindRelatedButton.IsEnabled = state.CanFindRelated;
        if (state.EmptyList is { } empty)
        {
            if (empty.ReplacesList)
            {
                EmptyResults.Visibility = Visibility.Visible;
                MessageGrid.Visibility = Visibility.Collapsed;
            }
            EmptyMessage.Text = empty.Message;
            EmptyDescription.Text = empty.Description;
            EmptyClearButton.Visibility = empty.ShowsClear ? Visibility.Visible : Visibility.Collapsed;
        }
        ClearSearchButton.Visibility = state.CanClear ? Visibility.Visible : Visibility.Collapsed;
        UpdateNamespaceFilterIndicator();
        ConfigureRefresh();
    }

    private void Search_Changed(object sender, TextChangedEventArgs e)
    {
        if (!ready) return;
        UpdateNamespaceFilterIndicator();
        if (MessageLibraryPrototype.Visibility == Visibility.Visible)
        {
            SuggestionsPopup.IsOpen = false;
            MessageLibraryPrototype.CloseLibrarySearchSuggestions();
            FilterWorkbenchNamespaces(SearchBox.Text);
            ClearSearchButton.Visibility = SearchBox.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            UpdateSuggestions();
            return;
        }
        if (!workspace.Search.IsActive)
        {
            workspace.Browse.FilterEntities(SearchBox.Text);
            UpdateNamespaceEmptyState();
        }
        ClearSearchButton.Visibility = searchSurface.CanClear(SearchBox.Text) ? Visibility.Visible : Visibility.Collapsed;
        UpdateSuggestions();
    }

    private void UpdateNamespaceEmptyState()
    {
        var empty = searchSurface.NamespaceEmptyFor(SearchBox.Text, MessageLibraryPrototype.Visibility == Visibility.Visible);
        NamespaceEmpty.Visibility = empty.IsShown ? Visibility.Visible : Visibility.Collapsed;
        NamespaceEmpty.Text = empty.Text;
    }

    private void UpdateNamespaceFilterIndicator()
    {
        bool applied = MessageLibraryPrototype.Visibility == Visibility.Visible && !string.IsNullOrWhiteSpace(SearchBox.Text);
        SearchIcon.SetResourceReference(System.Windows.Shapes.Path.DataProperty, applied ? "FilterGeometry" : "SearchGeometry");
        SearchIcon.SetResourceReference(System.Windows.Shapes.Path.StrokeProperty, applied ? "PrimaryBrush" : "IconBrush");
        if (applied) SearchBox.SetResourceReference(Control.BorderBrushProperty, "PrimaryBrush");
        else SearchBox.ClearValue(Control.BorderBrushProperty);
        System.Windows.Automation.AutomationProperties.SetHelpText(SearchBox,
            applied ? $"Namespace filter applied: {SearchBox.Text}" : "");
    }

    private void ClearSearch_Click(object sender, RoutedEventArgs e)
    {
        if (MessageLibraryPrototype.Visibility == Visibility.Visible)
        {
            SearchBox.Clear();
            NamespaceTree.Focus();
            SearchBox.Focus();
            return;
        }
        var wasSearch = workspace.Search.IsActive;
        inspectorSynchronizingSelection = true;
        try { workspace.Search.Clear(); }
        finally { inspectorSynchronizingSelection = false; }
        SearchBox.Clear();
        workspace.Browse.FilterEntities("");
        SearchBox.Focus();
        SuggestionsPopup.IsOpen = false;
        if (wasSearch)
        {
            workspace.Browse.RestoreWatchedMessages();
            MessageGrid.UpdateLayout();
            FindMessageScrollViewer(MessageGrid)?.ScrollToVerticalOffset(browseScrollOffset);
        }
        SurfaceChanged(this, new System.ComponentModel.PropertyChangedEventArgs(null));
    }

    private void SearchFocused(object sender, KeyboardFocusChangedEventArgs e) => UpdateSuggestions();

    private void WorkbenchModeVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        SuggestionsPopup.IsOpen = false;
        MessageLibraryPrototype.CloseLibrarySearchSuggestions();
    }

    private void UpdateSuggestions()
    {
        if (!ready) return;
        if (MessageLibraryPrototype.Visibility == Visibility.Visible)
        {
            IEnumerable<EntityNode> entities = workspace.IsConnected
                ? workspace.Browse.AllEntities()
                : sampleNamespaceRoots.SelectMany(root => root.Children).SelectMany(entity => entity.Children.Prepend(entity));
            string query = SearchBox.Text.Trim();
            List<SearchSuggestion> workbenchItems = query.Length == 0 ? [] : entities
                .Where(entity => !entity.IsGroup && WorkbenchPath(entity, workspace.IsConnected ? workspace.Browse.Roots : sampleNamespaceRoots).Contains(query, StringComparison.OrdinalIgnoreCase))
                .Take(5)
                .Select(entity => new SearchSuggestion("ENTITIES", WorkbenchPath(entity, workspace.IsConnected ? workspace.Browse.Roots : sampleNamespaceRoots), "", "entity", entity))
                .ToList();
            var workbenchView = new ListCollectionView(workbenchItems);
            workbenchView.GroupDescriptions.Add(new PropertyGroupDescription(nameof(SearchSuggestion.Group)));
            SuggestionsList.ItemsSource = workbenchView;
            SuggestionsList.SelectedIndex = -1;
            SuggestionsPopup.IsOpen = SearchBox.IsKeyboardFocusWithin && workbenchItems.Count > 0;
            return;
        }
        suggestions.Track(workspace.Surface.Messages);
        var items = suggestions.Build(SearchBox.Text, workspace.Browse.AllEntities(), workspace.IsConnected).ToList();
        var view = new ListCollectionView(items);
        view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(SearchSuggestion.Group)));
        SuggestionsList.ItemsSource = view;
        SuggestionsList.SelectedIndex = -1;
        SuggestionsPopup.IsOpen = SearchBox.IsKeyboardFocusWithin && items.Count > 0;
    }

    private void SearchKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Down or Key.Up)
        {
            if (!SuggestionsPopup.IsOpen) UpdateSuggestions();
            int count = SuggestionsList.Items.Count;
            if (count > 0)
            {
                SuggestionsList.SelectedIndex = SuggestionsList.SelectedIndex < 0 ? e.Key == Key.Down ? 0 : count - 1
                    : (SuggestionsList.SelectedIndex + (e.Key == Key.Down ? 1 : count - 1)) % count;
                SuggestionsList.ScrollIntoView(SuggestionsList.SelectedItem);
            }
            e.Handled = true;
        }
        else if (e.Key == Key.Enter)
        {
            if (SuggestionsPopup.IsOpen && SuggestionsList.SelectedItem is SearchSuggestion) ChooseSuggestion();
            else { UpdateSuggestions(); if (SuggestionsList.Items.Count > 0) SuggestionsList.SelectedIndex = 0; }
            e.Handled = true;
        }
        else if (e.Key == Key.Escape) { SuggestionsPopup.IsOpen = false; e.Handled = true; }
    }

    private void SuggestionKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { ChooseSuggestion(); e.Handled = true; }
        else if (e.Key == Key.Escape) { SearchBox.Focus(); SuggestionsPopup.IsOpen = false; e.Handled = true; }
    }

    private void SuggestionPicked(object sender, MouseButtonEventArgs e) => ChooseSuggestion();

    private async void ChooseSuggestion()
    {
        if (SuggestionsList.SelectedItem is not SearchSuggestion suggestion) return;
        SuggestionsPopup.IsOpen = false;
        if (suggestion.Entity is { } entity)
        {
            if (MessageLibraryPrototype.Visibility == Visibility.Visible)
            {
                SearchBox.Text = WorkbenchPath(entity, workspace.IsConnected ? workspace.Browse.Roots : sampleNamespaceRoots);
                SearchBox.Focus();
                SuggestionsPopup.IsOpen = false;
                return;
            }
            ClearSearch_Click(this, new RoutedEventArgs());
            SearchBox.Text = entity.Path;
            SuggestionsPopup.IsOpen = false;
            await workspace.RunReadAsync(() => workspace.Browse.SelectAsync(entity, false));
            FindMessageScrollViewer(MessageGrid)?.ScrollToTop();
        }
        else if (suggestion.Message is { } message)
        {
            ClearSearch_Click(this, new RoutedEventArgs());
            await workspace.RunReadAsync(() => workspace.Browse.OpenKnownAsync(message));
            MessageGrid.ScrollIntoView(workspace.Browse.FocusedMessage);
        }
        else
        {
            if (suggestion.Kind == "correlation") SearchBox.Text = MessageSearchQuery.QuoteLiteral(suggestion.Title);
            await BeginGlobalSearchAsync(suggestion.Kind == "search-message");
        }
    }

    private async Task BeginGlobalSearchAsync(bool byMessageId)
    {
        if (!workspace.IsConnected || string.IsNullOrWhiteSpace(SearchBox.Text)) return;
        if (!workspace.Search.IsActive) browseScrollOffset = FindMessageScrollViewer(MessageGrid)?.VerticalOffset ?? 0;
        workspace.Browse.Cancel();
        workspace.Browse.FilterEntities("");
        refreshTimer.Stop();
        SuggestionsPopup.IsOpen = false;
        inspectorSynchronizingSelection = true;
        Task operation;
        try { operation = workspace.Search.StartAsync(SearchBox.Text, byMessageId); }
        finally { inspectorSynchronizingSelection = false; }
        FindMessageScrollViewer(MessageGrid)?.ScrollToTop();
        await workspace.RunReadAsync(() => operation);
    }

    private void StopSearch_Click(object sender, RoutedEventArgs e) => workspace.Search.Stop();

    private async void FindRelated_Click(object sender, RoutedEventArgs e)
    {
        if (workspace.Surface.FocusedMessage is not { CorrelationId.Length: > 0 } row) return;
        SearchBox.Text = MessageSearchQuery.QuoteLiteral(row.CorrelationId);
        await BeginGlobalSearchAsync(false);
    }

    private static ScrollViewer? FindMessageScrollViewer(DependencyObject parent)
    {
        if (parent is ScrollViewer viewer) return viewer;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            if (FindMessageScrollViewer(VisualTreeHelper.GetChild(parent, i)) is { } child) return child;
        return null;
    }
}
