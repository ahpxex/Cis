using Cis.Platform;

namespace Cis.UI;

/// <summary>Modal elements (<see cref="Element.IsModal"/>): which one is active, and what follows when that changes.</summary>
/// <remarks>
/// Which modal is active is worked out when asked, from the few modal elements in the tree, so it is always what the
/// tree is now. The accessibility tree reads it the same way, so a change is told at once: what stood for the old
/// part ends and the window's children change. Focus follows later, in a callback posted to the window's dispatcher
/// (moved in, or given back): after the block that showed or removed the modal is built, and after the element it
/// asked to focus (<c>autoFocus</c>) took focus, so that request is kept.
/// </remarks>
public partial class Window
{
    // The modal elements in the window's tree, shown or not.
    private readonly List<Element> _modals = new();
    // Where focus was when each modal was shown, to give it back when it goes; dropped when it leaves the tree.
    private readonly Dictionary<Element, Element> _focusBeforeModal = new();
    // The active modal the accessibility tree was last told of.
    private Element? _exposedModal;
    // The active modal focus was last settled for; on leaving the tree it is dropped, and the settle to come is told
    // it left and where focus goes back to.
    private Element? _settledModal;
    private bool _settledModalLeft;
    private Element? _focusLeftBehind;
    private bool _modalSettlePosted;
    // Whether focus was taken from what had it (removed, hidden, disabled) since the last settle.
    private bool _modalFocusLost;

    /// <summary>
    /// The modal element in charge: of those in the tree and shown (with every ancestor), the last in tree order, or
    /// one inside another; null if there is none. A popup's element comes after the content, and after the popups opened
    /// before it, and counts as inside its anchor: a popup that takes focus opened from a modal is in charge.
    /// </summary>
    public Element? ActiveModal
    {
        get
        {
            Element? active = null;
            foreach (var modal in _modals)
            {
                if (!IsUsableInTree(modal)) continue;
                if (active is null || IsLogicallyWithin(modal, active) || (!IsLogicallyWithin(active, modal) && Precedes(active, modal))) active = modal;
            }
            return active;
        }
    }

    /// <summary>Whether the window has any modal elements, shown or not.</summary>
    internal bool HasModals => _modals.Count > 0;

    /// <summary><paramref name="element"/>, modal, joined the tree or became modal.</summary>
    internal void AddModal(Element element)
    {
        _modals.Add(element);
        OnModalShown(element);
    }

    /// <summary><paramref name="element"/> left the tree or stopped being modal.</summary>
    internal void RemoveModal(Element element)
    {
        _modals.Remove(element);
        OnModalsChanged();
    }

    /// <summary>
    /// <paramref name="element"/>, modal, may have been shown: remembers where focus is, if it is outside it, to give
    /// back when it goes.
    /// </summary>
    internal void OnModalShown(Element element)
    {
        if (_focused is { } focused && !IsLogicallyWithin(focused, element) && IsShownInTree(element)) _focusBeforeModal[element] = focused;
        OnModalsChanged();
    }

    /// <summary>
    /// Which modal is active may have changed: tells the accessibility tree now, and settles focus once the work under
    /// way is done.
    /// </summary>
    internal void OnModalsChanged()
    {
        var active = ActiveModal;
        if (active != _exposedModal)
        {
            _exposedModal = active;
            // Another part of the tree is read: what stood for the old part ends, and the window's children change.
            if (_accessibilityActive && (_content is not null || _popups.Count > 0))
            {
                if (_content is { } content) RetireAccessibility(content);
                foreach (var popup in _popups) RetireAccessibility(popup.Content);
                _view?.NotifyAccessibilityChanged(null, AccessibilityChanges.Children);
            }
        }
        // Before the window opens there is no focus to settle yet: opening asks again.
        if (_modalSettlePosted || _dispatcher is not { } dispatcher) return;
        _modalSettlePosted = true;
        dispatcher.Post(SettleModal);
    }

    /// <summary>
    /// <paramref name="element"/>'s subtree is leaving the tree: nothing here keeps what is in it. A settled modal in it
    /// leaves behind only where focus goes back to, for the posted settle.
    /// </summary>
    internal void ForgetModalsWithin(Element element)
    {
        if (_settledModal is { } settled && IsWithin(settled, element))
        {
            _settledModal = null;
            _settledModalLeft = true;
            _focusLeftBehind = _focusBeforeModal.GetValueOrDefault(settled);
        }
        else if (!_settledModalLeft)
        {
            // A modal shown and gone before focus was settled for it (a popup closed by the input after the one that
            // opened it, before the posted settle ran): if focus was in it, it goes back where it was before it all the
            // same, as the posted settle finds focus gone.
            foreach (var (modal, before) in _focusBeforeModal)
            {
                if (modal == _settledModal || !IsWithin(modal, element)) continue;
                _settledModalLeft = true;
                _focusLeftBehind = before;
                break;
            }
        }
        // Where focus goes back to is leaving too: it goes back where focus was before the modal it is in, as that modal
        // would give it on going, and so on out. A subtree leaves an element at a time, what is in a modal before the
        // modal: if the modal stays, it is in charge and focus goes into it all the same; if it goes too, focus goes
        // back past it.
        for (var steps = 0; _focusLeftBehind is { } behind && IsWithin(behind, element); steps++)
        {
            var before = FocusBeforeModalHolding(behind, static _ => true);
            _focusLeftBehind = before == behind || steps > _focusBeforeModal.Count ? null : before;
        }
        List<Element>? gone = null;
        foreach (var (modal, before) in _focusBeforeModal)
        {
            if (IsWithin(modal, element) || IsWithin(before, element)) (gone ??= []).Add(modal);
        }
        if (gone is null) return;
        foreach (var modal in gone) _focusBeforeModal.Remove(modal);
    }

    /// <summary>Whether anything here may hold an element that leaves the tree (<see cref="ForgetModalsWithin"/>).</summary>
    internal bool HoldsModalState => _settledModal is not null || _focusLeftBehind is not null || _focusBeforeModal.Count > 0;

    /// <summary>
    /// What had focus can't keep it: while a modal is active, focus goes to the first thing in it that takes it, once
    /// the work under way is done (which may give focus somewhere itself).
    /// </summary>
    private void OnModalFocusLost()
    {
        _modalFocusLost = true;
        OnModalsChanged();
    }

    /// <summary>
    /// Settles focus now, after a modal closed, rather than once the work under way is done: a control that closes
    /// its own modal (a menu when an item is chosen) and then runs the app's code, which expects focus back where it
    /// was. The settle posted earlier finds nothing left to do.
    /// </summary>
    internal void SettleModalFocus()
    {
        if (_modalSettlePosted) SettleModal();
    }

    private void SettleModal()
    {
        _modalSettlePosted = false;
        // The window's menu bars are inert under a modal that isn't one of their menus.
        ForEachMenuBar(0, static (bar, _) => bar.UpdateBlocked());
        var active = ActiveModal;
        var previous = _settledModal;
        var left = _settledModalLeft;
        var focusLost = _modalFocusLost && _view is not null;
        _modalFocusLost = false;
        // Where focus was is kept only for elements still modal.
        if (_focusBeforeModal.Count > _modals.Count || _focusBeforeModal.Keys.Any(m => !_modals.Contains(m) && m != previous))
        {
            foreach (var modal in _focusBeforeModal.Keys.Where(m => !_modals.Contains(m) && m != previous).ToList()) _focusBeforeModal.Remove(modal);
        }
        var changed = active != previous || left;
        if (changed)
        {
            _settledModal = active;
            _settledModalLeft = false;
            // The modal went (not one opened over it): focus goes back where it was before it, if focus was in it (or,
            // when it left the tree, went with it) and can go there now.
            Element? before = null;
            var focusWasInIt = false;
            if (left)
            {
                before = _focusLeftBehind;
                _focusLeftBehind = null;
                focusWasInIt = _focused is null;
            }
            else if (previous is not null && (!_modals.Contains(previous) || !IsUsableInTree(previous)) && _focusBeforeModal.Remove(previous, out var kept))
            {
                before = kept;
                focusWasInIt = _focused is null || IsLogicallyWithin(_focused, previous);
            }
            // Where focus was may be in a modal hidden in the same go: back where focus was before that one, and so on out.
            for (var steps = 0; before is not null && !CanFocus(before) && steps <= _focusBeforeModal.Count; steps++)
            {
                var further = FocusBeforeModalHolding(before, static modal => !IsUsableInTree(modal));
                if (further == before) break;
                before = further;
            }
            if (before is not null && focusWasInIt && CanFocus(before))
            {
                SetFocus(before, _lastInputWasKeyboard);
                if (_focused == before) ShowInScrollers(before);
            }
        }
        if (!changed && !focusLost) return;
        // Focus is inside the active modal, or nowhere if nothing in it takes it.
        if (active is not null && (_focused is null || !IsLogicallyWithin(_focused, active)))
        {
            SetFocus(null, visible: false);
            _ = MoveFocus(forward: true);
        }
        NotifyAccessibilityFocus();
    }

    /// <summary>
    /// Where focus was before the innermost modal that holds <paramref name="element"/> (of those <paramref name="counts"/>
    /// accepts, with where focus was kept): outside that modal, or null if it was nowhere to go back to;
    /// <paramref name="element"/> itself if no such modal holds it.
    /// </summary>
    private Element? FocusBeforeModalHolding(Element element, Func<Element, bool> counts)
    {
        Element? innermost = null;
        foreach (var modal in _focusBeforeModal.Keys)
        {
            if (counts(modal) && IsLogicallyWithin(element, modal) && (innermost is null || IsLogicallyWithin(modal, innermost))) innermost = modal;
        }
        return innermost is null ? element : _focusBeforeModal.GetValueOrDefault(innermost);
    }

    internal static bool IsShownInTree(Element element)
    {
        for (var e = element; e is not null; e = e.Parent)
        {
            if (!e.IsVisible) return false;
        }
        return true;
    }

    /// <summary>Whether <paramref name="element"/> and all it is in are shown and none is inert (<see cref="Element.IsInert"/>): there to use.</summary>
    internal static bool IsUsableInTree(Element element)
    {
        for (var e = element; e is not null; e = e.Parent)
        {
            if (!e.IsVisible || e.IsInert) return false;
        }
        return true;
    }

    /// <summary>
    /// Whether <paramref name="first"/> comes before <paramref name="second"/> in tree order (neither inside the other):
    /// under different roots, as their roots come (the content, then the popups as they opened).
    /// </summary>
    private bool Precedes(Element first, Element second)
    {
        var a = Ancestry(first);
        var b = Ancestry(second);
        if (a[0] != b[0]) return RootOrder(a[0]) < RootOrder(b[0]);
        var depth = 0;
        while (depth < a.Count && depth < b.Count && a[depth] == b[depth]) depth++;
        // They part below a common ancestor: the child of it nearer the start comes first.
        if (depth >= a.Count || depth >= b.Count) return false;
        var parent = a[depth - 1];
        return parent.IndexOfChild(a[depth]) < parent.IndexOfChild(b[depth]);

        static List<Element> Ancestry(Element element)
        {
            var path = new List<Element>();
            for (var e = element; e is not null; e = e.Parent) path.Add(e);
            path.Reverse();
            return path;
        }
    }
}
