namespace Cis.Reactive;

/// <summary>
/// A lazily evaluated, cached value derived from other reactive values. It recomputes only when read
/// after one of its dependencies changed, and notifies observers only when its result differs.
/// </summary>
/// <remarks>Like <see cref="Signal{T}"/>, it doesn't convert to <typeparamref name="T"/>; read <see cref="Value"/>.</remarks>
public sealed class Computed<T> : Computation, IReadOnlySignal<T>
{
    private readonly Func<T> _compute;
    private readonly IEqualityComparer<T> _comparer;
    private T _value = default!;
    private bool _hasValue;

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

    private protected override void OnBecameStale() => NotifyObservers(NodeState.Check);

    private protected override void Evaluate()
    {
        var newValue = _compute();
        if (!_hasValue || !_comparer.Equals(_value, newValue))
        {
            _value = newValue;
            _hasValue = true;
            MarkObserversDirty();
        }
    }

    public override string ToString() => $"Computed({(_hasValue ? _value : "<unevaluated>")})";
}
