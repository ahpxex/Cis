using Cis.Interop.Linux;

namespace Cis.Platform.Linux;

/// <summary>
/// What the app asks of the window beyond its size and place. Wayland leaves most of it to the compositor alone, with no
/// request a client can make: which desktops show a window, where it is listed, whether captures have it, and the
/// buttons of a title bar the compositor draws.
/// </summary>
internal sealed unsafe partial class LinuxView
{
    // How opaque the window is drawn, and the object that tells the compositor (0 until first asked).
    private float _opacity = 1;
    private nint _alpha;

    /// <remarks>With the compositor's alpha modifiers, from the window's next frame; its shadow fades with it.</remarks>
    public bool TrySetOpacity(float opacity)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        if (!(opacity is >= 0 and <= 1)) throw new ArgumentOutOfRangeException(nameof(opacity), opacity, "An opacity is from 0 to 1.");
        if (_wayland.AlphaModifier == 0) return false;
        if (opacity == _opacity) return true;
        _opacity = opacity;
        RequestFrame();
        return true;
    }

    /// <summary>The compositor's factor for an opacity: all of 32 bits for opaque.</summary>
    internal static uint AlphaFactor(float opacity) => (uint)Math.Round(opacity * (double)uint.MaxValue);

    /// <summary>Sends the opacity for the frame about to be drawn, whose commit applies it.</summary>
    private void ApplyOpacity()
    {
        if (_alpha == 0)
        {
            if (_opacity == 1) return;
            _alpha = WpAlphaModifierV1.GetSurface(_wayland.AlphaModifier, _surface);
        }
        WpAlphaModifierSurfaceV1.SetMultiplier(_alpha, AlphaFactor(_opacity));
    }

    private void DropOpacity()
    {
        if (_alpha != 0) WpAlphaModifierSurfaceV1.Destroy(_alpha);
        _alpha = 0;
    }

    public bool TrySetContentProtected(bool isProtected) => false;

    private AspectRatio? _aspectRatio;

    /// <remarks>Of the sizes the compositor offers from then on (<see cref="Offered"/>).</remarks>
    public bool TrySetAspectRatio(float? ratio, Size chrome = default)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        var kept = AspectRatio.Of(ratio, chrome);
        if (_toplevel == 0) return false;
        _aspectRatio = kept;
        return true;
    }

    /// <summary>
    /// The size the window takes of one the compositor offers: within its limits, and of its ratio while it floats (a
    /// maximized, tiled or full-screen window fills its place). Offered the one it has, it keeps it: the compositor is
    /// telling it something else (that it is active, say).
    /// </summary>
    private Size Offered(Size size)
    {
        size = KeepToLimits(size);
        if (_aspectRatio is not { } ratio || size == _size || _maximized || _fullScreen || _tiled != XdgToplevel.ResizeEdge.None) return size;
        var kept = ratio.Within(size);
        return KeepToLimits(new Size(MathF.Max(1, MathF.Round(kept.Width)), MathF.Max(1, MathF.Round(kept.Height))));
    }

    public bool TrySetOnAllDesktops(bool onAllDesktops) => false;

    public bool TrySetListed(bool listed) => false;

    /// <remarks>The compositor's title bar is its own; the buttons over one of the app's, the handler draws (<see cref="HandlerDrawsWindowButtons"/>).</remarks>
    public bool TrySetWindowButtons(bool visible, Point? position = null) => false;

    // Whether the window is in kiosk mode, and whether it was in full screen as that began.
    private bool _kiosk;
    private bool _fullScreenBeforeKiosk;

    /// <remarks>Taken out of full screen by the compositor (a key of the user's), it asks to go back in (<see cref="KeepKiosk"/>).</remarks>
    public bool TrySetKiosk(bool kiosk)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        if (_toplevel == 0 || Kind != WindowKind.Standard) return false;
        if (kiosk == _kiosk) return true;
        if (kiosk) _fullScreenBeforeKiosk = _fullScreen;
        _kiosk = kiosk;
        if (kiosk) XdgToplevel.SetFullscreen(_toplevel, 0);
        else if (!_fullScreenBeforeKiosk) XdgToplevel.UnsetFullscreen(_toplevel);
        return true;
    }

    /// <summary>The compositor configured the window, which was in full screen or not before: in kiosk mode it goes back in.</summary>
    private void KeepKiosk(bool wasFullScreen)
    {
        if (_kiosk && wasFullScreen && !_fullScreen) XdgToplevel.SetFullscreen(_toplevel, 0);
    }
}
