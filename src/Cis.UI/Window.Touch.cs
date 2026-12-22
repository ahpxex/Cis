using System.Numerics;
using Cis.Platform;
using Cis.Threading;

namespace Cis.UI;

/// <summary>
/// Touch screens: the window recognizes scrolling, the momentum after it, and two fingers' pinch and turn from the
/// touch pointers itself, as phones do, rather than leaving them to each control. A trackpad's system recognizes these
/// and sends them as scroll and gesture events; a touch screen's sends only its fingers, so the window turns them into
/// the same events, and what handles a trackpad handles a finger the same.
/// </summary>
/// <remarks>
/// <para>
/// A touch on what can scroll (see <see cref="Element.TouchDrags"/>) is held back from the elements: for
/// <see cref="TouchPressDelay"/>, or until it lifts (a tap: its press and release are delivered then) or moves past the
/// drag threshold. Moved, it is decided: an element on its way up that takes drags that way keeps it (its press is
/// delivered if it wasn't, then the move); else the first that scrolls that way gets it as scroll events with phases,
/// the content following the finger from where it crossed the threshold, and a press delivered after the delay is
/// cancelled. Lifted while moving, the scroll ends and coasts on from the speed of the finger's last moments
/// (<see cref="ScrollVelocity"/>, <see cref="KineticScroll"/>) as momentum scroll events, one each frame, until it
/// slows to a stop, nothing takes it any more (an end reached), or another touch, a press, a scroll from another
/// device, or the window hiding stops it. Momentum is the user's own motion carried on, not an animation of the app's,
/// so it doesn't stop for <see cref="ReducesMotion"/>: phones and the systems' own touchpad momentum coast on too.
/// </para>
/// <para>
/// A second finger on what an undecided or scrolling finger is on makes two fingers the window follows: once either
/// moves past the threshold (at once, when the first was scrolling), what they touched gets the scroll of their middle
/// and, once their distance changes or they turn by more than the threshold, magnify and rotate gesture events, as a
/// trackpad's pinch and rotation, each starting with the change since the fingers came together, so the scale and angle
/// follow the fingers exactly. Lifting one ends the pinch and turn; the other scrolls on. More fingers while the
/// window follows a gesture reach nothing until they lift.
/// </para>
/// <para>
/// Everything is kept in fixed arrays and the window's reused event arguments: following a finger allocates nothing.
/// </para>
/// </remarks>
public partial class Window
{
    /// <summary>
    /// How long a touch on what can scroll is held back from the elements before its press is delivered, unless it
    /// lifts or moves past the drag threshold first: iOS's delay for touches in a scroll view (Android waits 100
    /// milliseconds). A scroll that starts within it leaves the elements untouched: no button shows pressed, no row is
    /// selected, focus stays where it was.
    /// </summary>
    public static readonly TimeSpan TouchPressDelay = TimeSpan.FromMilliseconds(150);

    /// <summary>
    /// How long a finger rests on an element that takes drags after a hold (<see cref="TouchDrags.AfterHold"/>, a text
    /// box selecting) before it moves, for the drag to be the element's rather than a scroll: a phone's long press.
    /// </summary>
    public static readonly TimeSpan TouchHoldTime = TimeSpan.FromMilliseconds(500);

    /// <summary>How many fingers the window follows at once; more go straight to the elements.</summary>
    private const int MaxTouches = 10;

    private readonly TouchContact[] _touches = new TouchContact[MaxTouches];
    private int _touchCount;
    // Delivers the presses of touches held back long enough (made once the window has a dispatcher).
    private DispatcherTimer? _touchPressTimer;

    // The window's gesture, once started: the fingers it follows are those InGesture (one or two). Where their middle
    // was at the last event, what it goes to (what the first finger touched, else the element that scrolled), and
    // whether the scroll it sends has begun.
    private bool _gestureStarted;
    private Point _gestureAt;
    private Element? _gestureTarget;
    private Element? _gestureTaker;
    private bool _gestureScrollBegan;
    private readonly ScrollVelocity _gestureVelocity = new();
    // Two fingers: their distance and angle when they started (or the one sent last, once begun), and whether their
    // pinch and turn have begun.
    private float _pinchSpan;
    private float _pinchAngle;
    private bool _magnifying;
    private bool _rotating;
    // The momentum after a finger threw what it scrolled.
    private TouchFling? _fling;

    /// <summary>What the window is doing with a finger it follows.</summary>
    private enum TouchState : byte
    {
        /// <summary>Held back: nothing has been delivered, nor decided.</summary>
        Waiting,

        /// <summary>Its press was delivered after the delay; still the window's to take for scrolling if it moves.</summary>
        Pressed,

        /// <summary>One of the fingers of the window's gesture: its events reach no element.</summary>
        Gesture,

        /// <summary>Came while the window's gesture was under way: reaches nothing until it lifts.</summary>
        Ignored,
    }

    private struct TouchContact
    {
        /// <summary>Its press, to deliver late.</summary>
        public PointerEvent Down;

        /// <summary>Its latest event.</summary>
        public PointerEvent Last;

        /// <summary>What it touched, when it was held back.</summary>
        public Element? Target;

        /// <summary>When it was held back, on the dispatcher's clock (which the press delay is timed on).</summary>
        public long HeldAt;

        public TouchState State;

        /// <summary>One of the (at most two) fingers the window's gesture follows, or would once they move.</summary>
        public bool InGesture;

        /// <summary>Its press stopped a fling: lifted, it taps nothing, as on a phone.</summary>
        public bool StoppedFling;
    }

    /// <summary>A touch pointer's event, from the platform: what the window does with the finger (see the remarks above).</summary>
    private void DispatchTouch(in PointerEvent e)
    {
        var index = IndexOfTouch(e.PointerId);
        switch (e.Kind)
        {
            case PointerEventKind.Down:
                // Down again without going up: the platform lost its release, and what it was is let go of first.
                if (index >= 0) LiftTouch(index, e with { Kind = PointerEventKind.Cancel, Buttons = PointerButtons.None, ChangedButton = PointerButtons.None, ClickCount = 0 });
                if (IsOpen) TouchDown(e);
                break;
            case PointerEventKind.Move:
                if (index < 0) DispatchPointer(e);
                else TouchMoved(index, e);
                break;
            case PointerEventKind.Up:
            case PointerEventKind.Cancel:
                if (index < 0) DispatchPointer(e);
                else LiftTouch(index, e);
                break;
            default:
                DispatchPointer(e);
                break;
        }
    }

    private int IndexOfTouch(long id)
    {
        for (var i = 0; i < _touchCount; i++)
        {
            if (_touches[i].Down.PointerId == id) return i;
        }
        return -1;
    }

    private void TouchDown(in PointerEvent e)
    {
        var stopped = StopFling(e.Timestamp);
        if (_gestureStarted)
        {
            // A second finger joins the scroll under way: they scroll by their middle from here, and may pinch.
            if (GestureFingers() == 1 && _touchCount < MaxTouches)
            {
                AddTouch(e, TouchState.Gesture, null, inGesture: true, stopped);
                _gestureAt = GestureMiddle();
                StartPinch(fromDown: false);
            }
            else if (_touchCount < MaxTouches)
            {
                AddTouch(e, TouchState.Ignored, null, inGesture: false, stopped);
            }
            return;
        }
        if (_touchCount == MaxTouches)
        {
            DispatchPointer(e);
            return;
        }
        // A finger still undecided, and this one: perhaps two fingers' gesture, which their moving decides.
        for (var i = 0; i < _touchCount; i++)
        {
            if (_touches[i].State is not (TouchState.Waiting or TouchState.Pressed) || AnyInGesture()) continue;
            _touches[i].InGesture = true;
            AddTouch(e, TouchState.Waiting, HitTest(e.Position), inGesture: true, stopped);
            return;
        }
        // A press that closes popups does only that, at once; one on nothing that scrolls is the elements' at once.
        if (!(_popups.Count > 0 && WouldDismissPopupsAt(e.Position)) && HitTest(e.Position) is { } hit && IsOverTouchGestures(hit))
        {
            AddTouch(e, TouchState.Waiting, hit, inGesture: false, stopped);
            ScheduleTouchPresses();
            return;
        }
        DispatchPointer(e);
    }

    private void AddTouch(in PointerEvent e, TouchState state, Element? target, bool inGesture, bool stoppedFling)
    {
        _touches[_touchCount++] = new TouchContact
        {
            Down = e,
            Last = e,
            Target = target,
            HeldAt = _dispatcher?.Time.GetTimestamp() ?? 0,
            State = state,
            InGesture = inGesture,
            StoppedFling = stoppedFling,
        };
    }

    private void RemoveTouchAt(int index)
    {
        _touchCount--;
        if (index < _touchCount) Array.Copy(_touches, index + 1, _touches, index, _touchCount - index);
        _touches[_touchCount] = default;
    }

    private bool AnyInGesture()
    {
        for (var i = 0; i < _touchCount; i++)
        {
            if (_touches[i].InGesture) return true;
        }
        return false;
    }

    private int GestureFingers()
    {
        var count = 0;
        for (var i = 0; i < _touchCount; i++)
        {
            if (_touches[i].InGesture) count++;
        }
        return count;
    }

    /// <summary>The middle of the fingers the window's gesture follows, where they are now.</summary>
    private Point GestureMiddle()
    {
        var sum = Point.Zero;
        var count = 0;
        for (var i = 0; i < _touchCount; i++)
        {
            if (!_touches[i].InGesture) continue;
            sum += _touches[i].Last.Position;
            count++;
        }
        return count == 0 ? _gestureAt : sum / count;
    }

    /// <summary>
    /// Whether a touch on <paramref name="hit"/> may be the window's: something from it up scrolls with touch, or acts
    /// on two fingers, before anything that takes every drag itself.
    /// </summary>
    private static bool IsOverTouchGestures(Element hit)
    {
        if (!hit.IsEffectivelyEnabled) return false;
        for (var element = hit; element is not null; element = element.Parent)
        {
            if ((element.TouchDrags & TouchDrags.Any) == TouchDrags.Any) return false;
            if (element.TakesTouchPan(Orientation.Horizontal) || element.TakesTouchPan(Orientation.Vertical) ||
                element.TakesTouchGesture(GestureKind.Magnify) || element.TakesTouchGesture(GestureKind.Rotate))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// What scrolls with a finger on <paramref name="path"/> that moved mostly along <paramref name="axis"/>, after it
    /// rested still that long or not (<paramref name="held"/>): the first element from it up that scrolls that way,
    /// unless one before it takes drags that way, or, held, one anywhere on the way takes drags after a hold. Null for
    /// the elements'.
    /// </summary>
    private static Element? TouchPanTaker(Element? path, Orientation axis, bool held)
    {
        if (path is null || !path.IsEffectivelyEnabled) return null;
        if (held)
        {
            for (var element = path; element is not null; element = element.Parent)
            {
                if ((element.TouchDrags & TouchDrags.AfterHold) != 0) return null;
            }
        }
        var way = axis == Orientation.Horizontal ? TouchDrags.Horizontal : TouchDrags.Vertical;
        for (var element = path; element is not null; element = element.Parent)
        {
            if ((element.TouchDrags & way) != 0) return null;
            if (element.TakesTouchPan(axis)) return element;
        }
        return null;
    }

    private void TouchMoved(int index, in PointerEvent e)
    {
        ref var touch = ref _touches[index];
        touch.Last = e;
        switch (touch.State)
        {
            case TouchState.Ignored:
                return;
            case TouchState.Gesture:
                FollowGesture(e.Timestamp, e.Modifiers);
                return;
        }
        var past = IsPastDragThreshold(touch.Down.Position, e.Position);
        if (touch.InGesture)
        {
            // Two fingers, either past the threshold: they scroll, pinch and turn.
            if (past) StartTwoFingers(e);
            else if (touch.State == TouchState.Pressed) DispatchPointer(e);
            return;
        }
        if (!past)
        {
            if (touch.State == TouchState.Pressed) DispatchPointer(e);
            return;
        }
        var moved = e.Position - touch.Down.Position;
        var axis = MathF.Abs(moved.X) >= MathF.Abs(moved.Y) ? Orientation.Horizontal : Orientation.Vertical;
        var held = e.Timestamp - touch.Down.Timestamp >= TouchHoldTime;
        var path = touch.Target is { } target && target.Window == this ? target : HitTest(touch.Down.Position);
        if (TouchPanTaker(path, axis, held) is { } taker) StartPan(index, taker, e);
        else GiveTouchToElements(index);
    }

    /// <summary>The finger at <paramref name="index"/> is the elements' from now: its press, if held back, and its latest move are delivered.</summary>
    private void GiveTouchToElements(int index)
    {
        var touch = _touches[index];
        RemoveTouchAt(index);
        if (touch.State == TouchState.Waiting)
        {
            DispatchPointer(touch.Down);
            if (!IsOpen) return;
        }
        if (touch.Last.Kind == PointerEventKind.Move) DispatchPointer(touch.Last);
    }

    /// <summary>The finger at <paramref name="index"/> scrolls <paramref name="taker"/> (or what is around it), from <paramref name="e"/> on.</summary>
    private void StartPan(int index, Element taker, in PointerEvent e)
    {
        ref var touch = ref _touches[index];
        var pressed = touch.State == TouchState.Pressed;
        var moved = e.Position - touch.Down.Position;
        touch.State = TouchState.Gesture;
        touch.InGesture = true;
        StartGesture(touch.Target, taker);
        // From where the finger crossed the threshold, so that what scrolls doesn't jump by it.
        var threshold = InputSettingsNow.DragThreshold;
        _gestureAt = new Point(e.Position.X - Excess(moved.X, threshold.Width), e.Position.Y - Excess(moved.Y, threshold.Height));
        if (pressed)
        {
            CancelTouchPress(touch.Last);
            if (!IsOpen) return;
        }
        FollowGesture(e.Timestamp, e.Modifiers);

        static float Excess(float distance, float threshold) => MathF.Sign(distance) * MathF.Max(0, MathF.Abs(distance) - threshold);
    }

    /// <summary>Two fingers not yet the window's moved: they are its gesture from now, from where they are.</summary>
    private void StartTwoFingers(in PointerEvent e)
    {
        Element? target = null;
        for (var i = 0; i < _touchCount; i++)
        {
            ref var touch = ref _touches[i];
            if (!touch.InGesture) continue;
            target ??= touch.Target;
        }
        StartGesture(target, null);
        _gestureAt = GestureMiddle();
        StartPinch(fromDown: true);
        // The presses delivered after the delay are cancelled, each looked up afresh: what that runs may close the window.
        for (var i = 0; i < _touchCount; i++)
        {
            if (!_touches[i].InGesture) continue;
            var wasPressed = _touches[i].State == TouchState.Pressed;
            _touches[i].State = TouchState.Gesture;
            if (!wasPressed) continue;
            CancelTouchPress(_touches[i].Last);
            if (!IsOpen) return;
        }
        FollowGesture(e.Timestamp, e.Modifiers);
    }

    private void StartGesture(Element? target, Element? taker)
    {
        _gestureStarted = true;
        _gestureTarget = target;
        _gestureTaker = taker;
        _gestureScrollBegan = false;
        _gestureVelocity.Reset();
        _magnifying = false;
        _rotating = false;
    }

    /// <summary>
    /// Takes the distance and angle of the gesture's two fingers as where their pinch and turn start from: where they
    /// went down (<paramref name="fromDown"/>, two fingers that came together), or where they are (one joining a scroll).
    /// </summary>
    private void StartPinch(bool fromDown)
    {
        _magnifying = false;
        _rotating = false;
        if (TwoGestureFingers(out var first, out var second, fromDown)) (_pinchSpan, _pinchAngle) = SpanAndAngle(first, second);
    }

    private bool TwoGestureFingers(out Point first, out Point second, bool fromDown = false)
    {
        first = second = default;
        var count = 0;
        for (var i = 0; i < _touchCount; i++)
        {
            if (!_touches[i].InGesture) continue;
            var at = fromDown ? _touches[i].Down.Position : _touches[i].Last.Position;
            if (count++ == 0) first = at;
            else second = at;
        }
        return count == 2;
    }

    private static (float Span, float Angle) SpanAndAngle(Point first, Point second)
    {
        var between = second - first;
        // With y down, the angle grows clockwise, as Rotate's delta does.
        return (MathF.Sqrt((between.X * between.X) + (between.Y * between.Y)), MathF.Atan2(between.Y, between.X));
    }

    /// <summary>Sends what the gesture's fingers did since the last event: the scroll of their middle, and their pinch and turn.</summary>
    private void FollowGesture(TimeSpan time, KeyModifiers modifiers)
    {
        var middle = GestureMiddle();
        if (TwoGestureFingers(out var first, out var second))
        {
            FollowPinch(first, second, middle, time, modifiers);
            if (!IsOpen || !_gestureStarted) return;
        }
        // Content follows the finger: a finger moving up scrolls on toward the end, as a trackpad's natural scrolling.
        var delta = new Vector2(_gestureAt.X - middle.X, _gestureAt.Y - middle.Y);
        _gestureAt = middle;
        if (delta == Vector2.Zero) return;
        var phase = _gestureScrollBegan ? GesturePhase.Changed : GesturePhase.Began;
        _gestureScrollBegan = true;
        _gestureVelocity.Add(time, delta);
        _ = RouteTouchScroll(GestureTarget(), new ScrollEvent(middle, delta, ScrollUnit.Logical, phase, false, modifiers, time));
    }

    /// <summary>Sends the change of the two fingers' distance and angle as magnify and rotate, each once it went past the threshold.</summary>
    private void FollowPinch(Point first, Point second, Point middle, TimeSpan time, KeyModifiers modifiers)
    {
        var (span, angle) = SpanAndAngle(first, second);
        var threshold = MathF.Max(InputSettingsNow.DragThreshold.Width, InputSettingsNow.DragThreshold.Height);
        if (_pinchSpan > 0 && span > 0 && (_magnifying || MathF.Abs(span - _pinchSpan) > threshold) && span != _pinchSpan)
        {
            var phase = _magnifying ? GesturePhase.Changed : GesturePhase.Began;
            _magnifying = true;
            var scale = (span / _pinchSpan) - 1;
            _pinchSpan = span;
            _ = RouteTouchGesture(GestureTarget(), new GestureEvent(GestureKind.Magnify, middle, scale, phase, modifiers, time));
            if (!IsOpen || !_gestureStarted) return;
        }
        var turned = AngleBetween(_pinchAngle, angle);
        // Turned so far that each finger went round the middle by more than the threshold.
        if (turned != 0 && (_rotating || MathF.Abs(turned) * span / 2 > threshold))
        {
            var phase = _rotating ? GesturePhase.Changed : GesturePhase.Began;
            _rotating = true;
            _pinchAngle = angle;
            _ = RouteTouchGesture(GestureTarget(), new GestureEvent(GestureKind.Rotate, middle, turned, phase, modifiers, time));
        }

        static float AngleBetween(float from, float to)
        {
            var turn = to - from;
            if (turn > MathF.PI) turn -= MathF.Tau;
            else if (turn <= -MathF.PI) turn += MathF.Tau;
            return turn;
        }
    }

    /// <summary>Ends the two fingers' pinch and turn, where begun, with <paramref name="phase"/>.</summary>
    private void EndPinch(GesturePhase phase, TimeSpan time, KeyModifiers modifiers)
    {
        var middle = _gestureAt;
        if (_magnifying)
        {
            _magnifying = false;
            _ = RouteTouchGesture(GestureTarget(), new GestureEvent(GestureKind.Magnify, middle, 0, phase, modifiers, time));
            if (!IsOpen) return;
        }
        if (_rotating)
        {
            _rotating = false;
            _ = RouteTouchGesture(GestureTarget(), new GestureEvent(GestureKind.Rotate, middle, 0, phase, modifiers, time));
        }
    }

    /// <summary>What the gesture's events go to: what its first finger touched while it is in the window, else what scrolled with it; null to hit-test where they are.</summary>
    private Element? GestureTarget() =>
        _gestureTarget is { } target && target.Window == this ? target : _gestureTaker is { } taker && taker.Window == this ? taker : null;

    /// <summary>The finger at <paramref name="index"/> went up, or was cancelled (<paramref name="e"/>).</summary>
    private void LiftTouch(int index, in PointerEvent e)
    {
        var touch = _touches[index];
        RemoveTouchAt(index);
        var cancelled = e.Kind == PointerEventKind.Cancel;
        switch (touch.State)
        {
            case TouchState.Ignored:
                return;
            case TouchState.Gesture:
                GestureFingerLifted(e, cancelled);
                return;
            case TouchState.Pressed:
                if (touch.InGesture) PartnerAlone();
                DispatchPointer(e);
                return;
            case TouchState.Waiting:
                if (touch.InGesture) PartnerAlone();
                if (cancelled || touch.StoppedFling) return;
                // A tap: its press and release, as they came.
                DispatchPointer(touch.Down);
                if (IsOpen) DispatchPointer(e);
                return;
        }
    }

    /// <summary>One of two fingers not yet a gesture lifted: the other is a finger of its own again.</summary>
    private void PartnerAlone()
    {
        for (var i = 0; i < _touchCount; i++)
        {
            if (!_touches[i].InGesture) continue;
            _touches[i].InGesture = false;
            if (_touches[i].State == TouchState.Waiting) ScheduleTouchPresses();
        }
    }

    private void GestureFingerLifted(in PointerEvent e, bool cancelled)
    {
        var left = GestureFingers();
        var phase = cancelled ? GesturePhase.Cancelled : GesturePhase.Ended;
        if (left > 0)
        {
            // From two fingers to one: their pinch and turn end, and the one left scrolls on from where it is.
            EndPinch(phase, e.Timestamp, e.Modifiers);
            _gestureAt = GestureMiddle();
            return;
        }
        EndPinch(phase, e.Timestamp, e.Modifiers);
        if (!IsOpen) return;
        var target = GestureTarget();
        var at = _gestureAt;
        _gestureStarted = false;
        _gestureTarget = null;
        _gestureTaker = null;
        var velocity = _gestureVelocity.Release(e.Timestamp);
        if (!_gestureScrollBegan) return;
        _gestureScrollBegan = false;
        _ = RouteTouchScroll(target, new ScrollEvent(at, Vector2.Zero, ScrollUnit.Logical, phase, false, e.Modifiers, e.Timestamp));
        if (cancelled || velocity == Vector2.Zero || !IsOpen) return;
        _fling ??= new TouchFling(this);
        _fling.Start(velocity, e.Timestamp, target, at, e.Modifiers);
    }

    /// <summary>Tells what holds a press delivered after the delay that the window took the finger: the press is cancelled, its button doesn't click.</summary>
    private void CancelTouchPress(in PointerEvent last) =>
        DispatchPointer(last with { Kind = PointerEventKind.Cancel, Buttons = PointerButtons.None, ChangedButton = PointerButtons.None, ClickCount = 0 });

    /// <summary>Has the presses of fingers held back delivered once they have waited the delay.</summary>
    private void ScheduleTouchPresses()
    {
        if (_dispatcher is null) return;
        _touchPressTimer ??= _dispatcher.CreateTimer(OnTouchPressTimer);
        if (!_touchPressTimer.IsScheduled) _touchPressTimer.Start(TouchPressDelay);
    }

    private void OnTouchPressTimer() => Reactive.Reactive.Batch(this, static window => window.DeliverHeldPresses());

    /// <summary>Delivers the presses of the fingers held back for the delay, still and alone; waits again for those that haven't.</summary>
    private void DeliverHeldPresses()
    {
        if (!IsOpen || _dispatcher is not { } dispatcher) return;
        var next = TimeSpan.MaxValue;
        for (var i = 0; i < _touchCount; i++)
        {
            ref var touch = ref _touches[i];
            if (touch.State != TouchState.Waiting || touch.InGesture || touch.StoppedFling) continue;
            var waited = dispatcher.Time.GetElapsedTime(touch.HeldAt);
            if (waited < TouchPressDelay)
            {
                if (TouchPressDelay - waited < next) next = TouchPressDelay - waited;
                continue;
            }
            touch.State = TouchState.Pressed;
            var down = touch.Down;
            var last = touch.Last;
            DispatchPointer(down);
            if (IsOpen && last.Kind == PointerEventKind.Move) DispatchPointer(last);
            if (!IsOpen) return;
            // What the press ran may have changed the fingers (a modal shown cancels them): look again from the start.
            i = -1;
            next = TimeSpan.MaxValue;
        }
        if (next != TimeSpan.MaxValue) _touchPressTimer?.Start(next);
    }

    /// <summary>Stops a fling coasting, telling what it scrolled it ended; returns whether one was.</summary>
    private bool StopFling(TimeSpan time) => _fling is { IsMoving: true } fling && fling.Stop(time, tell: true);

    /// <summary>Forgets every finger and the gesture, telling no one (the window closed, or its input was reset).</summary>
    private void ForgetTouches()
    {
        Array.Clear(_touches, 0, _touchCount);
        _touchCount = 0;
        _gestureStarted = false;
        _gestureTarget = null;
        _gestureTaker = null;
        _gestureScrollBegan = false;
        _magnifying = false;
        _rotating = false;
        _touchPressTimer?.Dispose();
        _touchPressTimer = null;
        _fling?.Stop(TimeSpan.Zero, tell: false);
    }

    /// <summary>Whether a press at <paramref name="point"/> would close popups (see <see cref="DismissPopupsOutside"/>), changing nothing.</summary>
    private bool WouldDismissPopupsAt(Point point)
    {
        for (var i = _popups.Count - 1; i >= 0; i--)
        {
            var popup = _popups[i];
            if (popup.PassesThrough) continue;
            if (popup.Content.IsVisible && Covers(popup, point))
            {
                if (popup.Anchor is null) continue;
                return false;
            }
            if (popup.LightDismiss) return true;
        }
        return false;
    }

    /// <summary>
    /// Sends a scroll the window made of a finger (or its momentum) to <paramref name="target"/> and up, or to what is
    /// under it where there is no target; returns whether an element took it.
    /// </summary>
    internal bool RouteTouchScroll(Element? target, in ScrollEvent e) => RouteScroll(target ?? HitTest(e.Position), e);

    private bool RouteTouchGesture(Element? target, in GestureEvent e) => RouteGesture(target ?? HitTest(e.Position), e);
}
