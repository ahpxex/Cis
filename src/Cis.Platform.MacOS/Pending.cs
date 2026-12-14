using Cis.Threading;

namespace Cis.Platform.MacOS;

/// <summary>
/// A task the system answers on a thread of its own (a completion block): the answer is posted to the UI thread, where
/// the task completes, so the app's continuation runs there.
/// </summary>
internal sealed class Pending<T>(Dispatcher dispatcher)
{
    private readonly TaskCompletionSource<T> _source = new();

    public Task<T> Task => _source.Task;

    public void Complete(T value) => dispatcher.Post(() => _source.TrySetResult(value));

    public void Fail(Exception exception) => dispatcher.Post(() => _source.TrySetException(exception));
}
