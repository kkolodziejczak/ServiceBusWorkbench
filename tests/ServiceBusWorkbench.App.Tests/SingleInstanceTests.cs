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
    public void A_store_whose_folder_cannot_be_opened_is_reported_instead_of_taken_for_a_running_instance()
    {
        string blocker = NewStorePath();
        Directory.CreateDirectory(Path.GetDirectoryName(blocker)!);
        File.WriteAllText(blocker, "a file where the store folder should be");

        Assert.ThrowsAny<IOException>(() => SingleInstance.Acquire(Path.Combine(blocker, "preferences.dat"), () => { }));
    }

    /// <summary>A directory junction needs no elevation, unlike a symbolic link.</summary>
    private static string CreateJunction(string target)
    {
        string alias = target + "-alias";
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
