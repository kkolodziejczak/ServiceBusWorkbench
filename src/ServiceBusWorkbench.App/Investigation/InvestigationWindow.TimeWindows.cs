using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using ServiceBusWorkbench.Presentation.Investigation;

namespace ServiceBusWorkbench.App.Investigation;

/// <summary>
/// Time windows 1: the time window pill and its panel, where a window is a preview until Apply loads what it is
/// missing and checks it; Cancel, Esc or a click outside put back the applied window. Also Shift+click and Ctrl+click
/// on rows.
/// </summary>
public partial class InvestigationWindow
{
    private MessageRow? rangeAnchor;
    private bool closingApplied;

    private void InitializeTimeWindows()
    {
        TimeWindowPanel.DataContext = timeWindows.Picker;
        TimeWindowSummary.DataContext = timeWindows;
        TimeWindowStrip.StartMoved += timeWindows.Picker.MoveStart;
        TimeWindowStrip.EndMoved += timeWindows.Picker.MoveEnd;
        timeWindows.PropertyChanged += TimeWindowsChanged;
        timeWindows.Picker.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(TimeWindowPicker.HasWindow)) UpdateTimeWindowSurface();
        };
        workspace.Surface.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is "" or nameof(InvestigationSurface.IsSearch)) UpdateTimeWindowSurface();
        };
        MessageGrid.PreviewMouseLeftButtonDown += Messages_PreviewMouseLeftButtonDown;
        // Popup.Closed comes later from the dispatcher, after an in-flight Apply may have finished, so cancelling
        // follows IsOpen itself. The descriptor holds the popup until it is removed.
        var isOpen = DependencyPropertyDescriptor.FromProperty(Popup.IsOpenProperty, typeof(Popup));
        isOpen.AddValueChanged(TimeWindowPopup, TimeWindowPopup_IsOpenChanged);
        Closed += (_, _) => isOpen.RemoveValueChanged(TimeWindowPopup, TimeWindowPopup_IsOpenChanged);
        UpdateTimeWindowSurface();
    }

    private void TimeWindowsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(TimeWindowViewModel.IsAvailable) or nameof(TimeWindowViewModel.HasWindow)
            or nameof(TimeWindowViewModel.IsLoading) or nameof(TimeWindowViewModel.CanApply)
            or nameof(TimeWindowViewModel.Loaded) or nameof(TimeWindowViewModel.Summary)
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
        string label = timeWindows.IsLoading
            ? $"Stop ({timeWindows.Loaded.ToString("N0", CultureInfo.CurrentCulture)} loaded)" : "Apply";
        TimeWindowApplyButton.Content = label;
        TimeWindowApplyButton.IsEnabled = timeWindows.IsLoading || timeWindows.CanApply;
        AutomationProperties.SetName(TimeWindowApplyButton, label);
        TimeWindowLoadedNoteText.Text = timeWindows.LoadedNote ?? "";
        TimeWindowLoadedNote.Visibility = timeWindows.LoadedNote is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void TimeWindowPill_Click(object sender, RoutedEventArgs e)
    {
        timeWindows.Open();
        TimeWindowPopup.IsOpen = true;
    }

    private async void TimeWindowApply_Click(object sender, RoutedEventArgs e)
    {
        if (timeWindows.IsLoading)
        {
            timeWindows.StopLoading();
            return;
        }
        bool applied = false;
        await workspace.RunReadAsync(async () => applied = await timeWindows.ApplyAsync());
        if (!applied || !TimeWindowPopup.IsOpen) return;
        closingApplied = true;
        TimeWindowPopup.IsOpen = false;
        closingApplied = false;
    }

    private void TimeWindowCancel_Click(object sender, RoutedEventArgs e) => TimeWindowPopup.IsOpen = false;

    private void TimeWindowPanel_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        TimeWindowPopup.IsOpen = false;
        e.Handled = true;
    }

    // Closing without Apply, by Cancel, Esc or a click outside, puts back the applied window at once.
    private void TimeWindowPopup_IsOpenChanged(object? sender, EventArgs e)
    {
        if (!TimeWindowPopup.IsOpen && !closingApplied) timeWindows.Cancel();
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
