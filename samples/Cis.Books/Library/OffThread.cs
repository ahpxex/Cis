using Cis.Threading;

namespace Cis.Books.Library;

/// <summary>Work done off the UI thread whose result is applied on it.</summary>
internal static class OffThread
{
    /// <summary>
    /// Runs <paramref name="work"/> on a pool thread, then <paramref name="apply"/> with its result on the UI thread, in
    /// a callback posted to <paramref name="dispatcher"/>. The task returned completes inside that callback (with what
    /// <paramref name="apply"/> gives, or with the failure of either), so it is always the UI thread that sees it
    /// complete: code awaiting it there carries on right away, and a test pumping the dispatcher sees it done as soon
    /// as the callback has run. Once the dispatcher has shut down (the app ended), the task never completes.
    /// </summary>
    public static Task<T> Run<TResult, T>(Dispatcher dispatcher, Func<Task<TResult>> work, Func<TResult, T> apply)
    {
        ArgumentNullException.ThrowIfNull(dispatcher);
        ArgumentNullException.ThrowIfNull(work);
        ArgumentNullException.ThrowIfNull(apply);
        // Continuations of the task run where it completes: in the posted callback, on the UI thread.
        var done = new TaskCompletionSource<T>();
        _ = Start();
        return done.Task;

        async Task Start()
        {
            TResult result;
            try
            {
                result = await Task.Run(work).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                dispatcher.Post(() => done.SetException(ex));
                return;
            }
            dispatcher.Post(() =>
            {
                try
                {
                    done.SetResult(apply(result));
                }
                catch (Exception ex)
                {
                    done.SetException(ex);
                }
            });
        }
    }

    /// <summary>Runs <paramref name="work"/> on a pool thread; the task completes on the UI thread, as for the other overload.</summary>
    public static Task<TResult> Run<TResult>(Dispatcher dispatcher, Func<Task<TResult>> work) => Run(dispatcher, work, static result => result);
}
