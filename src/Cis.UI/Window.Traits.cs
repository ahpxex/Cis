using Cis.Platform;

namespace Cis.UI;

/// <summary>
/// What an app asks of a window beyond its size and place: how it is drawn, whether captures have it, its ratio, which
/// desktops and lists show it, kiosk mode, its buttons.
/// </summary>
/// <remarks>
/// Each is given to the platform when the window opens and whenever it is set while open. What a platform doesn't have
/// (<see cref="IPlatformView"/> says which) it refuses, and the property then reads as at first: an app that has to know,
/// say that a recovery key isn't kept out of captures, reads it back once the window is open.
/// </remarks>
public partial class Window
{
    private float _opacity = 1;
    private bool _contentProtected;
    private float? _aspectRatio;
    private bool _onAllDesktops;
    private bool _kiosk;
    private bool _listed = true;
    private bool _showsButtons = true;
    private Point? _buttonsPosition;

    /// <summary>
    /// How opaque the whole window is drawn, its frame and shadow too, from 0 to 1, as at first
    /// (<see cref="IPlatformView.TrySetOpacity"/>). An element's own is <see cref="Element.Opacity"/>, and a window whose
    /// background shows what is behind it is <see cref="Transparent"/>.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">It isn't from 0 to 1.</exception>
    public float Opacity
    {
        get => _opacity;
        set
        {
            if (!(value is >= 0 and <= 1)) throw new ArgumentOutOfRangeException(nameof(value), value, "An opacity is from 0 to 1.");
            if (_opacity == value) return;
            _opacity = _view is { } view && !view.TrySetOpacity(value) ? 1 : value;
        }
    }

    /// <summary>
    /// Whether the window is kept out of screenshots, recordings and shared screens, as far as the system does that for
    /// an app (<see cref="IPlatformView.TrySetContentProtected"/>).
    /// </summary>
    public bool IsContentProtected
    {
        get => _contentProtected;
        set
        {
            if (_contentProtected == value) return;
            _contentProtected = value;
            if (_view is { } view && !view.TrySetContentProtected(value)) _contentProtected = false;
        }
    }

    /// <summary>
    /// The width over the height its content keeps as the user resizes the window (16f / 9 for a video), or null, as at
    /// first, for any (<see cref="IPlatformView.TrySetAspectRatio"/>). The size it opens at is still
    /// <see cref="InitialSize"/>: give it one of the ratio.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">It isn't positive and finite.</exception>
    public float? AspectRatio
    {
        get => _aspectRatio;
        set
        {
            if (value is { } ratio && !(ratio > 0 && float.IsFinite(ratio))) throw new ArgumentOutOfRangeException(nameof(value), value, "An aspect ratio is positive and finite.");
            if (_aspectRatio == value) return;
            _aspectRatio = value;
            ApplyAspectRatio();
        }
    }

    /// <summary>Tells the platform the ratio of the content, apart from the bars the window draws beside it.</summary>
    private void ApplyAspectRatio()
    {
        if (_view is { } view && !view.TrySetAspectRatio(_aspectRatio, new Size(0, _menuBarBand + _titleBarStrip))) _aspectRatio = null;
    }

    /// <summary>Whether the window shows on every one of the user's desktops: macOS's Spaces alone (<see cref="IPlatformView.TrySetOnAllDesktops"/>).</summary>
    public bool ShowsOnAllDesktops
    {
        get => _onAllDesktops;
        set
        {
            if (_onAllDesktops == value) return;
            _onAllDesktops = value;
            if (_view is { } view && !view.TrySetOnAllDesktops(value)) _onAllDesktops = false;
        }
    }

    /// <summary>
    /// Whether the window is in kiosk mode: over everything on its screen, in full screen, and not the user's to take out
    /// of it (<see cref="IPlatformView.TrySetKiosk"/>). <see cref="IsFullScreen"/> follows once the system's transition is
    /// done, and <see cref="SetFullScreen"/> does nothing meanwhile. Answer <see cref="Closing"/> to keep it from being
    /// closed, and leave the user, or their keeper, a way out.
    /// </summary>
    public bool IsKiosk
    {
        get => _kiosk;
        set
        {
            if (_kiosk == value) return;
            _kiosk = value;
            if (_view is { } view && !view.TrySetKiosk(value)) _kiosk = false;
        }
    }

    /// <summary>
    /// Whether the system lists the window for the user to switch to, as at first: in Windows' taskbar and Alt+Tab, and in
    /// macOS's Window menu and Mission Control (<see cref="IPlatformView.TrySetListed"/>). Panels and owned windows never are.
    /// </summary>
    public bool IsListed
    {
        get => _listed;
        set
        {
            if (_listed == value) return;
            _listed = value;
            if (_view is { } view && !view.TrySetListed(value)) _listed = true;
        }
    }

    /// <summary>
    /// Whether the window has its buttons (close, minimize, maximize), as at first: for content that shows the commands
    /// itself. The system's buttons (<see cref="IPlatformView.TrySetWindowButtons"/>) and those Cis draws over an overlaid
    /// title bar (<see cref="IPlatformView.HandlerDrawsWindowButtons"/>) alike.
    /// </summary>
    public bool ShowsWindowButtons
    {
        get => _showsButtons;
        set
        {
            if (_showsButtons == value) return;
            _showsButtons = value;
            ApplyWindowButtons();
        }
    }

    /// <summary>
    /// Where the row of the system's buttons starts, its top left corner from the window's, over an overlaid title bar
    /// (<see cref="TitleBarStyle.Overlay"/>), for a header taller than the system's; null, as at first, for the system's
    /// own place. Only macOS moves them.
    /// </summary>
    public Point? WindowButtonsPosition
    {
        get => _buttonsPosition;
        set
        {
            if (_buttonsPosition == value) return;
            _buttonsPosition = value;
            ApplyWindowButtons();
        }
    }

    private void ApplyWindowButtons()
    {
        if (_view is not { } view) return;
        if (_chrome?.Buttons is { } drawn)
        {
            drawn.IsAsked = _showsButtons;
            _buttonsPosition = null;
            return;
        }
        if (view.TrySetWindowButtons(_showsButtons, _buttonsPosition)) return;
        // Refused for the place alone: they still show or not as asked.
        _buttonsPosition = null;
        if (!view.TrySetWindowButtons(_showsButtons)) _showsButtons = true;
    }

    /// <summary>As the window opens: gives the platform what was asked before, of all that isn't as at first.</summary>
    private void ApplyTraits()
    {
        var view = _view!;
        if (_opacity != 1 && !view.TrySetOpacity(_opacity)) _opacity = 1;
        if (_contentProtected && !view.TrySetContentProtected(true)) _contentProtected = false;
        if (_aspectRatio is not null) ApplyAspectRatio();
        if (_onAllDesktops && !view.TrySetOnAllDesktops(true)) _onAllDesktops = false;
        if (!_listed && !view.TrySetListed(false)) _listed = true;
        if (!_showsButtons || _buttonsPosition is not null) ApplyWindowButtons();
        if (_kiosk && !view.TrySetKiosk(true)) _kiosk = false;
    }
}
