using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ServiceBusWorkbench.Presentation.Investigation;

namespace ServiceBusWorkbench.App.Investigation;

/// <summary>Time windows 1: the window panel above the DLQ list, Shift+click and Ctrl+click on rows, Select all in window.</summary>
public partial class InvestigationWindow
{
    private MessageRow? rangeAnchor;

    private void InitializeTimeWindows()
    {
        TimeWindowPanel.DataContext = timeWindows;
        TimeWindowSummary.DataContext = timeWindows;
        TimeWindowStrip.StartMoved += timeWindows.MoveStart;
        TimeWindowStrip.EndMoved += timeWindows.MoveEnd;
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
            or nameof(TimeWindowViewModel.IsLoading) or nameof(TimeWindowViewModel.Loaded) or nameof(TimeWindowViewModel.Summary))
            UpdateTimeWindowSurface();
    }

    private void UpdateTimeWindowSurface()
    {
        bool shown = timeWindows.IsAvailable && !workspace.Surface.IsSearch;
        TimeWindowPanel.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
        bool summary = shown && timeWindows.HasWindow;
        TimeWindowSummary.Visibility = summary ? Visibility.Visible : Visibility.Collapsed;
        SelectedCountText.Visibility = summary ? Visibility.Collapsed : Visibility.Visible;
        SelectWindowButton.Visibility = summary || timeWindows.IsLoading ? Visibility.Visible : Visibility.Collapsed;
        string label = timeWindows.IsLoading
            ? $"Stop loading ({timeWindows.Loaded.ToString("N0", CultureInfo.CurrentCulture)} loaded)" : "Select all in window";
        SelectWindowButton.Content = label;
        AutomationProperties.SetName(SelectWindowButton, label);
    }

    private void TimeWindowChoice_Click(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is TimeWindowChoice choice) timeWindows.Choose(choice.Window);
    }

    private void TimeWindowText_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        ((TextBox)sender).GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
        e.Handled = true;
    }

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
