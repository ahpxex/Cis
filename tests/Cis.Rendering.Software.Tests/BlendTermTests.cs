using System.Numerics;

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

    [Fact]
    public void A_full_mask_leaves_the_factor_unchanged()
    {
        // The renderer may treat a mask byte of 255 as no mask only because this holds for every factor.
        for (var c = 1; c <= 255; c++)
        {
            var k = c * (1f / 255f);
            Assert.Equal(k, k * (255 * (1f / 255f)));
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
