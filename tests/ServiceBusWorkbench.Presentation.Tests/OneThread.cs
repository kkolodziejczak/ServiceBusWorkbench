using System.Collections.Concurrent;

namespace ServiceBusWorkbench.Presentation.Tests;

/// <summary>
/// Runs async work on one thread that handles posted continuations in order, as the window's UI thread does. Without it,
/// <see cref="Progress{T}"/> reports and continuations run on pool threads at the same time, which the app never does.
/// </summary>
internal static class OneThread
{
    public static Task RunAsync(Func<Task> work)
    {
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            var queue = new Queue();
            SynchronizationContext.SetSynchronizationContext(queue);
            Task task;
            try { task = work(); }
            catch (Exception exception) { finished.SetException(exception); return; }
            task.ContinueWith(_ => queue.Complete(), TaskScheduler.Default);
            queue.RunUntilComplete();
            if (task.Exception is { } failure) finished.SetException(failure.InnerExceptions);
            else if (task.IsCanceled) finished.SetCanceled();
            else finished.SetResult();
        }) { IsBackground = true, Name = "Test UI thread" };
        thread.Start();
        return finished.Task;
    }

    private sealed class Queue : SynchronizationContext
    {
        private readonly BlockingCollection<(SendOrPostCallback Callback, object? State)> work = [];

        // Work posted after the test ended, such as a background wait's continuation, is dropped like on a closed window.
        public override void Post(SendOrPostCallback callback, object? state)
        {
            try { work.Add((callback, state)); }
            catch (InvalidOperationException) { }
        }

        public override void Send(SendOrPostCallback callback, object? state) => throw new NotSupportedException();

        public void Complete() => work.CompleteAdding();

        public void RunUntilComplete()
        {
            foreach (var (callback, state) in work.GetConsumingEnumerable()) callback(state);
        }
    }
}
