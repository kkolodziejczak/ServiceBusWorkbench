using System.Diagnostics;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Azure.Messaging.ServiceBus;
using Azure.Messaging.ServiceBus.Administration;
using ServiceBusWorkbench.App.Investigation;
using ServiceBusWorkbench.Core.Connection;
using ServiceBusWorkbench.Core.Investigation;
using ServiceBusWorkbench.Core.ServiceBus;
using ServiceBusWorkbench.Presentation.Investigation;

namespace ServiceBusWorkbench.App.Tests;

// Refresh used to rebuild the namespace tree, so WPF selected the topic above the open
// subscription: the list reloaded and the Columns popup closed on every refresh.
[Collection("WPF presentation")]
public sealed class NamespaceTreeRefreshTests
{
    [Theory]
    [Trait("TestCategory", "UiRender")]
    [InlineData(true)]
    [InlineData(false)]
    public void Refresh_keeps_the_open_subscription_its_messages_and_the_columns_popup(bool treeFocused) => OnSta(() =>
    {
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        var messages = new FakeMessages();
        var clock = new ManualClock();
        messages.Set(new EntityAddress(EntityKind.Subscription, "store", "inv"), 1, 2);
        messages.Set(new EntityAddress(EntityKind.Subscription, "wh", "inv"), 3, 4);
        var workspace = new InvestigationWorkspace(new Store(),
            new BrokerConnectionWorkflow(() => new Factory(), _ => new Browser(), _ => messages), timeProvider: clock);
        var window = new InvestigationWindow(workspace);
        window.Show();
        try
        {
            Complete(workspace.ConnectAsync());
            Complete(workspace.UpdateWatchRulesAsync(workspace.SelectedProfile.Id,
                [new(WatchScopeResolver.SubscriptionScopeKey("inv", "store"), true, true)]));
            var tree = (TreeView)window.FindName("NamespaceTree");
            var item = TreeItems(tree).Single(candidate => candidate.DataContext is EntityNode { Name: "store" });
            if (treeFocused) item.Focus();
            item.IsSelected = true;
            Wait(() => workspace.Browse.SelectedEntity?.Name == "store" && !workspace.Browse.IsBusy);
            ((System.Windows.Controls.Primitives.ToggleButton)window.FindName("DeadLetterTab")).IsChecked = true;
            Wait(() => workspace.Browse.IsDeadLetter && workspace.Browse.Messages.Count == 2 && !workspace.Browse.IsBusy);
            EntityNode store = workspace.Browse.SelectedEntity!;
            var treeSelections = new List<object?>();
            tree.SelectedItemChanged += (_, e) => treeSelections.Add(e.NewValue);

            var popup = (System.Windows.Controls.Primitives.Popup)window.FindName("ColumnsPopup");
            popup.StaysOpen = true; // headless runs lose focus; only code-driven closes matter here
            AutomationPress.Press((Button)window.FindName("ColumnsButton"));
            Wait(() => popup.IsOpen);

            for (int tick = 0; tick < 2; tick++)
            {
                int peeks = messages.Calls;
                clock.Fire();
                Wait(() => messages.Calls > peeks && workspace.Browse.CurrentBackgroundRefresh.IsCompleted && !workspace.Browse.IsBusy);
            }
            workspace.Browse.ApplySnapshot(new Browser().DiscoverAsync(default).Result);
            Wait(() => false, TimeSpan.FromMilliseconds(200), throwOnTimeout: false);

            Assert.Empty(treeSelections);
            Assert.True(popup.IsOpen);
            Assert.Same(store, workspace.Browse.SelectedEntity);
            Assert.Equal([1L, 2L], workspace.Browse.Messages.Select(row => row.Key.SequenceNumber));
            Assert.NotNull(workspace.Browse.FocusedMessage);
        }
        finally
        {
            window.Close();
            Complete(workspace.DisposeAsync().AsTask());
        }
    });

    [Fact]
    [Trait("TestCategory", "UiRender")]
    public void A_refresh_keeps_a_sorted_list_in_order_and_the_selection_when_rows_leave_and_arrive() => OnSta(() =>
    {
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        var messages = new FakeMessages();
        var store = new EntityAddress(EntityKind.Subscription, "store", "inv");
        messages.Set(store, ("a", 1), ("b", 2), ("c", 3));
        var workspace = new InvestigationWorkspace(new Store(),
            new BrokerConnectionWorkflow(() => new Factory(), _ => new Browser(), _ => messages), timeProvider: new ManualClock());
        var window = new InvestigationWindow(workspace);
        window.Show();
        try
        {
            Complete(workspace.ConnectAsync());
            Complete(workspace.RunReadAsync(() => workspace.Browse.SelectAsync(
                workspace.Browse.AllEntities().Single(node => node.Name == "store"), deadLetter: false)));
            var grid = (DataGrid)window.FindName("MessageGrid");
            var column = (DataGridColumn)window.FindName("CorrelationColumn");
            typeof(DataGrid).GetMethod("OnSorting", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .Invoke(grid, [new DataGridSortingEventArgs(column)]);
            Assert.Equal([1L, 2L, 3L], Shown());
            MessageRow focused = workspace.Browse.Messages.Single(row => row.Key.SequenceNumber == 2);
            grid.SelectedItem = focused;

            // The emulator's count of the list brings it up to date: 1 left, 4 arrived and sorts first.
            messages.Set(store, ("b", 2), ("c", 3), ("a", 4));
            Complete(workspace.RunReadAsync(workspace.Browse.RefreshAsync));
            Complete(workspace.Browse.CountsIdle);

            Assert.Equal([4L, 2L, 3L], Shown());
            Assert.Same(focused, grid.SelectedItem);
            Assert.Same(focused, workspace.Browse.FocusedMessage);

            long[] Shown() => grid.Items.Cast<MessageRow>().Select(row => row.Key.SequenceNumber).ToArray();
        }
        finally
        {
            window.Close();
            Complete(workspace.DisposeAsync().AsTask());
        }
    });

    [Fact]
    [Trait("TestCategory", "UiRender")]
    public void Replacing_thousands_of_rows_keeps_the_focused_cell_the_selection_and_the_user_elsewhere() => OnSta(() =>
    {
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        var messages = new FakeMessages();
        var store = new EntityAddress(EntityKind.Subscription, "store", "inv");
        messages.Set(store, Enumerable.Range(1, 1200).Select(sequence => (long)sequence).ToArray());
        var workspace = new InvestigationWorkspace(new Store(),
            new BrokerConnectionWorkflow(() => new Factory(), _ => new Browser(), _ => messages), timeProvider: new ManualClock());
        var window = new InvestigationWindow(workspace);
        window.Show();
        try
        {
            Complete(workspace.ConnectAsync());
            Complete(workspace.ApplyPreferencesAsync(workspace.Preferences with { SubscriptionPageSize = 200 }));
            Complete(workspace.RunReadAsync(() => workspace.Browse.SelectAsync(
                workspace.Browse.AllEntities().Single(node => node.Name == "store"), deadLetter: false)));
            while (workspace.Browse.Messages.Count < 1200) Complete(workspace.RunReadAsync(workspace.Browse.LoadMoreAsync));
            var grid = (DataGrid)window.FindName("MessageGrid");
            MessageRow row = workspace.Browse.Messages[2];
            grid.ScrollIntoView(row, (DataGridColumn)window.FindName("EnqueuedColumn"));
            Wait(() => false, TimeSpan.FromMilliseconds(100), throwOnTimeout: false);
            grid.SelectedItem = row;
            grid.UpdateLayout();
            Cell().Focus();
            Assert.Same(Cell(), System.Windows.Input.Keyboard.FocusedElement);

            messages.Set(store, [.. Enumerable.Range(1, 400).Select(sequence => (long)sequence), .. Enumerable.Range(5000, 800).Select(sequence => (long)sequence)]);
            Complete(workspace.RunReadAsync(workspace.Browse.RefreshAsync));
            Wait(() => false, TimeSpan.FromMilliseconds(100), throwOnTimeout: false);
            Assert.Same(row, grid.SelectedItem);
            Assert.Same(Cell(), System.Windows.Input.Keyboard.FocusedElement);

            Check().Focus();
            Assert.Same(Check(), System.Windows.Input.Keyboard.FocusedElement);
            messages.Set(store, [.. Enumerable.Range(1, 400).Select(sequence => (long)sequence), .. Enumerable.Range(9000, 800).Select(sequence => (long)sequence)]);
            Complete(workspace.RunReadAsync(workspace.Browse.RefreshAsync));
            Wait(() => false, TimeSpan.FromMilliseconds(100), throwOnTimeout: false);
            Assert.Same(Check(), System.Windows.Input.Keyboard.FocusedElement);

            var search = (TextBox)window.FindName("SearchBox");
            search.Focus();
            messages.Set(store, Enumerable.Range(1, 1200).Select(sequence => (long)sequence).ToArray());
            Complete(workspace.RunReadAsync(workspace.Browse.RefreshAsync));
            Wait(() => false, TimeSpan.FromMilliseconds(100), throwOnTimeout: false);
            Assert.True(search.IsKeyboardFocused);

            CheckBox Check() => Descendants(grid).OfType<CheckBox>().First(box => box.DataContext == row && box.IsVisible);
            DataGridCell Cell() => Descendants(grid).OfType<DataGridCell>().First(cell => cell.DataContext == row && cell.IsVisible
                && cell.Column is DataGridTextColumn);
        }
        finally
        {
            window.Close();
            Complete(workspace.DisposeAsync().AsTask());
        }
    });

    // The UI smoke audit reads counts from their accessible names; this pins the shown text to the same value.
    [Fact]
    [Trait("TestCategory", "UiRender")]
    public void Observed_tree_counts_show_the_value_their_accessible_name_announces() => OnSta(() =>
    {
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        var messages = new FakeMessages();
        var store = new EntityAddress(EntityKind.Subscription, "store", "inv");
        messages.Set(store, 1, 2);
        messages.SetDeadLetter(store, 3);
        var workspace = new InvestigationWorkspace(new Store(),
            new BrokerConnectionWorkflow(() => new Factory(), _ => new Browser(), _ => messages), timeProvider: new ManualClock());
        var window = new InvestigationWindow(workspace);
        window.Show();
        try
        {
            Complete(workspace.ConnectAsync());
            var item = TreeItems((TreeView)window.FindName("NamespaceTree")).Single(candidate => candidate.DataContext is EntityNode { Name: "store" });
            item.IsSelected = true;
            var node = (EntityNode)item.DataContext;
            Wait(() => node.DisplayMessageCount == "2*" && node.DisplayDlqCount == "1*");
            item.UpdateLayout();

            foreach (var (label, shown) in new[] { ("Messages", "2*"), ("Scheduled", "—"), ("DLQ", "1*") })
            {
                var count = Descendants(item).OfType<TextBlock>()
                    .Single(text => AutomationProperties.GetName(text).StartsWith(label + ": ", StringComparison.Ordinal));
                Assert.Equal(shown, count.Text);
                Assert.StartsWith($"{label}: {shown}\n", AutomationProperties.GetName(count), StringComparison.Ordinal);
            }
        }
        finally
        {
            window.Close();
            Complete(workspace.DisposeAsync().AsTask());
        }
    });

    private static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
    {
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(parent, index);
            yield return child;
            foreach (DependencyObject descendant in Descendants(child)) yield return descendant;
        }
    }

    private static void OnSta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() => { try { action(); } catch (Exception exception) { failure = exception; } }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(45)));
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private static void Complete(Task task) { Wait(() => task.IsCompleted); task.GetAwaiter().GetResult(); }

    private static void Wait(Func<bool> condition, TimeSpan? timeout = null, bool throwOnTimeout = true)
    {
        var elapsed = Stopwatch.StartNew();
        while (!condition())
        {
            if (elapsed.Elapsed > (timeout ?? TimeSpan.FromSeconds(5)))
            {
                if (throwOnTimeout) throw new TimeoutException("Did not reach expected state.");
                return;
            }
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() => frame.Continue = false));
            Dispatcher.PushFrame(frame);
            Thread.Sleep(5);
        }
    }

    private static IEnumerable<TreeViewItem> TreeItems(ItemsControl parent)
    {
        parent.UpdateLayout();
        foreach (object data in parent.Items)
        {
            if (parent.ItemContainerGenerator.ContainerFromItem(data) is not TreeViewItem item) continue;
            item.IsExpanded = true;
            yield return item;
            foreach (var child in TreeItems(item)) yield return child;
        }
    }

    private sealed class Store : IWorkspacePreferencesStore
    {
        private WorkspacePreferences value = new()
        {
            Profiles = [new("render", new ConnectionProfile("Refresh", "runtime", "admin"))],
            SelectedProfileId = "render", CloseToTray = false, AutoRefreshSeconds = 10,
            Watches = new Dictionary<string, IReadOnlyList<WatchPreference>>()
        };
        public Task<PreferencesLoadResult> LoadAsync(CancellationToken cancellationToken) => Task.FromResult(new PreferencesLoadResult(value));
        public Task SaveAsync(WorkspacePreferences preferences, CancellationToken cancellationToken) { value = preferences; return Task.CompletedTask; }
    }

    private sealed class Browser : IInvestigationEntityBrowser
    {
        public Task<EntityDiscoverySnapshot> DiscoverAsync(CancellationToken cancellationToken)
        {
            EntityObservation Observation(EntityKind kind, string name, string? topic) => new(
                new ServiceBusEntityNode(kind, name, topic, new(0, 0, 0, 0),
                    new(name, "Active", null, null, null, null, null, null, null)),
                new(new(null, CountAvailability.NotSupported), new(null, CountAvailability.NotSupported), new(null, CountAvailability.NotSupported)));
            return Task.FromResult(new EntityDiscoverySnapshot(
                [Observation(EntityKind.Topic, "inv", null), Observation(EntityKind.Subscription, "store", "inv"),
                 Observation(EntityKind.Subscription, "wh", "inv")], DateTimeOffset.UtcNow, true, []));
        }
    }

    private sealed class FakeMessages : IServiceBusMessageService
    {
        private readonly Dictionary<EntityAddress, ExplorerMessage[]> messages = [];
        private readonly Dictionary<EntityAddress, ExplorerMessage[]> deadLetters = [];
        public int Calls { get; private set; }
        // Both buckets return these messages unless SetDeadLetter gives the dead-letter queue its own.
        public void Set(EntityAddress address, params long[] sequences) => messages[address] = sequences.Select(Message).ToArray();
        public void Set(EntityAddress address, params (string Correlation, long Sequence)[] values) =>
            messages[address] = values.Select(value => Message(value.Sequence) with { CorrelationId = value.Correlation }).ToArray();
        public void SetDeadLetter(EntityAddress address, params long[] sequences) => deadLetters[address] = sequences.Select(Message).ToArray();
        public Task<IReadOnlyList<ExplorerMessage>> PeekMessagesAsync(EntityAddress address, MessageBucket bucket, int take,
            long? fromSequenceNumber, CancellationToken cancellationToken)
        {
            Calls++;
            IReadOnlyList<ExplorerMessage> result =
                (bucket == MessageBucket.DeadLetter && deadLetters.TryGetValue(address, out var source)) || messages.TryGetValue(address, out source)
                ? source.Where(message => fromSequenceNumber is null || message.SequenceNumber >= fromSequenceNumber.Value).Take(take).ToArray()
                : [];
            return Task.FromResult(result);
        }
        private static ExplorerMessage Message(long sequence) => new($"message-{sequence}", sequence,
            $"body-{sequence}", 7, null, null, 0, null, null, null, null,
            new Dictionary<string, object?>(), new Dictionary<string, object?>());
        public Task SendMessageAsync(SendMessageCommand command, CancellationToken cancellationToken) => throw new InvalidOperationException();
    }

    private sealed class Factory : IServiceBusClientFactory
    {
        public bool SupportsRuntimeCounts => false;
        public ServiceBusAdministrationClient AdministrationClient => throw new InvalidOperationException();
        public ServiceBusClient RuntimeClient => throw new InvalidOperationException();
        public Task ConnectAsync(ConnectionProfile profile, CancellationToken cancellationToken) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}

