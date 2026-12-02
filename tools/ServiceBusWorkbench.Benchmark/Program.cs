using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using ServiceBusWorkbench.App.Investigation;
using ServiceBusWorkbench.Core.Connection;
using ServiceBusWorkbench.Core.Investigation;
using ServiceBusWorkbench.Core.ServiceBus;
using ServiceBusWorkbench.Presentation.Investigation;

namespace ServiceBusWorkbench.Benchmark;

/// <summary>
/// Times everyday actions in the real investigation window over an in-memory broker, by default with 60,000 messages:
/// <c>dotnet run -c Release --project tools/ServiceBusWorkbench.Benchmark [-- count]</c>. Compare the numbers with a run
/// of the version before a change, on the same computer; they are not limits a test can check.
/// </summary>
public static class Program
{
    private const int ReplayCount = 2_000;
    private const string Connection = "Endpoint=sb://benchmark.example/;SharedAccessKeyName=Root;SharedAccessKey=unused";
    private static readonly ConnectionProfile Profile = new("Bench", Connection, Connection);
    private static Dispatcher ui = null!;
    private static readonly Dictionary<string, object?> Properties = new() { ["tenant"] = "a", ["region"] = "eu", ["attempt"] = 1 };

    [STAThread]
    public static int Main(string[] args)
    {
        int size = int.Parse(args.ElementAtOrDefault(0) ?? "60000");
        // Bound the whole run; a hang must not leave a window behind.
        new Thread(() => { Thread.Sleep(TimeSpan.FromMinutes(14)); Console.WriteLine("TIMEOUT"); Environment.Exit(2); }) { IsBackground = true }.Start();
        ui = Dispatcher.CurrentDispatcher;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(ui));
        var application = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        application.DispatcherUnhandledException += (_, e) => { Console.WriteLine("UNHANDLED " + e.Exception); Environment.Exit(3); };
        ui.Hooks.OperationStarted += (_, e) => opStart = Stopwatch.GetTimestamp();
        ui.Hooks.OperationCompleted += (_, e) => EndOp();
        ui.Hooks.OperationAborted += (_, e) => EndOp();

        var messages = new FakeMessages(size);
        var preferences = new WorkspacePreferences
        {
            Profiles = [new InvestigationProfile("bench", Profile)],
            SelectedProfileId = "bench", ReplayAttempts = SavedAttempts(ReplayCount), SearchDeliveryBudget = size * 2, SearchTimeBudgetSeconds = 300,
            QueuePageSize = 200, WindowWidth = 1500, WindowHeight = 1000
        };
        var workspace = new InvestigationWorkspace(new FakeStore(preferences),
            new BrokerConnectionWorkflow(() => new FakeFactory(), _ => new FakeBrowser(), _ => messages));
        var window = new InvestigationWindow(workspace, (_, _) => new NoTray());
        Step("open window", () => window.Show(), () => window.IsLoaded);
        Pump(300);
        Step("connect", () => workspace.ConnectAsync());
        var grid = (DataGrid)window.FindName("MessageGrid")!;
        var search = (TextBox)window.FindName("SearchBox")!;
        var browse = workspace.Browse;

        Console.WriteLine("-- browse, page 200");
        for (int target = 2_000; target <= size; target = target < 10_000 ? 10_000 : target < 30_000 ? 30_000 : target < size ? size : size + 1)
        {
            int goal = target;
            Step($"load more until {goal}", async () => { while (browse.Messages.Count < goal && browse.CanLoadMore) await workspace.RunReadAsync(browse.LoadMoreAsync); });
            if (browse.Messages.Count < goal) Console.WriteLine($"   only {browse.Messages.Count}");
        }
        Common(workspace, window, grid, search, "browse");
        Step("Load more, nothing new", () => workspace.RunReadAsync(browse.LoadMoreAsync));
        Step("refresh, unchanged", () => workspace.RunReadAsync(browse.RefreshAsync));
        messages.RemoveFirst(50); messages.Append(50);
        Step("refresh, 50 gone + 50 new", () => workspace.RunReadAsync(browse.RefreshAsync));
        Step("sort by enqueued", () => Sort(grid, "EnqueuedColumn", window));
        messages.RemoveFirst(50); messages.Append(50);
        Step("sorted: refresh, 50 gone + 50 new", () => workspace.RunReadAsync(browse.RefreshAsync));
        Step("clear sort", () => Unsort(grid));
        messages.RemoveFirst(Math.Min(20_000, size / 3)); messages.Append(Math.Min(20_000, size / 3));
        Step("refresh, a third gone + as many new", () => workspace.RunReadAsync(browse.RefreshAsync));
        var many = browse.Messages.Where((_, i) => i % 6 == 1).Select(row => row.Key).ToHashSet();
        Step($"delete bookkeeping, {many.Count} rows", () => browse.ForgetDeleted(many));
        var gone = browse.Messages.Where((_, i) => i % 60 == 0).Select(row => row.Key).ToHashSet();
        Step($"delete bookkeeping, {gone.Count} rows", () => browse.ForgetDeleted(gone));
        Step("time zone toggle", () => workspace.UpdateDisplayPreferencesAsync(timestampDisplay: TimestampDisplay.Local));
        Step("log 250 lines", () => { for (int line = 0; line < 250; line++) workspace.Log("Line " + line); });
        Step("log 250 lines, log expanded", async () =>
        {
            await workspace.UpdateDisplayPreferencesAsync(logExpanded: true);
            for (int line = 0; line < 250; line++) workspace.Log("Line " + line);
        });
        Step("log 10,000 outcomes", () => workspace.LogAll(Enumerable.Range(0, 10_000).Select(line => ("Outcome " + line, false))));
        Step("collapse log", () => workspace.UpdateDisplayPreferencesAsync(logExpanded: false));
        Replays(workspace);
        var other = browse.AllEntities().First(node => node.Name == "other");
        Step("switch to a small entity", () => workspace.RunReadAsync(() => browse.SelectAsync(other, false)));

        Console.WriteLine("-- search");
        Step("search, all match", () => workspace.RunReadAsync(() => workspace.Search.StartAsync("message:*")));
        Console.WriteLine($"   matches {workspace.Search.Messages.Count}; {workspace.Search.Status}");
        Common(workspace, window, grid, search, "search");
        var goneFound = workspace.Search.Messages.Where((_, i) => i % 60 == 0).Select(row => row.Key).ToHashSet();
        Step($"delete bookkeeping, {goneFound.Count} rows", () => workspace.Search.ForgetDeleted(goneFound));
        Step("scope to entity", () => workspace.Search.SelectScope(workspace.Search.Roots[0].Children[0]));
        Step("clear search", () => workspace.Search.Clear());
        Console.WriteLine($"managed MB {GC.GetTotalMemory(true) / 1048576}");
        Environment.Exit(0);
        return 0;
    }

    private static MessageDelivery DeadLetter(long sequence) =>
        new(new(1, new(EntityKind.Queue, "orders"), MessageBucket.DeadLetter, sequence), FakeMessages.Message(sequence));

    private static ReplayAttempt[] SavedAttempts(int count)
    {
        string broker = ReplayNamespace.Fingerprint(Profile);
        return Enumerable.Range(1, count).Select(sequence =>
        {
            MessageDelivery original = DeadLetter(sequence);
            return new ReplayAttempt(Guid.NewGuid(), "bench", broker, ReplayLineage.Reserve(original, []), original.Identity.Source, sequence,
                ReplayLineage.Fingerprint(original), original.Message.MessageId, DateTimeOffset.UnixEpoch, ReplaySendStatus.Confirmed, DateTimeOffset.UnixEpoch);
        }).ToArray();
    }

    private static void Replays(InvestigationWorkspace workspace)
    {
        Console.WriteLine($"-- {ReplayCount} replays");
        var prepared = Enumerable.Range(1, ReplayCount).Select(sequence =>
        {
            MessageDelivery original = DeadLetter(sequence);
            return new PreparedReplay("bench", new string('A', 64), original, ReplayLineage.Reserve(original, []), null);
        }).ToArray();
        ReplayReviewWindow? review = null;
        Step("open replay review", () => (review = new ReplayReviewWindow(workspace.SelectedProfile, prepared)).Show(), () => review?.IsLoaded == true);
        Step("close replay review", () => review!.Close());
        Step("list replay history", () => new ReplayHistoryViewModel(workspace, _ => Task.CompletedTask, _ => Task.CompletedTask,
            _ => Task.CompletedTask, () => Task.CompletedTask, _ => { }, action => action()).Dispose());
    }

    private static void Common(InvestigationWorkspace workspace, InvestigationWindow window, DataGrid grid, TextBox search, string name)
    {
        var surface = workspace.Surface;
        Console.WriteLine($"-- {name} with {surface.Messages.Count}");
        Step("check one row", () => surface.Messages[5].IsSelected = true);
        Step("uncheck one row", () => surface.Messages[5].IsSelected = false);
        Step("check all", () => surface.SetAllChecked(true));
        Step("uncheck one of all", () => surface.Messages[5].IsSelected = false);
        Step("uncheck all", () => surface.SetAllChecked(false));
        Step("select next row", () => grid.SelectedIndex = 6);
        Step("select next row again", () => grid.SelectedIndex = 7);
        Step("scroll to end", () => grid.ScrollIntoView(surface.Messages[^1]));
        Step("scroll page back", () => grid.ScrollIntoView(surface.Messages[surface.Messages.Count - 60]));
        Step("type a letter", () => search.Text += "x");
        Step("type another letter", () => search.Text += "y");
        Step("erase text", () => search.Text = "");
        Step("sort by correlation", () => Sort(grid, "CorrelationColumn", window));
        Step("sort by enqueued", () => Sort(grid, "EnqueuedColumn", window));
        Step("clear sort", () => Unsort(grid));
        Step("resize window", () => window.Width -= 40);
    }

    private static void Unsort(DataGrid grid)
    {
        var view = (System.Windows.Data.ListCollectionView)System.Windows.Data.CollectionViewSource.GetDefaultView(grid.ItemsSource);
        view.IsLiveSorting = false;
        view.CustomSort = null;
    }

    private static void Sort(DataGrid grid, string column, InvestigationWindow window)
    {
        var target = (DataGridColumn)window.FindName(column)!;
        var header = Descendants(grid).OfType<DataGridColumnHeader>().FirstOrDefault(item => item.Column == target);
        if (header is null) { Console.WriteLine("   header not realised"); return; }
        typeof(ButtonBase).GetMethod("OnClick", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(header, null);
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var nested in Descendants(child)) yield return nested;
        }
    }

    private static long opStart, busy, longest;
    private static void EndOp()
    {
        if (opStart == 0) return;
        long took = Stopwatch.GetTimestamp() - opStart;
        opStart = 0;
        busy += took;
        longest = Math.Max(longest, took);
    }

    private static void Step(string name, Action action, Func<bool>? until = null) =>
        Step(name, () => { action(); return Task.CompletedTask; }, until);

    // Total runs until the dispatcher is idle after the action, so deferred layout and rendering count too.
    private static void Step(string name, Func<Task> action, Func<bool>? until = null)
    {
        Pump(30);
        busy = longest = 0;
        long allocated = GC.GetTotalAllocatedBytes();
        var watch = Stopwatch.StartNew();
        Task? task = null;
        ui.InvokeAsync(() => { task = action(); }, DispatcherPriority.Normal);
        while (task is null || !task.IsCompleted || until?.Invoke() == false) Pump(1);
        Idle();
        watch.Stop();
        if (task.IsFaulted) Console.WriteLine("   FAILED " + task.Exception!.InnerException!.Message);
        Console.WriteLine($"{name,-34} total {watch.ElapsedMilliseconds,7} ms  longest UI block {longest * 1000 / Stopwatch.Frequency,7} ms  alloc {(GC.GetTotalAllocatedBytes() - allocated) / 1048576,6} MB");
    }

    private static void Idle()
    {
        var frame = new DispatcherFrame();
        ui.InvokeAsync(() => frame.Continue = false, DispatcherPriority.ApplicationIdle);
        Dispatcher.PushFrame(frame);
    }

    private static void Pump(int milliseconds)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(milliseconds) };
        timer.Tick += (_, _) => frame.Continue = false;
        timer.Start();
        Dispatcher.PushFrame(frame);
        timer.Stop();
    }

    private sealed class NoTray : IDisposable { public void Dispose() { } }

    private sealed class FakeStore(WorkspacePreferences initial) : IWorkspacePreferencesStore
    {
        public Task<PreferencesLoadResult> LoadAsync(CancellationToken cancellationToken) => Task.FromResult(new PreferencesLoadResult(initial));
        public Task SaveAsync(WorkspacePreferences preferences, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class FakeFactory : IServiceBusClientFactory
    {
        public Azure.Messaging.ServiceBus.Administration.ServiceBusAdministrationClient AdministrationClient => null!;
        public Azure.Messaging.ServiceBus.ServiceBusClient RuntimeClient => null!;
        public Task ConnectAsync(ConnectionProfile profile, CancellationToken cancellationToken) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class FakeBrowser : IInvestigationEntityBrowser
    {
        public Task<EntityDiscoverySnapshot> DiscoverAsync(CancellationToken cancellationToken)
        {
            static EntityObservation Queue(string name)
            {
                CountObservation none = new(0, CountAvailability.Known, "");
                return new(new ServiceBusEntityNode(EntityKind.Queue, name, null, new(0, 0, 0, 0), new(name, "Active", null, null, null, null, null, null, null)), new EntityCountObservation(none, none, none));
            }
            return Task.FromResult(new EntityDiscoverySnapshot([Queue("orders"), Queue("other")], DateTimeOffset.UtcNow, true, []));
        }
    }

    private sealed class FakeMessages : IServiceBusMessageService
    {
        private readonly List<ExplorerMessage> all = [];
        private long next = 1;
        public FakeMessages(int size) => Append(size);
        public void RemoveFirst(int count) => all.RemoveRange(0, count);
        public void Append(int count) { for (int i = 0; i < count; i++) { all.Add(Message(next)); next++; } }

        public async Task<IReadOnlyList<ExplorerMessage>> PeekMessagesAsync(EntityAddress address, MessageBucket bucket, int take, long? from, CancellationToken cancellationToken)
        {
            await Task.Yield();
            if (bucket != MessageBucket.Active || address.Name != "orders") return [];
            int low = 0, high = all.Count;
            while (low < high) { int middle = (low + high) / 2; if (all[middle].SequenceNumber < (from ?? 0)) low = middle + 1; else high = middle; }
            return all.GetRange(low, Math.Min(take, all.Count - low));
        }

        public Task SendMessageAsync(SendMessageCommand command, CancellationToken cancellationToken) => Task.CompletedTask;

        public static ExplorerMessage Message(long sequence)
        {
            string body = $"{{\"orderId\":{sequence}}}";
            return new($"message-{sequence}", sequence, body, body.Length, DateTimeOffset.UnixEpoch.AddSeconds(sequence), null, 0,
                "application/json", $"correlation-{sequence * 7919 % 60013}", null, "OrderPlaced", Properties, new Dictionary<string, object?>())
            { RawBody = BinaryData.FromString(body) };
        }
    }
}
