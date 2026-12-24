using System.Buffers;

namespace Cis.Graphics;

/// <summary>
/// An image whose pixels change from frame to frame, a video's or a camera's: whoever makes the pictures writes each
/// into the surface (<see cref="Write(int, int, ReadOnlySpan{byte}, int, TimeSpan)"/>), from any thread, and whoever
/// draws them takes the newest (<see cref="Acquire"/>) and draws that <see cref="VideoFrame"/>
/// (<see cref="DrawingContext.DrawVideoFrame"/>) until it takes a newer one. The latest frame written wins: frames
/// nobody took are written over.
/// </summary>
/// <remarks>
/// <para>
/// A frame a scene draws is never written while a renderer may still read the scene: it stays as it was until the
/// producer of frames that took it lets it go (<see cref="DrawingContext.Release(VideoFrame)"/>), and its buffer is
/// written again only once the scenes that may hold it are rendered (the <see cref="Recycler"/>'s rule). Frames are
/// buffers the surface reuses, so a stream of pictures of one size allocates nothing once the few buffers it needs
/// exist: the one being written, the newest, and those the scenes of the last two frames of each window drawing it
/// hold. A frame let go without a recycler is left to the garbage collector, as are buffers of another size.
/// </para>
/// <para>
/// Pixels are premultiplied BGRA8 (bytes B, G, R, A; the order video decoders and cameras give, and the renderers'
/// targets use), rows <see cref="VideoFrame.Stride"/> bytes apart. Renderers upload a frame once, keyed by the
/// surface's <see cref="Id"/> and the frame's <see cref="VideoFrame.Sequence"/>, into one texture per surface they
/// update in place.
/// </para>
/// </remarks>
public sealed class VideoSurface
{
    // Free buffers kept for reuse; more are left to the garbage collector.
    private const int MaxFree = 8;

    private static int s_nextId;
    private readonly Lock _lock = new();
    private readonly VideoFrame?[] _free = new VideoFrame?[MaxFree];
    private int _freeCount;
    private VideoFrame? _latest;
    private long _sequence;
    private long _version;

    public VideoSurface() => Id = Interlocked.Increment(ref s_nextId);

    /// <summary>Process-wide identity, by which renderers key the texture they keep for the surface.</summary>
    public int Id { get; }

    /// <summary>
    /// Counts the pictures written and cleared: changes whenever what <see cref="Acquire"/> gives changes, so the one
    /// drawing it can check cheaply, each frame, whether to take a new one. Zero before the first. Any thread.
    /// </summary>
    public long Version => Volatile.Read(ref _version);

    /// <summary>Whether the surface has a picture now (one was written and not cleared since).</summary>
    public bool HasFrame
    {
        get
        {
            lock (_lock) return _latest is not null;
        }
    }

    /// <summary>The size in pixels of the newest picture, or null when there is none. Any thread.</summary>
    public (int Width, int Height)? PictureSize
    {
        get
        {
            lock (_lock) return _latest is { } latest ? (latest.Width, latest.Height) : null;
        }
    }

    /// <summary>
    /// Raised after a picture was written or the surface cleared, on the thread that did it (a decoder's, a camera's),
    /// outside the surface's lock: a handler only notes it, as a view does by posting itself a redraw.
    /// </summary>
    public event Action<VideoSurface>? Changed;

    /// <summary>
    /// Writes a picture of <paramref name="width"/> x <paramref name="height"/> pixels, copied from
    /// <paramref name="premultipliedBgra"/> with rows <paramref name="stride"/> bytes apart, and makes it the newest.
    /// Any thread.
    /// </summary>
    /// <param name="timestamp">Where in its stream the picture belongs (a video's presentation time), for those drawing it.</param>
    public void Write(int width, int height, ReadOnlySpan<byte> premultipliedBgra, int stride, TimeSpan timestamp = default)
    {
        CheckSize(width, height);
        var rowBytes = width * 4;
        ArgumentOutOfRangeException.ThrowIfLessThan(stride, rowBytes);
        if (premultipliedBgra.Length < ((long)stride * (height - 1)) + rowBytes)
            throw new ArgumentException("The pixels are fewer than the size and stride say.", nameof(premultipliedBgra));
        var frame = Take(width, height);
        var pixels = frame.Buffer;
        if (stride == rowBytes)
        {
            premultipliedBgra[..pixels.Length].CopyTo(pixels);
        }
        else
        {
            for (var y = 0; y < height; y++) premultipliedBgra.Slice(y * stride, rowBytes).CopyTo(pixels.AsSpan(y * rowBytes, rowBytes));
        }
        Publish(frame, timestamp);
    }

    /// <summary>
    /// Writes a picture of <paramref name="width"/> x <paramref name="height"/> pixels whose premultiplied BGRA8 bytes
    /// <paramref name="fill"/> writes (rows <c>width * 4</c> apart), and makes it the newest. The span holds a picture
    /// written earlier (or zeros) and must not be kept. Any thread; if <paramref name="fill"/> throws, nothing changes.
    /// </summary>
    public void Write<TState>(int width, int height, TState state, SpanAction<byte, TState> fill, TimeSpan timestamp = default)
    {
        ArgumentNullException.ThrowIfNull(fill);
        CheckSize(width, height);
        var frame = Take(width, height);
        try
        {
            fill(frame.Buffer, state);
        }
        catch
        {
            lock (_lock) Free(frame);
            throw;
        }
        Publish(frame, timestamp);
    }

    /// <summary>Takes the picture away: <see cref="Acquire"/> gives none until the next is written. Any thread.</summary>
    public void Clear()
    {
        lock (_lock)
        {
            if (_latest is not { } latest) return;
            _latest = null;
            if (latest.Holds == 0) Free(latest);
            Volatile.Write(ref _version, _version + 1);
        }
        Changed?.Invoke(this);
    }

    /// <summary>
    /// The newest picture, held for the caller until it lets it go (<see cref="DrawingContext.Release(VideoFrame)"/>):
    /// its pixels don't change meanwhile, however many are written after it. Null when there is none. Any thread.
    /// </summary>
    public VideoFrame? Acquire()
    {
        lock (_lock)
        {
            if (_latest is not { } latest) return null;
            latest.Holds++;
            return latest;
        }
    }

    /// <summary>
    /// Has <paramref name="read"/> read the newest picture (to save it, or to encode it), which doesn't change meanwhile, and
    /// lets it go: the frame must not be kept. False, without calling it, when there is none. Any thread.
    /// </summary>
    public bool Read<TState>(TState state, Action<VideoFrame, TState> read)
    {
        ArgumentNullException.ThrowIfNull(read);
        if (Acquire() is not { } frame) return false;
        try
        {
            read(frame, state);
            return true;
        }
        finally
        {
            Return(frame);
        }
    }

    /// <summary>Lets go of a frame <see cref="Acquire"/> gave, which no renderer reads any more.</summary>
    internal void Return(VideoFrame frame)
    {
        lock (_lock)
        {
            if (frame.Holds <= 0) throw new InvalidOperationException("The video frame was let go more times than it was acquired.");
            if (--frame.Holds == 0 && !ReferenceEquals(frame, _latest)) Free(frame);
        }
    }

    /// <summary>How many buffers wait to be written again, for tests.</summary>
    internal int FreeBuffers
    {
        get
        {
            lock (_lock) return _freeCount;
        }
    }

    private VideoFrame Take(int width, int height)
    {
        lock (_lock)
        {
            while (_freeCount > 0)
            {
                var frame = _free[--_freeCount]!;
                _free[_freeCount] = null;
                // One of another size is left to the garbage collector: the stream changed size.
                if (frame.Width == width && frame.Height == height) return frame;
            }
        }
        return new VideoFrame(this, width, height);
    }

    private void Publish(VideoFrame frame, TimeSpan timestamp)
    {
        lock (_lock)
        {
            frame.Sequence = ++_sequence;
            frame.Timestamp = timestamp;
            var previous = _latest;
            _latest = frame;
            if (previous is not null && previous.Holds == 0) Free(previous);
            Volatile.Write(ref _version, _version + 1);
        }
        Changed?.Invoke(this);
    }

    // Under the lock.
    private void Free(VideoFrame frame)
    {
        if (_freeCount < _free.Length) _free[_freeCount++] = frame;
    }

    private static void CheckSize(int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        _ = checked(width * height * 4);
    }
}

/// <summary>
/// One picture of a <see cref="VideoSurface"/>, as <see cref="VideoSurface.Acquire"/> gave it: its pixels don't change
/// until whoever acquired it lets it go, so a scene can draw it (<see cref="DrawingContext.DrawVideoFrame"/>) and be
/// rendered on another thread meanwhile.
/// </summary>
/// <remarks>
/// The object is a buffer the surface reuses for later pictures once every holder let it go; identify a picture by
/// <see cref="VideoSurface.Id"/> and <see cref="Sequence"/>, never by the object.
/// </remarks>
public sealed class VideoFrame
{
    internal VideoFrame(VideoSurface surface, int width, int height)
    {
        Surface = surface;
        Width = width;
        Height = height;
        Buffer = new byte[width * height * 4];
    }

    /// <summary>The surface the picture was written into.</summary>
    public VideoSurface Surface { get; }

    public int Width { get; }
    public int Height { get; }
    public int Stride => Width * 4;

    /// <summary>Which of the surface's pictures this is: the first written is 1, each after one more.</summary>
    public long Sequence { get; internal set; }

    /// <summary>Where in its stream the picture belongs, as written.</summary>
    public TimeSpan Timestamp { get; internal set; }

    /// <summary>Premultiplied BGRA8 pixels, row-major with <see cref="Stride"/> bytes per row.</summary>
    public ReadOnlySpan<byte> Pixels => Buffer;

    internal byte[] Buffer { get; }

    // How many holders the picture has (under the surface's lock).
    internal int Holds { get; set; }

    /// <summary>Reads pixel (x, y) as a straight-alpha color.</summary>
    public Color GetPixel(int x, int y)
    {
        var i = (y * Width + x) * 4;
        var a = Buffer[i + 3] / 255f;
        if (a <= 0) return Color.Transparent;
        return new Color(Buffer[i + 2] / 255f / a, Buffer[i + 1] / 255f / a, Buffer[i] / 255f / a, a);
    }
}
