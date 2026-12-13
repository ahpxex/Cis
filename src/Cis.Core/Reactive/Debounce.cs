using Cis.Threading;

namespace Cis.Reactive;

/// <summary>
/// Acts on a reactive value once it stops changing: the value is read (tracked) each time something it reads changes,
/// and <c>act</c> runs with it when it has stayed the same for the delay, not once per change. Typing paused, a page
/// turned and left alone, a slider let go of.
/// </summary>
/// <remarks>
/// <para>
/// The value it starts with is where things stand, not a change: <c>act</c> runs only for later values, and not for a
/// value equal to the one it last acted on (typed and typed back is no change). One timer serves every change, so a
/// change every frame (a page turn, a drag) allocates nothing.
/// </para>
/// <para>
/// <c>read</c> runs at every change, so it should be cheap: what to act on, not the acting. <c>act</c> runs as an
/// event handler does (<see cref="Reactive.Detached{TState}"/>): what it reads subscribes nothing, what it creates
/// belongs to nothing. Created inside an owner, it belongs to it and stops with it. It lives on the dispatcher's
/// thread.
/// </para>
/// </remarks>
public sealed class Debounce<T> : IDisposable
{
    private readonly Func<T> _read;
    private readonly Action<T> _act;
    private readonly IEqualityComparer<T> _comparer;
    private readonly TimeSpan _delay;
    private readonly DispatcherTimer _timer;
    private readonly Effect _watch;
    private T _latest = default!;
    private T _acted = default!;
    private bool _started;

    /// <param name="dispatcher">Whose clock times the delay, and whose thread <paramref name="act"/> runs on.</param>
    /// <param name="delay">How long the value must stay the same.</param>
    /// <param name="read">What to act on, read (and tracked) at every change.</param>
    /// <param name="act">What to do with it once it settles.</param>
    /// <param name="comparer">When two values are the same; by default their own equality.</param>
    public Debounce(Dispatcher dispatcher, TimeSpan delay, Func<T> read, Action<T> act, IEqualityComparer<T>? comparer = null)
    {
        ArgumentNullException.ThrowIfNull(dispatcher);
        ArgumentNullException.ThrowIfNull(read);
        ArgumentNullException.ThrowIfNull(act);
        ArgumentOutOfRangeException.ThrowIfLessThan(delay, TimeSpan.Zero);
        dispatcher.VerifyAccess();
        _read = read;
        _act = act;
        _comparer = comparer ?? EqualityComparer<T>.Default;
        _delay = delay;
        _timer = dispatcher.CreateTimer(Act);
        _watch = new Effect(Watch, "Debounce");
    }

    /// <summary>Whether a value is waiting for the delay to pass.</summary>
    public bool IsPending => _timer.IsScheduled;

    /// <summary>Acts now on the value waiting, if one is (closing a window, quitting), instead of after the delay.</summary>
    public void Flush()
    {
        if (!_timer.IsScheduled) return;
        _timer.Stop();
        Act();
    }

    /// <summary>Stops following the value; a value waiting is dropped (flush first to keep it).</summary>
    public void Dispose()
    {
        _watch.Dispose();
        _timer.Dispose();
    }

    private void Watch()
    {
        var value = _read();
        if (!_started)
        {
            _started = true;
            _latest = _acted = value;
            return;
        }
        _latest = value;
        if (_comparer.Equals(value, _acted)) _timer.Stop();
        else _timer.Start(_delay);
    }

    private void Act()
    {
        if (_watch.IsDisposed) return;
        var value = _latest;
        _acted = value;
        Reactive.Detached((_act, value), static state => state._act(state.value));
    }
}
