using System.Windows;
using System.Windows.Controls;
using ServiceBusWorkbench.App.Investigation.Resources;
using ServiceBusWorkbench.Core.Investigation;
using ServiceBusWorkbench.Presentation.Investigation;

namespace ServiceBusWorkbench.App.Investigation;

/// <summary>
/// The WPF view of <see cref="ReplayHistoryViewModel"/>; it only applies the profile theme, brings workspace changes
/// onto the UI thread, asks the remove question, and keeps the grid's selection and the view model's in step, with
/// details under the focused row only.
/// </summary>
public partial class ReplayHistoryWindow : Window
{
    private readonly ReplayHistoryViewModel viewModel;
    private bool showingSelection;

    public ReplayHistoryWindow(InvestigationWorkspace workspace, Func<IReadOnlyList<string>, Task> find,
        Func<ReplayAttempt, Task> findOriginal, Func<ReplayAttempt, Task> deleteOriginal, Func<IReadOnlyList<ReplayAttempt>, Task> checkStatus,
        Action<string>? copyText = null)
    {
        viewModel = new ReplayHistoryViewModel(workspace, find, findOriginal, deleteOriginal, checkStatus,
            copyText ?? Clipboard.SetText, OnUiThread) { ConfirmRemove = message => ConfirmRemove(workspace.SelectedProfile, message) };
        InitializeComponent();
        // Bind only once the grid has its columns: a selection bound earlier selects the row but none of its cells,
        // so the selected row would lose its highlight.
        DataContext = viewModel;
        ProfileTheme.Apply(this, viewModel.ProfileColorHex);
        viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ReplayHistoryViewModel.ProfileColorHex)) ProfileTheme.Apply(this, viewModel.ProfileColorHex);
            else if (e.PropertyName is nameof(ReplayHistoryViewModel.SelectedRows) or nameof(ReplayHistoryViewModel.SelectedRow))
                ShowSelection();
        };
        HistoryGrid.SelectionChanged += HistoryGrid_SelectionChanged;
        HistoryGrid.LoadingRow += (_, e) => e.Row.DetailsVisibility = DetailsOf(e.Row.Item);
        ShowSelection();
        Closed += (_, _) => viewModel.Dispose();
    }

    private void ShowSelection()
    {
        showingSelection = true;
        try
        {
            HistoryGrid.SelectedItems.Clear();
            foreach (var row in viewModel.SelectedRows) HistoryGrid.SelectedItems.Add(row);
        }
        finally { showingSelection = false; }
        ShowDetails();
    }

    /// <summary>Shift+click and Ctrl+click change the selection; the row clicked last is the focused one.</summary>
    private void HistoryGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (showingSelection) return;
        var selected = HistoryGrid.SelectedItems.OfType<ReplayHistoryRow>().ToArray();
        viewModel.SelectRows(selected);
        if (e.AddedItems.OfType<ReplayHistoryRow>().LastOrDefault() is { } added) viewModel.SelectedRow = added;
        else if (viewModel.SelectedRow is not { } focused || !selected.Contains(focused)) viewModel.SelectedRow = selected.FirstOrDefault();
        ShowDetails();
    }

    private void ShowDetails()
    {
        foreach (var item in HistoryGrid.Items)
            if (HistoryGrid.ItemContainerGenerator.ContainerFromItem(item) is DataGridRow row) row.DetailsVisibility = DetailsOf(item);
    }

    private Visibility DetailsOf(object item) => Equals(item, viewModel.SelectedRow) ? Visibility.Visible : Visibility.Collapsed;

    private void TimeWindowPill_Click(object sender, RoutedEventArgs e) => HistoryTimeWindowPopup.IsOpen = true;

    private void OnUiThread(Action action)
    {
        if (Dispatcher.CheckAccess()) action();
        else Dispatcher.Invoke(action);
    }

    private bool ConfirmRemove(InvestigationProfile profile, string question) =>
        new ProfileWarningWindow(profile.Connection.Name, question, profile.ColorHex, "Remove from history", "Remove from history")
        { Owner = this }.ShowDialog() == true;
}
