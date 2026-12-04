using System.IO;

namespace ServiceBusWorkbench.App.Tests;

/// <summary>
/// One app instance per profile store: a second launch on the same store hands over to the running instance, which
/// comes to the front, while a launch on another store starts on its own.
/// </summary>
public sealed class SingleInstanceTests
{
    private static string NewStorePath() => Path.Combine(Path.GetTempPath(), "sbw-single-" + Guid.NewGuid().ToString("N"), "preferences.dat");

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
}
