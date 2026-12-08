using System.Runtime.Versioning;
using Cis.Graphics;
using Cis.Platform.Headless;
using Cis.Rendering.Metal;

namespace Cis.UI.Tests;

/// <summary>
/// Draws every frame a headless view produces with two Metal renderers, one redrawing only the damage the window
/// reported and one redrawing everything, and fails the frame when their pixels differ. Each frame is drawn as it is
/// produced, as the scenes it holds may be reused by later frames.
/// </summary>
[SupportedOSPlatform("macos")]
internal sealed class MetalDamageCheck : IDisposable
{
    private readonly MetalRenderer _partial;
    private readonly MetalRenderer _full;
    private byte[] _partialPixels = [];
    private byte[] _fullPixels = [];
    private HeadlessView? _view;

    public MetalDamageCheck()
    {
        _partial = MetalRenderer.TryCreate() ?? throw new InvalidOperationException("No Metal renderer could be created.");
        _full = MetalRenderer.TryCreate() ?? throw new InvalidOperationException("No Metal renderer could be created.");
    }

    /// <summary>Checks every frame the harness's view produces from now on.</summary>
    public void Attach(UIHarness ui)
    {
        if (_view is not null) throw new InvalidOperationException("The check is attached already.");
        _view = ui.View;
        _view.FrameProduced += OnFrame;
    }

    public static bool IsSupported => MetalRenderer.IsSupported;

    /// <summary>How many frames were checked.</summary>
    public int Frames { get; private set; }

    private void OnFrame(Scene scene, Rect? damage)
    {
        var metrics = _view!.Metrics;
        if (_partial.Render(scene, metrics.Size, metrics.Scale, damage) != RenderResult.Presented ||
            _full.Render(scene, metrics.Size, metrics.Scale, null) != RenderResult.Presented)
        {
            throw new InvalidOperationException("Metal did not present the frame.");
        }
        Read(_partial, ref _partialPixels);
        Read(_full, ref _fullPixels);
        Frames++;
        var index = _partialPixels.AsSpan().CommonPrefixLength(_fullPixels);
        if (index == _partialPixels.Length) return;
        var pixel = index / 4;
        throw new InvalidOperationException(
            $"Metal frame {Frames} with damage {damage?.ToString() ?? "everything"} differs from a full redraw, first at device pixel " +
            $"({pixel % _partial.PixelWidth}, {pixel / _partial.PixelWidth}).");
    }

    private static void Read(MetalRenderer renderer, ref byte[] pixels)
    {
        var size = renderer.PixelWidth * renderer.PixelHeight * 4;
        if (pixels.Length != size) pixels = new byte[size];
        if (!renderer.TryReadPixels(pixels)) throw new InvalidOperationException("Reading the Metal frame back failed.");
    }

    public void Dispose()
    {
        _view?.FrameProduced -= OnFrame;
        _partial.Dispose();
        _full.Dispose();
    }
}
