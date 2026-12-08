using System.IO;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Azure.Messaging.ServiceBus;
using Azure.Messaging.ServiceBus.Administration;
using ServiceBusWorkbench.App.Investigation;
using ServiceBusWorkbench.Core.Connection;
using ServiceBusWorkbench.Core.Investigation;
using ServiceBusWorkbench.Core.ServiceBus;
using ServiceBusWorkbench.ReadmeScreenshot;
using ServiceBusWorkbench.App.Tests.VisualBaselines;
using ServiceBusWorkbench.Presentation.Investigation;

namespace ServiceBusWorkbench.App.Tests;

[Collection("WPF presentation")]
public sealed class InvestigationReplayRenderTests
{
    [Theory]
    [InlineData(1500, 1000)]
    [InlineData(1100, 800)]
    [InlineData(980, 640)]
    [Trait("TestCategory", "UiRender")]
    public void Replay_actions_validate_edits_disable_during_send_and_preserve_originals(int width, int height) =>
        OnSta(() => Exercise(width, height));

    [Theory]
    [InlineData(1500, 1000)]
    [InlineData(1100, 800)]
    [InlineData(980, 640)]
    [Trait("TestCategory", "UiRender")]
    public void Inspector_actions_wrap_below_tabs_without_clipping_or_losing_accessibility(int width, int height) =>
        OnSta(() => ExerciseInspectorActionLayout(width, height));

    [Fact]
    [Trait("TestCategory", "UiRender")]
    public void Subscription_replay_confirms_parent_topic_fanout_every_time() => OnSta(() =>
    {
        var dispatcher = Dispatcher.CurrentDispatcher;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
        var sender = new Sender();
        var workspace = new InvestigationWorkspace(new Store(),
            new BrokerConnectionWorkflow(() => new Factory(), _ => new Browser(true), _ => new Messages()), _ => sender,
            timeProvider: BaselineClock.Instance, replayIdSource: BaselineClock.ReplayIds());
        var window = new InvestigationWindow(workspace).MayExceedTheScreen();
        try
        {
            window.Show();
            Complete(dispatcher, workspace.ConnectAsync());
            Complete(dispatcher, workspace.Browse.SelectAsync(workspace.Browse.AllEntities().Single(node => node.Kind == "Subscription"), true));
            var replay = (Button)window.FindName("ReplayButton");
            int reviews = 0;
            workspace.Browse.SetChecked(row => row == workspace.Browse.FocusedMessage);
            Respond(false);
            Assert.Empty(sender.Sends);
            Respond(true);
            Assert.Single(sender.Sends);
            Respond(false);
            Assert.Single(sender.Sends);
            workspace.Browse.SetAllChecked(true);
            Respond(false);
            Assert.Single(sender.Sends);
            Respond(true);
            Assert.Equal(3, sender.Sends.Count);
            Assert.Contains(workspace.Activity, entry => entry.Message.Contains("Replay batch: 2 sent") && entry.Message.Contains("0 canceled"));

            void Respond(bool confirm)
            {
                bool handled = false;
                Exception? failure = null;
                var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(20) };
                timer.Tick += (_, _) =>
                {
                    var dialog = window.OwnedWindows.OfType<ReplayReviewWindow>().FirstOrDefault(candidate => candidate.IsVisible);
                    if (dialog is null) return;
                    try
                    {
                        Assert.Equal(dialog.Rows.Count == 1 ? "Replay 1 message" : $"Replay {dialog.Rows.Count} messages",
                            ((TextBlock)dialog.FindName("ReviewHeading")).Text);
                        Assert.All(dialog.Rows, row =>
                        {
                            Assert.Contains("Other matching subscriptions may receive this copy", row.Notice);
                            Assert.Contains("original DLQ message stays", row.Notice);
                        });
                        var cancel = (Button)dialog.FindName("CancelButton");
                        Assert.True(cancel.IsCancel);
                        var replay = (Button)dialog.FindName("ReplayConfirmButton");
                        Assert.True(replay.IsDefault);
                        Assert.True(replay.IsKeyboardFocused, "Replay should receive initial modal focus; Enter replays (DEC-075).");
                        foreach (string name in new[] { "CancelButton", "ReplayConfirmButton" })
                        {
                            var button = (FrameworkElement)dialog.FindName(name);
                            var bounds = button.TransformToAncestor(dialog).TransformBounds(new Rect(button.RenderSize));
                            Assert.True(bounds.Width > 0 && bounds.Right <= dialog.ActualWidth && bounds.Bottom <= dialog.ActualHeight);
                        }
                        Capture(dialog, $"replay-topic-review-{++reviews}");
                        Invoke((Button)dialog.FindName(confirm ? "ReplayConfirmButton" : "CancelButton"));
                        handled = true;
                        timer.Stop();
                    }
                    catch (Exception ex) { failure = ex; dialog.Close(); handled = true; }
                };
                timer.Start();
                try
                {
                    Invoke(replay);
                    Wait(dispatcher, () => handled && replay.IsEnabled);
                    if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
                }
                finally { timer.Stop(); }
            }
        }
        finally
        {
            foreach (Window owned in window.OwnedWindows.Cast<Window>().ToArray()) owned.Close();
            window.Close();
            Wait(dispatcher, () => !window.IsVisible);
            Complete(dispatcher, workspace.DisposeAsync().AsTask());
        }
    });

    [Theory]
    [InlineData(1400, 800)]
    [InlineData(1200, 640)]
    [InlineData(980, 640)]
    [Trait("TestCategory", "UiRender")]
    public void A_running_batch_shows_an_outline_stop_button_even_without_a_message(int width, int height) => OnSta(() =>
    {
        var dispatcher = Dispatcher.CurrentDispatcher;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
        var gate = new TaskCompletionSource();
        var sender = new Sender { Send = () => gate.Task };
        var workspace = new InvestigationWorkspace(new Store(),
            new BrokerConnectionWorkflow(() => new Factory(), _ => new Browser(true), _ => new Messages()), _ => sender,
            timeProvider: BaselineClock.Instance, replayIdSource: BaselineClock.ReplayIds());
        var window = new InvestigationWindow(workspace).MayExceedTheScreen();
        try
        {
            window.Show();
            Complete(dispatcher, workspace.ConnectAsync());
            (window.Width, window.Height) = (width, height);
            Wait(dispatcher, () => window.ActualWidth == width && window.ActualHeight == height);
            Complete(dispatcher, workspace.Browse.SelectAsync(workspace.Browse.AllEntities().Single(node => node.Kind == "Subscription"), true));
            workspace.Browse.SetAllChecked(true);
            var replay = (Button)window.FindName("ReplayButton");
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(20) };
            timer.Tick += (_, _) =>
            {
                if (window.OwnedWindows.OfType<ReplayReviewWindow>().FirstOrDefault(candidate => candidate.IsVisible) is not { } dialog) return;
                timer.Stop();
                Invoke((Button)dialog.FindName("ReplayConfirmButton"));
            };
            timer.Start();
            Invoke(replay);
            Wait(dispatcher, () => sender.Sends.Count == 1);

            Assert.Equal("Stop replay (0 of 2)", AutomationProperties.GetName(replay));
            Assert.Same(window.FindResource(typeof(Button)), replay.Style);
            Save("with-message");
            double top = replay.TransformToAncestor(window).Transform(new Point()).Y;

            Complete(dispatcher, workspace.UpdateDisplayPreferencesAsync(logExpanded: true));
            workspace.Browse.FocusedMessage = null;
            workspace.Inspector.Select(null);
            var empty = (FrameworkElement)window.FindName("EmptyInspector");
            Wait(dispatcher, () => empty.IsVisible);
            window.UpdateLayout();
            Assert.True(replay.IsVisible, "Stop must stay visible while the batch sends.");
            Assert.True(replay.IsEnabled);
            Assert.False(((FrameworkElement)window.FindName("InspectorTabChoices")).IsVisible);
            Assert.False(((FrameworkElement)window.FindName("SaveInspectedTemplateButton")).IsVisible);
            var bounds = replay.TransformToAncestor(window).TransformBounds(new Rect(replay.RenderSize));
            Assert.True(bounds.Left >= 0 && bounds.Top >= 0 && bounds.Right <= window.ActualWidth && bounds.Bottom <= window.ActualHeight,
                $"Stop replay is clipped: {bounds}");
            Save("without-message");
            Assert.InRange(bounds.Top, 60, top + 1);
            Assert.True(replay.IsAncestorOf(Assert.IsAssignableFrom<DependencyObject>(
                window.InputHitTest(new Point(bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2)))), "Something covers Stop replay.");
            // Replay 75: Stop replay stays in the list footer, so the inspector needs no room for it.
            Assert.True(((FrameworkElement)window.FindName("ListFooter")).IsAncestorOf(replay), "Stop replay should sit in the list footer.");

            Invoke(replay);
            gate.SetResult();
            // The checked messages stay checked, so the footer offers Replay for them again once the batch stops.
            Wait(dispatcher, () => AutomationProperties.GetName(replay).StartsWith("Replay", StringComparison.Ordinal));
            Assert.Same(window.FindResource("PrimaryButton"), replay.Style);
            Assert.Single(sender.Sends);
            Assert.False(((FrameworkElement)window.FindName("InspectorTabs")).IsVisible);
        }
        finally
        {
            gate.TrySetResult();
            foreach (Window owned in window.OwnedWindows.Cast<Window>().ToArray()) owned.Close();
            window.Close();
            Wait(dispatcher, () => !window.IsVisible);
            Complete(dispatcher, workspace.DisposeAsync().AsTask());
        }

        void Save(string name)
        {
            if (Environment.GetEnvironmentVariable("SBW_STOP_REPLAY_PROOF") is not { Length: > 0 } folder) return;
            var bitmap = new RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render((Visual)window.Content);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using FileStream output = File.Create(System.IO.Path.Combine(folder, $"stop-{name}-{width}.png"));
            encoder.Save(output);
        }
    });

    private static void Exercise(int width, int height)
    {
        var dispatcher = Dispatcher.CurrentDispatcher;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
        var sender = new Sender();
        var workspace = new InvestigationWorkspace(new Store(),
            new BrokerConnectionWorkflow(() => new Factory(), _ => new Browser(), _ => new Messages()), _ => sender,
            timeProvider: BaselineClock.Instance, replayIdSource: BaselineClock.ReplayIds());
        var window = new InvestigationWindow(workspace).MayExceedTheScreen();
        try
        {
            window.Show();
            Wait(dispatcher, () => window.IsVisible);
            Complete(dispatcher, workspace.ConnectAsync());
            Complete(dispatcher, workspace.Browse.SelectAsync(workspace.Browse.AllEntities().Single(), true));
            window.Width = width;
            window.Height = height;
            window.UpdateLayout();
            var replay = (Button)window.FindName("ReplayButton");
            var error = (TextBlock)window.FindName("EditError");
            var original = workspace.Browse.Messages[0];
            workspace.Browse.FocusedMessage = original;
            // DEC-090: like Delete, Replay waits for a checked message; focus alone does not enable it.
            Assert.False(replay.IsEnabled);
            original.IsSelected = true;
            Assert.True(replay.IsEnabled);
            Assert.Equal("Replay", AutomationProperties.GetName(replay));
            Capture(window, $"replay-clean-{width}x{height}");
            ConfirmReview(dispatcher, window, replay, review =>
            {
                Assert.Single(review.Rows);
                Assert.Equal("Original body", review.Rows[0].BodySummary);
                Assert.NotEmpty(review.Rows[0].MessageId);
            });
            Wait(dispatcher, () => sender.Sends.Count == 1 && replay.IsEnabled);
            Assert.Same(original, workspace.Browse.Messages[0]);
            Assert.Equal(original.Delivery.Message.RawBody!.ToArray(), sender.Sends[0].Body.ToArray());

            var activeDelivery = new MessageDelivery(original.Key with { Bucket = MessageBucket.Active }, original.Delivery.Message);
            var activeRow = new MessageRow(activeDelivery, workspace.Preferences.TimestampDisplay);
            workspace.Browse.Messages.Add(activeRow);
            workspace.Browse.SetChecked(row => row == original || row == activeRow);
            Assert.False(replay.IsEnabled);
            Assert.Contains("Select only dead-letter", error.Text);
            workspace.Browse.Messages.Remove(activeRow);

            workspace.Inspector.Document.Text = "{";
            Assert.False(replay.IsEnabled);
            Assert.Equal(Visibility.Visible, error.Visibility);
            Assert.Contains("Complete the JSON", error.Text);
            Capture(window, $"replay-invalid-{width}x{height}");
            workspace.Inspector.Document.Text = "{\"edited\":true}";
            Assert.True(replay.IsEnabled);
            Assert.Equal("Edit and Replay", AutomationProperties.GetName(replay));
            workspace.Browse.SetAllChecked(true);
            Assert.False(replay.IsEnabled);
            Assert.Contains("Select only this message", error.Text);
            workspace.Browse.SetChecked(row => row == original);
            var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            sender.Send = () => pending.Task;
            ConfirmReview(dispatcher, window, replay);
            Wait(dispatcher, () => sender.Sends.Count == 2);
            Assert.False(replay.IsEnabled);
            Assert.Equal("Replaying…", AutomationProperties.GetName(replay));
            Assert.False(((Button)window.FindName("DiscardButton")).IsEnabled);
            var editability = (FrameworkElement)window.FindName("InspectorEditabilityStatus");
            Assert.Equal("Read-only", ((TextBlock)window.FindName("InspectorEditabilityText")).Text);
            Assert.True(((ICSharpCode.AvalonEdit.TextEditor)window.FindName("BodyEditor")).IsReadOnly);
            Assert.Contains("replay", AutomationProperties.GetHelpText(editability), StringComparison.OrdinalIgnoreCase);
            Capture(window, $"replay-pending-{width}x{height}");
            workspace.Browse.FocusedMessage = workspace.Browse.Messages[1];
            Assert.True(workspace.Inspector.HasDraft(original.Key));
            pending.SetResult();
            Wait(dispatcher, () => replay.IsEnabled);
            Assert.False(workspace.Inspector.HasDraft(original.Key));
            workspace.Browse.FocusedMessage = original;
            Assert.False(workspace.Inspector.IsDirty);
            Assert.Equal("{\"edited\":true}", sender.Sends[1].Body.ToString());
            Assert.Same(original, workspace.Browse.Messages[0]);

            workspace.Inspector.Document.Text = "{\"uncertain\":true}";
            sender.Send = () => throw new IOException("Lost acknowledgement");
            ConfirmReview(dispatcher, window, replay);
            Wait(dispatcher, () => sender.Sends.Count == 3 && replay.IsEnabled);
            Assert.True(workspace.Inspector.IsDirty);
            Assert.Contains(workspace.Activity, entry => entry.Warning && entry.Message.Contains("send outcome uncertain"));
            Capture(window, $"replay-uncertain-{width}x{height}");
            workspace.Inspector.DiscardCurrent();
            sender.Send = () => Task.CompletedTask;
            workspace.Browse.SetAllChecked(true);
            Assert.Equal("Replay (2)", AutomationProperties.GetName(replay));
            ConfirmReview(dispatcher, window, replay, review =>
                Assert.Equal(2, review.Rows.Count));
            Wait(dispatcher, () => sender.Sends.Count == 5 && replay.IsEnabled);
            Assert.Equal(2, workspace.Browse.Messages.Count);
            workspace.Browse.SetAllChecked(false);
            Complete(dispatcher, workspace.Browse.SelectAsync(workspace.Browse.AllEntities().Single(), false));
            Assert.Equal(Visibility.Collapsed, replay.Visibility);
            Complete(dispatcher, workspace.Browse.SelectAsync(workspace.Browse.AllEntities().Single(), true));
            workspace.Browse.SetChecked(row => row == workspace.Browse.FocusedMessage);
            var lateSend = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            sender.Send = () => lateSend.Task;
            ConfirmReview(dispatcher, window, replay);
            Wait(dispatcher, () => sender.Sends.Count == 6);
            string oldReplayId = sender.Sends[^1].MessageId;
            Complete(dispatcher, workspace.DisconnectAsync());
            Complete(dispatcher, workspace.ConnectAsync());
            Complete(dispatcher, workspace.Browse.SelectAsync(workspace.Browse.AllEntities().Single(), true));
            lateSend.SetResult();
            workspace.Browse.SetChecked(row => row == workspace.Browse.FocusedMessage);
            Wait(dispatcher, () => replay.IsEnabled);
            Assert.DoesNotContain(workspace.Activity, entry => entry.Message.Contains(oldReplayId));
        }
        finally
        {
            workspace.Inspector.DiscardCurrent();
            window.Close();
            Wait(dispatcher, () => !window.IsVisible);
            Complete(dispatcher, workspace.DisposeAsync().AsTask());
        }
    }

    // Replay 75: Replay sits in the list footer, between Delete and Load, inside the footer at every supported width; the
    // inspector keeps only Create template.
    private static void AssertReplayInFooter(Window window, Button replay, FrameworkElement inspectorActions, bool visible, string size)
    {
        var footer = (FrameworkElement)window.FindName("ListFooter");
        Assert.True(footer.IsAncestorOf(replay), "Replay should sit in the list footer.");
        Assert.False(inspectorActions.IsAncestorOf(replay), "Replay should no longer sit among the inspector actions.");
        if (!visible) return;
        Rect Bounds(string name)
        {
            var element = (FrameworkElement)window.FindName(name);
            return element.TransformToAncestor(footer).TransformBounds(new Rect(element.RenderSize));
        }
        Rect delete = Bounds("DeleteButton"), replayBounds = Bounds("ReplayButton"), load = Bounds("LoadSplit");
        Assert.True(delete.Right <= replayBounds.Left && replayBounds.Right <= load.Left,
            $"Footer order should be Delete, Replay, Load at {size}: {delete} {replayBounds} {load}.");
        foreach (Rect bounds in new[] { delete, replayBounds, load })
            Assert.True(bounds.Left >= 0 && bounds.Right <= footer.ActualWidth && bounds.Bottom <= footer.ActualHeight,
                $"A footer button is clipped at {size}: {bounds}.");
    }

    private static void ExerciseInspectorActionLayout(int width, int height)
    {
        var dispatcher = Dispatcher.CurrentDispatcher;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
        var workspace = new InvestigationWorkspace(new Store(),
            new BrokerConnectionWorkflow(() => new Factory(), _ => new Browser(), _ => new Messages()),
            timeProvider: BaselineClock.Instance, replayIdSource: BaselineClock.ReplayIds());
        var window = new InvestigationWindow(workspace).MayExceedTheScreen();
        try
        {
            window.Show();
            Wait(dispatcher, () => window.IsVisible);
            Complete(dispatcher, workspace.ConnectAsync());
            EntityNode entity = workspace.Browse.AllEntities().Single();

            foreach (bool deadLetter in new[] { false, true })
            {
                Complete(dispatcher, workspace.Browse.SelectAsync(entity, deadLetter));
                window.Width = width;
                window.Height = height;
                window.UpdateLayout();
                Wait(dispatcher, () => window.ActualWidth > 0 && window.ActualHeight > 0);
                window.UpdateLayout();

                var toolbar = (Grid)window.FindName("InspectorTabs");
                var tabChoices = (StackPanel)window.FindName("InspectorTabChoices");
                var actions = (StackPanel)window.FindName("InspectorActionButtons");
                var bodyTab = (ToggleButton)window.FindName("JsonTab");
                var propertiesTab = (ToggleButton)window.FindName("PropertiesTab");
                var template = (Button)window.FindName("SaveInspectedTemplateButton");
                var replay = (Button)window.FindName("ReplayButton");

                Assert.True(bodyTab.IsVisible && propertiesTab.IsVisible);
                Assert.Equal("Body", AutomationProperties.GetName(bodyTab));
                Assert.Equal("JsonTab", AutomationProperties.GetAutomationId(bodyTab));
                Assert.Equal("PropertiesTab", AutomationProperties.GetAutomationId(propertiesTab));
                Assert.True(template.IsVisible);
                Assert.Equal("Create template", AutomationProperties.GetName(template));
                Assert.Equal("InspectorSaveTemplate", AutomationProperties.GetAutomationId(template));
                Assert.Equal(deadLetter, replay.IsVisible);
                Assert.Equal("ReplayButton", AutomationProperties.GetAutomationId(replay));
                AssertReplayInFooter(window, replay, actions, deadLetter, $"{width}x{height}");

                System.Windows.Shapes.Path addIcon = Descendants(template).OfType<System.Windows.Shapes.Path>().Single();
                Assert.Equal(window.FindResource("AddGeometry"), addIcon.Data);
                Assert.Contains(Descendants(template).OfType<TextBlock>(), label => label.Text == "Create template");

                Toggle((IToggleProvider)UIElementAutomationPeer.CreatePeerForElement(propertiesTab)!
                    .GetPattern(PatternInterface.Toggle)!);
                Assert.True(propertiesTab.IsChecked);
                Toggle((IToggleProvider)UIElementAutomationPeer.CreatePeerForElement(bodyTab)!
                    .GetPattern(PatternInterface.Toggle)!);
                Assert.True(bodyTab.IsChecked);

                tabChoices.Measure(new Size(toolbar.ActualWidth, double.PositiveInfinity));
                actions.Measure(new Size(toolbar.ActualWidth, double.PositiveInfinity));
                bool shouldWrap = toolbar.ActualWidth < tabChoices.DesiredSize.Width + actions.DesiredSize.Width;
                if (width == 1500)
                {
                    Assert.False(shouldWrap, "The wide inspector should keep tabs and actions on one row.");
                }
                Assert.Equal(shouldWrap ? 1 : 0, Grid.GetRow(actions));
                Assert.Equal(0, Grid.GetRow(tabChoices));
                Assert.Equal(shouldWrap ? 2 : 1, Grid.GetColumnSpan(actions));

                Rect toolbarBounds = toolbar.TransformToAncestor(window).TransformBounds(new Rect(toolbar.RenderSize));
                Rect tabBounds = tabChoices.TransformToAncestor(toolbar).TransformBounds(new Rect(tabChoices.RenderSize));
                Rect actionBounds = actions.TransformToAncestor(toolbar).TransformBounds(new Rect(actions.RenderSize));
                Assert.InRange(actionBounds.Right, toolbar.ActualWidth - 1, toolbar.ActualWidth + 1);
                Assert.True(actionBounds.Left >= 0 && actionBounds.Right <= toolbar.ActualWidth,
                    $"Inspector actions were clipped at {width}x{height} ({(deadLetter ? "DLQ" : "Active")}): {actionBounds}.");
                Assert.True(toolbarBounds.Left >= 0 && toolbarBounds.Right <= window.ActualWidth
                    && toolbarBounds.Top >= 0 && toolbarBounds.Bottom <= window.ActualHeight,
                    $"Inspector toolbar was clipped at {width}x{height}: {toolbarBounds}.");
                CaptureInspectorActionLayoutIfEnabled(window,
                    $"{width}x{height}-{(deadLetter ? "dlq" : "active")}");
                if (!shouldWrap)
                {
                    Assert.True(actionBounds.Left >= tabBounds.Right,
                        $"Inspector tabs and actions overlap at {width}x{height} ({(deadLetter ? "DLQ" : "Active")}).");
                }
                else
                {
                    Assert.True(actionBounds.Top >= tabBounds.Bottom,
                        $"Wrapped inspector actions overlap the tabs at {width}x{height} ({(deadLetter ? "DLQ" : "Active")}).");
                }
            }
        }
        finally
        {
            window.Close();
            Wait(dispatcher, () => !window.IsVisible);
            Complete(dispatcher, workspace.DisposeAsync().AsTask());
        }
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        yield return root;
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            foreach (DependencyObject descendant in Descendants(VisualTreeHelper.GetChild(root, index)))
            {
                yield return descendant;
            }
        }
    }

    private static void Toggle(IToggleProvider provider) => provider.Toggle();

    private static void CaptureInspectorActionLayoutIfEnabled(Window window, string name)
    {
        VisualBaseline.AssertMatches(window, "replay-actions-" + name);
        string? directory = Environment.GetEnvironmentVariable("SBW_INSPECTOR_ACTION_PROOF_DIR");
        if (string.IsNullOrWhiteSpace(directory)) return;

        var content = (FrameworkElement)window.Content;
        content.UpdateLayout();
        WpfScreenshot.SaveWindowContent(window, Path.Combine(directory, name + ".png"),
            (int)Math.Ceiling(content.ActualWidth), (int)Math.Ceiling(content.ActualHeight), minimumBytes: 1000);
    }

    private static void OnSta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() => { try { action(); } catch (Exception ex) { failure = ex; } }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(30)), "Replay render proof exceeded 30 seconds.");
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private static void Complete(Dispatcher dispatcher, Task task)
    {
        Wait(dispatcher, () => task.IsCompleted);
        task.GetAwaiter().GetResult();
    }

    private static void Wait(Dispatcher dispatcher, Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline) throw new TimeoutException("Replay UI did not reach the expected state.");
            var frame = new DispatcherFrame();
            dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() => frame.Continue = false));
            Dispatcher.PushFrame(frame);
            Thread.Sleep(5);
        }
    }

    private static void Invoke(Button button) => ((IInvokeProvider)UIElementAutomationPeer.CreatePeerForElement(button)!
        .GetPattern(PatternInterface.Invoke)).Invoke();

    private static void ConfirmReview(Dispatcher dispatcher, InvestigationWindow owner, Button replay,
        Action<ReplayReviewWindow>? inspect = null)
    {
        ReplayReviewWindow? review = null;
        bool handled = false;
        Exception? failure = null;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(20) };
        timer.Tick += (_, _) =>
        {
            review = owner.OwnedWindows.OfType<ReplayReviewWindow>().FirstOrDefault(candidate => candidate.IsVisible);
            if (review is null) return;
            try
            {
                inspect?.Invoke(review);
                var confirm = (Button)review.FindName("ReplayConfirmButton");
                Assert.True(confirm.IsEnabled);
                Invoke(confirm);
                handled = true;
                timer.Stop();
            }
            catch (Exception exception)
            {
                failure = exception;
                if (review.IsVisible) Invoke((Button)review.FindName("CancelButton"));
                handled = true;
                timer.Stop();
            }
        };
        timer.Start();
        try
        {
            Invoke(replay);
            Wait(dispatcher, () => handled);
            if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
        }
        finally { timer.Stop(); }
    }

    private static void Capture(Window window, string name)
    {
        VisualBaseline.AssertMatches(window, "replay-render-" + name);
        window.UpdateLayout();
        if (window.FindName("ReplayButton") is FrameworkElement replay)
        {
            var bounds = replay.TransformToAncestor(window).TransformBounds(new Rect(replay.RenderSize));
            Assert.True(bounds.Width > 0 && bounds.Height > 0 && bounds.Left >= 0 && bounds.Top >= 0
                && bounds.Right <= window.ActualWidth && bounds.Bottom <= window.ActualHeight, $"Replay action clipped: {bounds}");
        }
        DirectoryInfo root = FindRepositoryRoot();
        string directory = Path.Combine(root.FullName, "artifacts", "investigation-ui");
        Directory.CreateDirectory(directory);
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(window.ActualWidth), (int)Math.Ceiling(window.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(window);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var output = File.Create(Path.Combine(directory, name + ".png"));
        encoder.Save(output);
    }

    private static DirectoryInfo FindRepositoryRoot()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null
            && !Directory.Exists(Path.Combine(root.FullName, ".git"))
            && !File.Exists(Path.Combine(root.FullName, ".git")))
        {
            root = root.Parent;
        }

        return root ?? throw new DirectoryNotFoundException("The repository root was not found for investigation render output.");
    }

    private sealed class Store : IWorkspacePreferencesStore
    {
        private WorkspacePreferences value = new()
        {
            Profiles = [new("render", ConnectionProfileDefaults.LocalEmulator with { Name = "Replay render" })],
            SelectedProfileId = "render", CloseToTray = false, WasConnected = false
        };
        public Task<PreferencesLoadResult> LoadAsync(CancellationToken cancellationToken) => Task.FromResult(new PreferencesLoadResult(value));
        public Task SaveAsync(WorkspacePreferences preferences, CancellationToken cancellationToken) { value = preferences; return Task.CompletedTask; }
    }

    private sealed class Sender : IReplayCopySender
    {
        public List<ServiceBusMessage> Sends { get; } = [];
        public Func<Task> Send { get; set; } = () => Task.CompletedTask;
        public Task SendAsync(EntityAddress destination, ServiceBusMessage message, CancellationToken cancellationToken)
        { Sends.Add(message); return Send(); }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class Factory : IServiceBusClientFactory
    {
        public ServiceBusAdministrationClient AdministrationClient => throw new InvalidOperationException();
        public ServiceBusClient RuntimeClient => throw new InvalidOperationException();
        public Task ConnectAsync(ConnectionProfile profile, CancellationToken cancellationToken) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class Browser(bool subscription = false) : IInvestigationEntityBrowser
    {
        public Task<EntityDiscoverySnapshot> DiscoverAsync(CancellationToken cancellationToken)
        {
            var observations = new List<EntityObservation>();
            if (subscription) observations.Add(Observation(EntityKind.Topic, "order-events", null));
            observations.Add(Observation(subscription ? EntityKind.Subscription : EntityKind.Queue,
                "orders-with-a-long-operational-queue-name-for-investigation", subscription ? "order-events" : null));
            return Task.FromResult(new EntityDiscoverySnapshot(observations, BaselineClock.Instance.GetUtcNow(), true, []));
        }

        private static EntityObservation Observation(EntityKind kind, string name, string? topic) => new(
            new ServiceBusEntityNode(kind, name, topic, new EntityRuntimeCounts(2, 2, 0, 4),
                new EntityMetadata(name, "Active", null, null, null, null, TimeSpan.MaxValue, null, null)),
            new(new(2, CountAvailability.Known), new(2, CountAvailability.Known), new(0, CountAvailability.Known)));
    }

    private sealed class Messages : IServiceBusMessageService
    {
        public Task<IReadOnlyList<ExplorerMessage>> PeekMessagesAsync(EntityAddress address, MessageBucket bucket, int take,
            long? fromSequenceNumber, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<ExplorerMessage>>(
            Enumerable.Range(1, 2).Where(sequence => fromSequenceNumber is null || sequence >= fromSequenceNumber).Take(take)
                .Select(sequence => new ExplorerMessage("checkout-original-with-long-message-id-for-order-correlation-" + sequence,
                    sequence, "{\"order\":80341}", 15, BaselineClock.Instance.GetUtcNow(), null, 1, "application/json", "checkout-80341",
                    null, "Order submitted", new Dictionary<string, object?>(), new Dictionary<string, object?>())
                    { RawBody = BinaryData.FromString("{\"order\":80341}") }).ToArray());
        public Task SendMessageAsync(SendMessageCommand command, CancellationToken cancellationToken) => throw new InvalidOperationException();
    }
}
