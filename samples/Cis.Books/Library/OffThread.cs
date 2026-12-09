using Cis.Threading;

namespace Cis.Books.Library;

/// <summary>Work done off the UI thread whose result is applied on it.</summary>
internal static class OffThread
{
    /// <summary>
    /// Once <paramref name="work"/> (already started, off the UI thread) is done, runs <paramref name="apply"/> with its
    /// result on the UI thread, in a callback posted to <paramref name="dispatcher"/>. The task returned completes inside
    /// that callback (with what <paramref name="apply"/> gives, or with the failure of either), so it is always the UI
    /// thread that sees it complete: code awaiting it there carries on right away, and a test pumping the dispatcher sees
    /// it done as soon as the callback has run. Once the dispatcher has shut down (the app ended), the task never
    /// completes, though the work itself does.
    /// </summary>
    public static Task<T> Complete<TResult, T>(Dispatcher dispatcher, Task<TResult> work, Func<TResult, T> apply)
    {
        ArgumentNullException.ThrowIfNull(dispatcher);
        ArgumentNullException.ThrowIfNull(work);
        ArgumentNullException.ThrowIfNull(apply);
        // Continuations of the task run where it completes: in the posted callback, on the UI thread.
        var done = new TaskCompletionSource<T>();
        _ = work.ContinueWith(finished => dispatcher.Post(() =>
        {
            try
            {
                done.SetResult(apply(finished.GetAwaiter().GetResult()));
            }
            catch (Exception ex)
            {
                done.SetException(ex);
            }
        }), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        return done.Task;
    }

    /// <summary>As the other overload, with the work's result as it is.</summary>
    public static Task<TResult> Complete<TResult>(Dispatcher dispatcher, Task<TResult> work) => Complete(dispatcher, work, static result => result);

    /// <summary>
    /// Lets a task nobody waits on fail loudly: a failure it doesn't handle itself is a bug, so it is thrown on the UI
    /// thread, where the app's failures go. Returns the task.
    /// </summary>
    public static T Observe<T>(Dispatcher dispatcher, T task)
        where T : Task
    {
        ArgumentNullException.ThrowIfNull(dispatcher);
        ArgumentNullException.ThrowIfNull(task);
        _ = task.ContinueWith(failed => dispatcher.Post(() => failed.GetAwaiter().GetResult()), CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        return task;
    }

    /// <summary>As the other overloads, for work without a result.</summary>
    public static Task Complete(Dispatcher dispatcher, Task work)
    {
        ArgumentNullException.ThrowIfNull(work);
        return Complete(dispatcher, Done(work));

        static async Task<bool> Done(Task work)
        {
            await work.ConfigureAwait(false);
            return true;
        }
    }
}
