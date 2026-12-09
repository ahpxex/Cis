using System.Diagnostics;
using Cis.Graphics;
using Cis.Testing;

namespace Cis.Rendering.Software.Tests;

/// <summary>
/// Tests that time work, and so must not run alongside others: the collection keeps this assembly's other tests off,
/// and the <c>Category=Timed</c> trait lets a run keep other test assemblies off too (CI times them in a step of
/// their own, one assembly at a time).
/// </summary>
[CollectionDefinition(nameof(Timed), DisableParallelization = true)]
public sealed class Timed;

/// <summary>
/// The CPU renderer's budgets for the costliest things a window commonly draws, each across a 900 x 620 window at
/// scale 2 (1800 x 1240 device pixels).
/// </summary>
/// <remarks>
/// Each scene is redrawn until the JIT has optimized everything it runs (as in a running app), then timed; the fastest
/// redraw, the renderer's own cost with the least of the machine's other work in it, is held to the budget. Budgets
/// leave room for slower CI runners. Unoptimized builds take several times as long, so only optimized ones are timed.
/// </remarks>
[Collection(nameof(Timed))]
[Trait("Category", "Timed")]
public class RenderBudgetTests(ITestOutputHelper output)
{
    private static readonly Size s_window = new(900, 620);
    private static readonly Rect s_panel = new(150, 110, 600, 400);

    [Fact]
    public void Filling_the_window_keeps_within_the_budget() =>
        Check("Window fill", 5, [Record(ctx => ctx.FillRectangle(new Rect(Point.Zero, s_window), Color.Parse("#f4f6f8")))]);

    /// <summary>
    /// A large panel's soft shadow, blur radius 18 (a Gaussian of 18 device pixels' deviation at scale 2), redrawn as it
    /// stands: from its kept mask.
    /// </summary>
    [Fact]
    public void A_large_panels_soft_shadow_keeps_within_the_budget() =>
        Check("Panel shadow", 15, [Record(ShadowedPanel(s_panel))]);

    /// <summary>
    /// The same shadow with the panel's width changing every frame, as when it animates or the window is resized: every
    /// frame rasterizes and blurs it afresh.
    /// </summary>
    [Fact]
    public void A_large_panels_soft_shadow_changing_every_frame_keeps_within_the_budget() =>
        Check("Changing panel shadow", 25,
            [.. Enumerable.Range(0, 80).Select(i => Record(ShadowedPanel(s_panel with { Width = s_panel.Width + i })))]);

    /// <summary>A translucent panel under a rounded clip, whose overlapping content needs an opacity layer.</summary>
    [Fact]
    public void A_translucent_panel_under_a_rounded_clip_keeps_within_the_budget() =>
        Check("Translucent panel", 20, [Record(ctx =>
        {
            using (ctx.PushClip(s_panel, 16))
            using (ctx.PushOpacity(0.9f))
            {
                ctx.FillRectangle(s_panel, Color.Parse("#fdfdfd"));
                ctx.FillRectangle(new Rect(s_panel.X, s_panel.Y, s_panel.Width, 56), Color.Parse("#4a90d9"));
                for (var i = 0; i < 6; i++)
                {
                    ctx.FillRectangle(new Rect(s_panel.X + 24, s_panel.Y + 80 + (i * 48), s_panel.Width - 48, 36), Color.Parse("#e8edf2"), 6);
                }
                ctx.DrawBorder(s_panel.Inflate(-0.5f), 1, Color.Parse("#c0c8d0"), 15.5f);
            }
        })]);

    private static Action<DrawingContext> ShadowedPanel(Rect panel) => ctx =>
    {
        ctx.DrawBoxShadow(panel, 12, new BoxShadow(Color.FromRgba(0, 0, 0, 90), 0, 8, 18));
        ctx.FillRectangle(panel, Colors.White, 12);
    };

    private static Scene Record(Action<DrawingContext> draw) => TestScenes.Record(draw, Colors.White);

    /// <summary>Times full redraws of <paramref name="scenes"/>, one a frame in turn.</summary>
    private void Check(string name, double budgetMilliseconds, Scene[] scenes)
    {
#if DEBUG
        Assert.Skip("Renderer budgets are timed in optimized builds: dotnet test -c Release.");
#endif
        using var renderer = new SoftwareRenderer();
        var frame = 0;
        for (var i = 0; i < 60; i++) renderer.Render(scenes[frame++ % scenes.Length], s_window, 2, null);
        var times = new List<double>();
        var clock = new Stopwatch();
        for (var i = 0; i < 15; i++)
        {
            var scene = scenes[frame++ % scenes.Length];
            clock.Restart();
            renderer.Render(scene, s_window, 2, null);
            times.Add(clock.Elapsed.TotalMilliseconds);
        }
        times.Sort();
        output.WriteLine($"{name}: median {times[times.Count / 2]:F2} ms, fastest {times[0]:F2} ms, slowest {times[^1]:F2} ms");
        Assert.True(times[0] < budgetMilliseconds, $"{name}: the fastest redraw took {times[0]:F2} ms, over the {budgetMilliseconds} ms budget.");
    }
}
