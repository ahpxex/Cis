using System.Diagnostics;
using Cis.Graphics;
using Cis.Graphics.Rasterization;
using Cis.Interop.ObjC;
using Cis.Rendering.Gpu.Testing;
using Cis.Testing;

namespace Cis.Rendering.Metal.Tests;

/// <summary>Access to the Metal device for tests, which skip when the machine has none.</summary>
internal static class Gpu
{
    /// <summary>
    /// Set to <c>1</c> to fail instead of skip when there is no Metal device, so a machine that has one cannot pass
    /// these tests without running them.
    /// </summary>
    public const string RequireVariable = "CIS_REQUIRE_METAL";

    public static void Require()
    {
        if (MetalRenderer.IsSupported) return;
        if (Environment.GetEnvironmentVariable(RequireVariable) == "1")
            Assert.Fail($"No Metal device, and {RequireVariable}=1 requires one.");
        Assert.Skip("No Metal device on this machine.");
    }

    /// <summary>
    /// A renderer that checks the core keeps the backend's contract, which Metal would forgive where Direct3D wouldn't;
    /// timed tests turn it off (<paramref name="validate"/>), to time the renderer as it ships.
    /// </summary>
    public static MetalRenderer CreateRenderer(MaskAtlas? atlas = null, IMetalPresenter? presenter = null, MaskAtlas? colorAtlas = null, bool validate = true)
    {
        Require();
        return MetalRenderer.TryCreate(presenter, atlas ?? new MaskAtlas(), colorAtlas, validate)
            ?? throw new InvalidOperationException("The Metal device went away.");
    }

    /// <summary>A new renderer for the GPU tests shared by every backend (<c>Cis.Rendering.Gpu.Testing</c>), validating.</summary>
    public static GpuTestRenderer ForSharedTests(MaskAtlas? atlas, MaskAtlas? colorAtlas)
    {
        var renderer = CreateRenderer(atlas, colorAtlas: colorAtlas);
        return new GpuTestRenderer(renderer, renderer.Core, renderer.TryReadPixels);
    }

    public static RenderedImage Read(MetalRenderer renderer)
    {
        var pixels = new byte[renderer.PixelWidth * renderer.PixelHeight * 4];
        Assert.True(renderer.TryReadPixels(pixels), "Reading the frame back failed.");
        return new RenderedImage(pixels, renderer.PixelWidth, renderer.PixelHeight);
    }

    /// <summary>Records and renders a reference scene in a new renderer and reads it back.</summary>
    public static RenderedImage Render(ReferenceScene scene, MaskAtlas? atlas = null)
    {
        using var renderer = CreateRenderer(atlas);
        Assert.Equal(RenderResult.Presented, renderer.Render(scene.Record(), scene.Size, scene.Scale, null));
        return Read(renderer);
    }
}

/// <summary>
/// Reads of the memory a Metal device has allocated (<c>currentAllocatedSize</c>), which the whole process shares.
/// </summary>
/// <remarks>
/// The count drops a little after resources are released, not at the release: under full CPU load (a busy-looping
/// process per core), right after <see cref="MetalRenderer.Dispose"/> returned, the count still included the renderer's
/// whole allocation (40 MB in the plateau test) in about one run in a thousand, and had dropped by the time the failed
/// assertion was caught. Reading right after each of 2 000 disposals in a row found delays of up to 3 ms. So a reading that follows a release waits for
/// the count to get where it should (<see cref="WaitFor"/>), and a baseline waits for the count to stop changing
/// (<see cref="Settled"/>): a baseline taken while a release is still pending would be too high for any later reading
/// to match.
/// </remarks>
internal static class GpuMemory
{
    /// <summary>How long the count must stay unchanged to count as settled: far longer than the delays measured.</summary>
    private static readonly TimeSpan s_quiet = TimeSpan.FromMilliseconds(100);

    /// <summary>How long a reading may take to settle before the test fails: far longer still.</summary>
    private static readonly TimeSpan s_deadline = TimeSpan.FromSeconds(5);

    public static long Allocated(nint device) => Msg.Send(device, Sel.Get("currentAllocatedSize"));

    /// <summary>
    /// Reads the count until it has not changed for <see cref="s_quiet"/>, so that releases still pending have landed.
    /// </summary>
    public static long Settled(nint device)
    {
        var clock = Stopwatch.StartNew();
        var value = Allocated(device);
        var since = clock.Elapsed;
        while (clock.Elapsed - since < s_quiet)
        {
            Assert.True(clock.Elapsed < s_deadline, $"GPU memory kept changing for {s_deadline.TotalSeconds} s.");
            Thread.Sleep(1);
            var next = Allocated(device);
            if (next == value) continue;
            value = next;
            since = clock.Elapsed;
        }
        return value;
    }

    /// <summary>
    /// Reads the count until it equals <paramref name="expected"/> or <see cref="s_deadline"/> passes, and returns the
    /// last reading, for the caller to compare with <paramref name="expected"/>.
    /// </summary>
    public static long WaitFor(nint device, long expected)
    {
        var clock = Stopwatch.StartNew();
        var value = Allocated(device);
        while (value != expected && clock.Elapsed < s_deadline)
        {
            Thread.Sleep(1);
            value = Allocated(device);
        }
        return value;
    }
}

/// <summary>The Metal renderer behind the renderer-agnostic checks of <see cref="RendererContracts"/>.</summary>
internal sealed class MetalHarness(MaskAtlas? atlas = null) : IRenderHarness
{
    private readonly MetalRenderer _renderer = Gpu.CreateRenderer(atlas);

    public RenderResult Render(Scene scene, Size size, float scale, Rect? damage) => _renderer.Render(scene, size, scale, damage);

    public RenderedImage Read() => Gpu.Read(_renderer);

    public void Dispose() => _renderer.Dispose();
}
