using System.Numerics;

namespace Cis.Graphics;

/// <summary>
/// Receives a color glyph as a sequence of paint operations, in font units with y pointing up. A typeface emits
/// them from its color data (COLR layers and paint graphs, or sbix and CBDT bitmaps); renderers rasterize them through a
/// compositor, tests record them, and a bounds sink measures them.
/// </summary>
/// <remarks>
/// <para>
/// The model is the one COLR version 1 defines. There is one current transform, clip and layer. Fills cover the
/// whole current clip (unbounded within it) and are composited source-over onto the current layer. Pushes and pops
/// always nest: a typeface emits a pop for every push, also when it stops early because the glyph turned out to be
/// malformed.
/// </para>
/// <para>
/// Colors are sRGB with straight alpha, as palettes store them. Gradient colors are interpolated, and layers
/// composited, in linear light with premultiplied alpha, as COLR requires.
/// </para>
/// </remarks>
public interface IColorGlyphSink
{
    /// <summary>Multiplies <paramref name="transform"/> onto the current transform: it applies first.</summary>
    void PushTransform(Matrix3x2 transform);

    void PopTransform();

    /// <summary>Intersects the clip with the outline of <paramref name="glyphId"/> (nonzero fill), under the current transform.</summary>
    void PushClipGlyph(ushort glyphId);

    /// <summary>Intersects the clip with a rectangle, under the current transform.</summary>
    void PushClipRect(Rect rect);

    void PopClip();

    /// <summary>Starts a transparent layer; later operations draw into it until <see cref="PopLayer"/>.</summary>
    void PushLayer();

    /// <summary>Composites the current layer onto the one beneath it with <paramref name="mode"/>, and ends it.</summary>
    void PopLayer(CompositeMode mode);

    /// <summary>Fills the clip with one color.</summary>
    void FillSolid(GlyphColor color);

    /// <summary>
    /// Fills the clip with a linear gradient. The color line runs from <paramref name="p0"/> (offset 0) to
    /// <paramref name="p1"/> (offset 1); lines of equal color are parallel to the line from <paramref name="p0"/>
    /// to <paramref name="p2"/>, so the gradient may be skewed.
    /// </summary>
    void FillLinearGradient(Point p0, Point p1, Point p2, ReadOnlySpan<GradientStop> stops, GradientExtend extend);

    /// <summary>
    /// Fills the clip with a two-circle radial gradient: offset 0 on the circle at <paramref name="c0"/> with radius
    /// <paramref name="r0"/>, offset 1 on the one at <paramref name="c1"/> with radius <paramref name="r1"/>, drawn
    /// as the HTML canvas draws radial gradients (later circles over earlier ones, only where the radius is positive).
    /// </summary>
    void FillRadialGradient(Point c0, float r0, Point c1, float r1, ReadOnlySpan<GradientStop> stops, GradientExtend extend);

    /// <summary>
    /// Fills the clip with a sweep gradient around <paramref name="center"/>: offset 0 at
    /// <paramref name="startAngle"/> and offset 1 at <paramref name="endAngle"/>, in degrees counter-clockwise from
    /// the positive x axis (y up). Only angles from 0 up to 360 are drawn.
    /// </summary>
    void FillSweepGradient(Point center, float startAngle, float endAngle, ReadOnlySpan<GradientStop> stops, GradientExtend extend);

    /// <summary>
    /// Draws <paramref name="image"/> stretched over <paramref name="destination"/>, its first row along the
    /// rectangle's top edge (the maximum y, as font units point up).
    /// </summary>
    void DrawImage(Bitmap image, Rect destination);
}

/// <summary>
/// A color in a color glyph: a palette color, or the text's foreground color (the color the glyph run is drawn with)
/// with its alpha multiplied by <see cref="Color"/>'s alpha.
/// </summary>
public readonly record struct GlyphColor(Color Color, bool IsForeground)
{
    public static GlyphColor Palette(Color color) => new(color, false);

    /// <summary>The foreground color with its alpha scaled by <paramref name="alpha"/> (0 to 1).</summary>
    public static GlyphColor Foreground(float alpha) => new(new Color(0, 0, 0, Math.Clamp(alpha, 0, 1)), true);

    /// <summary>The color to paint, given the run's foreground color.</summary>
    public Color Resolve(Color foreground) => IsForeground ? foreground with { A = foreground.A * Color.A } : Color;
}

/// <summary>A color at a position on a gradient's color line.</summary>
public readonly record struct GradientStop(float Offset, GlyphColor Color);

/// <summary>How a gradient continues outside its color stops.</summary>
public enum GradientExtend : byte
{
    /// <summary>The nearest stop's color.</summary>
    Pad,

    /// <summary>The color line again, from its start.</summary>
    Repeat,

    /// <summary>The color line mirrored, then again, alternately.</summary>
    Reflect,
}

/// <summary>
/// How a layer is composited onto the one beneath it: the Porter-Duff operators and blend modes of W3C Compositing
/// and Blending Level 1, numbered as COLR numbers them.
/// </summary>
public enum CompositeMode : byte
{
    Clear,
    Source,
    Destination,
    SourceOver,
    DestinationOver,
    SourceIn,
    DestinationIn,
    SourceOut,
    DestinationOut,
    SourceAtop,
    DestinationAtop,
    Xor,
    Plus,
    Screen,
    Overlay,
    Darken,
    Lighten,
    ColorDodge,
    ColorBurn,
    HardLight,
    SoftLight,
    Difference,
    Exclusion,
    Multiply,
    Hue,
    Saturation,
    Color,
    Luminosity,
}
