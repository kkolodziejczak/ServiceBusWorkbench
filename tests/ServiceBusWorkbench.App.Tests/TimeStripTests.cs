using System.Runtime.ExceptionServices;
using System.Threading;
using System.Windows;
using ServiceBusWorkbench.App.Investigation;

namespace ServiceBusWorkbench.App.Tests;

/// <summary>Time windows 1 v5: the strip's handles under the axis are what the pointer grabs and what turns it into a resize arrow.</summary>
[Collection("WPF presentation")]
public sealed class TimeStripTests
{
    [Fact]
    public void Each_line_and_its_handle_below_the_axis_can_be_grabbed_and_nothing_else() => OnSta(() =>
    {
        var strip = new TimeStrip { Width = 400, HasWindow = true, StartFraction = 0.25, EndFraction = 0.75, StartLabel = "10:01", EndLabel = "10:50" };
        strip.Measure(new Size(400, double.PositiveInfinity));
        strip.Arrange(new Rect(0, 0, 400, strip.DesiredSize.Height));

        double handle = strip.Height - 30;
        Assert.Equal(TimeStripHandle.Start, strip.HandleAt(new Point(100, 10)));
        Assert.Equal(TimeStripHandle.Start, strip.HandleAt(new Point(104, handle)));
        Assert.Equal(TimeStripHandle.End, strip.HandleAt(new Point(297, handle)));
        Assert.Equal(TimeStripHandle.End, strip.HandleAt(new Point(300, strip.Height - 4)));
        Assert.Equal(TimeStripHandle.None, strip.HandleAt(new Point(200, 10)));
        Assert.Equal(TimeStripHandle.None, strip.HandleAt(new Point(120, handle)));

        strip.HasWindow = false;
        Assert.Equal(TimeStripHandle.None, strip.HandleAt(new Point(100, 10)));
    });

    private static void OnSta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() => { try { action(); } catch (Exception exception) { failure = exception; } }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(30)), "Time strip proof exceeded 30 seconds.");
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
    }
}
