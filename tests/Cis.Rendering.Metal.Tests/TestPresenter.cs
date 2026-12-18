using Cis.Interop.ObjC;
using Cis.Rendering.Gpu.Testing;

namespace Cis.Rendering.Metal.Tests;

/// <summary>A display stand-in: an offscreen texture, optionally unavailable.</summary>
internal sealed unsafe class TestPresenter : IMetalPresenter, ITestDisplay
{
    private nint _texture;
    private int _width;
    private int _height;

    private nint _device;

    public bool Available { get; set; } = true;
    public int Presented { get; private set; }

    public void Attach(nint device) => _device = device;

    public bool TryAcquire(int width, int height, out nint texture)
    {
        texture = 0;
        if (!Available) return false;
        if (_texture == 0 || width != _width || height != _height)
        {
            if (_texture != 0) ObjCRuntime.objc_release(_texture);
            using var pool = AutoreleasePool.Push();
            Assert.NotEqual(0, _device);
            _texture = MetalContext.NewTexture(_device, MTL.PixelFormatBGRA8Unorm, width, height, MTL.TextureUsageRenderTarget | MTL.TextureUsageShaderRead);
            (_width, _height) = (width, height);
        }
        texture = _texture;
        return true;
    }

    public int Committed { get; private set; }

    public void Present(nint commandBuffer) => Presented++;

    void IMetalPresenter.Committed(nint commandBuffer)
    {
        Assert.Equal(Presented, Committed + 1);
        Committed++;
    }

    public byte[] Read(int width, int height)
    {
        using var pool = AutoreleasePool.Push();
        var device = MetalMsg.MTLCreateSystemDefaultDevice();
        var buffer = Msg.Send(device, Sel.Get("newBufferWithLength:options:"), width * height * 4, MTL.ResourceStorageModeShared);
        var queue = Msg.Send(device, Sel.Get("newCommandQueue"));
        var commands = Msg.Send(queue, Sel.Get("commandBuffer"));
        var blit = Msg.Send(commands, Sel.Get("blitCommandEncoder"));
        MetalMsg.CopyTextureToBuffer(blit, _texture, new MTLOrigin(0, 0, 0), new MTLSize((nuint)width, (nuint)height, 1), buffer, 0, width * 4);
        Msg.SendVoid(blit, Sel.Get("endEncoding"));
        Msg.SendVoid(commands, Sel.Get("commit"));
        Msg.SendVoid(commands, Sel.Get("waitUntilCompleted"));
        var pixels = new ReadOnlySpan<byte>((void*)Msg.Send(buffer, Sel.Get("contents")), width * height * 4).ToArray();
        foreach (var handle in (ReadOnlySpan<nint>)[queue, buffer, device]) ObjCRuntime.objc_release(handle);
        return pixels;
    }

    public void Dispose()
    {
        if (_texture != 0) ObjCRuntime.objc_release(_texture);
        _texture = 0;
    }
}
