using Cis.Platform;

namespace Cis.UI;

/// <summary>A window that opens where the user left it (<see cref="PlacementName"/>).</summary>
public partial class Window
{
    // How far a window opens from another of its name that is where it would be, across and down.
    private const float CascadeStep = 24;

    // Where the window opens: the app's own placement, or the one remembered; null to open centered at its initial size.
    private WindowPlacement? _opening;
    // Whether the size it opens at is the user's, as the app kept it, so it isn't fitted to its content.
    private bool _opensAtKeptSize;
    // Whether the window drew a frame: until then its placement settles as it opens, which isn't the user's doing.
    private bool _hasDrawn;

    /// <summary>
    /// A name the app remembers the window's placement under (<see cref="Application.WindowPlacements"/>): it opens where it
    /// was last, at the size it had, maximized or in full screen if it was, in this run or an earlier one, with nothing for
    /// the app to keep. Null, as at first, to open as the app gives it. One name for each window that has a place of its
    /// own ("main", "inspector").
    /// </summary>
    /// <remarks>
    /// <para>
    /// The first time, and until the user (or the app) moves or resizes it, it opens as the app gives it. A place on no
    /// screen now, as on a display since unplugged, opens it centered at its size. A window the user can't resize keeps the
    /// app's size and only its place. Opened while another of its name is open right there, it opens a step below and to the
    /// right, and not in full screen. <see cref="InitialPlacement"/> goes before what is remembered. Kiosk mode isn't.
    /// </para>
    /// <para>
    /// A Wayland compositor doesn't tell a window its place nor take one from it: there it keeps its size, and whether it was
    /// maximized or in full screen.
    /// </para>
    /// </remarks>
    /// <exception cref="ArgumentException">It is empty.</exception>
    /// <exception cref="InvalidOperationException">The window is open.</exception>
    public string? PlacementName
    {
        get => _placementName;
        set
        {
            if (value is not null) ArgumentException.ThrowIfNullOrEmpty(value);
            if (_view is not null) throw new InvalidOperationException("The window is open: name it before.");
            _placementName = value;
        }
    }

    private string? _placementName;

    /// <summary>Settles where the window opens, into <see cref="_opening"/>.</summary>
    private void FindOpeningPlacement(Application? application)
    {
        _hasDrawn = false;
        _opening = InitialPlacement;
        _opensAtKeptSize = InitialPlacement is not null;
        if (_opening is null && _placementName is { } name && application?.WindowPlacements.Find(name) is { } kept)
        {
            _opensAtKeptSize = (_abilities & WindowAbilities.Resize) != 0;
            if (!_opensAtKeptSize) kept = new WindowPlacement(new Rect(kept.Bounds.Position, WithChrome(InitialSize)), false);
            _opening = Cascaded(kept, name, application);
        }
        if (_opensFullScreen && _opening is { } opening) _opening = opening with { IsFullScreen = true };
    }

    /// <summary><paramref name="placement"/>, moved clear of the open windows of the same name, none exactly over another.</summary>
    private static WindowPlacement Cascaded(WindowPlacement placement, string name, Application application)
    {
        var moved = true;
        while (moved)
        {
            moved = false;
            foreach (var other in application.Windows)
            {
                if (other._placementName != name || other._placement.Peek() is not { } there) continue;
                placement = placement with { IsFullScreen = false };
                if (MathF.Abs(there.Bounds.X - placement.Bounds.X) >= 1 || MathF.Abs(there.Bounds.Y - placement.Bounds.Y) >= 1) continue;
                placement = placement with { Bounds = placement.Bounds.Offset(CascadeStep, CascadeStep) };
                moved = true;
            }
        }
        return placement;
    }

    /// <summary>The platform says the window is somewhere else: remembered, once it is open and drawn.</summary>
    private void RememberPlacement(in WindowPlacement placement)
    {
        if (_placementName is null || !_hasDrawn || _kiosk || Application is not { } application) return;
        application.WindowPlacements.Note(_placementName, placement);
    }
}
