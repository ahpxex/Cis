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
        return Vector128.ConvertToSingle(Vector128.WidenLower(Vector128.WidenLower(words)));
    }

    /// <summary>
    /// Each lane plus a half, clamped to [0, 255] and truncated to a byte, packed in lane order: per lane, the scalar
    /// <c>(byte)Math.Clamp(v + 0.5f, 0, 255)</c> for any finite <c>v</c>.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint Pack(Vector128<float> value)
    {
        var clamped = Vector128.Min(Vector128.Max(value + Vector128.Create(0.5f), Vector128<float>.Zero), Vector128.Create(255f));
        var words = Vector128.Narrow(Vector128.ConvertToUInt32(clamped), Vector128<uint>.Zero);
        return Vector128.Narrow(words, Vector128<ushort>.Zero).AsUInt32().ToScalar();
    }
}
