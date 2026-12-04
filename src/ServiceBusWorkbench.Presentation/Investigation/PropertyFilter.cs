namespace ServiceBusWorkbench.Presentation.Investigation;

/// <summary>A property a list can filter on: its stable ID, the name shown, and the group it is listed under.</summary>
public sealed record FilterProperty(string Id, string Label, string Section);

public enum FilterOperator { Equals, NotEquals, Contains }

/// <summary>An operator as the editor offers it.</summary>
public sealed record FilterOperatorChoice(FilterOperator Operator, string Label)
{
    public static IReadOnlyList<FilterOperatorChoice> All { get; } =
        [new(FilterOperator.Equals, "="), new(FilterOperator.NotEquals, "!="), new(FilterOperator.Contains, "contains")];
}

/// <summary>
/// One pill of a filter bar (Filters 1): the property, how it compares and the values. Values compare with the text
/// the list shows; equal and not equal match exact text, contains ignores case.
/// </summary>
public sealed record PropertyFilter
{
    /// <summary>Stands for a missing value in the value list and in a filter's values.</summary>
    public const string None = "(none)";

    public PropertyFilter(FilterProperty property, FilterOperator @operator, IReadOnlyList<string> values)
    {
        ArgumentNullException.ThrowIfNull(property);
        if (values is null || values.Count == 0) throw new ArgumentException("A filter needs at least one value.", nameof(values));
        Property = property;
        Operator = @operator;
        Values = values;
    }

    public FilterProperty Property { get; }
    public FilterOperator Operator { get; }
    public IReadOnlyList<string> Values { get; }

    /// <summary>"tenant : contoso, fabrikam", "region != east" or "tenant contains con"; the UI font has no not-equal sign.</summary>
    public string Label => Property.Label + Operator switch
    {
        FilterOperator.Equals => " : ",
        FilterOperator.NotEquals => " != ",
        _ => " contains "
    } + string.Join(", ", Values);

    /// <param name="value">The shown text of the property, or null when the item does not have it.</param>
    /// <remarks>The editor offers <see cref="None"/> with every operator; with contains, too, it matches a missing value.</remarks>
    public bool Matches(string? value) => Operator switch
    {
        FilterOperator.Equals => Values.Contains(value ?? None, StringComparer.Ordinal),
        FilterOperator.NotEquals => !Values.Contains(value ?? None, StringComparer.Ordinal),
        _ => value is null ? Values.Contains(None, StringComparer.Ordinal)
            : Values.Any(part => value.Contains(part, StringComparison.OrdinalIgnoreCase))
    };
}
