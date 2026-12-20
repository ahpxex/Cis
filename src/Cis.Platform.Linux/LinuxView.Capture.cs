namespace Cis.Platform.Linux;

/// <summary>The window's frames for automation: drawing one now and reading back the last (<see cref="IViewCapture"/>).</summary>
internal sealed partial class LinuxView : IViewCapture
{
    public void DrawFrame()
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        // Drawn even while the window can't be shown: the renderer draws into its own image, which captures read, and
        // the window's buffers catch up when it is shown. Both scenes are free once the render thread is idle.
        _loop.WaitIdle();
        try
        {
            ProduceFrame(synchronous: false);
        }
        catch (Exception ex)
        {
            // As from a frame the compositor asked for: the platform's failure path, not out to the automation that called.
            LinuxPlatform.ReportFailure(ex);
        }
    }

    public Task<CapturedFrame> CaptureAsync()
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        if (_frameRequested || Interlocked.Read(ref _produced) == 0)
        {
            DrawFrame();
            if (_closed) throw new InvalidOperationException("The window closed while drawing the frame to capture.");
        }
        return _loop.CaptureAsync();
    }
}
