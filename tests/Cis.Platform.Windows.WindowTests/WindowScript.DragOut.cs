using System.Runtime.InteropServices.Marshalling;
using Cis.Graphics;
using Cis.Interop.Windows;
using static Cis.Interop.Windows.Ole32;
using static Cis.Interop.Windows.User32;

namespace Cis.Platform.Windows.WindowTests;

/// <summary>
/// A drag the app starts, end to end with the real mouse (put in the system's input stream): pressed on the window,
/// the handler starts a drag; the press is let go for the handler; the mouse moves onto a second window of the app,
/// which hears the drag with its local object, all its kinds and what it allows within the app, and lets go there;
/// the drop's effect is the drag's outcome. Another drag, given up with Escape over the second window, is a leave
/// there and no effect. The windows go on drawing meanwhile (the drag's loop runs the thread's messages). The cursor
/// over the app's window is OLE's own for what it does, a move within the app included where only copies were offered
/// to OLE. A drag with a pen (injected as a digitizer's) drops where the tip lifts. Another app's target (a drop
/// target of the test's own in place of the second window's) is offered only what the app allows outside it. Where
/// the real mouse can't reach the window (another window on top, a desktop without input), it isn't checked.
/// </summary>
internal sealed partial class WindowScript
{
    // The drag the next press starts, and the session it started.
    private DragStart? _dragOnPress;
    private IDragSession? _dragSession;

    private void StartDragIfAsked(in PointerEvent e)
    {
        if (e.Kind != PointerEventKind.Down || _dragOnPress is not { } start) return;
        _dragOnPress = null;
        _dragSession = _view!.StartDrag(start);
    }

    private async Task DragOut(WinView view)
    {
        Step("dragging out");
        Check(view.SupportsDragOut, "the view can start drags");
        var outside = Throws<InvalidOperationException>(() => view.StartDrag(new DragStart { Content = new ClipboardContent { Text = "x" }, ImageBounds = new Rect(0, 0, 10, 10) }));
        Check(outside, "a drag starts only from a press or a move of the primary button being handled");

        var second = new SecondWindow { Answer = DropEffects.Copy | DropEffects.Move };
        var other = (WinView)_platform!.CreateView(new ViewOptions { Title = "Cis window tests (drop here)", Size = new Size(200, 160) }, second);
        try
        {
            view.TrySetTopmost(true);
            other.TrySetTopmost(true);
            var work = view.Screen!.WorkArea;
            view.TryMove(new Point(work.X + 40, work.Y + 60));
            other.TryMove(new Point(work.X + 40 + view.Metrics.Size.Width + 40, work.Y + 60));
            await Frames(3);
            await FromAutomation(view, other, second);
            var from = ToScreen(new Point(60, 60));
            var to = CenterOf(other);
            if (!ReachableByMouse(from, Hwnd) || !ReachableByMouse(to, other.Handle))
            {
                NotChecked($"a drag with the real mouse: it can't reach the windows ({DescribePointer(from)}; {DescribePointer(to)})");
                return;
            }

            var local = new object();
            var image = Bitmap.FromStraightRgba(2, 2, [255, 0, 0, 200, 255, 0, 0, 200, 255, 0, 0, 200, 255, 0, 0, 200]);
            var content = new ClipboardContent { Text = "dragged out", Data = new Dictionary<string, byte[]> { ["com.example.cis-tests.unregistered-here"] = [4, 2] } };
            var moveCursor = await DefaultCursors(from, to, second, content);
            second.Answer = DropEffects.Copy | DropEffects.Move;
            second.Drags.Clear();
            _dragOnPress = new DragStart
            {
                Content = content,
                LocalData = local,
                Allowed = DropEffects.Copy,
                AllowedWithin = DropEffects.Move,
                ImageBounds = new Rect(40, 40, 60, 40),
                Image = image,
            };
            _pointers.Clear();
            var framesBefore = _frames;
            _continuous = true;
            try
            {
                await RealMouse(from, Native.MOUSEEVENTF_LEFTDOWN);
                await Until(() => _dragSession is not null);
                Check(_dragSession is not null, "pressed with the real mouse, the handler started a drag");
                if (_dragSession is not { } session) return;
                await Until(() => _pointers.Exists(p => p.Kind == PointerEventKind.Cancel));
                Check(_pointers.Select(p => p.Kind).SkipWhile(k => k != PointerEventKind.Down).Take(2).SequenceEqual([PointerEventKind.Down, PointerEventKind.Cancel]),
                    $"the press is let go for the handler as the drag takes the mouse: {Describe(_pointers)}");

                // Over the second window, in steps, as the mouse moves.
                for (var i = 1; i <= 4; i++) await RealMouse(new POINT { X = from.X + ((to.X - from.X) * i / 4), Y = from.Y + ((to.Y - from.Y) * i / 4) });
                await Until(() => second.Drags.Exists(d => d.Kind == DragEventKind.Over));
                Check(second.Drags.Find(d => d.Kind == DragEventKind.Over) is { Allowed: DropEffects.Move, Formats: ClipboardFormats.Text } over
                        && ReferenceEquals(over.LocalData, local) && over.DataTypes.SequenceEqual(content.Data.Keys),
                    $"the app's other window hears the drag: its local object, all its kinds (unregistered ones too), and only what it allows within the app: {Describe(second.Drags)}");
                Check(_frames > framesBefore, $"the window went on drawing while the drag ran: {_frames - framesBefore} frames");
                Check(moveCursor == 0 || Native.GetCursor() == moveCursor,
                    $"the cursor shows the move it does there, OLE's own move cursor, though OLE was offered only copies: {Native.GetCursor()}, not {moveCursor}");

                await RealMouse(to, Native.MOUSEEVENTF_LEFTUP);
                var done = await WithPatience(session.Completion);
                Check(done == DropEffects.Move, $"let go there, the drag's outcome is what that window did, a move: {done}");
                Check(second.Drags.Find(d => d.Kind == DragEventKind.Drop) is { Content: { } dropped } drop && dropped.Text == content.Text
                        && dropped.Data.TryGetValue("com.example.cis-tests.unregistered-here", out var data) && data.SequenceEqual(content.Data["com.example.cis-tests.unregistered-here"])
                        && ReferenceEquals(drop.LocalData, local),
                    $"and it was dropped there, with what was dragged: {Describe(second.Drags)}");

                // Given up with Escape over the second window.
                second.Drags.Clear();
                _dragSession = null;
                _dragOnPress = new DragStart { LocalData = local, Allowed = DropEffects.None, ImageBounds = new Rect(40, 40, 60, 40) };
                await RealMouse(from, Native.MOUSEEVENTF_LEFTDOWN);
                await Until(() => _dragSession is not null);
                if (_dragSession is not { } given) return;
                for (var i = 1; i <= 4; i++) await RealMouse(new POINT { X = from.X + ((to.X - from.X) * i / 4), Y = from.Y + ((to.Y - from.Y) * i / 4) });
                await Until(() => second.Drags.Exists(d => d.Kind == DragEventKind.Over));
                Check(second.Drags.Find(d => d.Kind == DragEventKind.Over) is { Formats: ClipboardFormats.None } only && ReferenceEquals(only.LocalData, local),
                    $"a drag of the app's object alone comes to its window too: {Describe(second.Drags)}");
                Check(Native.KeyPress(0x1B), "Escape went into the input stream");
                var cancelled = await WithPatience(given.Completion);
                await RealMouse(to, Native.MOUSEEVENTF_LEFTUP);
                Check(cancelled == DropEffects.None && second.Drags.Count > 0 && second.Drags[^1].Kind == DragEventKind.Leave && !second.Drags.Exists(d => d.Kind == DragEventKind.Drop),
                    $"given up with Escape, it did nothing, and left the window it was over: {cancelled}, {Describe(second.Drags)}");

                await PenDrag(from, to, second, content, local);
                await ToAnotherApp(from, to, other);
            }
            finally
            {
                // Never leave the real button held.
                if ((Native.GetAsyncKeyState(0x01) & 0x8000) != 0) _ = Native.MouseAt(to.X, to.Y, Native.MOUSEEVENTF_LEFTUP);
                _continuous = false;
                _dragOnPress = null;
                _dragSession = null;
            }
        }
        finally
        {
            view.TrySetTopmost(false);
            second.Allow = true;
            other.Dispose();
        }
    }

    /// <summary>
    /// A drag started from automation's mouse (<see cref="IViewInput.SendMouse"/>), which OLE's drag, following the
    /// user's own mouse, can't run: it follows automation's mouse within the app, onto the second window, and drops
    /// where its button is let go there; another is given up with Escape. The user's mouse stays where it was.
    /// </summary>
    private async Task FromAutomation(WinView view, WinView other, SecondWindow second)
    {
        Step("dragging out: from automation's mouse");
        Native.GetCursorPos(out var mouse);
        var local = new object();
        var content = new ClipboardContent { Text = "dragged by automation", Data = new Dictionary<string, byte[]> { ["com.example.cis-tests.automation"] = [7] } };
        second.Answer = DropEffects.Copy | DropEffects.Move;
        second.Drags.Clear();
        _pointers.Clear();
        _dragSession = null;
        _dragOnPress = new DragStart { Content = content, LocalData = local, Allowed = DropEffects.Copy, AllowedWithin = DropEffects.Move, ImageBounds = new Rect(40, 40, 60, 40) };
        // The views' automation input (IViewInput), as cis-automate gives it.
        var input = view;
        var there = other;
        input.SendMouse(PointerEventKind.Down, new Point(60, 60), PointerButtons.Primary, KeyModifiers.None, 1);
        Check(_dragSession is InAppDrag, $"pressed by automation's mouse, the handler started a drag within the app, not OLE's: {_dragSession?.GetType().Name ?? "none"}");
        if (_dragSession is not { } session) return;
        Check(WinDragSession.Current is null, "no OLE drag runs");
        Check(_pointers.Select(p => p.Kind).SkipWhile(k => k != PointerEventKind.Down).Take(2).SequenceEqual([PointerEventKind.Down, PointerEventKind.Cancel]),
            $"the press is let go for the handler as the drag takes the mouse: {Describe(_pointers)}");
        input.SendMouse(PointerEventKind.Move, new Point(80, 70), PointerButtons.None, KeyModifiers.None, 0);
        Check(_drags.Count > 0 && _drags[^1] is { Kind: DragEventKind.Over, Allowed: DropEffects.Move } overHere && ReferenceEquals(overHere.LocalData, local),
            $"moved over its own window, that hears it, allowing what it allows within the app: {Describe(_drags)}");
        var center = new Point(other.Metrics.Size.Width / 2, other.Metrics.Size.Height / 2);
        there.SendMouse(PointerEventKind.Move, center, PointerButtons.None, KeyModifiers.None, 0);
        Check(_drags[^1].Kind == DragEventKind.Leave, $"moved onto the second window, it left the first: {Describe(_drags)}");
        Check(second.Drags.Find(d => d.Kind == DragEventKind.Over) is { Allowed: DropEffects.Move, Formats: ClipboardFormats.Text } over
                && ReferenceEquals(over.LocalData, local) && over.DataTypes.SequenceEqual(content.Data.Keys),
            $"the second window hears it, with its local object and all its kinds: {Describe(second.Drags)}");
        there.SendMouse(PointerEventKind.Up, center, PointerButtons.Primary, KeyModifiers.None, 1);
        var done = await WithPatience(session.Completion);
        Check(done == DropEffects.Move && second.Drags.Find(d => d.Kind == DragEventKind.Drop) is { Content.Text: "dragged by automation" } drop && ReferenceEquals(drop.LocalData, local),
            $"let go there, it was dropped there with what was dragged, a move: {done}, {Describe(second.Drags)}");

        // Another, given up with Escape.
        second.Drags.Clear();
        _dragSession = null;
        _dragOnPress = new DragStart { LocalData = local, Allowed = DropEffects.None, ImageBounds = new Rect(40, 40, 60, 40) };
        _ = input.TakeFocus();
        input.SendMouse(PointerEventKind.Down, new Point(60, 60), PointerButtons.Primary, KeyModifiers.None, 1);
        if (_dragSession is not { } given) return;
        there.SendMouse(PointerEventKind.Move, center, PointerButtons.None, KeyModifiers.None, 0);
        Check(input.SendKey(KeyEventKind.Down, Key.Escape, KeyModifiers.None), "Escape was taken, by the drag");
        input.SendKey(KeyEventKind.Up, Key.Escape, KeyModifiers.None);
        var cancelled = await WithPatience(given.Completion);
        there.SendMouse(PointerEventKind.Up, center, PointerButtons.Primary, KeyModifiers.None, 1);
        Check(cancelled == DropEffects.None && second.Drags.Count > 0 && second.Drags[^1].Kind == DragEventKind.Leave && !second.Drags.Exists(d => d.Kind == DragEventKind.Drop),
            $"given up with Escape, it did nothing, and left the window it was over: {cancelled}, {Describe(second.Drags)}");
        input.ReleaseFocus();
        Native.GetCursorPos(out var after);
        Check(after.X == mouse.X && after.Y == mouse.Y, $"the user's mouse stayed where it was: {after.X},{after.Y}, not {mouse.X},{mouse.Y}");
        _dragOnPress = null;
        _dragSession = null;
        second.Drags.Clear();
        _drags.Clear();
    }

    /// <summary>
    /// The cursors OLE itself shows over the second window answering a move, a copy and a link, offered each: each the
    /// one the drag's source shows for it where OLE was given a stand-in. Returns the move's (0 if it couldn't be seen).
    /// </summary>
    private async Task<nint> DefaultCursors(POINT from, POINT to, SecondWindow second, ClipboardContent content)
    {
        Step("dragging out: the cursors");
        const DropEffects All = DropEffects.Copy | DropEffects.Move | DropEffects.Link;
        second.Answer = DropEffects.Move;
        second.Drags.Clear();
        _dragSession = null;
        _dragOnPress = new DragStart { Content = content, Allowed = All, AllowedWithin = All, ImageBounds = new Rect(40, 40, 60, 40) };
        await RealMouse(from, Native.MOUSEEVENTF_LEFTDOWN);
        await Until(() => _dragSession is not null);
        if (_dragSession is not { } session) return 0;
        for (var i = 1; i <= 4; i++) await RealMouse(new POINT { X = from.X + ((to.X - from.X) * i / 4), Y = from.Y + ((to.Y - from.Y) * i / 4) });
        await Until(() => second.Drags.Exists(d => d.Kind == DragEventKind.Over));
        nint move = 0;
        var nudge = 0;
        foreach (var effect in new[] { DropEffects.Move, DropEffects.Copy, DropEffects.Link })
        {
            second.Answer = effect;
            // A move of the mouse has OLE ask the target again, and the source for the cursor.
            await RealMouse(new POINT { X = to.X + (++nudge % 2), Y = to.Y });
            await Delay(TimeSpan.FromMilliseconds(100));
            var shown = Native.GetCursor();
            var ours = WinDragSession.DragCursor(WinDragSession.Mask(effect));
            Check(shown != 0 && shown == ours, $"OLE's own cursor for a {effect} is the one the source shows for it: {shown}, the source's {ours}");
            if (effect == DropEffects.Move) move = shown;
        }
        await RealMouse(to, Native.MOUSEEVENTF_LEFTUP);
        var done = await WithPatience(session.Completion);
        Check(done == DropEffects.Link, $"let go, the drop did what the window answered last, a link: {done}");
        _dragSession = null;
        return move;
    }

    /// <summary>A drag started by a pen's tip, injected as a digitizer's, which moves onto the second window and lifts there.</summary>
    private async Task PenDrag(POINT from, POINT to, SecondWindow second, ClipboardContent content, object local)
    {
        Step("dragging out with a pen");
        var device = CreateSyntheticPointerDevice(PT_PEN, 1, POINTER_FEEDBACK_NONE);
        if (device == 0)
        {
            NotChecked($"a drag with a pen: Windows made no synthetic pen (error {System.Runtime.InteropServices.Marshal.GetLastPInvokeError()})");
            return;
        }
        try
        {
            second.Answer = DropEffects.Copy | DropEffects.Move;
            second.Drags.Clear();
            _dragSession = null;
            _dragOnPress = new DragStart { Content = content, LocalData = local, ImageBounds = new Rect(40, 40, 60, 40) };
            const uint Contact = POINTER_FLAG_INRANGE | POINTER_FLAG_INCONTACT | POINTER_FLAG_FIRSTBUTTON;
            Native.GetCursorPos(out var before);
            if (!await PenAt(device, from, POINTER_FLAG_INRANGE | POINTER_FLAG_UPDATE) || !await PenAt(device, from, Contact | POINTER_FLAG_DOWN)) return;
            await Until(() => _dragSession is not null);
            Check(_dragSession is not null, "touched with a pen's tip, the handler started a drag");
            if (_dragSession is not { } session) return;
            for (var i = 1; i <= 8; i++)
            {
                if (!await PenAt(device, new POINT { X = from.X + ((to.X - from.X) * i / 8), Y = from.Y + ((to.Y - from.Y) * i / 8) }, Contact | POINTER_FLAG_UPDATE)) return;
            }
            await Until(() => second.Drags.Exists(d => d.Kind == DragEventKind.Over));
            Native.GetCursorPos(out var cursor);
            if (!second.Drags.Exists(d => d.Kind == DragEventKind.Over) && Environment.GetEnvironmentVariable("CIS_REQUIRE_PEN_DRAG") != "1")
            {
                // OLE's drag follows the cursor, which a pen moves as the system turns its input into the mouse's (the
                // pen's messages go on to DefWindowProc for it). In CI's runner's session the drag never sees the pen
                // move, wherever the cursor ends (it stayed where it was, came to where the tip touched, or came to the
                // end with OLE still seeing it at the start): the pen's drag is left unchecked there. Where it does
                // move (a desktop's session, the VM's), CIS_REQUIRE_PEN_DRAG=1 makes this a failure instead.
                NotChecked($"a drag with a pen: it never came over the second window, the cursor at {cursor.X},{cursor.Y} (before it {before.X},{before.Y}) as the pen went from {from.X},{from.Y} to {to.X},{to.Y} ({(session as WinDragSession)?.Describe()}); CIS_REQUIRE_PEN_DRAG=1 makes this a failure");
                _ = await PenAt(device, to, POINTER_FLAG_INRANGE | POINTER_FLAG_UP);
                _ = Native.KeyPress(0x1B);
                _ = await WithPatience(session.Completion);
                return;
            }
            Check(second.Drags.Exists(d => d.Kind == DragEventKind.Over),
                $"the pen's drag came over the second window: {Describe(second.Drags)}, the cursor at {cursor.X},{cursor.Y} as the pen went from {from.X},{from.Y} to {to.X},{to.Y} ({(session as WinDragSession)?.Describe()})");
            _ = await PenAt(device, to, POINTER_FLAG_INRANGE | POINTER_FLAG_UP);
            _ = await PenAt(device, to, POINTER_FLAG_UPDATE);
            var done = await WithPatience(session.Completion);
            Check(done == DropEffects.Copy && second.Drags.Exists(d => d.Kind == DragEventKind.Drop && ReferenceEquals(d.LocalData, local)),
                $"the tip lifted there, it was dropped there, a copy (the window's answer, a copy before a move): {done}, {Describe(second.Drags)} ({(session as WinDragSession)?.Describe()})");
        }
        finally
        {
            _dragOnPress = null;
            _dragSession = null;
            DestroySyntheticPointerDevice(device);
        }
    }

    /// <summary>Injects the pen at <paramref name="at"/> on the screen, then lets the system deliver it; false if Windows refused it.</summary>
    private async Task<bool> PenAt(nint device, POINT at, uint flags)
    {
        var info = new POINTER_TYPE_INFO { type = PT_PEN };
        info.penInfo.pointerInfo = new POINTER_INFO { pointerType = PT_PEN, pointerFlags = flags, ptPixelLocation = at };
        info.penInfo.penMask = PEN_MASK_PRESSURE;
        info.penInfo.pressure = (flags & POINTER_FLAG_INCONTACT) != 0 ? 512u : 0;
        if (!Inject(device, [info])) return false;
        await Delay(TimeSpan.FromMilliseconds(40));
        return true;
    }

    /// <summary>
    /// A drag dropped on another app's target (the test's own, put on the second window in place of the app's): it is
    /// offered what the app allows outside it, only, though the app allows a move within it.
    /// </summary>
    private async Task ToAnotherApp(POINT from, POINT to, WinView other)
    {
        Step("dragging out to another app");
        var foreign = new ForeignTarget();
        var target = TakeDrops(other.Handle, foreign);
        try
        {
            Check(target != 0, "the test's drop target took the second window's place");
            if (target == 0) return;
            _dragSession = null;
            _dragOnPress = new DragStart { Content = new ClipboardContent { Text = "to another app" }, ImageBounds = new Rect(40, 40, 60, 40) };
            await RealMouse(from, Native.MOUSEEVENTF_LEFTDOWN);
            await Until(() => _dragSession is not null);
            if (_dragSession is not { } session) return;
            for (var i = 1; i <= 4; i++) await RealMouse(new POINT { X = from.X + ((to.X - from.X) * i / 4), Y = from.Y + ((to.Y - from.Y) * i / 4) });
            await Until(() => foreign.Offered.Count > 0);
            await RealMouse(to, Native.MOUSEEVENTF_LEFTUP);
            var done = await WithPatience(session.Completion);
            Check(foreign.Offered.Count > 0 && foreign.Offered.TrueForAll(o => o == DROPEFFECT_COPY),
                $"another app is offered only what the app allows outside it, a copy (not the move it allows within): {string.Join(", ", foreign.Offered)}");
            Check(foreign.Dropped && done == DropEffects.Copy, $"dropped there, the drag's outcome is the copy it did: {done}, dropped {foreign.Dropped}");

            // A target doing an optimized move, as Explorer moves files within a volume: it moves them itself, reports
            // no effect, and puts the move it did on the data object.
            foreign.Offered.Clear();
            foreign.Dropped = false;
            foreign.OptimizedMove = true;
            _dragSession = null;
            _dragOnPress = new DragStart { Content = new ClipboardContent { Text = "moved by another app" }, Allowed = DropEffects.Copy | DropEffects.Move, ImageBounds = new Rect(40, 40, 60, 40) };
            await RealMouse(from, Native.MOUSEEVENTF_LEFTDOWN);
            await Until(() => _dragSession is not null);
            if (_dragSession is not { } moved) return;
            for (var i = 1; i <= 4; i++) await RealMouse(new POINT { X = from.X + ((to.X - from.X) * i / 4), Y = from.Y + ((to.Y - from.Y) * i / 4) });
            await Until(() => foreign.Offered.Count > 0);
            await RealMouse(to, Native.MOUSEEVENTF_LEFTUP);
            var movedDone = await WithPatience(moved.Completion);
            Check(foreign.Dropped && movedDone == DropEffects.Move,
                $"the drag's outcome is the move the target says it did, not the nothing it reported: {movedDone}, dropped {foreign.Dropped}");
        }
        finally
        {
            GiveBackDrops(other.Handle, target);
            _dragOnPress = null;
            _dragSession = null;
        }
    }

    /// <summary>Puts <paramref name="target"/> on <paramref name="window"/> in place of its drop target; the interface held for it, or 0 if it couldn't.</summary>
    private static unsafe nint TakeDrops(nint window, ForeignTarget target)
    {
        _ = RevokeDragDrop(window);
        var held = (IUnknown*)ComObjects.InterfaceOf<IDropTarget>(target);
        if (RegisterDragDrop(window, held) >= 0) return (nint)held;
        Com.Release(ref held);
        return 0;
    }

    /// <summary>Takes the test's drop target off <paramref name="window"/> and lets go of it.</summary>
    private static unsafe void GiveBackDrops(nint window, nint target)
    {
        if (target == 0) return;
        _ = RevokeDragDrop(window);
        var held = (IUnknown*)target;
        Com.Release(ref held);
    }

    /// <summary>Another app's drop target: takes whatever it is offered, recording the effects OLE offered it.</summary>
    [GeneratedComClass]
    private sealed unsafe partial class ForeignTarget : IDropTarget
    {
        public List<uint> Offered { get; } = [];

        public bool Dropped { get; set; }

        /// <summary>Whether a drop is an optimized move: the move put on the data object, and no effect reported.</summary>
        public bool OptimizedMove { get; set; }

        public int DragEnter(IDataObject* dataObject, uint keyState, POINTL point, uint* effect)
        {
            Offered.Add(*effect);
            *effect &= DROPEFFECT_COPY | DROPEFFECT_MOVE;
            return NOERROR;
        }

        public int DragOver(uint keyState, POINTL point, uint* effect)
        {
            Offered.Add(*effect);
            // A move where it may, as Explorer does on one volume.
            *effect = (*effect & DROPEFFECT_MOVE) != 0 ? DROPEFFECT_MOVE : *effect & DROPEFFECT_COPY;
            return NOERROR;
        }

        public int DragLeave() => NOERROR;

        public int Drop(IDataObject* dataObject, uint keyState, POINTL point, uint* effect)
        {
            Offered.Add(*effect);
            *effect = (*effect & DROPEFFECT_MOVE) != 0 ? DROPEFFECT_MOVE : *effect & DROPEFFECT_COPY;
            if (OptimizedMove && *effect == DROPEFFECT_MOVE)
            {
                DataObjectWriter.Set(dataObject, DataFormats.Register(WinDragSession.LogicalPerformedFormat), BitConverter.GetBytes(DROPEFFECT_MOVE));
                *effect = DROPEFFECT_NONE;
            }
            Dropped = true;
            return NOERROR;
        }
    }

    /// <summary>Moves the real mouse to <paramref name="at"/> (with a button's <paramref name="flags"/>), then lets the system deliver it.</summary>
    private async Task RealMouse(POINT at, uint flags = 0)
    {
        Check(Native.MouseAt(at.X, at.Y, flags), $"the mouse input to {at.X},{at.Y} went into the input stream");
        await Delay(TimeSpan.FromMilliseconds(60));
    }

    /// <summary>Whether the real mouse, moved to <paramref name="at"/>, is over <paramref name="hwnd"/>.</summary>
    private static bool ReachableByMouse(POINT at, nint hwnd) => Native.SetCursorPos(at.X, at.Y) != 0 && Native.WindowFromPoint(at) == hwnd;

    private static unsafe POINT CenterOf(WinView view)
    {
        RECT client;
        _ = GetClientRect(view.Handle, &client);
        var point = new POINT { X = client.Width / 2, Y = client.Height / 2 };
        _ = ClientToScreen(view.Handle, &point);
        return point;
    }

    /// <summary><paramref name="task"/>'s result, or default once <see cref="s_patience"/> passed without it.</summary>
    private async Task<T?> WithPatience<T>(Task<T> task)
    {
        await Until(() => task.IsCompleted);
        return task.IsCompletedSuccessfully ? task.Result : default;
    }
}
