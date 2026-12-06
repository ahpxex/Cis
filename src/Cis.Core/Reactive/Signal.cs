namespace Cis.Reactive;

/// <summary>A mutable reactive value. Writing a different value re-runs every computation that read it.</summary>
public sealed class Signal<T> : SourceNode, IReadOnlySignal<T>
{
    private readonly IEqualityComparer<T> _comparer;
    private T _value;

    public Signal(T initialValue, IEqualityComparer<T>? comparer = null)
    {
        _value = initialValue;
        _comparer = comparer ?? EqualityComparer<T>.Default;
    }

    public T Value
    {
        get
        {
            VerifyAccess();
            ReactiveRuntime.Current.Track(this);
            return _value;
        }
        set => Set(value);
    }

    public T Peek()
    {
        VerifyAccess();
        return _value;
    }

    /// <summary>Sets the value; observers are notified only when it differs from the current value.</summary>
    public void Set(T value)
    {
        VerifyAccess();
        if (_comparer.Equals(_value, value)) return;
        _value = value;
        var rt = ReactiveRuntime.Current;
        NotifyObservers(NodeState.Dirty);
        rt.FlushIfIdle();
    }

    /// <summary>Replaces the value with <c>update(current)</c>, reading the current value untracked.</summary>
    public void Update(Func<T, T> update) => Set(update(Peek()));

    public static implicit operator T(Signal<T> signal) => signal.Value;

    public override string ToString() => $"Signal({_value})";
}
