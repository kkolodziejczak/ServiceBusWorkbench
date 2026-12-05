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
/// <remarks>
/// Ownership is an exclusive lock on <c>&lt;store file&gt;.lock</c> next to the store, held for the instance's lifetime.
/// The file system resolves every spelling of the folder (junction, subst drive, short name, UNC path) to one file and
/// the lock spans Windows sessions, which a name derived from the path string does not (DEC-084).
/// </remarks>
public sealed class SingleInstance : IDisposable
{
    private const int AnyProcess = -1;
    private const int SharingViolation = unchecked((int)0x80070020);
    private const int LockViolation = unchecked((int)0x80070021);
    private readonly IReadOnlyList<StoreLock> locks;

    private SingleInstance(IReadOnlyList<StoreLock> locks) => this.locks = locks;

    /// <summary>The activation name every launch derives from the store path; the same for every spelling of one path string.</summary>
    public static string NameFor(string storePath)
    {
        byte[] path = Encoding.UTF8.GetBytes(Path.GetFullPath(storePath).ToUpperInvariant());
        return @"Local\ServiceBusWorkbench-" + Convert.ToHexString(SHA256.HashData(path));
    }

    /// <inheritdoc cref="Acquire(IReadOnlyList{string}, Action)"/>
    public static SingleInstance? Acquire(string storePath, Action activate) => Acquire([storePath], activate);

    /// <summary>
    /// Takes every store file this launch may read, write or move, or, when another instance has one of them, asks that
    /// instance to come to the front, lets go of the ones already taken and returns <c>null</c>. <paramref name="activate"/>
    /// runs on a pool thread each time a later launch on any of the files asks. Call it before any of them is used.
    /// </summary>
    /// <exception cref="IOException">A store's folder or lock file cannot be opened for a reason other than a running instance.</exception>
    /// <exception cref="UnauthorizedAccessException">A store's folder or lock file is not accessible.</exception>
    public static SingleInstance? Acquire(IReadOnlyList<string> storePaths, Action activate)
    {
        var locks = new List<StoreLock>();
        try
        {
            foreach (string storePath in storePaths)
            {
                StoreLock? storeLock = StoreLock.TryTake(Path.GetFullPath(storePath), activate);
                if (storeLock is null)
                {
                    locks.ForEach(taken => taken.Dispose());
                    return null;
                }
                locks.Add(storeLock);
            }
        }
        catch
        {
            locks.ForEach(taken => taken.Dispose());
            throw;
        }
        return new SingleInstance(locks);
    }

    public void Dispose()
    {
        foreach (StoreLock storeLock in locks) storeLock.Dispose();
    }

    /// <summary>The lock on one store file and the event later launches on that file signal.</summary>
    private sealed class StoreLock : IDisposable
    {
        private readonly FileStream ownership;
        private readonly EventWaitHandle? activation;
        private readonly RegisteredWaitHandle? listening;

        private StoreLock(FileStream ownership, EventWaitHandle? activation, Action activate)
        {
            this.ownership = ownership;
            this.activation = activation;
            if (activation is not null)
                listening = ThreadPool.RegisterWaitForSingleObject(activation, (_, _) => activate(), null, Timeout.Infinite, executeOnlyOnce: false);
        }

        /// <summary>Returns the held lock, or, when another instance holds it, signals that instance and returns <c>null</c>.</summary>
        public static StoreLock? TryTake(string fullPath, Action activate)
        {
            // Opened before the lock, so a later launch's signal finds the event this instance listens on.
            EventWaitHandle? activation = OpenActivation(fullPath);
            try
            {
                FileStream? ownership = TryLock(fullPath + ".lock");
                if (ownership is not null) return new StoreLock(ownership, activation, activate);
            }
            catch
            {
                activation?.Dispose();
                throw;
            }

            AllowSetForegroundWindow(AnyProcess); // Windows only lets the running instance take the front with this launch's consent.
            activation?.Set();
            activation?.Dispose();
            return null;
        }

        /// <summary>
        /// Bringing the running window to the front is a convenience: the event is local to the Windows session and keyed
        /// by the path string, so it may miss the owner, and a failure to open it does not stop the launch.
        /// </summary>
        private static EventWaitHandle? OpenActivation(string storePath)
        {
            try
            {
                // A signal sent before the running instance listens stays set until it does.
                return new EventWaitHandle(false, EventResetMode.AutoReset, NameFor(storePath) + "-activate");
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or WaitHandleCannotBeOpenedException)
            {
                return null;
            }
        }

        /// <summary>How long a launch keeps trying a lock file someone else has open: a virus scanner or backup may open it
        /// briefly, and only an instance holds it longer.</summary>
        private static readonly TimeSpan LockPatience = TimeSpan.FromSeconds(1);

        /// <summary>Returns the held lock, or <c>null</c> when another instance holds it.</summary>
        private static FileStream? TryLock(string lockPath)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(lockPath)!);
            var waited = System.Diagnostics.Stopwatch.StartNew();
            while (true)
            {
                try
                {
                    // Never deleted: deleting on close would make a racing launch see "access denied" instead of a holder.
                    return new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                }
                catch (IOException exception) when (exception.HResult is SharingViolation or LockViolation)
                {
                    if (waited.Elapsed >= LockPatience) return null;
                    Thread.Sleep(100);
                }
            }
        }

        public void Dispose()
        {
            listening?.Unregister(null);
            activation?.Dispose();
            ownership.Dispose();
        }
    }

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int processId);
}
