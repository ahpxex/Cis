using Cis.Platform;
using Cis.Threading;

namespace Cis.UI;

/// <summary>
/// A drag selecting text that reaches an edge of the reader goes on past it: on pages, once it has rested at the
/// left or right edge for a moment, the pages turn that way, and again each moment it stays there after they rest;
/// in a scrolled column, at the top or bottom edge, the column scrolls, the faster the further past the edge the
/// pointer is. The selection follows to where the pointer is. It never goes past the document's first or last page
/// (see <see cref="TurnedPast"/>): a selection is in one document. A press that hasn't moved from where it was made
/// (a click, however the hand shakes) does neither.
/// </summary>
public sealed partial class FlowDocumentReader
{
    /// <summary>How near an edge of the pages or the column (or past it) a drag selecting text turns or scrolls them.</summary>
    internal const float EdgeZone = 24;

    /// <summary>How long a drag selecting text rests at the edge of the pages before they turn; longer than a turn's slide.</summary>
    internal static readonly TimeSpan EdgeTurnDelay = TimeSpan.FromMilliseconds(500);

    /// <summary>How fast a column scrolls under a drag selecting text, in points a second, for each point it is into the edge.</summary>
    internal const float EdgeScrollRate = 20;

    /// <summary>The fastest a drag selecting text scrolls a column, in points a second.</summary>
    internal const float MaxEdgeScrollSpeed = 2400;

    /// <summary>How far a press moves from where it was made before it is a drag that turns or scrolls at an edge.</summary>
    internal const float EdgeDragSlop = 4;

    // Where the pointer selecting was pressed and where it is, in the reader, and whether it has gone from there; the timer that turns pages while it rests at an edge (made in the
    // window's dispatcher once needed, let go of when the reader leaves the window); and the window scrolling the
    // column each frame while it is at an edge, with when the last of those frames was.
    private Point _pressPoint;
    private Point _dragPoint;
    private bool _dragLeftPress;
    private DispatcherTimer? _edgeTimer;
    private Window? _edgeScrollWindow;
    private TimeSpan? _lastEdgeFrame;

    /// <summary>
    /// Which edge <paramref name="point"/> (in the reader) is at or past, along the way the reader moves on, and how far
    /// into the edge it is: on pages -1 the left and 1 the right, in a column -1 the top and 1 the bottom; 0 for none.
    /// </summary>
    private (int Edge, float Depth) EdgeAt(Point point)
    {
        float near, far, at;
        if (_mode == ReadingMode.Paged)
        {
            var strip = _strip.Bounds;
            (near, far, at) = (strip.Left, strip.Right, point.X);
        }
        else
        {
            var viewport = _scroller.Bounds;
            (near, far, at) = (viewport.Top, viewport.Bottom, point.Y);
        }
        // An edge zone no deeper than a third of the room, so a small reader still has a middle.
        var zone = MathF.Min(EdgeZone, (far - near) / 3);
        if (at < near + zone) return (-1, near + zone - at);
        if (at > far - zone) return (1, at - (far - zone));
        return (0, 0);
    }

    /// <summary>The pointer selecting moved to <paramref name="point"/>: turning or scrolling starts at an edge, and stops away from one.</summary>
    private void DragSelectionTo(Point point)
    {
        _dragPoint = point;
        if (!_dragLeftPress)
        {
            var (dx, dy) = (point.X - _pressPoint.X, point.Y - _pressPoint.Y);
            if ((dx * dx) + (dy * dy) < EdgeDragSlop * EdgeDragSlop) return;
            _dragLeftPress = true;
        }
        var (edge, _) = EdgeAt(point);
        if (edge == 0)
        {
            StopEdgeDrag();
            return;
        }
        if (_mode == ReadingMode.Paged)
        {
            // While pages slide, the moment at the edge counts from when they rest (PagesRestedUnderDrag).
            if (Window is not { } window || _renderingWindow is not null) return;
            _edgeTimer ??= window.Dispatcher.CreateTimer(OnEdgeTimer);
            if (!_edgeTimer.IsScheduled) _edgeTimer.Start(EdgeTurnDelay);
        }
        else if (_edgeScrollWindow is null && Window is { } window)
        {
            _edgeScrollWindow = window;
            _lastEdgeFrame = null;
            window.Rendering += _onEdgeScroll;
            window.RequestFrame();
        }
    }

    /// <summary>A drag selecting text was pressed at <paramref name="point"/>: nothing turns or scrolls until it moves from there.</summary>
    private void StartDragSelection(Point point)
    {
        _pressPoint = _dragPoint = point;
        _dragLeftPress = false;
    }

    /// <summary>Stops turning or scrolling at an edge: the drag ended or left the edge, or what it selected in changed.</summary>
    private void StopEdgeDrag()
    {
        _edgeTimer?.Stop();
        if (_edgeScrollWindow is { } window)
        {
            window.Rendering -= _onEdgeScroll;
            _edgeScrollWindow = null;
        }
    }

    /// <summary>The pointer rested at an edge of the pages: they turn that way, unless there are none further.</summary>
    private void OnEdgeTimer()
    {
        if (!_selecting || _mode != ReadingMode.Paged || _layout is null) return;
        var (edge, _) = EdgeAt(_dragPoint);
        if (edge == 0) return;
        SelectTo(_dragPoint);
        var spread = _spreadIndex + (edge * Flow);
        if (spread < 0 || spread >= SpreadCount()) return;
        GoToSpread(spread, animate: true);
        // The selection reaches onto the new pages once they rest, and the next moment at the edge counts from then:
        // at the end of the slide (OnWindowRendering), or now if they went straight to their place.
        if (_renderingWindow is null) PagesRestedUnderDrag();
    }

    /// <summary>Pages a drag selecting text turned came to rest: the selection reaches onto them, and another moment at the edge turns them again.</summary>
    private void PagesRestedUnderDrag()
    {
        SelectTo(_dragPoint);
        DragSelectionTo(_dragPoint);
    }

    /// <summary>Each frame while the pointer selecting is at the top or bottom edge of a column: scrolls it on, and the selection follows.</summary>
    private void OnEdgeScrollFrame(FrameTiming timing)
    {
        if (!_selecting || _mode != ReadingMode.Scroll || _layout is null)
        {
            StopEdgeDrag();
            return;
        }
        var (edge, depth) = EdgeAt(_dragPoint);
        if (edge == 0)
        {
            StopEdgeDrag();
            return;
        }
        var elapsed = _lastEdgeFrame is { } last ? (float)(timing.TargetTime - last).TotalSeconds : 0;
        _lastEdgeFrame = timing.TargetTime;
        var speed = MathF.Min(MaxEdgeScrollSpeed, depth * EdgeScrollRate);
        // Nothing further to scroll to: it rests there until the pointer moves again.
        if (elapsed > 0 && !_scroller.ScrollBy(0, edge * speed * elapsed))
        {
            StopEdgeDrag();
            return;
        }
        SelectTo(_dragPoint);
        _edgeScrollWindow?.RequestFrame();
    }
}
