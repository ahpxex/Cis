using System.Numerics;
using System.Runtime.InteropServices;

namespace Cis.Rendering.Metal;

/// <summary>How an instance's coverage is computed (the shader's <c>Coverage</c> enum).</summary>
internal enum CoverageKind : uint
{
    /// <summary>Every pixel of the quad.</summary>
    Full = 0,

    /// <summary>A rounded rectangle: <c>Shape0</c> = left, top, right, bottom; <c>Shape1</c> = radii.</summary>
    Shape = 1,

    /// <summary>A rounded rectangle (<c>Shape0</c>, <c>Shape1</c>) minus an inner one (<c>Shape2</c>, <c>Shape3</c>).</summary>
    Border = 2,

    /// <summary>A rounded rectangle (<c>Shape0</c>, <c>Shape1</c>) in the frame of a line: <c>Shape2</c> = start, direction.</summary>
    Line = 3,

    /// <summary>A Gaussian-blurred rounded rectangle (<c>Shape0</c>, <c>Shape1</c>); <c>Shape2.X</c> = standard deviation.</summary>
    Shadow = 4,

    /// <summary>An 8-bit mask in the bound texture: <c>Tex</c> = mask's device origin, texture origin.</summary>
    Mask = 5,

    /// <summary>
    /// A shadow (<c>Shape0</c>, <c>Shape1</c>) left out inside the box that casts it: <c>Shape2</c> = standard deviation
    /// (0 for no blur), offset, spread, from which the box is the shadow's shape moved back and shrunk by the spread;
    /// <c>Shape3</c> = the box's radii.
    /// </summary>
    ShadowOutside = 6,

    /// <summary>
    /// A stretch of a circle's edge: <c>Shape0</c> = center, radius to the middle of the stroke, half its width;
    /// <c>Shape1</c> = start and sweep angles (radians, clockwise with y down), cap (<see cref="Graphics.LineCap"/>).
    /// </summary>
    Arc = 7,
}

/// <summary>How an instance's color is computed (the shader's <c>Paint</c> enum).</summary>
internal enum PaintKind : uint
{
    Solid = 0,

    /// <summary><c>t = Paint0.X * x + Paint0.Y * y + Paint0.Z</c> at device pixel centers.</summary>
    Linear = 1,

    /// <summary><c>t = |local - Paint0.XY| / Paint0.Z</c>.</summary>
    Radial = 2,

    /// <summary>The bound RGBA texture: <c>Paint0</c> = destination, <c>Paint1</c> = source rectangle, <c>Tex</c> = texel limits.</summary>
    Bitmap = 3,

    /// <summary>The bound texture read pixel for pixel: <c>Tex.XY</c> = device position of its top-left texel.</summary>
    Texture = 4,
}

[StructLayout(LayoutKind.Sequential)]
internal struct Int2(int x, int y)
{
    public int X = x, Y = y;
}

[StructLayout(LayoutKind.Sequential)]
internal struct Int4(int x, int y, int z, int w)
{
    public int X = x, Y = y, Z = z, W = w;
}

/// <summary>One quad of the uber-shader; mirrors <c>Instance</c> in <see cref="Shaders.Source"/>.</summary>
[StructLayout(LayoutKind.Explicit, Size = Size)]
internal struct GpuInstance
{
    public const int Size = 208;

    /// <summary>The quad in device pixels: left, top, right, bottom.</summary>
    [FieldOffset(0)] public Int4 Bounds;

    /// <summary>The device-to-local transform's linear part (M11, M12, M21, M22).</summary>
    [FieldOffset(16)] public Vector4 Inverse;
    [FieldOffset(32)] public Vector2 InverseTranslation;
    [FieldOffset(40)] public uint Kind;
    [FieldOffset(44)] public int Clip;
    [FieldOffset(48)] public Vector4 Color0;
    [FieldOffset(64)] public Vector4 Color1;
    [FieldOffset(80)] public Vector4 Shape0;
    [FieldOffset(96)] public Vector4 Shape1;
    [FieldOffset(112)] public Vector4 Shape2;
    [FieldOffset(128)] public Vector4 Shape3;
    [FieldOffset(144)] public Vector4 Paint0;
    [FieldOffset(160)] public Vector4 Paint1;
    [FieldOffset(176)] public Int4 Tex;
    [FieldOffset(192)] public float Opacity;

    /// <summary>Where the target texture holds device pixel p: at p + <see cref="Offset"/>.</summary>
    [FieldOffset(200)] public Int2 Offset;

    public void SetKind(CoverageKind coverage, PaintKind paint) => Kind = (uint)coverage | ((uint)paint << 8);

    public void SetInverse(in Matrix3x2 inverse)
    {
        Inverse = new Vector4(inverse.M11, inverse.M12, inverse.M21, inverse.M22);
        InverseTranslation = new Vector2(inverse.M31, inverse.M32);
    }
}

/// <summary>One rounded-rectangle clip; mirrors <c>ClipNode</c> in <see cref="Shaders.Source"/>.</summary>
[StructLayout(LayoutKind.Explicit, Size = Size)]
internal struct GpuClip
{
    public const int Size = 64;

    [FieldOffset(0)] public Vector4 Inverse;
    [FieldOffset(16)] public Vector2 InverseTranslation;
    [FieldOffset(24)] public int Parent;
    [FieldOffset(32)] public Vector4 Rect;
    [FieldOffset(48)] public Vector4 Radii;
}
