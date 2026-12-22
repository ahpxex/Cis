using Cis.Graphics.Rasterization;

namespace Cis.Rendering;

/// <summary>The pixel formats of the textures <see cref="GpuRenderer"/> asks a backend for.</summary>
internal enum GpuFormat
{
    /// <summary>One byte of coverage a pixel: glyph and path masks.</summary>
    R8,

    /// <summary>Premultiplied R, G, B, A bytes: bitmaps and color glyphs.</summary>
    Rgba8,

    /// <summary>Premultiplied B, G, R, A bytes: the frame, layers and video pictures.</summary>
    Bgra8,
}

/// <summary>
/// A copy into <see cref="Region"/> of <see cref="Texture"/> at the next flush, rows <see cref="BytesPerRow"/> apart:
/// from the start of <see cref="Buffer"/>, an upload buffer of the backend's, or when it is 0 from the flush's staging
/// bytes at <see cref="Offset"/>.
/// </summary>
internal readonly record struct GpuUpload(nint Texture, PixelRect Region, int Offset, int BytesPerRow, nint Buffer);

/// <summary>Frames finished by the GPU and the milliseconds it spent on them.</summary>
internal readonly record struct GpuTime(int Frames, double Milliseconds);

/// <summary>
/// What a frame asked of the GPU: render passes, draw calls, instances, pixels shaded (the area of the quads drawn,
/// which the shader runs on whether or not they change) and bytes uploaded.
/// </summary>
internal readonly record struct FrameWork(int Passes, int DrawCalls, long Instances, long PixelsShaded, long UploadedBytes);

/// <summary>
/// The part of a GPU renderer that talks to one graphics API: <see cref="GpuRenderer"/> records a scene into instances
/// of the uber-shader (<see cref="GpuInstance"/>), decides the passes, batches and uploads, and owns every cache; the
/// backend makes the objects, copies the bytes and encodes the commands it is given, in the order given.
/// </summary>
/// <remarks>
/// <para>
/// Textures and upload buffers are handles, 0 for none. Releasing one means the core will not name it again; work
/// already encoded that uses it must still complete, so the backend keeps the object alive until the GPU is done with
/// it (Metal's command buffers retain what they use; Direct3D 11 holds a reference for queued work).
/// </para>
/// <para>
/// A frame is <see cref="BeginFrame"/>, any number of flushes (<see cref="Upload"/>, then
/// <see cref="SetDrawData"/> and passes), then <see cref="Submit"/>. A flush mid-frame happens when an atlas page is
/// about to be reused: everything encoded before it must read the page as it was. Uploads of a flush land before its
/// passes draw, and after the passes of earlier flushes.
/// </para>
/// <para>
/// The backend keeps at most <see cref="FramesInFlight"/> frames queued: <see cref="BeginFrame"/> of a slot waits for the
/// frame that last used it, after which memory the core reuses per slot (video upload buffers) is free to write.
/// </para>
/// </remarks>
internal interface IGpuBackend : IDisposable
{
    /// <summary>How many frames may be queued at once; slots are numbered from 0 below it.</summary>
    int FramesInFlight { get; }

    /// <summary>Whether the device was lost, by this renderer or another one sharing it.</summary>
    bool IsLost { get; }

    /// <summary>Records that the device failed, so that every renderer on it reports a lost device.</summary>
    void MarkLost();

    /// <summary>Bytes the device has allocated, by every renderer on it: for statistics of memory over long runs.</summary>
    long AllocatedBytes { get; }

    /// <summary>
    /// Bytes the backend keeps from frame to frame to move uploads to the GPU, for tests that check uploads leave
    /// nothing grown behind: Metal's buffer per frame in flight, into which each frame's staged uploads are copied;
    /// none for Direct3D 11, whose updates copy straight from the core's staging.
    /// </summary>
    long UploadBufferCapacity { get; }

    /// <summary>
    /// Whether <see cref="AllocatedBytes"/> counts the buffers of <see cref="CreateUploadBuffer"/>: Metal's are device
    /// memory shared with the CPU; Direct3D 11's are the process's own memory.
    /// </summary>
    bool CountsUploadBuffers { get; }

    /// <summary>A 1 x 1 texture to bind when a draw reads none, so the shader's texture is never unbound.</summary>
    nint EmptyTexture { get; }

    /// <summary>
    /// Makes a texture the GPU reads (and draws into when <paramref name="renderTarget"/>), its contents undefined.
    /// Throws when the device cannot.
    /// </summary>
    nint CreateTexture(GpuFormat format, int width, int height, bool renderTarget);

    /// <summary>Gives up a texture (see the remarks for what may still use it).</summary>
    void ReleaseTexture(nint texture);

    /// <summary>
    /// Makes CPU-written memory of <paramref name="size"/> bytes for uploads of its own (<see cref="GpuUpload.Buffer"/>).
    /// Throws when the device cannot.
    /// </summary>
    nint CreateUploadBuffer(long size);

    /// <summary>The bytes of an upload buffer, to write the pixels of its next upload.</summary>
    Span<byte> UploadBufferContents(nint buffer);

    /// <summary>Gives up an upload buffer (see the remarks for what may still use it).</summary>
    void ReleaseUploadBuffer(nint buffer);

    /// <summary>
    /// Starts a frame in <paramref name="slot"/>: waits for the frame that last used it and makes its per-frame memory
    /// available again. False when the GPU reported an error for that frame.
    /// </summary>
    bool BeginFrame(int slot);

    /// <summary>Whether finished frames go to a display (<see cref="TryAcquireDrawable"/>), not only into the frame texture.</summary>
    bool Presents { get; }

    /// <summary>
    /// Takes the display's next image, <paramref name="width"/> x <paramref name="height"/> BGRA8 pixels, as a texture
    /// to draw into, as late in the frame as possible. False when none is available now: the frame is not shown.
    /// </summary>
    bool TryAcquireDrawable(int width, int height, out nint texture);

    /// <summary>Encodes <paramref name="uploads"/>, whose staged pixels are in <paramref name="staging"/>.</summary>
    void Upload(ReadOnlySpan<byte> staging, ReadOnlySpan<GpuUpload> uploads);

    /// <summary>Makes the instances and clip nodes of this flush available to its passes.</summary>
    void SetDrawData(ReadOnlySpan<GpuInstance> instances, ReadOnlySpan<GpuClip> clips);

    /// <summary>
    /// Starts drawing into <paramref name="target"/> (<paramref name="width"/> x <paramref name="height"/> pixels),
    /// cleared to transparent first when <paramref name="clear"/>, else keeping its contents.
    /// </summary>
    void BeginPass(nint target, int width, int height, bool clear);

    /// <summary>
    /// Draws from now on replacing what is there (<paramref name="replace"/>) or blending over it (source-over). The
    /// instances drawn replacing are only the frame's background and the finished frame copied to the display: full
    /// coverage, no clip, a solid or texture paint. A backend may draw them with a pipeline made for just those (the
    /// OpenGL renderer's is a small program of its own, for llvmpipe, which compiles a shader for each pipeline state).
    /// </summary>
    void SetPipeline(bool replace);

    /// <summary>Binds the texture the shader reads from now on.</summary>
    void SetTexture(nint texture);

    /// <summary>Draws <paramref name="count"/> instances, from <paramref name="start"/> in this flush's instances, as quads.</summary>
    void Draw(int start, int count);

    /// <summary>Ends the pass begun last.</summary>
    void EndPass();

    /// <summary>
    /// Sends the frame's encoded work to the GPU, if it has any, and shows the drawable once that work is done when
    /// <paramref name="present"/>.
    /// </summary>
    void Submit(bool present);

    /// <summary>Waits for every frame submitted. False if the GPU reported an error for one.</summary>
    bool FinishFrames();

    /// <summary>The frames the GPU has finished, counted when waited for, and the time it spent on them.</summary>
    GpuTime GpuTimeSpent { get; }

    /// <summary>
    /// Copies <paramref name="texture"/> (<paramref name="width"/> x <paramref name="height"/> BGRA8 pixels) into
    /// <paramref name="destination"/>, rows of <paramref name="width"/> * 4 bytes, once the GPU has finished drawing it.
    /// False when the GPU reported an error.
    /// </summary>
    bool TryReadPixels(nint texture, int width, int height, Span<byte> destination);
}
