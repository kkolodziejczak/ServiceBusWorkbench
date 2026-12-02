using System.Windows;
using ServiceBusWorkbench.ReadmeScreenshot;

namespace ServiceBusWorkbench.App.Tests.VisualBaselines;

internal static class UnclippedWindow
{
    /// <summary>
    /// Lets the window be as large as the largest size the tests use, even on a smaller desktop, to which Windows
    /// would otherwise shrink it. Call it before the window is shown; Windows still shrinks it while creating it, so
    /// set its size again afterwards.
    /// </summary>
    public static T MayExceedTheScreen<T>(this T window) where T : Window
    {
        NativeWindowSizeOverride? sizeOverride = null;
        window.SourceInitialized += (_, _) => sizeOverride = NativeWindowSizeOverride.Install(window, 1700, 1000);
        // Windows calls the override until the window is destroyed, so keep it alive until then.
        window.Closed += (_, _) => sizeOverride?.Dispose();
        return window;
    }
}
