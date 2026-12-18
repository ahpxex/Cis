namespace Cis.Platform.Windows;

/// <summary>The window's frames for automation: drawing one now and reading back the last (<see cref="IViewCapture"/>).</summary>
internal sealed partial class WinView : IViewCapture
{
    public void DrawFrame()
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        // Drawn even while hidden: the renderer draws into its own image, which captures read, and shows it when it
        // can. Both scenes are free once the render thread is idle.
        _loop.WaitIdle();
        try
        {
            ProduceFrame(WinClock.Now + _platform.RefreshInterval, synchronous: false);
        }
        catch (Exception ex)
        {
            // As from a frame the clock asked for: the platform's failure path, not out to the automation that called.
            WinPlatform.ReportFailure(ex);
        }
        if (_frameRequested && !_closed) _platform.WantFrames();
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
