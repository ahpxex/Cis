using System.Numerics;
using System.Runtime.CompilerServices;

namespace Cis.Rendering.Software;

/// <summary>
/// Blends one paint (or one color at a time) onto runs of pixels that share a factor, each pixel also under its clip
/// mask byte: the work of compositing a coverage mask or an opacity layer, done a run at a time.
/// </summary>
/// <remarks>
/// <para>
/// Each pixel gets exactly what blending it alone gives: the factor <c>k = coverage * (alpha / 255)</c>, times
/// <c>mask * (1 / 255)</c> when there is a mask byte, then <see cref="BlendTerm"/>. A run only lets the factor's term
/// be made once: a mask byte of 255 leaves <c>k</c> as it is (<c>255 * (1f / 255f)</c> is exactly 1), so a stretch of
/// full mask bytes keeps the run's term, and where that term is opaque the stretch is one fill.
/// </para>
/// <para>
/// A run of one pixel costs a comparison more than blending it alone did; interiors, where runs are long, are most of
/// the pixels a window draws.
/// </para>
/// </remarks>
internal struct RunBlender
{
    private readonly Paint _paint;
    private Vector4 _color;
    private readonly bool _solid;
    // The factor of one step of coverage: the opacity over 255.
    private readonly float _scale;
    // The term of the last factor, kept while the factor repeats.
    private BlendTerm _term;
    private float _termK;

    public RunBlender(in Paint paint, float alpha)
    {
        _paint = paint;
        _solid = paint.IsSolid;
        _color = _solid ? paint.Sample(0, 0) : default;
        _scale = alpha * (1f / 255f);
        _termK = float.NaN;
    }

    /// <summary>A blender of one premultiplied color at a time (see <see cref="SetColor"/>), at factors given directly.</summary>
    public RunBlender()
    {
        _solid = true;
        _termK = float.NaN;
    }

    /// <summary>Makes <paramref name="color"/> (premultiplied B, G, R, A) the color blended from now on.</summary>
    public void SetColor(Vector4 color)
    {
        _color = color;
        _termK = float.NaN;
    }

    /// <summary>
    /// The length of the run of <paramref name="value"/> that <paramref name="span"/> starts with (its first element is
    /// <paramref name="value"/>).
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int Run(ReadOnlySpan<byte> span, byte value)
    {
        if (span.Length < 2 || span[1] != value) return 1;
        var length = span.IndexOfAnyExcept(value);
        return length < 0 ? span.Length : length;
    }

    /// <summary>
    /// Blends the paint onto <paramref name="pixels"/> (BGRA8, the first at device pixel (<paramref name="x"/>,
    /// <paramref name="y"/>)), all with coverage <paramref name="coverage"/>, each also under its byte of
    /// <paramref name="mask"/> unless it is empty.
    /// </summary>
    public void Blend(Span<byte> pixels, ReadOnlySpan<byte> mask, int coverage, int x, int y) =>
        BlendFactor(pixels, mask, coverage * _scale, x, y);

    /// <summary>
    /// Blends the paint scaled by <paramref name="k"/> onto <paramref name="pixels"/> (the first at device pixel
    /// (<paramref name="x"/>, <paramref name="y"/>)), each pixel's factor also multiplied by its byte of
    /// <paramref name="mask"/> over 255 unless the mask is empty.
    /// </summary>
    public void BlendFactor(Span<byte> pixels, ReadOnlySpan<byte> mask, float k, int x, int y)
    {
        if (mask.IsEmpty)
        {
            Uniform(pixels, k, x, y);
            return;
        }
        for (var i = 0; i < mask.Length;)
        {
            var m = mask[i];
            if (m == 255)
            {
                var length = Run(mask[i..], 255);
                Uniform(pixels.Slice(i * 4, length * 4), k, x + i, y);
                i += length;
                continue;
            }
            if (m != 0) Uniform(pixels.Slice(i * 4, 4), k * (m * (1f / 255f)), x + i, y);
            i++;
        }
    }

    /// <summary>Blends the paint scaled by <paramref name="k"/> onto every pixel of <paramref name="pixels"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void Uniform(Span<byte> pixels, float k, int x, int y)
    {
        if (!_solid)
        {
            for (var i = 0; i < pixels.Length; i += 4) BlendTerm.Blend(ref pixels[i], _paint.Sample(x + (i / 4), y), k);
            return;
        }
        if (k != _termK)
        {
            _term = new BlendTerm(_color, k);
            _termK = k;
        }
        _term.Apply(pixels);
    }
}
