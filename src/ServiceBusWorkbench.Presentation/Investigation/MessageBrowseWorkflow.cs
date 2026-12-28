using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using ServiceBusWorkbench.Core.Investigation;
using ServiceBusWorkbench.Core.ServiceBus;
using ServiceBusWorkbench.Presentation;

namespace ServiceBusWorkbench.Presentation.Investigation;

/// <summary>How loading pages ended: nothing more was wanted or left, the user stopped it, or the list changed under it.</summary>
public enum PagesLoaded { Finished, Stopped, Interrupted }

public sealed partial class MessageBrowseWorkflow : ObservableObject
{
    // A broker that stops answering ends a read; a long read that keeps receiving pages does not.
    private static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(30);
    private readonly TimeProvider clock;
    private BrokerSession? session;
    private DeliveryPager? pager;
    private CancellationTokenSource? readCancellation;
    private long generation;
    private readonly HashSet<DeliveryIdentity> deleted = [];
    private int version;
    private bool busy;
    private EntityNode? selectedEntity;
    private MessageRow? focusedMessage;
    private MessageBucket bucket;
    private string entityFilter = string.Empty;
    private WorkspacePreferences preferences = new();

    public MessageBrowseWorkflow(TimeProvider? clock = null)
    {
        this.clock = clock ?? TimeProvider.System;
        messages.CollectionChanged += IndexRows;
    }

    public ObservableCollection<EntityNode> Roots { get; } = [];
    private readonly ReplaceableCollection<MessageRow> messages = [];
    public ObservableCollection<MessageRow> Messages => messages;
    public EntityNode? SelectedEntity => selectedEntity;
    public EntityDiscoverySnapshot? DiscoverySnapshot { get; private set; }
    public long DiscoveryGeneration => generation;
    public bool IsConnected => session is not null;
    public MessageRow? FocusedMessage
    {
        get => focusedMessage;
        set => SetProperty(ref focusedMessage, value);
    }
    public bool IsBusy { get => busy; private set => SetProperty(ref busy, value); }
    public bool IsDeadLetter => bucket == MessageBucket.DeadLetter;
    public bool CanLoadMore => HasMore && !busy;

    /// <summary>The entity has messages beyond the loaded ones, also while a page is being read.</summary>
    public bool HasMore => session is not null && selectedEntity is not null && (pager?.HasMore ?? false);
    public string EntityPath => selectedEntity?.Path ?? "Select an entity";
    public int SelectedCount => Messages.Count(row => row.IsSelected);
    public string CountSummary => selectedEntity is null ? "" :
        UsesObservedCounts ? ObservedCountSummary() :
        $"{Messages.Count} loaded · {selectedEntity.DisplayMessageCount} Active · {selectedEntity.DisplayScheduledCount} Scheduled · {selectedEntity.DisplayDlqCount} DLQ";
    private bool UsesObservedCounts => session?.Factory?.SupportsRuntimeCounts == false;

    private string ObservedCountSummary()
    {
        if (selectedEntity!.GetObservedCount(bucket) is not { } count) return $"{Messages.Count} loaded · counting…";
        var scanned = preferences.TimestampDisplay == TimestampDisplay.Local ? count.CheckedAtUtc.ToLocalTime() : count.CheckedAtUtc;
        string zone = preferences.TimestampDisplay == TimestampDisplay.Local ? "" : " UTC";
        return $"{Messages.Count} loaded · {count.Deliveries.Count:N0} observed · scanned {DateDisplay.Timestamp(scanned, preferences.DateFormat)}{zone}";
    }
    public bool ShowsSource => selectedEntity?.Kind == nameof(EntityKind.Topic);

    public void SetPreferences(WorkspacePreferences value)
    {
        preferences = value;
        foreach (var row in Messages) row.SetTimeDisplay(value.TimestampDisplay, value.DateFormat);
        foreach (var node in AllEntities()) node.SetDateFormat(value.DateFormat);
        OnPropertyChanged(nameof(CountSummary));
    }

    public void SetSession(BrokerSession? value, long connectionGeneration)
    {
        Cancel();
        EndListCheck();
        CancelBackgroundRefresh();
        backgroundPages.Clear();
        watchedScopes.Clear();
        generation = connectionGeneration;
        DiscoverySnapshot = null;
        session = value;
        counter?.Stop();
        opened.Clear();
        countedNodes.Clear();
        counter = value is not null && UsesObservedCounts
            ? new(value.Messages, connectionGeneration, ListedFrom, PublishCount, CountFailed, clock) : null;
        OnPropertyChanged(nameof(DiscoverySnapshot));
        OnPropertyChanged(nameof(IsConnected));
        deleted.Clear();
        selectedEntity = null;
        pager = null;
        FocusedMessage = null;
        ReplaceMessages([]);
        Roots.Clear();
        if (value is not null) ApplySnapshot(value.Snapshot);
        NotifyScope();
    }

    public void ApplySnapshot(EntityDiscoverySnapshot snapshot)
    {
        var previousAddress = selectedEntity?.Address;
        var existingNodes = AllEntities()
            .Where(node => node.Address is not null)
            .GroupBy(node => node.Address!)
            .ToDictionary(group => group.Key, group => group.First());
        var observations = snapshot.Entities.ToList();
        if (!snapshot.IsComplete)
        {
            var observedAddresses = observations
                .Select(item => new EntityAddress(item.Entity.Kind, item.Entity.Name, item.Entity.TopicName))
                .ToHashSet();
            observations.AddRange(existingNodes.Values
                .Where(node => node.Observation is not null && !observedAddresses.Contains(node.Address!))
                .Select(node => CreateStaleObservation(node.Observation!)));
        }
        // Update the tree in place: replacing the selected node makes WPF select its parent,
        // which would reload the list and close open popups on every refresh.
        var queues = ReuseGroup("Queues");
        var topics = ReuseGroup("Topics");
        EntityNode.ReconcileChildren(queues.Children, observations
            .Where(item => item.Entity.Kind == EntityKind.Queue)
            .Select(item => ReconcileNode(item, existingNodes)).ToList());
        var topicNodes = new List<EntityNode>();
        foreach (var item in observations.Where(item => item.Entity.Kind == EntityKind.Topic))
        {
            var topic = ReconcileNode(item, existingNodes);
            bool hadSubscriptions = topic.Children.Count > 0;
            EntityNode.ReconcileChildren(topic.Children, observations
                .Where(child => child.Entity.Kind == EntityKind.Subscription &&
                    string.Equals(child.Entity.TopicName, item.Entity.Name, StringComparison.OrdinalIgnoreCase))
                .Select(child => ReconcileNode(child, existingNodes)).ToList());
            if (hadSubscriptions && topic.Children.Count == 0)
            {
                topic.SetObservedCount(MessageBucket.Active, null);
                topic.SetObservedCount(MessageBucket.DeadLetter, null);
            }
            topicNodes.Add(topic);
        }
        EntityNode.ReconcileChildren(topics.Children, topicNodes);
        EntityNode.ReconcileChildren(Roots, [queues, topics]);
        selectedEntity = AllEntities().FirstOrDefault(node => node.Address == previousAddress);
        if (UsesObservedCounts) ObservedDeliveryCounts.AggregateTopics(AllEntities());
        ApplyEntityFilter();
        DiscoverySnapshot = snapshot;
        ReconcileWatchedScopes();
        OnPropertyChanged(nameof(DiscoverySnapshot));
        NotifyScope();
    }

    private static EntityObservation CreateStaleObservation(EntityObservation previous)
    {
        const string detail = "Discovery incomplete; this entity was not returned by the latest discovery.";
        static CountObservation Stale(string detail) => new(null, CountAvailability.Stale, detail);
        return previous with
        {
            Counts = new EntityCountObservation(Stale(detail), Stale(detail), Stale(detail))
        };
    }

    public IEnumerable<EntityNode> AllEntities() => Roots.SelectMany(root => root.Children)
        .SelectMany(node => new[] { node }.Concat(node.Children));

    public void FilterEntities(string text)
    {
        entityFilter = text ?? string.Empty;
        ApplyEntityFilter();
    }

    private void ApplyEntityFilter()
    {
        string text = entityFilter;
        foreach (var root in Roots)
        {
            foreach (var node in root.Children)
            {
                bool matches = node.Path.Contains(text, StringComparison.OrdinalIgnoreCase);
                foreach (var child in node.Children)
                    child.IsVisible = matches || child.Path.Contains(text, StringComparison.OrdinalIgnoreCase);
                node.IsVisible = matches || node.Children.Any(child => child.IsVisible);
            }
            root.IsVisible = root.Children.Any(node => node.IsVisible);
        }
    }

    private EntityNode ReconcileNode(EntityObservation observation, IReadOnlyDictionary<EntityAddress, EntityNode> existingNodes)
    {
        EntityAddress address = new(observation.Entity.Kind, observation.Entity.Name, observation.Entity.TopicName);
        if (existingNodes.TryGetValue(address, out EntityNode? existing))
        {
            existing.UpdateObservation(observation);
            existing.SetDateFormat(preferences.DateFormat);
            return existing;
        }

        var node = new EntityNode(observation.Entity.Name, observation.Entity.Kind.ToString(), observation);
        node.SetDateFormat(preferences.DateFormat);
        return node;
    }

    private EntityNode ReuseGroup(string name) =>
        Roots.FirstOrDefault(root => root.IsGroup && root.Name == name) ?? new EntityNode(name, "Group");

    public async Task SelectAsync(EntityNode node, bool deadLetter)
    {
        if (session is null || node.IsGroup) return;
        Cancel();
        EndListCheck();
        selectedEntity = node;
        bucket = deadLetter ? MessageBucket.DeadLetter : MessageBucket.Active;
        CountFirstTime(node);
        FocusedMessage = null;
        ReplaceMessages([]);
        if (backgroundPages.TryGetValue(new(node.Address!, bucket), out var cached))
        {
            pager = cached.Pager;
            ApplyRefreshedDeliveries(cached.Deliveries);
            NotifyScope();
            return;
        }
        pager = CreatePager();
        NotifyScope();
        int selection = version + 1;
        await LoadMoreAsync();
        if (version == selection) matchedCount = BrokerCount();
    }

    public async Task OpenKnownAsync(MessageRow known)
    {
        if (session is null || known.Key.ConnectionGeneration != generation || deleted.Contains(known.Key)) return;
        EntityNode? entity = AllEntities().FirstOrDefault(node => node.Address == known.Key.Source);
        if (entity is null) return;
        MessageRow? current = Messages.FirstOrDefault(row => row.Key == known.Key);
        if (current is not null && selectedEntity == entity && IsDeadLetter == known.IsDeadLetter)
        {
            FocusedMessage = current;
            return;
        }
        Task selection = SelectAsync(entity, known.IsDeadLetter);
        int selectionVersion = version;
        await selection;
        if (known.Key.ConnectionGeneration != generation || selectedEntity != entity || version != selectionVersion || deleted.Contains(known.Key)) return;
        MessageRow? observed = Messages.FirstOrDefault(row => row.Key == known.Key);
        if (observed is null)
        {
            observed = new MessageRow(known.Delivery, preferences.TimestampDisplay, preferences.DateFormat);
            observed.MarkRetainedAsUnobserved();
            AddRow(observed);
            NotifyScope();
        }
        FocusedMessage = observed;
    }

    private DeliveryPager CreatePager()
    {
        var result = new DeliveryPager(session!.Messages);
        result.Reset(generation, ListSources(), bucket);
        return result;
    }

    /// <summary>Reads the next page of the list.</summary>
    public Task LoadMoreAsync() => LoadPagesAsync(_ => false, CancellationToken.None);

    /// <summary>
    /// Loads pages while there are more, until <paramref name="another"/> says no after a page or
    /// <paramref name="stop"/> is cancelled; the page being read always finishes. It reads only the list it started
    /// on: another read running, or the list opened again (another entity, bucket or connection, or the same one from
    /// the start), interrupts it without asking <paramref name="another"/>. A page that fails throws; one the broker
    /// did not send in time throws a <see cref="TimeoutException"/> that says so, unless <paramref name="stop"/> was
    /// cancelled meanwhile, which makes it a stop.
    /// </summary>
    /// <remarks>
    /// The pages are one read: the list is busy until the last page, and its count, filters and strip are announced
    /// once when it ends, so loading a whole DLQ costs each page only its own rows.
    /// </remarks>
    /// <param name="another">Given the rows the last page added; returns whether to read the next page.</param>
    /// <param name="pageSize">How many to read in the next page; the entity's page size when not given.</param>
    public async Task<PagesLoaded> LoadPagesAsync(Func<IReadOnlyList<MessageRow>, bool> another, CancellationToken stop,
        Func<int>? pageSize = null)
    {
        if (busy) return PagesLoaded.Interrupted;
        if (!HasMore) return PagesLoaded.Finished;
        var list = pager!;
        var operationVersion = ++version;
        IsBusy = true;
        // Only reading changes until the read ends; announcing the whole list would filter and redraw it for nothing.
        OnPropertyChanged(nameof(CanLoadMore));
        try
        {
            while (true)
            {
                if (stop.IsCancellationRequested) return PagesLoaded.Stopped;
                IReadOnlyList<MessageRow>? added;
                try { added = await ReadPageAsync(list, pageSize?.Invoke() ?? PageSize(), operationVersion, stop); }
                catch (OperationCanceledException) when (stop.IsCancellationRequested && operationVersion == version)
                {
                    return PagesLoaded.Stopped; // The page being read ran out of time after the user stopped the read.
                }
                if (added is null) return PagesLoaded.Interrupted;
                if (!another(added)) return PagesLoaded.Finished;
                if (operationVersion != version || pager != list) return PagesLoaded.Interrupted;
                if (!HasMore) return PagesLoaded.Finished;
            }
        }
        finally
        {
            if (operationVersion == version)
            {
                IsBusy = false;
                RememberWatchedPage();
                NotifyScope();
            }
        }
    }

    /// <summary>
    /// Reads the next page of <paramref name="list"/> and adds its rows. The pager has moved past a page it returned,
    /// so the rows are added also when the read was stopped meanwhile, as long as the list is still the one read;
    /// otherwise the list would skip them.
    /// </summary>
    /// <returns>The rows the page added, or null when the read was stopped or replaced.</returns>
    private async Task<IReadOnlyList<MessageRow>?> ReadPageAsync(DeliveryPager list, int take, int operationVersion,
        CancellationToken stop)
    {
        using var cancellation = new CancellationTokenSource(ReadTimeout, clock);
        readCancellation = cancellation;
        IReadOnlyList<MessageDelivery> deliveries;
        try { deliveries = await list.LoadNextAsync(take, cancellation.Token); }
        catch (OperationCanceledException) when (operationVersion == version && !stop.IsCancellationRequested)
        {
            // Nobody stopped this read, so the broker gave up on it or it ran out of time.
            throw new TimeoutException("The list could not be loaded further: the broker did not send the next page in time.");
        }
        finally
        {
            if (ReferenceEquals(readCancellation, cancellation)) readCancellation = null;
        }
        if (pager != list) return null;
        var added = AddRows(deliveries);
        if (operationVersion == version) return added;
        NotifyScope(); // The read that was stopped announces nothing more, so the kept rows are announced here.
        return null;
    }

    private List<MessageRow> AddRows(IReadOnlyList<MessageDelivery> deliveries)
    {
        var added = new List<MessageRow>();
        bool updated = false;
        foreach (var delivery in deliveries)
        {
            if (deleted.Contains(delivery.Identity)) continue;
            if (rowsByKey.TryGetValue(delivery.Identity, out var existing))
            {
                existing.UpdateDelivery(delivery);
                updated = true;
            }
            else
            {
                var row = new MessageRow(delivery, preferences.TimestampDisplay, preferences.DateFormat);
                AddRow(row);
                added.Add(row);
            }
        }
        if (updated) RowsRevision++;
        FocusedMessage ??= Messages.FirstOrDefault();
        return added;
    }

    private int PageSize() => selectedEntity?.Kind switch
    {
        nameof(EntityKind.Topic) => preferences.TopicPageSize,
        nameof(EntityKind.Subscription) => preferences.SubscriptionPageSize,
        _ => preferences.QueuePageSize
    };

    public Task RefreshAsync() => RefreshAsync(CancellationToken.None);

    /// <param name="stop">Ends the refresh, keeping the listed messages and the entities discovered so far.</param>
    public async Task RefreshAsync(CancellationToken stop)
    {
        if (session is null || busy) return;
        snapshotBeforeRefresh = DiscoverySnapshot;
        DiscoverySnapshot = null;
        OnPropertyChanged(nameof(DiscoverySnapshot));
        var operationVersion = ++version;
        using var cancellation = new CancellationTokenSource(ReadTimeout, clock);
        readCancellation = cancellation;
        using var stopping = stop.Register(cancellation.Cancel);
        IsBusy = true;
        NotifyScope();
        try
        {
            var snapshot = await session.Browser.DiscoverAsync(cancellation.Token);
            if (operationVersion != version) return;
            stop.ThrowIfCancellationRequested();
            var address = selectedEntity?.Address;
            var target = Math.Max(PageSize(), Messages.Count);
            ApplySnapshot(snapshot);
            Recount();
            if (selectedEntity is null || address is null)
            {
                pager = null;
                FocusedMessage = null;
                ReplaceMessages([]);
                NotifyScope();
                return;
            }
            // A topic that gained or lost a subscription is read again from the start.
            if (pager is not null && pager.Sources.SequenceEqual(ListSources()))
            {
                PrepareRefresh();
                await ReadNewArrivalsAsync(cancellation);
                if (operationVersion != version) return;
                stop.ThrowIfCancellationRequested();
                RememberWatchedPage();
                // Only automatic refresh passes a stop it can cancel.
                CheckIfOutOfDate(automatic: stop.CanBeCanceled);
                return;
            }
            EndListCheck();
            var refreshedPager = CreatePager();
            var deliveries = await ReadAsync(refreshedPager, target, cancellation);
            if (operationVersion != version) return;
            stop.ThrowIfCancellationRequested();
            pager = refreshedPager;
            ApplyRefreshedDeliveries(deliveries);
            RememberWatchedPage();
            matchedCount = BrokerCount();
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested && operationVersion == version)
        {
            RestoreSnapshot();
        }
        finally
        {
            if (operationVersion == version)
            {
                snapshotBeforeRefresh = null;
                IsBusy = false;
                readCancellation = null;
                NotifyScope();
            }
        }
    }

    private EntityDiscoverySnapshot? snapshotBeforeRefresh;

    // A refresh that was ended before it discovered the entities again leaves the known ones valid.
    private void RestoreSnapshot()
    {
        if (DiscoverySnapshot is not null || snapshotBeforeRefresh is null) return;
        DiscoverySnapshot = snapshotBeforeRefresh;
        OnPropertyChanged(nameof(DiscoverySnapshot));
    }

    // Reads up to target deliveries, giving each page the whole timeout.
    private static async Task<List<MessageDelivery>> ReadAsync(DeliveryPager source, int target, CancellationTokenSource cancellation)
    {
        var deliveries = new List<MessageDelivery>();
        while (deliveries.Count < target && source.HasMore)
        {
            cancellation.CancelAfter(ReadTimeout);
            var page = await source.LoadNextAsync(Math.Min(DeliveryPager.MaximumPageSize, target - deliveries.Count), cancellation.Token);
            deliveries.AddRange(page);
            if (page.Count == 0) break;
        }
        return deliveries;
    }

    /// <summary>Counts refreshes of the listed rows, which can change them in place without changing the list.</summary>
    public int RowsRevision { get; private set; }

    private void ApplyRefreshedDeliveries(IReadOnlyList<MessageDelivery> deliveries)
    {
        MessageRow? oldFocused = FocusedMessage;
        DeliveryIdentity? oldFocusedKey = oldFocused?.Key;
        var oldRows = Messages.ToDictionary(row => row.Key);
        var rows = new List<MessageRow>(deliveries.Count + Messages.Count);
        var observedKeys = new HashSet<DeliveryIdentity>();
        foreach (MessageDelivery delivery in deliveries)
        {
            if (deleted.Contains(delivery.Identity) || !observedKeys.Add(delivery.Identity)) continue;
            if (oldRows.TryGetValue(delivery.Identity, out MessageRow? existing))
            {
                existing.UpdateDelivery(delivery);
                rows.Add(existing);
            }
            else
            {
                rows.Add(new MessageRow(delivery, preferences.TimestampDisplay, preferences.DateFormat));
            }
        }

        foreach (MessageRow row in Messages)
        {
            if (!observedKeys.Contains(row.Key) && (row.IsSelected || ReferenceEquals(row, oldFocused)))
            {
                row.MarkRetainedAsUnobserved();
                rows.Add(row);
            }
        }

        ReconcileMessages(rows);
        RowsRevision++;
        FocusedMessage = oldFocusedKey is not null
            ? Messages.FirstOrDefault(row => row.Key == oldFocusedKey) ?? Messages.FirstOrDefault()
            : Messages.FirstOrDefault();
    }

    /// <summary>Checks or unchecks every message and announces the new count once, not once per row.</summary>
    public void SetAllChecked(bool value) => SetChecked(_ => value);

    /// <summary>
    /// Checks the shown messages <paramref name="isChecked"/> accepts, unchecks the rest and every hidden one, and
    /// announces the count once.
    /// </summary>
    public void SetChecked(Func<MessageRow, bool> isChecked)
    {
        checkingAll = true;
        try { foreach (var row in Messages) row.IsSelected = !row.IsFilteredOut && isChecked(row); }
        finally { checkingAll = false; }
        OnPropertyChanged(nameof(SelectedCount));
    }

    private bool checkingAll;

    public void ForgetDeleted(IReadOnlySet<DeliveryIdentity> identities)
    {
        var newlyDeleted = identities.Where(identity => identity.ConnectionGeneration == generation && !deleted.Contains(identity)).ToArray();
        deleted.UnionWith(newlyDeleted);
        // The broker's count drops by the listed rows the app deleted; that alone does not need a check. A check that
        // already removed them counted the broker without them.
        if (matchedCount is { } count)
            matchedCount = count - newlyDeleted.Count(identity => rowsByKey.TryGetValue(identity, out var row) && row.ObservationDetail.Length == 0);
        ReconcileMessages(Messages.Where(row => !deleted.Contains(row.Key)).ToArray());
        if (FocusedMessage is not null && deleted.Contains(FocusedMessage.Key)) FocusedMessage = Messages.FirstOrDefault();
        if (UsesObservedCounts) ObservedDeliveryCounts.ForgetDeleted(AllEntities().ToArray(), deleted);
        NotifyScope();
    }

    public void Cancel()
    {
        ++version;
        readCancellation?.Cancel();
        readCancellation = null;
        RestoreSnapshot();
        snapshotBeforeRefresh = null;
        IsBusy = false;
        NotifyScope();
    }

    private void ReplaceMessages(IReadOnlyList<MessageRow> rows)
    {
        foreach (var row in Messages) row.PropertyChanged -= RowChanged;
        foreach (var row in rows) row.PropertyChanged += RowChanged;
        messages.ReplaceAll(rows);
    }

    // Beyond this many changes one redraw of the whole list is faster than drawing each change.
    private const int MostSingleChanges = 1_000;

    private void ReconcileMessages(IReadOnlyList<MessageRow> desiredRows)
    {
        var desiredIndexes = new Dictionary<MessageRow, int>(desiredRows.Count);
        for (int index = 0; index < desiredRows.Count; index++) desiredIndexes.TryAdd(desiredRows[index], index);
        int kept = Messages.Count(desiredIndexes.ContainsKey);
        if (kept == 0 || Messages.Count + desiredIndexes.Count - 2 * kept > MostSingleChanges)
        {
            ReplaceMessages(desiredRows);
            return;
        }

        // Rows that left go first: while they stay, every row after them would have to move.
        for (int index = Messages.Count - 1; index >= 0; index--)
        {
            if (desiredIndexes.ContainsKey(Messages[index])) continue;
            Messages[index].PropertyChanged -= RowChanged;
            Messages.RemoveAt(index);
        }
        var existing = Messages.ToHashSet();
        MoveMisplacedToEnd(desiredIndexes);
        for (int index = 0; index < desiredRows.Count; index++)
        {
            MessageRow desired = desiredRows[index];
            if (index < Messages.Count && ReferenceEquals(Messages[index], desired)) continue;
            if (existing.Contains(desired)) Messages.Move(Messages.IndexOf(desired), index);
            else
            {
                desired.PropertyChanged += RowChanged;
                Messages.Insert(index, desired);
            }
        }
    }

    // Keeps the longest run of rows already in the desired order where it is, so one misplaced row moves alone.
    private void MoveMisplacedToEnd(IReadOnlyDictionary<MessageRow, int> desiredIndexes)
    {
        var order = Messages.Select(row => desiredIndexes[row]).ToArray();
        var stable = LongestIncreasingRun(order);
        int end = order.Length - 1;
        for (int index = end; index >= 0; index--)
        {
            if (stable.Contains(order[index])) continue;
            if (index != end) Messages.Move(index, end);
            end--;
        }
    }

    // The values of a longest increasing subsequence.
    private static HashSet<int> LongestIncreasingRun(int[] values)
    {
        var tails = new List<int>(); // per run length, the index of the smallest value that ends such a run
        var previous = new int[values.Length];
        var byValue = Comparer<int>.Create((left, right) => values[left].CompareTo(values[right]));
        for (int index = 0; index < values.Length; index++)
        {
            int length = tails.BinarySearch(index, byValue);
            if (length < 0) length = ~length;
            previous[index] = length == 0 ? -1 : tails[length - 1];
            if (length == tails.Count) tails.Add(index);
            else tails[length] = index;
        }
        var run = new HashSet<int>(tails.Count);
        for (int index = tails.Count == 0 ? -1 : tails[^1]; index >= 0; index = previous[index]) run.Add(values[index]);
        return run;
    }

    private void AddRow(MessageRow row)
    {
        if (deleted.Contains(row.Key)) return;
        row.PropertyChanged += RowChanged;
        Messages.Add(row);
    }

    // The listed rows by delivery, kept by every change of the list, so a page finds its rows without a pass over all.
    private readonly Dictionary<DeliveryIdentity, MessageRow> rowsByKey = [];

    private void IndexRows(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == NotifyCollectionChangedAction.Reset)
        {
            rowsByKey.Clear();
            foreach (var row in Messages) rowsByKey[row.Key] = row;
            return;
        }
        foreach (MessageRow row in e.OldItems ?? Array.Empty<MessageRow>())
            if (rowsByKey.TryGetValue(row.Key, out var indexed) && ReferenceEquals(indexed, row)) rowsByKey.Remove(row.Key);
        foreach (MessageRow row in e.NewItems ?? Array.Empty<MessageRow>()) rowsByKey[row.Key] = row;
    }

    private void RowChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MessageRow.IsSelected) && !checkingAll) OnPropertyChanged(nameof(SelectedCount));
    }

    private void NotifyScope()
    {
        OnPropertyChanged(nameof(SelectedEntity));
        OnPropertyChanged(nameof(EntityPath));
        OnPropertyChanged(nameof(IsDeadLetter));
        OnPropertyChanged(nameof(CanLoadMore));
        OnPropertyChanged(nameof(SelectedCount));
        OnPropertyChanged(nameof(CountSummary));
        OnPropertyChanged(nameof(ShowsSource));
    }
}
