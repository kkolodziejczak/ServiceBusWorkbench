using System.Globalization;
using System.Windows.Data;

namespace ServiceBusWorkbench.App.Investigation.Resources;

/// <summary>A tooltip for a value: an empty value has none, because WPF shows an empty bubble for an empty text.</summary>
public sealed class ValueToolTip : IValueConverter
{
    public static ValueToolTip Instance { get; } = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is string { Length: 0 } ? null : value;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}
