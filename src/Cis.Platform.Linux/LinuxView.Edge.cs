using Cis.Interop.Linux;

namespace Cis.Platform.Linux;

/// <summary>
/// The edge of a window whose frame the compositor doesn't draw, as the desktop's own windows have it: rounded corners
/// and a shadow around it (<see cref="WindowShadow"/>), both gone while it is maximized, full screen or tiled.
/// </summary>
/// <remarks>
/// <para>
/// Neither is the handler's: it draws the window's whole rectangle, and the corners are cut as each frame is copied into
/// the window (<see cref="WindowCorners"/>, and the OpenGL renderer's copy), so what is captured of the view is square.
/// </para>
/// <para>
/// A borderless window has no edge of the system's (<see cref="ViewOptions.Borderless"/>), and a transparent one is
/// whatever shape its content draws; a popup window draws its own shadow.
/// </para>
/// </remarks>
internal sealed partial class LinuxView
{
    /// <summary>The radius of the window's corners, in logical units: that of GNOME's own windows (libadwaita's <c>--window-radius</c>).</summary>
    internal const int CornerRadius = 15;

    private readonly bool _hasEdge;
    private WindowShadow? _shadow;
    // The radius the corners are cut to in device pixels: read by the render thread, changed while it is idle.
    private float _cornerRadius;
    private bool _cornersChanged;
    private WindowShadow.Style _shadowStyle;

    /// <summary>Whether the window's corners are rounded and it has a shadow now.</summary>
    internal bool IsRounded => _hasEdge && !_maximized && !_fullScreen && _tiled == XdgToplevel.ResizeEdge.None;

    /// <summary>Whether the edge a configure (or a setting) leaves the window with is another than the one shown, so that a frame must show it.</summary>
    private bool EdgeChanges(bool activated) =>
        _hasEdge && (IsRounded != _cornerRadius > 0 || (IsRounded && StyleOf(activated) != _shadowStyle));

    private WindowShadow.Style StyleOf(bool activated) =>
        (activated ? WindowShadow.Style.Active : WindowShadow.Style.Inactive) |
        (Contrast.IsIncreased ? WindowShadow.Style.HighContrast : WindowShadow.Style.Inactive);

    /// <summary>
    /// Sets the corners and the shadow for the frame about to be drawn, whose commit shows them: on the UI thread, the
    /// render thread idle.
    /// </summary>
    private void ApplyEdge()
    {
        if (!_hasEdge) return;
        var radius = IsRounded ? MathF.Min(CornerRadius, MathF.Min(_metrics.Size.Width, _metrics.Size.Height) / 2) * _metrics.Scale : 0;
        _cornersChanged |= radius != _cornerRadius;
        Volatile.Write(ref _cornerRadius, radius);
        if (!_mapped) return;
        var (width, height) = (Math.Max(1, (int)MathF.Round(_metrics.Size.Width)), Math.Max(1, (int)MathF.Round(_metrics.Size.Height)));
        // The window is the view alone: without this the compositor would count the shadow in, place the window by the
        // shadow's edge and maximize the two together.
        XdgSurface.SetWindowGeometry(_xdgSurface, 0, 0, width, height);
        _shadowStyle = StyleOf(_activated);
        if (IsRounded) (_shadow ??= new WindowShadow(_wayland, _surface)).Show(width, height, _metrics.Scale, _shadowStyle, _opacity);
        else _shadow?.Hide();
    }

    private void DropShadow()
    {
        _shadow?.Dispose();
        _shadow = null;
    }
}
