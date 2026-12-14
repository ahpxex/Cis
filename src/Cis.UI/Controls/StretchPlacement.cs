namespace Cis.UI;

/// <summary>
/// How a picture of a natural size is measured and placed in its space by a <see cref="Stretch"/>: what
/// <see cref="Image"/> and <see cref="VideoView"/> share.
/// </summary>
internal static class StretchPlacement
{
    /// <summary>
    /// The size a picture of <paramref name="natural"/> size asks for in <paramref name="available"/>: at its own size
    /// only cut (<see cref="Stretch.None"/>), else its proportions at the scale a width or height of the element's own
    /// sets (<paramref name="ownWidth"/>, <paramref name="ownHeight"/>; the other side follows), else at its own size,
    /// shrunk to fit. A slot's size alone doesn't enlarge it.
    /// </summary>
    public static Size Measure(Size natural, Size available, Stretch stretch, bool ownWidth, bool ownHeight)
    {
        if (natural.Width <= 0 || natural.Height <= 0) return Size.Zero;
        if (stretch == Stretch.None) return new Size(Math.Min(natural.Width, available.Width), Math.Min(natural.Height, available.Height));
        var byWidth = available.Width / natural.Width;
        var byHeight = available.Height / natural.Height;
        var scale = Math.Min(byWidth, byHeight);
        var ownSize = (ownWidth && float.IsFinite(byWidth)) || (ownHeight && float.IsFinite(byHeight));
        if (!ownSize) scale = Math.Min(1, scale);
        return new Size(natural.Width * scale, natural.Height * scale);
    }

    /// <summary>
    /// Where a picture of <paramref name="pixels"/> (shown at <paramref name="natural"/> size) is drawn in
    /// <paramref name="content"/>, and which of its pixels; null if none show.
    /// </summary>
    public static (Rect Destination, Rect Source)? Place(Size natural, Size pixels, Rect content, Stretch stretch)
    {
        var whole = new Rect(0, 0, pixels.Width, pixels.Height);
        switch (stretch)
        {
            case Stretch.Fill:
                return (content, whole);
            case Stretch.Uniform:
                {
                    var scale = Math.Min(content.Width / natural.Width, content.Height / natural.Height);
                    var size = new Size(natural.Width * scale, natural.Height * scale);
                    return (Centered(content, size), whole);
                }
            default:
                {
                    // At a scale that covers the content (UniformToFill), or at its own (None): the part of the picture
                    // that falls in the content is drawn there, so nothing is drawn past it.
                    var scale = stretch == Stretch.None ? 1 : Math.Max(content.Width / natural.Width, content.Height / natural.Height);
                    var drawn = Centered(content, new Size(natural.Width * scale, natural.Height * scale));
                    var shown = drawn.Intersect(content);
                    if (shown.IsEmpty) return null;
                    // Logical units in the drawn picture to its pixels.
                    var perX = pixels.Width / drawn.Width;
                    var perY = pixels.Height / drawn.Height;
                    var source = new Rect((shown.X - drawn.X) * perX, (shown.Y - drawn.Y) * perY, shown.Width * perX, shown.Height * perY);
                    return (shown, source);
                }
        }
    }

    private static Rect Centered(Rect area, Size size) =>
        new(area.X + ((area.Width - size.Width) / 2), area.Y + ((area.Height - size.Height) / 2), size.Width, size.Height);
}
