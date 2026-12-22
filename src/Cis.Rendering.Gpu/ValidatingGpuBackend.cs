using System.Diagnostics.CodeAnalysis;

namespace Cis.Rendering;

/// <summary>
/// An <see cref="IGpuBackend"/> that checks the core keeps the interface's contract with the backend it wraps, and
/// throws where it doesn't: what one graphics API forgives, another turns into missing pixels with no error (Direct3D
/// 11 silently binds nothing in place of a texture that is also the target), so tests run every backend through it.
/// </summary>
/// <remarks>
/// It checks that handles are live (made and not yet released), that a frame is begun before it encodes and passes
/// are begun before they draw and never nest, that each pass binds a pipeline and a texture before its first draw,
/// that no pass reads the texture it draws into, that draws stay within the flush's instances, that the instances
/// drawn replacing are of the kinds <see cref="IGpuBackend.SetPipeline"/> allows, and that uploads and draw data come
/// between passes. The sets of live handles, and what is kept of each flush's instances, stop growing once the renderer
/// has made the most it keeps, so steady-state frames allocate nothing here either.
/// </remarks>
internal sealed class ValidatingGpuBackend(IGpuBackend inner) : IGpuBackend
{
    // The kinds of the instances that may be drawn replacing.
    private const uint FullSolid = (uint)CoverageKind.Full | ((uint)PaintKind.Solid << 8);
    private const uint FullTexture = (uint)CoverageKind.Full | ((uint)PaintKind.Texture << 8);

    private readonly HashSet<nint> _textures = new();
    private readonly HashSet<nint> _uploadBuffers = new();
    private bool _inFrame;
    private bool _inPass;
    private nint _target;
    private bool _pipelineSet;
    private bool _replacing;
    // Whether each instance of the flush may be drawn replacing.
    private bool[] _replaceable = [];
    private nint _texture;
    private int _instanceCount = -1;
    // The display's image for this frame, live until the frame is submitted.
    private nint _drawable;

    public int FramesInFlight => inner.FramesInFlight;

    public bool IsLost => inner.IsLost;

    public void MarkLost() => inner.MarkLost();

    public long AllocatedBytes => inner.AllocatedBytes;

    public long UploadBufferCapacity => inner.UploadBufferCapacity;

    public bool CountsUploadBuffers => inner.CountsUploadBuffers;

    public nint EmptyTexture
    {
        get
        {
            var texture = inner.EmptyTexture;
            _textures.Add(texture);
            return texture;
        }
    }

    public bool Presents => inner.Presents;

    public GpuTime GpuTimeSpent => inner.GpuTimeSpent;

    public nint CreateTexture(GpuFormat format, int width, int height, bool renderTarget)
    {
        if (width <= 0 || height <= 0) Fail($"a texture of {width} x {height} pixels was asked for");
        var texture = inner.CreateTexture(format, width, height, renderTarget);
        if (texture == 0) Fail("the backend made a texture whose handle is 0");
        if (!_textures.Add(texture)) Fail($"the backend gave texture 0x{texture:X} while it was still live");
        return texture;
    }

    public void ReleaseTexture(nint texture)
    {
        if (texture == inner.EmptyTexture) Fail("the empty texture, which the backend owns, was released");
        if (!_textures.Remove(texture)) Fail($"texture 0x{texture:X} was released when it wasn't live");
        if (_inPass && (texture == _target || texture == _texture)) Fail($"texture 0x{texture:X} was released while its pass was encoded");
        inner.ReleaseTexture(texture);
    }

    public nint CreateUploadBuffer(long size)
    {
        if (size <= 0) Fail($"an upload buffer of {size} bytes was asked for");
        var buffer = inner.CreateUploadBuffer(size);
        if (!_uploadBuffers.Add(buffer)) Fail($"the backend gave upload buffer 0x{buffer:X} while it was still live");
        return buffer;
    }

    public Span<byte> UploadBufferContents(nint buffer)
    {
        if (!_uploadBuffers.Contains(buffer)) Fail($"upload buffer 0x{buffer:X} was written when it wasn't live");
        return inner.UploadBufferContents(buffer);
    }

    public void ReleaseUploadBuffer(nint buffer)
    {
        if (!_uploadBuffers.Remove(buffer)) Fail($"upload buffer 0x{buffer:X} was released when it wasn't live");
        inner.ReleaseUploadBuffer(buffer);
    }

    public bool BeginFrame(int slot)
    {
        if (_inFrame) Fail("a frame was begun before the last one was submitted");
        if (slot < 0 || slot >= inner.FramesInFlight) Fail($"frame slot {slot} is outside the backend's {inner.FramesInFlight}");
        _instanceCount = -1;
        var begun = inner.BeginFrame(slot);
        // A frame that can't begin (the device failed) is not encoded.
        _inFrame = begun;
        return begun;
    }

    public bool TryAcquireDrawable(int width, int height, out nint texture)
    {
        RequireFrame("a drawable was acquired");
        if (_inPass) Fail("a drawable was acquired inside a pass");
        if (!inner.TryAcquireDrawable(width, height, out texture)) return false;
        // The drawable is the backend's, live for this frame only: it is drawn into but never released by the core.
        _textures.Add(texture);
        _drawable = texture;
        return true;
    }

    public void Upload(ReadOnlySpan<byte> staging, ReadOnlySpan<GpuUpload> uploads)
    {
        RequireFrame("pixels were uploaded");
        if (_inPass) Fail("pixels were uploaded inside a pass");
        foreach (ref readonly var u in uploads)
        {
            RequireTexture(u.Texture, "an upload");
            if (u.Region.Width <= 0 || u.Region.Height <= 0) Fail($"an upload's region {u.Region} is empty");
            if (u.Buffer != 0)
            {
                if (!_uploadBuffers.Contains(u.Buffer)) Fail($"an upload reads upload buffer 0x{u.Buffer:X}, which isn't live");
            }
            else if (u.Offset < 0 || (long)u.Offset + ((long)u.BytesPerRow * (u.Region.Height - 1)) > staging.Length)
            {
                Fail($"an upload reads {u.Region.Height} rows {u.BytesPerRow} bytes apart from offset {u.Offset} of {staging.Length} staged bytes");
            }
        }
        inner.Upload(staging, uploads);
    }

    public void SetDrawData(ReadOnlySpan<GpuInstance> instances, ReadOnlySpan<GpuClip> clips)
    {
        RequireFrame("draw data was set");
        if (_inPass) Fail("draw data was set inside a pass");
        if (clips.Length == 0) Fail("draw data was set with no clip node, which the shader reads even when no instance does");
        _instanceCount = instances.Length;
        if (_replaceable.Length < instances.Length) Array.Resize(ref _replaceable, Math.Max(instances.Length, _replaceable.Length * 2));
        for (var i = 0; i < instances.Length; i++)
        {
            ref readonly var instance = ref instances[i];
            _replaceable[i] = instance.Clip < 0
                && instance.Kind is FullSolid or FullTexture;
        }
        inner.SetDrawData(instances, clips);
    }

    public void BeginPass(nint target, int width, int height, bool clear)
    {
        RequireFrame("a pass was begun");
        if (_inPass) Fail("a pass was begun inside another");
        if (_instanceCount < 0) Fail("a pass was begun before the flush's draw data was set");
        RequireTexture(target, "a pass's target");
        if (width <= 0 || height <= 0) Fail($"a pass of {width} x {height} pixels was begun");
        _inPass = true;
        _target = target;
        _pipelineSet = false;
        _texture = 0;
        inner.BeginPass(target, width, height, clear);
    }

    public void SetPipeline(bool replace)
    {
        if (!_inPass) Fail("a pipeline was set outside a pass");
        _pipelineSet = true;
        _replacing = replace;
        inner.SetPipeline(replace);
    }

    public void SetTexture(nint texture)
    {
        if (!_inPass) Fail("a texture was bound outside a pass");
        RequireTexture(texture, "a pass's input");
        if (texture == _target) Fail($"a pass reads texture 0x{texture:X}, which it draws into");
        _texture = texture;
        inner.SetTexture(texture);
    }

    public void Draw(int start, int count)
    {
        if (!_inPass) Fail("a draw came outside a pass");
        if (!_pipelineSet) Fail("a pass drew before it set a pipeline");
        if (_texture == 0) Fail("a pass drew before it bound a texture");
        if (count <= 0 || start < 0 || start + count > _instanceCount)
            Fail($"a draw of instances {start} to {start + count} is outside the flush's {_instanceCount}");
        if (_replacing)
        {
            for (var i = start; i < start + count; i++)
            {
                if (!_replaceable[i]) Fail($"instance {i}, drawn replacing, isn't an unclipped full-coverage solid or texture paint");
            }
        }
        inner.Draw(start, count);
    }

    public void EndPass()
    {
        if (!_inPass) Fail("a pass was ended that wasn't begun");
        _inPass = false;
        _target = 0;
        _texture = 0;
        inner.EndPass();
    }

    public void Submit(bool present)
    {
        RequireFrame("a frame was submitted");
        if (_inPass) Fail("a frame was submitted inside a pass");
        if (present && _drawable == 0) Fail("a frame was presented without a drawable");
        _inFrame = false;
        if (_drawable != 0) _textures.Remove(_drawable);
        _drawable = 0;
        inner.Submit(present);
    }

    public bool FinishFrames()
    {
        if (_inFrame) Fail("frames were waited for while one was being encoded");
        return inner.FinishFrames();
    }

    public bool TryReadPixels(nint texture, int width, int height, Span<byte> destination)
    {
        if (_inFrame) Fail("pixels were read back while a frame was being encoded");
        RequireTexture(texture, "a read back");
        if (destination.Length < (long)width * height * 4) Fail($"{destination.Length} bytes can't hold {width} x {height} pixels");
        return inner.TryReadPixels(texture, width, height, destination);
    }

    public void Dispose()
    {
        if (_inFrame) Fail("the backend was disposed while a frame was being encoded");
        inner.Dispose();
    }

    private void RequireFrame(string what)
    {
        if (!_inFrame) Fail($"{what} outside a frame");
    }

    private void RequireTexture(nint texture, string use)
    {
        if (!_textures.Contains(texture)) Fail($"{use} names texture 0x{texture:X}, which isn't live");
    }

    [DoesNotReturn]
    private static void Fail(string what) => throw new InvalidOperationException($"The GPU renderer broke its backend's contract: {what}.");
}
