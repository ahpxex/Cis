using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using static Cis.Interop.Windows.User32;

namespace Cis.Platform.Windows.WindowTests;

// Pens and touch, injected as a digitizer would through synthetic pointer devices (they reach the window under the
// point through the system's input, as the real pointer does).
internal sealed partial class WindowScript
{
    private async Task PensAndTouch(WinView view)
    {
        Step("touch");
        // Through the system's input, as the real pointer: the window must be the one under the point.
        view.TrySetTopmost(true);
        try
        {
            var at = new Point(120, 90);
            var screen = ToScreen(at);
            if (Native.WindowFromPoint(screen) != Hwnd)
            {
                NotChecked($"a pen and touch on the window: {DescribePointer(screen)}");
                return;
            }
            // Touch first: a touch landing where a pen just went out of range is taken for the palm of the hand
            // holding it, and dropped (palm rejection).
            await Touch(at);
            Step("a pen");
            await Pen(at);
        }
        finally
        {
            view.TrySetTopmost(false);
        }
    }

    private async Task Pen(Point at)
    {
        var device = CreateSyntheticPointerDevice(PT_PEN, 1, POINTER_FEEDBACK_NONE);
        if (device == 0)
        {
            NotChecked($"a pen: Windows made no synthetic pen (error {Marshal.GetLastPInvokeError()})");
            return;
        }
        try
        {
            _pointers.Clear();
            var near = new Point(at.X + 10, at.Y + 6);

            // Hovering: it enters where it came into range, then moves; a report of nothing new is no move.
            var hover = new Point(at.X + 2, at.Y + 1);
            await InjectPen(device, at, POINTER_FLAG_INRANGE | POINTER_FLAG_UPDATE, 0, 0, PointerEventKind.Enter);
            await InjectPen(device, at, POINTER_FLAG_INRANGE | POINTER_FLAG_UPDATE, 0, 0, PointerEventKind.Enter);
            await InjectPen(device, hover, POINTER_FLAG_INRANGE | POINTER_FLAG_UPDATE, 0, 0, PointerEventKind.Move);
            Check(Kinds(_pointers) == "Enter Move" && _pointers.TrueForAll(p => p.Type == PointerType.Pen && p.Buttons == PointerButtons.None),
                $"a pen coming into range over the window enters, then moves, no button held: {Describe(_pointers)}");
            Check(_pointers is [{ } entered, { } hovered] && Near(entered.Position, at) && Near(hovered.Position, hover),
                $"where it is: {Describe(_pointers)}, not {at} then {hover}");
            CheckTime(_pointers);

            // The tip touches with half the pressure, moves pressing harder, lifts.
            _pointers.Clear();
            await InjectPen(device, at, POINTER_FLAG_INRANGE | POINTER_FLAG_INCONTACT | POINTER_FLAG_DOWN | POINTER_FLAG_FIRSTBUTTON, 0, 512, PointerEventKind.Down);
            await InjectPen(device, near, POINTER_FLAG_INRANGE | POINTER_FLAG_INCONTACT | POINTER_FLAG_UPDATE | POINTER_FLAG_FIRSTBUTTON, 0, 768, PointerEventKind.Move);
            await InjectPen(device, near, POINTER_FLAG_INRANGE | POINTER_FLAG_UP, 0, 0, PointerEventKind.Up);
            Check(Kinds(_pointers) == "Down Move Up", $"the tip touches, moves and lifts: {Describe(_pointers)}");
            Check(_pointers.Find(p => p.Kind == PointerEventKind.Down) is { ChangedButton: PointerButtons.Primary, Buttons: PointerButtons.Primary, ClickCount: >= 1 } down
                && MathF.Abs(down.Pressure - 0.5f) < 0.01f && Near(down.Position, at),
                $"the tip is the primary button, at the pressure it touched with: {_pointers.Find(p => p.Kind == PointerEventKind.Down)}");
            Check(_pointers.Find(p => p.Kind == PointerEventKind.Move) is { Buttons: PointerButtons.Primary } moved
                && MathF.Abs(moved.Pressure - 0.75f) < 0.01f && Near(moved.Position, near),
                $"it moves held, pressing harder: {_pointers.Find(p => p.Kind == PointerEventKind.Move)}");
            Check(_pointers.Find(p => p.Kind == PointerEventKind.Up) is { ChangedButton: PointerButtons.Primary, Buttons: PointerButtons.None },
                $"and lifts: {_pointers.Find(p => p.Kind == PointerEventKind.Up)}");
            CheckTime(_pointers);

            // With the barrel button held the tip is the secondary button.
            _pointers.Clear();
            await InjectPen(device, near, POINTER_FLAG_INRANGE | POINTER_FLAG_INCONTACT | POINTER_FLAG_DOWN | POINTER_FLAG_SECONDBUTTON, PEN_FLAG_BARREL, 512, PointerEventKind.Down);
            await InjectPen(device, near, POINTER_FLAG_INRANGE | POINTER_FLAG_UP, PEN_FLAG_BARREL, 0, PointerEventKind.Up);

            // Out of range: it leaves, with no move on the way.
            await InjectPen(device, near, POINTER_FLAG_UPDATE, 0, 0, PointerEventKind.Leave);
            Check(_pointers.Count > 0 && _pointers[^1] is { Kind: PointerEventKind.Leave, Type: PointerType.Pen } && !_pointers.Exists(p => p.Kind == PointerEventKind.Move),
                $"a pen going out of range leaves: {Describe(_pointers)}");

            // Turned over, it comes back into range inverted, and its eraser end touches: the eraser.
            await InjectPen(device, near, POINTER_FLAG_INRANGE | POINTER_FLAG_UPDATE, PEN_FLAG_INVERTED, 0, PointerEventKind.Enter, 1);
            await InjectPen(device, near, POINTER_FLAG_INRANGE | POINTER_FLAG_INCONTACT | POINTER_FLAG_DOWN | POINTER_FLAG_FIRSTBUTTON, PEN_FLAG_ERASER | PEN_FLAG_INVERTED, 512, PointerEventKind.Down, 2);
            await InjectPen(device, near, POINTER_FLAG_INRANGE | POINTER_FLAG_UP, PEN_FLAG_INVERTED, 0, PointerEventKind.Up, 2);
            await InjectPen(device, near, POINTER_FLAG_UPDATE, PEN_FLAG_INVERTED, 0, PointerEventKind.Leave, 2);
            var changed = string.Join(" ", _pointers.Where(p => p.Kind is PointerEventKind.Down or PointerEventKind.Up).Select(p => $"{p.Kind}:{p.ChangedButton}"));
            Check(changed == "Down:Secondary Up:Secondary Down:Eraser Up:Eraser", $"the barrel button and the eraser: {changed}");
        }
        finally
        {
            DestroySyntheticPointerDevice(device);
        }
    }

    /// <summary>Injects one frame of the pen, and waits for the <paramref name="count"/>th event of <paramref name="until"/> since the last clearing.</summary>
    private async Task InjectPen(nint device, Point at, uint flags, uint penFlags, uint pressure, PointerEventKind until, int count = 1,
        [CallerFilePath] string file = "", [CallerLineNumber] int line = 0)
    {
        var info = new POINTER_TYPE_INFO { type = PT_PEN };
        info.penInfo.pointerInfo = PointerAt(PT_PEN, 0, at, flags);
        info.penInfo.penFlags = penFlags;
        info.penInfo.penMask = PEN_MASK_PRESSURE;
        info.penInfo.pressure = pressure;
        await Inject(device, [info], until, count, file, line);
    }

    private async Task Touch(Point at)
    {
        var device = CreateSyntheticPointerDevice(PT_TOUCH, 2, POINTER_FEEDBACK_NONE);
        if (device == 0)
        {
            NotChecked($"touch: Windows made no synthetic touch screen (error {Marshal.GetLastPInvokeError()})");
            return;
        }
        try
        {
            var second = new Point(at.X + 60, at.Y + 30);
            var moved = new Point(at.X + 8, at.Y + 4);
            const uint Down = POINTER_FLAG_INRANGE | POINTER_FLAG_INCONTACT | POINTER_FLAG_DOWN;
            const uint Update = POINTER_FLAG_INRANGE | POINTER_FLAG_INCONTACT | POINTER_FLAG_UPDATE;
            const uint Up = POINTER_FLAG_UP;

            // One finger down, moving, a second down, both up.
            _pointers.Clear();
            await Inject(device, [Finger(0, at, Down)], PointerEventKind.Down, 1);
            await Inject(device, [Finger(0, moved, Update)], PointerEventKind.Move, 1);
            await Inject(device, [Finger(0, moved, Update), Finger(1, second, Down)], PointerEventKind.Down, 2);
            await Inject(device, [Finger(0, moved, Up), Finger(1, second, Up)], PointerEventKind.Up, 2);
            var ids = _pointers.Select(p => p.PointerId).Distinct().ToList();
            Check(ids.Count == 2 && ids.TrueForAll(id => id >= WinView.TouchPointerIdBase), $"each finger is a pointer of its own: {DescribeTouches(_pointers)}");
            Check(_pointers.TrueForAll(p => p.Type == PointerType.Touch) && !_pointers.Exists(p => p.Kind is PointerEventKind.Enter or PointerEventKind.Leave),
                $"touches, which don't hover: {DescribeTouches(_pointers)}");
            if (ids.Count == 2)
            {
                var first = string.Join(" ", _pointers.Where(p => p.PointerId == ids[0]).Select(p => p.Kind).Distinct());
                var other = string.Join(" ", _pointers.Where(p => p.PointerId == ids[1]).Select(p => p.Kind));
                Check(first == "Down Move Up" && other == "Down Up", $"the first finger moved, the second didn't: {DescribeTouches(_pointers)}");
            }
            Check(_pointers.Find(p => p.Kind == PointerEventKind.Down) is { Buttons: PointerButtons.Primary, ChangedButton: PointerButtons.Primary } down && Near(down.Position, at),
                $"a finger down is the primary button, where it touched: {_pointers.Find(p => p.Kind == PointerEventKind.Down)}");
            Check(_pointers.FindLast(p => p.Kind == PointerEventKind.Down) is { } downSecond && Near(downSecond.Position, second),
                $"the second where it touched: {_pointers.FindLast(p => p.Kind == PointerEventKind.Down)}");
            Check(_pointers.Find(p => p.Kind == PointerEventKind.Up) is { Buttons: PointerButtons.None, ChangedButton: PointerButtons.Primary },
                $"lifting releases it: {_pointers.Find(p => p.Kind == PointerEventKind.Up)}");
            CheckTime(_pointers);

            // Two taps in place are a double tap (once the taps above are too long ago to count).
            await Delay(TimeSpan.FromMilliseconds(GetDoubleClickTime() + 50));
            _pointers.Clear();
            for (var i = 0; i < 2; i++)
            {
                await Inject(device, [Finger(0, at, Down)], PointerEventKind.Down, i + 1);
                await Inject(device, [Finger(0, at, Up)], PointerEventKind.Up, i + 1);
            }
            var taps = _pointers.Where(p => p.Kind == PointerEventKind.Down).Select(p => p.ClickCount).ToList();
            Check(taps is [1, 2], $"a second tap in place is a double tap: {string.Join(", ", taps)}");

            // A contact taken away by another window is cancelled, and its lifting then is no one's.
            _pointers.Clear();
            await Inject(device, [Finger(0, at, Down)], PointerEventKind.Down, 1);
            if (_pointers.Find(p => p.Kind == PointerEventKind.Down) is { } held)
            {
                _ = SendMessageW(Hwnd, WM_POINTERCAPTURECHANGED, (nuint)(held.PointerId - WinView.TouchPointerIdBase), 0);
                Check(_pointers is [{ Kind: PointerEventKind.Down }, { Kind: PointerEventKind.Cancel }] && _pointers[1].PointerId == held.PointerId,
                    $"the contact is cancelled: {DescribeTouches(_pointers)}");
            }
            _ = Inject(device, [Finger(0, at, Up)]);
            await Delay(TimeSpan.FromMilliseconds(200));
            Check(!_pointers.Exists(p => p.Kind == PointerEventKind.Up), $"and lifting it is not an up: {DescribeTouches(_pointers)}");
        }
        finally
        {
            DestroySyntheticPointerDevice(device);
        }
    }

    private POINTER_TYPE_INFO Finger(uint id, Point at, uint flags)
    {
        var info = new POINTER_TYPE_INFO { type = PT_TOUCH };
        info.touchInfo.pointerInfo = PointerAt(PT_TOUCH, id, at, flags);
        return info;
    }

    private POINTER_INFO PointerAt(uint type, uint id, Point at, uint flags) =>
        new() { pointerType = type, pointerId = id, pointerFlags = flags, ptPixelLocation = ToScreen(at) };

    /// <summary>Injects one frame of the device's pointers; false if Windows refused it.</summary>
    private unsafe bool Inject(nint device, POINTER_TYPE_INFO[] frame)
    {
        fixed (POINTER_TYPE_INFO* pointers = frame)
        {
            if (InjectSyntheticPointerInput(device, pointers, (uint)frame.Length) != 0) return true;
        }
        Fail($"{_step}: InjectSyntheticPointerInput failed ({Marshal.GetLastPInvokeError()})");
        return false;
    }

    /// <summary>
    /// Injects one frame and waits, the input going through the system, until <paramref name="count"/> events of
    /// <paramref name="kind"/> came. Meanwhile the touches still in contact are reported again where they are, about
    /// as often as a display refreshes, as a digitizer goes on reporting a still finger.
    /// </summary>
    private async Task Inject(nint device, POINTER_TYPE_INFO[] frame, PointerEventKind kind, int count,
        [CallerFilePath] string file = "", [CallerLineNumber] int line = 0)
    {
        if (!Inject(device, frame)) return;
        var held = frame.Where(f => f.type == PT_TOUCH && (f.touchInfo.pointerInfo.pointerFlags & POINTER_FLAG_INCONTACT) != 0)
            .Select(f => Refreshed(f)).ToArray();
        WaitingAt(file, line);
        var waited = Stopwatch.StartNew();
        while (_pointers.Count(p => p.Kind == kind) < count && waited.Elapsed < s_patience)
        {
            await Delay(TimeSpan.FromMilliseconds(16));
            if (held.Length > 0 && !Inject(device, held)) return;
        }
        Volatile.Write(ref _progress, Stopwatch.GetTimestamp());
    }

    /// <summary>A touch in contact, reported again where it is.</summary>
    private static POINTER_TYPE_INFO Refreshed(POINTER_TYPE_INFO finger)
    {
        finger.touchInfo.pointerInfo.pointerFlags = POINTER_FLAG_INRANGE | POINTER_FLAG_INCONTACT | POINTER_FLAG_UPDATE;
        return finger;
    }

    private bool Near(Point position, Point expected) =>
        MathF.Abs(position.X - expected.X) <= (1 / Scale) + 0.01f && MathF.Abs(position.Y - expected.Y) <= (1 / Scale) + 0.01f;

    /// <summary>The events' times are the clock's, in order and just now.</summary>
    private void CheckTime(List<PointerEvent> pointers)
    {
        var now = WinClock.Now;
        var inOrder = pointers.Zip(pointers.Skip(1)).All(pair => pair.First.Timestamp <= pair.Second.Timestamp);
        var recent = pointers.TrueForAll(p => p.Timestamp <= now && now - p.Timestamp < TimeSpan.FromSeconds(10));
        Check(inOrder && recent, $"the times are the clock's, in order: {string.Join(", ", pointers.Select(p => $"{(now - p.Timestamp).TotalMilliseconds:F1} ms ago"))}");
    }

    private static string Kinds(List<PointerEvent> pointers) => string.Join(" ", pointers.Select(p => p.Kind));

    private static string DescribeTouches(List<PointerEvent> pointers) =>
        string.Join(" ", pointers.Select(p => $"{p.Kind}#{p.PointerId - WinView.TouchPointerIdBase}@{p.Position.X},{p.Position.Y}"));
}
