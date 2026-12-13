using Cis.Reactive;
using Cis.Threading;

namespace Cis.Storage;

/// <summary>
/// Keeps a file in step with reactive state: once something <c>serialize</c> reads changes, the state is serialized
/// and written, at most <c>delay</c> later, with everything changed by then; and at once when flushed or disposed
/// (a window closing, the app quitting).
/// </summary>
/// <remarks>
/// <para>
/// Serializing reads the state, so it runs on the dispatcher's thread, but only when a write is due: a change (a key
/// typed into a title) only notes that one is, however much state there is. Writing (<see cref="AtomicFile"/>) runs off
/// that thread, one write at a time and in order, the last one standing for any still waiting; the UI never waits on
/// the disk except in <see cref="Flush"/>.
/// </para>
/// <para>
/// A write that fails with an I/O error (a full disk, a folder made read-only) is reported to <c>failed</c> on the
/// dispatcher's thread, for the app to tell the user, and the change stays unsaved: it is written with the next change,
/// or the flush. Any other exception is a bug, thrown on the dispatcher as the app's own code throws.
/// </para>
/// <para>
/// The state it starts with is taken to be the file's (it was just loaded from it, or the file doesn't exist yet and
/// nothing has happened): it isn't written until something changes.
/// </para>
/// </remarks>
public sealed class AutoSave : IDisposable
{
    private readonly Dispatcher _dispatcher;
    private readonly string _path;
    private readonly Func<byte[]> _serialize;
    private readonly Action<Exception> _failed;
    private readonly TimeSpan _delay;
    private readonly Reaction _watch;
    private readonly DispatcherTimer _timer;
    private readonly Action _take;
    private readonly Lock _lock = new();
    // Guarded by the lock: what is waiting to be written, whether the writer is at work, and a failure not yet told.
    private byte[]? _queued;
    private bool _writing;
    private Exception? _failure;
    private readonly ManualResetEventSlim _idle = new(true);
    private byte[]? _content;
    // On the dispatcher's thread: changed since the last serializing, or the last write of it failed.
    private bool _unsaved;
    private bool _disposed;

    /// <param name="dispatcher">The UI thread's: the state is read on it, the delay timed on its clock.</param>
    /// <param name="path">The file.</param>
    /// <param name="serialize">The file's content for the state as it is; what it reads is followed.</param>
    /// <param name="delay">How long after a change it is written, at most.</param>
    /// <param name="failed">Told, on the dispatcher's thread, of a write that failed with an I/O error.</param>
    public AutoSave(Dispatcher dispatcher, string path, Func<byte[]> serialize, TimeSpan delay, Action<Exception> failed)
    {
        ArgumentNullException.ThrowIfNull(dispatcher);
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentNullException.ThrowIfNull(serialize);
        ArgumentNullException.ThrowIfNull(failed);
        ArgumentOutOfRangeException.ThrowIfLessThan(delay, TimeSpan.Zero);
        dispatcher.VerifyAccess();
        _dispatcher = dispatcher;
        _path = path;
        _serialize = serialize;
        _failed = failed;
        _delay = delay;
        _timer = dispatcher.CreateTimer(Save);
        _take = Take;
        _watch = new Reaction(Changed);
        // Followed from the start, not written: the state as loaded.
        _watch.Run(_take);
        _content = null;
    }

    /// <summary>Where the file is.</summary>
    public string Path => _path;

    /// <summary>Whether a change hasn't reached the file yet: waiting for the delay, being written, or its write failed.</summary>
    public bool IsPending
    {
        get
        {
            _dispatcher.VerifyAccess();
            if (_unsaved) return true;
            lock (_lock) return _writing;
        }
    }

    /// <summary>
    /// Writes what changed now, if anything did, and waits until the file has it (or the write failed, reported as
    /// usual): for closing and quitting, when nothing will come back for it later.
    /// </summary>
    public void Flush()
    {
        _dispatcher.VerifyAccess();
        if (_disposed) return;
        _timer.Stop();
        // What the writer is at finishes first; a failure it had is told now, before the window or app it would show in
        // is gone, and what it failed to write is written here, once more.
        _idle.Wait();
        TellFailure();
        if (!_unsaved) return;
        _watch.Run(_take);
        var content = _content!;
        _content = null;
        _unsaved = false;
        try
        {
            AtomicFile.Write(_path, content);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _unsaved = true;
            _failed(e);
        }
    }

    /// <summary>Flushes, then stops following the state.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        Flush();
        _disposed = true;
        _watch.Dispose();
        _timer.Dispose();
        _idle.Dispose();
    }

    private void Changed()
    {
        _unsaved = true;
        // Written a delay after the first change waiting, with what changes meanwhile: a long stretch of typing is
        // saved as it goes, not only once it stops.
        if (!_timer.IsScheduled) _timer.Start(_delay);
    }

    private void Take() => _content = _serialize();

    private void Save()
    {
        if (_disposed) return;
        _watch.Run(_take);
        var content = _content!;
        _content = null;
        _unsaved = false;
        lock (_lock)
        {
            _queued = content;
            if (_writing) return;
            _writing = true;
            _idle.Reset();
        }
        ThreadPool.UnsafeQueueUserWorkItem(static save => save.Write(), this, preferLocal: false);
    }

    /// <summary>Tells the app of the writer's last failure, if it hasn't been told: the change stays unsaved until a later write.</summary>
    private void TellFailure()
    {
        Exception? failure;
        lock (_lock)
        {
            failure = _failure;
            _failure = null;
        }
        if (failure is null || _disposed) return;
        _unsaved = true;
        _failed(failure);
    }

    /// <summary>Off the dispatcher's thread: writes what is queued, the latest each time, until nothing is.</summary>
    private void Write()
    {
        while (true)
        {
            byte[] content;
            lock (_lock)
            {
                if (_queued is null)
                {
                    _writing = false;
                    _idle.Set();
                    return;
                }
                content = _queued;
                _queued = null;
            }
            try
            {
                AtomicFile.Write(_path, content);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                lock (_lock) _failure = e;
                _dispatcher.Post(TellFailure);
            }
            catch (Exception e)
            {
                _dispatcher.Post(() => throw new InvalidOperationException($"Saving {_path} failed.", e));
            }
        }
    }
}
