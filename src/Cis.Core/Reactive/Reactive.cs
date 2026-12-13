namespace Cis.Reactive;

/// <summary>Entry points for batching, untracked reads and cleanup registration.</summary>
public static class Reactive
{
    /// <summary>Applies several writes as one transaction: effects run once, after <paramref name="action"/> returns.</summary>
    public static void Batch(Action action)
    {
        var rt = ReactiveRuntime.Current;
        rt.BatchDepth++;
        try
        {
            action();
        }
        finally
        {
            rt.BatchDepth--;
        }
        rt.FlushIfIdle();
    }

    /// <summary>
    /// Applies several writes as one transaction, passing <paramref name="state"/> to <paramref name="action"/> so a
    /// static lambda can do the work without allocating a closure (as input dispatch does for every event).
    /// </summary>
    public static void Batch<TState>(TState state, Action<TState> action)
    {
        ArgumentNullException.ThrowIfNull(action);
        var rt = ReactiveRuntime.Current;
        rt.BatchDepth++;
        try
        {
            action(state);
        }
        finally
        {
            rt.BatchDepth--;
        }
        rt.FlushIfIdle();
    }

    /// <summary>
    /// Runs <paramref name="action"/> as an event handler runs, though a computation may be running: what it reads
    /// subscribes nothing, what it creates belongs to no owner, and the effects its writes set off run once it returns
    /// (inside a computation, once that has run), never in the middle of it. A binding applies its value so, since what
    /// it sets raises events the app handles: the handlers are the app's, not part of the binding.
    /// </summary>
    /// <remarks><paramref name="state"/> lets a static lambda do the work without allocating a closure.</remarks>
    public static void Detached<TState>(TState state, Action<TState> action)
    {
        ArgumentNullException.ThrowIfNull(action);
        var rt = ReactiveRuntime.Current;
        var observer = rt.Observer;
        var owner = rt.Owner;
        rt.Observer = null;
        rt.Owner = null;
        // Without an observer the runtime would think itself idle, and a write would run effects then and there.
        rt.BatchDepth++;
        try
        {
            action(state);
        }
        finally
        {
            rt.BatchDepth--;
            rt.Observer = observer;
            rt.Owner = owner;
        }
        rt.FlushIfIdle();
    }

    /// <summary>Evaluates <paramref name="func"/> without subscribing the running computation to what it reads.</summary>
    public static T Untracked<T>(Func<T> func)
    {
        var rt = ReactiveRuntime.Current;
        var previous = rt.Observer;
        rt.Observer = null;
        try
        {
            return func();
        }
        finally
        {
            rt.Observer = previous;
        }
    }

    /// <inheritdoc cref="Untracked{T}(Func{T})"/>
    public static void Untracked(Action action)
    {
        var rt = ReactiveRuntime.Current;
        var previous = rt.Observer;
        rt.Observer = null;
        try
        {
            action();
        }
        finally
        {
            rt.Observer = previous;
        }
    }

    /// <summary>
    /// Registers <paramref name="cleanup"/> with the running computation (runs before its next execution)
    /// or, outside a computation, with the current owner.
    /// </summary>
    public static void OnCleanup(Action cleanup)
    {
        var rt = ReactiveRuntime.Current;
        if (rt.Observer is { } observer)
        {
            observer.AddCleanup(cleanup);
        }
        else if (rt.Owner is { } owner)
        {
            owner.AddCleanup(cleanup);
        }
        else
        {
            throw new InvalidOperationException("OnCleanup must be called inside a computation or an owner scope.");
        }
    }

    /// <summary>
    /// Runs <paramref name="act"/> with the value <paramref name="read"/> gives, and again each time it changes: an effect
    /// whose work is told the new value rather than reading it, as an event handler is (what it reads subscribes nothing,
    /// what it creates belongs to nothing, see <see cref="Detached{TState}"/>).
    /// </summary>
    /// <param name="read">The value to follow; what it reads is tracked.</param>
    /// <param name="act">What to do with each value.</param>
    /// <param name="initially">
    /// Whether the value it starts with is acted on too; false when it is where things stand rather than a change (the
    /// place a book opens at isn't a move).
    /// </param>
    /// <param name="comparer">When two values are the same (no change); by default their own equality.</param>
    /// <returns>What stops it; it also stops with the owner current when it is made.</returns>
    public static IDisposable Follow<T>(Func<T> read, Action<T> act, bool initially = true, IEqualityComparer<T>? comparer = null)
    {
        ArgumentNullException.ThrowIfNull(read);
        ArgumentNullException.ThrowIfNull(act);
        var equal = comparer ?? EqualityComparer<T>.Default;
        var started = false;
        T last = default!;
        return new Effect(() =>
        {
            var value = read();
            if (started && equal.Equals(value, last)) return;
            var first = !started;
            started = true;
            last = value;
            if (first && !initially) return;
            Detached((act, value), static state => state.act(state.value));
        }, "Follow");
    }

    /// <summary>True while a computation is tracking reads on this thread.</summary>
    public static bool IsTracking => ReactiveRuntime.Current.Observer is not null;
}
