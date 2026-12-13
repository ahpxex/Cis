namespace Cis.Reactive;

/// <summary>
/// A lazily evaluated, cached value derived from other reactive values. It recomputes only when read
/// after one of its dependencies changed, and notifies observers only when its result differs.
/// </summary>
/// <remarks>
/// <para>
/// While something observes it (an effect, a binding, another observed computed), it is subscribed to what it read and
/// told of changes. While nothing does, it holds on to nothing: it lets go of its sources, so a computed made and read
/// outside any owner (in a model, an event handler) is collected with the last reference to it, not kept alive by the
/// signals it read. Read then, it compares the versions of what it read last with theirs now (unless nothing on the
/// thread changed since it last looked) and runs again only if one moved.
/// </para>
/// <para>Like <see cref="Signal{T}"/>, it doesn't convert to <typeparamref name="T"/>; read <see cref="Value"/>.</para>
/// </remarks>
public sealed class Computed<T> : Computation, IReadOnlySignal<T>
{
    private readonly Func<T> _compute;
    private readonly IEqualityComparer<T> _comparer;
    private T _value = default!;
    private bool _hasValue;
    // While unwatched: the thread's version when the value was last known to be current (-1: not known).
    private int _checkedAt = -1;

    public Computed(Func<T> compute, IEqualityComparer<T>? comparer = null)
    {
        _compute = compute;
        _comparer = comparer ?? EqualityComparer<T>.Default;
    }

    public T Value
    {
        get
        {
            VerifyAccess();
            ObjectDisposedException.ThrowIf(IsDisposed, this);
            UpdateIfNecessary();
            ReactiveRuntime.Current.Track(this);
            return _value;
        }
    }

    public T Peek()
    {
        VerifyAccess();
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        UpdateIfNecessary();
        return _value;
    }

    private protected override bool IsWatched => ObserverCount > 0;

    private protected override void OnBecameStale() => NotifyObservers(NodeState.Check);

    internal override void UpdateIfNecessary()
    {
        if (IsWatched || IsDisposed)
        {
            base.UpdateIfNecessary();
            return;
        }
        BringUpToDateUnwatched();
    }

    /// <summary>Brings the value up to date by the versions of what it read, as a computed nobody watches does.</summary>
    private void BringUpToDateUnwatched()
    {
        var runtime = ReactiveRuntime.Current;
        if (_hasValue && _checkedAt == runtime.Version) return;
        if (!_hasValue || AnySourceChanged())
        {
            if (IsDisposed) return;
            Execute();
        }
        State = NodeState.Clean;
        _checkedAt = runtime.Version;
    }

    private protected override void OnWatched()
    {
        // Something reads it now, having brought it up to date first (Value does), so this rarely runs anything; from
        // here on, changes are pushed to it.
        if (IsDisposed) return;
        BringUpToDateUnwatched();
        SubscribeToSources();
    }

    private protected override void OnUnwatched()
    {
        UnsubscribeFromSources();
        // Up to date only if no change was on its way (marked, not yet pulled).
        _checkedAt = State == NodeState.Clean ? ReactiveRuntime.Current.Version : -1;
    }

    private protected override void Evaluate()
    {
        var newValue = _compute();
        if (!_hasValue || !_comparer.Equals(_value, newValue))
        {
            _value = newValue;
            _hasValue = true;
            Version++;
            MarkObserversDirty();
        }
    }

    public override string ToString() => $"Computed({(_hasValue ? _value : "<unevaluated>")})";
}
