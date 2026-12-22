using Cis.Graphics;
using Cis.Graphics.Rasterization;
using Cis.Interop.Linux;
using Cis.Rendering.Software;

namespace Cis.Platform.Linux;

/// <summary>
/// Draws with the CPU renderer and shows the pixels through shared memory (<c>wl_shm</c>): the fallback where no
/// OpenGL 4.5 context can be made, and the one <c>CIS_RENDERER=software</c> asks for.
/// </summary>
/// <remarks>
/// <para>
/// Each frame is copied into a buffer the compositor isn't reading (it says so with <c>wl_buffer.release</c>), which is
/// attached to the window's surface and committed, on the render thread; synchronous frames too, as the UI thread waits
/// for them anyway. Up to <see cref="MaxBuffers"/> buffers of the frame's size are kept; a buffer catches up with the
/// frames drawn while the compositor held it, so only the parts that changed since it was last used are copied, and the
/// compositor is told only what the frame drew.
/// </para>
/// <para>
/// The buffers' events come on a queue of the render thread's own, which it reads when it waits for a buffer (with
/// libwayland's prepare-read protocol, alongside the UI thread's reading). When the compositor holds every buffer for
/// longer than <see cref="s_bufferWait"/> (it stopped showing the window), the frame isn't shown: the view is told it
/// was skipped and asks again.
/// </para>
/// <para>
/// The renderer's pixels are premultiplied BGRA rows from the top, which is <c>ARGB8888</c> in little-endian memory as
/// Wayland takes it.
/// </para>
/// </remarks>
internal sealed unsafe class ShmWindowSurface : IRenderSurface
{
    private const int MaxBuffers = 3;
    private static readonly TimeSpan s_bufferWait = TimeSpan.FromSeconds(1);

    private readonly SoftwareRenderer _renderer = new();
    private readonly nint _display;
    private readonly nint _surface;
    private readonly nint _queue;
    private readonly nint _shm;
    private readonly List<ShmBuffer> _buffers = [];

    private readonly Func<bool> _presenting;
    private readonly Func<float> _cornerRadius;

    /// <param name="presenting">Whether the frame being rendered may be committed (the window can be shown), read as each frame renders.</param>
    /// <param name="cornerRadius">The radius the window's corners are cut to, in device pixels; read as each frame renders.</param>
    public ShmWindowSurface(WaylandConnection wayland, nint surface, Func<bool> presenting, Func<float> cornerRadius)
    {
        _presenting = presenting;
        _cornerRadius = cornerRadius;
        _display = wayland.Display;
        _surface = surface;
        _queue = WaylandClient.wl_display_create_queue(_display);
        _shm = WaylandClient.wl_proxy_create_wrapper(wayland.Shm);
        WaylandClient.wl_proxy_set_queue(_shm, _queue);
    }

    public string Name => "Software";

    public long GpuMemory => 0;

    public RendererCaches Caches => _renderer.Caches;

    public RenderResult Render(Scene scene, Size size, float scale, Rect? damage, bool synchronous)
    {
        var result = _renderer.Render(scene, size, scale, damage);
        if (result != RenderResult.Presented) return result;
        var (width, height) = (_renderer.PixelWidth, _renderer.PixelHeight);
        if (width == 0 || height == 0) return result;
        var drawn = _renderer.Drawn.Intersect(new PixelRect(0, 0, width, height));
        if (!_presenting())
        {
            // Drawn for a capture while the window can't be shown: the buffers catch up when it can.
            foreach (var other in _buffers) other.Missed(drawn, width, height);
            return result;
        }
        if (TakeBuffer(width, height) is not { } buffer) return RenderResult.Skipped;

        // The buffer catches up with what changed while it wasn't used, and takes this frame's changes.
        var copy = buffer.Stale.IsEmpty ? drawn : buffer.Stale.Union(drawn);
        Copy(buffer, copy, width);
        WindowCorners.Cut(new Span<byte>((byte*)buffer.Memory, width * height * 4), width, height, copy, _cornerRadius());
        foreach (var other in _buffers)
        {
            if (other != buffer) other.Missed(drawn, width, height);
        }
        buffer.Stale = default;
        buffer.Busy = true;

        WlSurface.Attach(_surface, buffer.Proxy, 0, 0);
        WlSurface.DamageBuffer(_surface, drawn.X, drawn.Y, drawn.Width, drawn.Height);
        WlSurface.Commit(_surface);
        _ = WaylandClient.wl_display_flush(_display);
        return result;
    }

    private void Copy(ShmBuffer buffer, PixelRect region, int width)
    {
        if (region.IsEmpty) return;
        var source = _renderer.Pixels;
        var stride = width * 4;
        for (var y = region.Y; y < region.Y + region.Height; y++)
        {
            var offset = (y * stride) + (region.X * 4);
            source.Slice(offset, region.Width * 4).CopyTo(new Span<byte>((byte*)buffer.Memory + offset, region.Width * 4));
        }
    }

    /// <summary>A buffer of the size the compositor isn't reading, waiting for one when it reads them all; null if none comes.</summary>
    private ShmBuffer? TakeBuffer(int width, int height)
    {
        Dispatch();
        var deadline = Environment.TickCount64 + (long)s_bufferWait.TotalMilliseconds;
        while (true)
        {
            // Buffers of another size go as soon as the compositor lets go of them.
            for (var i = _buffers.Count - 1; i >= 0; i--)
            {
                var b = _buffers[i];
                if (!b.Busy && (b.Width != width || b.Height != height))
                {
                    b.Dispose();
                    _buffers.RemoveAt(i);
                }
            }
            foreach (var b in _buffers)
            {
                if (!b.Busy && b.Width == width && b.Height == height) return b;
            }
            if (_buffers.Count < MaxBuffers)
            {
                var made = ShmBuffer.Create(_shm, width, height);
                _buffers.Add(made);
                return made;
            }
            var left = deadline - Environment.TickCount64;
            if (left <= 0 || !Wait((int)left)) return null;
        }
    }

    /// <summary>Dispatches the buffer events already read for the render thread's queue.</summary>
    private void Dispatch()
    {
        _ = WaylandClient.wl_display_dispatch_queue_pending(_display, _queue);
        WaylandProxies.ThrowIfDispatchFailed();
    }

    /// <summary>Waits up to <paramref name="milliseconds"/> for the compositor's events, and dispatches the queue's; false on a broken connection.</summary>
    private bool Wait(int milliseconds)
    {
        while (WaylandClient.wl_display_prepare_read_queue(_display, _queue) != 0) Dispatch();
        _ = WaylandClient.wl_display_flush(_display);
        var fd = new Libc.PollFd { Fd = WaylandClient.wl_display_get_fd(_display), Events = Libc.POLLIN };
        if (Libc.poll(&fd, 1, milliseconds) > 0)
        {
            if (WaylandClient.wl_display_read_events(_display) < 0) return false;
        }
        else
        {
            WaylandClient.wl_display_cancel_read(_display);
        }
        Dispatch();
        return true;
    }

    /// <summary>Frames are committed as they are drawn, synchronous ones too: nothing waits to be shown.</summary>
    public void ShowScheduled()
    {
    }

    public void WaitUntilScheduled()
    {
    }

    public CapturedFrame? Capture(float scale) =>
        _renderer.PixelWidth == 0 || _renderer.PixelHeight == 0
            ? null
            : new CapturedFrame(_renderer.PixelWidth, _renderer.PixelHeight, scale, _renderer.Pixels.ToArray());

    public void Dispose()
    {
        foreach (var buffer in _buffers) buffer.Dispose();
        _buffers.Clear();
        WaylandClient.wl_proxy_wrapper_destroy(_shm);
        WaylandClient.wl_event_queue_destroy(_queue);
        _renderer.Dispose();
    }
}
