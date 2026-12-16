using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;

namespace Cis.Rendering.Software;

/// <summary>Moving four bytes in and out of the lanes of a 128-bit float vector.</summary>
internal static class Lanes
{
    /// <summary>Four bytes as floats, in byte order.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<float> Load(ref byte bytes)
    {
        var words = Vector128.CreateScalarUnsafe(Unsafe.ReadUnaligned<uint>(ref bytes)).AsByte();
        // As signed words: the same values (at most 255), which x64 converts in one instruction, where unsigned ones
        // take a sequence of them.
        return Vector128.ConvertToSingle(Vector128.WidenLower(Vector128.WidenLower(words)).AsInt32());
    }

    /// <summary>
    /// Each lane plus a half, clamped to [0, 255] and truncated to a byte, packed in lane order: per lane, the scalar
    /// <c>(byte)Math.Clamp(v + 0.5f, 0, 255)</c> for any finite <c>v</c>.
    /// </summary>
    /// <remarks>
    /// Every step is one instruction on both x64 and arm64, as the platforms' own (the <c>Native</c> methods): for finite
    /// lanes, clamped to [0, 255], they give what the portable ones would. The portable ones cost x64 dearly, where this
    /// runs for every pixel blended: their minimum and maximum order NaN and signed zeros, which the instructions don't,
    /// and without AVX-512 a float becomes an unsigned word one lane at a time, through memory (blending a translucent
    /// window took five times as long as on arm64).
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint Pack(Vector128<float> value)
    {
        var clamped = Vector128.MinNative(Vector128.MaxNative(value + Vector128.Create(0.5f), Vector128<float>.Zero), Vector128.Create(255f));
        var words = Vector128.Narrow(Vector128.ConvertToInt32Native(clamped), Vector128<int>.Zero);
        return Vector128.Narrow(words, Vector128<short>.Zero).AsUInt32().ToScalar();
    }
}
