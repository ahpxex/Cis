using Cis.Graphics;
using Cis.Rendering.Software;

namespace Cis.Platform.Headless;

/// <summary>
/// A view of the <see cref="HeadlessPlatform"/>: an in-memory image plus the driver methods a test uses in place of a
/// user and a display.
/// </summary>
public sealed class HeadlessView : IPlatformView
{
    private readonly HeadlessPlatform _platform;
    private readonly IViewHandler _handler;
    private readonly SoftwareRenderer _renderer = new();
    private SoftwareRenderer? _fullRenderer;

    // Two scenes, as a real backend fills one while the other is being rendered: a handler that wrongly keeps a scene
    // sees it change under it here too.
    private readonly Scene[] _scenes = [new(), new()];
    private int _nextScene;
    private ViewMetrics _metrics;

    internal HeadlessView(HeadlessPlatform platform, string title, IViewHandler handler, ViewMetrics metrics)
    {
        _platform = platform;
        Title = title;
        _handler = handler;
        _metrics = metrics;
        // A new view asks for its first frame itself (see IPlatform.CreateView).
        IsFrameRequested = true;
    }

    public string Title { get; }

    public ViewMetrics Metrics => _metrics;

    /// <summary>Whether a frame has been requested and not yet produced.</summary>
    public bool IsFrameRequested { get; private set; }

    public bool IsClosed { get; private set; }

    /// <summary>The number of frames produced so far.</summary>
    public int FrameCount { get; private set; }

    /// <inheritdoc/>
    /// <remarks>Rendering is synchronous and always presents, so every produced frame counts as presented.</remarks>
    public ViewStatistics Statistics => new(FrameCount, FrameCount, 0, 0, "Software");

    /// <summary>Whether the view has keyboard focus. A new view starts without it; give it with <see cref="SetFocus"/>.</summary>
    public bool IsFocused { get; private set; }

    /// <summary>Whether the view can be seen. A new view starts visible; hide it with <see cref="SetVisible"/>.</summary>
    public bool IsVisible { get; private set; } = true;

    /// <summary>The damage the handler reported for the last frame (null: everything).</summary>
    public Rect? LastDamage { get; private set; }

    /// <summary>The last rendered image: premultiplied BGRA8, rows of <see cref="PixelWidth"/> * 4 bytes.</summary>
    public ReadOnlySpan<byte> Pixels => _renderer.Pixels;

    public int PixelWidth => _renderer.PixelWidth;
    public int PixelHeight => _renderer.PixelHeight;

    /// <inheritdoc/>
    /// <remarks>Does nothing once the view is closed.</remarks>
    public void RequestFrame()
    {
        if (!IsClosed) IsFrameRequested = true;
    }

    /// <summary>
    /// Produces a frame if one was requested, the view is visible and the app is in the foreground: the handler fills a
    /// scene, which is rendered right away. The request is cleared first, so the handler can request the next frame
    /// (an animation) while producing this one.
    /// </summary>
    /// <returns>Whether a frame was produced.</returns>
    public bool RenderFrame()
    {
        if (IsClosed || !IsFrameRequested || !IsVisible || _platform.IsSuspended) return false;
        IsFrameRequested = false;
        var scene = _scenes[_nextScene];
        _nextScene ^= 1;
        var damage = _handler.OnFrame(scene, new FrameTiming(_platform.Time, _platform.Options.RefreshInterval));
        if (IsClosed) return false; // The handler closed its own view.
        LastDamage = damage;
        _renderer.Render(scene, _metrics.Size, _metrics.Scale, damage);
        FrameCount++;
        if (_platform.Options.CheckDamage) CheckDamage(scene, damage);
        return true;
    }

    private void CheckDamage(Scene scene, Rect? damage)
    {
        _fullRenderer ??= new SoftwareRenderer();
        _fullRenderer.Render(scene, _metrics.Size, _metrics.Scale, null);
        var drawn = _renderer.Pixels;
        var full = _fullRenderer.Pixels;
        var index = drawn.CommonPrefixLength(full);
        if (index == drawn.Length && drawn.Length == full.Length) return;
        var pixel = index / 4;
        throw new InvalidOperationException(
            $"Frame {FrameCount} of view '{Title}' reported damage {damage?.ToString() ?? "everything"}, but a full redraw differs outside it, " +
            $"first at device pixel ({pixel % _renderer.PixelWidth}, {pixel / _renderer.PixelWidth}).");
    }

    /// <summary>Changes the view's metrics, as a window resize or a rotation would; the handler is told and a frame requested.</summary>
    public void SetMetrics(ViewMetrics metrics)
    {
        ThrowIfClosed();
        if (!(metrics.Scale > 0)) throw new ArgumentOutOfRangeException(nameof(metrics), "Scale must be positive.");
        if (metrics == _metrics) return;
        _metrics = metrics;
        IsFrameRequested = true;
        _handler.OnMetricsChanged(metrics);
    }

    public void Resize(Size size) => SetMetrics(_metrics with { Size = size });

    /// <inheritdoc/>
    /// <remarks>Resizes right away on a multi-view platform; a single view fills the screen and cannot be resized.</remarks>
    public bool TryResize(Size size)
    {
        ThrowIfClosed();
        if (!_platform.SupportsMultipleViews) return false;
        Resize(size);
        return true;
    }

    /// <summary>Delivers a pointer event, as if the user moved, pressed or released a pointer over the view.</summary>
    public void SendPointer(in PointerEvent e)
    {
        ThrowIfClosed();
        _handler.OnPointer(e);
    }

    public void SendScroll(in ScrollEvent e)
    {
        ThrowIfClosed();
        _handler.OnScroll(e);
    }

    public void SendGesture(in GestureEvent e)
    {
        ThrowIfClosed();
        _handler.OnGesture(e);
    }

    /// <summary>Delivers a key event, as if the user pressed or released a key while the view has focus.</summary>
    /// <returns>Whether the handler used the key.</returns>
    public bool SendKey(in KeyEvent e)
    {
        ThrowIfClosed();
        if (!IsFocused) throw new InvalidOperationException("Key events go to the focused view; call SetFocus(true) first.");
        return _handler.OnKey(e);
    }

    /// <summary>Gives the view keyboard focus or takes it away, as activating another window would.</summary>
    public void SetFocus(bool focused)
    {
        ThrowIfClosed();
        if (focused == IsFocused) return;
        IsFocused = focused;
        _handler.OnFocusChanged(focused);
    }

    /// <summary>
    /// Simulates the view being covered, minimized or uncovered. Frames requested while it is hidden are produced once
    /// it is visible again.
    /// </summary>
    public void SetVisible(bool visible)
    {
        ThrowIfClosed();
        if (visible == IsVisible) return;
        IsVisible = visible;
        _handler.OnVisibilityChanged(visible);
    }

    /// <summary>
    /// Asks to close the view, as the user clicking its close button would. The handler decides; when it agrees, the
    /// view closes.
    /// </summary>
    /// <returns>Whether the view closed.</returns>
    public bool RequestClose()
    {
        ThrowIfClosed();
        if (!_handler.OnCloseRequested()) return false;
        Close();
        return true;
    }

    /// <summary>Closes the view without asking the handler, as an app closing its own window does.</summary>
    public void Dispose() => Close();

    private void Close()
    {
        if (IsClosed) return;
        IsClosed = true;
        IsFrameRequested = false;
        _platform.Remove(this);
        _renderer.Dispose();
        _handler.OnClosed();
    }

    private void ThrowIfClosed() => ObjectDisposedException.ThrowIf(IsClosed, this);
}
