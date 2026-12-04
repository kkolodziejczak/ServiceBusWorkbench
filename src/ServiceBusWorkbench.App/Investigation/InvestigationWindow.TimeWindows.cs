using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ServiceBusWorkbench.Presentation.Investigation;

namespace ServiceBusWorkbench.App.Investigation;

/// <summary>Time windows 1: the time window pill and its panel, Shift+click and Ctrl+click on rows, Load and select window.</summary>
public partial class InvestigationWindow
{
    private MessageRow? rangeAnchor;

    private Button SelectWindowButton => (Button)TimeWindowChooser.Trailing!;

    private void InitializeTimeWindows()
    {
        TimeWindowPanel.DataContext = timeWindows.Picker;
        TimeWindowSummary.DataContext = timeWindows;
        TimeWindowStrip.StartMoved += timeWindows.Picker.MoveStart;
        TimeWindowStrip.EndMoved += timeWindows.Picker.MoveEnd;
        timeWindows.PropertyChanged += TimeWindowsChanged;
        workspace.Surface.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is "" or nameof(InvestigationSurface.IsSearch)) UpdateTimeWindowSurface();
        };
        MessageGrid.PreviewMouseLeftButtonDown += Messages_PreviewMouseLeftButtonDown;
        UpdateTimeWindowSurface();
    }

    private void TimeWindowsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(TimeWindowViewModel.IsAvailable) or nameof(TimeWindowViewModel.HasWindow)
            or nameof(TimeWindowViewModel.IsLoading) or nameof(TimeWindowViewModel.Loaded) or nameof(TimeWindowViewModel.Summary)
            or nameof(TimeWindowViewModel.PillLabel) or nameof(TimeWindowViewModel.LoadedNote))
            UpdateTimeWindowSurface();
    }

    private void UpdateTimeWindowSurface()
    {
        bool shown = timeWindows.IsAvailable && !workspace.Surface.IsSearch;
        TimeWindowPill.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
        if (!shown) TimeWindowPopup.IsOpen = false;
        TimeWindowPillText.Text = timeWindows.PillLabel;
        AutomationProperties.SetName(TimeWindowPill.Child, timeWindows.PillLabel);
        bool summary = shown && timeWindows.HasWindow;
        TimeWindowSummary.Visibility = summary ? Visibility.Visible : Visibility.Collapsed;
        SelectedCountText.Visibility = summary ? Visibility.Collapsed : Visibility.Visible;
        SelectWindowButton.Visibility = summary || timeWindows.IsLoading ? Visibility.Visible : Visibility.Collapsed;
        string label = timeWindows.IsLoading
            ? $"Stop loading ({timeWindows.Loaded.ToString("N0", CultureInfo.CurrentCulture)} loaded)" : "Load and select window";
        SelectWindowButton.Content = label;
        AutomationProperties.SetName(SelectWindowButton, label);
        TimeWindowLoadedNoteText.Text = timeWindows.LoadedNote ?? "";
        TimeWindowLoadedNote.Visibility = timeWindows.LoadedNote is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void TimeWindowPill_Click(object sender, RoutedEventArgs e) => TimeWindowPopup.IsOpen = true;

    private async void SelectWindow_Click(object sender, RoutedEventArgs e)
    {
        if (timeWindows.IsLoading) timeWindows.StopLoading();
        else await workspace.RunReadAsync(timeWindows.SelectAllInWindowAsync);
    }

    /// <summary>A plain click sets the anchor; Shift+click checks the rows from it, Ctrl+click checks or unchecks one.</summary>
    private void Messages_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (RowAt(e.OriginalSource as DependencyObject) is not { Item: MessageRow row }) return;
        var modifiers = Keyboard.Modifiers;
        if (modifiers.HasFlag(ModifierKeys.Shift) && rangeAnchor is { } anchor)
        {
            listToolbar.CheckRange(MessageGrid.Items.OfType<MessageRow>().ToArray(), anchor, row);
            e.Handled = true;
        }
        else if (modifiers.HasFlag(ModifierKeys.Control))
        {
            listToolbar.ToggleChecked(row);
            rangeAnchor = row;
            e.Handled = true;
        }
        else rangeAnchor = row;
    }

    private static DataGridRow? RowAt(DependencyObject? element)
    {
        while (element is not null and not DataGridRow)
            element = element is Visual ? VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element);
        return element as DataGridRow;
    }
}
