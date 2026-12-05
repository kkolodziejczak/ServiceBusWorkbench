using Azure.Messaging.ServiceBus;
using ServiceBusWorkbench.Presentation.Investigation;

namespace ServiceBusWorkbench.Presentation.Tests;

public sealed class MessageLoadViewModelTests
{
    private static ServiceBusReceivedMessage[] Messages(int count) => Enumerable.Range(1, count)
        .Select(sequence => ServiceBusModelFactory.ServiceBusReceivedMessage(body: BinaryData.FromString("{}"),
            messageId: $"m-{sequence}", sequenceNumber: sequence)).ToArray();

    // The browsed list opens with its first page of 50.
    private static async Task<(WorkspaceFixture Fixture, MessageLoadViewModel Load)> OpenAsync(int count)
    {
        var fixture = await WorkspaceFixture.OpenAsync();
        fixture.Peeks.DeadLetters = Messages(count);
        await fixture.Workspace.Browse.SelectAsync(fixture.Queue, deadLetter: true);
        return (fixture, new MessageLoadViewModel(fixture.Workspace));
    }

    [Fact]
    public async Task The_button_loads_the_remembered_amount_and_starts_at_fifty()
    {
        var (fixture, load) = await OpenAsync(400);
        await using var _ = fixture;
        Assert.Equal("Load 50", load.Label);
        Assert.Equal(["Load 50", "Load 100", "Load 200", "Load 1,000", "Load all"], load.Choices.Select(choice => choice.Label));
        Assert.Equal([true, false, false, false, false], load.Choices.Select(choice => choice.IsCurrent));

        await load.LoadAsync();

        Assert.Equal(100, fixture.Rows.Count);
    }

    [Fact]
    public async Task Choosing_an_amount_loads_it_and_is_remembered_for_the_next_press_and_the_next_session()
    {
        var (fixture, load) = await OpenAsync(1_500);
        await using var _ = fixture;

        await load.ChooseAsync(1_000);

        Assert.Equal(1_050, fixture.Rows.Count);
        Assert.Equal("Load 1,000", load.Label);
        Assert.Equal(1_000, fixture.Store.Saved.LoadAmount);
        Assert.True(load.Choices.Single(choice => choice.Amount == 1_000).IsCurrent);
        Assert.Equal("Load 1,000", new MessageLoadViewModel(fixture.Workspace).Label);

        await load.LoadAsync();
        Assert.Equal(1_500, fixture.Rows.Count);
        Assert.False(load.CanLoad);
    }

    [Fact]
    public async Task Load_all_reads_every_page_and_shows_how_many_are_loaded_meanwhile()
    {
        var (fixture, load) = await OpenAsync(260);
        await using var _ = fixture;
        var labels = new List<string>();
        load.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(load.Label)) labels.Add(load.Label); };

        await load.ChooseAsync(MessageLoadViewModel.All);

        Assert.Equal(260, fixture.Rows.Count);
        Assert.Contains("Stop (250 loaded)", labels);
        Assert.Equal("Load all", load.Label);
        Assert.False(load.IsLoading);
    }

    [Fact]
    public async Task Load_all_stops_when_the_list_is_opened_again_between_pages()
    {
        var (fixture, load) = await OpenAsync(1_500);
        await using var _ = fixture;
        Task? reopened = null;
        // Opening the list again after the first page starts a new list with its own first page.
        load.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(load.Loaded) && load.Loaded == 250 && reopened is null)
                reopened = fixture.Workspace.Browse.SelectAsync(fixture.Queue, deadLetter: true);
        };

        await fixture.Workspace.RunReadAsync(() => load.ChooseAsync(MessageLoadViewModel.All));
        await reopened!;

        Assert.Equal(50, fixture.Rows.Count);
        Assert.False(load.IsLoading);
    }

    [Fact]
    public async Task Stop_ends_loading_after_the_page_being_read()
    {
        var (fixture, load) = await OpenAsync(1_500);
        await using var _ = fixture;
        load.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(load.Loaded) && load.Loaded >= 250) load.Stop(); };

        await load.ChooseAsync(1_000);

        Assert.Equal(250, fixture.Rows.Count);
        Assert.True(load.CanLoad);
    }
}
