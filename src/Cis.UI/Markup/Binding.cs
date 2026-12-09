using Cis.Reactive;

namespace Cis.UI;

/// <summary>
/// A value a control both shows and changes (a text box's text): a <see cref="Signal{T}"/> binds both ways; a
/// <see cref="Binding{T}(Func{T}, Action{T})"/> pairs a read with a write (for a property backed by a signal); a plain
/// value is where the control starts, and what it changes stays with it.
/// </summary>
public readonly struct Binding<T>
{
    private readonly T _initial;
    private readonly Func<T>? _read;
    private readonly Action<T>? _write;

    /// <param name="read">Reads the value; reactive values it reads update the control.</param>
    /// <param name="write">Called with the control's value whenever the user changes it.</param>
    public Binding(Func<T> read, Action<T> write)
    {
        ArgumentNullException.ThrowIfNull(read);
        ArgumentNullException.ThrowIfNull(write);
        _initial = default!;
        _read = read;
        _write = write;
    }

    private Binding(T initial)
    {
        _initial = initial;
        _read = null;
        _write = null;
    }

    public static implicit operator Binding<T>(Signal<T> signal)
    {
        ArgumentNullException.ThrowIfNull(signal);
        return new Binding<T>(() => signal.Value, value => signal.Value = value);
    }

    public static implicit operator Binding<T>(T initial) => new(initial);

    /// <summary>Shows the value on <paramref name="element"/> and, for a two-way binding, returns where its changes go.</summary>
    internal Action<T>? Apply<TElement>(TElement element, Action<TElement, T> set)
        where TElement : Element
    {
        if (_read is not { } read)
        {
            set(element, _initial);
            return null;
        }
        element.Bind(read, value => set(element, value));
        return _write;
    }

    /// <summary>
    /// Shows the value on <paramref name="element"/>, which may hold another in its place (a slider keeps its value on
    /// its steps, within its bounds), and for a two-way binding returns where its changes go, having sent there at once
    /// the value the element holds if it isn't the one given: the two agree from the start, as they do after each
    /// change.
    /// </summary>
    internal Action<T>? Apply<TElement>(TElement element, Action<TElement, T> set, Func<TElement, T> get)
        where TElement : Element
    {
        var write = Apply(element, set);
        if (write is not null && _read is { } read)
        {
            var held = get(element);
            if (!EqualityComparer<T>.Default.Equals(held, Reactive.Reactive.Untracked(read))) write(held);
        }
        return write;
    }
}
