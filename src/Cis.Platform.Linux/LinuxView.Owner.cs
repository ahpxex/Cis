using Cis.Interop.Linux;

namespace Cis.Platform.Linux;

/// <summary>
/// Windows owned by another (<see cref="ViewOptions.Owner"/>): the toplevel is the owner's child
/// (<c>xdg_toplevel.set_parent</c>), so the compositor keeps it above the owner and treats the two as one app's window
/// and its tool (GNOME's mutter minimizes them together, KWin and sway stack it above); hidden with the owner and shown
/// again with it, and closed before it.
/// </summary>
/// <remarks>
/// Wayland gives clients no positions, so an owned window can't be moved with its owner by the app: the compositor
/// places a child above its parent, and moves it with it where it does (mutter attaches modal children only). A
/// utility panel doesn't hide while the app is in the background, as it does on macOS and Windows: showing it again
/// would map a new toplevel, which compositors give the keyboard, taking it from the window the user came back to.
/// </remarks>
internal sealed partial class LinuxView
{
    private readonly LinuxView? _owner;
    private readonly List<LinuxView> _owned = new();
    // Whether the window waits, unmapped, for its owner to show again: it was shown, or asked to be, while the owner was hidden.
    private bool _hiddenWithOwner;

    /// <summary>The view <paramref name="options"/> say owns the window, checked: a view of this platform, open.</summary>
    private static LinuxView? OwnerOf(LinuxPlatform platform, ViewOptions options)
    {
        if (options.Owner is not { } owner) return null;
        if (owner is not LinuxView view || view._platform != platform) throw new ArgumentException("A view's owner is a view of the same platform.", nameof(options));
        ObjectDisposedException.ThrowIf(view._closed, view);
        return view;
    }

    /// <summary>The views the window owns, in the order they opened (for the window tests).</summary>
    internal IReadOnlyList<LinuxView> Owned => _owned;

    /// <summary>Whether the window waits, hidden, for its owner to show (for the window tests).</summary>
    internal bool IsHiddenWithOwner => _hiddenWithOwner;

    /// <summary>Whether the windows it owns are hidden with it: it isn't shown, as asked or with its own owner.</summary>
    private bool HidesOwned => _hidden || _hiddenWithOwner;

    /// <summary>
    /// The toplevel was just made: it is its owner's child, and the toplevels it owns are its (they lost their parent
    /// as its last toplevel went, the compositor taking the parent's parent, none).
    /// </summary>
    private void ParentToplevels()
    {
        if (_owner is { _toplevel: not 0 } owner) XdgToplevel.SetParent(_toplevel, owner._toplevel);
        foreach (var owned in _owned)
        {
            if (owned._toplevel != 0) XdgToplevel.SetParent(owned._toplevel, _toplevel);
        }
    }

    /// <summary>Hides the windows it owns that show, as it hides: they come back as it does.</summary>
    private void HideOwned()
    {
        foreach (var owned in _owned.ToArray())
        {
            if (owned._closed || owned.HidesOwned) continue;
            owned._hiddenWithOwner = true;
            // As the owner itself does: the popups beside it go first, then the windows it owns.
            owned.DismissPopupsOn();
            owned.HideOwned();
            owned.Unmap();
            owned.ReportVisibility();
        }
    }

    /// <summary>Shows again the windows it owns that hid with it, as it shows.</summary>
    private void ShowOwned()
    {
        foreach (var owned in _owned.ToArray())
        {
            if (owned._closed || !owned._hiddenWithOwner || owned._hidden) continue;
            owned._hiddenWithOwner = false;
            owned.Map(null);
            owned._frameRequested = true;
            owned.ReportVisibility();
            owned.ShowOwned();
        }
    }

    /// <summary>Closes the windows the view owns, last opened first, before its own goes.</summary>
    private void CloseOwned()
    {
        while (_owned.Count > 0)
        {
            var owned = _owned[^1];
            owned.Dispose();
            _ = _owned.Remove(owned);
        }
    }

    /// <summary>The window went: its owner no longer has it.</summary>
    private void LeaveOwner() => _ = _owner?._owned.Remove(this);
}
