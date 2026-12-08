using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using ServiceBusWorkbench.Presentation.Investigation;

namespace ServiceBusWorkbench.App.Investigation;

/// <summary>
/// The filter pills, + filter and the filter editor of a <see cref="FilterBarViewModel"/>, its DataContext (Filters 1).
/// It only groups the offered properties by section and passes clicks to the view model.
/// </summary>
public partial class FilterPills : UserControl
{
    public FilterPills()
    {
        InitializeComponent();
        OperatorList.ItemsSource = FilterOperatorChoice.All;
        DataContextChanged += (_, e) =>
        {
            if (e.OldValue is FilterBarViewModel old) old.PropertyChanged -= BarChanged;
            if (e.NewValue is FilterBarViewModel bar) bar.PropertyChanged += BarChanged;
        };
    }

    private FilterBarViewModel? Bar => DataContext as FilterBarViewModel;

    private void BarChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(FilterBarViewModel.Properties) || Bar is not { } bar) return;
        var view = CollectionViewSource.GetDefaultView(bar.Properties);
        if (view.GroupDescriptions.Count == 0) view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(FilterProperty.Section)));
    }

    private void Add_Click(object sender, RoutedEventArgs e) => Bar?.BeginAdd();

    private void Edit_Click(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is PropertyFilter filter) Bar?.BeginEdit(filter);
    }

    private void Remove_Click(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is PropertyFilter filter) Bar?.Remove(filter);
    }

    private void Apply_Click(object sender, RoutedEventArgs e) => Bar?.Apply();

    private void AddValue_Click(object sender, RoutedEventArgs e)
    {
        Bar?.AddCustomValue();
        CustomValueBox.Focus();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => Bar?.Cancel();

    // Clicking outside or pressing Escape closes the popup; that is a cancel.
    private void Editor_Closed(object? sender, EventArgs e)
    {
        if (Bar is { IsEditing: true } bar) bar.Cancel();
    }

    // Enter in the add field adds its value; anywhere else it applies, except on a list or dropdown item, which it picks.
    private void Editor_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { Bar?.Cancel(); e.Handled = true; }
        else if (e.Key != Key.Enter || Bar is not { } bar || e.OriginalSource is ListBoxItem || PropertyList.IsDropDownOpen) return;
        else if (ReferenceEquals(e.OriginalSource, CustomValueBox) && bar.CanAddCustomValue) { bar.AddCustomValue(); e.Handled = true; }
        else if (bar.CanApply) { bar.Apply(); e.Handled = true; }
    }
}
