using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;

namespace ServiceBusWorkbench.Presentation.Investigation;

/// <summary>A value offered while editing a filter: its text, how many items have it, and whether it is chosen.</summary>
public sealed class FilterValueChoice(string value, int count, bool isChecked) : ObservableObject
{
    private bool isChecked = isChecked;

    public string Value { get; } = value;
    public int Count { get; } = count;
    public bool IsChecked { get => isChecked; set => SetProperty(ref isChecked, value); }
}

/// <summary>
/// The filter pills of a list and the editor that adds or changes one (Filters 1). Pills combine with and; the values of
/// one pill with or. It knows nothing of the list: it reads the properties and the shown values it is given, and
/// raises <see cref="Changed"/> when the pills change.
/// </summary>
public sealed class FilterBarViewModel : ObservableObject
{
    private readonly Func<IReadOnlyList<FilterProperty>> readProperties;
    private readonly Func<string, IEnumerable<string?>> valuesOf;
    private PropertyFilter? editing;
    private bool isEditing;
    private IReadOnlyList<FilterProperty> properties = [];
    private FilterProperty? editProperty;
    private FilterOperator editOperator;
    private IReadOnlyList<FilterValueChoice> editValues = [];
    private string valueSearch = "";
    private string customValue = "";

    /// <param name="properties">The properties the list's items have now.</param>
    /// <param name="valuesOf">The shown value of a property for every item, null where an item does not have it.</param>
    public FilterBarViewModel(Func<IReadOnlyList<FilterProperty>> properties, Func<string, IEnumerable<string?>> valuesOf)
    {
        readProperties = properties ?? throw new ArgumentNullException(nameof(properties));
        this.valuesOf = valuesOf ?? throw new ArgumentNullException(nameof(valuesOf));
    }

    /// <summary>Raised after a pill is added, changed or removed.</summary>
    public event Action? Changed;

    public ObservableCollection<PropertyFilter> Filters { get; } = [];

    public bool HasFilters => Filters.Count > 0;

    public bool IsEditing { get => isEditing; private set => SetProperty(ref isEditing, value); }

    /// <summary>The properties offered in the editor, read when it opens.</summary>
    public IReadOnlyList<FilterProperty> Properties { get => properties; private set => SetProperty(ref properties, value); }

    public FilterProperty? EditProperty
    {
        get => editProperty;
        set
        {
            if (!SetProperty(ref editProperty, value)) return;
            OfferValues(value);
        }
    }

    public FilterOperator EditOperator { get => editOperator; set => SetProperty(ref editOperator, value); }

    /// <summary>The values the items have for the edited property, most common first, with a missing value last.</summary>
    public IReadOnlyList<FilterValueChoice> EditValues { get => editValues; private set => SetProperty(ref editValues, value); }

    public string ValueSearch
    {
        get => valueSearch;
        set { if (SetProperty(ref valueSearch, value ?? "")) OnPropertyChanged(nameof(VisibleEditValues)); }
    }

    /// <summary>A value typed instead of, or as well as, the offered ones; Apply also takes it when it was not added.</summary>
    public string CustomValue
    {
        get => customValue;
        set
        {
            if (!SetProperty(ref customValue, value ?? "")) return;
            OnPropertyChanged(nameof(CanAddCustomValue));
            ChoiceChanged();
        }
    }

    public bool CanAddCustomValue => customValue.Trim().Length > 0;

    /// <summary>"n selected" beside the Values label (Filter editor 2b), empty while nothing is chosen.</summary>
    public string SelectedSummary => ChosenValues().Count is var count and > 0 ? $"{count} selected" : "";

    /// <summary>
    /// Puts the typed value into the offered values, checked, so the editor shows everything the filter will match; a
    /// value already offered is checked instead of listed twice.
    /// </summary>
    public void AddCustomValue()
    {
        string value = customValue.Trim();
        if (value.Length == 0) return;
        if (editValues.FirstOrDefault(choice => string.Equals(choice.Value, value, StringComparison.Ordinal)) is { } offered)
            offered.IsChecked = true;
        else
        {
            var added = new FilterValueChoice(value, 0, true);
            added.PropertyChanged += (_, _) => ChoiceChanged();
            EditValues = [.. editValues, added];
            OnPropertyChanged(nameof(VisibleEditValues));
        }
        CustomValue = "";
    }

    /// <summary>The offered values whose text contains the search, ignoring case.</summary>
    public IReadOnlyList<FilterValueChoice> VisibleEditValues => string.IsNullOrWhiteSpace(valueSearch) ? editValues
        : editValues.Where(value => value.Value.Contains(valueSearch.Trim(), StringComparison.OrdinalIgnoreCase)).ToArray();

    public bool CanApply => editProperty is not null && ChosenValues().Count > 0;

    /// <summary>True when the item, read through <paramref name="read"/>, passes every pill.</summary>
    public bool Matches(Func<string, string?> read)
    {
        foreach (var filter in Filters)
            if (!filter.Matches(read(filter.Property.Id))) return false;
        return true;
    }

    /// <summary>Opens the editor for a new pill.</summary>
    public void BeginAdd() => Open(null);

    /// <summary>Opens the editor on an existing pill, with its property, operator and values.</summary>
    public void BeginEdit(PropertyFilter filter) => Open(filter ?? throw new ArgumentNullException(nameof(filter)));

    /// <summary>Adds the edited pill, or replaces the one being edited; does nothing until a value is chosen.</summary>
    public void Apply()
    {
        if (!CanApply) return;
        var filter = new PropertyFilter(editProperty!, editOperator, ChosenValues());
        int index = editing is null ? -1 : Filters.IndexOf(editing);
        if (index >= 0) Filters[index] = filter;
        else Filters.Add(filter);
        Close();
        Announce();
    }

    public void Cancel() => Close();

    public void Remove(PropertyFilter filter)
    {
        if (Filters.Remove(filter)) Announce();
    }

    private void Open(PropertyFilter? filter)
    {
        editing = filter;
        // A pill's property stays offered while no item has it, so the pill can still be edited.
        var offered = readProperties();
        Properties = filter is null || offered.Contains(filter.Property) ? offered : [.. offered, filter.Property];
        CustomValue = "";
        EditOperator = filter?.Operator ?? FilterOperator.Equals;
        editProperty = filter?.Property;
        OnPropertyChanged(nameof(EditProperty));
        OfferValues(editProperty);
        IsEditing = true;
    }

    private void OfferValues(FilterProperty? property)
    {
        var chosen = editing is { } current && current.Property == property
            ? current.Values.ToHashSet(StringComparer.Ordinal) : [];
        var offered = property is null ? [] : valuesOf(property.Id)
            .GroupBy(text => text ?? PropertyFilter.None, StringComparer.Ordinal)
            .Select(group => (Value: group.Key, Count: group.Count()))
            .OrderByDescending(item => item.Count)
            .ThenBy(item => item.Value == PropertyFilter.None)
            .ThenBy(item => item.Value, StringComparer.CurrentCultureIgnoreCase)
            .Select(item => new FilterValueChoice(item.Value, item.Count, chosen.Remove(item.Value)))
            .ToList();
        // Values a pill had that no item has now stay offered, so editing a pill never drops them silently.
        offered.AddRange(chosen.Select(missing => new FilterValueChoice(missing, 0, true)));
        foreach (var choice in offered) choice.PropertyChanged += (_, _) => ChoiceChanged();
        EditValues = offered;
        ValueSearch = "";
        OnPropertyChanged(nameof(VisibleEditValues));
        ChoiceChanged();
    }

    private void ChoiceChanged()
    {
        OnPropertyChanged(nameof(CanApply));
        OnPropertyChanged(nameof(SelectedSummary));
    }

    private List<string> ChosenValues()
    {
        var chosen = editValues.Where(value => value.IsChecked).Select(value => value.Value).ToList();
        string custom = customValue.Trim();
        if (custom.Length > 0 && !chosen.Contains(custom, StringComparer.Ordinal)) chosen.Add(custom);
        return chosen;
    }

    private void Close()
    {
        editing = null;
        IsEditing = false;
    }

    private void Announce()
    {
        OnPropertyChanged(nameof(HasFilters));
        Changed?.Invoke();
    }
}
