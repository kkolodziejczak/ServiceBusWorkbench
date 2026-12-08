using System.Runtime.ExceptionServices;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using Azure.Messaging.ServiceBus;
using Azure.Messaging.ServiceBus.Administration;
using ServiceBusWorkbench.App.Investigation;
using ServiceBusWorkbench.App.Investigation.Resources;
using ServiceBusWorkbench.App.Tests.VisualBaselines;
using ServiceBusWorkbench.Core.Connection;
using ServiceBusWorkbench.Core.Investigation;
using ServiceBusWorkbench.Core.ServiceBus;
using ServiceBusWorkbench.Presentation.Investigation;

namespace ServiceBusWorkbench.App.Tests;

/// <summary>
/// Time windows 1 and Filters 1 in the real window: the time window pill and its panel, a found window chosen by UI
/// Automation, a property filter added through its editor, the counts and the footer.
/// </summary>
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
    public void A_window_previews_until_apply_checks_its_messages_and_cancel_puts_back_the_applied_one(int width, int height) => OnSta(() =>
    {
        var workspace = new InvestigationWorkspace(new Store(),
            new BrokerConnectionWorkflow(() => new Factory(), _ => new Browser(), _ => new Messages()), null, (_, _) => null!, BaselineClock.Instance);
        var window = new InvestigationWindow(workspace).MayExceedTheScreen();
        window.Show();
        window.Width = width;
        window.Height = height;
        try
        {
            Complete(workspace.ConnectAsync());
            Complete(workspace.Browse.SelectAsync(workspace.Browse.AllEntities().Single(), true));
            var pill = (Border)window.FindName("TimeWindowPill");
            Wait(() => pill.IsVisible);
            Assert.Equal("Enqueued (UTC) : Any time", ((TextBlock)window.FindName("TimeWindowPillText")).Text);
            Assert.True(((FrameworkElement)window.FindName("FilterBarPanel")).IsVisible);

            // The pill opens the time window panel as a dropdown.
            Invoke((Button)pill.Child);
            var popup = (Popup)window.FindName("TimeWindowPopup");
            Wait(() => popup.IsOpen);
            popup.Child.UpdateLayout();
            AssertRaised(popup, caret: true);
            AssertCaretPointsAt(popup, pill);
            var chooser = (TimeWindowChooser)window.FindName("TimeWindowChooser");
            var apply = (Button)window.FindName("TimeWindowApplyButton");
            var cancel = (Button)window.FindName("TimeWindowCancelButton");
            var picker = (TimeWindowPicker)chooser.DataContext;
            Assert.Equal(["Last 1 h", "Last 4 h", "Today", "Yesterday"],
                ((ItemsControl)Part(chooser, "TimeWindowPresets")).Items.Cast<TimeWindowChoice>().Select(choice => choice.Label));
            // Without an applied window, and with no message from the clock's today, the panel opens on a preview of
            // the newest message's day, midnight to midnight.
            Assert.Equal(new TimeWindow(Day, Day.AddDays(1).AddTicks(-1)), picker.Window);
            Assert.True(apply.IsEnabled);
            Assert.Equal(0, workspace.Browse.SelectedCount);
            // All 25 messages are loaded, so there is no note about unloaded ones.
            Assert.Equal(Visibility.Collapsed, ((FrameworkElement)window.FindName("TimeWindowLoadedNote")).Visibility);

            // A chosen window is a preview: nothing is checked and the pill keeps Any time until Apply.
            var custom = (Button)Part(chooser, "TimeWindowCustom");
            Assert.True(((TimeWindowChip)custom.DataContext).IsCurrent); // A past day is no preset.
            picker.Choose(new(Day.AddHours(10).AddMinutes(2), Day.AddHours(10).AddMinutes(21)));
            Wait(() => ((TimeWindowChip)custom.DataContext).IsCurrent);
            Assert.Equal(0, workspace.Browse.SelectedCount);
            Assert.Equal("Enqueued (UTC) : Any time", ((TextBlock)window.FindName("TimeWindowPillText")).Text);
            window.UpdateLayout();
            popup.Child.UpdateLayout();
            foreach (var element in new[] { Part(chooser, "TimeWindowFrom"), Part(chooser, "TimeWindowTo"),
                (FrameworkElement)window.FindName("TimeWindowStrip"), apply, cancel })
                AssertInside((FrameworkElement)popup.Child, element);
            foreach (string name in new[] { "TimeWindowPill", "MessageFilterPills", "DeleteButton", "LoadSplit" })
                AssertInside(window, (FrameworkElement)window.FindName(name));
            VisualBaseline.AssertMatches(window, $"time-windows-chosen-{width}x{height}", popup);

            // Apply checks the window's messages and closes the panel; the window is one pill and the list keeps its room.
            Invoke(apply);
            Wait(() => !popup.IsOpen && workspace.Browse.SelectedCount == 20);
            Assert.Equal(Enumerable.Range(1, 20).Select(sequence => (long)sequence),
                workspace.Browse.Messages.Where(row => row.IsSelected).Select(row => row.Key.SequenceNumber).Order());
            var summary = (TextBlock)window.FindName("TimeWindowSummary");
            Assert.Equal(Visibility.Visible, summary.Visibility);
            Assert.Equal("20 selected · 10:02–10:21 UTC", summary.Text);
            Assert.Equal("Enqueued (UTC) : 10:02–10:21", ((TextBlock)window.FindName("TimeWindowPillText")).Text);
            Assert.Equal(Visibility.Collapsed, ((TextBlock)window.FindName("SelectedCountText")).Visibility);
            window.UpdateLayout();
            Assert.Contains(workspace.Browse.Messages, row => RowVisible(window, row));
            VisualBaseline.AssertMatches(window, $"time-windows-pill-{width}x{height}");

            // Moved apart, each handle carries its own time tag.
            Invoke((Button)pill.Child);
            Wait(() => popup.IsOpen);
            var strip = (TimeStrip)window.FindName("TimeWindowStrip");
            picker.MoveEnd(0.75);
            popup.Child.UpdateLayout();
            Assert.NotEqual("10:21", strip.EndLabel);
            VisualBaseline.AssertMatches(window, $"time-windows-strip-apart-{width}x{height}", popup);

            // Cancel closes the panel and puts back the applied window.
            Invoke(cancel);
            Wait(() => !popup.IsOpen);
            Assert.Equal("10:21", strip.EndLabel);
            Assert.Equal(20, workspace.Browse.SelectedCount);
            Assert.Equal("Enqueued (UTC) : 10:02–10:21", ((TextBlock)window.FindName("TimeWindowPillText")).Text);

            // Any time (Time windows 3) previews no window: From and To clear and the strip shows every message without
            // handles. Apply removes the window and keeps the messages it checked.
            Invoke((Button)pill.Child);
            Wait(() => popup.IsOpen);
            var anyTime = (Button)Part(chooser, "TimeWindowAnyTime");
            Assert.False(((TimeWindowChip)anyTime.DataContext).IsCurrent);
            Invoke(anyTime);
            Wait(() => ((TimeWindowChip)anyTime.DataContext).IsCurrent);
            Assert.Equal(("", ""), (((TextBox)Part(chooser, "TimeWindowFrom")).Text, ((TextBox)Part(chooser, "TimeWindowTo")).Text));
            Assert.True(apply.IsEnabled);
            popup.Child.UpdateLayout();
            AssertInside((FrameworkElement)popup.Child, anyTime);
            VisualBaseline.AssertMatches(window, $"time-windows-any-time-{width}x{height}", popup);
            Invoke(apply);
            Wait(() => !popup.IsOpen);
            Assert.Equal("Enqueued (UTC) : Any time", ((TextBlock)window.FindName("TimeWindowPillText")).Text);
            Assert.Equal(20, workspace.Browse.SelectedCount);
            Assert.Equal(Visibility.Collapsed, summary.Visibility);
        }
        finally
        {
            Complete(workspace.DisposeAsync().AsTask());
            window.Close();
        }
    });

    [Theory]
    [InlineData(1500, 1000)]
    [InlineData(980, 640)]
    [Trait("TestCategory", "UiRender")]
    public void A_property_filter_added_in_its_editor_hides_other_rows_and_counts_them(int width, int height) => OnSta(() =>
    {
        var workspace = new InvestigationWorkspace(new Store(),
            new BrokerConnectionWorkflow(() => new Factory(), _ => new Browser(), _ => new Messages()), null, (_, _) => null!, BaselineClock.Instance);
        var window = new InvestigationWindow(workspace).MayExceedTheScreen();
        window.Show();
        window.Width = width;
        window.Height = height;
        try
        {
            Complete(workspace.ConnectAsync());
            Complete(workspace.Browse.SelectAsync(workspace.Browse.AllEntities().Single(), true));
            var pills = (FilterPills)window.FindName("MessageFilterPills");
            Wait(() => pills.IsVisible);
            workspace.Browse.SetAllChecked(true);
            window.UpdateLayout();

            var addFrame = (Border)pills.FindName("AddFrame");
            var restingPill = ((SolidColorBrush)addFrame.Background).Color;
            Invoke((Button)Part(pills, "AddFilterButton"));
            var editor = (Popup)pills.FindName("EditorPopup");
            Wait(() => editor.IsOpen);
            editor.Child.UpdateLayout();
            // Filter editor 1b v2: the editor sits on a raised surface whose caret points at the active + filter pill.
            AssertRaised(editor, caret: true);
            AssertCaretPointsAt(editor, addFrame);
            Assert.NotEqual(restingPill, ((SolidColorBrush)addFrame.Background).Color);
            // Filter editor 2a v1: the grouped property list sits on a tinted rail left of one framed box holding the value
            // search, the values and Add; the rail's list ends at the divider, so its scrollbar hugs it.
            var properties = (ListBox)Part(editor.Child, "FilterPropertyList");
            Assert.NotNull(properties.Items.Groups);
            var rail = (Border)Part(editor.Child, "FilterPropertyRail");
            Assert.True(rail.IsAncestorOf(properties), "The property list should sit on the rail.");
            Assert.Equal(((SolidColorBrush)window.FindResource("SubtleSurfaceBrush")).Color, ((SolidColorBrush)rail.Background).Color);
            Rect listBounds = properties.TransformToAncestor(rail).TransformBounds(new Rect(properties.RenderSize));
            Assert.InRange(rail.ActualWidth - rail.BorderThickness.Right - listBounds.Right, -0.5, 0.5);
            Assert.Contains(properties.Items.Cast<FilterProperty>(), property => property.Id == "system:Subject");
            properties.SelectedItem = properties.Items.Cast<FilterProperty>().Single(property => property.Id == "application:tenant");
            editor.Child.UpdateLayout();
            var values = (ListBox)Part(editor.Child, "FilterValues");
            Assert.Equal([("contoso", 13), ("fabrikam", 12)], values.Items.Cast<FilterValueChoice>().Select(value => (value.Value, value.Count)));
            var valuesBox = Part(editor.Child, "FilterValuesBox");
            foreach (string part in new[] { "FilterValueSearch", "FilterValues", "FilterCustomValue", "FilterAddValue" })
                Assert.True(valuesBox.IsAncestorOf(Part(editor.Child, part)), $"{part} should sit in the framed values box.");
            Assert.True(Right(rail, editor.Child) <= Left(valuesBox, editor.Child), "The property rail should sit left of the values.");
            Assert.All(Descendants<CheckBox>(values), box => Assert.Same(window.FindResource("WatchCheckStyle"), box.Style));
            var summary = (TextBlock)Part(editor.Child, "FilterSelectedSummary");
            Assert.Equal("", summary.Text);
            ((IToggleProvider)new CheckBoxAutomationPeer(Descendants<CheckBox>(values).First()).GetPattern(PatternInterface.Toggle)!).Toggle();
            editor.Child.UpdateLayout();
            Assert.Equal("1 selected", summary.Text);
            VisualBaseline.AssertMatches(window, $"filters-editor-{width}x{height}", editor);

            // Add puts a value no message has into the list, checked.
            // Add looks like the board's blue text at all times: never a disabled grey chip. With nothing typed it adds nothing.
            var add = (Button)Part(editor.Child, "FilterAddValue");
            Assert.True(add.IsEnabled);
            Invoke(add);
            Drain();
            Assert.Equal(2, values.Items.Count);
            ((IValueProvider)new TextBoxAutomationPeer((TextBox)Part(editor.Child, "FilterCustomValue")).GetPattern(PatternInterface.Value)!).SetValue("tailspin");
            Invoke(add);
            Wait(() => values.Items.Count == 3);
            editor.Child.UpdateLayout();
            Assert.Equal(("tailspin", true), values.Items.Cast<FilterValueChoice>().Select(value => (value.Value, value.IsChecked)).Last());
            Assert.Equal("2 selected", summary.Text);
            ((IToggleProvider)new CheckBoxAutomationPeer(Descendants<CheckBox>(values).Last()).GetPattern(PatternInterface.Toggle)!).Toggle();
            editor.Child.UpdateLayout();

            Invoke((Button)Part(editor.Child, "FilterApply"));
            Wait(() => !editor.IsOpen);
            window.UpdateLayout();
            Assert.Equal(restingPill, ((SolidColorBrush)addFrame.Background).Color);

            Assert.Equal("tenant : contoso", Assert.Single(((FilterBarViewModel)pills.DataContext).Filters).Label);
            Assert.Equal("25 loaded · 13 match", ((TextBlock)window.FindName("FilterSummary")).Text);
            Assert.All(workspace.Browse.Messages, row => Assert.Equal(row.Key.SequenceNumber % 2 == 1, !row.IsFilteredOut));
            Assert.Equal(13, workspace.Browse.SelectedCount);
            Assert.Equal(Enumerable.Range(0, 13).Select(index => 2L * index + 1),
                ((DataGrid)window.FindName("MessageGrid")).Items.Cast<MessageRow>().Select(row => row.Key.SequenceNumber).Order());
            foreach (string name in new[] { "TimeWindowPill", "MessageFilterPills", "FilterSummary", "DeleteButton", "LoadMoreButton" })
                AssertInside(window, (FrameworkElement)window.FindName(name));
            VisualBaseline.AssertMatches(window, $"filters-applied-{width}x{height}");
        }
        finally
        {
            Complete(workspace.DisposeAsync().AsTask());
            window.Close();
        }
    });

    [Theory]
    [InlineData(1500, 1000)]
    [InlineData(980, 640)]
    [Trait("TestCategory", "UiRender")]
    public void The_split_load_button_loads_the_chosen_amount_and_keeps_it(int width, int height) => OnSta(() =>
    {
        var many = Enumerable.Range(1, 400).Select(sequence => Message(sequence, Day.AddHours(9).AddSeconds(sequence))).ToArray();
        var workspace = new InvestigationWorkspace(new Store(),
            new BrokerConnectionWorkflow(() => new Factory(), _ => new Browser(), _ => new Messages(many)), null, (_, _) => null!, BaselineClock.Instance);
        var window = new InvestigationWindow(workspace).MayExceedTheScreen();
        window.Show();
        window.Width = width;
        window.Height = height;
        try
        {
            Complete(workspace.ConnectAsync());
            Complete(workspace.Browse.SelectAsync(workspace.Browse.AllEntities().Single(), true));
            var loadButton = (Button)window.FindName("LoadMoreButton");
            var amountButton = (Button)window.FindName("LoadAmountButton");
            Wait(() => loadButton.IsEnabled);
            Assert.Equal("Load 50", loadButton.Content);
            Assert.True(amountButton.IsVisible);

            Invoke((Button)((Border)window.FindName("TimeWindowPill")).Child);
            var timePopup = (Popup)window.FindName("TimeWindowPopup");
            Wait(() => timePopup.IsOpen);
            timePopup.Child.UpdateLayout();
            var note = (FrameworkElement)window.FindName("TimeWindowLoadedNote");
            Assert.Equal(Visibility.Visible, note.Visibility);
            Assert.Equal("50 messages loaded, so this window may be missing some. Apply loads them.",
                ((TextBlock)window.FindName("TimeWindowLoadedNoteText")).Text);
            AssertInside((FrameworkElement)timePopup.Child, note);
            VisualBaseline.AssertMatches(window, $"time-windows-note-{width}x{height}", timePopup);
            timePopup.IsOpen = false;

            Invoke(amountButton);
            // The automation click is queued, so the menu appears a moment later.
            Wait(() => amountButton.ContextMenu is { IsOpen: true });
            var menu = amountButton.ContextMenu!;
            Assert.Equal(["Load 50", "Load 100", "Load 200", "Load 1,000", "Load all"], menu.Items.Cast<MenuItem>().Select(item => (string)item.Header));
            Assert.True(((MenuItem)menu.Items[0]).IsChecked);
            window.UpdateLayout();
            // The screen decides where a menu opens, so a window taller than the screen captures the menu on its own.
            if (height <= 640) VisualBaseline.AssertMatches(window, $"load-menu-{width}x{height}", (Popup)menu.Parent);
            else VisualBaseline.AssertMatches(menu, $"load-menu-{width}x{height}");

            ((IInvokeProvider)new MenuItemAutomationPeer((MenuItem)menu.Items[3]).GetPattern(PatternInterface.Invoke)!).Invoke();
            Wait(() => workspace.Browse.Messages.Count == 400 && !workspace.Browse.IsBusy);
            Wait(() => !loadButton.IsEnabled);
            Assert.Equal("Load 1,000", loadButton.Content);
            Assert.Equal(1_000, workspace.Preferences.LoadAmount);
            Assert.Equal(Visibility.Collapsed, ((FrameworkElement)window.FindName("TimeWindowLoadedNote")).Visibility);
            window.UpdateLayout();
            foreach (string name in new[] { "DeleteButton", "LoadSplit" })
                AssertInside(window, (FrameworkElement)window.FindName(name));
            VisualBaseline.AssertMatches(window, $"load-chosen-{width}x{height}");
        }
        finally
        {
            Complete(workspace.DisposeAsync().AsTask());
            window.Close();
        }
    });

    [Fact]
    [Trait("TestCategory", "UiRender")]
    public void Cancel_pressed_while_apply_reads_a_page_applies_nothing_even_when_the_page_finishes_before_the_panel_closes() => OnSta(() =>
    {
        var many = Enumerable.Range(1, 400).Select(sequence => Message(sequence, Day.AddHours(9).AddSeconds(sequence))).ToArray();
        var reading = new TaskCompletionSource();
        bool hold = false;
        var workspace = new InvestigationWorkspace(new Store(), new BrokerConnectionWorkflow(() => new Factory(), _ => new Browser(),
            _ => new Messages(many, () => hold ? reading.Task : Task.CompletedTask)), null, (_, _) => null!, BaselineClock.Instance);
        var window = new InvestigationWindow(workspace).MayExceedTheScreen();
        window.Show();
        try
        {
            Complete(workspace.ConnectAsync());
            Complete(workspace.Browse.SelectAsync(workspace.Browse.AllEntities().Single(), true));
            var pill = (Border)window.FindName("TimeWindowPill");
            Wait(() => pill.IsVisible);
            Invoke((Button)pill.Child);
            var popup = (Popup)window.FindName("TimeWindowPopup");
            Wait(() => popup.IsOpen);
            var picker = (TimeWindowPicker)((TimeWindowChooser)window.FindName("TimeWindowChooser")).DataContext;
            picker.Choose(new(Day.AddHours(9), Day.AddHours(10)));
            var apply = (Button)window.FindName("TimeWindowApplyButton");
            hold = true;

            apply.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Assert.StartsWith("Stop", (string)apply.Content);
            ((Button)window.FindName("TimeWindowCancelButton")).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            // The page arrives before WPF raises the popup's deferred Closed.
            reading.SetResult();
            Wait(() => !workspace.Browse.IsBusy && (string)apply.Content == "Apply");
            Wait(() => !popup.IsOpen);

            Assert.Equal(0, workspace.Browse.SelectedCount);
            Assert.Equal("Enqueued (UTC) : Any time", ((TextBlock)window.FindName("TimeWindowPillText")).Text);
            Assert.Null(picker.Window);
        }
        finally
        {
            reading.TrySetResult();
            Complete(workspace.DisposeAsync().AsTask());
            window.Close();
        }
    });

    [Fact]
    [Trait("TestCategory", "UiRender")]
    public void Every_popup_of_the_list_sits_on_a_raised_surface_with_a_caret_only_under_buttons() => OnSta(() =>
    {
        var workspace = new InvestigationWorkspace(new Store(),
            new BrokerConnectionWorkflow(() => new Factory(), _ => new Browser(), _ => new Messages()), null, (_, _) => null!, BaselineClock.Instance);
        var window = new InvestigationWindow(workspace).MayExceedTheScreen();
        window.Show();
        try
        {
            var pills = (FilterPills)window.FindName("MessageFilterPills");
            foreach (var (popup, caret) in new[]
            {
                ((Popup)window.FindName("SuggestionsPopup"), false), ((Popup)window.FindName("TimeWindowPopup"), true),
                ((Popup)window.FindName("ColumnsPopup"), true), ((Popup)window.FindName("WatchPopup"), true),
                ((Popup)pills.FindName("EditorPopup"), true)
            })
                Assert.True(Assert.IsType<PopupSurface>(popup.Child).ShowsCaret == caret, $"{popup.Name} caret should be {caret}.");
        }
        finally
        {
            Complete(workspace.DisposeAsync().AsTask());
            window.Close();
        }
    });

    private static void AssertRaised(Popup popup, bool caret)
    {
        var surface = Assert.IsType<PopupSurface>(popup.Child);
        Assert.Contains(Descendants<UIElement>(surface), element => element.Effect is System.Windows.Media.Effects.DropShadowEffect);
        Assert.Equal(caret, Caret(popup)?.IsVisible == true);
    }

    // The caret's tip is over the anchor and touches its bottom edge, so the popup reads as coming from that control.
    private static void AssertCaretPointsAt(Popup popup, FrameworkElement anchor)
    {
        var caret = Caret(popup)!;
        Point tip = caret.PointToScreen(new Point(caret.ActualWidth / 2, 0));
        Point anchorTopLeft = anchor.PointToScreen(new Point(0, 0));
        Point anchorBottomRight = anchor.PointToScreen(new Point(anchor.ActualWidth, anchor.ActualHeight));
        string where = $"caret tip {tip}, anchor {anchorTopLeft}–{anchorBottomRight}";
        Assert.True(tip.X >= anchorTopLeft.X + 4 && tip.X <= anchorBottomRight.X - 4, where);
        Assert.True(tip.Y >= anchorBottomRight.Y - 1 && tip.Y <= anchorBottomRight.Y + 4, where);
    }

    private static double Left(FrameworkElement element, UIElement root) =>
        element.TransformToAncestor(root).Transform(new Point(0, 0)).X;

    private static double Right(FrameworkElement element, UIElement root) => Left(element, root) + element.ActualWidth;

    private static FrameworkElement? Caret(Popup popup) =>
        Descendants<FrameworkElement>(popup.Child).SingleOrDefault(element => element.Name == "PART_Caret");

    private static void Invoke(Button button) =>
        ((IInvokeProvider)new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke)!).Invoke();

    private static bool RowVisible(InvestigationWindow window, MessageRow row)
    {
        var grid = (DataGrid)window.FindName("MessageGrid");
        if (grid.ItemContainerGenerator.ContainerFromItem(row) is not DataGridRow container || !container.IsVisible) return false;
        var bounds = container.TransformToAncestor(grid).TransformBounds(new Rect(container.RenderSize));
        return bounds.Top >= 0 && bounds.Bottom <= grid.ActualHeight;
    }

    private static void AssertInside(FrameworkElement container, FrameworkElement element)
    {
        var bounds = element.TransformToAncestor(container).TransformBounds(new Rect(element.RenderSize));
        Assert.True(bounds.Width > 0 && bounds.Left >= 0 && bounds.Right <= container.ActualWidth && bounds.Bottom <= container.ActualHeight,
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

    // Odd messages belong to the tenant contoso and even ones to fabrikam.
    private static ServiceBusReceivedMessage Message(long sequence, DateTimeOffset enqueued) =>
        ServiceBusModelFactory.ServiceBusReceivedMessage(body: BinaryData.FromString("{\"order\":" + sequence + "}"),
            messageId: $"import-{sequence}", sequenceNumber: sequence, enqueuedTime: enqueued, contentType: "application/json",
            properties: new Dictionary<string, object> { ["tenant"] = sequence % 2 == 1 ? "contoso" : "fabrikam" });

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

    // Lets queued work, such as an automation Invoke's click, run once before asserting that nothing changed.
    private static void Drain()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
    }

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

    /// <param name="beforePeek">Runs before each peek; a peek waits for it.</param>
    private sealed class Messages(IReadOnlyList<ServiceBusReceivedMessage>? deadLetters = null, Func<Task>? beforePeek = null)
        : IServiceBusMessageService
    {
        private IReadOnlyList<ServiceBusReceivedMessage> DeadLetters { get; } = deadLetters ?? TimeWindowRenderTests.DeadLetters;

        public async Task<IReadOnlyList<ExplorerMessage>> PeekMessagesAsync(EntityAddress address, MessageBucket bucket, int take,
            long? fromSequenceNumber, CancellationToken cancellationToken)
        {
            if (beforePeek is not null) await beforePeek();
            return DeadLetters.Where(message => bucket == MessageBucket.DeadLetter)
                .Where(message => fromSequenceNumber is null || message.SequenceNumber >= fromSequenceNumber)
                .Take(take).Select(MessageProjection.Create).ToArray();
        }
        public Task SendMessageAsync(SendMessageCommand command, CancellationToken cancellationToken) => throw new InvalidOperationException();
    }
}
