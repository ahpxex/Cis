using Cis.Reactive;

namespace Cis.UI;

/// <summary>
/// A corner radius parameter: a <see cref="CornerRadius"/>, or one number for every corner, fixed or reactive (a signal, or
/// <c>Bind(() => ...)</c>): <c>cornerRadius: 12</c>, <c>cornerRadius: new CornerRadius(8, 8, 0, 0)</c>,
/// <c>cornerRadius: Bind(() => new CornerRadius(open.Value ? 0 : 8))</c>.
/// </summary>
/// <remarks>
/// A separate type from <see cref="Prop{T}"/> because a number reaches a <see cref="CornerRadius"/> through a conversion of
/// its own, and C# allows one per argument: <c>Prop&lt;CornerRadius&gt;</c> would refuse <c>12</c>.
/// </remarks>
public readonly struct CornerRadiusValue
{
    private readonly CornerRadius _value;
    private readonly IReadOnlySignal<CornerRadius>? _source;

    private CornerRadiusValue(CornerRadius value, IReadOnlySignal<CornerRadius>? source)
    {
        _value = value;
        _source = source;
    }

    public static implicit operator CornerRadiusValue(CornerRadius value) => new(value, null);

    public static implicit operator CornerRadiusValue(float uniform) => new(uniform, null);

    public static implicit operator CornerRadiusValue(Signal<CornerRadius> signal) => FromSignal(signal);

    public static implicit operator CornerRadiusValue(Computed<CornerRadius> computed) => FromSignal(computed);

    private static CornerRadiusValue FromSignal(IReadOnlySignal<CornerRadius> signal)
    {
        ArgumentNullException.ThrowIfNull(signal);
        return new CornerRadiusValue(default, signal);
    }

    /// <inheritdoc cref="Prop{T}.Apply"/>
    internal void Apply<TElement>(TElement element, Action<TElement, CornerRadius> set)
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
