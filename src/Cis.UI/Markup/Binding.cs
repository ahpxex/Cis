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
    /// <param name="write">
    /// Called with the control's value whenever the user changes it, to store it (or another, or none) before it
    /// returns: the control then shows the value read again, so one the write refused or changed doesn't stay shown. A
    /// binding that acts on the value later (after a pause in typing) stores it at once and defers the work instead.
    /// </param>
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

    /// <summary>
    /// The read and the write of a two-way binding, for a control that shares the value among several elements (the
    /// items of a list choosing one place); throws for a plain value, which only one element could hold.
    /// </summary>
    internal (Func<T> Read, Action<T> Write) Shared(string what) =>
        _read is { } read ? (read, _write!) : throw new ArgumentException($"{what} share their selection: give a signal, or a read and a write.");

    /// <summary>
    /// The read and the write of the value, for a control that reads and writes it in several places (its items' texts
    /// and its choice): a two-way binding's own, or for a plain value a signal of the control's that starts there.
    /// </summary>
    internal (Func<T> Read, Action<T> Write) ReadAndWrite()
    {
        if (_read is { } read) return (read, _write!);
        var held = new Signal<T>(_initial);
        return (() => held.Value, value => held.Value = value);
    }

    /// <summary>
    /// Shows the value on <paramref name="element"/> and, for a two-way binding, returns where its changes go. What it
    /// reports while this binding sets it doesn't go there when it is the value given (the value read, given back), so
    /// a write that does more than store the value (one that toggles, or starts something) runs only for the user's
    /// changes; when the element holds another value than the one given (a number box's past its bounds), that one
    /// goes there once, so the two agree.
    /// </summary>
    internal Action<T>? Apply<TElement>(TElement element, Action<TElement, T> set)
        where TElement : Element
    {
        if (_read is not { } read)
        {
            set(element, _initial);
            return null;
        }
        var write = _write!;
        var applying = false;
        var reported = false;
        T held = default!;
        Action<T> show = Show;
        element.Bind(read, show);
        return value =>
        {
            if (!applying)
            {
                write(value);
                ShowWhatTheWriteLeft(read, value, show);
                return;
            }
            held = value;
            reported = true;
        };

        void Show(T value)
        {
            applying = true;
            reported = false;
            try
            {
                set(element, value);
            }
            finally
            {
                applying = false;
            }
            if (reported && !EqualityComparer<T>.Default.Equals(held, value)) write(held);
        }
    }

    /// <summary>
    /// After the user's change has gone to the write, shows the value read again where it isn't the one the user gave
    /// (the write refused it, or kept another), so the control shows what its binding has, as it does after the
    /// binding's own changes; where the value read didn't change, the binding wouldn't set the control again by itself.
    /// </summary>
    private static void ShowWhatTheWriteLeft(Func<T> read, T given, Action<T> show)
    {
        var now = Reactive.Reactive.Untracked(read);
        if (!EqualityComparer<T>.Default.Equals(now, given)) show(now);
    }

    /// <summary>
    /// Shows the value on <paramref name="element"/> after <paramref name="configure"/> has set what limits the values
    /// it can hold (a slider's bounds and step, read by <paramref name="settings"/>), all in one binding: whenever any
    /// of them changes, the settings are set before the value, so a value given with the settings that make room for it
    /// (in one batch, or one handler) is kept whichever was set first. For a two-way binding, returns where the
    /// element's changes go (the caller sends them there), and when the element holds another value than the one given
    /// (one outside its bounds, or between its steps), sends that one there once, so that the two agree from the
    /// start and after every value given, as they do after each change of the user's; the changes the element makes
    /// while this binding sets it don't go there.
    /// </summary>
    internal Action<T>? Apply<TElement, TSettings>(
        TElement element,
        Func<TSettings> settings,
        Action<TElement, TSettings> configure,
        Action<TElement, T> set,
        Func<TElement, T> get)
        where TElement : Element
    {
        if (_read is not { } read)
        {
            // Bound now, which configures the element before the value is set.
            element.Bind(settings, value => configure(element, value));
            set(element, _initial);
            return null;
        }
        var write = _write!;
        var applying = false;
        element.Bind(() => (settings(), read()), state =>
        {
            applying = true;
            try
            {
                configure(element, state.Item1);
                set(element, state.Item2);
            }
            finally
            {
                applying = false;
            }
            var held = get(element);
            if (!EqualityComparer<T>.Default.Equals(held, state.Item2)) write(held);
        });
        Action<T> show = value =>
        {
            applying = true;
            try
            {
                set(element, value);
            }
            finally
            {
                applying = false;
            }
        };
        return value =>
        {
            if (applying) return;
            write(value);
            ShowWhatTheWriteLeft(read, value, show);
        };
    }
}
