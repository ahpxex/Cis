using Cis.Interop.ObjC;

namespace Cis.Rendering.Metal;

/// <summary>
/// Presents a <see cref="MetalRenderer"/>'s frames in a <c>CAMetalLayer</c>, the drawing surface of a window (macOS)
/// or a screen (iOS).
/// </summary>
/// <remarks>
/// <para>
/// The renderer calls it on its render thread. The layer's drawable size follows the frames: it is set right before
/// acquiring, inside an explicit transaction (a render thread has no run loop to commit an implicit one), so a
/// drawable always has the size of the frame drawn into it.
/// </para>
/// <para>
/// Normally a drawable is presented by its command buffer as soon as the GPU finishes, without involving any other
/// thread. While a window is resized, the frame must instead appear in the same Core Animation transaction as the
/// window's new size, or the window shows a stretched or blank frame: with <see cref="Synchronous"/> set (and the
/// layer's <c>presentsWithTransaction</c> on), the render thread waits until the frame is scheduled and leaves the
/// drawable for the UI thread, which presents it with <see cref="PresentScheduled"/> inside its transaction.
/// </para>
/// </remarks>
internal sealed class MetalLayerPresenter : IMetalPresenter, IDisposable
{
    private readonly nint _layer;
    private nint _drawable;
    private nint _scheduled;
    private nint _lastCommitted;
    private int _width;
    private int _height;
    private bool _disposed;

    /// <param name="layer">A <c>CAMetalLayer</c> configured for BGRA8Unorm; retained until disposed.</param>
    public MetalLayerPresenter(nint layer)
    {
        if (layer == 0) throw new ArgumentException("A layer is required.", nameof(layer));
        _layer = ObjCRuntime.objc_retain(layer);
    }

    /// <summary>
    /// Whether the next frames are presented by the UI thread through <see cref="PresentScheduled"/>. Change it only
    /// between frames, together with the layer's <c>presentsWithTransaction</c>.
    /// </summary>
    public bool Synchronous { get; set; }

    public void Attach(nint device)
    {
        using var pool = AutoreleasePool.Push();
        if (Msg.Send(_layer, Sel.Get("device")) == device) return;
        using var transaction = CoreAnimation.BeginTransaction();
        Msg.SendVoid(_layer, Sel.Get("setDevice:"), device);
    }

    public bool TryAcquire(int width, int height, out nint texture)
    {
        if (width != _width || height != _height)
        {
            using var transaction = CoreAnimation.BeginTransaction();
            Msg.SendVoid(_layer, Sel.Get("setDrawableSize:"), new CGSize(width, height));
            (_width, _height) = (width, height);
        }
        // Blocks until a drawable is free, or returns nil after a second (the window is hidden or the display asleep).
        var drawable = Msg.Send(_layer, Sel.Get("nextDrawable"));
        if (drawable == 0)
        {
            texture = 0;
            return false;
        }
        _drawable = ObjCRuntime.objc_retain(drawable);
        texture = Msg.Send(drawable, Sel.Get("texture"));
        return true;
    }

    public void Present(nint commandBuffer)
    {
        if (!Synchronous) Msg.SendVoid(commandBuffer, Sel.Get("presentDrawable:"), _drawable);
    }

    public void Committed(nint commandBuffer)
    {
        var drawable = _drawable;
        _drawable = 0;
        if (!Synchronous)
        {
            ObjCRuntime.objc_release(drawable);
            // Kept so WaitUntilScheduled can tell when this frame's presentation is on its way.
            var previousCommitted = Interlocked.Exchange(ref _lastCommitted, ObjCRuntime.objc_retain(commandBuffer));
            if (previousCommitted != 0) ObjCRuntime.objc_release(previousCommitted);
            return;
        }
        // presentsWithTransaction: present only once the GPU work is scheduled, from the thread whose transaction
        // carries the window's change.
        Msg.SendVoid(commandBuffer, Sel.Get("waitUntilScheduled"));
        var previous = Interlocked.Exchange(ref _scheduled, drawable);
        if (previous != 0) ObjCRuntime.objc_release(previous);
    }

    /// <summary>
    /// Waits until the last asynchronously presented frame is scheduled, so its <c>presentDrawable:</c> has taken effect.
    /// Called before the layer's <c>presentsWithTransaction</c> changes, which must not catch a frame in flight.
    /// </summary>
    public void WaitUntilScheduled()
    {
        var commandBuffer = Interlocked.Exchange(ref _lastCommitted, 0);
        if (commandBuffer == 0) return;
        Msg.SendVoid(commandBuffer, Sel.Get("waitUntilScheduled"));
        ObjCRuntime.objc_release(commandBuffer);
    }

    /// <summary>
    /// Presents the drawable of the last synchronous frame, if any, in the calling thread's Core Animation transaction.
    /// Called on the UI thread once the frame was rendered.
    /// </summary>
    /// <returns>Whether a drawable was presented.</returns>
    public bool PresentScheduled()
    {
        var drawable = Interlocked.Exchange(ref _scheduled, 0);
        if (drawable == 0) return false;
        Msg.SendVoid(drawable, Sel.Get("present"));
        ObjCRuntime.objc_release(drawable);
        return true;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        foreach (var handle in (ReadOnlySpan<nint>)[_drawable, Interlocked.Exchange(ref _scheduled, 0), Interlocked.Exchange(ref _lastCommitted, 0)])
        {
            if (handle != 0) ObjCRuntime.objc_release(handle);
        }
        _drawable = 0;
        ObjCRuntime.objc_release(_layer);
    }
}
