using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ServiceBusWorkbench.Presentation.Investigation;

namespace ServiceBusWorkbench.App.Investigation;

/// <summary>
/// Presets, From/To and the input error of a <see cref="TimeWindowPicker"/>, its DataContext (Time windows
/// 1 and 2).
/// </summary>
public partial class TimeWindowChooser : UserControl
{
    public TimeWindowChooser() => InitializeComponent();

    private TimeWindowPicker? Picker => DataContext as TimeWindowPicker;

    private void AnyTime_Click(object sender, RoutedEventArgs e) => Picker?.Clear();

    private void Choice_Click(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is TimeWindowChoice choice) Picker?.ChoosePreset(choice.Label);
    }

    /// <summary>Custom is set by typing From and To or by dragging the strip, so it takes you to From.</summary>
    private void Custom_Click(object sender, RoutedEventArgs e)
    {
        FromBox.Focus();
        FromBox.SelectAll();
    }

    /// <summary>Enter uses the typed time at once instead of waiting for the field to lose focus.</summary>
    private void Text_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        ((TextBox)sender).GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
        e.Handled = true;
    }
}
