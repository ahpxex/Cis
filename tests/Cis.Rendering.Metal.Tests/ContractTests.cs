using Cis.Graphics;
using Cis.Graphics.Rasterization;
using Cis.Rendering.Gpu.Testing;
using Cis.Testing;
using static Cis.Testing.TestScenes;

namespace Cis.Rendering.Metal.Tests;

/// <summary>
/// The scene contract on Metal (the same checks the CPU reference passes), and the frame mechanics specific to a GPU
/// renderer: skipped frames and presenting here, the rest shared by every backend (<see cref="GpuFrameMechanicsTests"/>).
/// </summary>
public sealed class ContractTests : GpuFrameMechanicsTests
{
    protected override GpuTestRenderer CreateRenderer(MaskAtlas? atlas = null, MaskAtlas? colorAtlas = null) =>
        Gpu.ForSharedTests(atlas, colorAtlas);

    public static TheoryData<string> Operations => [.. RendererContracts.Operations];

    [Theory]
    [MemberData(nameof(Operations))]
    public void Ink_stays_within_the_recorded_bounds(string operation) =>
        RendererContracts.InkStaysWithinBounds(() => new MetalHarness(), operation);

    public static TheoryData<int> Damages => [.. Enumerable.Range(0, RendererContracts.Damages.Count)];

    [Theory]
    [MemberData(nameof(Damages))]
    public void A_partial_redraw_equals_the_full_redraw_inside_the_damage_and_keeps_the_rest(int index)
    {
        var (damage, scale) = RendererContracts.Damages[index];
        RendererContracts.PartialRedrawEqualsFullRedraw(() => new MetalHarness(), damage, scale);
    }

    [Fact]
    public void A_skipped_frame_is_drawn_with_the_next_one()
    {
        var size = new Size(60, 40);
        var background = Record(c => c.FillRectangle(new Rect(0, 0, 60, 40), Colors.Gray), Colors.White);
        var withRed = Record(c =>
        {
            c.FillRectangle(new Rect(0, 0, 60, 40), Colors.Gray);
            c.FillRectangle(new Rect(5, 5, 10, 10), Colors.Red);
        }, Colors.White);
        var withBoth = Record(c =>
        {
            c.FillRectangle(new Rect(0, 0, 60, 40), Colors.Gray);
            c.FillRectangle(new Rect(5, 5, 10, 10), Colors.Red);
            c.FillRectangle(new Rect(40, 20, 10, 10), Colors.Blue);
        }, Colors.White);

        using var presenter = new TestPresenter();
        using var renderer = Gpu.CreateRenderer(presenter: presenter);
        Assert.Equal(RenderResult.Presented, renderer.Render(background, size, 2, null));
        presenter.Available = false;
        Assert.Equal(RenderResult.Skipped, renderer.Render(withRed, size, 2, new Rect(5, 5, 10, 10)));
        Assert.Equal(1, presenter.Presented);
        presenter.Available = true;
        // Only the blue square is new, but the red one was never shown.
        Assert.Equal(RenderResult.Presented, renderer.Render(withBoth, size, 2, new Rect(40, 20, 10, 10)));
        Assert.Equal(2, presenter.Presented);

        using var reference = Gpu.CreateRenderer();
        Assert.Equal(RenderResult.Presented, reference.Render(withBoth, size, 2, null));
        var expected = Gpu.Read(reference);
        Assert.Equal(expected.Pixels, Gpu.Read(renderer).Pixels);
        Assert.Equal(expected.Pixels, presenter.Read(renderer.PixelWidth, renderer.PixelHeight));
    }

    [Fact]
    public void A_skipped_frame_is_shown_by_the_next_one_even_without_damage()
    {
        var size = new Size(60, 40);
        var first = Record(c => c.FillRectangle(new Rect(0, 0, 60, 40), Colors.Gray), Colors.White);
        var second = Record(c => c.FillRectangle(new Rect(0, 0, 60, 40), Colors.Green), Colors.White);

        using var presenter = new TestPresenter();
        using var renderer = Gpu.CreateRenderer(presenter: presenter);
        Assert.Equal(RenderResult.Presented, renderer.Render(first, size, 1, null));
        presenter.Available = false;
        Assert.Equal(RenderResult.Skipped, renderer.Render(second, size, 1, null));
        Assert.Equal(RenderResult.Skipped, renderer.Render(second, size, 1, new Rect(0, 0, 0, 0)));
        presenter.Available = true;
        Assert.Equal(RenderResult.Presented, renderer.Render(second, size, 1, new Rect(0, 0, 0, 0)));
        Assert.Equal(2, presenter.Presented);
        Assert.Equal(2, presenter.Committed);
        Assert.Equal(Gpu.Read(renderer).Pixels, presenter.Read(renderer.PixelWidth, renderer.PixelHeight));
        // Shown: an idle frame presents nothing again.
        Assert.Equal(RenderResult.Presented, renderer.Render(second, size, 1, new Rect(0, 0, 0, 0)));
        Assert.Equal(2, presenter.Presented);
    }

    [Fact]
    public void A_frame_with_nothing_damaged_presents_nothing()
    {
        var scene = Record(Everything, Colors.White);
        using var presenter = new TestPresenter();
        using var renderer = Gpu.CreateRenderer(presenter: presenter);
        Assert.Equal(RenderResult.Presented, renderer.Render(scene, new Size(100, 76), 1, null));
        Assert.Equal(RenderResult.Presented, renderer.Render(scene, new Size(100, 76), 1, new Rect(0, 0, 0, 0)));
        Assert.Equal(1, presenter.Presented);
    }
}
