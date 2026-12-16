namespace Cis.Interop.Windows.Tests;

/// <summary>
/// The debug layer, which the renderer's tests run on to fail on any misuse it reports and on any object left alive:
/// both are shown here to be caught, so a check that passes is one that would have failed.
/// </summary>
public sealed unsafe class DebugLayerTests
{
    [Fact]
    public void The_message_struct_is_laid_out_as_the_Windows_headers_lay_it_out() => Assert.Equal(32, sizeof(D3D11Message));

    [Fact]
    public void A_misuse_is_stored_as_an_error_with_its_text()
    {
        using var layer = DebugDevice.Create();
        var desc = new D3D11Texture2DDesc
        {
            Width = 0,
            Height = 4,
            MipLevels = 1,
            ArraySize = 1,
            Format = DxgiFormat.B8G8R8A8Unorm,
            SampleDesc = new DxgiSampleDesc { Count = 1 },
            Usage = D3D11Usage.Default,
            BindFlags = D3D11Bind.ShaderResource,
        };
        ID3D11Texture2D* texture = null;
        Assert.True(layer.Device->CreateTexture2D(&desc, null, &texture) < 0);
        var messages = layer.Messages->Take(D3D11MessageSeverity.Warning);
        foreach (var message in messages) TestContext.Current.TestOutputHelper?.WriteLine(message.ToString());
        Assert.Contains(messages, m => m.Severity == D3D11MessageSeverity.Error && m.Text.Contains("Width", StringComparison.Ordinal));
        Assert.Empty(layer.Messages->Take(D3D11MessageSeverity.Message));
    }

    [Fact]
    public void An_object_left_alive_is_told_and_one_released_is_not()
    {
        using var layer = DebugDevice.Create();
        var desc = new D3D11Texture2DDesc
        {
            Width = 4,
            Height = 4,
            MipLevels = 1,
            ArraySize = 1,
            Format = DxgiFormat.B8G8R8A8Unorm,
            SampleDesc = new DxgiSampleDesc { Count = 1 },
            Usage = D3D11Usage.Default,
            BindFlags = D3D11Bind.ShaderResource,
        };
        ID3D11Texture2D* texture;
        Com.ThrowIfFailed(layer.Device->CreateTexture2D(&desc, null, &texture), "ID3D11Device::CreateTexture2D");
        layer.Messages->ClearStoredMessages();

        var alive = layer.LiveObjects();
        foreach (var message in alive) TestContext.Current.TestOutputHelper?.WriteLine($"With the texture held: {message}");
        Assert.Contains(alive, m => m.Text.Contains("ID3D11Texture2D", StringComparison.Ordinal));

        Com.Release(ref texture);
        alive = layer.LiveObjects();
        foreach (var message in alive) TestContext.Current.TestOutputHelper?.WriteLine($"With it released: {message}");
        Assert.DoesNotContain(alive, m => m.Text.Contains("ID3D11Texture2D", StringComparison.Ordinal));
        // What is left is the device itself, which the report is asked of.
        Assert.All(alive, m => Assert.True(DebugDevice.IsTheDevice(m), $"Still alive: {m}"));
    }

    /// <summary>A device on the debug layer, with its info queue and debug interface; skips when the layer isn't installed.</summary>
    private sealed class DebugDevice : IDisposable
    {
        private ID3D11Device* _device;
        private ID3D11DeviceContext* _context;
        private ID3D11InfoQueue* _messages;
        private ID3D11Debug* _debug;

        public ID3D11Device* Device => _device;

        public ID3D11InfoQueue* Messages => _messages;

        public static DebugDevice Create()
        {
            var wanted = D3DFeatureLevel.Level11_0;
            ID3D11Device* device;
            ID3D11DeviceContext* context;
            D3DFeatureLevel level;
            var hr = D3D11.D3D11CreateDevice(null, D3DDriverType.Hardware, 0, D3D11CreateDeviceFlags.BgraSupport | D3D11CreateDeviceFlags.Debug,
                &wanted, 1, D3D11.SdkVersion, &device, &level, &context);
            // DXGI_ERROR_SDK_COMPONENT_MISSING: the Graphics Tools aren't installed (CI's machines have them).
            if (hr == unchecked((int)0x887A002D)) Assert.Skip("The Direct3D 11 debug layer isn't installed.");
            Com.ThrowIfFailed(hr, "D3D11CreateDevice (debug)");
            var layer = new DebugDevice { _device = device, _context = context };
            var iid = ID3D11InfoQueue.Iid;
            ID3D11InfoQueue* messages;
            Com.ThrowIfFailed(((IUnknown*)device)->QueryInterface(&iid, (void**)&messages), "QueryInterface(ID3D11InfoQueue)");
            layer._messages = messages;
            iid = ID3D11Debug.Iid;
            ID3D11Debug* debug;
            Com.ThrowIfFailed(((IUnknown*)device)->QueryInterface(&iid, (void**)&debug), "QueryInterface(ID3D11Debug)");
            layer._debug = debug;
            messages->ClearStoredMessages();
            return layer;
        }

        /// <summary>The objects the app holds, as the debug layer tells them, the immediate context released first.</summary>
        public IReadOnlyList<DebugLayerMessage> LiveObjects()
        {
            _context->ClearState();
            _context->Flush();
            _messages->ClearStoredMessages();
            Com.ThrowIfFailed(_debug->ReportLiveDeviceObjects(D3D11ReportLiveObjects.Detail | D3D11ReportLiveObjects.IgnoreInternal),
                "ID3D11Debug::ReportLiveDeviceObjects");
            return _messages->Take(D3D11MessageSeverity.Message);
        }

        public static bool IsTheDevice(DebugLayerMessage message) =>
            message.Text.Contains("ID3D11Device", StringComparison.Ordinal) || message.Text.Contains("ID3D11Context", StringComparison.Ordinal);

        public void Dispose()
        {
            Com.Release(ref _debug);
            Com.Release(ref _messages);
            Com.Release(ref _context);
            Com.Release(ref _device);
        }
    }
}
