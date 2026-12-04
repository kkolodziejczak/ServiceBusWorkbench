using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace ServiceBusWorkbench.App;

/// <summary>
/// Keeps one app instance per profile store. Each instance saves its whole preferences snapshot, so a second instance
/// on the same store would overwrite the replay history the first one recorded. A second launch therefore asks the
/// running instance to come to the front and does not start; a launch on another store starts on its own.
/// </summary>
public sealed class SingleInstance : IDisposable
{
    private const int AnyProcess = -1;
    private readonly Mutex ownership;
    private readonly EventWaitHandle activation;
    private readonly RegisteredWaitHandle listening;

    private SingleInstance(Mutex ownership, EventWaitHandle activation, Action activate)
    {
        this.ownership = ownership;
        this.activation = activation;
        listening = ThreadPool.RegisterWaitForSingleObject(activation, (_, _) => activate(), null, Timeout.Infinite, executeOnlyOnce: false);
    }

    /// <summary>The name every launch derives from the store path; the same for every spelling of one path.</summary>
    public static string NameFor(string storePath)
    {
        byte[] path = Encoding.UTF8.GetBytes(Path.GetFullPath(storePath).ToUpperInvariant());
        return @"Local\ServiceBusWorkbench-" + Convert.ToHexString(SHA256.HashData(path));
    }

    /// <summary>
    /// Takes the store for this launch, or, when another instance has it, asks that instance to come to the front and
    /// returns <c>null</c>. <paramref name="activate"/> runs on a pool thread each time a later launch asks.
    /// </summary>
    public static SingleInstance? Acquire(string storePath, Action activate)
    {
        string name = NameFor(storePath);
        // A signal sent before the running instance listens stays set until it does.
        var activation = new EventWaitHandle(false, EventResetMode.AutoReset, name + "-activate");
        var ownership = new Mutex(false, name, out bool createdNew);
        if (createdNew) return new SingleInstance(ownership, activation, activate);
        ownership.Dispose();
        AllowSetForegroundWindow(AnyProcess); // Windows only lets the running instance take the front with this launch's consent.
        activation.Set();
        activation.Dispose();
        return null;
    }

    public void Dispose()
    {
        listening.Unregister(null);
        activation.Dispose();
        ownership.Dispose();
    }

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int processId);
}
