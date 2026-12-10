namespace Cis.Reactive;

/// <summary>
/// A lifetime scope for reactive computations. Computations and cleanups created while an owner is
/// active are disposed together with it, so a UI subtree can release all of its bindings at once.
/// </summary>
public class Owner : IDisposable
{
    private List<IDisposable>? _children;
    private List<Action>? _cleanups;
    private bool _disposed;
    // The owner this one belongs to, until it is disposed: then it lets go of it, as a computation does.
    private Owner? _parent;

    public Owner()
    {
    }

    /// <summary>
    /// Creates an owner that is itself owned by <paramref name="parent"/>: disposed with it, and let go of by it once
    /// disposed on its own (an element the app disposes while its parent lives), so the parent doesn't keep it alive.
    /// </summary>
    public Owner(Owner? parent)
    {
        _parent = parent;
        parent?.Adopt(this);
    }

    public bool IsDisposed => _disposed;

    /// <summary>The owner active on the current thread, if any.</summary>
    public static Owner? Current => ReactiveRuntime.Current.Owner;

    /// <summary>Makes this owner current until the returned scope is disposed.</summary>
    public Scope Enter()
    {
        var rt = ReactiveRuntime.Current;
        var previous = rt.Owner;
        rt.Owner = this;
        return new Scope(rt, previous);
    }

    /// <summary>Runs <paramref name="action"/> with this owner current.</summary>
    public void Run(Action action)
    {
        using var _ = Enter();
        action();
    }

    public T Run<T>(Func<T> func)
    {
        using var _ = Enter();
        return func();
    }

    internal void Adopt(IDisposable child)
    {
        if (_disposed)
        {
            child.Dispose();
            return;
        }
        (_children ??= []).Add(child);
    }

    internal void Release(IDisposable child) => _children?.Remove(child);

    /// <summary>What the owner owns now (computations and owners), for tools that show an element's bindings; empty if nothing.</summary>
    internal ReadOnlySpan<IDisposable> Owned => _children is { } children ? System.Runtime.InteropServices.CollectionsMarshal.AsSpan(children) : default;

    internal void AddCleanup(Action cleanup)
    {
        if (_disposed)
        {
            cleanup();
            return;
        }
        (_cleanups ??= []).Add(cleanup);
    }

    /// <summary>
    /// Disposes owned children and runs cleanups (in reverse registration order), keeping the owner usable and, unless
    /// it is being disposed, its lists for what comes next.
    /// </summary>
    protected void ResetOwned()
    {
        // Detached while they run: a child disposing releases itself, and a cleanup may own something new.
        var children = _children;
        var cleanups = _cleanups;
        _children = null;
        _cleanups = null;
        if (children is not null)
        {
            for (var i = children.Count - 1; i >= 0; i--) children[i].Dispose();
            children.Clear();
            if (!_disposed) _children ??= children;
        }
        if (cleanups is not null)
        {
            for (var i = cleanups.Count - 1; i >= 0; i--) cleanups[i]();
            cleanups.Clear();
            if (!_disposed) _cleanups ??= cleanups;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        ResetOwned();
        OnDisposed();
        _parent?.Release(this);
        _parent = null;
        GC.SuppressFinalize(this);
    }

    protected virtual void OnDisposed()
    {
    }

    public readonly struct Scope : IDisposable
    {
        private readonly ReactiveRuntime _runtime;
        private readonly Owner? _previous;

        internal Scope(ReactiveRuntime runtime, Owner? previous)
        {
            _runtime = runtime;
            _previous = previous;
        }

        public void Dispose() => _runtime.Owner = _previous;
    }
}
