using Cis.Platform;

namespace Cis.UI;

/// <summary>Files dragged over the window from another app: where they go and what a drop there does.</summary>
/// <remarks>
/// A drag has no pointer of its own here and is not hover: it shows no pointer-over state, tooltips or cursors. It goes
/// to the topmost element under it that hit-tests (inside the modal shown, if there is one), up through its ancestors
/// until one takes it, as a press would. Each element asked of it (<see cref="Element.DragOver"/>) is told when it no
/// longer is (<see cref="Element.DragLeave"/>): the drag moved where it isn't asked, left, was dropped or given up.
/// </remarks>
public partial class Window
{
    private readonly DragEventArgs _dragArgs = new();

    /// <summary>The elements asked of the drag last time it moved, and (while it is being routed) this time.</summary>
    private List<Element> _dragAsked = new(), _dragAskedNow = new();

    private DropEffects _dragEffect;

    DropEffects IViewHandler.OnDrag(in DragEvent e)
    {
        Reactive.Reactive.Batch((this, e), static state => state.Item1._dragEffect = state.Item1.DispatchDrag(state.e));
        return _dragEffect;
    }

    private DropEffects DispatchDrag(in DragEvent e)
    {
        var effect = DropEffects.None;
        var target = e.Kind == DragEventKind.Leave || !IsOpen ? null : DragTarget(e.Position);
        if (target is not null)
        {
            var args = _dispatchDepth == 0 ? _dragArgs : new DragEventArgs();
            args.Event = e;
            args.Source = target;
            args.Effect = DropEffects.None;
            args.Handled = false;
            _dispatchDepth++;
            try
            {
                for (var element = target; element is not null; element = element.Parent)
                {
                    if (!element.IsEffectivelyEnabled) continue;
                    if (e.Kind == DragEventKind.Over)
                    {
                        _dragAskedNow.Add(element);
                        element.OnDragOver(args);
                    }
                    else
                    {
                        element.OnDrop(args);
                    }
                    if (args.Handled || (args.Effect & e.Allowed) != 0 || element.Window != this) break;
                }
            }
            finally
            {
                _dispatchDepth--;
                args.Source = null!;
            }
            effect = OneOf(args.Effect & e.Allowed);
        }
        // Those asked before and not now are told it went: after a drop or as it leaves, all of them (none are asked
        // of a drop: it ends the drag).
        // By index: a handler closing the window forgets the drag, emptying the list.
        for (var i = 0; i < _dragAsked.Count; i++)
        {
            var element = _dragAsked[i];
            if (element.Window == this && !_dragAskedNow.Contains(element)) element.OnDragLeave();
        }
        (_dragAsked, _dragAskedNow) = (_dragAskedNow, _dragAsked);
        _dragAskedNow.Clear();
        return effect;
    }

    /// <summary>What a drag at <paramref name="point"/> goes to first: what a press there would hit, inside the modal shown.</summary>
    private Element? DragTarget(Point point)
    {
        var hit = HitTest(point);
        if (hit is not null && _modals.Count > 0 && ActiveModal is { } modal && !IsLogicallyWithin(hit, modal)) return null;
        return hit;
    }

    /// <summary>One effect of those an element set: a copy before a move before a link (it should set one).</summary>
    private static DropEffects OneOf(DropEffects effects) =>
        (effects & DropEffects.Copy) != 0 ? DropEffects.Copy : (effects & DropEffects.Move) != 0 ? DropEffects.Move : effects & DropEffects.Link;

    /// <summary>Forgets a drag in progress as the window closes: its elements are told nothing (they leave with it).</summary>
    private void ForgetDrag()
    {
        _dragAsked.Clear();
        _dragAskedNow.Clear();
    }
}
