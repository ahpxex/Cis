namespace Cis.Graphics.Svg;

/// <summary>What a <c>filter</c> does to an element's pixels: steps that each make a picture of those before it, the last of which is shown instead of the element.</summary>
/// <param name="Region">The part of the element's space there are pixels in at all.</param>
internal sealed record SvgFilter(Rect Region, List<SvgFilterStep> Steps)
{
    /// <summary>How far away, in units of the element's space, what a pixel shows may come from; infinite where anything in the region may show anywhere.</summary>
    public Size Reach
    {
        get
        {
            float x = 0, y = 0;
            foreach (var step in Steps)
            {
                var own = step.Reach;
                x += own.Width;
                y += own.Height;
            }
            return new Size(x, y);
        }
    }
}

/// <summary>One step of a filter, its numbers in the filtered element's space.</summary>
/// <param name="Region">Where it makes anything.</param>
/// <param name="IsLinear">Whether it works on light as it adds up, and not as it is encoded.</param>
/// <param name="Inputs">What it is made of: earlier steps by their number, <see cref="Graphic"/> or <see cref="Alpha"/>.</param>
internal abstract record SvgFilterStep(Rect Region, bool IsLinear, int[] Inputs)
{
    /// <summary>The element as it is without the filter.</summary>
    public const int Graphic = -1;

    /// <summary>How solid the element is, in black.</summary>
    public const int Alpha = -2;

    public virtual Size Reach => default;

    /// <summary>One color everywhere.</summary>
    public sealed record Flood(Rect Region, bool IsLinear, Color Color) : SvgFilterStep(Region, IsLinear, []);

    /// <summary>Its input as it is: what a step does that makes no sense, or that Cis doesn't have.</summary>
    public sealed record Pass(Rect Region, bool IsLinear, int[] Inputs) : SvgFilterStep(Region, IsLinear, Inputs);

    public sealed record Offset(Rect Region, bool IsLinear, int[] Inputs, float X, float Y) : SvgFilterStep(Region, IsLinear, Inputs)
    {
        public override Size Reach => new(MathF.Abs(X), MathF.Abs(Y));
    }

    /// <param name="X">How far it blurs across: the standard deviation; nothing for not at all.</param>
    public sealed record Blur(Rect Region, bool IsLinear, int[] Inputs, float X, float Y) : SvgFilterStep(Region, IsLinear, Inputs)
    {
        public override Size Reach => new(X * 3, Y * 3);
    }

    public sealed record Shadow(Rect Region, bool IsLinear, int[] Inputs, float X, float Y, float BlurX, float BlurY, Color Color) : SvgFilterStep(Region, IsLinear, Inputs)
    {
        public override Size Reach => new(MathF.Abs(X) + (BlurX * 3), MathF.Abs(Y) + (BlurY * 3));
    }

    /// <summary>Each pixel shows the most (or, eroded, the least) there is of each color around it.</summary>
    public sealed record Morphology(Rect Region, bool IsLinear, int[] Inputs, bool Dilates, float X, float Y) : SvgFilterStep(Region, IsLinear, Inputs)
    {
        public override Size Reach => new(X, Y);
    }

    /// <param name="Matrix">Four rows, for red, green, blue and alpha, of what each takes of those four, and what is added.</param>
    public sealed record ColorMatrix(Rect Region, bool IsLinear, int[] Inputs, float[] Matrix) : SvgFilterStep(Region, IsLinear, Inputs);

    /// <param name="Functions">For red, green, blue and alpha what a value becomes; null for itself.</param>
    public sealed record Transfer(Rect Region, bool IsLinear, int[] Inputs, Func<float, float>?[] Functions) : SvgFilterStep(Region, IsLinear, Inputs);

    /// <summary>The first input mixed onto the second, as CSS's blend modes do.</summary>
    public sealed record Blend(Rect Region, bool IsLinear, int[] Inputs, string Mode) : SvgFilterStep(Region, IsLinear, Inputs);

    /// <param name="Numbers">The four of <c>arithmetic</c>; else null.</param>
    public sealed record Composite(Rect Region, bool IsLinear, int[] Inputs, string Operator, float[]? Numbers) : SvgFilterStep(Region, IsLinear, Inputs);

    /// <summary>All its inputs, each over the one before it.</summary>
    public sealed record Merge(Rect Region, bool IsLinear, int[] Inputs) : SvgFilterStep(Region, IsLinear, Inputs);

    /// <summary>The part of its input in <paramref name="Tile"/>, over and over.</summary>
    public sealed record Tiled(Rect Region, bool IsLinear, int[] Inputs, Rect Tile) : SvgFilterStep(Region, IsLinear, Inputs)
    {
        public override Size Reach => new(float.PositiveInfinity, float.PositiveInfinity);
    }
}
