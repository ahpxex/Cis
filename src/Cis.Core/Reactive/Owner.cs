namespace Cis.Reactive;

/// <summary>
/// A lifetime scope for reactive computations. Computations and cleanups created while an owner is
/// active are disposed together with it, so a UI subtree can release all of its bindings at once.
/// </summary>
/// <remarks>
/// Letting go of a child that is disposed on its own (an item removed from a list of ten thousand) takes constant time:
/// each child knows its place, which is emptied, and the list is closed up once half of it is empty.
/// </remarks>
public class Owner : IDisposable, IOwned
{
    private List<IOwned?>? _children;
    private int _empty;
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

    int IOwned.SlotInOwner { get; set; }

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

    internal void Adopt(IOwned child)
    {
        if (_disposed)
        {
            child.Dispose();
            return;
        }
        var children = _children ??= [];
        child.SlotInOwner = children.Count;
        children.Add(child);
    }

    internal void Release(IOwned child)
    {
        var children = _children;
        var slot = child.SlotInOwner;
        if (children is null || slot >= children.Count || !ReferenceEquals(children[slot], child)) return;
        if (slot == children.Count - 1)
        {
            // The newest (the usual order of letting go): drop it, and the empty places before it.
            children.RemoveAt(slot);
            while (children.Count > 0 && children[^1] is null)
            {
                children.RemoveAt(children.Count - 1);
                _empty--;
            }
            return;
        }
        children[slot] = null;
        if (++_empty > 16 && _empty * 2 > children.Count) CloseUp(children);
    }

    /// <summary>Moves the children still owned together, in order, telling each its new place.</summary>
    private void CloseUp(List<IOwned?> children)
    {
        var kept = 0;
        for (var i = 0; i < children.Count; i++)
        {
            if (children[i] is not { } child) continue;
            child.SlotInOwner = kept;
            children[kept++] = child;
        }
        children.RemoveRange(kept, children.Count - kept);
        _empty = 0;
    }

    /// <summary>
    /// What the owner owns now (computations, owners and resources), for tools that show an element's bindings; empty if
    /// nothing. Places of children let go of on their own are null.
    /// </summary>
    internal ReadOnlySpan<IOwned?> Owned => _children is { } children ? System.Runtime.InteropServices.CollectionsMarshal.AsSpan(children) : default;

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
        _empty = 0;
        if (children is not null)
        {
            for (var i = children.Count - 1; i >= 0; i--) children[i]?.Dispose();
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
