using Cis.Interop.Windows;
using Cis.Rendering.Gpu.Testing;

namespace Cis.Rendering.D3D11.Tests;

/// <summary>
/// A swap chain stand-in: one offscreen BGRA8 texture on the renderer's device, optionally unavailable. It holds the
/// backend to the swap chain's rule that nothing else refers to the buffers when they are resized.
/// </summary>
internal sealed unsafe class TestPresenter : ID3D11Presenter, ITestDisplay
{
    private ID3D11Device* _device;
    private ID3D11Texture2D* _texture;

    public bool Available { get; set; } = true;

    public int Presented { get; private set; }

    public int Width { get; private set; }

    public int Height { get; private set; }

    public void Attach(ID3D11Device* device) => _device = device;

    public void Resize(int width, int height)
    {
        Assert.True(_device is not null, "The presenter was resized before it was attached.");
        if (_texture is not null)
        {
            // Ours and the one AddRef gives: a swap chain can't resize while anything else holds its buffers.
            var references = ((IUnknown*)_texture)->AddRef();
            _ = ((IUnknown*)_texture)->Release();
            Assert.True(references == 2, $"The backend still held the buffer ({references - 2} references) when it was resized.");
            Com.Release(ref _texture);
        }
        var desc = new D3D11Texture2DDesc
        {
            Width = (uint)width,
            Height = (uint)height,
            MipLevels = 1,
            ArraySize = 1,
            Format = DxgiFormat.B8G8R8A8Unorm,
            SampleDesc = new DxgiSampleDesc { Count = 1 },
            Usage = D3D11Usage.Default,
            BindFlags = D3D11Bind.RenderTarget,
        };
        ID3D11Texture2D* texture;
        Com.ThrowIfFailed(_device->CreateTexture2D(&desc, null, &texture), "ID3D11Device::CreateTexture2D (test presenter)");
        _texture = texture;
        (Width, Height) = (width, height);
    }

    public bool TryAcquire(out ID3D11Texture2D* buffer)
    {
        buffer = null;
        if (!Available) return false;
        Assert.True(_texture is not null, "A buffer was acquired before the presenter was resized.");
        _ = ((IUnknown*)_texture)->AddRef();
        buffer = _texture;
        return true;
    }

    public int Present()
    {
        Presented++;
        return 0;
    }

    public byte[] Read(int width, int height)
    {
        Assert.Equal((Width, Height), (width, height));
        var desc = new D3D11Texture2DDesc
        {
            Width = (uint)width,
            Height = (uint)height,
            MipLevels = 1,
            ArraySize = 1,
            Format = DxgiFormat.B8G8R8A8Unorm,
            SampleDesc = new DxgiSampleDesc { Count = 1 },
            Usage = D3D11Usage.Staging,
            CpuAccessFlags = D3D11CpuAccess.Read,
        };
        ID3D11Texture2D* staging;
        Com.ThrowIfFailed(_device->CreateTexture2D(&desc, null, &staging), "ID3D11Device::CreateTexture2D (test presenter, read back)");
        ID3D11DeviceContext* context;
        _device->GetImmediateContext(&context);
        try
        {
            var box = D3D11Box.Region(0, 0, width, height);
            context->CopySubresourceRegion((ID3D11Resource*)staging, 0, 0, 0, 0, (ID3D11Resource*)_texture, 0, &box);
            D3D11MappedSubresource mapped;
            Com.ThrowIfFailed(context->Map((ID3D11Resource*)staging, 0, D3D11Map.Read, 0, &mapped), "ID3D11DeviceContext::Map (test presenter)");
            var pixels = new byte[width * height * 4];
            for (var y = 0; y < height; y++)
                new ReadOnlySpan<byte>((byte*)mapped.Data + ((long)y * mapped.RowPitch), width * 4).CopyTo(pixels.AsSpan(y * width * 4));
            context->Unmap((ID3D11Resource*)staging, 0);
            return pixels;
        }
        finally
        {
            Com.Release(ref context);
            Com.Release(ref staging);
        }
    }

    /// <summary>Released by the renderer that owns it, before its device; again by the test, which does nothing.</summary>
    public void Dispose() => Com.Release(ref _texture);
}
