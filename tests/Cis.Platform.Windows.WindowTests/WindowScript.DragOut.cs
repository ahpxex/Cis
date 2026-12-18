using Cis.Graphics;
using static Cis.Interop.Windows.User32;

namespace Cis.Platform.Windows.WindowTests;

/// <summary>
/// A drag the app starts, end to end with the real mouse (put in the system's input stream): pressed on the window,
/// the handler starts a drag; the press is let go for the handler; the mouse moves onto a second window of the app,
/// which hears the drag with its local object, all its kinds and what it allows within the app, and lets go there;
/// the drop's effect is the drag's outcome. Another drag, given up with Escape over the second window, is a leave
/// there and no effect. The windows go on drawing meanwhile (the drag's loop runs the thread's messages). Where the
/// real mouse can't reach the window (another window on top, a desktop without input), it isn't checked.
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
