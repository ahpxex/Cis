using Cis.Interop.ObjC;

namespace Cis.Rendering.Metal;

/// <summary>
/// The objects every renderer on a device shares: the device, a command queue and the compiled pipelines. Compiling
/// the shader takes tens of milliseconds, so it happens once per device, not per window.
/// </summary>
/// <remarks>
/// Renderers acquire the context and release it when disposed. The shared context outlives its renderers so the next
/// window starts without recompiling, unless the device was lost: then it is released with its last renderer and the
/// next <see cref="Acquire"/> builds a new one on whatever device the system offers.
/// </remarks>
internal sealed unsafe class MetalContext
{
    private static readonly Lock s_lock = new();
    private static MetalContext? s_shared;

    private int _users;
    private bool _released;
    private volatile bool _lost;

    private MetalContext(nint device, nint queue, nint library, nint blend, nint replace, nint dummyTexture)
    {
        Device = device;
        Queue = queue;
        Library = library;
        BlendPipeline = blend;
        ReplacePipeline = replace;
        DummyTexture = dummyTexture;
    }

    public nint Device { get; }
    public nint Queue { get; }
    public nint Library { get; }

    /// <summary>Source-over blending of premultiplied colors.</summary>
    public nint BlendPipeline { get; }

    /// <summary>Writes the fragment's color, ignoring what was there (backgrounds, presenting).</summary>
    public nint ReplacePipeline { get; }

    /// <summary>A 1x1 texture bound when a draw reads none, so the shader's texture slot is never empty.</summary>
    public nint DummyTexture { get; }

    /// <summary>Set once a command buffer on this device failed; renderers then report the device as lost.</summary>
    /// <remarks>Read without the lock by renderers on any thread.</remarks>
    public bool IsLost => _lost;

    /// <summary>Whether the system has a Metal device.</summary>
    public static bool IsSupported
    {
        get
        {
            lock (s_lock)
            {
                if (s_shared is { IsLost: false }) return true;
            }
            Frameworks.EnsureMetalLoaded();
            var device = MetalMsg.MTLCreateSystemDefaultDevice();
            if (device == 0) return false;
            ObjCRuntime.objc_release(device);
            return true;
        }
    }

    /// <summary>Returns the shared context, creating it if needed, or null when there is no Metal device.</summary>
    public static MetalContext? Acquire()
    {
        lock (s_lock)
        {
            if (s_shared is not { IsLost: false })
            {
                if (s_shared is { _users: 0 } lost) lost.ReleaseObjects();
                s_shared = Create();
                if (s_shared is null) return null;
            }
            s_shared._users++;
            return s_shared;
        }
    }

    public void Release()
    {
        lock (s_lock)
        {
            _users--;
            if (_users == 0 && IsLost)
            {
                ReleaseObjects();
                if (ReferenceEquals(s_shared, this)) s_shared = null;
            }
        }
    }

    public void MarkLost()
    {
        lock (s_lock) _lost = true;
    }

    internal void ReleaseObjects()
    {
        if (_released) return;
        _released = true;
        foreach (var handle in (ReadOnlySpan<nint>)[DummyTexture, ReplacePipeline, BlendPipeline, Library, Queue, Device])
            ObjCRuntime.objc_release(handle);
    }

    internal static MetalContext? Create()
    {
        Frameworks.EnsureMetalLoaded();
        var device = MetalMsg.MTLCreateSystemDefaultDevice();
        if (device == 0) return null;
        using var pool = AutoreleasePool.Push();
        var queue = Msg.Send(device, Sel.Get("newCommandQueue"));
        var library = Compile(device);
        var blend = CreatePipeline(device, library, blending: true);
        var replace = CreatePipeline(device, library, blending: false);
        var dummy = NewTexture(device, MTL.PixelFormatR8Unorm, 1, 1, MTL.TextureUsageShaderRead);
        return new MetalContext(device, queue, library, blend, replace, dummy);
    }

    /// <summary>Creates a private (GPU-only) 2D texture.</summary>
    public static nint NewTexture(nint device, nint pixelFormat, int width, int height, nint usage)
    {
        var descriptor = Msg.Send(ObjCRuntime.GetClass("MTLTextureDescriptor"),
            Sel.Get("texture2DDescriptorWithPixelFormat:width:height:mipmapped:"), pixelFormat, width, height, false);
        Msg.SendVoid(descriptor, Sel.Get("setUsage:"), usage);
        Msg.SendVoid(descriptor, Sel.Get("setStorageMode:"), MTL.StorageModePrivate);
        var texture = Msg.Send(device, Sel.Get("newTextureWithDescriptor:"), descriptor);
        if (texture == 0) throw new InvalidOperationException($"Metal could not create a {width}x{height} texture.");
        return texture;
    }

    public nint NewTexture(nint pixelFormat, int width, int height, nint usage) => NewTexture(Device, pixelFormat, width, height, usage);

    /// <summary>Compiles the renderer's shaders. A failure is a bug in <see cref="Shaders.Source"/>.</summary>
    public static nint Compile(nint device)
    {
        nint error = 0;
        var library = Msg.Send(device, Sel.Get("newLibraryWithSource:options:error:"), NSString.Create(Shaders.Source), 0, &error);
        if (library == 0) throw new InvalidOperationException("The Metal shaders failed to compile: " + Describe(error));
        return library;
    }

    private static nint CreatePipeline(nint device, nint library, bool blending)
    {
        var descriptor = Msg.Send(Msg.Send(ObjCRuntime.GetClass("MTLRenderPipelineDescriptor"), Sel.Get("alloc")), Sel.Get("init"));
        try
        {
            var vertex = Msg.Send(library, Sel.Get("newFunctionWithName:"), NSString.Create(Shaders.VertexFunction));
            var fragment = Msg.Send(library, Sel.Get("newFunctionWithName:"), NSString.Create(Shaders.FragmentFunction));
            Msg.SendVoid(descriptor, Sel.Get("setVertexFunction:"), vertex);
            Msg.SendVoid(descriptor, Sel.Get("setFragmentFunction:"), fragment);
            ObjCRuntime.objc_release(vertex);
            ObjCRuntime.objc_release(fragment);
            var attachment = Msg.Send(Msg.Send(descriptor, Sel.Get("colorAttachments")), Sel.Get("objectAtIndexedSubscript:"), 0);
            Msg.SendVoid(attachment, Sel.Get("setPixelFormat:"), MTL.PixelFormatBGRA8Unorm);
            if (blending)
            {
                Msg.SendVoid(attachment, Sel.Get("setBlendingEnabled:"), true);
                Msg.SendVoid(attachment, Sel.Get("setSourceRGBBlendFactor:"), MTL.BlendFactorOne);
                Msg.SendVoid(attachment, Sel.Get("setSourceAlphaBlendFactor:"), MTL.BlendFactorOne);
                Msg.SendVoid(attachment, Sel.Get("setDestinationRGBBlendFactor:"), MTL.BlendFactorOneMinusSourceAlpha);
                Msg.SendVoid(attachment, Sel.Get("setDestinationAlphaBlendFactor:"), MTL.BlendFactorOneMinusSourceAlpha);
            }
            nint error = 0;
            var pipeline = Msg.Send(device, Sel.Get("newRenderPipelineStateWithDescriptor:error:"), descriptor, &error);
            if (pipeline == 0) throw new InvalidOperationException("Metal could not create the render pipeline: " + Describe(error));
            return pipeline;
        }
        finally
        {
            ObjCRuntime.objc_release(descriptor);
        }
    }

    public static string Describe(nint error) =>
        error == 0 ? "no error information" : NSString.ToManaged(Msg.Send(error, Sel.Get("localizedDescription")));
}
