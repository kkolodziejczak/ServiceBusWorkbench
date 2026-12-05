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

    public static string Timestamp(DateTimeOffset value, DateDisplayFormat format, bool seconds = true)
    {
        var (first, second) = TimestampLines(value, format, seconds);
        return first + " " + second;
    }

    /// <summary><see cref="Timestamp"/> on two lines, split between its halves, for a list cell.</summary>
    public static string TwoLineTimestamp(DateTimeOffset value, DateDisplayFormat format, bool seconds = true)
    {
        var (first, second) = TimestampLines(value, format, seconds);
        return first + "\n" + second;
    }

    /// <summary>The two halves of <see cref="Timestamp"/> in the order it writes them, for a cell that shows them on two lines.</summary>
    public static (string First, string Second) TimestampLines(DateTimeOffset value, DateDisplayFormat format, bool seconds = true) =>
        (Date(value.DateTime, format), value.ToString(seconds ? "HH:mm:ss" : "HH:mm", CultureInfo.CurrentCulture));
}
