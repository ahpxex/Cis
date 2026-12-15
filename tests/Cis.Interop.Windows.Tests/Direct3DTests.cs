namespace Cis.Interop.Windows.Tests;

/// <summary>
/// Direct3D 11 through the bindings, on what the machine has (on CI's Windows, WARP). A wrong vtable slot or struct
/// layout calls the wrong method or hands it the wrong bytes, which these show as a failure here rather than as a
/// renderer drawing wrong.
/// </summary>
public sealed unsafe class Direct3DTests
{
    /// <summary>
    /// Quads from a structured buffer of instances, a batch's first instance given in a constant buffer, as the
    /// renderer's shaders take them: <c>SV_InstanceID</c> counts from 0 whatever instance a draw starts at.
    /// </summary>
    private const string Shaders = """
        struct Instance { float4 bounds; float4 color; };
        StructuredBuffer<Instance> instances : register(t0);
        cbuffer Batch : register(b0) { uint baseInstance; uint3 unused; };

        struct Varyings
        {
            float4 position : SV_Position;
            nointerpolation float4 color : COLOR;
        };

        Varyings vs(uint vertex : SV_VertexID, uint instance : SV_InstanceID)
        {
            Instance i = instances[baseInstance + instance];
            float2 corner = float2(vertex >> 1, vertex & 1);
            Varyings v;
            v.position = float4(lerp(i.bounds.xy, i.bounds.zw, corner), 0, 1);
            v.color = i.color;
            return v;
        }

        float4 ps(Varyings v) : SV_Target { return v.color; }
        """;

    internal const uint Width = 8;
    internal const uint Height = 4;

    // Pixels read back as 32-bit values of a BGRA texture: 0xAARRGGBB.
    private const uint Black = 0xFF000000;
    private const uint Red = 0xFFFF0000;
    private const uint Blue = 0xFF0000FF;

    [Fact]
    public void The_structs_are_laid_out_as_the_Windows_headers_lay_them_out_on_64_bit()
    {
        Assert.Equal(8, sizeof(DxgiSampleDesc));
        Assert.Equal(312, sizeof(DxgiAdapterDesc1));
        // Measured on an instance: taking a field's address through a null pointer is checked for null at run time.
        var adapter = default(DxgiAdapterDesc1);
        Assert.Equal(304, (int)((byte*)&adapter.Flags - (byte*)&adapter));
        Assert.Equal(24, sizeof(D3D11BufferDesc));
        Assert.Equal(44, sizeof(D3D11Texture2DDesc));
        Assert.Equal(16, sizeof(D3D11SubresourceData));
        Assert.Equal(16, sizeof(D3D11MappedSubresource));
        Assert.Equal(24, sizeof(D3D11Viewport));
        Assert.Equal(16, sizeof(D3D11Rect));
        Assert.Equal(40, sizeof(D3D11RasterizerDesc));
        Assert.Equal(24, sizeof(D3D11ShaderResourceViewDesc));
    }

    [Fact]
    public void DXGI_lists_the_adapters_named_and_WARP_among_them_by_its_vendor_and_device()
    {
        var factory = Dxgi.CreateFactory();
        var adapters = new List<DxgiAdapterDesc1>();
        try
        {
            for (uint i = 0; ; i++)
            {
                IDXGIAdapter1* adapter;
                var hr = factory->EnumAdapters1(i, &adapter);
                if (hr == Dxgi.ErrorNotFound) break;
                Com.ThrowIfFailed(hr, "IDXGIFactory1::EnumAdapters1");
                DxgiAdapterDesc1 desc;
                hr = adapter->GetDesc1(&desc);
                Com.Release(ref adapter);
                Com.ThrowIfFailed(hr, "IDXGIAdapter1::GetDesc1");
                adapters.Add(desc);
            }
        }
        finally
        {
            Com.Release(ref factory);
        }

        Assert.NotEmpty(adapters);
        Assert.All(adapters, adapter => Assert.NotEqual("", adapter.Name));
        // The system's software rasterizer is listed on every Windows since 8, the last adapter where there is a GPU.
        Assert.Contains(adapters, adapter => adapter.IsWarp);
    }

    [Fact]
    public void A_device_is_made_at_feature_level_11_0_and_isnt_lost()
    {
        var device = MakeDevice(out var context);
        try
        {
            Assert.Equal(D3DFeatureLevel.Level11_0, device->GetFeatureLevel());
            Assert.Equal(0, device->GetDeviceRemovedReason());
        }
        finally
        {
            Com.Release(ref context);
            Com.Release(ref device);
        }
    }

    [Fact]
    public void The_systems_compiler_compiles_Shader_Model_5_and_says_what_is_wrong_with_source_that_isnt_right()
    {
        foreach (var (entry, target) in new[] { ("vs", "vs_5_0"), ("ps", "ps_5_0") })
        {
            var code = D3DCompiler.Compile(Shaders, entry, target);
            try
            {
                // Compiled HLSL is a DXBC container.
                Assert.True(code->Bytes.StartsWith("DXBC"u8));
            }
            finally
            {
                Com.Release(ref code);
            }
        }

        var wrong = Assert.Throws<WindowsException>(() => D3DCompiler.Compile("float4 ps() : SV_Target { return nothing; }", "ps", "ps_5_0"));
        Assert.Contains("undeclared identifier 'nothing'", wrong.Message, StringComparison.Ordinal);
        Assert.True(wrong.HResult < 0);
    }

    [Fact]
    public void Instanced_quads_draw_into_a_texture_that_reads_back_as_drawn()
    {
        using var gpu = new Gpu();

        // The left half red, the right half blue: instances 1 and 2, the batch starting at 1.
        var pixels = gpu.Draw(baseInstance: 1, instanceCount: 2, startInstance: 0);

        for (var y = 0; y < Height; y++)
        {
            for (var x = 0; x < Width; x++) Assert.Equal(x < Width / 2 ? Red : Blue, pixels[(y * Width) + x]);
        }
    }

    [Fact]
    public void A_draws_start_instance_isnt_counted_in_SV_InstanceID_so_a_batch_starts_where_its_constant_buffer_says()
    {
        using var gpu = new Gpu();

        // Were the start instance counted, the one instance drawn would be instance 2, the blue right half.
        var pixels = gpu.Draw(baseInstance: 1, instanceCount: 1, startInstance: 1);

        for (var y = 0; y < Height; y++)
        {
            for (var x = 0; x < Width; x++) Assert.Equal(x < Width / 2 ? Red : Black, pixels[(y * Width) + x]);
        }
    }

    /// <summary>
    /// A device on the hardware driver if it does feature level 11_0, else on WARP, as the renderer will choose; the
    /// caller owns both.
    /// </summary>
    internal static ID3D11Device* MakeDevice(out ID3D11DeviceContext* context)
    {
        var wanted = D3DFeatureLevel.Level11_0;
        var failures = new List<string>();
        foreach (var type in new[] { D3DDriverType.Hardware, D3DDriverType.Warp })
        {
            ID3D11Device* device;
            ID3D11DeviceContext* immediate;
            D3DFeatureLevel level;
            var hr = D3D11.D3D11CreateDevice(null, type, 0, D3D11CreateDeviceFlags.BgraSupport, &wanted, 1, D3D11.SdkVersion, &device, &level, &immediate);
            if (hr >= 0)
            {
                context = immediate;
                return device;
            }
            failures.Add($"{type}: 0x{hr:X8}");
        }
        throw new InvalidOperationException($"No Direct3D 11 device at feature level 11_0: {string.Join(", ", failures)}.");
    }

    /// <summary>
    /// What a draw needs, made once: the device, the shaders, four instances (green over everything, red on the left
    /// half, blue on the right half, premultiplied half-transparent red over everything), the target and the copy read
    /// back through.
    /// </summary>
    internal sealed class Gpu : IDisposable
    {
        private ID3D11Device* _device;
        private ID3D11DeviceContext* _context;
        private ID3D11VertexShader* _vertexShader;
        private ID3D11PixelShader* _pixelShader;
        private ID3D11Buffer* _instances;
        private ID3D11ShaderResourceView* _instanceView;
        private ID3D11Buffer* _batch;
        private ID3D11RasterizerState* _rasterizer;
        private ID3D11Texture2D* _target;
        private ID3D11RenderTargetView* _targetView;
        private ID3D11Texture2D* _readBack;

        public Gpu()
        {
            try
            {
                _device = MakeDevice(out _context);
                MakeShaders();
                MakeInstances();
                MakeTargets();
                var batch = new D3D11BufferDesc { ByteWidth = 16, Usage = D3D11Usage.Default, BindFlags = D3D11Bind.ConstantBuffer };
                ID3D11Buffer* buffer;
                Com.ThrowIfFailed(_device->CreateBuffer(&batch, null, &buffer), "ID3D11Device::CreateBuffer (constant)");
                _batch = buffer;
                var rasterizer = new D3D11RasterizerDesc { FillMode = D3D11FillMode.Solid, CullMode = D3D11CullMode.None, DepthClipEnable = 1 };
                ID3D11RasterizerState* state;
                Com.ThrowIfFailed(_device->CreateRasterizerState(&rasterizer, &state), "ID3D11Device::CreateRasterizerState");
                _rasterizer = state;
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        private void MakeShaders()
        {
            var vertex = D3DCompiler.Compile(Shaders, "vs", "vs_5_0");
            var pixel = D3DCompiler.Compile(Shaders, "ps", "ps_5_0");
            try
            {
                ID3D11VertexShader* vertexShader;
                Com.ThrowIfFailed(_device->CreateVertexShader(vertex->GetBufferPointer(), vertex->GetBufferSize(), null, &vertexShader), "ID3D11Device::CreateVertexShader");
                _vertexShader = vertexShader;
                ID3D11PixelShader* pixelShader;
                Com.ThrowIfFailed(_device->CreatePixelShader(pixel->GetBufferPointer(), pixel->GetBufferSize(), null, &pixelShader), "ID3D11Device::CreatePixelShader");
                _pixelShader = pixelShader;
            }
            finally
            {
                Com.Release(ref vertex);
                Com.Release(ref pixel);
            }
        }

        private void MakeInstances()
        {
            // Bounds in clip space (left, bottom, right, top), then the color (red, green, blue, alpha).
            ReadOnlySpan<float> instances =
            [
                -1, -1, 1, 1, 0, 1, 0, 1,
                -1, -1, 0, 1, 1, 0, 0, 1,
                0, -1, 1, 1, 0, 0, 1, 1,
                -1, -1, 1, 1, 0.5f, 0, 0, 0.5f,
            ];
            var desc = new D3D11BufferDesc
            {
                ByteWidth = (uint)(instances.Length * sizeof(float)),
                Usage = D3D11Usage.Default,
                BindFlags = D3D11Bind.ShaderResource,
                MiscFlags = D3D11ResourceMisc.BufferStructured,
                StructureByteStride = 8 * sizeof(float),
            };
            fixed (float* data = instances)
            {
                var initial = new D3D11SubresourceData { SysMem = data };
                ID3D11Buffer* buffer;
                Com.ThrowIfFailed(_device->CreateBuffer(&desc, &initial, &buffer), "ID3D11Device::CreateBuffer (structured)");
                _instances = buffer;
            }
            var view = new D3D11ShaderResourceViewDesc { Format = DxgiFormat.Unknown, ViewDimension = D3DSrvDimension.Buffer, First = 0, Count = 4 };
            ID3D11ShaderResourceView* instanceView;
            Com.ThrowIfFailed(_device->CreateShaderResourceView((ID3D11Resource*)_instances, &view, &instanceView), "ID3D11Device::CreateShaderResourceView");
            _instanceView = instanceView;
        }

        private void MakeTargets()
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
                BindFlags = D3D11Bind.RenderTarget,
            };
            ID3D11Texture2D* texture;
            Com.ThrowIfFailed(_device->CreateTexture2D(&desc, null, &texture), "ID3D11Device::CreateTexture2D (target)");
            _target = texture;
            ID3D11RenderTargetView* view;
            Com.ThrowIfFailed(_device->CreateRenderTargetView((ID3D11Resource*)_target, null, &view), "ID3D11Device::CreateRenderTargetView");
            _targetView = view;

            desc.Usage = D3D11Usage.Staging;
            desc.BindFlags = D3D11Bind.None;
            desc.CpuAccessFlags = D3D11CpuAccess.Read;
            Com.ThrowIfFailed(_device->CreateTexture2D(&desc, null, &texture), "ID3D11Device::CreateTexture2D (read back)");
            _readBack = texture;
        }

        public ID3D11Device* Device => _device;

        public ID3D11DeviceContext* Context => _context;

        /// <summary>
        /// Clears the target to <paramref name="clear"/> (red, green, blue, alpha; black by default), draws with
        /// <paramref name="blend"/> (none: the shader's color replaces the target's), and reads it back, row by row.
        /// </summary>
        public uint[] Draw(uint baseInstance, uint instanceCount, uint startInstance, ID3D11BlendState* blend = null, ReadOnlySpan<float> clear = default)
        {
            var context = _context;
            var batch = stackalloc uint[4] { baseInstance, 0, 0, 0 };
            context->UpdateSubresource((ID3D11Resource*)_batch, 0, null, batch, 0, 0);

            var instanceView = _instanceView;
            var batchBuffer = _batch;
            var targetView = _targetView;
            context->IASetPrimitiveTopology(D3D11PrimitiveTopology.TriangleStrip);
            context->VSSetShader(_vertexShader, null, 0);
            context->PSSetShader(_pixelShader, null, 0);
            context->VSSetShaderResources(0, 1, &instanceView);
            context->VSSetConstantBuffers(0, 1, &batchBuffer);
            context->RSSetState(_rasterizer);
            var viewport = new D3D11Viewport { Width = Width, Height = Height, MaxDepth = 1 };
            context->RSSetViewports(1, &viewport);
            context->OMSetRenderTargets(1, &targetView, null);
            var color = stackalloc float[4] { 0, 0, 0, 1 };
            if (!clear.IsEmpty) clear.CopyTo(new Span<float>(color, 4));
            context->ClearRenderTargetView(targetView, color);
            context->OMSetBlendState(blend, null, 0xFFFFFFFF);
            context->DrawInstanced(4, instanceCount, 0, startInstance);

            context->CopyResource((ID3D11Resource*)_readBack, (ID3D11Resource*)_target);
            D3D11MappedSubresource mapped;
            Com.ThrowIfFailed(context->Map((ID3D11Resource*)_readBack, 0, D3D11Map.Read, 0, &mapped), "ID3D11DeviceContext::Map");
            var pixels = new uint[Width * Height];
            try
            {
                for (var y = 0; y < Height; y++)
                    new ReadOnlySpan<uint>((byte*)mapped.Data + (y * mapped.RowPitch), (int)Width).CopyTo(pixels.AsSpan((int)(y * Width)));
            }
            finally
            {
                context->Unmap((ID3D11Resource*)_readBack, 0);
            }
            context->ClearState();
            return pixels;
        }

        public void Dispose()
        {
            Com.Release(ref _readBack);
            Com.Release(ref _targetView);
            Com.Release(ref _target);
            Com.Release(ref _rasterizer);
            Com.Release(ref _batch);
            Com.Release(ref _instanceView);
            Com.Release(ref _instances);
            Com.Release(ref _pixelShader);
            Com.Release(ref _vertexShader);
            Com.Release(ref _context);
            Com.Release(ref _device);
        }
    }
}
