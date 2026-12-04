using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ServiceBusWorkbench.Presentation.Investigation;

namespace ServiceBusWorkbench.App.Investigation;

/// <summary>
/// Found windows, presets, From/To and the input error of a <see cref="TimeWindowPicker"/>, its DataContext (Time windows
/// 1 and 2). <see cref="Trailing"/> is shown after From/To, for the list's own window action.
/// </summary>
public partial class TimeWindowChooser : UserControl
{
    public static readonly DependencyProperty TrailingProperty =
        DependencyProperty.Register(nameof(Trailing), typeof(object), typeof(TimeWindowChooser));

    public TimeWindowChooser() => InitializeComponent();

    public object? Trailing { get => GetValue(TrailingProperty); set => SetValue(TrailingProperty, value); }

    private TimeWindowPicker? Picker => DataContext as TimeWindowPicker;

    private void Choice_Click(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is TimeWindowChoice choice) Picker?.Choose(choice.Window);
    }

    /// <summary>Enter uses the typed time at once instead of waiting for the field to lose focus.</summary>
    private void Text_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        ((TextBox)sender).GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
        e.Handled = true;
    }
}
