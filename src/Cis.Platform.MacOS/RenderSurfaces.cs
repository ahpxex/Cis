using Cis.Graphics;
using Cis.Graphics.Rasterization;
using Cis.Interop.ObjC;
using Cis.Rendering.Metal;
using Cis.Rendering.Software;

namespace Cis.Platform.MacOS;

/// <summary>Draws with the Metal renderer into the drawables of a <c>CAMetalLayer</c>.</summary>
internal sealed class MetalSurface : IRenderSurface
{
    private readonly MetalRenderer _renderer;
    private readonly MetalLayerPresenter _presenter;

    private MetalSurface(MetalRenderer renderer, MetalLayerPresenter presenter)
    {
        _renderer = renderer;
        _presenter = presenter;
    }

    /// <summary>Creates the surface, or returns null when there is no Metal device.</summary>
    public static MetalSurface? TryCreate(nint metalLayer)
    {
        var presenter = new MetalLayerPresenter(metalLayer);
        var renderer = MetalRenderer.TryCreate(presenter, new MaskAtlas());
        if (renderer is null)
        {
            presenter.Dispose();
            return null;
        }
        return new MetalSurface(renderer, presenter);
    }

    public string Name => "Metal";

    public long GpuMemory => _renderer.DeviceAllocatedSize;

    public RendererCaches Caches => _renderer.Caches;

    public RenderResult Render(Scene scene, Size size, float scale, Rect? damage, bool synchronous)
    {
        using var pool = AutoreleasePool.Push();
        _presenter.Synchronous = synchronous;
        return _renderer.Render(scene, size, scale, damage);
    }

    public void ShowScheduled() => _presenter.PresentScheduled();

    public void WaitUntilScheduled() => _presenter.WaitUntilScheduled();

    public CapturedFrame? Capture(float scale)
    {
        using var pool = AutoreleasePool.Push();
        var (width, height) = (_renderer.PixelWidth, _renderer.PixelHeight);
        if (width == 0 || height == 0) return null;
        var pixels = new byte[width * height * 4];
        return _renderer.TryReadPixels(pixels) ? new CapturedFrame(width, height, scale, pixels) : null;
    }

    public void Dispose()
    {
        _renderer.Dispose();
        _presenter.Dispose();
    }
}

/// <summary>
/// Draws with the CPU renderer and shows the image as the layer's contents: the fallback for machines without a
/// usable Metal device (virtual machines without a GPU, or a lost device that cannot be recreated).
/// </summary>
internal sealed unsafe class SoftwareSurface : IRenderSurface
{
    private readonly SoftwareRenderer _renderer = new();
    private readonly nint _layer;
    private readonly nint _colorSpace = Native.CreateSrgbColorSpace();
    private nint _scheduled;
    private bool _disposed;

    public SoftwareSurface(nint layer) => _layer = ObjCRuntime.objc_retain(layer);

    public string Name => "Software";

    public long GpuMemory => 0;

    public RendererCaches Caches => _renderer.Caches;

    public RenderResult Render(Scene scene, Size size, float scale, Rect? damage, bool synchronous)
    {
        using var pool = AutoreleasePool.Push();
        var result = _renderer.Render(scene, size, scale, damage);
        if (result != RenderResult.Presented || _renderer.PixelWidth == 0 || _renderer.PixelHeight == 0) return result;
        var image = CreateImage();
        if (synchronous)
        {
            var previous = Interlocked.Exchange(ref _scheduled, image);
            if (previous != 0) Native.CGImageRelease(previous);
            return result;
        }
        using (CoreAnimation.BeginTransaction()) Msg.SendVoid(_layer, Sel.Get("setContents:"), image);
        Native.CGImageRelease(image);
        return result;
    }

    public void ShowScheduled()
    {
        var image = Interlocked.Exchange(ref _scheduled, 0);
        if (image == 0) return;
        Msg.SendVoid(_layer, Sel.Get("setContents:"), image);
        Native.CGImageRelease(image);
    }

    /// <summary>Images are set on the layer as they are rendered: nothing is in flight.</summary>
    public void WaitUntilScheduled()
    {
    }

    public CapturedFrame? Capture(float scale) =>
        _renderer.PixelWidth == 0 || _renderer.PixelHeight == 0
            ? null
            : new CapturedFrame(_renderer.PixelWidth, _renderer.PixelHeight, scale, _renderer.Pixels.ToArray());

    private nint CreateImage()
    {
        var pixels = _renderer.Pixels;
        nint data;
        fixed (byte* p = pixels) data = Native.CFDataCreate(0, p, pixels.Length);
        var provider = Native.CGDataProviderCreateWithCFData(data);
        CoreFoundation.CFRelease(data);
        var image = Native.CGImageCreate(_renderer.PixelWidth, _renderer.PixelHeight, 8, 32, _renderer.PixelWidth * 4,
            _colorSpace, Native.BitmapPremultipliedBgra, provider, 0, 0, 0);
        Native.CGDataProviderRelease(provider);
        return image;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        var image = Interlocked.Exchange(ref _scheduled, 0);
        if (image != 0) Native.CGImageRelease(image);
        _renderer.Dispose();
        Native.CGColorSpaceRelease(_colorSpace);
        ObjCRuntime.objc_release(_layer);
    }
}
