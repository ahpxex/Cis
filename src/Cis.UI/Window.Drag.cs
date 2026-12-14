using Cis.Graphics;
using Cis.Platform;

namespace Cis.UI;

/// <summary>
/// Drags over the window, from another app or this one: where they go and what a drop there does; and drags of the
/// window's elements (<see cref="Element.DragSource"/>).
/// </summary>
/// <remarks>
/// <para>
/// A drag has no pointer of its own here and is not hover: it shows no pointer-over state, tooltips or cursors. It goes
/// to the topmost element under it that hit-tests (inside the modal shown, if there is one), up through its ancestors
/// until one takes it, as a press would. Each element asked of it (<see cref="Element.DragOver"/>) is told when it no
/// longer is (<see cref="Element.DragLeave"/>): the drag moved where it isn't asked, left, was dropped or given up.
/// </para>
/// <para>
/// An element drags once the primary button pressed on it (or on what is in it) moves <see cref="DragThreshold"/>
/// points with it held, unless something in it took the pointer for itself (a button being pressed, a slider, a text
/// box selecting): then the system drags it, and the press is cancelled. Its picture is what the window shows of it,
/// captured from the window's last frame (on platforms that capture frames) a moment after the drag starts.
/// </para>
/// </remarks>
public partial class Window
{
    /// <summary>How far, in logical units, a press moves before what it pressed on starts to drag.</summary>
    public const float DragThreshold = 4;

    /// <summary>A press of the primary button on an element that drags, until it is far enough to start it, or goes up.</summary>
    private readonly record struct DragPress(long PointerId, Point Position, Element Source);

    private DragPress? _dragPress;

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
        _dragPress = null;
    }

    /// <summary>A primary press on <paramref name="hit"/>: remembered when it or an ancestor drags, so a move may start the drag.</summary>
    private void PressedOnDragSource(Element? hit, in PointerEvent e)
    {
        _dragPress = null;
        // Touch drags on a long press, a gesture of its own, which no platform here has yet.
        if (e.Type == PointerType.Touch || _view is not { SupportsDragOut: true }) return;
        for (var element = hit; element is not null; element = element.Parent)
        {
            if (element.DragSource is null) continue;
            if (element.IsEffectivelyEnabled) _dragPress = new DragPress(e.PointerId, e.Position, element);
            return;
        }
    }

    /// <summary>
    /// A move of the pointer pressed on what drags: once it is far enough, the drag starts, unless what is in the
    /// element took the pointer for itself, or the element makes nothing to drag this time.
    /// </summary>
    /// <returns>Whether the drag started, which takes the pointer: the move goes nowhere else.</returns>
    private bool StartDragFrom(DragPress press, in PointerEvent e)
    {
        if ((e.Buttons & PointerButtons.Primary) == 0)
        {
            _dragPress = null;
            return false;
        }
        var dx = e.Position.X - press.Position.X;
        var dy = e.Position.Y - press.Position.Y;
        if (dx * dx + dy * dy < DragThreshold * DragThreshold) return false;
        _dragPress = null;
        var source = press.Source;
        if (source.Window != this || !source.IsEffectivelyEnabled || source.DragSource is not { } make || _view is not { } view) return false;
        if (_captures.TryGetValue(press.PointerId, out var capture) && capture.Explicit && capture.Element != source) return false;
        var data = make();
        // The app's code may have closed the window, or taken the element away.
        if (data is null || source.Window != this || !IsOpen) return false;
        var bounds = source.BoundsInWindow.Intersect(new Rect(0, 0, view.Metrics.Size.Width, view.Metrics.Size.Height));
        if (bounds.Width <= 0 || bounds.Height <= 0) return false;
        var session = view.StartDrag(new DragStart
        {
            Content = data.Content,
            LocalData = data.LocalData,
            Allowed = data.Allowed,
            AllowedWithin = data.AllowedWithin,
            ImageBounds = bounds,
        });
        _ = Dispatcher.Observe(FollowDrag(view, session, data, bounds));
        return true;
    }

    /// <summary>Gives the drag its picture, from the window's frame, then tells the app what the drop did.</summary>
    private static async Task FollowDrag(IPlatformView view, IDragSession session, DragData data, Rect bounds)
    {
        if (view is IViewCapture capture)
        {
            CapturedFrame? frame = null;
            try
            {
                frame = await capture.CaptureAsync();
            }
            catch (InvalidOperationException)
            {
                // The renderer had no image to give (its device was lost), or the window closed: the drag shows none.
            }
            if (frame is not null && Crop(frame, bounds) is { } image) session.SetImage(image);
        }
        var effect = await session.Completion;
        data.Completed?.Invoke(effect);
    }

    /// <summary>The part of <paramref name="frame"/> within <paramref name="bounds"/> (logical units), as a bitmap; null when none of it is.</summary>
    internal static Bitmap? Crop(CapturedFrame frame, Rect bounds)
    {
        var scale = frame.Scale;
        var left = Math.Clamp((int)MathF.Floor(bounds.X * scale), 0, frame.PixelWidth);
        var top = Math.Clamp((int)MathF.Floor(bounds.Y * scale), 0, frame.PixelHeight);
        var right = Math.Clamp((int)MathF.Ceiling(bounds.Right * scale), 0, frame.PixelWidth);
        var bottom = Math.Clamp((int)MathF.Ceiling(bounds.Bottom * scale), 0, frame.PixelHeight);
        if (right <= left || bottom <= top) return null;
        var width = right - left;
        return Bitmap.Create(width, bottom - top, (frame, left, top, width), static (pixels, state) =>
        {
            // The frame is premultiplied BGRA, the bitmap premultiplied RGBA.
            var (frame, left, top, width) = state;
            var source = frame.Pixels.AsSpan();
            for (var y = 0; y < pixels.Length / (width * 4); y++)
            {
                var from = source.Slice(((top + y) * frame.PixelWidth + left) * 4, width * 4);
                var to = pixels.Slice(y * width * 4, width * 4);
                for (var x = 0; x < to.Length; x += 4)
                {
                    to[x] = from[x + 2];
                    to[x + 1] = from[x + 1];
                    to[x + 2] = from[x];
                    to[x + 3] = from[x + 3];
                }
            }
        });
    }
}
