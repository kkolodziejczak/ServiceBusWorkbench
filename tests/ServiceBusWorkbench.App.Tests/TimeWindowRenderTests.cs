using System.Runtime.ExceptionServices;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Azure.Messaging.ServiceBus;
using Azure.Messaging.ServiceBus.Administration;
using ServiceBusWorkbench.App.Investigation;
using ServiceBusWorkbench.App.Tests.VisualBaselines;
using ServiceBusWorkbench.Core.Connection;
using ServiceBusWorkbench.Core.Investigation;
using ServiceBusWorkbench.Core.ServiceBus;
using ServiceBusWorkbench.Presentation.Investigation;

namespace ServiceBusWorkbench.App.Tests;

/// <summary>Time windows 1 in the real window: the panel, a found window chosen by UI Automation, the summary and footer.</summary>
[Collection("WPF presentation")]
public sealed class TimeWindowRenderTests
{
    private static readonly DateTimeOffset Day = new(2026, 7, 21, 0, 0, 0, TimeSpan.Zero);

    // Runs at 10:02–10:21 (20 messages) and 14:10–14:14 (5 messages); the list shows the first page of 50.
    private static readonly ServiceBusReceivedMessage[] DeadLetters =
    [
        .. Enumerable.Range(0, 20).Select(minute => Message(minute + 1, Day.AddHours(10).AddMinutes(2 + minute))),
        .. Enumerable.Range(0, 5).Select(minute => Message(minute + 21, Day.AddHours(14).AddMinutes(10 + minute)))
    ];

    [Theory]
    [InlineData(1500, 1000)]
    [InlineData(1100, 800)]
    [InlineData(980, 640)]
    [Trait("TestCategory", "UiRender")]
    public void Choosing_a_found_window_checks_its_messages_and_shows_the_span_and_select_all(int width, int height) => OnSta(() =>
    {
        var workspace = new InvestigationWorkspace(new Store(),
            new BrokerConnectionWorkflow(() => new Factory(), _ => new Browser(), _ => new Messages()), null, (_, _) => null!, BaselineClock.Instance);
        var window = new InvestigationWindow(workspace);
        window.Show();
        window.Width = width;
        window.Height = height;
        try
        {
            Complete(workspace.ConnectAsync());
            Complete(workspace.Browse.SelectAsync(workspace.Browse.AllEntities().Single(), true));
            Wait(() => ((FrameworkElement)window.FindName("TimeWindowPanel")).IsVisible);
            window.UpdateLayout();
            var chooser = (TimeWindowChooser)window.FindName("TimeWindowChooser");
            var selectWindow = (Button)chooser.Trailing!;
            var found = (ItemsControl)Part(chooser, "TimeWindowFound");
            Assert.Equal(["2026-07-21 14:10–14:14 · 5", "2026-07-21 10:02–10:21 · 20"],
                found.Items.Cast<TimeWindowChoice>().Select(choice => choice.Label));
            Assert.Equal(Visibility.Collapsed, (selectWindow).Visibility);

            window.UpdateLayout();
            var chip = Descendants<Button>(found).Single(button => ((TimeWindowChoice)button.DataContext).Count == 20);
            ((IInvokeProvider)new ButtonAutomationPeer(chip).GetPattern(PatternInterface.Invoke)!).Invoke();
            Wait(() => workspace.Browse.SelectedCount == 20);

            Assert.Equal(Enumerable.Range(1, 20).Select(sequence => (long)sequence),
                workspace.Browse.Messages.Where(row => row.IsSelected).Select(row => row.Key.SequenceNumber).Order());
            var summary = (TextBlock)window.FindName("TimeWindowSummary");
            Assert.Equal(Visibility.Visible, summary.Visibility);
            Assert.Equal("20 selected · 10:02–10:21 UTC", summary.Text);
            Assert.Equal(Visibility.Collapsed, ((TextBlock)window.FindName("SelectedCountText")).Visibility);
            Assert.Equal(Visibility.Visible, (selectWindow).Visibility);
            window.UpdateLayout();
            foreach (var element in new[] { Part(chooser, "TimeWindowFrom"), Part(chooser, "TimeWindowTo"),
                window.FindName("TimeWindowStrip"), selectWindow, window.FindName("DeleteButton") })
                AssertInside(window, (FrameworkElement)element);
            VisualBaseline.AssertMatches(window, $"time-windows-chosen-{width}x{height}");
        }
        finally
        {
            Complete(workspace.DisposeAsync().AsTask());
            window.Close();
        }
    });

    private static void AssertInside(Window window, FrameworkElement element)
    {
        var bounds = element.TransformToAncestor(window).TransformBounds(new Rect(element.RenderSize));
        Assert.True(bounds.Width > 0 && bounds.Left >= 0 && bounds.Right <= window.ActualWidth && bounds.Bottom <= window.ActualHeight,
            $"{element.Name} clipped: {bounds}");
    }

    private static FrameworkElement Part(DependencyObject root, string automationId) =>
        Descendants<FrameworkElement>(root).Single(element => AutomationProperties.GetAutomationId(element) == automationId);

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is T match) yield return match;
            foreach (var nested in Descendants<T>(child)) yield return nested;
        }
    }

    private static ServiceBusReceivedMessage Message(long sequence, DateTimeOffset enqueued) =>
        ServiceBusModelFactory.ServiceBusReceivedMessage(body: BinaryData.FromString("{\"order\":" + sequence + "}"),
            messageId: $"import-{sequence}", sequenceNumber: sequence, enqueuedTime: enqueued, contentType: "application/json");

    private static void OnSta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
                action();
            }
            catch (Exception exception) { failure = exception; }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(30)), "Time window proof exceeded 30 seconds.");
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private static void Complete(Task task) { Wait(() => task.IsCompleted); task.GetAwaiter().GetResult(); }

    private static void Wait(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline) throw new TimeoutException("The time window UI did not reach the expected state.");
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() => frame.Continue = false));
            Dispatcher.PushFrame(frame);
            Thread.Sleep(5);
        }
    }

    private sealed class Store : IWorkspacePreferencesStore
    {
        private WorkspacePreferences value = new()
        {
            Profiles = [new("render", new ConnectionProfile("Time windows",
                "Endpoint=sb://localhost;SharedAccessKeyName=RootManageSharedAccessKey;SharedAccessKey=test;UseDevelopmentEmulator=true;", "admin"))],
            SelectedProfileId = "render", CloseToTray = false, WasConnected = false, DateFormat = DateDisplayFormat.Iso
        };
        public Task<PreferencesLoadResult> LoadAsync(CancellationToken cancellationToken) => Task.FromResult(new PreferencesLoadResult(value));
        public Task SaveAsync(WorkspacePreferences preferences, CancellationToken cancellationToken) { value = preferences; return Task.CompletedTask; }
    }

    private sealed class Factory : IServiceBusClientFactory
    {
        public ServiceBusAdministrationClient AdministrationClient => throw new InvalidOperationException();
        public ServiceBusClient RuntimeClient => throw new InvalidOperationException();
        public Task ConnectAsync(ConnectionProfile profile, CancellationToken cancellationToken) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class Browser : IInvestigationEntityBrowser
    {
        public Task<EntityDiscoverySnapshot> DiscoverAsync(CancellationToken cancellationToken) => Task.FromResult(
            new EntityDiscoverySnapshot([new(new ServiceBusEntityNode(EntityKind.Queue, "imports", null, new(0, 25, 0, 25),
                new("imports", "Active", null, null, null, null, null, null, null)),
                new(new(0, CountAvailability.Known), new(25, CountAvailability.Known), new(0, CountAvailability.Known)))],
                BaselineClock.Instance.GetUtcNow(), true, []));
    }

    private sealed class Messages : IServiceBusMessageService
    {
        public Task<IReadOnlyList<ExplorerMessage>> PeekMessagesAsync(EntityAddress address, MessageBucket bucket, int take,
            long? fromSequenceNumber, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<ExplorerMessage>>(
            DeadLetters.Where(message => bucket == MessageBucket.DeadLetter)
                .Where(message => fromSequenceNumber is null || message.SequenceNumber >= fromSequenceNumber)
                .Take(take).Select(MessageProjection.Create).ToArray());
        public Task SendMessageAsync(SendMessageCommand command, CancellationToken cancellationToken) => throw new InvalidOperationException();
    }
}
