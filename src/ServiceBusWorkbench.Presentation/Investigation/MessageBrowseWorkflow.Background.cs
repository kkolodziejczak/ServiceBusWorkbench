using ServiceBusWorkbench.Core.Investigation;
using ServiceBusWorkbench.Core.ServiceBus;

namespace ServiceBusWorkbench.Presentation.Investigation;

public sealed partial class MessageBrowseWorkflow
{
    private sealed record CachedPage(DeliveryPager Pager, IReadOnlyList<MessageDelivery> Deliveries);
    private readonly Dictionary<WatchTarget, CachedPage> backgroundPages = [];
    private Dictionary<WatchTarget, EntityAddress[]> watchedScopes = [];
    private IReadOnlyList<WatchPreference> watchRules = [];
    private CancellationTokenSource? backgroundCancellation;
    private Task backgroundRefresh = Task.CompletedTask;
    public bool HasWatchedTargets => watchedScopes.Count > 0;
    /// <summary>The background refresh in progress, or a completed task when none is running.</summary>
    public Task CurrentBackgroundRefresh => backgroundRefresh;
    public event Action<string>? BackgroundRefreshWarning;

    public void SetWatchRules(IReadOnlyList<WatchPreference> rules)
    {
        if (watchRules.SequenceEqual(rules)) return;
        CancelBackgroundRefresh();
        watchRules = rules.ToArray();
        ReconcileWatchedScopes();
        RememberWatchedPage();
    }

    private void ReconcileWatchedScopes()
    {
        // Use reconciled nodes: an incomplete discovery must not remove previously known targets.
        var snapshot = new EntityDiscoverySnapshot(AllEntities().Select(node => node.Observation!).ToArray(),
            DateTimeOffset.UtcNow, true, []);
        var targets = new WatchScopeResolver().Resolve(watchRules, snapshot).ToHashSet();
        var scopes = targets.ToDictionary(target => target, target => new[] { target.Address });
        foreach (var topic in AllEntities().Where(node => node.Kind == nameof(EntityKind.Topic)))
        {
            var sources = topic.Children.Select(child => child.Address!).ToArray();
            foreach (var messageBucket in new[] { MessageBucket.Active, MessageBucket.DeadLetter })
                if (sources.Length > 0 && sources.All(source => targets.Contains(new(source, messageBucket))))
                    scopes.Add(new(topic.Address!, messageBucket), sources);
        }
        foreach (var key in backgroundPages.Keys.ToArray())
            if (!scopes.TryGetValue(key, out var sources) || !watchedScopes.TryGetValue(key, out var previous)
                || !sources.SequenceEqual(previous)) backgroundPages.Remove(key);
        watchedScopes = scopes;
        OnPropertyChanged(nameof(HasWatchedTargets));
    }

    private void RememberWatchedPage()
    {
        if (selectedEntity?.Address is not { } address || pager is null) return;
        var key = new WatchTarget(address, bucket);
        if (watchedScopes.ContainsKey(key))
            backgroundPages[key] = new(pager, Messages.Where(row => row.ObservationDetail.Length == 0).Select(row => row.Delivery).ToArray());
    }

    public Task RefreshBackgroundAsync(bool refreshSelected = true)
    {
        if (session is null || !backgroundRefresh.IsCompleted) return backgroundRefresh;
        backgroundRefresh = RefreshBackgroundCoreAsync(session, generation, refreshSelected);
        return backgroundRefresh;
    }

    public void RestoreWatchedMessages()
    {
        if (busy || selectedEntity?.Address is not { } address
            || !backgroundPages.TryGetValue(new(address, bucket), out var cached)) return;
        pager = cached.Pager;
        ApplyRefreshedDeliveries(cached.Deliveries);
        NotifyScope();
    }

    private async Task RefreshBackgroundCoreAsync(BrokerSession capturedSession, long capturedGeneration, bool refreshSelected)
    {
        using var cancellation = new CancellationTokenSource(ReadTimeout, clock);
        backgroundCancellation = cancellation;
        try
        {
            var discovery = await capturedSession.Browser.DiscoverAsync(cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();
            cancellation.CancelAfter(Timeout.InfiniteTimeSpan); // From here each entity's read has its own timeout.
            if (session != capturedSession || generation != capturedGeneration) return;
            ApplySnapshot(discovery);
            Recount();
            var scopes = watchedScopes.ToDictionary(pair => pair.Key, pair => pair.Value);
            if (refreshSelected && !busy && selectedEntity?.Address is { } address)
                scopes.TryAdd(new(address, bucket), selectedEntity.Kind == nameof(EntityKind.Topic)
                    ? selectedEntity.Children.Select(child => child.Address!).ToArray() : [address]);
            foreach (var (key, sources) in scopes)
            {
                cancellation.Token.ThrowIfCancellationRequested();
                bool visible = !busy && selectedEntity?.Address == key.Address && bucket == key.Bucket;
                if (busy && selectedEntity?.Address == key.Address && bucket == key.Bucket) continue;
                int selectionVersion = version;
                if (refreshSelected && visible && pager is not null && pager.Sources.SequenceEqual(sources))
                {
                    await RefreshOpenListInBackgroundAsync(cancellation.Token);
                    continue;
                }
                backgroundPages.TryGetValue(key, out var previous);
                int pageSize = key.Address.Kind switch
                {
                    EntityKind.Topic => preferences.TopicPageSize,
                    EntityKind.Subscription => preferences.SubscriptionPageSize,
                    _ => preferences.QueuePageSize
                };
                int depth = Math.Max(pageSize, visible ? Messages.Count : previous?.Deliveries.Count ?? 0);
                var refreshed = new DeliveryPager(capturedSession.Messages);
                refreshed.Reset(capturedGeneration, sources, key.Bucket);
                using var read = new CancellationTokenSource(ReadTimeout, clock);
                using var stopping = cancellation.Token.Register(read.Cancel);
                try
                {
                    var deliveries = await ReadAsync(refreshed, depth, read);
                    cancellation.Token.ThrowIfCancellationRequested();
                    if (session != capturedSession || generation != capturedGeneration) return;
                    if (backgroundPages.GetValueOrDefault(key) != previous) continue;
                    deliveries.RemoveAll(delivery => deleted.Contains(delivery.Identity));
                    if (watchedScopes.TryGetValue(key, out var currentSources) && currentSources.SequenceEqual(sources))
                    {
                        backgroundPages[key] = new(refreshed, deliveries);
                    }
                    if (refreshSelected && visible && selectionVersion == version && !busy)
                    {
                        EndListCheck();
                        pager = refreshed;
                        ApplyRefreshedDeliveries(deliveries);
                        NotifyScope();
                    }
                }
                catch (Exception) when (!cancellation.IsCancellationRequested)
                {
                    BackgroundRefreshWarning?.Invoke($"Background refresh failed for {key.Address.Name} ({key.Bucket}). The last loaded messages are retained; refresh will retry.");
                }
            }
        }
        catch (Exception) when (cancellation.IsCancellationRequested) { }
        catch (Exception)
        {
            BackgroundRefreshWarning?.Invoke("Background refresh could not discover the namespace. The last loaded messages are retained; refresh will retry.");
        }
        finally
        {
            if (ReferenceEquals(backgroundCancellation, cancellation)) backgroundCancellation = null;
        }
    }

    // The open list as Refresh brings it up to date: the messages after the last loaded one, then a check if the count
    // says so. The list is busy while it reads, so loading more waits instead of sharing the pager.
    private async Task RefreshOpenListInBackgroundAsync(CancellationToken stop)
    {
        var operationVersion = ++version;
        using var read = new CancellationTokenSource(ReadTimeout, clock);
        using var stopping = stop.Register(read.Cancel);
        readCancellation = read;
        IsBusy = true;
        try
        {
            PrepareRefresh();
            await ReadNewArrivalsAsync(read);
            if (operationVersion != version) return;
            RememberWatchedPage();
            CheckIfOutOfDate(automatic: true);
        }
        catch (Exception) when (stop.IsCancellationRequested || operationVersion != version) { }
        catch (Exception)
        {
            BackgroundRefreshWarning?.Invoke($"Background refresh failed for {selectedEntity?.Name}. The last loaded messages are retained; refresh will retry.");
        }
        finally
        {
            if (operationVersion == version)
            {
                IsBusy = false;
                readCancellation = null;
                NotifyScope();
            }
        }
    }

    public void CancelBackgroundRefresh() => backgroundCancellation?.Cancel();

    public async Task StopBackgroundRefreshAsync()
    {
        CancelBackgroundRefresh();
        await backgroundRefresh;
    }
}
