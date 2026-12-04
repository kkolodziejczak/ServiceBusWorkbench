using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using ServiceBusWorkbench.Presentation.Investigation.Inspection;
using ServiceBusWorkbench.Presentation.Services;
using ServiceBusWorkbench.Core.Investigation;
using ServiceBusWorkbench.Core.Connection;
using ServiceBusWorkbench.Core.ServiceBus;

namespace ServiceBusWorkbench.Presentation.Investigation;

public sealed partial class InvestigationWorkspace : ObservableObject, IAsyncDisposable
{
    private readonly IWorkspacePreferencesStore store;
    private readonly BrokerConnectionWorkflow connections;
    private readonly Func<ConnectionProfile, IReplayCopySender> createReplaySender;
    private readonly Func<ConnectionProfile, EntityAddress, IDlqDeleteReceiver> createDeleteReceiver;
    private readonly TimeProvider clock;
    private readonly Func<Guid> newReplayId;
    private readonly SemaphoreSlim saveGate = new(1, 1);
    private readonly SemaphoreSlim lifecycleGate = new(1, 1);
    private readonly object disposeSync = new();
    private BrokerSession? session;
    private CancellationTokenSource? connectCancellation;
    private long generation;
    private int disposeStarted;
    private Task? disposeTask;
    private bool connecting;
    private bool initialized;
    private bool watchBaselineReady;
    private string? readinessWarning;
    private WorkspacePreferences preferences = new();
    public MessageBrowseWorkflow Browse { get; } = new();
    public MessageSearchWorkflow Search { get; } = new();
    public MessageWatchWorkflow Watch { get; } = new();
    public InvestigationSurface Surface { get; }
    public DeliveryInspector Inspector { get; } = new();
    private readonly ReplaceableCollection<ActivityEntry> activity = [];
    public ObservableCollection<ActivityEntry> Activity => activity;
    public Func<InvestigationProfile, Task<bool>> ConfirmWarning { get; set; } = _ => Task.FromResult(false);
    public Func<Task<bool>> ConfirmDiscard { get; set; } = () => Task.FromResult(false);
    public WorkspacePreferences Preferences => preferences;
    public InvestigationProfile SelectedProfile => preferences.Profiles.First(profile => profile.Id == preferences.SelectedProfileId);
    public bool IsConnected => session is not null;
    /// <summary>The clock behind activity timestamps, replay times and the automatic refresh.</summary>
    public TimeProvider Clock => clock;
    public long ConnectionGeneration => generation;
    public bool IsConnecting => connecting;
    public string HealthText => connecting ? "Connecting…" : !IsConnected ? "Disconnected" : readinessWarning is null ? "Connected" : "Warning";
    public string HealthDetail => readinessWarning ?? (IsConnected ? "Administration and runtime peek access verified." : "Connect to inspect messages.");
    public string Status
    {
        get
        {
            var latest = Activity.LastOrDefault();
            return (latest?.StatusSummary ?? latest?.Message ?? "Choose a connection to begin.").ReplaceLineEndings(" ");
        }
    }

    public InvestigationWorkspace(IWorkspacePreferencesStore store, BrokerConnectionWorkflow connections,
        Func<ConnectionProfile, IReplayCopySender>? createReplaySender = null,
        Func<ConnectionProfile, EntityAddress, IDlqDeleteReceiver>? createDeleteReceiver = null,
        TimeProvider? timeProvider = null, Func<Guid>? replayIdSource = null)
    {
        this.store = store;
        this.connections = connections;
        this.createReplaySender = createReplaySender ?? (profile => new ReplayCopySender(profile));
        this.createDeleteReceiver = createDeleteReceiver ?? ((profile, source) => new DlqDeleteReceiver(profile, source));
        clock = timeProvider ?? TimeProvider.System;
        newReplayId = replayIdSource ?? Guid.NewGuid;
        Surface = new(Browse, Search);
        Surface.PropertyChanged += SurfaceChanged;
        Watch.Warning += WatchWarning;
        Watch.Polled += WatchPolled;
        Watch.DiscoveryUpdated += WatchDiscoveryUpdated;
        Browse.BackgroundRefreshWarning += BackgroundRefreshWarning;
        Browse.Messages.CollectionChanged += ReplayRowsChanged;
        Search.Messages.CollectionChanged += ReplayRowsChanged;
        PropertyChanged += ReplayRowPreferencesChanged;
    }

    private void WatchDiscoveryUpdated(EntityDiscoverySnapshot snapshot)
    {
        Browse.ApplySnapshot(snapshot);
        OnPropertyChanged(nameof(Watch));
    }

    private void WatchWarning(string message) => Log(message, true);
    private void BackgroundRefreshWarning(string message) => Log(message, true);

    private void WatchPolled(WatchPollResult result)
    {
        if (result.BaselinesPending > 0) watchBaselineReady = false;
        else if (!watchBaselineReady)
        {
            watchBaselineReady = true;
            Log("Watch baseline ready. New arrivals will be reported.", watch: true);
        }
        foreach (var failure in result.Failures)
            Log($"Watch {failure.Target.Address.TopicName}/{failure.Target.Address.Name} · {failure.Target.Bucket}: {failure.Message}", true);
    }

    private void SurfaceChanged(object? sender, PropertyChangedEventArgs e)
    {
        Inspector.Select(Surface.FocusedMessage?.Delivery);
    }

    public async Task InitializeAsync()
    {
        if (Volatile.Read(ref disposeStarted) != 0) return;
        var result = await store.LoadAsync(CancellationToken.None);
        await lifecycleGate.WaitAsync();
        try
        {
            if (Volatile.Read(ref disposeStarted) != 0) return;
            preferences = result.Preferences with { LogExpanded = false };
            Browse.SetPreferences(preferences);
            Search.SetPreferences(preferences);
            initialized = true;
            NotifyConnection();
            if (result.Warning is not null) Log(result.Warning, true);
        }
        finally { lifecycleGate.Release(); }
        if (preferences.WasConnected) await ConnectAsync();
    }

    public async Task ConnectAsync()
    {
        if (Volatile.Read(ref disposeStarted) != 0 || connecting || IsConnected) return;
        var profile = SelectedProfile;
        if (!await ApproveWarningAsync(profile)) return;
        if (Volatile.Read(ref disposeStarted) != 0 || !string.Equals(profile.Id, preferences.SelectedProfileId, StringComparison.Ordinal)) return;
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        connectCancellation = cancellation;
        var attempt = ++generation;
        connecting = true;
        NotifyConnection();
        try
        {
            var connected = await connections.ConnectAsync(profile.Connection, cancellation.Token);
            if (attempt != generation)
            {
                await connected.DisposeAsync();
                return;
            }
            session = connected;
            readinessWarning = connected.ReadinessWarning;
            Browse.SetSession(session, generation);
            Browse.SetWatchRules(CurrentWatchRules());
            Search.SetSession(session, generation);
            watchBaselineReady = false;
            Watch.Start(session, generation, CurrentWatchRules());
            Log(readinessWarning ?? $"Connected to {profile.Connection.Name}.", readinessWarning is not null);
            foreach (var issue in connected.Snapshot.Issues) Log(issue, true);
            var initial = Browse.AllEntities().FirstOrDefault(node => node.Path == preferences.SelectedEntityPath)
                ?? Browse.AllEntities().FirstOrDefault(node => node.Kind != "Topic");
            if (initial is not null) await RunReadAsync(() => Browse.SelectAsync(initial, preferences.DeadLetter));
            await lifecycleGate.WaitAsync();
            try
            {
                if (Volatile.Read(ref disposeStarted) != 0 || attempt != generation || !ReferenceEquals(session, connected)) return;
                preferences = preferences with { WasConnected = true };
                await SaveCurrentAsync();
            }
            finally { lifecycleGate.Release(); }
            StartReplayCleanup();
        }
        catch (OperationCanceledException)
        {
            if (attempt == generation) Log("Connection attempt canceled.");
        }
        catch (Exception exception)
        {
            if (attempt == generation) ReportFailure(exception);
        }
        finally
        {
            if (attempt == generation)
            {
                connecting = false;
                connectCancellation = null;
                NotifyConnection();
            }
        }
    }

    private async Task<bool> ApproveWarningAsync(InvestigationProfile profile)
    {
        if (string.IsNullOrWhiteSpace(profile.WarningMessage) || await ConfirmWarning(profile)) return true;
        Log("Connection canceled at the profile warning.");
        return false;
    }

    public async Task<bool> SwitchProfileAsync(InvestigationProfile profile)
    {
        if (profile.Id == SelectedProfile.Id) return true;
        if (Inspector.HasDrafts && !await ConfirmDiscard()) return false;
        if (!await ApproveWarningAsync(profile)) return false;
        await DisconnectCoreAsync(clearWatchArrivals: true);
        preferences = preferences with { SelectedProfileId = profile.Id, WasConnected = false, SelectedEntityPath = "", DeadLetter = false };
        readinessWarning = null;
        Browse.SetPreferences(preferences);
        Search.SetPreferences(preferences);
        NotifyConnection();
        await SaveCurrentAsync();
        if (preferences.AutoConnectOnSwitch) await ConnectApprovedAsync(profile);
        return true;
    }

    private async Task ConnectApprovedAsync(InvestigationProfile profile)
    {
        // The switch already obtained this profile warning's approval. Reuse it for this one attempt.
        var previous = ConfirmWarning;
        ConfirmWarning = candidate => candidate == profile ? Task.FromResult(true) : previous(candidate);
        try { await ConnectAsync(); }
        finally { ConfirmWarning = previous; }
    }

    public async Task DisconnectAsync()
    {
        if (Inspector.HasDrafts && !await ConfirmDiscard()) return;
        await DisconnectCoreAsync();
        preferences = preferences with { WasConnected = false };
        Log("Disconnected.");
        NotifyConnection();
        await SaveCurrentAsync();
    }

    private async Task DisconnectCoreAsync(bool clearWatchArrivals = false)
    {
        ++generation;
        var previous = session;
        session = null;
        mutationCancellation?.Cancel();
        await StopReplayCleanupAsync();
        connectCancellation?.Cancel();
        connectCancellation = null;
        connecting = false;
        Browse.SetSession(null, generation);
        await Browse.StopBackgroundRefreshAsync();
        Search.SetSession(null, generation);
        await Watch.StopAsync(clearWatchArrivals);
        Inspector.Clear();
        if (previous is not null) await previous.DisposeAsync();
    }

    public async Task ApplyPreferencesAsync(WorkspacePreferences updated)
    {
        var active = updated.Profiles.First(profile => profile.Id == SelectedProfile.Id);
        bool credentialsChanged = active.Connection with { Name = SelectedProfile.Connection.Name } != SelectedProfile.Connection;
        if (credentialsChanged && (IsConnected || connecting))
        {
            if (Inspector.HasDrafts && !await ConfirmDiscard()) throw new OperationCanceledException("Save canceled.");
            await DisconnectCoreAsync(clearWatchArrivals: true);
            Log("Connection details changed. Reconnect to use the saved profile.");
        }
        await saveGate.WaitAsync();
        try
        {
            // Settings owns profile/display fields; workflow state may have committed since it opened.
            await SaveChangeAsync(current => updated with { SelectedProfileId = current.SelectedProfileId,
                WasConnected = IsConnected, Watches = current.Watches, ReplayFamilies = current.ReplayFamilies,
                MessageColumns = current.MessageColumns,
                MessageColumnOrder = current.MessageColumnOrder,
                LoadAmount = current.LoadAmount,
                ReplayAttempts = current.ReplayAttempts.Where(attempt => updated.Profiles.Any(profile => profile.Id == attempt.ProfileId)).ToArray() },
                CancellationToken.None);
            if (credentialsChanged) await Watch.StopAsync(clearPending: true);
        }
        finally { saveGate.Release(); }
        Browse.SetPreferences(preferences);
        Search.SetPreferences(preferences);
        Watch.UpdateRules(CurrentWatchRules());
        Browse.SetWatchRules(CurrentWatchRules());
        NotifyConnection();
    }

    private IReadOnlyList<WatchPreference> CurrentWatchRules() =>
        preferences.Watches.TryGetValue(preferences.SelectedProfileId, out var rules) ? rules : [];

    public async Task UpdateMessageColumnsAsync(IReadOnlyList<string> columns, IReadOnlyList<string>? order = null)
    {
        var selection = MessageColumnCatalog.Normalize(columns);
        await saveGate.WaitAsync();
        try
        {
            await SaveChangeAsync(current => current with { MessageColumns = selection,
                MessageColumnOrder = MessageColumnCatalog.NormalizeOrder(order ?? current.MessageColumnOrder, selection) },
                CancellationToken.None);
            OnPropertyChanged(nameof(Preferences));
        }
        finally { saveGate.Release(); }
    }

    /// <summary>Remembers how many messages the Load button reads (Load 1).</summary>
    public async Task UpdateLoadAmountAsync(int amount)
    {
        await saveGate.WaitAsync();
        try
        {
            await SaveChangeAsync(current => current with { LoadAmount = amount }, CancellationToken.None);
            OnPropertyChanged(nameof(Preferences));
        }
        finally { saveGate.Release(); }
    }

    public async Task UpdateWatchRulesAsync(string profileId, IReadOnlyList<WatchPreference> rules)
    {
        await saveGate.WaitAsync();
        try
        {
            if (profileId != preferences.SelectedProfileId || Volatile.Read(ref disposeStarted) != 0)
                throw new OperationCanceledException("The Watch profile changed.");
            var saved = rules.ToArray();
            await SaveChangeAsync(current =>
            {
                var watches = current.Watches.ToDictionary(pair => pair.Key, pair => pair.Value);
                watches[profileId] = saved;
                return current with { Watches = watches };
            }, CancellationToken.None);
            watchBaselineReady = false;
            Watch.UpdateRules(CurrentWatchRules());
            Browse.SetWatchRules(CurrentWatchRules());
            OnPropertyChanged(nameof(Preferences));
        }
        finally { saveGate.Release(); }
    }

    public async Task UpdateDisplayPreferencesAsync(bool? logExpanded = null, TimestampDisplay? timestampDisplay = null,
        int? autoRefreshSeconds = null)
    {
        preferences = preferences with
        {
            LogExpanded = logExpanded ?? preferences.LogExpanded,
            TimestampDisplay = timestampDisplay ?? preferences.TimestampDisplay,
            AutoRefreshSeconds = autoRefreshSeconds ?? preferences.AutoRefreshSeconds
        };
        Browse.SetPreferences(preferences);
        Search.SetPreferences(preferences);
        OnPropertyChanged(nameof(Preferences));
        await SaveCurrentAsync();
    }

    public async Task UpdateWindowBoundsAsync(double width, double height)
    {
        if (!double.IsFinite(width) || width < 980 || !double.IsFinite(height) || height < 640) return;
        preferences = preferences with { WindowWidth = width, WindowHeight = height };
        await SaveCurrentAsync();
    }

    /// <summary>
    /// Reads the browsed list and counts again after a delete confirmed messages, so the list, Load more and the counts
    /// match the broker. Browse reads still running started before the delete, so they are cancelled and replaced.
    /// A search already dropped the deleted rows and keeps its results and scope. A delete on an earlier connection
    /// leaves this one's list alone.
    /// </summary>
    public Task RefreshAfterDeleteAsync(long deletedGeneration)
    {
        if (Search.IsActive || !IsConnected || generation != deletedGeneration) return Task.CompletedTask;
        Browse.CancelBackgroundRefresh();
        Browse.Cancel();
        return RunReadAsync(Browse.RefreshAsync);
    }

    public async Task RunReadAsync(Func<Task> operation)
    {
        try
        {
            await operation();
            var read = preferences with
            {
                SelectedEntityPath = Browse.SelectedEntity?.Path ?? "",
                DeadLetter = Browse.IsDeadLetter
            };
            // An equal copy would make everything cached per saved preferences be built again.
            if (read != preferences) preferences = read;
            if (preferences != saved) await SaveCurrentAsync();
        }
        catch (OperationCanceledException) { }
        catch (Exception exception) { ReportFailure(exception); }
    }

    private void ReportFailure(Exception exception)
    {
        var failure = OperationFailureFormatter.Format(exception, SelectedProfile.Connection.AuthenticationMode);
        readinessWarning = failure.UserMessage;
        Log($"{failure.UserMessage} {failure.Detail}", true, statusSummary: $"{failure.UserMessage} See Activity log for details.");
        NotifyConnection();
    }

    public void Log(string message, bool warning = false, bool watch = false, string? statusSummary = null)
    {
        Activity.Add(new(clock.GetUtcNow(), message, warning, watch, statusSummary));
        while (Activity.Count > LogLimit) Activity.RemoveAt(0);
        OnPropertyChanged(nameof(Status));
    }

    private const int LogLimit = 100;

    /// <summary>Logs many outcomes with one announcement; the lines the log would drop are never shown.</summary>
    public void LogAll(IEnumerable<(string Message, bool Warning)> lines)
    {
        var now = clock.GetUtcNow();
        activity.ReplaceAll(Activity.Concat(lines.Select(line => new ActivityEntry(now, line.Message, line.Warning))).TakeLast(LogLimit).ToArray());
        OnPropertyChanged(nameof(Status));
    }

    /// <summary>
    /// Saves one change; the caller holds the save gate. Writers outside the gate (switching profile, display and window
    /// settings, the browsed entity) can change other fields while the file is written, so afterwards the change is
    /// applied again to the preferences as they are then, instead of putting back the copy that was written.
    /// </summary>
    private async Task SaveChangeAsync(Func<WorkspacePreferences, WorkspacePreferences> change, CancellationToken cancellationToken)
    {
        await StoreAsync(change(preferences), cancellationToken);
        preferences = change(preferences);
    }

    private async Task SaveCurrentAsync()
    {
        // Shutdown can precede the initial load; never replace saved profiles with startup defaults.
        if (!initialized) return;
        await saveGate.WaitAsync();
        try { await StoreAsync(preferences, CancellationToken.None); }
        catch (Exception) { Log("Preferences could not be saved. Session changes remain available.", true); }
        finally { saveGate.Release(); }
    }

    private WorkspacePreferences? saved;

    // Every save goes through here, so a read that changed nothing can tell that its preferences are already saved.
    private async Task StoreAsync(WorkspacePreferences value, CancellationToken cancellationToken)
    {
        saved = null;
        await store.SaveAsync(value, cancellationToken);
        saved = value;
    }

    private void NotifyConnection()
    {
        OnPropertyChanged(nameof(Preferences));
        OnPropertyChanged(nameof(SelectedProfile));
        OnPropertyChanged(nameof(IsConnected));
        OnPropertyChanged(nameof(IsConnecting));
        OnPropertyChanged(nameof(HealthText));
        OnPropertyChanged(nameof(HealthDetail));
    }

    /// <summary>Stops the replay or delete running now, and lets no replay start sending from here on.</summary>
    public void BeginShutDown()
    {
        Volatile.Write(ref shutDownStarted, 1);
        mutationCancellation?.Cancel();
    }

    private int shutDownStarted;

    private bool IsShuttingDown => Volatile.Read(ref shutDownStarted) != 0 || Volatile.Read(ref disposeStarted) != 0;

    /// <summary>A replay, delete or history action holds the mutation gate, so others must wait.</summary>
    public bool IsMutating => mutationGate.CurrentCount == 0;

    public ValueTask DisposeAsync()
    {
        lock (disposeSync)
        {
            disposeTask ??= DisposeCoreAsync();
            return new ValueTask(disposeTask);
        }
    }

    private async Task DisposeCoreAsync()
    {
        Volatile.Write(ref disposeStarted, 1);
        mutationCancellation?.Cancel();
        await StopReplayCleanupAsync();
        connectCancellation?.Cancel();
        Browse.Cancel();
        Search.Stop();
        await mutationGate.WaitAsync();
        mutationGate.Release();
        await lifecycleGate.WaitAsync();
        try
        {
            await SaveCurrentAsync();
            await DisconnectCoreAsync(clearWatchArrivals: true);
        }
        finally { lifecycleGate.Release(); }
        Surface.PropertyChanged -= SurfaceChanged;
        Watch.Warning -= WatchWarning;
        Watch.Polled -= WatchPolled;
        Watch.DiscoveryUpdated -= WatchDiscoveryUpdated;
        Browse.BackgroundRefreshWarning -= BackgroundRefreshWarning;
        Surface.Dispose();
    }
}
