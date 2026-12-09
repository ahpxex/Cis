using Cis.Platform;

namespace Cis.UI;

/// <summary>Modal elements (<see cref="Element.IsModal"/>): which one is active, and what follows when that changes.</summary>
/// <remarks>
/// Which modal is active is worked out when asked, from the few modal elements in the tree, so it is always what the
/// tree is now. What follows a change (the accessibility tree read afresh, focus moved in or given back) is settled
/// in a callback posted to the window's dispatcher: after the block that showed or removed the modal is built, and
/// after the element it asked to focus (<c>autoFocus</c>) took focus, so that request is kept.
/// </remarks>
public partial class Window
{
    // The modal elements in the window's tree, shown or not.
    private readonly List<Element> _modals = new();
    // Where focus was when each modal was shown, to give it back when it goes.
    private readonly Dictionary<Element, Element> _focusBeforeModal = new();
    // The active modal as last settled.
    private Element? _settledModal;
    private bool _modalSettlePosted;

    /// <summary>
    /// The modal element in charge: of those in the tree and shown (with every ancestor), the last in tree order, or
    /// one inside another; null if there is none.
    /// </summary>
    public Element? ActiveModal
    {
        get
        {
            Element? active = null;
            foreach (var modal in _modals)
            {
                if (!IsShownInTree(modal)) continue;
                if (active is null || IsWithin(modal, active) || (!IsWithin(active, modal) && Precedes(active, modal))) active = modal;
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
        if (_focused is { } focused && !IsWithin(focused, element) && IsShownInTree(element)) _focusBeforeModal[element] = focused;
        OnModalsChanged();
    }

    /// <summary>Which modal is active may have changed: settles it once the work under way is done.</summary>
    internal void OnModalsChanged()
    {
        // Before the window opens there is nothing to settle yet: opening asks again.
        if (_modalSettlePosted || _dispatcher is not { } dispatcher) return;
        _modalSettlePosted = true;
        dispatcher.Post(SettleModal);
    }

    private void SettleModal()
    {
        _modalSettlePosted = false;
        var active = ActiveModal;
        var previous = _settledModal;
        if (active != previous)
        {
            _settledModal = active;
            // Another part of the tree is read: what stood for the old part ends, and the window's children change.
            if (_accessibilityActive && _content is { } content)
            {
                RetireAccessibility(content);
                _view?.NotifyAccessibilityChanged(null, AccessibilityChanges.Children);
            }
            // The modal went (not one opened over it): focus goes back where it was before it, if it can go there now.
            var gone = previous is not null && (previous.Window != this || !_modals.Contains(previous) || !IsShownInTree(previous));
            if (gone && _focusBeforeModal.Remove(previous!, out var before) && (_focused is null || IsWithin(_focused, previous!)) && CanFocus(before))
            {
                SetFocus(before, _lastInputWasKeyboard);
                if (_focused == before) ShowInScrollers(before);
            }
            // Focus is inside the active modal, or nowhere if nothing in it takes it.
            if (active is not null && (_focused is null || !IsWithin(_focused, active)))
            {
                SetFocus(null, visible: false);
                _ = MoveFocus(forward: true);
            }
            NotifyAccessibilityFocus();
        }
        // Where focus was is kept only for modals still in the tree.
        if (_focusBeforeModal.Count > _modals.Count || _focusBeforeModal.Keys.Any(m => m.Window != this))
        {
            foreach (var modal in _focusBeforeModal.Keys.Where(m => m.Window != this || !_modals.Contains(m)).ToList()) _focusBeforeModal.Remove(modal);
        }
    }

    private static bool IsShownInTree(Element element)
    {
        for (var e = element; e is not null; e = e.Parent)
        {
            if (!e.IsVisible) return false;
        }
        return true;
    }

    /// <summary>Whether <paramref name="first"/> comes before <paramref name="second"/> in tree order (neither inside the other).</summary>
    private static bool Precedes(Element first, Element second)
    {
        var a = Ancestry(first);
        var b = Ancestry(second);
        var depth = 0;
        while (depth < a.Count && depth < b.Count && a[depth] == b[depth]) depth++;
        // They part below a common ancestor: the child of it nearer the start comes first.
        if (depth == 0 || depth >= a.Count || depth >= b.Count) return false;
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
