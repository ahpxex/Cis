using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace Cis.Rendering.Software;

/// <summary>
/// Source-over of one premultiplied B, G, R, A color scaled by a factor <c>k</c> (coverage, clip and opacity) onto
/// BGRA8 pixels: per channel, <c>dst = (byte)clamp(src * k * 255 + dst * (1 - src.a * k) + 0.5, 0, 255)</c>.
/// </summary>
/// <remarks>
/// <para>
/// The four channels of a pixel go through one 128-bit vector, each lane doing exactly the float operations of the
/// scalar definition, in the same order: <c>s = src * k</c>, <c>keep = 1 - s.a</c>, <c>s * 255 + dst * keep</c>, plus a
/// half, clamped, truncated. IEEE single precision gives the same result in a lane as in a scalar register, and the
/// JIT never fuses a multiply and an add, so the bytes are those of the scalar definition (checked exhaustively in
/// the tests). That definition is the reference renderer's, which writes the snapshot baselines.
/// </para>
/// <para>
/// A term depends only on the color and <c>k</c>, so a run of pixels with the same <c>k</c> (a shape's interior) reuses
/// one. Where the term is opaque (<c>keep</c> is exactly zero) the destination drops out: <c>dst * +0</c> is +0, which
/// leaves the sum unchanged, so the result is one precomputed pixel, written without reading the destination.
/// </para>
/// </remarks>
internal readonly struct BlendTerm
{
    // src * k * 255 per channel, and 1 - src.a * k in every lane.
    private readonly Vector128<float> _source;
    private readonly Vector128<float> _keep;
    // The pixel every destination becomes when the term is opaque.
    private readonly uint _opaque;
    private readonly bool _isOpaque;

    public BlendTerm(Vector4 source, float k)
    {
        var s = source * k;
        var keep = 1 - s.W;
        _source = s.AsVector128() * 255f;
        _keep = Vector128.Create(keep);
        // keep = 1 - 1 is +0, and every destination channel times +0 is +0.
        _isOpaque = keep == 0;
        _opaque = _isOpaque ? Pack(_source) : 0;
    }

    /// <summary>Blends the term onto the pixel whose blue byte is <paramref name="pixel"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Apply(ref byte pixel)
    {
        if (_isOpaque)
        {
            Unsafe.WriteUnaligned(ref pixel, _opaque);
            return;
        }
        Unsafe.WriteUnaligned(ref pixel, Pack(_source + (Load(ref pixel) * _keep)));
    }

    /// <summary>Blends the term onto every pixel of <paramref name="pixels"/>: one fill where it is opaque.</summary>
    public void Apply(Span<byte> pixels)
    {
        if (_isOpaque)
        {
            MemoryMarshal.Cast<byte, uint>(pixels).Fill(_opaque);
            return;
        }
        ref var pixel = ref MemoryMarshal.GetReference(pixels);
        for (var i = 0; i < pixels.Length; i += 4) Apply(ref Unsafe.Add(ref pixel, i));
    }

    /// <summary>Blends <paramref name="source"/> scaled by <paramref name="k"/> onto one pixel.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Blend(ref byte pixel, Vector4 source, float k) => new BlendTerm(source, k).Apply(ref pixel);

    /// <summary>A pixel's four bytes as floats, in byte order.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<float> Load(ref byte pixel)
    {
        var bytes = Vector128.CreateScalarUnsafe(Unsafe.ReadUnaligned<uint>(ref pixel)).AsByte();
        return Vector128.ConvertToSingle(Vector128.WidenLower(Vector128.WidenLower(bytes)));
    }

    /// <summary>Each lane plus a half, clamped to [0, 255] and truncated to a byte, packed in lane order.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint Pack(Vector128<float> value)
    {
        var clamped = Vector128.Min(Vector128.Max(value + Vector128.Create(0.5f), Vector128<float>.Zero), Vector128.Create(255f));
        var words = Vector128.Narrow(Vector128.ConvertToUInt32(clamped), Vector128<uint>.Zero);
        return Vector128.Narrow(words, Vector128<ushort>.Zero).AsUInt32().ToScalar();
    }
}
