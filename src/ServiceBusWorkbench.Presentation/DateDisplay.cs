using System.Globalization;
using ServiceBusWorkbench.Core.Investigation;

namespace ServiceBusWorkbench.Presentation;

/// <summary>Formats UI dates only. Payloads, persisted instants and exports remain invariant.</summary>
public static class DateDisplay
{
    public static string Date(DateTime value, DateDisplayFormat format, CultureInfo? culture = null)
    {
        culture ??= CultureInfo.CurrentCulture;
        return value.ToString(DatePattern(format, culture), culture);
    }

    private static string DatePattern(DateDisplayFormat format, CultureInfo culture) => format switch
    {
        DateDisplayFormat.Iso => "yyyy-MM-dd",
        DateDisplayFormat.DayFirst => "dd'/'MM'/'yyyy",
        DateDisplayFormat.MonthFirst => "MM'/'dd'/'yyyy",
        DateDisplayFormat.NamedMonth => "dd MMM yyyy",
        _ => culture.DateTimeFormat.ShortDatePattern
    };

    /// <summary>Reads a date and time to the minute written the way <see cref="Timestamp"/> shows it without seconds.</summary>
    public static bool TryParseTimestamp(string? text, DateDisplayFormat format, out DateTime value)
    {
        var culture = CultureInfo.CurrentCulture;
        return DateTime.TryParseExact(text?.Trim(), DatePattern(format, culture) + " HH:mm", culture, DateTimeStyles.None, out value);
    }

    public static string Timestamp(DateTimeOffset value, DateDisplayFormat format, bool seconds = true) =>
        Date(value.DateTime, format) + value.ToString(seconds ? " HH:mm:ss" : " HH:mm", CultureInfo.CurrentCulture);
}
