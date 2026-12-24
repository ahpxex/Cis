using System.Runtime.CompilerServices;

namespace Cis.Graphics;

/// <content>What is done to the whole picture once its blocks are built: filtering their edges, and making it RGB.</content>
internal sealed partial class Vp8Decoder
{
    /// <summary>Filters the macroblocks in order, each one's left edge, inner columns, top edge and inner rows (section 15).</summary>
    private void FilterEdges(int across, int down, bool simple)
    {
        int strideY = across * 16, strideUv = across * 8;
        for (var y = 0; y < down; y++)
        {
            for (var x = 0; x < across; x++)
            {
                var strength = _filters[(y * across) + x];
                if (strength.Limit == 0) continue;
                int at = ((y * strideY) + x) * 16, edge = (2 * (strength.Limit + 4)) + 1, inner = (2 * strength.Limit) + 1;
                if (simple)
                {
                    if (x > 0) FilterSimple(_y, at, 1, strideY, edge);
                    for (var i = 4; strength.Inner && i < 16; i += 4) FilterSimple(_y, at + i, 1, strideY, inner);
                    if (y > 0) FilterSimple(_y, at, strideY, 1, edge);
                    for (var i = 4; strength.Inner && i < 16; i += 4) FilterSimple(_y, at + (i * strideY), strideY, 1, inner);
                    continue;
                }
                var atUv = ((y * strideUv) + x) * 8;
                if (x > 0)
                {
                    FilterEdge(_y, at, 1, strideY, 16, edge, strength);
                    FilterEdge(_u, atUv, 1, strideUv, 8, edge, strength);
                    FilterEdge(_v, atUv, 1, strideUv, 8, edge, strength);
                }
                if (strength.Inner)
                {
                    for (var i = 4; i < 16; i += 4) FilterInner(_y, at + i, 1, strideY, 16, inner, strength);
                    FilterInner(_u, atUv + 4, 1, strideUv, 8, inner, strength);
                    FilterInner(_v, atUv + 4, 1, strideUv, 8, inner, strength);
                }
                if (y > 0)
                {
                    FilterEdge(_y, at, strideY, 1, 16, edge, strength);
                    FilterEdge(_u, atUv, strideUv, 1, 8, edge, strength);
                    FilterEdge(_v, atUv, strideUv, 1, 8, edge, strength);
                }
                if (strength.Inner)
                {
                    for (var i = 4; i < 16; i += 4) FilterInner(_y, at + (i * strideY), strideY, 1, 16, inner, strength);
                    FilterInner(_u, atUv + (4 * strideUv), strideUv, 1, 8, inner, strength);
                    FilterInner(_v, atUv + (4 * strideUv), strideUv, 1, 8, inner, strength);
                }
            }
        }
    }

    /// <summary>
    /// Filters 16 places along an edge before <paramref name="at"/>: <paramref name="across"/> is the way over the edge,
    /// <paramref name="along"/> the way to the next place.
    /// </summary>
    private static void FilterSimple(byte[] plane, int at, int across, int along, int limit)
    {
        for (var i = 0; i < 16; i++, at += along)
        {
            var pixels = plane.AsSpan(at - (2 * across), (3 * across) + 1);
            int p1 = pixels[0], p0 = pixels[across], q0 = pixels[2 * across], q1 = pixels[3 * across];
            if ((4 * Math.Abs(p0 - q0)) + Math.Abs(p1 - q1) > limit) continue;
            var a = (3 * (q0 - p0)) + Signed(p1 - q1);
            pixels[across] = Clip(p0 + Small((a + 3) >> 3));
            pixels[2 * across] = Clip(q0 - Small((a + 4) >> 3));
        }
    }

    private static void FilterEdge(byte[] plane, int at, int across, int along, int count, int limit, in FilterStrength strength)
    {
        for (var i = 0; i < count; i++, at += along)
        {
            var pixels = plane.AsSpan(at - (4 * across), (7 * across) + 1);
            int p1 = pixels[2 * across], p0 = pixels[3 * across], q0 = pixels[4 * across], q1 = pixels[5 * across];
            if (!Filters(pixels, across, limit, strength.InnerLimit)) continue;
            if (Math.Abs(p1 - p0) > strength.HighVariance || Math.Abs(q1 - q0) > strength.HighVariance)
            {
                var b = (3 * (q0 - p0)) + Signed(p1 - q1);
                pixels[3 * across] = Clip(p0 + Small((b + 3) >> 3));
                pixels[4 * across] = Clip(q0 - Small((b + 4) >> 3));
                continue;
            }
            int p2 = pixels[across], q2 = pixels[6 * across];
            var a = Signed((3 * (q0 - p0)) + Signed(p1 - q1));
            int a1 = ((27 * a) + 63) >> 7, a2 = ((18 * a) + 63) >> 7, a3 = ((9 * a) + 63) >> 7;
            pixels[across] = Clip(p2 + a3);
            pixels[2 * across] = Clip(p1 + a2);
            pixels[3 * across] = Clip(p0 + a1);
            pixels[4 * across] = Clip(q0 - a1);
            pixels[5 * across] = Clip(q1 - a2);
            pixels[6 * across] = Clip(q2 - a3);
        }
    }

    private static void FilterInner(byte[] plane, int at, int across, int along, int count, int limit, in FilterStrength strength)
    {
        for (var i = 0; i < count; i++, at += along)
        {
            var pixels = plane.AsSpan(at - (4 * across), (7 * across) + 1);
            int p1 = pixels[2 * across], p0 = pixels[3 * across], q0 = pixels[4 * across], q1 = pixels[5 * across];
            if (!Filters(pixels, across, limit, strength.InnerLimit)) continue;
            var varies = Math.Abs(p1 - p0) > strength.HighVariance || Math.Abs(q1 - q0) > strength.HighVariance;
            var a = (3 * (q0 - p0)) + (varies ? Signed(p1 - q1) : 0);
            int a1 = Small((a + 4) >> 3), a2 = Small((a + 3) >> 3);
            pixels[3 * across] = Clip(p0 + a2);
            pixels[4 * across] = Clip(q0 - a1);
            if (varies) continue;
            var a3 = (a1 + 1) >> 1;
            pixels[2 * across] = Clip(p1 + a3);
            pixels[5 * across] = Clip(q1 - a3);
        }
    }

    /// <summary>Whether the step over an edge is small enough to be the coding's and not the picture's.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool Filters(ReadOnlySpan<byte> pixels, int across, int limit, int innerLimit)
    {
        int p3 = pixels[0], p2 = pixels[across], p1 = pixels[2 * across], p0 = pixels[3 * across];
        int q0 = pixels[4 * across], q1 = pixels[5 * across], q2 = pixels[6 * across], q3 = pixels[7 * across];
        return (4 * Math.Abs(p0 - q0)) + Math.Abs(p1 - q1) <= limit
            && Math.Abs(p3 - p2) <= innerLimit && Math.Abs(p2 - p1) <= innerLimit && Math.Abs(p1 - p0) <= innerLimit
            && Math.Abs(q3 - q2) <= innerLimit && Math.Abs(q2 - q1) <= innerLimit && Math.Abs(q1 - q0) <= innerLimit;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int Signed(int value) => Math.Clamp(value, -128, 127);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int Small(int value) => Math.Clamp(value, -16, 15);

    /// <summary>
    /// Writes the picture as RGBA. Each pixel's chroma is mixed from the four samples around it, 9, 3, 3 and 1 parts of
    /// 16, rounded as libwebp rounds it.
    /// </summary>
    private void Convert(int width, int height, int across, Span<byte> rgba)
    {
        int strideY = across * 16, strideUv = across * 8, chromaWidth = (width + 1) / 2, lastRow = ((height + 1) / 2) - 1;
        for (var y = 0; y < height; y++)
        {
            var near = y >> 1;
            var far = Math.Clamp((y & 1) == 0 ? near - 1 : near + 1, 0, lastRow);
            var luma = _y.AsSpan(y * strideY, width);
            var u = _u.AsSpan(near * strideUv, chromaWidth);
            var v = _v.AsSpan(near * strideUv, chromaWidth);
            var farU = _u.AsSpan(far * strideUv, chromaWidth);
            var farV = _v.AsSpan(far * strideUv, chromaWidth);
            var output = rgba.Slice(y * width * 4, width * 4);

            // Both chroma values at once, in the halves of an integer.
            uint nearLeft = Pair(u[0], v[0]), farLeft = Pair(farU[0], farV[0]);
            Write(output, 0, luma[0], ((3 * nearLeft) + farLeft + 0x00020002) >> 2);
            for (var x = 1; x < width; x += 2)
            {
                if (x == width - 1)
                {
                    Write(output, x, luma[x], ((3 * nearLeft) + farLeft + 0x00020002) >> 2);
                    break;
                }
                var i = (x + 1) >> 1;
                uint nearRight = Pair(u[i], v[i]), farRight = Pair(farU[i], farV[i]);
                var sum = nearLeft + nearRight + farLeft + farRight + 0x00080008;
                var rising = (sum + (2 * (nearRight + farLeft))) >> 3;
                var falling = (sum + (2 * (nearLeft + farRight))) >> 3;
                Write(output, x, luma[x], (rising + nearLeft) >> 1);
                Write(output, x + 1, luma[x + 1], (falling + nearRight) >> 1);
                (nearLeft, farLeft) = (nearRight, farRight);
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint Pair(byte u, byte v) => u | ((uint)v << 16);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Write(Span<byte> output, int x, int y, uint pair)
    {
        int u = (int)(pair & 0xFF), v = (int)(pair >> 16) & 0xFF;
        var luma = (y * 19077) >> 8;
        var pixel = output.Slice(x * 4, 4);
        pixel[3] = 255;
        pixel[2] = Clip((luma + ((u * 33050) >> 8) - 17685) >> 6);
        pixel[1] = Clip((luma - ((u * 6419) >> 8) - ((v * 13320) >> 8) + 8708) >> 6);
        pixel[0] = Clip((luma + ((v * 26149) >> 8) - 14234) >> 6);
    }
}
