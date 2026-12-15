using System.Diagnostics;

namespace Cis.Interop.Windows.Tests;

/// <summary>
/// The bindings the renderer's backend needs beyond drawing a quad: blend states, writing and copying regions of
/// textures, queries, and the adapter's memory. Each is called here before the backend relies on it, as a wrong slot
/// or layout shows only as missing pixels there.
/// </summary>
public sealed unsafe class Direct3DStateTests
{
    [Fact]
    public void The_blend_structs_are_laid_out_as_the_Windows_headers_lay_them_out()
    {
        Assert.Equal(32, sizeof(D3D11RenderTargetBlendDesc));
        Assert.Equal(264, sizeof(D3D11BlendDesc));
        Assert.Equal(24, sizeof(D3D11Box));
        Assert.Equal(8, sizeof(D3D11QueryDesc));
        Assert.Equal(16, sizeof(D3D11QueryDataTimestampDisjoint));
        Assert.Equal(32, sizeof(DxgiQueryVideoMemoryInfo));
    }

    [Fact]
    public void A_source_over_blend_state_draws_premultiplied_color_over_what_is_there()
    {
        using var gpu = new Direct3DTests.Gpu();
        var desc = new D3D11BlendDesc();
        desc.RenderTarget[0] = new D3D11RenderTargetBlendDesc
        {
            BlendEnable = 1,
            SourceBlend = D3D11Blend.One,
            DestinationBlend = D3D11Blend.InverseSourceAlpha,
            BlendOp = D3D11BlendOp.Add,
            SourceBlendAlpha = D3D11Blend.One,
            DestinationBlendAlpha = D3D11Blend.InverseSourceAlpha,
            BlendOpAlpha = D3D11BlendOp.Add,
            RenderTargetWriteMask = D3D11ColorWrite.All,
        };
        ID3D11BlendState* blend;
        Com.ThrowIfFailed(gpu.Device->CreateBlendState(&desc, &blend), "ID3D11Device::CreateBlendState");
        try
        {
            // Half-transparent red (instance 3) over opaque blue: half red, half blue, opaque.
            var pixels = gpu.Draw(baseInstance: 3, instanceCount: 1, startInstance: 0, blend, [0, 0, 1, 1]);
            foreach (var pixel in pixels)
            {
                Assert.Equal(0xFFu, pixel >> 24);
                Assert.InRange((pixel >> 16) & 0xFF, 127u, 128u);
                Assert.Equal(0u, (pixel >> 8) & 0xFF);
                Assert.InRange(pixel & 0xFF, 127u, 128u);
            }

            // Without the blend state the shader's color replaces the target's.
            var replaced = gpu.Draw(baseInstance: 3, instanceCount: 1, startInstance: 0, null, [0, 0, 1, 1]);
            Assert.All(replaced, pixel => Assert.Equal(0u, pixel & 0xFF));
        }
        finally
        {
            Com.Release(ref blend);
        }
    }

    [Fact]
    public void A_box_of_a_texture_is_written_and_copied_out_and_read_back_row_by_row_at_its_row_pitch()
    {
        const int Width = 5, Height = 3;
        var device = Direct3DTests.MakeDevice(out var context);
        ID3D11Texture2D* texture = null, staging = null, copy = null;
        try
        {
            var desc = new D3D11Texture2DDesc
            {
                Width = Width,
                Height = Height,
                MipLevels = 1,
                ArraySize = 1,
                Format = DxgiFormat.B8G8R8A8Unorm,
                SampleDesc = new DxgiSampleDesc { Count = 1 },
                Usage = D3D11Usage.Default,
                BindFlags = D3D11Bind.ShaderResource,
            };
            ID3D11Texture2D* made;
            var zeros = new uint[Width * Height];
            fixed (uint* initial = zeros)
            {
                var data = new D3D11SubresourceData { SysMem = initial, SysMemPitch = Width * 4 };
                Com.ThrowIfFailed(device->CreateTexture2D(&desc, &data, &made), "ID3D11Device::CreateTexture2D (default)");
                texture = made;
                Com.ThrowIfFailed(device->CreateTexture2D(&desc, &data, &made), "ID3D11Device::CreateTexture2D (copy)");
                copy = made;
            }
            desc.Usage = D3D11Usage.Staging;
            desc.BindFlags = D3D11Bind.None;
            desc.CpuAccessFlags = D3D11CpuAccess.Read;
            Com.ThrowIfFailed(device->CreateTexture2D(&desc, null, &made), "ID3D11Device::CreateTexture2D (staging)");
            staging = made;

            // Three pixels by two at (1, 1), from rows 16 bytes apart, of which the last 4 aren't the region's.
            var source = stackalloc uint[8] { 0xFF000001, 0xFF000002, 0xFF000003, 0xDEADBEEF, 0xFF000004, 0xFF000005, 0xFF000006, 0xDEADBEEF };
            var box = D3D11Box.Region(1, 1, 3, 2);
            context->UpdateSubresource((ID3D11Resource*)texture, 0, &box, source, 16, 0);
            // Copied to the same place in another texture, then the whole of it to the one the CPU reads.
            context->CopySubresourceRegion((ID3D11Resource*)copy, 0, 1, 1, 0, (ID3D11Resource*)texture, 0, &box);
            context->CopyResource((ID3D11Resource*)staging, (ID3D11Resource*)copy);

            D3D11MappedSubresource mapped;
            Com.ThrowIfFailed(context->Map((ID3D11Resource*)staging, 0, D3D11Map.Read, 0, &mapped), "ID3D11DeviceContext::Map");
            var pixels = new uint[Width * Height];
            try
            {
                TestContext.Current.TestOutputHelper?.WriteLine($"A {Width}-pixel BGRA8 row maps {mapped.RowPitch} bytes apart.");
                Assert.True(mapped.RowPitch >= Width * 4);
                for (var y = 0; y < Height; y++)
                    new ReadOnlySpan<uint>((byte*)mapped.Data + (y * mapped.RowPitch), Width).CopyTo(pixels.AsSpan(y * Width));
            }
            finally
            {
                context->Unmap((ID3D11Resource*)staging, 0);
            }
            Assert.Equal(
                [
                    0, 0, 0, 0, 0,
                    0, 0xFF000001, 0xFF000002, 0xFF000003, 0,
                    0, 0xFF000004, 0xFF000005, 0xFF000006, 0,
                ],
                pixels);
        }
        finally
        {
            Com.Release(ref staging);
            Com.Release(ref copy);
            Com.Release(ref texture);
            Com.Release(ref context);
            Com.Release(ref device);
        }
    }

    [Fact]
    public void An_event_query_is_answered_once_the_GPU_has_done_the_work_before_it_and_timestamps_measure_it()
    {
        using var gpu = new Direct3DTests.Gpu();
        var device = gpu.Device;
        var context = gpu.Context;
        ID3D11Query* done = null, disjoint = null, start = null, end = null;
        try
        {
            done = MakeQuery(device, D3D11QueryType.Event);
            disjoint = MakeQuery(device, D3D11QueryType.TimestampDisjoint);
            start = MakeQuery(device, D3D11QueryType.Timestamp);
            end = MakeQuery(device, D3D11QueryType.Timestamp);

            context->Begin(disjoint);
            context->End(start);
            _ = gpu.Draw(baseInstance: 0, instanceCount: 3, startInstance: 0);
            context->End(end);
            context->End(disjoint);
            context->End(done);

            var answered = 0;
            Wait(context, done, &answered, sizeof(int));
            Assert.NotEqual(0, answered);
            D3D11QueryDataTimestampDisjoint clock;
            Wait(context, disjoint, &clock, (uint)sizeof(D3D11QueryDataTimestampDisjoint));
            ulong startTicks, endTicks;
            Wait(context, start, &startTicks, sizeof(ulong));
            Wait(context, end, &endTicks, sizeof(ulong));
            TestContext.Current.TestOutputHelper?.WriteLine(
                $"Timestamps: {clock.Frequency} ticks a second, disjoint {clock.Disjoint}, the draw took {endTicks - startTicks} ticks.");
            Assert.True(clock.Frequency > 0);
            if (clock.Disjoint == 0) Assert.True(endTicks >= startTicks);
        }
        finally
        {
            Com.Release(ref end);
            Com.Release(ref start);
            Com.Release(ref disjoint);
            Com.Release(ref done);
        }
    }

    [Fact]
    public void The_adapter_tells_how_much_memory_the_process_uses_on_it()
    {
        var device = Direct3DTests.MakeDevice(out var context);
        IDXGIDevice* dxgi = null;
        IDXGIAdapter1* adapter = null;
        IDXGIAdapter3* adapter3 = null;
        ID3D11Texture2D* texture = null;
        try
        {
            var iid = IDXGIDevice.Iid;
            Com.ThrowIfFailed(((IUnknown*)device)->QueryInterface(&iid, (void**)&dxgi), "QueryInterface(IDXGIDevice)");
            Com.ThrowIfFailed(dxgi->GetAdapter(&adapter), "IDXGIDevice::GetAdapter");
            iid = IDXGIAdapter3.Iid;
            Com.ThrowIfFailed(((IUnknown*)adapter)->QueryInterface(&iid, (void**)&adapter3), "QueryInterface(IDXGIAdapter3)");
            var before = Usage(adapter3);

            // 16 MB of texture, written so that it is really allocated.
            var desc = new D3D11Texture2DDesc
            {
                Width = 2048,
                Height = 2048,
                MipLevels = 1,
                ArraySize = 1,
                Format = DxgiFormat.B8G8R8A8Unorm,
                SampleDesc = new DxgiSampleDesc { Count = 1 },
                Usage = D3D11Usage.Default,
                BindFlags = D3D11Bind.RenderTarget,
            };
            ID3D11Texture2D* made;
            Com.ThrowIfFailed(device->CreateTexture2D(&desc, null, &made), "ID3D11Device::CreateTexture2D");
            texture = made;
            ID3D11RenderTargetView* view;
            Com.ThrowIfFailed(device->CreateRenderTargetView((ID3D11Resource*)texture, null, &view), "ID3D11Device::CreateRenderTargetView");
            var white = stackalloc float[4] { 1, 1, 1, 1 };
            context->ClearRenderTargetView(view, white);
            Com.Release(ref view);
            context->Flush();
            var after = Usage(adapter3);

            TestContext.Current.TestOutputHelper?.WriteLine(
                $"Process's use of the adapter: local {before.Local} -> {after.Local} bytes, non-local {before.NonLocal} -> {after.NonLocal} bytes, after a 16 MB texture.");
            Assert.True(after.Local + after.NonLocal >= before.Local + before.NonLocal);
        }
        finally
        {
            Com.Release(ref texture);
            Com.Release(ref adapter3);
            Com.Release(ref adapter);
            Com.Release(ref dxgi);
            Com.Release(ref context);
            Com.Release(ref device);
        }

        static (ulong Local, ulong NonLocal) Usage(IDXGIAdapter3* adapter)
        {
            DxgiQueryVideoMemoryInfo local, nonLocal;
            Com.ThrowIfFailed(adapter->QueryVideoMemoryInfo(0, IDXGIAdapter3.SegmentGroupLocal, &local), "QueryVideoMemoryInfo (local)");
            Com.ThrowIfFailed(adapter->QueryVideoMemoryInfo(0, IDXGIAdapter3.SegmentGroupNonLocal, &nonLocal), "QueryVideoMemoryInfo (non-local)");
            return (local.CurrentUsage, nonLocal.CurrentUsage);
        }
    }

    [Fact]
    public void Whether_the_debug_layer_is_installed_is_told()
    {
        var wanted = D3DFeatureLevel.Level11_0;
        ID3D11Device* device;
        ID3D11DeviceContext* context;
        D3DFeatureLevel level;
        var hr = D3D11.D3D11CreateDevice(null, D3DDriverType.Hardware, 0, D3D11CreateDeviceFlags.BgraSupport | D3D11CreateDeviceFlags.Debug,
            &wanted, 1, D3D11.SdkVersion, &device, &level, &context);
        TestContext.Current.TestOutputHelper?.WriteLine(hr >= 0
            ? "The Direct3D 11 debug layer is installed."
            : $"The Direct3D 11 debug layer isn't installed (0x{hr:X8}; 0x887A002D is DXGI_ERROR_SDK_COMPONENT_MISSING).");
        if (hr >= 0)
        {
            Com.Release(ref context);
            Com.Release(ref device);
        }
        else
        {
            Assert.Equal(unchecked((int)0x887A002D), hr);
        }
    }

    private static ID3D11Query* MakeQuery(ID3D11Device* device, D3D11QueryType type)
    {
        var desc = new D3D11QueryDesc { Query = type };
        ID3D11Query* query;
        Com.ThrowIfFailed(device->CreateQuery(&desc, &query), $"ID3D11Device::CreateQuery({type})");
        return query;
    }

    private static void Wait(ID3D11DeviceContext* context, ID3D11Query* query, void* data, uint size)
    {
        var clock = Stopwatch.StartNew();
        while (true)
        {
            var hr = context->GetData(query, data, size, 0);
            Com.ThrowIfFailed(hr, "ID3D11DeviceContext::GetData");
            if (hr == 0) return;
            if (clock.Elapsed > TimeSpan.FromSeconds(10)) Assert.Fail("A query wasn't answered within 10 seconds.");
            Thread.Yield();
        }
    }
}
