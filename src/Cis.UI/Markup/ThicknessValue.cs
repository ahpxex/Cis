using Cis.Reactive;

namespace Cis.UI;

/// <summary>
/// A margin or padding parameter: a <see cref="Thickness"/>, or one number for every side, fixed or reactive (a signal, or
/// <c>Bind(() => ...)</c>): <c>padding: 12</c>, <c>padding: new Thickness(20, 12)</c>,
/// <c>padding: Bind(() => new Thickness(12, window.SafeArea.Top, 12, 0))</c>.
/// </summary>
/// <remarks>
/// A separate type from <see cref="Prop{T}"/> because a number reaches a <see cref="Thickness"/> through a conversion of
/// its own, and C# allows one per argument: <c>Prop&lt;Thickness&gt;</c> would refuse <c>12</c>.
/// </remarks>
public readonly struct ThicknessValue
{
    private readonly Thickness _value;
    private readonly IReadOnlySignal<Thickness>? _source;

    private ThicknessValue(Thickness value, IReadOnlySignal<Thickness>? source)
    {
        _value = value;
        _source = source;
    }

    public static implicit operator ThicknessValue(Thickness value) => new(value, null);

    public static implicit operator ThicknessValue(float uniform) => new(uniform, null);

    public static implicit operator ThicknessValue(Signal<Thickness> signal) => FromSignal(signal);

    public static implicit operator ThicknessValue(Computed<Thickness> computed) => FromSignal(computed);

    private static ThicknessValue FromSignal(IReadOnlySignal<Thickness> signal)
    {
        ArgumentNullException.ThrowIfNull(signal);
        return new ThicknessValue(default, signal);
    }

    /// <inheritdoc cref="Prop{T}.Apply"/>
    internal void Apply<TElement>(TElement element, Action<TElement, Thickness> set)
        where TElement : Element
    {
        if (_source is not { } source)
        {
            set(element, _value);
            return;
        }
        element.Bind(() => source.Value, value => set(element, value));
    }
}
