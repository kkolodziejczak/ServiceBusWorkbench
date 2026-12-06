using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Shapes;
using ServiceBusWorkbench.Core.Investigation;
using ServiceBusWorkbench.Presentation.Investigation;

namespace ServiceBusWorkbench.App.Investigation;

public partial class InvestigationWindow
{
    private void UpdateReplaySurface()
    {
        if (!ready) return;
        UpdateDeleteSurface();
        var replay = actions.Replay;
        ReplayButton.Visibility = replay.IsVisible ? Visibility.Visible : Visibility.Collapsed;
        var content = new StackPanel { Orientation = Orientation.Horizontal };
        var foreground = new Binding("Foreground") { RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(Button), 1) };
        Shape icon;
        if (replay.IsStop)
        {
            // The same filled square as the search Stop button (Replay 73).
            icon = new Rectangle { Width = 12, Height = 12, Margin = new Thickness(0, 0, 7, 0), VerticalAlignment = VerticalAlignment.Center };
            icon.SetBinding(Shape.FillProperty, foreground);
        }
        else
        {
            icon = new Path { Data = Geometry.Parse("M3,1 L15,8 L3,15 Z"), Width = 16, Height = 16,
                Stretch = Stretch.Uniform, StrokeThickness = 1.5, StrokeLineJoin = PenLineJoin.Round,
                StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
                Margin = new Thickness(0, 0, 7, 0), VerticalAlignment = VerticalAlignment.Center };
            icon.SetBinding(Shape.StrokeProperty, foreground);
        }
        content.Children.Add(icon);
        content.Children.Add(new TextBlock { Text = replay.Label, VerticalAlignment = VerticalAlignment.Center });
        ReplayButton.Content = content;
        ReplayButton.Style = (Style)FindResource(replay.IsStop ? typeof(Button) : "PrimaryButton");
        UpdateInspectorToolbar(workspace.Inspector.Current is not null);
        AutomationProperties.SetName(ReplayButton, replay.Label);
        ReplayButton.IsEnabled = replay.IsEnabled;
        ReplayButton.ToolTip = replay.IsStop
            ? "Stop after the message being sent. The rest stay unsent."
            : replay.ToolTip ?? "Send a new active copy. The original DLQ message remains until separately deleted.";
        EditError.Text = replay.Problem ?? "";
        EditError.Visibility = replay.IsVisible && replay.Problem is not null ? Visibility.Visible : Visibility.Collapsed;
        ReplayActions.Visibility = replay.ShowsActions ? Visibility.Visible : Visibility.Collapsed;
        NextReplayIdText.Text = "Review the exact outgoing message ID before sending.";
        NextReplayIdText.ToolTip = NextReplayIdText.Text;
        DiscardButton.IsEnabled = !actions.IsReplayPending;
    }

    // While a batch sends, Stop replay stays even without a message; the other toolbar actions need one (Replay 74).
    private void UpdateInspectorToolbar(bool hasMessage)
    {
        static Visibility Shown(bool shown) => shown ? Visibility.Visible : Visibility.Collapsed;
        bool stopping = actions.Replay.IsStop;
        // Hidden keeps its space, so Stop replay stays where it was when the message goes.
        InspectorHeading.Visibility = !hasMessage && stopping ? Visibility.Hidden : Shown(hasMessage);
        InspectorTabs.Visibility = Shown(hasMessage || stopping);
        InspectorTabChoices.Visibility = Shown(hasMessage);
        // Create template is one of the two ways into the Workbench, which releases hide.
        SaveInspectedTemplateButton.Visibility = Shown(hasMessage && WorkspaceTabs.Visibility == Visibility.Visible);
    }

    private async void Replay_Click(object sender, RoutedEventArgs e) => await actions.ReplayAsync();

    IReadOnlyList<string>? IMessageActionsHost.ReviewReplays(IReadOnlyList<PreparedReplay> candidates)
    {
        var review = new ReplayReviewWindow(workspace.SelectedProfile, candidates, workspace.ReplayIdsInUse) { Owner = this };
        return review.ShowDialog() == true ? review.ReviewedIds : null;
    }

    bool IMessageActionsHost.IsClosing => closing;

    bool IMessageActionsHost.IsClosePending => closePending;

    void IMessageActionsHost.ShowReplayHistory() => ShowReplayHistory();
}
