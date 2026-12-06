namespace Cis.Interop.ObjC;

/// <summary>Conversions between .NET strings and <c>NSString</c>.</summary>
internal static unsafe class NSString
{
    private static readonly nint s_class = ObjCRuntime.GetClass("NSString");

    /// <summary>Creates an autoreleased <c>NSString</c> (UTF-16 copy of <paramref name="value"/>).</summary>
    public static nint Create(string value)
    {
        fixed (char* p = value)
        {
            nint alloc = Msg.Send(s_class, Sel.Get("alloc"));
            nint str = Msg.Send(alloc, Sel.Get("initWithCharacters:length:"), (nint)p, value.Length);
            return ObjCRuntime.objc_autorelease(str);
        }
    }

    /// <summary>Reads an <c>NSString</c> (or the string of an <c>NSAttributedString</c>) into a .NET string.</summary>
    public static string ToManaged(nint nsString)
    {
        if (nsString == 0) return string.Empty;
        if (Msg.SendBool(nsString, Sel.Get("isKindOfClass:"), ObjCRuntime.GetClass("NSAttributedString")))
            nsString = Msg.Send(nsString, Sel.Get("string"));
        nint length = Msg.Send(nsString, Sel.Get("length"));
        if (length == 0) return string.Empty;
        return string.Create((int)length, nsString, static (span, s) =>
        {
            fixed (char* p = span)
            {
                Msg.SendVoid(s, Sel.Get("getCharacters:range:"), (nint)p, new NSRange(0, (nuint)span.Length));
            }
        });
    }
}
