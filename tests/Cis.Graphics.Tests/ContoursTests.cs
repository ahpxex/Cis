using System.Numerics;
using System.Runtime.CompilerServices;
using Cis.Graphics.Rasterization;
using Cis.Testing;

namespace Cis.Graphics.Tests;

/// <summary>
/// Flattening and stroking write into reused contours: done again, they give the same points and allocate nothing; and
/// the mask cache keeps a path's mask only from the second time it is asked for.
/// </summary>
public class ContoursTests
{
    private static readonly Path s_wave = new PathBuilder()
        .MoveTo(2, 20).CubicTo(new(10, 0), new(20, 40), new(30, 20)).QuadTo(new(36, 10), new(42, 22)).LineTo(42, 22).Build();

    private static List<Point[]> Points(Contours contours) => Enumerable.Range(0, contours.Count).Select(i => contours[i].ToArray()).ToList();

    [Fact]
    public void Contours_are_built_ended_and_dropped_as_asked()
    {
        var contours = new Contours();
        contours.Add(new Point(1, 1));
        contours.Add(new Point(2, 1));
        contours.End(closed: true);
        contours.Begin();
        contours.Add(new Point(5, 5));
        contours.End(closed: false, least: 2);
        contours.Begin();
        contours.Add(new Point(3, 4));
        contours.Add(new Point(-1, 7));
        contours.End(closed: false);
        Assert.Equal(2, contours.Count);
        Assert.True(contours.IsClosed(0));
        Assert.False(contours.IsClosed(1));
        Assert.Equal([new Point(3, 4), new Point(-1, 7)], contours[1].ToArray());
        Assert.Equal(Rect.FromLTRB(-1, 1, 3, 7), contours.Bounds());
        contours.Transform(Matrix3x2.CreateTranslation(10, 0));
        Assert.Equal(new Point(11, 1), contours[0][0]);
        contours.Clear();
        Assert.Equal(0, contours.Count);
        Assert.Null(contours.Bounds());
    }

    [Fact]
    public void Flattening_and_stroking_again_into_the_same_buffers_gives_the_same_points_and_allocates_nothing()
    {
        var style = new StrokeStyle(3, LineCap.Round, LineJoin.Round);
        var expected = Points(Stroker.Stroke(Flattener.Flatten(s_wave, Matrix3x2.Identity, 0.05f), style, 0.05f));
        var flattener = new Flattener();
        var stroker = new Stroker();
        var centerLines = new Contours();
        var outline = new Contours();
        void Stroke()
        {
            centerLines.Clear();
            flattener.Begin(centerLines, Matrix3x2.Identity, 0.05f);
            s_wave.Replay(flattener);
            flattener.End();
            outline.Clear();
            stroker.Stroke(centerLines, style, 0.05f, outline);
        }
        Stroke();
        Assert.Equal(expected, Points(outline));
        Assert.Equal(0, Allocations.Measure(Stroke));
        Assert.Equal(expected, Points(outline));
    }

    [Fact]
    public void A_path_mask_is_kept_from_the_second_time_it_is_asked_for_and_asking_keeps_no_path_alive()
    {
        var cache = new MaskCache(new MaskAtlas(256));
        var key = new PathMaskKey(TestScenes.Star, Matrix3x2.Identity, null);
        Assert.False(cache.Keeps(key));
        Assert.True(cache.Keeps(key));
        var turned = key with { Transform = Matrix3x2.CreateRotation(0.1f) };
        Assert.False(cache.Keeps(turned));
        Assert.True(cache.TryGetPath(key, out _));
        Assert.True(cache.Keeps(key));
        Assert.Equal(1, cache.Count);

        var asked = AskOnce(cache);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Assert.False(asked.TryGetTarget(out _), "Asking about a path kept it alive.");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference<Path> AskOnce(MaskCache cache)
    {
        var path = Path.Rectangle(new Rect(0, 0, 5, 5));
        Assert.False(cache.Keeps(new PathMaskKey(path, Matrix3x2.Identity, null)));
        return new WeakReference<Path>(path);
    }
}
