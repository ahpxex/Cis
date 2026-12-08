using System.Numerics;
using Cis.Graphics;

namespace Cis.Rendering.Software.Tests;

/// <summary>
/// <see cref="BlendTerm"/> against the scalar source-over it replaced, which wrote the snapshot baselines: every byte
/// it gives must be that one's, or the baselines (and the Metal tolerances measured against them) would no longer
/// describe the renderer.
/// </summary>
public class BlendTermTests
{
    // Premultiplied B, G, R, A: opaque and translucent paints, a lane at each end, and one sampled off a gradient
    // (not a multiple of 1/255).
    public static TheoryData<float, float, float, float> Sources => new()
    {
        { 0.2f, 0.4f, 0.6f, 1f },
        { 1f, 1f, 1f, 1f },
        { 0f, 0f, 0f, 1f },
        { 0.25f * 0.5f, 0.75f * 0.5f, 0.5f, 0.5f },
        { 1f / 255f, 0f, 2f / 255f, 3f / 255f },
        { 0.1234567f, 0.3333333f, 0.0101f, 0.4567891f },
    };

    /// <summary>
    /// Every factor the renderer forms from a coverage byte and a clip mask byte (and, without a mask, under group
    /// opacities), onto every destination byte in every lane, through both the cached term and the one-off blend.
    /// </summary>
    [Theory]
    [MemberData(nameof(Sources))]
    public void Blending_gives_the_bytes_of_the_scalar_definition_for_every_factor_and_destination(float b, float g, float r, float a)
    {
        var source = new Vector4(b, g, r, a);
        for (var c = 1; c <= 255; c++)
        {
            // No clip mask, then each mask byte, multiplied in the renderer's order.
            for (var m = 0; m <= 255; m++)
            {
                var k = c * (1f / 255f);
                if (m > 0) k *= m * (1f / 255f);
                Check(source, k);
            }
            foreach (var alpha in (ReadOnlySpan<float>)[0.5f, 0.37f * 0.8f]) Check(source, c * (alpha * (1f / 255f)));
        }
    }

    /// <summary>
    /// RunBlender keeps a run's term across full mask bytes only because this holds. The byte is a parameter, as in the
    /// renderer, so the product is formed at run time rather than folded by the compiler.
    /// </summary>
    [Theory]
    [InlineData(255)]
    public void A_full_mask_byte_leaves_the_factor_unchanged(byte full) => Assert.Equal(1f, full * (1f / 255f));

    /// <summary>
    /// Rows of coverage and mask bytes with long runs (of 255, 0 and other values) and single pixels, blended a run at a
    /// time, against blending each pixel alone with the factor the renderer forms for it.
    /// </summary>
    [Theory]
    [InlineData(false, 1f)]
    [InlineData(false, 0.6f)]
    [InlineData(true, 1f)]
    public void Blending_runs_gives_the_bytes_of_blending_each_pixel(bool gradient, float alpha)
    {
        var brush = gradient
            ? Brush.LinearGradient(new Point(0, 0), new Point(200, 30), Color.FromRgba(255, 0, 0, 255), Color.FromRgba(0, 0, 255, 128))
            : Brush.Solid(Color.FromRgba(30, 140, 220, 255));
        Assert.True(Paint.TryCreate(brush, Matrix3x2.Identity, out var paint));
        var random = new Random(7);
        const int Width = 200;
        for (var row = 0; row < 300; row++)
        {
            var coverage = Runs(random, Width);
            var mask = row % 3 == 0 ? null : Runs(random, Width);
            var destination = new byte[Width * 4];
            random.NextBytes(destination);
            var expected = (byte[])destination.Clone();
            for (var x = 0; x < Width; x++)
            {
                if (coverage[x] == 0) continue;
                var k = coverage[x] * (alpha * (1f / 255f));
                if (mask is not null)
                {
                    if (mask[x] == 0) continue;
                    k *= mask[x] * (1f / 255f);
                }
                BlendTerm.Blend(ref expected[x * 4], paint.Sample(x, row), k);
            }
            var blender = new RunBlender(paint, alpha);
            for (var x = 0; x < Width;)
            {
                var length = RunBlender.Run(coverage.AsSpan(x), coverage[x]);
                if (coverage[x] != 0)
                {
                    blender.Blend(destination.AsSpan(x * 4, length * 4), mask is null ? default : mask.AsSpan(x, length), coverage[x], x, row);
                }
                x += length;
            }
            Assert.Equal(expected, destination);
        }

        static byte[] Runs(Random random, int width)
        {
            var bytes = new byte[width];
            for (var x = 0; x < width;)
            {
                var length = Math.Min(width - x, random.Next(4) == 0 ? 1 : random.Next(1, 40));
                var value = random.Next(4) switch { 0 => 0, 1 => 255, _ => random.Next(1, 255) };
                bytes.AsSpan(x, length).Fill((byte)value);
                x += length;
            }
            return bytes;
        }
    }

    [Fact]
    public void An_opaque_term_writes_its_color_without_reading_the_destination()
    {
        var term = new BlendTerm(new Vector4(0.2f, 0.4f, 0.6f, 1f), 1f);
        var pixel = new byte[] { 255, 255, 255, 255 };
        term.Apply(ref pixel[0]);
        Assert.Equal(new byte[] { 51, 102, 153, 255 }, pixel);
        pixel = [0, 0, 0, 0];
        term.Apply(ref pixel[0]);
        Assert.Equal(new byte[] { 51, 102, 153, 255 }, pixel);
    }

    /// <summary>Every destination byte in every lane: each pass holds four different bytes, one per lane.</summary>
    private static void Check(Vector4 source, float k)
    {
        var term = new BlendTerm(source, k);
        Span<byte> cached = stackalloc byte[4];
        Span<byte> oneOff = stackalloc byte[4];
        Span<byte> expected = stackalloc byte[4];
        for (var d = 0; d < 64; d++)
        {
            for (var lane = 0; lane < 4; lane++) cached[lane] = oneOff[lane] = expected[lane] = (byte)(d + (lane * 64));
            term.Apply(ref cached[0]);
            BlendTerm.Blend(ref oneOff[0], source, k);
            Reference(expected, source, k);
            if (!cached.SequenceEqual(expected) || !oneOff.SequenceEqual(expected))
            {
                Assert.Fail($"Source {source}, k {k:R}, destination byte {d}: expected {Show(expected)}, cached term gave {Show(cached)}, one-off blend gave {Show(oneOff)}.");
            }
        }
    }

    /// <summary>The scalar source-over the renderer used before <see cref="BlendTerm"/>, kept here as the definition.</summary>
    private static void Reference(Span<byte> pixel, Vector4 source, float k)
    {
        var s = source * k;
        var keep = 1 - s.W;
        pixel[0] = ToByte((s.X * 255) + (pixel[0] * keep));
        pixel[1] = ToByte((s.Y * 255) + (pixel[1] * keep));
        pixel[2] = ToByte((s.Z * 255) + (pixel[2] * keep));
        pixel[3] = ToByte((s.W * 255) + (pixel[3] * keep));

        static byte ToByte(float v) => (byte)Math.Clamp(v + 0.5f, 0, 255);
    }

    private static string Show(ReadOnlySpan<byte> pixel) => $"[{pixel[0]}, {pixel[1]}, {pixel[2]}, {pixel[3]}]";
}
