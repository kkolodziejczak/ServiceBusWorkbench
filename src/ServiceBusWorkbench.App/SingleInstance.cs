using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace ServiceBusWorkbench.App;

/// <summary>
/// Keeps one app instance per profile store. Each instance saves its whole preferences snapshot, so a second instance
/// on the same store would overwrite the replay history the first one recorded. A second launch therefore asks the
/// running instance to come to the front and does not start; a launch on another store starts on its own.
/// </summary>
/// <remarks>
/// Ownership is an exclusive lock on <c>&lt;store file&gt;.lock</c> next to the store, held for the instance's lifetime.
/// The file system resolves every spelling of the folder (junction, subst drive, short name, UNC path) to one file and
/// the lock spans Windows sessions, which a name derived from the path string does not (DEC-084). For the same reason,
/// two store paths of one launch whose lock files are one file count as one lock, compared by file identity.
/// </remarks>
public sealed class SingleInstance : IDisposable
{
    private const int AnyProcess = -1;
    private const int SharingViolation = unchecked((int)0x80070020);
    private const int LockViolation = unchecked((int)0x80070021);
    private readonly IReadOnlyList<StoreLock> locks;
    private readonly IReadOnlyList<string> storePaths;

    private SingleInstance(IReadOnlyList<StoreLock> locks, IReadOnlyList<string> storePaths)
    {
        this.locks = locks;
        this.storePaths = storePaths;
    }

    /// <summary>Whether <paramref name="storePath"/> is one of the store files this instance was acquired for, as spelled then.</summary>
    public bool Holds(string storePath) =>
        storePaths.Contains(Path.GetFullPath(storePath), StringComparer.OrdinalIgnoreCase);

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
        string[] fullPaths = storePaths.Select(Path.GetFullPath).ToArray();
        var locks = new List<StoreLock>();
        try
        {
            foreach (string storePath in fullPaths)
            {
                // Another spelling of a lock file this launch holds, such as a junction: opening it again would wait on itself.
                if (locks.Any(taken => taken.Owns(storePath))) continue;
                StoreLock? storeLock = StoreLock.TryTake(storePath, activate);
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
        return new SingleInstance(locks, fullPaths);
    }

    public void Dispose()
    {
        foreach (StoreLock storeLock in locks) storeLock.Dispose();
    }

    /// <summary>The lock on one store file and the event later launches on that file signal.</summary>
    private sealed class StoreLock : IDisposable
    {
        private readonly FileStream ownership;
        /// <summary>Unknown when the file system cannot report it; another spelling of the file then counts as another lock.</summary>
        private readonly FileIdentity? identity;
        private readonly EventWaitHandle? activation;
        private readonly RegisteredWaitHandle? listening;

        private StoreLock(FileStream ownership, EventWaitHandle? activation, Action activate)
        {
            this.ownership = ownership;
            identity = FileIdentity.Of(ownership.SafeFileHandle);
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

        /// <summary>Whether the lock file of <paramref name="storePath"/> is the file this lock holds, however it is spelled.</summary>
        public bool Owns(string storePath) => identity is not null && FileIdentity.Of(storePath + ".lock") == identity;

        public void Dispose()
        {
            listening?.Unregister(null);
            activation?.Dispose();
            ownership.Dispose();
        }
    }

    /// <summary>The volume and file ID that name one file whatever path reaches it.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct FileIdentity(ulong Volume, ulong IdLow, ulong IdHigh)
    {
        private const int FileIdInfo = 18;

        /// <summary>The identity of the file at <paramref name="path"/>, or <c>null</c> when it cannot be opened or read.</summary>
        /// <remarks>Opened without read or write access, which no sharing mode refuses, so a held lock file can be compared.</remarks>
        public static FileIdentity? Of(string path)
        {
            using SafeFileHandle file = CreateFileW(path, 0, FileShare.ReadWrite | FileShare.Delete, IntPtr.Zero, FileMode.Open, 0, IntPtr.Zero);
            return file.IsInvalid ? null : Of(file);
        }

        public static FileIdentity? Of(SafeFileHandle file) =>
            GetFileInformationByHandleEx(file, FileIdInfo, out FileIdentity identity, Marshal.SizeOf<FileIdentity>()) ? identity : null;
    }

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int processId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, FileShare share, IntPtr security, FileMode mode, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int infoClass, out FileIdentity info, int size);
}
