using System.Diagnostics;
using System.Runtime.InteropServices;
using Cis.Graphics;
using Cis.Interop.ObjC;

namespace Cis.Platform.MacOS.WindowTests;

/// <summary>
/// Opens a window and checks, through AppKit's own dispatch (<c>-[NSWindow sendEvent:]</c>), that input reaches the
/// handler as platform events, that live resizing renders synchronously without stalls, that sleeping screens hide the
/// view until they wake, and that a view closing itself from inside an event handler tears down cleanly.
/// </summary>
/// <remarks>
/// A watchdog (<see cref="CheckProgress"/>) ends the process when the script stops making progress for
/// <see cref="StallLimit"/> while the window is visible; hidden, it gets no frames by design, but hidden for longer than
/// <see cref="HiddenLimit"/> (the screen is locked or asleep) the run cannot proceed and ends too.
/// </remarks>
internal sealed partial class WindowScript : IApplication, IViewHandler
{
    /// <summary>The longest wait for the next frame or step while the window is visible.</summary>
    public static readonly TimeSpan StallLimit = TimeSpan.FromSeconds(10);

    /// <summary>The longest the window may stay hidden before the run gives up.</summary>
    public static readonly TimeSpan HiddenLimit = TimeSpan.FromSeconds(30);

    /// <summary>The longest acceptable time between frames while the window is resized on every frame.</summary>
    private static readonly TimeSpan s_maxResizeGap = TimeSpan.FromMilliseconds(250);

    private const nint LeftMouseDown = 1;
    private const nint LeftMouseUp = 2;
    private const nint LeftMouseDragged = 6;
    private const nint KeyDown = 10;
    private const nint KeyUp = 11;
    private const nint FlagsChanged = 12;

    private readonly List<string> _failures = [];
    private readonly List<PointerEvent> _pointers = [];
    private readonly List<KeyEvent> _keys = [];
    private readonly List<ScrollEvent> _scrolls = [];
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly DrawingContext _context = new();
    private MacView? _view;
    private TaskCompletionSource? _frame;
    private int _frames;
    private TimeSpan _lastFrame;
    private TimeSpan _maxGap;
    private bool _measureGaps;
    private bool _resizeEveryFrame;
    private bool _closeOnPointerUp;
    private bool _closed;
    private volatile string _step = "starting";
    private volatile bool _hidden;

    /// <summary>When the script last made progress, as a <see cref="Stopwatch"/> timestamp.</summary>
    private long _progress = Stopwatch.GetTimestamp();

    /// <summary>When the window was last hidden, as a <see cref="Stopwatch"/> timestamp.</summary>
    private long _hiddenSince;

    public void OnLaunched(IPlatform platform)
    {
        _view = (MacView)platform.CreateView(new ViewOptions { Title = "Cis window tests", Size = new Size(400, 300) }, this);
        _ = RunAsync();
    }

    private async Task RunAsync()
    {
        try
        {
            await Script();
        }
        catch (Exception ex)
        {
            Fail($"{_step}: {ex}");
            _view?.Dispose();
        }
    }

    private async Task Script()
    {
        var view = _view!;
        Step("first frames");
        await Frames(3);
        Check(Msg.Send(view.Window, Sel.Get("firstResponder")) == view.ContentView, "the view is the first responder, so keys reach it");

        Step("keys");
        Send(KeyEvent(KeyDown, 0x00, 0, "a"));
        Send(KeyEvent(KeyUp, 0x00, 0, "a"));
        Send(KeyEvent(FlagsChanged, 0x38, NS.ModifierShift | NS.DeviceLeftShift, ""));
        Send(KeyEvent(FlagsChanged, 0x38, 0, ""));
        Check(_keys.Count == 4, $"four key events arrived (got {_keys.Count})");
        if (_keys.Count == 4)
        {
            Check(_keys[0] is { Kind: KeyEventKind.Down, PhysicalKey: Key.A }, $"key down at the A position: {_keys[0]}");
            // The logical key comes from the active layout, read on the main thread; any Latin layout types a letter there.
            Check(_keys[0].Key is >= Key.A and <= Key.Z, $"the layout names the key: {_keys[0].Key}");
            Check(_keys[1] is { Kind: KeyEventKind.Up, PhysicalKey: Key.A }, $"key up: {_keys[1]}");
            Check(_keys[2] is { Kind: KeyEventKind.Down, Key: Key.ShiftLeft, Modifiers: KeyModifiers.Shift }, $"shift down: {_keys[2]}");
            Check(_keys[3] is { Kind: KeyEventKind.Up, Key: Key.ShiftLeft, Modifiers: KeyModifiers.None }, $"shift up: {_keys[3]}");
        }

        Step("mouse");
        var height = view.Metrics.Size.Height;
        // Window coordinates have their origin at the bottom left; the view's are y-down.
        Send(MouseEvent(LeftMouseDown, 100, height - 50));
        Send(MouseEvent(LeftMouseDragged, 120, height - 60));
        Check(Describe(_pointers) == "Enter@100,50 Down@100,50 Move@120,60", $"pointer events: {Describe(_pointers)}");
        Check(_pointers.Count == 3 && _pointers[1].Buttons == PointerButtons.Primary && _pointers[1].Pressure == 0.5f, "the press holds the primary button");

        Step("scroll");
        var wheel = CGEventCreateScrollWheelEvent2(0, 1, 1, -3, 0, 0);
        Msg.SendVoid(view.ContentView, Sel.Get("scrollWheel:"), Msg.Send(ObjCRuntime.GetClass("NSEvent"), Sel.Get("eventWithCGEvent:"), wheel));
        CoreFoundation.CFRelease(wheel);
        Check(_scrolls.Count == 1 && _scrolls[0] is { Unit: ScrollUnit.Line, Delta.Y: > 0 }, $"a wheel click scrolls down by lines: {string.Join(", ", _scrolls)}");

        Step("live resize");
        // As during a drag of the window's edge: every frame renders synchronously with the resize.
        Msg.SendVoid(view.ContentView, Sel.Get("viewWillStartLiveResize"));
        var presented = view.Statistics.Presented;
        _measureGaps = _resizeEveryFrame = true;
        await Frames(30);
        _measureGaps = _resizeEveryFrame = false;
        Msg.SendVoid(view.ContentView, Sel.Get("viewDidEndLiveResize"));
        view.TryResize(new Size(400, 300));
        await Frames(5);
        var stats = view.Statistics;
        Check(stats.Presented - presented >= 30, $"frames were presented during the resize ({stats.Presented - presented})");
        Check(_maxGap < s_maxResizeGap, $"no frame took longer than {s_maxResizeGap.TotalMilliseconds} ms while resizing (longest {_maxGap.TotalMilliseconds:F0} ms)");
        Check(view.Metrics.Size == new Size(400, 300), $"the last resize took effect: {view.Metrics.Size}");

        Step("screens asleep");
        // As when the displays sleep: AppKit reports no occlusion, the platform's own observer must hide the view.
        PostWorkspaceNotification("NSWorkspaceScreensDidSleepNotification");
        Check(_hidden, "sleeping screens hid the view");
        var framesBefore = _frames;
        await Task.Delay(300);
        Check(_frames == framesBefore, $"a hidden view produces no frames ({_frames - framesBefore} came)");
        PostWorkspaceNotification("NSWorkspaceScreensDidWakeNotification");
        Check(!_hidden, "waking screens showed the view again");
        await Frames(2);

        Step("close from a pointer handler");
        _closeOnPointerUp = true;
        Send(MouseEvent(LeftMouseUp, 120, height - 60));
        Check(_closed, "releasing the button closed the view from inside its handler");
        Check(Environment.GetEnvironmentVariable("CIS_REQUIRE_METAL") != "1" || stats.Renderer == "Metal",
            $"Metal is required (CIS_REQUIRE_METAL=1) but the window used {stats.Renderer}");
        Console.WriteLine($"window tests: {stats.Produced} frames produced, {stats.Presented} presented, renderer {stats.Renderer}");
    }

    // ---- handler -------------------------------------------------------------------------------------------

    public Rect? OnFrame(Scene target, in FrameTiming timing)
    {
        Volatile.Write(ref _progress, Stopwatch.GetTimestamp());
        var now = _clock.Elapsed;
        if (_measureGaps && _lastFrame != default && now - _lastFrame > _maxGap) _maxGap = now - _lastFrame;
        _lastFrame = now;
        _frames++;
        var size = _view!.Metrics.Size;
        _context.FillRectangle(new Rect(0, 0, size.Width, size.Height), Color.FromRgba((byte)(_frames * 8), 120, 200, 255));
        _context.FillRectangle(new Rect(10, 10, size.Width - 20, 20), Colors.White, new CornerRadius(4, 4, 4, 4));
        _context.FinishScene(target, Colors.White);
        _view.RequestFrame();
        if (_resizeEveryFrame) _view.TryResize(_frames % 2 == 0 ? new Size(400, 300) : new Size(460, 340));
        var frame = _frame;
        _frame = null;
        frame?.SetResult();
        return null;
    }

    public void OnPointer(in PointerEvent e)
    {
        _pointers.Add(e);
        if (_closeOnPointerUp && e.Kind == PointerEventKind.Up) _view!.Dispose();
    }

    public void OnScroll(in ScrollEvent e) => _scrolls.Add(e);

    public void OnGesture(in GestureEvent e)
    {
    }

    public bool OnKey(in KeyEvent e)
    {
        _keys.Add(e);
        return true;
    }

    public void OnFocusChanged(bool focused)
    {
    }

    public void OnVisibilityChanged(bool visible)
    {
        if (!visible) Volatile.Write(ref _hiddenSince, Stopwatch.GetTimestamp());
        _hidden = !visible;
        Volatile.Write(ref _progress, Stopwatch.GetTimestamp());
        // No frames come while hidden: the gap across it says nothing about resizing.
        _lastFrame = default;
    }

    public void OnMetricsChanged(in ViewMetrics metrics)
    {
    }

    public bool OnCloseRequested() => true;

    public void OnClosed() => _closed = true;

    public void OnSuspended()
    {
    }

    public void OnResumed()
    {
    }

    public void OnLowMemory()
    {
    }

    // ---- helpers -------------------------------------------------------------------------------------------

    private void Step(string name)
    {
        _step = name;
        Volatile.Write(ref _progress, Stopwatch.GetTimestamp());
    }

    /// <summary>Completes after <paramref name="count"/> more frames were produced.</summary>
    private async Task Frames(int count)
    {
        for (var i = 0; i < count; i++)
        {
            _frame = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _view!.RequestFrame();
            await _frame.Task;
        }
    }

    private static void PostWorkspaceNotification(string name)
    {
        var workspace = Msg.Send(ObjCRuntime.GetClass("NSWorkspace"), Sel.Get("sharedWorkspace"));
        Msg.SendVoid(Msg.Send(workspace, Sel.Get("notificationCenter")), Sel.Get("postNotificationName:object:"),
            Frameworks.ReadPointerConstant(Frameworks.AppKitHandle, name), workspace);
    }

    private void Send(nint e)
    {
        using var pool = AutoreleasePool.Push();
        Msg.SendVoid(_view!.Window, Sel.Get("sendEvent:"), e);
    }

    private nint KeyEvent(nint type, ushort keyCode, nint flags, string characters) =>
        SyntheticEvents.Key(type, keyCode, flags, characters, WindowNumber);

    private nint MouseEvent(nint type, double x, double y) => SyntheticEvents.Mouse(type, x, y, WindowNumber);

    private nint WindowNumber => Msg.Send(_view!.Window, Sel.Get("windowNumber"));

    private static string Describe(List<PointerEvent> pointers) =>
        string.Join(" ", pointers.Select(p => $"{p.Kind}@{p.Position.X},{p.Position.Y}"));

    private void Check(bool condition, string what)
    {
        if (!condition) Fail(what);
    }

    private void Fail(string what)
    {
        lock (_failures) _failures.Add(what);
    }

    public int Report()
    {
        lock (_failures)
        {
            foreach (var failure in _failures) Console.Error.WriteLine($"FAILED: {failure}");
            if (!_closed) Console.Error.WriteLine("FAILED: the view did not close");
            return _failures.Count == 0 && _closed ? 0 : 1;
        }
    }

    /// <summary>Called periodically on a thread pool thread; exits the process when the script stalled.</summary>
    public void CheckProgress()
    {
        if (_hidden)
        {
            var hidden = Stopwatch.GetElapsedTime(Volatile.Read(ref _hiddenSince));
            if (hidden < HiddenLimit) return;
            Console.Error.WriteLine($"window tests: the window stayed hidden for {hidden.TotalSeconds:F0} s during '{_step}' (is the screen locked or asleep?)");
            Environment.Exit(4);
        }
        var idle = Stopwatch.GetElapsedTime(Volatile.Read(ref _progress));
        if (idle < StallLimit) return;
        Console.Error.WriteLine($"window tests: no progress for {idle.TotalSeconds:F0} s during '{_step}' after {Volatile.Read(ref _frames)} frames");
        Environment.Exit(3);
    }

    [LibraryImport(Frameworks.CoreGraphics)]
    private static partial nint CGEventCreateScrollWheelEvent2(nint source, int units, uint wheelCount, int wheel1, int wheel2, int wheel3);
}

/// <summary>AppKit events made the way the system makes them, for <c>-[NSWindow sendEvent:]</c>; autoreleased.</summary>
internal static unsafe class SyntheticEvents
{
    private const nint LeftMouseUp = 2;

    public static nint Key(nint type, ushort keyCode, nint flags, string characters, nint window)
    {
        var chars = NSString.Create(characters);
        return ((delegate* unmanaged<nint, nint, nint, CGPoint, nint, double, nint, nint, nint, nint, byte, ushort, nint>)Msg.Handle)(
            ObjCRuntime.GetClass("NSEvent"),
            Sel.Get("keyEventWithType:location:modifierFlags:timestamp:windowNumber:context:characters:charactersIgnoringModifiers:isARepeat:keyCode:"),
            type, default, flags, CoreAnimation.CACurrentMediaTime(), window, 0, chars, chars, 0, keyCode);
    }

    public static nint Mouse(nint type, double x, double y, nint window) =>
        ((delegate* unmanaged<nint, nint, nint, CGPoint, nint, double, nint, nint, nint, nint, float, nint>)Msg.Handle)(
            ObjCRuntime.GetClass("NSEvent"),
            Sel.Get("mouseEventWithType:location:modifierFlags:timestamp:windowNumber:context:eventNumber:clickCount:pressure:"),
            type, new CGPoint(x, y), 0, CoreAnimation.CACurrentMediaTime(), window, 0, 0, 1, type == LeftMouseUp ? 0 : 1);
}
