using Cis.Reactive;

namespace Cis.Todo;

/// <summary>
/// Writes a store to its file a moment after it last changed (typing a title writes once, after the typing), and at
/// once when disposed. A write that fails (a full disk, a folder made read-only) is reported and tried again with the
/// next change or the final write; the app goes on.
/// </summary>
public sealed class Saver : IDisposable
{
    private readonly TodoStorage _storage;
    private readonly TimeSpan _delay;
    private readonly Func<TimeSpan, Action, IDisposable> _schedule;
    private readonly Effect _watch;
    private byte[]? _pending;
    private IDisposable? _timer;
    private bool _started;

    /// <param name="schedule">Runs an action once after a delay, on this thread, and cancels it when disposed: the UI
    /// thread's <c>Dispatcher.PostDelayed</c> in the app, a clock the test moves in tests.</param>
    public Saver(TodoStore store, TodoStorage storage, TimeSpan delay, Func<TimeSpan, Action, IDisposable> schedule)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(storage);
        ArgumentNullException.ThrowIfNull(schedule);
        _storage = storage;
        _delay = delay;
        _schedule = schedule;
        // Serializing reads every signal the file holds, so any change to them runs this again.
        _watch = new Effect(() =>
        {
            var content = TodoStorage.Serialize(store);
            // The first run sees what was loaded: nothing to write yet.
            if (!_started)
            {
                _started = true;
                return;
            }
            _pending = content;
            _timer?.Dispose();
            _timer = _schedule(_delay, Flush);
        });
    }

    /// <summary>Whether a change is waiting to be written.</summary>
    public bool HasPending => _pending is not null;

    /// <summary>Writes what changed now, if anything did.</summary>
    public void Flush()
    {
        _timer?.Dispose();
        _timer = null;
        if (_pending is not { } content) return;
        try
        {
            _storage.Write(content);
            _pending = null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"Couldn't save to {_storage.Path}: {e.Message}");
        }
    }

    public void Dispose()
    {
        _watch.Dispose();
        Flush();
    }
}
