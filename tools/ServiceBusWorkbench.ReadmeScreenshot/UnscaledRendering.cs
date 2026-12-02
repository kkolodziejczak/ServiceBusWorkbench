using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace ServiceBusWorkbench.ReadmeScreenshot;

/// <summary>
/// Renders at 96 DPI whatever the display scaling is, so window frames and pixel snapping are the same on every
/// machine. Runs before WPF loads, which would otherwise make the process follow the scaling.
/// </summary>
internal static class UnscaledRendering
{
    private static readonly IntPtr DpiUnaware = -1;

#pragma warning disable CA2255 // The screenshot harness and the test assembly are the places for a process-wide setting.
    [ModuleInitializer]
#pragma warning restore CA2255
    internal static void IgnoreDisplayScaling()
    {
        if (!SetProcessDpiAwarenessContext(DpiUnaware))
            Console.Error.WriteLine($"Could not ignore the display scaling. Win32 error: {Marshal.GetLastPInvokeError()}.");
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetProcessDpiAwarenessContext(IntPtr awareness);
}
