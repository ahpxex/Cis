using Cis.Platform;
using Cis.UI.Automation;

namespace Cis.UI;

public partial class Window
{
    // Null unless a development tool draws over the window: then each frame draws it, and picking takes the pointer.
    private WindowOverlay? _overlay;
    // The time of the frame being composed, for the overlay's flashes.
    private TimeSpan _frameTime;

    /// <summary>What a development tool draws over the content, if one does (see <see cref="WindowOverlay"/>).</summary>
    internal WindowOverlay? Overlay => _overlay;

    /// <summary>
    /// Changes the overlay <paramref name="owner"/> draws, making it if there is none; one another owner set is
    /// replaced (its picking ends with nothing picked). An overlay left with nothing to show goes, so a window nobody
    /// draws over does nothing for overlays.
    /// </summary>
    internal void ChangeOverlay(object owner, Action<WindowOverlay> change)
    {
        if (_overlay is { } current && current.Owner != owner) ClearOverlay(current.Owner);
        var overlay = _overlay ??= new WindowOverlay(owner);
        change(overlay);
        if (!DropOverlayIfEmpty()) Ask("its overlay changed");
        // Picking may have started or ended: the pointer is the arrow while it lasts.
        UpdateCursor();
    }

    /// <summary>Takes the overlay away if it has nothing left to show; returns whether it did.</summary>
    private bool DropOverlayIfEmpty()
    {
        if (_overlay is not { } overlay || overlay.Highlighted is not null || overlay.FlashesDamage || overlay.IsPicking) return false;
        ClearOverlay(overlay.Owner);
        return true;
    }

    /// <summary>Takes away the overlay <paramref name="owner"/> set, if it is still theirs: what it covered is redrawn, and picking ends.</summary>
    internal void ClearOverlay(object owner)
    {
        if (_overlay is not { } overlay || overlay.Owner != owner) return;
        _overlay = null;
        overlay.EndPicking(null);
        _main.DetachedDamage = _main.DetachedDamage.Union(overlay.Painted);
        Ask("its overlay went");
        UpdateCursor();
    }

    /// <summary>Leaves the overlay out of the frames drawn from now on, or puts it back; false if there is none.</summary>
    internal bool HideOverlay(bool hidden)
    {
        if (_overlay is not { } overlay || overlay.Hidden == hidden) return _overlay is not null;
        overlay.Hidden = hidden;
        Ask(hidden ? "its overlay was hidden" : "its overlay was shown again");
        return true;
    }

    /// <summary>From <see cref="Compose"/>, after the content: draws the overlay, and redraws what it covered and covers.</summary>
    private void ComposeOverlay(WindowOverlay overlay, Rect view)
    {
        // The content's own damage, not the overlay's: flashing what the flashes redraw would never end.
        overlay.NoteDamage(_main.FullDamage ? view : _main.Damage, _frameTime);
        var before = overlay.Painted;
        var painted = overlay.Draw(_main.Context, this, _frameTime, _metrics.Scale, out var animating);
        _main.Damage = _main.Damage.Union(before).Union(painted);
        if (animating) Ask("its overlay's flashes are fading");
    }

    /// <summary>
    /// While picking, the pointer is the tool's: moving highlights the element under it, a click picks that element,
    /// and the app gets neither. Returns whether the event was taken.
    /// </summary>
    private bool PickWithPointer(WindowOverlay overlay, in PointerEvent e)
    {
        switch (e.Kind)
        {
            case PointerEventKind.Move:
                overlay.Hovered = ElementInspector.ElementAt(this, e.Position);
                Ask("the element being picked changed");
                return true;
            case PointerEventKind.Down:
                return true;
            case PointerEventKind.Up:
                overlay.EndPicking(ElementInspector.ElementAt(this, e.Position));
                if (!DropOverlayIfEmpty()) Ask("an element was picked");
                return true;
            default:
                return false;
        }
    }
}
