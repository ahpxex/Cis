using Cis.Interop.Windows;

namespace Cis.Platform.Windows;

/// <summary>
/// A thread of the shell's own: work that asks the shell for pictures and associations runs on it one piece at a time,
/// off the UI thread, in a single-threaded apartment, as the shell's extensions (which draw thumbnails) want it.
/// </summary>
internal sealed class WinShellWorker : IDisposable
{
    private readonly System.Collections.Concurrent.BlockingCollection<Action> _work = [];

    public WinShellWorker()
    {
        var thread = new Thread(Work) { IsBackground = true, Name = "Cis shell" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }

    /// <summary>Runs <paramref name="work"/> after the work given before it; its task completes on the shell's thread, what waits on it elsewhere.</summary>
    public Task<T> Run<T>(Func<T> work)
    {
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            _work.Add(() =>
            {
                try
                {
                    done.SetResult(work());
                }
                catch (Exception ex)
                {
                    done.SetException(ex);
                }
            });
        }
        catch (InvalidOperationException)
        {
            // Ending with the run: nobody hears the answer.
            done.SetCanceled();
        }
        return done.Task;
    }

    /// <summary>Takes no more work; the thread ends once it has done what it was given.</summary>
    public void Dispose() => _work.CompleteAdding();

    private void Work()
    {
        var ole = Ole32.OleInitialize(0) >= 0;
        try
        {
            foreach (var work in _work.GetConsumingEnumerable()) work();
        }
        finally
        {
            if (ole) Ole32.OleUninitialize();
        }
    }
}
