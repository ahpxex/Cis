using Cis.Graphics;
using Cis.Reactive;

namespace Cis.UI;

/// <summary>
/// A picture parameter: a <see cref="Bitmap"/>, an <see cref="AnimatedBitmap"/>, an <see cref="SvgImage"/>, or a
/// <see cref="DrawableImage"/> that is any of them, fixed or reactive (a signal, or <c>Bind(() => ...)</c>), or null for
/// none.
/// </summary>
/// <remarks>
/// A separate type from <see cref="Prop{T}"/> because a signal of bitmaps is not a signal of pictures, and C# would
/// not convert one to the other.
/// </remarks>
public readonly struct ImageValue
{
    private readonly DrawableImage? _value;
    private readonly Func<DrawableImage?>? _read;

    private ImageValue(DrawableImage? value, Func<DrawableImage?>? read)
    {
        _value = value;
        _read = read;
    }

    public static implicit operator ImageValue(DrawableImage? image) => new(image, null);

    public static implicit operator ImageValue(Signal<DrawableImage?> signal) => FromSignal(signal);

    public static implicit operator ImageValue(Computed<DrawableImage?> computed) => FromSignal(computed);

    public static implicit operator ImageValue(Signal<Bitmap?> signal) => FromSignal(signal);

    public static implicit operator ImageValue(Computed<Bitmap?> computed) => FromSignal(computed);

    public static implicit operator ImageValue(Signal<AnimatedBitmap?> signal) => FromSignal(signal);

    public static implicit operator ImageValue(Computed<AnimatedBitmap?> computed) => FromSignal(computed);

    public static implicit operator ImageValue(Signal<SvgImage?> signal) => FromSignal(signal);

    public static implicit operator ImageValue(Computed<SvgImage?> computed) => FromSignal(computed);

    private static ImageValue FromSignal<TImage>(IReadOnlySignal<TImage?> signal)
        where TImage : DrawableImage
    {
        ArgumentNullException.ThrowIfNull(signal);
        return new ImageValue(null, () => signal.Value);
    }

    /// <inheritdoc cref="Prop{T}.Apply"/>
    internal void Apply<TElement>(TElement element, Action<TElement, DrawableImage?> set)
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
