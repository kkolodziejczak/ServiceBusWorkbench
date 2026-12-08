using ServiceBusWorkbench.Presentation.Investigation;

namespace ServiceBusWorkbench.Presentation.Tests;

public sealed class FilterBarViewModelTests
{
    private sealed record Item(string? Tenant, string? Region);

    private static readonly Item[] Items =
    [
        new("contoso", "west"), new("contoso", "east"), new("fabrikam", "west"), new("northwind", null), new("Contoso Ltd", "west")
    ];

    private static readonly FilterProperty Tenant = new("application:tenant", "tenant", "Application properties");
    private static readonly FilterProperty Region = new("application:region", "region", "Application properties");

    private static string? Read(Item item, string id) => id == Tenant.Id ? item.Tenant : item.Region;

    private static (FilterBarViewModel Bar, List<int> Changes) Open()
    {
        var changes = new List<int>();
        var bar = new FilterBarViewModel(() => [Tenant, Region], id => Items.Select(item => Read(item, id)));
        bar.Changed += () => changes.Add(bar.Filters.Count);
        return (bar, changes);
    }

    private static string[] Matching(FilterBarViewModel bar) =>
        Items.Where(item => bar.Matches(id => Read(item, id))).Select(item => $"{item.Tenant}/{item.Region}").ToArray();

    [Fact]
    public void Editing_a_pill_whose_property_no_item_has_now_still_offers_that_property()
    {
        var gone = new FilterProperty("application:batch", "batch", "Application properties");
        var properties = new List<FilterProperty> { Tenant, gone };
        var bar = new FilterBarViewModel(() => properties.ToArray(), id => Items.Select(item => Read(item, id)));
        bar.BeginAdd();
        bar.EditProperty = gone;
        bar.CustomValue = "7";
        bar.Apply();
        properties.Remove(gone); // The rows with a batch were replaced by others.

        bar.BeginEdit(bar.Filters.Single());

        Assert.Contains(gone, bar.Properties);
        Assert.Equal(gone, bar.EditProperty);
        Assert.True(bar.CanApply);
    }

    [Fact]
    public void Adding_a_filter_offers_the_properties_and_the_values_seen_with_their_counts()
    {
        var (bar, _) = Open();

        bar.BeginAdd();

        Assert.True(bar.IsEditing);
        Assert.Equal([Tenant, Region], bar.Properties);
        bar.EditProperty = Tenant;
        Assert.Equal([("contoso", 2), ("Contoso Ltd", 1), ("fabrikam", 1), ("northwind", 1)],
            bar.EditValues.Select(value => (value.Value, value.Count)));
        bar.EditProperty = Region;
        Assert.Equal([("west", 3), ("east", 1), ("(none)", 1)], bar.EditValues.Select(value => (value.Value, value.Count)));
    }

    [Fact]
    public void Applying_checked_values_adds_a_pill_and_rows_match_any_of_them()
    {
        var (bar, changes) = Open();
        bar.BeginAdd();
        bar.EditProperty = Tenant;
        bar.EditValues.Single(value => value.Value == "contoso").IsChecked = true;
        bar.EditValues.Single(value => value.Value == "fabrikam").IsChecked = true;

        bar.Apply();

        Assert.False(bar.IsEditing);
        Assert.Equal("tenant : contoso, fabrikam", Assert.Single(bar.Filters).Label);
        Assert.Equal(["contoso/west", "contoso/east", "fabrikam/west"], Matching(bar));
        Assert.Equal([1], changes);
    }

    [Fact]
    public void Not_equal_contains_and_a_custom_value_combine_with_other_pills()
    {
        var (bar, _) = Open();
        bar.BeginAdd();
        bar.EditProperty = Tenant;
        bar.EditOperator = FilterOperator.Contains;
        bar.CustomValue = "CONTOSO";
        bar.Apply();
        bar.BeginAdd();
        bar.EditProperty = Region;
        bar.EditOperator = FilterOperator.NotEquals;
        bar.EditValues.Single(value => value.Value == "east").IsChecked = true;
        bar.Apply();

        Assert.Equal(["tenant contains CONTOSO", "region != east"], bar.Filters.Select(filter => filter.Label));
        Assert.Equal(["contoso/west", "Contoso Ltd/west"], Matching(bar));
    }

    [Fact]
    public void A_missing_value_matches_none_and_not_equal_but_never_equal_or_contains()
    {
        Assert.True(new PropertyFilter(Region, FilterOperator.Equals, [PropertyFilter.None]).Matches(null));
        Assert.False(new PropertyFilter(Region, FilterOperator.Equals, ["west"]).Matches(null));
        Assert.True(new PropertyFilter(Region, FilterOperator.NotEquals, ["west"]).Matches(null));
        Assert.False(new PropertyFilter(Region, FilterOperator.Contains, ["w"]).Matches(null));
    }

    [Fact]
    public void Contains_with_the_offered_none_value_matches_a_missing_value_like_equal_does()
    {
        var filter = new PropertyFilter(Region, FilterOperator.Contains, ["we", PropertyFilter.None]);

        Assert.True(filter.Matches(null));
        Assert.True(filter.Matches("west"));
        Assert.False(filter.Matches("east"));
    }

    [Fact]
    public void Editing_a_pill_starts_from_its_values_and_removing_it_matches_everything_again()
    {
        var (bar, changes) = Open();
        bar.BeginAdd();
        bar.EditProperty = Tenant;
        bar.EditValues.Single(value => value.Value == "northwind").IsChecked = true;
        bar.Apply();

        bar.BeginEdit(bar.Filters[0]);
        Assert.Equal(Tenant, bar.EditProperty);
        Assert.Equal(["northwind"], bar.EditValues.Where(value => value.IsChecked).Select(value => value.Value));
        bar.EditValues.Single(value => value.Value == "fabrikam").IsChecked = true;
        bar.Apply();
        Assert.Equal("tenant : fabrikam, northwind", Assert.Single(bar.Filters).Label);

        bar.Remove(bar.Filters[0]);
        Assert.Empty(bar.Filters);
        Assert.Equal(Items.Length, Matching(bar).Length);
        Assert.Equal([1, 1, 0], changes);
    }

    [Fact]
    public void Add_puts_a_value_not_in_the_list_into_it_checked_and_the_count_follows_the_choice()
    {
        var (bar, _) = Open();
        bar.BeginAdd();
        bar.EditProperty = Tenant;
        Assert.Equal("", bar.SelectedSummary);
        Assert.False(bar.CanAddCustomValue);

        bar.EditValues.Single(value => value.Value == "fabrikam").IsChecked = true;
        Assert.Equal("1 selected", bar.SelectedSummary);
        bar.CustomValue = "  tailspin  ";
        Assert.True(bar.CanAddCustomValue);
        bar.AddCustomValue();

        Assert.Equal("", bar.CustomValue);
        var added = bar.EditValues.Last();
        Assert.Equal(("tailspin", 0, true), (added.Value, added.Count, added.IsChecked));
        Assert.Contains(added, bar.VisibleEditValues);
        Assert.Equal("2 selected", bar.SelectedSummary);
        added.IsChecked = false;
        Assert.Equal("1 selected", bar.SelectedSummary);

        // Adding a value that is already offered checks it instead of listing it twice.
        bar.CustomValue = "contoso";
        bar.AddCustomValue();
        Assert.Single(bar.EditValues, value => value.Value == "contoso");
        Assert.True(bar.EditValues.Single(value => value.Value == "contoso").IsChecked);

        bar.Apply();
        Assert.Equal("tenant : contoso, fabrikam", Assert.Single(bar.Filters).Label);
    }

    [Fact]
    public void Cancel_and_an_empty_choice_change_nothing_and_search_narrows_the_values()
    {
        var (bar, changes) = Open();
        bar.BeginAdd();
        bar.EditProperty = Tenant;
        bar.ValueSearch = "con";
        Assert.Equal(["contoso", "Contoso Ltd"], bar.VisibleEditValues.Select(value => value.Value));
        Assert.False(bar.CanApply);
        bar.Apply();
        Assert.True(bar.IsEditing);

        bar.Cancel();

        Assert.False(bar.IsEditing);
        Assert.Empty(bar.Filters);
        Assert.Empty(changes);
    }
}
