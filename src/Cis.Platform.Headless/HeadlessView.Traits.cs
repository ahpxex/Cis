namespace Cis.Platform.Headless;

/// <summary>What an app can ask of its windows beyond their size and place, for <see cref="HeadlessOptions.WindowTraits"/>: Wayland has almost none of it.</summary>
[Flags]
public enum HeadlessWindowTraits
{
    None = 0,

    /// <summary>Drawing a window translucent (<see cref="IPlatformView.TrySetOpacity"/>).</summary>
    Opacity = 1 << 0,

    /// <summary>Keeping a window out of captures (<see cref="IPlatformView.TrySetContentProtected"/>).</summary>
    ContentProtection = 1 << 1,

    /// <summary>Showing a window on all desktops (<see cref="IPlatformView.TrySetOnAllDesktops"/>), as only macOS does.</summary>
    AllDesktops = 1 << 2,

    /// <summary>Leaving a window out of the system's lists (<see cref="IPlatformView.TrySetListed"/>).</summary>
    Listing = 1 << 3,

    /// <summary>Hiding the buttons the system draws (<see cref="IPlatformView.TrySetWindowButtons"/>).</summary>
    Buttons = 1 << 4,

    /// <summary>Moving them over an overlaid title bar, as only macOS does.</summary>
    ButtonPosition = 1 << 5,

    All = Opacity | ContentProtection | AllDesktops | Listing | Buttons | ButtonPosition,
}

/// <summary>What the app asks of the window beyond its size and place, recorded for tests to read.</summary>
public sealed partial class HeadlessView
{
    private bool Has(HeadlessWindowTraits trait) => _platform.SupportsMultipleViews && (_platform.Options.WindowTraits & trait) != 0;

    /// <summary>How opaque the window is drawn (<see cref="TrySetOpacity"/>): recorded, <see cref="Pixels"/> being its content alone.</summary>
    public float Opacity { get; private set; } = 1;

    /// <inheritdoc/>
    public bool TrySetOpacity(float opacity)
    {
        ThrowIfClosed();
        if (!(opacity is >= 0 and <= 1)) throw new ArgumentOutOfRangeException(nameof(opacity), opacity, "An opacity is from 0 to 1.");
        if (!Has(HeadlessWindowTraits.Opacity)) return false;
        Opacity = opacity;
        return true;
    }

    /// <summary>Whether the window is kept out of captures (<see cref="TrySetContentProtected"/>).</summary>
    public bool IsContentProtected { get; private set; }

    /// <inheritdoc/>
    public bool TrySetContentProtected(bool isProtected)
    {
        ThrowIfClosed();
        if (!Has(HeadlessWindowTraits.ContentProtection)) return false;
        IsContentProtected = isProtected;
        return true;
    }

    private AspectRatio? _aspectRatio;

    /// <inheritdoc/>
    /// <remarks>On a multi-view platform: <see cref="Resize"/>, the user's resizing, keeps to it.</remarks>
    public bool TrySetAspectRatio(float? ratio, Size chrome = default)
    {
        ThrowIfClosed();
        var kept = AspectRatio.Of(ratio, chrome);
        if (!_platform.SupportsMultipleViews) return false;
        _aspectRatio = kept;
        return true;
    }

    /// <summary>Whether the window shows on all desktops (<see cref="TrySetOnAllDesktops"/>).</summary>
    public bool IsOnAllDesktops { get; private set; }

    /// <inheritdoc/>
    public bool TrySetOnAllDesktops(bool onAllDesktops)
    {
        ThrowIfClosed();
        if (!Has(HeadlessWindowTraits.AllDesktops)) return false;
        IsOnAllDesktops = onAllDesktops;
        return true;
    }

    // Whether the window was in full screen, or going there, as kiosk mode began: it stays so as it ends.
    private bool _fullScreenBeforeKiosk;

    /// <summary>Whether the window is in kiosk mode (<see cref="TrySetKiosk"/>).</summary>
    public bool IsKiosk { get; private set; }

    /// <inheritdoc/>
    /// <remarks>Into full screen and out as <see cref="TrySetFullScreen"/> does, in posted work.</remarks>
    public bool TrySetKiosk(bool kiosk)
    {
        ThrowIfClosed();
        if (_bounds is null || !HasStandardFrame) return false;
        if (kiosk == IsKiosk) return true;
        if (kiosk) _fullScreenBeforeKiosk = _wantsFullScreen;
        IsKiosk = kiosk;
        return ChangeFullScreen(kiosk || _fullScreenBeforeKiosk);
    }

    /// <summary>Whether the system lists the window for switching to it (<see cref="TrySetListed"/>).</summary>
    public bool IsListed { get; private set; } = true;

    /// <inheritdoc/>
    public bool TrySetListed(bool listed)
    {
        ThrowIfClosed();
        if (!Has(HeadlessWindowTraits.Listing) || Kind != WindowKind.Standard || Owner is not null) return false;
        IsListed = listed;
        return true;
    }

    /// <summary>Whether the system's buttons on the window show (<see cref="TrySetWindowButtons"/>).</summary>
    public bool ShowsWindowButtons { get; private set; } = true;

    /// <summary>Where the system's buttons were put over the overlaid title bar; null for their own place.</summary>
    public Point? WindowButtonsPosition { get; private set; }

    /// <inheritdoc/>
    public bool TrySetWindowButtons(bool visible, Point? position = null)
    {
        ThrowIfClosed();
        if (!Has(HeadlessWindowTraits.Buttons) || _movesFromAnywhere || Kind == WindowKind.Popup || HandlerDrawsWindowButtons) return false;
        if (position is not null && (!_overlaidTitleBar || !Has(HeadlessWindowTraits.ButtonPosition))) return false;
        ShowsWindowButtons = visible;
        WindowButtonsPosition = position;
        return true;
    }
}
