using System.Runtime.InteropServices;

namespace Cis.Interop.ObjC;

/// <summary>Core Graphics point (<c>CGFloat</c> is a double on 64-bit Apple platforms).</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct CGPoint(double x, double y)
{
    public double X = x;
    public double Y = y;
}

[StructLayout(LayoutKind.Sequential)]
internal struct CGSize(double width, double height)
{
    public double Width = width;
    public double Height = height;
}

[StructLayout(LayoutKind.Sequential)]
internal struct CGRect(double x, double y, double width, double height)
{
    public CGPoint Origin = new(x, y);
    public CGSize Size = new(width, height);

    public readonly double X => Origin.X;
    public readonly double Y => Origin.Y;
    public readonly double Width => Size.Width;
    public readonly double Height => Size.Height;

    public override readonly string ToString() => $"[{X}, {Y}, {Width} x {Height}]";
}

/// <summary>Foundation <c>NSRange</c>: a location and length in UTF-16 code units.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct NSRange(nuint location, nuint length)
{
    /// <summary>The <c>NSNotFound</c> sentinel (<c>NSIntegerMax</c>).</summary>
    public static readonly nuint NotFound = (nuint)nint.MaxValue;

    public nuint Location = location;
    public nuint Length = length;

    public static NSRange Empty => new(NotFound, 0);

    public readonly bool IsNotFound => Location == NotFound;

    public override readonly string ToString() => IsNotFound ? "{NSNotFound}" : $"{{{Location}, {Length}}}";
}

/// <summary>Objective-C type encodings for the struct types above, used when registering methods.</summary>
internal static class TypeEncodings
{
    public const string CGPoint = "{CGPoint=dd}";
    public const string CGSize = "{CGSize=dd}";
    public const string CGRect = "{CGRect={CGPoint=dd}{CGSize=dd}}";
    public const string NSRange = "{_NSRange=QQ}";
}
