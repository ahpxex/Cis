using Cis.Interop.Linux;

namespace Cis.Rendering.OpenGL;

/// <summary>
/// <see cref="IGpuBackend"/> on OpenGL 4.5 core: commands go to the renderer's own context (<see cref="GLDevice"/>), in
/// the order the core gives them, and are sent to the GPU at the end of each frame.
/// </summary>
/// <remarks>
/// <para>
/// Every method makes the context current for its own calls when the renderer hasn't already (see
/// <see cref="GLDevice.Use"/>): the renderer does around each frame and read-back, so within them this costs nothing.
/// </para>
/// <para>
/// As on Metal, each frame in flight has buffers of its own the CPU writes through persistent, coherent mappings
/// (<see cref="GLBuffer"/>): the instances and clip nodes of its flushes, and the staged bytes of its uploads, which
/// textures are filled from as pixel unpack buffers so that the copy happens on the GPU's timeline. A fence at the end
/// of the frame tells when the slot's buffers are free to write again. Upload buffers of the core's own are buffers
/// mapped the same way, counted in <see cref="AllocatedBytes"/>.
/// </para>
/// <para>
/// A texture handle stands for the GL texture and, for render targets, a framebuffer with it attached. Handles carry a
/// generation, so one used after its release (a bug in the core) is caught as an exception rather than drawing with
/// whatever took its place. Released objects are deleted at once: GL keeps a deleted object's storage until the
/// commands already issued that use it are done.
/// </para>
/// <para>
/// Rows are numbered the same way in every texture, upload, read-back and pass: device row 0 is texture row 0. The
/// window's framebuffer is the exception, shown bottom row first; passes into it turn the rows over in the shader
/// (<see cref="Shaders"/>), so the frame copied into it is shown upright.
/// </para>
/// <para>
/// The pipelines are two programs (<see cref="Shaders"/>): blending draws with the uber-shader, replacing with a small
/// one for the instances the core replaces with. Each texture is bound to the shader's unit for its format, R8 or the
/// rest, with the other unit holding that one's empty texture, so llvmpipe sees as few pipeline states as the textures
/// read allow, and every pass ends with both units on their empty textures, so no texture a pass reads is still bound
/// when a later pass draws into it.
/// </para>
/// <para>
/// With a presenter, the window's framebuffer is a texture handle that is never released, with no texture to read.
/// The presenter is the backend's: it is disposed after the context and the window surface on it are destroyed.
/// </para>
/// </remarks>
internal sealed unsafe class GLBackend : IGpuBackend
{
    private const int Slots = 2;
    private const int HandleIndexBits = 24;
    // The staged bytes' offsets within the buffer: what the core aligns them to and more, for drivers that copy faster
    // from aligned rows.
    private const int StagingAlignment = 256;

    private readonly GLDevice _device;
    private readonly IGLPresenter? _presenter;
    private readonly FrameSlot[] _slots;
    private FrameSlot? _slot;
    private GpuTime _gpuTime;
    private bool _disposed;

    private Texture[] _textures = new Texture[64];
    private int _textureCount;
    private readonly Stack<int> _freeTextures = new();
    private nint _emptyTexture;
    // The RGBA texture bound to the image unit when the shader reads an R8 one or none.
    private nint _emptyImage;
    private readonly nint _drawable;
    // The program of the pipeline set last, and the textures on the shader's units (GL names).
    private uint _program;
    private uint _boundMask;
    private uint _boundImage;
    private long _textureBytes;

    private UploadBuffer[] _uploadBuffers = new UploadBuffer[16];
    private int _uploadBufferCount;
    private readonly Stack<int> _freeUploadBuffers = new();
    private long _uploadBufferBytes;

    // The instances and clip nodes of the flush being encoded: the buffers they were appended to, and where.
    private uint _instanceBuffer;
    private long _instanceOffset;
    private long _instanceBytes;
    private uint _clipBuffer;
    private long _clipOffset;
    private long _clipBytes;

    /// <param name="presenter">Where finished frames are shown, or null to draw offscreen; the backend owns it.</param>
    public GLBackend(GLDevice device, IGLPresenter? presenter = null)
    {
        _device = device;
        _presenter = presenter;
        using var current = device.Use();
        _slots = new FrameSlot[Slots];
        for (var i = 0; i < _slots.Length; i++) _slots[i] = new FrameSlot(device.StorageAlignment);
        _emptyTexture = CreateTexture(GpuFormat.R8, 1, 1, renderTarget: false);
        _emptyImage = CreateTexture(GpuFormat.Rgba8, 1, 1, renderTarget: false);
        // The window's framebuffer: the default framebuffer of the context, drawn into with its rows turned over.
        if (presenter is not null) _drawable = Add(texture: 0, framebuffer: 0, GpuFormat.Bgra8, bytes: 0, isDrawable: true);
        _device.ThrowIfDebugOutputComplained("the backend was set up");
    }

    public int FramesInFlight => Slots;

    public bool IsLost => _device.IsLost;

    public void MarkLost() => _device.MarkLost();

    /// <summary>Whether the context is a debug context, whose complaints fail the frame (<see cref="GLDevice.OnDebugContext"/>).</summary>
    public bool OnDebugContext => _device.OnDebugContext;

    /// <summary>
    /// The bytes of the GL objects this backend made and still holds: textures, upload buffers and the frames' buffers.
    /// Counted here rather than asked of the driver, which tells only through vendor extensions
    /// (<c>GL_NVX_gpu_memory_info</c>, <c>GL_ATI_meminfo</c>) and then for the whole device; what the driver keeps
    /// for itself on top, and the window's buffers, aren't counted.
    /// </summary>
    public long AllocatedBytes
    {
        get
        {
            var bytes = _textureBytes + _uploadBufferBytes;
            foreach (var slot in _slots) bytes += slot.Instances.Capacity + slot.Clips.Capacity + slot.Staging.Capacity;
            return bytes;
        }
    }

    /// <summary>The frames' staging buffers, into which each frame's staged uploads are copied.</summary>
    public long UploadBufferCapacity
    {
        get
        {
            long bytes = 0;
            foreach (var slot in _slots) bytes += slot.Staging.Capacity;
            return bytes;
        }
    }

    /// <summary>They are GL buffers, device memory where the device has its own.</summary>
    public bool CountsUploadBuffers => true;

    public nint EmptyTexture => _emptyTexture;

    public bool Presents => _presenter is not null;

    public nint CreateTexture(GpuFormat format, int width, int height, bool renderTarget)
    {
        var internalFormat = format switch
        {
            GpuFormat.R8 => GL.GL_R8,
            GpuFormat.Rgba8 or GpuFormat.Bgra8 => GL.GL_RGBA8,
            _ => throw new ArgumentOutOfRangeException(nameof(format), format, null),
        };
        using var current = _device.Use();
        uint texture = 0, framebuffer = 0;
        if (_device.IsCurrent)
        {
            GL.glCreateTextures(GL.GL_TEXTURE_2D, 1, &texture);
            GL.glTextureStorage2D(texture, 1, internalFormat, width, height);
            // The shader reads texels by index (texelFetch), but a texture is incomplete, and reads as black, unless
            // its filters need no more levels than it has.
            GL.glTextureParameteri(texture, GL.GL_TEXTURE_MIN_FILTER, GL.GL_NEAREST);
            GL.glTextureParameteri(texture, GL.GL_TEXTURE_MAG_FILTER, GL.GL_NEAREST);
            var error = GL.glGetError();
            if (error != GL.GL_NO_ERROR)
            {
                GL.glDeleteTextures(1, &texture);
                throw new InvalidOperationException($"OpenGL could not make a {width} x {height} {format} texture: {GL.ErrorName(error)}.");
            }
            if (renderTarget)
            {
                GL.glCreateFramebuffers(1, &framebuffer);
                GL.glNamedFramebufferTexture(framebuffer, GL.GL_COLOR_ATTACHMENT0, texture, 0);
                var status = GL.glCheckNamedFramebufferStatus(framebuffer, GL.GL_DRAW_FRAMEBUFFER);
                if (status != GL.GL_FRAMEBUFFER_COMPLETE)
                {
                    GL.glDeleteFramebuffers(1, &framebuffer);
                    GL.glDeleteTextures(1, &texture);
                    throw new InvalidOperationException($"OpenGL can't draw into a {width} x {height} {format} texture (framebuffer status 0x{status:X4}).");
                }
            }
        }
        // A lost context makes nothing; the handle stands for nothing until the renderer is made again.
        return Add(texture, framebuffer, format, (long)width * height * (format == GpuFormat.R8 ? 1 : 4), isDrawable: false);
    }

    /// <summary>Takes a texture and its framebuffer into a new handle, counting <paramref name="bytes"/> of memory.</summary>
    private nint Add(uint texture, uint framebuffer, GpuFormat format, long bytes, bool isDrawable)
    {
        _textureBytes += bytes;
        int index;
        if (_freeTextures.Count > 0)
        {
            index = _freeTextures.Pop();
        }
        else
        {
            if (_textureCount == _textures.Length) Array.Resize(ref _textures, _textures.Length * 2);
            index = _textureCount++;
            if (index >= 1 << HandleIndexBits) throw new InvalidOperationException("Too many textures.");
        }
        ref var entry = ref _textures[index];
        entry.Generation++;
        entry.Name = texture;
        entry.Framebuffer = framebuffer;
        entry.Format = format;
        entry.Bytes = bytes;
        entry.IsDrawable = isDrawable;
        entry.Live = true;
        return ((nint)entry.Generation << HandleIndexBits) | (index + 1);
    }

    public void ReleaseTexture(nint texture)
    {
        ref var entry = ref Find(texture);
        if (entry.IsDrawable) throw new InvalidOperationException("The window's framebuffer was released as a texture.");
        Delete(ref entry);
        _freeTextures.Push((int)(texture & ((1 << HandleIndexBits) - 1)) - 1);
    }

    private void Delete(ref Texture entry)
    {
        using var current = _device.Use();
        if (_device.IsCurrent)
        {
            var framebuffer = entry.Framebuffer;
            var name = entry.Name;
            if (framebuffer != 0) GL.glDeleteFramebuffers(1, &framebuffer);
            if (name != 0) GL.glDeleteTextures(1, &name);
            // Deleting a bound texture unbinds it, and a texture made later may take its name.
            if (name == _boundMask) _boundMask = 0;
            if (name == _boundImage) _boundImage = 0;
        }
        _textureBytes -= entry.Bytes;
        entry = entry with { Name = 0, Framebuffer = 0, Bytes = 0, Live = false };
    }

    /// <summary>The texture <paramref name="handle"/> stands for; throws if it was released, which is a bug in the caller.</summary>
    private ref Texture Find(nint handle)
    {
        var index = (int)(handle & ((1 << HandleIndexBits) - 1)) - 1;
        var generation = (int)(handle >> HandleIndexBits);
        if (index < 0 || index >= _textureCount || _textures[index].Generation != generation || !_textures[index].Live)
            throw new InvalidOperationException($"Texture handle 0x{handle:X} is not a texture of this backend, or was released.");
        return ref _textures[index];
    }

    /// <summary>A GL buffer the CPU writes through a persistent mapping, read by the upload that names it.</summary>
    public nint CreateUploadBuffer(long size)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(size);
        if (size > int.MaxValue) throw new ArgumentOutOfRangeException(nameof(size), size, "An upload buffer holds at most 2 GB.");
        using var current = _device.Use();
        if (!_device.IsCurrent) throw new InvalidOperationException("The OpenGL context was lost: no upload buffer can be made.");
        var buffer = GLBuffer.CreateMapped(size, "upload", out var contents);
        int index;
        if (_freeUploadBuffers.Count > 0)
        {
            index = _freeUploadBuffers.Pop();
        }
        else
        {
            if (_uploadBufferCount == _uploadBuffers.Length) Array.Resize(ref _uploadBuffers, _uploadBuffers.Length * 2);
            index = _uploadBufferCount++;
            if (index >= 1 << HandleIndexBits) throw new InvalidOperationException("Too many upload buffers.");
        }
        ref var entry = ref _uploadBuffers[index];
        entry.Generation++;
        entry.Name = buffer;
        entry.Contents = contents;
        entry.Size = size;
        _uploadBufferBytes += size;
        return ((nint)entry.Generation << HandleIndexBits) | (index + 1);
    }

    public Span<byte> UploadBufferContents(nint buffer)
    {
        ref var entry = ref FindUploadBuffer(buffer);
        return new Span<byte>(entry.Contents, (int)entry.Size);
    }

    public void ReleaseUploadBuffer(nint buffer)
    {
        ref var entry = ref FindUploadBuffer(buffer);
        using (var current = _device.Use())
        {
            // Deleting unmaps it; uploads already issued from it still read it.
            var name = entry.Name;
            if (_device.IsCurrent) GL.glDeleteBuffers(1, &name);
        }
        _uploadBufferBytes -= entry.Size;
        entry = entry with { Name = 0, Contents = null, Size = 0 };
        _freeUploadBuffers.Push((int)(buffer & ((1 << HandleIndexBits) - 1)) - 1);
    }

    private ref UploadBuffer FindUploadBuffer(nint handle)
    {
        var index = (int)(handle & ((1 << HandleIndexBits) - 1)) - 1;
        var generation = (int)(handle >> HandleIndexBits);
        if (index < 0 || index >= _uploadBufferCount || _uploadBuffers[index].Generation != generation || _uploadBuffers[index].Name == 0)
            throw new InvalidOperationException($"Upload buffer handle 0x{handle:X} is not a buffer of this backend, or was released.");
        return ref _uploadBuffers[index];
    }

    public bool BeginFrame(int slot)
    {
        using var current = _device.Use();
        if (!_device.IsCurrent || _device.CheckLost()) return false;
        // A frame begun but never submitted (an exception while encoding it) is ended: stamped and fenced.
        if (_slot is { IsEncoding: true }) _slot.End();
        _slot = _slots[slot];
        if (!_slot.WaitUntilDone(_device, ref _gpuTime)) return false;
        _slot.Begin();
        return true;
    }

    public bool TryAcquireDrawable(int width, int height, out nint texture)
    {
        texture = 0;
        if (_presenter is null) return false;
        using var current = _device.Use();
        if (!_device.IsCurrent) return false;
        // The window's buffers take the new size from the next one EGL takes, when the window is bound just below.
        if (_presenter.Width != width || _presenter.Height != height) _presenter.Resize(width, height);
        if (!_presenter.TryAcquire() || !_device.BindWindow()) return false;
        texture = _drawable;
        return true;
    }

    public void Upload(ReadOnlySpan<byte> staging, ReadOnlySpan<GpuUpload> uploads)
    {
        using var current = _device.Use();
        if (!_device.IsCurrent) return;
        var slot = _slot!;
        var stagingOffset = staging.Length > 0 ? slot.Staging.Append(staging) : 0;
        var stagingBuffer = slot.Staging.Handle;
        var bound = 0u;
        foreach (ref readonly var u in uploads)
        {
            ref var target = ref Find(u.Texture);
            var (format, bytesPerPixel) = target.Format switch
            {
                GpuFormat.R8 => (GL.GL_RED, 1),
                GpuFormat.Rgba8 => (GL.GL_RGBA, 4),
                _ => (GL.GL_BGRA, 4),
            };
            if (u.BytesPerRow % bytesPerPixel != 0)
                throw new InvalidOperationException($"An upload's rows are {u.BytesPerRow} bytes apart, not a whole number of {bytesPerPixel}-byte pixels.");
            var buffer = u.Buffer != 0 ? FindUploadBuffer(u.Buffer).Name : stagingBuffer;
            var offset = u.Buffer != 0 ? 0 : stagingOffset + u.Offset;
            if (buffer != bound) GL.glBindBuffer(GL.GL_PIXEL_UNPACK_BUFFER, bound = buffer);
            GL.glPixelStorei(GL.GL_UNPACK_ROW_LENGTH, u.BytesPerRow / bytesPerPixel);
            // With a pixel unpack buffer bound, the pointer is an offset into it.
            GL.glTextureSubImage2D(target.Name, 0, u.Region.X, u.Region.Y, u.Region.Width, u.Region.Height, format, GL.GL_UNSIGNED_BYTE, (void*)offset);
        }
        GL.glBindBuffer(GL.GL_PIXEL_UNPACK_BUFFER, 0);
        GL.glPixelStorei(GL.GL_UNPACK_ROW_LENGTH, 0);
    }

    public void SetDrawData(ReadOnlySpan<GpuInstance> instances, ReadOnlySpan<GpuClip> clips)
    {
        using var current = _device.Use();
        if (!_device.IsCurrent) return;
        var slot = _slot!;
        _instanceOffset = slot.Instances.Append(instances);
        _instanceBuffer = slot.Instances.Handle;
        _instanceBytes = (long)instances.Length * GpuInstance.Size;
        _clipOffset = slot.Clips.Append(clips);
        _clipBuffer = slot.Clips.Handle;
        _clipBytes = (long)clips.Length * GpuClip.Size;
    }

    public void BeginPass(nint target, int width, int height, bool clear)
    {
        using var current = _device.Use();
        if (!_device.IsCurrent) return;
        ref var entry = ref Find(target);
        if (!entry.IsDrawable && entry.Framebuffer == 0) throw new InvalidOperationException("A pass draws into a texture that isn't a render target.");
        GL.glBindFramebuffer(GL.GL_DRAW_FRAMEBUFFER, entry.Framebuffer);
        if (clear)
        {
            var transparent = stackalloc float[4];
            GL.glClearNamedFramebufferfv(entry.Framebuffer, GL.GL_COLOR, 0, transparent);
        }
        GL.glViewport(0, 0, width, height);
        foreach (var program in (ReadOnlySpan<uint>)[_device.Program, _device.ReplacingProgram])
        {
            GL.glProgramUniform2f(program, Shaders.TargetSizeUniform, width, height);
            GL.glProgramUniform1i(program, Shaders.FlipRowsUniform, entry.IsDrawable ? 1 : 0);
        }
        GL.glProgramUniform1f(_device.ReplacingProgram, Shaders.CornerRadiusUniform, entry.IsDrawable ? _presenter!.CornerRadius : 0);
        // The vertex stage reads each instance's bounds and offset as attributes, one element per instance; the
        // fragment stage reads the whole instance and the clip nodes from storage blocks over the same bytes.
        if (_instanceBytes > 0)
        {
            GL.glVertexArrayVertexBuffer(_device.VertexArray, 0, _instanceBuffer, (nint)_instanceOffset, GpuInstance.Size);
            GL.glBindBufferRange(GL.GL_SHADER_STORAGE_BUFFER, Shaders.InstanceBinding, _instanceBuffer, (nint)_instanceOffset, (nint)_instanceBytes);
        }
        GL.glBindBufferRange(GL.GL_SHADER_STORAGE_BUFFER, Shaders.ClipBinding, _clipBuffer, (nint)_clipOffset, (nint)_clipBytes);
    }

    public void SetPipeline(bool replace)
    {
        using var current = _device.Use();
        if (!_device.IsCurrent) return;
        _program = replace ? _device.ReplacingProgram : _device.Program;
        GL.glUseProgram(_program);
        if (replace) GL.glDisable(GL.GL_BLEND);
        else GL.glEnable(GL.GL_BLEND);
    }

    public void SetTexture(nint texture)
    {
        using var current = _device.Use();
        if (!_device.IsCurrent) return;
        ref readonly var entry = ref Find(texture);
        var mask = entry.Format == GpuFormat.R8;
        BindTextures(mask ? entry.Name : Find(_emptyTexture).Name, mask ? Find(_emptyImage).Name : entry.Name);
    }

    /// <summary>Binds <paramref name="mask"/> and <paramref name="image"/> (GL names) to the shader's units, where they aren't already.</summary>
    private void BindTextures(uint mask, uint image)
    {
        if (mask != _boundMask) GL.glBindTextureUnit(Shaders.MaskUnit, _boundMask = mask);
        if (image != _boundImage) GL.glBindTextureUnit(Shaders.ImageUnit, _boundImage = image);
    }

    public void Draw(int start, int count)
    {
        using var current = _device.Use();
        if (!_device.IsCurrent) return;
        // The vertex attributes start at the base instance; gl_InstanceID doesn't, so the shader is told it too.
        GL.glProgramUniform1ui(_program, Shaders.BaseInstanceUniform, (uint)start);
        GL.glDrawArraysInstancedBaseInstance(GL.GL_TRIANGLE_STRIP, 0, 4, count, (uint)start);
    }

    public void EndPass()
    {
        using var current = _device.Use();
        if (!_device.IsCurrent) return;
        // The next pass may draw into the texture this one read: bound to a unit the shader samples, that would be a
        // feedback loop, undefined even if the texel isn't read.
        BindTextures(Find(_emptyTexture).Name, Find(_emptyImage).Name);
    }

    public void Submit(bool present)
    {
        using var current = _device.Use();
        if (!_device.IsCurrent) return;
        _slot!.End();
        if (present)
        {
            _presenter!.Presenting();
            // Swapping sends the queued work to the GPU, as glFlush would.
            var swapped = _device.Swap();
            _device.UnbindWindow();
            if (!swapped) return;
        }
        else
        {
            GL.glFlush();
        }
        if (_device.CheckLost()) return;
        _device.ThrowIfDebugOutputComplained(present ? "a frame was presented" : "a frame was submitted");
    }

    public GpuTime GpuTimeSpent => _gpuTime;

    public bool FinishFrames()
    {
        using var current = _device.Use();
        if (!_device.IsCurrent) return false;
        var done = true;
        foreach (var slot in _slots) done &= slot.WaitUntilDone(_device, ref _gpuTime);
        return done && !_device.CheckLost();
    }

    public bool TryReadPixels(nint texture, int width, int height, Span<byte> destination)
    {
        using var current = _device.Use();
        if (!_device.IsCurrent) return false;
        ref var entry = ref Find(texture);
        if (entry.IsDrawable || entry.Format != GpuFormat.Bgra8) throw new InvalidOperationException("Only BGRA textures are read back.");
        var bytes = width * height * 4;
        fixed (byte* pixels = destination)
        {
            // Reading waits for the GPU to finish the drawing before it.
            GL.glGetTextureSubImage(entry.Name, 0, 0, 0, 0, width, height, 1, GL.GL_BGRA, GL.GL_UNSIGNED_BYTE, bytes, pixels);
        }
        if (_device.CheckLost()) return false;
        _device.ThrowIfDebugOutputComplained("a frame was read back");
        return true;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        using (var current = _device.Use())
        {
            if (_device.IsCurrent)
            {
                foreach (var slot in _slots)
                {
                    slot.WaitUntilDone(_device, ref _gpuTime);
                    slot.Dispose();
                }
                for (var i = 0; i < _textureCount; i++)
                {
                    if (_textures[i].Live) Delete(ref _textures[i]);
                }
                for (var i = 0; i < _uploadBufferCount; i++)
                {
                    var name = _uploadBuffers[i].Name;
                    if (name != 0) GL.glDeleteBuffers(1, &name);
                    _uploadBuffers[i] = default;
                }
            }
        }
        _textureCount = _uploadBufferCount = 0;
        _textureBytes = _uploadBufferBytes = 0;
        _emptyTexture = _emptyImage = 0;
        _program = _boundMask = _boundImage = 0;
        // Every object this backend made on the context is deleted above, so the context can go on to the next renderer
        // as it was made; the window surface goes first, before the presenter destroys the window it was made on.
        _device.Dispose();
        _presenter?.Dispose();
    }

    private struct Texture
    {
        public uint Name;
        public uint Framebuffer;
        public GpuFormat Format;
        public long Bytes;
        public int Generation;
        public bool IsDrawable;
        public bool Live;
    }

    private struct UploadBuffer
    {
        public uint Name;
        public byte* Contents;
        public long Size;
        public int Generation;
    }

    /// <summary>
    /// One frame in flight: its buffers, the fence that tells when the GPU is done with them, and the timestamps the
    /// GPU writes at the frame's start and end.
    /// </summary>
    /// <remarks>
    /// Two timestamps (<c>glQueryCounter</c>) rather than a time-elapsed query around the frame, as Direct3D 11's
    /// backend stamps its frames: each is written where it is in the command stream, and no query is left active
    /// between frames. (A time-elapsed query begun with the frame came back from llvmpipe as days for a frame of
    /// microseconds.)
    /// </remarks>
    private sealed class FrameSlot : IDisposable
    {
        public readonly GLBuffer Instances;
        public readonly GLBuffer Clips;
        public readonly GLBuffer Staging;
        private nint _fence;
        private uint _start;
        private uint _end;
        private bool _encoding;
        private bool _timed;

        public FrameSlot(int storageAlignment)
        {
            Instances = new GLBuffer("instance", storageAlignment);
            Clips = new GLBuffer("clip", storageAlignment);
            Staging = new GLBuffer("staging", StagingAlignment);
            var queries = stackalloc uint[2];
            GL.glCreateQueries(GL.GL_TIMESTAMP, 2, queries);
            _start = queries[0];
            _end = queries[1];
        }

        /// <summary>Whether the slot's frame was begun and not yet ended.</summary>
        public bool IsEncoding => _encoding;

        /// <summary>Rewinds the slot's buffers, which the GPU is done with, and stamps the frame's start.</summary>
        public void Begin()
        {
            Instances.Rewind();
            Clips.Rewind();
            Staging.Rewind();
            GL.glQueryCounter(_start, GL.GL_TIMESTAMP);
            _encoding = true;
        }

        /// <summary>Stamps the frame's end and fences its work.</summary>
        public void End()
        {
            GL.glQueryCounter(_end, GL.GL_TIMESTAMP);
            _timed = _encoding;
            _encoding = false;
            if (_fence != 0) GL.glDeleteSync(_fence);
            _fence = GL.glFenceSync(GL.GL_SYNC_GPU_COMMANDS_COMPLETE, 0);
        }

        /// <summary>
        /// Waits for the slot's last frame, adding the time the GPU took for it to <paramref name="gpu"/>; false if the
        /// context was lost while waiting.
        /// </summary>
        public bool WaitUntilDone(GLDevice device, ref GpuTime gpu)
        {
            if (_encoding) End();
            if (_fence == 0) return true;
            // The first wait sends what is queued, so the fence can be reached; the later ones only wait. Each waits
            // a while at most, so that a reset is noticed rather than waited on for ever.
            var flags = GL.GL_SYNC_FLUSH_COMMANDS_BIT;
            while (true)
            {
                var result = GL.glClientWaitSync(_fence, flags, 100_000_000);
                if (result is GL.GL_ALREADY_SIGNALED or GL.GL_CONDITION_SATISFIED) break;
                if (result != GL.GL_TIMEOUT_EXPIRED || device.CheckLost())
                {
                    device.MarkLost();
                    return false;
                }
                flags = 0;
            }
            GL.glDeleteSync(_fence);
            _fence = 0;
            // Both stamps came before the fence, so their results are there.
            ulong start = 0, end = 0;
            if (_timed)
            {
                GL.glGetQueryObjectui64v(_start, GL.GL_QUERY_RESULT, &start);
                GL.glGetQueryObjectui64v(_end, GL.GL_QUERY_RESULT, &end);
            }
            gpu = _timed && end >= start
                ? new GpuTime(gpu.Frames + 1, gpu.Milliseconds + ((end - start) / 1e6))
                : gpu with { Frames = gpu.Frames + 1 };
            _timed = false;
            return true;
        }

        public void Dispose()
        {
            if (_fence != 0) GL.glDeleteSync(_fence);
            _fence = 0;
            var queries = stackalloc uint[] { _start, _end };
            if (_start != 0) GL.glDeleteQueries(2, queries);
            _start = _end = 0;
            Instances.Dispose();
            Clips.Dispose();
            Staging.Dispose();
        }
    }
}
