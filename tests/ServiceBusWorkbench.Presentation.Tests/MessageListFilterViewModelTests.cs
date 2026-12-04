using Azure.Messaging.ServiceBus;
using ServiceBusWorkbench.Presentation.Investigation;

namespace ServiceBusWorkbench.Presentation.Tests;

public sealed class MessageListFilterViewModelTests
{
    private static readonly DateTimeOffset Start = new(2026, 7, 21, 10, 0, 0, TimeSpan.Zero);

    // 120 dead letters a minute apart; tenants repeat contoso, fabrikam, northwind; pages hold 50.
    private static ServiceBusReceivedMessage[] Messages(int count = 120) => Enumerable.Range(1, count)
        .Select(sequence => ServiceBusModelFactory.ServiceBusReceivedMessage(body: BinaryData.FromString("{}"),
            messageId: $"m-{sequence}", sequenceNumber: sequence, enqueuedTime: Start.AddMinutes(sequence),
            subject: sequence % 2 == 0 ? "OrderPlaced" : "OrderPaid",
            properties: new Dictionary<string, object> { ["tenant"] = (sequence % 3) switch { 0 => "contoso", 1 => "fabrikam", _ => "northwind" } }))
        .ToArray();

    private static async Task<(WorkspaceFixture Fixture, MessageListFilterViewModel Filters)> OpenAsync(int count = 120)
    {
        var fixture = await WorkspaceFixture.OpenAsync();
        fixture.Peeks.DeadLetters = Messages(count);
        await fixture.Workspace.Browse.SelectAsync(fixture.Queue, deadLetter: true);
        return (fixture, new MessageListFilterViewModel(fixture.Workspace));
    }

    private static void Filter(MessageListFilterViewModel filters, string propertyId, params string[] values)
    {
        filters.Bar.BeginAdd();
        filters.Bar.EditProperty = filters.Bar.Properties.Single(property => property.Id == propertyId);
        foreach (var value in values) filters.Bar.EditValues.Single(choice => choice.Value == value).IsChecked = true;
        filters.Bar.Apply();
    }

    private static long[] Visible(WorkspaceFixture fixture) =>
        fixture.Rows.Where(row => !row.IsFilteredOut).Select(row => row.Key.SequenceNumber).ToArray();

    [Fact]
    public async Task Properties_are_the_system_ones_and_the_application_ones_on_loaded_messages_with_their_values()
    {
        var (fixture, filters) = await OpenAsync();
        await using var _ = fixture;

        filters.Bar.BeginAdd();

        Assert.Contains(filters.Bar.Properties, property => property is { Id: "system:Subject", Section: "System properties" });
        Assert.Contains(filters.Bar.Properties, property => property is { Id: "application:tenant", Label: "tenant", Section: "Application properties" });
        Assert.DoesNotContain(filters.Bar.Properties, property => property.Id is MessageColumnCatalog.Event or MessageColumnCatalog.Enqueued);
        filters.Bar.EditProperty = filters.Bar.Properties.Single(property => property.Id == "application:tenant");
        Assert.Equal([("fabrikam", 17), ("northwind", 17), ("contoso", 16)],
            filters.Bar.EditValues.Select(value => (value.Value, value.Count)));
    }

    [Fact]
    public async Task A_filter_hides_rows_that_do_not_match_unchecks_them_and_counts_loaded_and_matching()
    {
        var (fixture, filters) = await OpenAsync();
        await using var _ = fixture;
        fixture.Workspace.Browse.SetAllChecked(true);
        Assert.Equal("", filters.Summary);

        Filter(filters, "application:tenant", "contoso");

        Assert.Equal(Enumerable.Range(1, 50).Where(sequence => sequence % 3 == 0).Select(sequence => (long)sequence), Visible(fixture));
        Assert.All(fixture.Rows, row => Assert.Equal(!row.IsFilteredOut, row.IsSelected));
        Assert.Equal(16, fixture.Workspace.Browse.SelectedCount);
        Assert.Equal("50 loaded · 16 match", filters.Summary);

        fixture.Workspace.Browse.SetAllChecked(true);
        Assert.Equal(16, fixture.Workspace.Browse.SelectedCount);

        filters.Bar.Remove(filters.Bar.Filters[0]);
        Assert.Equal(50, Visible(fixture).Length);
        Assert.Equal("", filters.Summary);
    }

    [Fact]
    public async Task Pills_combine_and_rows_loaded_later_are_filtered_as_they_arrive()
    {
        var (fixture, filters) = await OpenAsync();
        await using var _ = fixture;
        Filter(filters, "application:tenant", "contoso", "fabrikam");
        Filter(filters, "system:Subject", "OrderPlaced");

        await fixture.Workspace.Browse.LoadMoreAsync();

        Assert.Equal(Enumerable.Range(1, 100).Where(sequence => sequence % 2 == 0 && sequence % 3 != 2).Select(sequence => (long)sequence),
            Visible(fixture));
        Assert.Equal("100 loaded · 33 match", filters.Summary);
    }

    [Fact]
    public async Task Load_all_reads_every_page_and_can_stop_after_the_page_being_read()
    {
        var (fixture, filters) = await OpenAsync(count: 260);
        await using var _ = fixture;
        Assert.True(filters.CanLoadAll);

        var loads = new List<int>();
        filters.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(filters.Loaded)) loads.Add(filters.Loaded); };
        await filters.LoadAllAsync();

        Assert.Equal(260, fixture.Rows.Count);
        Assert.Equal([100, 150, 200, 250, 260], loads);
        Assert.False(filters.IsLoadingAll);
        Assert.False(filters.CanLoadAll);
    }

    [Fact]
    public async Task Stopping_load_all_ends_it_after_the_current_page()
    {
        var (fixture, filters) = await OpenAsync(count: 260);
        await using var _ = fixture;
        filters.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(filters.Loaded) && filters.Loaded == 150) filters.StopLoading(); };

        await filters.LoadAllAsync();

        Assert.Equal(150, fixture.Rows.Count);
        Assert.True(filters.CanLoadAll);
    }

    [Fact]
    public async Task Time_windows_cover_only_the_rows_a_filter_shows()
    {
        var (fixture, filters) = await OpenAsync();
        await using var _ = fixture;
        var windows = new TimeWindowViewModel(fixture.Workspace, filters);
        Filter(filters, "application:tenant", "contoso");

        windows.Picker.Choose(new(Start, Start.AddHours(1)));

        Assert.Equal(16, fixture.Workspace.Browse.SelectedCount);
        Assert.All(fixture.Rows.Where(row => row.IsSelected), row => Assert.False(row.IsFilteredOut));
        Assert.Equal(16, windows.Picker.Found.Sum(found => found.Count));
    }
}
