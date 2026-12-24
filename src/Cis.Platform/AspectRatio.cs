namespace Cis.Platform;

/// <summary>
/// The sizes of a view whose content keeps a ratio of width to height (<see cref="IPlatformView.TrySetAspectRatio"/>), for
/// the platforms that leave the sizing to the app.
/// </summary>
/// <param name="Ratio">Width over height.</param>
/// <param name="Chrome">What of the view isn't part of the ratio.</param>
internal readonly record struct AspectRatio(float Ratio, Size Chrome)
{
    /// <summary>The ratio asked for, checked; null for none.</summary>
    public static AspectRatio? Of(float? ratio, Size chrome)
    {
        if (ratio is not { } value) return null;
        if (!(value > 0 && float.IsFinite(value))) throw new ArgumentOutOfRangeException(nameof(ratio), value, "An aspect ratio is positive and finite.");
        return new AspectRatio(value, chrome);
    }

    /// <summary>The view's height for a width.</summary>
    public float HeightFor(float width) => (MathF.Max(0, width - Chrome.Width) / Ratio) + Chrome.Height;

    /// <summary>The view's width for a height.</summary>
    public float WidthFor(float height) => (MathF.Max(0, height - Chrome.Height) * Ratio) + Chrome.Width;

    /// <summary>The largest size of the ratio within <paramref name="size"/>.</summary>
    public Size Within(Size size)
    {
        var height = HeightFor(size.Width);
        return height <= size.Height ? new Size(size.Width, height) : new Size(WidthFor(size.Height), size.Height);
    }

    /// <summary>
    /// The size of the ratio for one the user is dragging the window to: the side dragged is kept and the other follows;
    /// from a corner, the one that makes the window larger. Kept between <paramref name="min"/> and <paramref name="max"/>
    /// as far as the ratio lets it.
    /// </summary>
    public Size Follow(Size size, bool dragsWidth, bool dragsHeight, Size min, Size max)
    {
        var width = !dragsHeight || (dragsWidth && HeightFor(size.Width) >= size.Height) ? size.Width : WidthFor(size.Height);
        // The limits as limits of the width alone: the narrowest that reaches both smallest sides, the widest within both largest.
        var least = MathF.Max(min.Width, WidthFor(min.Height));
        var most = MathF.Min(max.Width, WidthFor(max.Height));
        width = MathF.Max(least, MathF.Min(width, most));
        return new Size(width, HeightFor(width));
    }
}
