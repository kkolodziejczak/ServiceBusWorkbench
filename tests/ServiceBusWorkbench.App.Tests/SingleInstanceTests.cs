using System.Diagnostics;
using System.IO;

namespace ServiceBusWorkbench.App.Tests;

/// <summary>
/// One app instance per profile store: a second launch on the same store hands over to the running instance, which
/// comes to the front, while a launch on another store starts on its own.
/// </summary>
public sealed class SingleInstanceTests
{
    private static string NewStoreDirectory() => Path.Combine(Path.GetTempPath(), "sbw-single-" + Guid.NewGuid().ToString("N"));

    private static string NewStorePath() => Path.Combine(NewStoreDirectory(), "preferences.dat");

    [Fact]
    public void Every_spelling_of_one_store_path_names_the_same_instance_and_other_paths_do_not()
    {
        string store = NewStorePath();
        string relative = Path.GetRelativePath(Environment.CurrentDirectory, store);

        Assert.Equal(SingleInstance.NameFor(store), SingleInstance.NameFor(store.ToUpperInvariant()));
        Assert.Equal(SingleInstance.NameFor(store), SingleInstance.NameFor(relative));
        Assert.NotEqual(SingleInstance.NameFor(store), SingleInstance.NameFor(NewStorePath()));
    }

    [Fact]
    public void A_second_launch_on_the_same_store_brings_the_first_to_the_front_and_does_not_start()
    {
        string store = NewStorePath();
        using var activated = new ManualResetEventSlim();
        using var first = SingleInstance.Acquire(store, activated.Set);

        var second = SingleInstance.Acquire(store, () => { });

        Assert.NotNull(first);
        Assert.Null(second);
        Assert.True(activated.Wait(TimeSpan.FromSeconds(10)), "The running instance was not asked to come to the front.");
    }

    [Fact]
    public void A_launch_on_another_store_starts_and_the_store_is_free_again_once_its_instance_ends()
    {
        string store = NewStorePath();
        var first = SingleInstance.Acquire(store, () => { });
        using var other = SingleInstance.Acquire(NewStorePath(), () => { });

        Assert.NotNull(first);
        Assert.NotNull(other);
        first!.Dispose();
        using var next = SingleInstance.Acquire(store, () => { });
        Assert.NotNull(next);
    }

    [Fact]
    public void A_launch_through_another_spelling_of_the_store_folder_does_not_start_until_the_first_instance_ends()
    {
        string directory = NewStoreDirectory();
        Directory.CreateDirectory(directory);
        string alias = CreateJunction(directory);
        var first = SingleInstance.Acquire(Path.Combine(directory, "preferences.dat"), () => { });

        var second = SingleInstance.Acquire(Path.Combine(alias, "preferences.dat"), () => { });

        Assert.NotNull(first);
        Assert.Null(second);
        first!.Dispose();
        using var next = SingleInstance.Acquire(Path.Combine(alias, "preferences.dat"), () => { });
        Assert.NotNull(next);
    }

    [Fact]
    public void A_launch_that_also_needs_a_store_a_running_instance_holds_brings_it_to_the_front_and_keeps_nothing()
    {
        string current = NewStorePath();
        string former = NewStorePath();
        using var activated = new ManualResetEventSlim();
        using var running = SingleInstance.Acquire(former, activated.Set);

        var launch = SingleInstance.Acquire([current, former], () => { });

        Assert.NotNull(running);
        Assert.Null(launch);
        Assert.True(activated.Wait(TimeSpan.FromSeconds(10)), "The instance on the former store was not asked to come to the front.");
        using var onCurrent = SingleInstance.Acquire(current, () => { });
        Assert.NotNull(onCurrent);
    }

    [Fact]
    public void An_instance_holding_two_stores_answers_a_launch_on_either_and_frees_both_when_it_ends()
    {
        string current = NewStorePath();
        string former = NewStorePath();
        using var activated = new ManualResetEventSlim();
        var running = SingleInstance.Acquire([current, former], activated.Set);

        var onFormer = SingleInstance.Acquire(former, () => { });

        Assert.NotNull(running);
        Assert.Null(onFormer);
        Assert.True(activated.Wait(TimeSpan.FromSeconds(10)), "The instance was not asked to come to the front.");
        running!.Dispose();
        using var next = SingleInstance.Acquire([current, former], () => { });
        Assert.NotNull(next);
    }

    [Fact]
    public async Task A_lock_file_another_program_opens_briefly_does_not_stop_the_launch()
    {
        string store = NewStorePath();
        Directory.CreateDirectory(Path.GetDirectoryName(store)!);
        // A second handle in this process meets the same sharing violation as a virus scanner's or backup's.
        var scanner = new FileStream(store + ".lock", FileMode.OpenOrCreate, FileAccess.Read, FileShare.None);
        // Its own thread, so a busy thread pool cannot hold the handle past the launch's patience.
        var released = new TaskCompletionSource();
        new Thread(() => { Thread.Sleep(300); scanner.Dispose(); released.SetResult(); }) { IsBackground = true }.Start();

        using var instance = SingleInstance.Acquire(store, () => { });

        await released.Task;
        Assert.NotNull(instance);
    }

    [Fact]
    public void A_lock_file_held_for_longer_than_a_moment_counts_as_a_running_instance()
    {
        string store = NewStorePath();
        Directory.CreateDirectory(Path.GetDirectoryName(store)!);
        using var holder = new FileStream(store + ".lock", FileMode.OpenOrCreate, FileAccess.Read, FileShare.None);

        var instance = SingleInstance.Acquire(store, () => { });

        Assert.Null(instance);
    }

    [Fact]
    public void A_store_whose_folder_cannot_be_opened_is_reported_instead_of_taken_for_a_running_instance()
    {
        string blocker = NewStorePath();
        Directory.CreateDirectory(Path.GetDirectoryName(blocker)!);
        File.WriteAllText(blocker, "a file where the store folder should be");

        Assert.ThrowsAny<IOException>(() => SingleInstance.Acquire(Path.Combine(blocker, "preferences.dat"), () => { }));
    }

    /// <summary>A directory junction needs no elevation, unlike a symbolic link.</summary>
    private static string CreateJunction(string target) => CreateJunction(target, target + "-alias");

    internal static string CreateJunction(string target, string alias)
    {
        using var mklink = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{alias}\" \"{target}\"")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        })!;
        string output = mklink.StandardOutput.ReadToEnd() + mklink.StandardError.ReadToEnd();
        Assert.True(mklink.WaitForExit(10_000), "mklink /J did not finish.");
        if (mklink.ExitCode == 0) return alias;

        // xUnit 2 cannot skip at run time; a symbolic link is the other spelling when junctions are unavailable.
        try { Directory.CreateSymbolicLink(alias, target); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Assert.Fail($"Neither a junction ({output.Trim()}) nor a symbolic link ({exception.Message}) could be created, so a second spelling of one folder cannot be tested here.");
        }
        return alias;
    }
}
