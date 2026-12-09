using Cis.Graphics;
using Cis.Reactive;

namespace Cis.UI;

/// <summary>
/// A brush parameter: a <see cref="Brush"/> or a <see cref="Color"/>, fixed or reactive (a signal of either, or
/// <c>Bind(() => ...)</c> returning either).
/// </summary>
/// <remarks>
/// A separate type from <see cref="Prop{T}"/> because a color reaches a brush through a conversion of its own, and C#
/// allows one per argument: <c>Prop&lt;Brush&gt;</c> would refuse <c>Colors.Red</c>.
/// </remarks>
public readonly struct BrushValue
{
    private readonly Brush _value;
    private readonly Func<Brush>? _read;

    private BrushValue(Brush value, Func<Brush>? read)
    {
        _value = value;
        _read = read;
    }

    public static implicit operator BrushValue(Brush brush) => new(brush, null);

    public static implicit operator BrushValue(Color color) => new(color, null);

    public static implicit operator BrushValue(Signal<Brush> signal) => FromSignal(signal);

    public static implicit operator BrushValue(Computed<Brush> computed) => FromSignal(computed);

    public static implicit operator BrushValue(Signal<Color> signal) => FromSignal(signal);

    public static implicit operator BrushValue(Computed<Color> computed) => FromSignal(computed);

    private static BrushValue FromSignal(IReadOnlySignal<Brush> signal)
    {
        ArgumentNullException.ThrowIfNull(signal);
        return new BrushValue(default, () => signal.Value);
    }

    private static BrushValue FromSignal(IReadOnlySignal<Color> signal)
    {
        ArgumentNullException.ThrowIfNull(signal);
        return new BrushValue(default, () => signal.Value);
    }

    /// <inheritdoc cref="Prop{T}.Apply"/>
    internal void Apply<TElement>(TElement element, Action<TElement, Brush> set)
        where TElement : Element
    {
        if (_read is not { } read)
        {
            set(element, _value);
            return;
        }
        element.Bind(read, value => set(element, value));
    }
}
