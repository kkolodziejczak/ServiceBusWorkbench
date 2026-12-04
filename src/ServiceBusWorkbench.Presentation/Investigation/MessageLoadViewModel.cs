using System.ComponentModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using ServiceBusWorkbench.Core.Investigation;

namespace ServiceBusWorkbench.Presentation.Investigation;

/// <summary>An amount the Load button offers, as its menu shows it.</summary>
public sealed record LoadAmountChoice(int Amount, string Label, bool IsCurrent);

/// <summary>
/// The split Load button of a browsed list (Load 1): it loads the remembered amount of further messages, or every
/// remaining one, and turns into Stop with the count while it reads. Picking an amount loads it and remembers it.
/// </summary>
public sealed class MessageLoadViewModel : ObservableObject
{
    /// <summary>The amount that stands for every remaining message.</summary>
    public const int All = WorkspacePreferences.LoadAllAmount;

    public static IReadOnlyList<int> Amounts { get; } = [50, 100, 200, 1_000, All];

    private readonly InvestigationWorkspace workspace;
    private CancellationTokenSource? loading;
    private int loaded;

    public MessageLoadViewModel(InvestigationWorkspace workspace)
    {
        this.workspace = workspace ?? throw new ArgumentNullException(nameof(workspace));
        workspace.Browse.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MessageBrowseWorkflow.CanLoadMore)) OnPropertyChanged(nameof(CanLoad));
        };
        workspace.Search.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MessageSearchWorkflow.IsActive)) OnPropertyChanged(nameof(CanLoad));
        };
        workspace.PropertyChanged += WorkspaceChanged;
    }

    /// <summary>The remembered amount; <see cref="All"/> loads every remaining message.</summary>
    public int Amount => Amounts.Contains(workspace.Preferences.LoadAmount) ? workspace.Preferences.LoadAmount : Amounts[0];

    public IReadOnlyList<LoadAmountChoice> Choices =>
        Amounts.Select(amount => new LoadAmountChoice(amount, LabelOf(amount), amount == Amount)).ToArray();

    /// <summary>"Load 1,000", "Load all", or "Stop (1,250 loaded)" while it reads.</summary>
    public string Label => IsLoading ? $"Stop ({Count(loaded)} loaded)" : LabelOf(Amount);

    public bool IsLoading => loading is not null;

    /// <summary>How many messages are loaded while it reads.</summary>
    public int Loaded { get => loaded; private set { if (SetProperty(ref loaded, value)) OnPropertyChanged(nameof(Label)); } }

    /// <summary>Loading is offered for a browsed list with more pages; search results continue with their own button.</summary>
    public bool CanLoad => !workspace.Surface.IsSearch && workspace.Browse.CanLoadMore;

    /// <summary>Remembers the amount and loads it.</summary>
    public async Task ChooseAsync(int amount)
    {
        if (!Amounts.Contains(amount)) throw new ArgumentOutOfRangeException(nameof(amount));
        await workspace.UpdateLoadAmountAsync(amount);
        await LoadAsync();
    }

    /// <summary>Loads the remembered amount of further messages, in pages, until there are no more or <see cref="Stop"/>.</summary>
    public async Task LoadAsync()
    {
        if (loading is not null || !CanLoad) return;
        var browse = workspace.Browse;
        int target = Amount == All ? int.MaxValue : browse.Messages.Count + Amount;
        using var stop = new CancellationTokenSource();
        loading = stop;
        Loaded = browse.Messages.Count;
        Announce();
        try
        {
            await browse.LoadPagesAsync(_ =>
            {
                Loaded = browse.Messages.Count;
                return browse.Messages.Count < target;
            }, stop.Token, () => (int)Math.Min(DeliveryPager.MaximumPageSize, (long)target - browse.Messages.Count));
        }
        finally
        {
            loading = null;
            Announce();
        }
    }

    /// <summary>Ends loading after the page being read.</summary>
    public void Stop() => loading?.Cancel();

    private void Announce()
    {
        OnPropertyChanged(nameof(IsLoading));
        OnPropertyChanged(nameof(Label));
        OnPropertyChanged(nameof(CanLoad));
    }

    private void WorkspaceChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(InvestigationWorkspace.Preferences)) return;
        OnPropertyChanged(nameof(Amount));
        OnPropertyChanged(nameof(Choices));
        OnPropertyChanged(nameof(Label));
    }

    private static string LabelOf(int amount) => amount == All ? "Load all" : $"Load {Count(amount)}";

    private static string Count(int value) => value.ToString("N0", CultureInfo.CurrentCulture);
}
