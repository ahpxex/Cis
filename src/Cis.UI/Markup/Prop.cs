using System.Runtime.CompilerServices;
using Cis.Reactive;

namespace Cis.UI;

/// <summary>
/// A parameter that takes a fixed value or a reactive one: <c>opacity: 0.5f</c>, <c>opacity: fade</c> (a signal) or
/// <c>opacity: Bind(() => busy.Value ? 0.5f : 1)</c>. A reactive value is bound: the element follows it for as long as
/// it lives.
/// </summary>
/// <remarks>
/// C# can't convert a lambda to a type like this one, so a function is passed through <c>Bind</c>. Values that convert
/// to <typeparamref name="T"/> through a conversion of their own (a float to a <see cref="Thickness"/>) don't convert to
/// a <see cref="Prop{T}"/>, as C# allows one user-defined conversion per argument: parameters of such types take a type
/// of their own that converts from both (<see cref="BrushValue"/>, <see cref="ThicknessValue"/>,
/// <see cref="CornerRadiusValue"/>).
/// </remarks>
public readonly struct Prop<T>
{
    private readonly T _value;
    private readonly IReadOnlySignal<T>? _source;

    private Prop(T value, IReadOnlySignal<T>? source)
    {
        _value = value;
        _source = source;
    }

    /// <summary>Whether the value is reactive, rather than fixed.</summary>
    public bool IsReactive => _source is not null;

    internal Prop(IReadOnlySignal<T> source)
        : this(default!, source)
    {
        ArgumentNullException.ThrowIfNull(source);
    }

    public static implicit operator Prop<T>(T value) => new(value, null);

    public static implicit operator Prop<T>(Signal<T> signal) => new(signal);

    public static implicit operator Prop<T>(Computed<T> computed) => new(computed);

    /// <summary>The value: the fixed one, or the reactive one's, read as a dependency of the computation running.</summary>
    internal T Read() => _source is { } source ? source.Value : _value;

    /// <summary>The value as a signal: the one it follows if it's reactive, else one that keeps the fixed value.</summary>
    internal IReadOnlySignal<T> ToSignal() => _source ?? new Signal<T>(_value);

    /// <summary>Sets the value on <paramref name="element"/> with <paramref name="set"/>: once if it's fixed, and whenever it changes if it's reactive.</summary>
    /// <param name="what">What the binding sets, as tools name it: the code given as <paramref name="set"/>.</param>
    internal void Apply<TElement>(TElement element, Action<TElement, T> set, [CallerArgumentExpression(nameof(set))] string? what = null)
        where TElement : Element
    {
        if (_source is not { } source)
        {
            set(element, _value);
            return;
        }
        element.Bind(() => source.Value, value => set(element, value), what);
    }

    /// <summary>Sets the value with <paramref name="set"/>: once if it's fixed, and while <paramref name="owner"/> lives if it's reactive.</summary>
    internal void Apply(Owner owner, Action<T> set, [CallerArgumentExpression(nameof(set))] string? what = null)
    {
        if (_source is not { } source)
        {
            set(_value);
            return;
        }
        using (owner.Enter()) _ = new Effect(() => set(source.Value), what);
    }
}

/// <summary>Makes <see cref="Prop{T}"/> values.</summary>
public static class Prop
{
    /// <summary>
    /// A parameter that follows <paramref name="source"/>: for a signal that is neither a <see cref="Signal{T}"/> nor a
    /// <see cref="Computed{T}"/> (a list row's index), which C# doesn't let convert by itself.
    /// </summary>
    public static Prop<T> From<T>(IReadOnlySignal<T> source) => new(source);
}
