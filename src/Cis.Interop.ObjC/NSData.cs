namespace Cis.Interop.ObjC;

/// <summary>Conversions between byte spans and <c>NSData</c>.</summary>
internal static unsafe class NSData
{
    private static readonly nint s_class = ObjCRuntime.GetClass("NSData");

    /// <summary>Creates an autoreleased <c>NSData</c> holding a copy of <paramref name="bytes"/>.</summary>
    public static nint Create(ReadOnlySpan<byte> bytes)
    {
        fixed (byte* p = bytes)
        {
            return Msg.Send(s_class, Sel.Get("dataWithBytes:length:"), (nint)p, bytes.Length);
        }
    }

    /// <summary>Copies the bytes of an <c>NSData</c>; empty for nil.</summary>
    /// <exception cref="OverflowException">It holds more bytes than an array can.</exception>
    public static byte[] ToArray(nint data)
    {
        if (data == 0) return [];
        var length = Msg.Send(data, Sel.Get("length"));
        if (length == 0) return [];
        var bytes = new byte[checked((int)length)];
        new ReadOnlySpan<byte>((void*)Msg.Send(data, Sel.Get("bytes")), bytes.Length).CopyTo(bytes);
        return bytes;
    }
}
