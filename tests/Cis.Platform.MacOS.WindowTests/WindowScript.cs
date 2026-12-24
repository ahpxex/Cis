using System.Diagnostics;
using System.Runtime.CompilerServices;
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

    /// <summary>The steps begun, in order: what a run cut short got through.</summary>
    private readonly List<string> _steps = [];
    private readonly List<string> _notChecked = [];
    private readonly List<PointerEvent> _pointers = [];
    private readonly List<KeyEvent> _keys = [];
    private readonly List<ScrollEvent> _scrolls = [];
    private readonly List<DragEvent> _drags = [];
    // The files the system asked the app to open, a list per request.
    private readonly List<string[]> _opened = [];
    // What the platform told of the system (OnSystemEvent), in order.
    private readonly List<SystemEvent> _systemEvents = [];
    private DropEffects _dropAnswer;
    // The Edit menu's commands the handler was asked of or given, and those it takes.
    private readonly List<(EditCommand Command, bool Perform)> _editCommands = [];
    private readonly HashSet<EditCommand> _editCommandsTaken = [];
    private readonly List<bool> _focusChanges = [];
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly DrawingContext _context = new();
    private IPlatform? _platform;
    private MacView? _view;
    private TaskCompletionSource? _frame;
    private int _frames;
    private readonly List<ColorScheme> _schemes = new();
    private readonly List<bool> _motions = new();
    private readonly List<ContrastPreference> _contrasts = [];
    private readonly List<float> _textScales = [];
    private TimeSpan _lastFrame;
    private TimeSpan _maxGap;
    private bool _measureGaps;
    private bool _resizeEveryFrame;
    private bool _closeOnPointerUp;
    // Whether the handler uses keys (it does, until the text input step lets them through to the editable).
    private bool _useKeys = true;
    // Whether every frame asks for the next one (until the step that asks for a frame at a time).
    private bool _continuous = true;
    // The accessibility tree, during the step that reads it.
    private ScriptTree? _tree;
    private bool _closed;
    private volatile string _step = "starting";
    private volatile bool _hidden;

    /// <summary>When the script last made progress, as a <see cref="Stopwatch"/> timestamp.</summary>
    private long _progress = Stopwatch.GetTimestamp();

    /// <summary>When the window was last hidden, as a <see cref="Stopwatch"/> timestamp.</summary>
    private long _hiddenSince;
    // Where the script last waited (file and line), for a run the watchdog cuts short.
    private volatile string _waitingAt = "";
    // Whether a step covers the script's window on purpose (see WindowStates): hidden then is no locked screen.
    private volatile bool _coveredOnPurpose;

    public void OnLaunched(IPlatform platform)
    {
        _platform = platform;
        _view = (MacView)platform.CreateView(new ViewOptions { Title = "Cis window tests", Size = new Size(400, 300) }, this);
        _ = RunAsync();
    }

    private async Task RunAsync()
    {
        try
        {
            await Script();
            // A view still open would keep the event loop running and drawing, which the watchdog can't tell from a
            // script still at work: the run would never end.
            if (!_closed)
            {
                Fail($"{_step}: the script ended with the view still open");
                _view?.Dispose();
            }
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
        // AppKit keeps no state to restore it by, so a launch after a crash isn't stopped by an offer to reopen it.
        Check(!Msg.SendBool(view.Window, Sel.Get("isRestorable")), "the window is not restorable by AppKit");
        var defaults = Msg.Send(ObjCRuntime.GetClass("NSUserDefaults"), Sel.Get("standardUserDefaults"));
        Check(Msg.SendBool(defaults, Sel.Get("boolForKey:"), NSString.Create("ApplePersistenceIgnoreState")),
            "AppKit ignores the state it keeps to reopen windows");

        Step("application icon");
        CheckApplicationIcon();
        // Run outside a bundle (by dotnet), the app is named as its process is; in one, as the bundle is.
        var processName = NSString.ToManaged(Msg.Send(Msg.Send(ObjCRuntime.GetClass("NSProcessInfo"), Sel.Get("processInfo")), Sel.Get("processName")));
        Check(MacPlatform.ApplicationName() == processName, $"the app outside a bundle is named for its process: '{MacPlatform.ApplicationName()}', not '{processName}'");
        Check(!_platform!.HasInstalledIcon, "the app outside a bundle has no icon of its own, so the one it sets shows");
        CheckBundleIcons();

        Step("open a URL");
        // A scheme no app claims: answered without opening anything, and without the system's alert that no app opens it.
        Check(!_platform.OpenUrl(new Uri("cis-window-tests-nobody-opens:here")), "a URL no app opens is reported as not opened");

        Shell(view);
        await StatusItemBounds();
        await ScreenCapture(view);

        Step("resized before its first frame");
        // As a window fitted to its content does as it opens: resized before anything of it was drawn, it is centered
        // again, as it opened, rather than left where the first size's centering put its corner.
        var fitted = (MacView)_platform.CreateView(new ViewOptions { Title = "Cis window tests (fitted)", Size = new Size(200, 120) }, new RecordingApp(_ => { }));
        try
        {
            fitted.TryResize(new Size(520, 360));
            var placed = Msg.SendRect(fitted.Window, Sel.Get("frame"));
            Msg.SendVoid(fitted.Window, Sel.Get("center"));
            var centered = Msg.SendRect(fitted.Window, Sel.Get("frame"));
            Check(fitted.Metrics.Size == new Size(520, 360), $"the view takes the size it was resized to: {fitted.Metrics.Size}");
            Check(placed.X == centered.X && placed.Y == centered.Y, $"it is centered for its new size: at {placed.X}, {placed.Y}, centered at {centered.X}, {centered.Y}");
        }
        finally
        {
            fitted.Dispose();
        }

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
        // The real pointer may rest where the window opened: then it entered the view already, and the press doesn't
        // enter it again.
        var hovering = _pointers.Count > 0 && _pointers[^1].Kind != PointerEventKind.Leave;
        var real = Describe(_pointers);
        _pointers.Clear();
        // Window coordinates have their origin at the bottom left; the view's are y-down.
        Send(MouseEvent(LeftMouseDown, 100, height - 50));
        Send(MouseEvent(LeftMouseDragged, 120, height - 60));
        var expected = (hovering ? "" : "Enter@100,50 ") + "Down@100,50 Move@120,60";
        Check(Describe(_pointers) == expected, $"pointer events: {Describe(_pointers)} (the real pointer's before: {(real.Length > 0 ? real : "none")})");
        Check(_pointers.Find(p => p.Kind == PointerEventKind.Down) is { Buttons: PointerButtons.Primary, Pressure: 0.5f }, "the press holds the primary button");

        Step("scroll");
        using (AutoreleasePool.Push()) Msg.SendVoid(view.ContentView, Sel.Get("scrollWheel:"), SyntheticEvents.ScrollWheel(lines: true, 0, -3, 0));
        Check(_scrolls.Count == 1 && _scrolls[0] is { Unit: ScrollUnit.Line, Delta.Y: > 0 }, $"a wheel click scrolls down by lines: {string.Join(", ", _scrolls)}");

        await Dragging(view);
        OpenedFiles();
        await GlobalShortcuts();
        await TextInput(view);
        await TextServices(view);
        await Automation(view);
        await FromAutomation(view);
        await FrameAtATime(view);
        ReadAccessibility(view);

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
        Check(stats.Renderer == "Metal" ? stats.GpuMemory > 0 : stats.GpuMemory == 0,
            $"the statistics report the GPU memory the {stats.Renderer} renderer uses ({stats.GpuMemory} bytes)");
        Check(stats.Caches.Masks.ManagedLimit > 0 && stats.Caches.IsWithinLimits && stats.Caches.Gpu <= stats.GpuMemory,
            $"and what its caches hold within their limits ({stats.Caches.Managed} bytes managed, {stats.Caches.Gpu} on the GPU)");

        Step("topmost");
        // On top at the floating level, and otherwise an ordinary window: on its own desktop, in the Command+` cycle.
        const nint Managed = 1 << 2, Transient = 1 << 3, ParticipatesInCycle = 1 << 5, IgnoresCycle = 1 << 6;
        Check(view.TrySetTopmost(true) && Msg.Send(view.Window, Sel.Get("level")) == 3, $"a topmost window floats: level {Msg.Send(view.Window, Sel.Get("level"))}");
        var behavior = Msg.Send(view.Window, Sel.Get("collectionBehavior"));
        Check((behavior & (Managed | ParticipatesInCycle)) == (Managed | ParticipatesInCycle) && (behavior & (Transient | IgnoresCycle)) == 0,
            $"a topmost window stays on its desktop and in the window cycle: behavior {behavior:X}");
        Check(view.TrySetTopmost(false) && Msg.Send(view.Window, Sel.Get("level")) == 0, $"a window no longer topmost is normal again: level {Msg.Send(view.Window, Sel.Get("level"))}");

        Step("min size");
        // AppKit holds only the user's resizing to the window's minimum; the view holds the app's to it too, and a
        // window smaller than a new minimum grows to it.
        Check(view.TrySetMinSize(new Size(500, 400)), "the minimum size is set");
        var least = Msg.SendSize(view.Window, Sel.Get("contentMinSize"));
        Check(least.Width == 500 && least.Height == 400, $"AppKit holds the user's resizing to the minimum: contentMinSize {least.Width}x{least.Height}");
        await Frames(2);
        Check(view.Metrics.Size == new Size(500, 400), $"a window smaller than its new minimum grows to it: {view.Metrics.Size}");
        view.TryResize(new Size(300, 200));
        await Frames(2);
        Check(view.Metrics.Size == new Size(500, 400), $"a resize asked for stops at the minimum: {view.Metrics.Size}");
        view.TrySetMinSize(Size.Zero);
        view.TryResize(new Size(400, 300));
        await Frames(2);
        Check(view.Metrics.Size == new Size(400, 300), $"without a minimum the window resizes freely again: {view.Metrics.Size}");

        await Placement(view);
        await WindowStates(view);
        await WindowShapes(view);
        await WindowTraits(view);
        await Printing();
        await PopupWindows(view);
        await SystemState(view);

        Step("cursor");
        // The pointer's shape is shown as AppKit asks for it over the view (cursorUpdate:, as the pointer comes in), and
        // at once when it changes while the pointer is over the view.
        static nint CursorNamed(string name) => Msg.Send(ObjCRuntime.GetClass("NSCursor"), Sel.Get(name));
        static nint Current() => Msg.Send(ObjCRuntime.GetClass("NSCursor"), Sel.Get("currentCursor"));
        foreach (var (shape, name) in new[] { (PointerCursor.Text, "IBeamCursor"), (PointerCursor.PointingHand, "pointingHandCursor"),
            (PointerCursor.Grabbing, "closedHandCursor"), (PointerCursor.NotAllowed, "operationNotAllowedCursor"), (PointerCursor.Arrow, "arrowCursor") })
        {
            view.SetCursor(shape);
            Msg.SendVoid(view.NativeView, Sel.Get("cursorUpdate:"), 0);
            Check(Current() == CursorNamed(name), $"the {shape} pointer shows as NSCursor's {name}");
        }
        foreach (var cursor in PointerCursor.Shapes) Check(MacCursors.OfShape(cursor.Shape) != 0, $"AppKit has a cursor for {cursor}");
        view.SetCursor(PointerCursor.Hidden);
        Msg.SendVoid(view.NativeView, Sel.Get("cursorUpdate:"), 0);
        Check(Current() == MacCursors.Hidden, "the hidden pointer shows as an image of nothing");
        var drawn = new byte[24 * 24 * 4];
        Array.Fill(drawn, (byte)255);
        view.SetCursor(PointerCursor.FromImage(new Cis.Graphics.Bitmap(24, 24, drawn), new Point(6, 6), scale: 2));
        Msg.SendVoid(view.NativeView, Sel.Get("cursorUpdate:"), 0);
        var hotSpot = Msg.SendPoint(Current(), Sel.Get("hotSpot"));
        Check(hotSpot.X == 6 && hotSpot.Y == 6, "the app's image shows as the pointer, pointing with its hot spot");
        view.SetCursor(PointerCursor.Arrow);
        Msg.SendVoid(view.NativeView, Sel.Get("cursorUpdate:"), 0);
        Check(Current() == CursorNamed("arrowCursor"), "the arrow is back");

        Step("appearance");
        // The user's setting as the app has it (NSApp's appearance stands in for the system's here) and an appearance the
        // window is given over it: the window draws its title bar in the one it was given, the view reports the user's,
        // and its handler hears each change of that once, also while the window's own appearance hides it.
        var opened = view.ColorScheme;
        var other = opened == ColorScheme.Dark ? ColorScheme.Light : ColorScheme.Dark;
        var app = Msg.Send(ObjCRuntime.GetClass("NSApplication"), Sel.Get("sharedApplication"));
        static string AppearanceName(ColorScheme scheme) => scheme == ColorScheme.Dark ? "NSAppearanceNameDarkAqua" : "NSAppearanceNameAqua";
        static nint Appearance(ColorScheme scheme) => Msg.Send(ObjCRuntime.GetClass("NSAppearance"), Sel.Get("appearanceNamed:"),
            Frameworks.ReadPointerConstant(Frameworks.AppKitHandle, AppearanceName(scheme)));
        bool DrawnIn(ColorScheme scheme) => Msg.SendBool(Msg.Send(Msg.Send(view.Window, Sel.Get("effectiveAppearance")), Sel.Get("name")),
            Sel.Get("isEqualToString:"), Frameworks.ReadPointerConstant(Frameworks.AppKitHandle, AppearanceName(scheme)));

        view.SetAppearance(other);
        await Frames(2);
        Check(DrawnIn(other) && view.ColorScheme == opened && _schemes.Count == 0,
            $"a window given the {other} appearance draws in it and still reads the user's {opened}: reads {view.ColorScheme}, heard {string.Join(", ", _schemes)}");
        Msg.SendVoid(app, Sel.Get("setAppearance:"), Appearance(other));
        await Frames(2);
        Check(view.ColorScheme == other && _schemes.Count == 1 && _schemes[0] == other && DrawnIn(other),
            $"the system turned {other} under a window of its own appearance: the view reads it and its handler heard it once: {view.ColorScheme}, heard {string.Join(", ", _schemes)}");
        Msg.SendVoid(app, Sel.Get("setAppearance:"), 0);
        await Frames(2);
        Check(view.ColorScheme == opened && _schemes.Count == 2 && _schemes[1] == opened && DrawnIn(other),
            $"the system back to {opened}: heard once more, and the window keeps its own: {view.ColorScheme}, heard {string.Join(", ", _schemes)}");
        view.SetAppearance(null);
        await Frames(2);
        Check(DrawnIn(opened) && _schemes.Count == 2,
            $"the window handed back to the system's appearance draws in {opened} again, and its handler heard nothing more: heard {string.Join(", ", _schemes)}");

        Step("reduced motion");
        // The user's setting isn't the tests' to change: the view reports what the workspace says, and the workspace
        // announcing that its display options changed while this one didn't tells the handler nothing.
        var workspace = Msg.Send(ObjCRuntime.GetClass("NSWorkspace"), Sel.Get("sharedWorkspace"));
        var reduces = Msg.SendBool(workspace, Sel.Get("accessibilityDisplayShouldReduceMotion"));
        Check(view.ReducesMotion == reduces, $"the view reports Reduce motion as the workspace has it: {view.ReducesMotion}, the workspace {reduces}");
        // Increase contrast likewise: more contrast without colors, as macOS gives none.
        var increases = Msg.SendBool(workspace, Sel.Get("accessibilityDisplayShouldIncreaseContrast"));
        Check(view.Contrast == (increases ? ContrastPreference.Increased : ContrastPreference.Standard),
            $"the view reports Increase contrast as the workspace has it, without colors: {view.Contrast}, the workspace {increases}");
        Msg.SendVoid(Msg.Send(workspace, Sel.Get("notificationCenter")), Sel.Get("postNotificationName:object:"),
            Frameworks.ReadPointerConstant(Frameworks.AppKitHandle, "NSWorkspaceAccessibilityDisplayOptionsDidChangeNotification"), workspace);
        await Frames(2);
        Check(_motions.Count == 0 && view.ReducesMotion == reduces,
            $"display options announced without Reduce motion changing: the handler heard nothing: {string.Join(", ", _motions)}");
        Check(_contrasts.Count == 0 && view.Contrast.IsIncreased == increases,
            $"nor of contrast, which didn't change either: {string.Join(", ", _contrasts)}");
        // Text size: macOS gives apps no text size of the user's to follow, so the view reports the standard one, and
        // the display options announced tell nothing of it.
        Check(view.TextScale == 1 && _textScales.Count == 0, $"the view reports the standard text size and told none: {view.TextScale}, heard {string.Join(", ", _textScales)}");

        await OverlaidTitleBar();
        await OpenPanel();
        await FilesAndSharing();
        await SystemDialogs();
        await Media();

        Step("screens asleep");
        // As when the displays sleep: AppKit reports no occlusion, the platform's own observer must hide the view.
        _systemEvents.Clear();
        PostWorkspaceNotification("NSWorkspaceScreensDidSleepNotification");
        Check(_hidden, "sleeping screens hid the view");
        Check(_systemEvents.SequenceEqual([SystemEvent.ScreensSlept]), $"the application is told the screens slept: {string.Join(", ", _systemEvents)}");
        var framesBefore = _frames;
        await Task.Delay(300);
        Check(_frames == framesBefore, $"a hidden view produces no frames ({_frames - framesBefore} came)");
        PostWorkspaceNotification("NSWorkspaceScreensDidWakeNotification");
        Check(!_hidden, "waking screens showed the view again");
        Check(_systemEvents.SequenceEqual([SystemEvent.ScreensSlept, SystemEvent.ScreensWoke]), $"and that they woke: {string.Join(", ", _systemEvents)}");
        await Frames(2);

        await HidingTheApp(view);

        Step("close from a pointer handler");
        // A press of its own: the one from the mouse step may have been cancelled since, as a held press is when the
        // window stops being key (which the overlaid window can make it, when the app is active).
        Send(MouseEvent(LeftMouseDown, 120, height - 60));
        _closeOnPointerUp = true;
        Send(MouseEvent(LeftMouseUp, 120, height - 60));
        Check(_closed, "releasing the button closed the view from inside its handler");
        Check(Environment.GetEnvironmentVariable("CIS_REQUIRE_METAL") != "1" || stats.Renderer == "Metal",
            $"Metal is required (CIS_REQUIRE_METAL=1) but the window used {stats.Renderer}");
        Console.WriteLine($"window tests: {stats.Produced} frames produced, {stats.Presented} presented, renderer {stats.Renderer}, {stats.GpuMemory / 1048576.0:F1} MB of GPU memory");
    }

    /// <summary>
    /// A second window opened with an overlaid title bar: its view fills the window, the title isn't drawn, and the
    /// strip the window's buttons sit in is the top of the view's safe area.
    /// </summary>
    private async Task OverlaidTitleBar()
    {
        Step("overlaid title bar");
        var handler = new RecordingApp(_ => { });
        var overlaid = (MacView)_platform!.CreateView(
            new ViewOptions { Title = "Cis window tests (overlaid title bar)", Size = new Size(240, 160), TitleBar = TitleBarStyle.Overlay }, handler);
        try
        {
            await Frames(2);
            const nint FullSizeContentView = 1 << 15;
            var mask = Msg.Send(overlaid.Window, Sel.Get("styleMask"));
            Check((mask & FullSizeContentView) != 0, $"the window's content view takes the whole window: style mask {mask:X}");
            Check(Msg.Send(overlaid.Window, Sel.Get("titleVisibility")) == 1, "the title isn't drawn");
            var top = overlaid.Metrics.SafeArea.Top;
            Check(top is > 10 and < 60, $"the title bar's strip is the top of the safe area: {overlaid.Metrics.SafeArea}");
            Check(overlaid.Metrics.Size == new Size(240, 160), $"the view is the size asked for, the strip included: {overlaid.Metrics.Size}");
            Check(_view!.Metrics.SafeArea.Top == 0, $"a window with the standard title bar has none over its view: {_view.Metrics.SafeArea}");

            // AppKit gives presses in the strip (away from the buttons) to the view under it, as it does below it: the
            // view has to move the window itself. Asked of the window's frame view, whose coordinates are the window's
            // (origin at the bottom left).
            var frame = Msg.Send(Msg.Send(overlaid.Window, Sel.Get("contentView")), Sel.Get("superview"));
            var height = Msg.SendRect(overlaid.Window, Sel.Get("frame")).Height;
            var inStrip = Msg.Send(frame, Sel.Get("hitTest:"), new CGPoint(160, height - top / 2));
            var below = Msg.Send(frame, Sel.Get("hitTest:"), new CGPoint(160, height - top - 20));
            Check(inStrip == overlaid.ContentView && below == overlaid.ContentView,
                $"presses in the strip and below it are the view's: they hit {Describe(inStrip)} and {Describe(below)}");

            // So the view asks its handler: a press it puts on the title bar moves the window, and reaches it no more
            // than its release does (queued first, for whatever tracking the press starts to find); one below arrives.
            handler.IsTitleBar = p => p.Y < top;
            var number = Msg.Send(overlaid.Window, Sel.Get("windowNumber"));
            var origin = Msg.SendRect(overlaid.Window, Sel.Get("frame")).Origin;
            using (AutoreleasePool.Push())
            {
                Msg.SendVoid(App, Sel.Get("postEvent:atStart:"), MouseAt(LeftMouseUp, 160, height - top / 2, number), false);
                Msg.SendVoid(overlaid.Window, Sel.Get("sendEvent:"), MouseAt(LeftMouseDown, 160, height - top / 2, number));
            }
            await Frames(3);
            Check(handler.Count("pointer Down") == 0 && handler.Count("pointer Up") == 0,
                $"a press on the title bar reached the handler neither going down nor up: {handler.Describe()}");
            var moved = Msg.SendRect(overlaid.Window, Sel.Get("frame")).Origin;
            Check((moved.X, moved.Y) == (origin.X, origin.Y), $"without the pointer moving, the window stays put: ({origin.X}, {origin.Y}) to ({moved.X}, {moved.Y})");
            using (AutoreleasePool.Push())
            {
                Msg.SendVoid(overlaid.Window, Sel.Get("sendEvent:"), MouseAt(LeftMouseDown, 160, height - top - 20, number));
                Msg.SendVoid(overlaid.Window, Sel.Get("sendEvent:"), MouseAt(LeftMouseUp, 160, height - top - 20, number));
            }
            Check(handler.Count("pointer Down") == 1 && handler.Count("pointer Up") == 1, $"a press below the strip arrived: {handler.Describe()}");

            // Automation's press on the title bar returns, though AppKit follows the drag it starts until the button
            // goes up; it moves nothing and reaches the handler no more than the system's did.
            var input = overlaid;
            input.SendMouse(PointerEventKind.Down, new Point(160, top / 2), PointerButtons.Primary, KeyModifiers.None, 1);
            input.SendMouse(PointerEventKind.Up, new Point(160, top / 2), PointerButtons.Primary, KeyModifiers.None, 1);
            await Frames(2);
            moved = Msg.SendRect(overlaid.Window, Sel.Get("frame")).Origin;
            Check(handler.Count("pointer Down") == 1 && handler.Count("pointer Up") == 1 && (moved.X, moved.Y) == (origin.X, origin.Y),
                $"automation's press on the title bar returned and moved nothing: {handler.Describe()}, ({origin.X}, {origin.Y}) to ({moved.X}, {moved.Y})");
        }
        finally
        {
            overlaid.Dispose();
        }
    }

    private static string Describe(nint obj) =>
        obj == 0 ? "nothing" : NSString.ToManaged(Msg.Send(Msg.Send(obj, Sel.Get("className")), Sel.Get("description")));

    /// <summary>
    /// The view as AppKit's text input client: the protocol's calls made directly, as an input method makes them, and
    /// keys that mean editing commands through AppKit's own dispatch. Typing letters is left out: what a letter key
    /// types depends on the input source, which a test doesn't switch.
    /// </summary>
    private async Task TextInput(MacView view)
    {
        Step("text input");
        var content = view.ContentView;
        Check(Msg.Send(content, Sel.Get("inputContext")) == 0, "without an editable the view offers no input context");
        var editable = new Editable();
        view.SetTextInput(editable);
        Check(Msg.Send(content, Sel.Get("inputContext")) != 0, "an editable gets an input context");

        using (AutoreleasePool.Push())
        {
            Msg.SendVoid(content, Sel.Get("insertText:replacementRange:"), NSString.Create("hi"), NSRange.Empty);
            Check(editable.Text.ToString() == "hi", $"inserted text arrives: '{editable.Text}'");
            SetMarkedText(content, "ni", new NSRange(2, 0), NSRange.Empty);
            Check(Msg.SendBool(content, Sel.Get("hasMarkedText")), "the composition is marked text");
            var marked = Msg.SendRange(content, Sel.Get("markedRange"));
            var selected = Msg.SendRange(content, Sel.Get("selectedRange"));
            Check((marked.Location, marked.Length) == (2, 2), $"the marked range: {marked.Location},{marked.Length}");
            Check((selected.Location, selected.Length) == (4, 0), $"the caret is after the composition: {selected.Location},{selected.Length}");
            Msg.SendVoid(content, Sel.Get("unmarkText"));
            Check(!Msg.SendBool(content, Sel.Get("hasMarkedText")) && editable.Text.ToString() == "hini", $"unmarking keeps the text: '{editable.Text}'");

            var substring = AttributedSubstring(content, new NSRange(1, 99), out var actual);
            Check(substring == "ini" && (actual.Location, actual.Length) == (1, 3), $"a substring is cut to the text: '{substring}' at {actual.Location},{actual.Length}");

            // Where the editable says a range is drawn, on the screen: same size, inside the window.
            var rect = FirstRect(content, new NSRange(0, 1), out actual);
            var frame = Msg.SendRect(view.Window, Sel.Get("frame"));
            Check(rect.Width == 30 && rect.Height == 16 && (actual.Location, actual.Length) == (0, 1), $"the first rect keeps its size: {rect.Width}x{rect.Height}");
            Check(rect.X >= frame.X && rect.Y >= frame.Y && rect.X + rect.Width <= frame.X + frame.Width && rect.Y + rect.Height <= frame.Y + frame.Height,
                "the first rect is on the window");
            // And back: the point at its top left (y up on the screen) is the editable's (10, 20).
            var index = CharacterIndex(content, new CGPoint(rect.X, rect.Y + rect.Height));
            Check(index == 1 && editable.LastPoint is { } p && Math.Abs(p.X - 10) < 0.01 && Math.Abs(p.Y - 20) < 0.01,
                $"a point on the screen reaches the editable in the view's coordinates: {editable.LastPoint}");

            // The app tells AppKit what it changed itself, each kind on its own and all at once: AppKit then reads the
            // view again (since macOS 15.4, a moved selection makes it ask where the selected text is on the screen).
            editable.Selection = new TextRange(1, 3);
            foreach (var changes in (ReadOnlySpan<TextInputChanges>)[TextInputChanges.Selection, TextInputChanges.Text, TextInputChanges.Geometry,
                TextInputChanges.CompositionEnded, TextInputChanges.Text | TextInputChanges.Selection | TextInputChanges.Geometry | TextInputChanges.CompositionEnded])
            {
                view.NotifyTextInputChanged(changes);
            }
            Check(true, "the app's own changes reach AppKit");
            // What AppKit then reads: all of the selection, from where its first line starts (on the screen, y up, the
            // top edges meet), and where the text can show.
            var union = Msg.SendRect(content, Sel.Get("unionRectInVisibleSelectedRange"));
            Check(union.Width == 60 && union.Height == 32 && union.X == rect.X && union.Y + union.Height == rect.Y + rect.Height,
                $"the union of the selection on the screen: {union.X},{union.Y} {union.Width}x{union.Height}, first line at {rect.X},{rect.Y}");
            var document = Msg.SendRect(content, Sel.Get("documentVisibleRect"));
            Check(document.Width == 100 && document.Height == 50 && document.X == rect.X - 5 && document.Y + document.Height == rect.Y + rect.Height + 5,
                $"where the text can show on the screen: {document.X},{document.Y} {document.Width}x{document.Height}");

            // A command outside a key applies at once.
            Msg.SendVoid(content, Sel.Get("doCommandBySelector:"), Sel.Get("moveWordLeft:"));
            Check(editable.Commands is [{ Kind: TextCommandKind.MoveWordLeft, Extend: false }], $"the command arrived: {string.Join(", ", editable.Commands)}");
            editable.Commands.Clear();

            // The Edit menu's items go to the editable, enabled as it allows.
            var copyItem = Msg.Send(Msg.Send(ObjCRuntime.GetClass("NSMenuItem"), Sel.Get("new")), Sel.Get("autorelease"));
            Msg.SendVoid(copyItem, Sel.Get("setAction:"), Sel.Get("copy:"));
            Check(Msg.SendBool(content, Sel.Get("validateMenuItem:"), copyItem), "Copy is enabled for an editable");
            Msg.SendVoid(content, Sel.Get("copy:"), copyItem);
            Check(editable.Commands is [{ Kind: TextCommandKind.Copy }], $"Copy reached the editable: {string.Join(", ", editable.Commands)}");
            editable.Commands.Clear();
            view.SetTextInput(editable, new TextInputOptions(TextInputKind.Password));
            Check(!Msg.SendBool(content, Sel.Get("validateMenuItem:"), copyItem), "a password is never copied");
            view.SetTextInput(editable);
        }
        // What AppKit scheduled on hearing of the moved selection (it places the writing tools' affordance later) runs
        // while the editable is still active, as it does after a click into a text box.
        await Frames(120);

        // A key the handler leaves goes through the key bindings to the editable as its command, once.
        _useKeys = false;
        _keys.Clear();
        Send(KeyEvent(KeyDown, 0x7B, NS.ModifierFunction | NS.ModifierShift, "\uF702"));
        Check(_keys.Count == 1 && _keys[0].Key == Key.ArrowLeft, $"the handler had the arrow first: {string.Join(", ", _keys)}");
        Check(editable.Commands is [{ Kind: TextCommandKind.MoveLeft, Extend: true }], $"Shift+Left extends the selection left: {string.Join(", ", editable.Commands)}");
        editable.Commands.Clear();
        // The handler using a key keeps it from the editable.
        _useKeys = true;
        Send(KeyEvent(KeyDown, 0x7B, NS.ModifierFunction, "\uF702"));
        Check(editable.Commands.Count == 0, $"a key the handler used is not a command too: {string.Join(", ", editable.Commands)}");

        // Command+C: the window offers it to the view as a key equivalent, which gives it to the handler first and,
        // left unused, declines it, so it goes on to the menus; the Edit menu's Copy has it, and sends copy: to the first
        // responder, the view (whose copy: is checked above).
        _useKeys = false;
        _keys.Clear();
        editable.Commands.Clear();
        using (AutoreleasePool.Push())
        {
            var used = Msg.SendBool(view.Window, Sel.Get("performKeyEquivalent:"), CommandC());
            Check(!used && _keys is [{ PhysicalKey: Key.C, Modifiers: KeyModifiers.Meta }], $"the handler had Command+C once as a key equivalent and left it: {string.Join(", ", _keys)}");
            Check(editable.Commands.Count == 0, $"a key equivalent is not a command by itself: {string.Join(", ", editable.Commands)}");
            var copy = MenuItems(Msg.Send(App, Sel.Get("mainMenu")))
                .Where(item => NSString.ToManaged(Msg.Send(item, Sel.Get("keyEquivalent"))) == "c" &&
                    Msg.Send(item, Sel.Get("keyEquivalentModifierMask")) == NS.ModifierCommand)
                .ToList();
            Check(copy is [var item] && Msg.Send(item, Sel.Get("action")) == Sel.Get("copy:") && Msg.Send(item, Sel.Get("target")) == 0,
                "one menu item has Command+C, and it sends copy: to the first responder");
        }

        // The same through the application, end to end. AppKit sends keys only to the active application, and since
        // macOS 14 an application asking to be activated is refused while the user works in another, as when the tests
        // were started from a terminal.
        _keys.Clear();
        if (Msg.SendBool(App, Sel.Get("isActive")))
        {
            using (AutoreleasePool.Push()) Msg.SendVoid(App, Sel.Get("sendEvent:"), CommandC());
            Check(_keys is [{ PhysicalKey: Key.C, Modifiers: KeyModifiers.Meta }], $"through the application, the handler had Command+C once: {string.Join(", ", _keys)}");
            Check(editable.Commands is [{ Kind: TextCommandKind.Copy }], $"through the application, the Edit menu's Copy reached the editable: {string.Join(", ", editable.Commands)}");
        }
        else
        {
            NotChecked("Command+C through the application: the application was not active (another was frontmost), so AppKit sent it no keys");
        }
        _useKeys = true;

        view.SetTextInput(null);
        Check(Msg.Send(content, Sel.Get("inputContext")) == 0, "ending text input takes the input context away");
        using (AutoreleasePool.Push())
        {
            // Without an editable there is no selection, and the document is the view's visible part, as AppKit takes it
            // from a view that doesn't answer.
            var union = Msg.SendRect(content, Sel.Get("unionRectInVisibleSelectedRange"));
            Check(union.Width == 0 && union.Height == 0, $"no selection without an editable: {union.Width}x{union.Height}");
            var document = Msg.SendRect(content, Sel.Get("documentVisibleRect"));
            var visible = Msg.SendRect(view.Window, Sel.Get("convertRectToScreen:"),
                Msg.SendRect(content, Sel.Get("convertRect:toView:"), Msg.SendRect(content, Sel.Get("visibleRect")), 0));
            Check(document.X == visible.X && document.Y == visible.Y && document.Width == visible.Width && document.Height == visible.Height,
                $"without an editable the document is the view's visible part: {document.X},{document.Y} {document.Width}x{document.Height}");

            // Without an editable the Edit menu's items go to the handler, enabled where it takes them: Paste onto what
            // the view shows (as files onto a shelf), Copy left to nothing.
            var pasteItem = Msg.Send(Msg.Send(ObjCRuntime.GetClass("NSMenuItem"), Sel.Get("new")), Sel.Get("autorelease"));
            Msg.SendVoid(pasteItem, Sel.Get("setAction:"), Sel.Get("paste:"));
            var copyItem = Msg.Send(Msg.Send(ObjCRuntime.GetClass("NSMenuItem"), Sel.Get("new")), Sel.Get("autorelease"));
            Msg.SendVoid(copyItem, Sel.Get("setAction:"), Sel.Get("copy:"));
            _editCommands.Clear();
            _editCommandsTaken.Add(EditCommand.Paste);
            Check(Msg.SendBool(content, Sel.Get("validateMenuItem:"), pasteItem), "without an editable, Paste is enabled where the handler takes it");
            Check(!Msg.SendBool(content, Sel.Get("validateMenuItem:"), copyItem), "without an editable, Copy is disabled where the handler doesn't take it");
            Check(_editCommands is [(EditCommand.Paste, false), (EditCommand.Copy, false)], $"the handler was asked, not given them: {string.Join(", ", _editCommands)}");
            _editCommands.Clear();
            Msg.SendVoid(content, Sel.Get("paste:"), pasteItem);
            Check(_editCommands is [(EditCommand.Paste, true)], $"Paste chosen went to the handler to do: {string.Join(", ", _editCommands)}");
            _editCommandsTaken.Clear();
            _editCommands.Clear();
        }
        await Frames(1);
    }

    /// <summary>A view that asks for no frames gets none, and a frame asked for at a time comes then, not before.</summary>
    private async Task FrameAtATime(MacView view)
    {
        Step("frame at a time");
        _continuous = false;
        await Frames(2);
        var idle = _frames;
        await Task.Delay(200);
        Check(_frames == idle, $"no frames come unasked ({_frames - idle} came)");
        var asked = _clock.Elapsed;
        _frame = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        view.RequestFrameAt(TimeSpan.FromSeconds(CoreAnimation.CACurrentMediaTime()) + TimeSpan.FromMilliseconds(150));
        await _frame.Task;
        var waited = _clock.Elapsed - asked;
        Check(waited >= TimeSpan.FromMilliseconds(140), $"the frame waited for its time ({waited.TotalMilliseconds:F0} ms)");
        var after = _frames;
        await Task.Delay(200);
        Check(_frames == after, $"the frame used up the request ({_frames - after} more came)");
        _continuous = true;
        await Frames(2);
    }

    /// <summary>
    /// The view as AppKit's accessibility sees it: the handler's nodes as its children, each an element that reads and
    /// acts on its node, found at its place on the screen, and answering with nothing once its node is removed.
    /// </summary>
    private void ReadAccessibility(MacView view)
    {
        Step("accessibility");
        var tree = _tree = new ScriptTree();
        using var pool = AutoreleasePool.Push();
        var content = view.ContentView;
        var children = Msg.Send(content, Sel.Get("accessibilityChildren"));
        Check(children != 0 && Msg.Send(children, Sel.Get("count")) == 9, "the view's accessibility children are the tree's nine top nodes");
        if (children == 0 || Msg.Send(children, Sel.Get("count")) != 9) return;
        var button = Msg.Send(children, Sel.Get("objectAtIndex:"), 0);
        var field = Msg.Send(children, Sel.Get("objectAtIndex:"), 1);
        var area = Msg.Send(children, Sel.Get("objectAtIndex:"), 2);
        var choice = Msg.Send(children, Sel.Get("objectAtIndex:"), 3);
        var formatting = Msg.Send(children, Sel.Get("objectAtIndex:"), 4);
        var panels = Msg.Send(children, Sel.Get("objectAtIndex:"), 5);
        var details = Msg.Send(children, Sel.Get("objectAtIndex:"), 6);
        var hour = Msg.Send(children, Sel.Get("objectAtIndex:"), 7);
        var files = Msg.Send(children, Sel.Get("objectAtIndex:"), 8);
        // Announcements once assistive technology reads the view: posted to AppKit (what VoiceOver says is only heard).
        view.Announce("The window tests read the view", AnnouncementPriority.Polite);
        view.Announce("The window tests cut in", AnnouncementPriority.Assertive);
        Check(NSString.ToManaged(Msg.Send(button, Sel.Get("accessibilityRole"))) == "AXButton", "the button reads as one");
        Check(NSString.ToManaged(Msg.Send(button, Sel.Get("accessibilityLabel"))) == "Press me", "the button reads its label");
        Check(NSString.ToManaged(Msg.Send(field, Sel.Get("accessibilityValue"))) == "abc", "the field reads its value");
        Check(Msg.Send(button, Sel.Get("accessibilityParent")) == Native.NSAccessibilityUnignoredAncestor(content), "a top-level node's parent is the view's");

        var frame = Msg.SendRect(button, Sel.Get("accessibilityFrame"));
        var window = Msg.SendRect(view.Window, Sel.Get("frame"));
        Check(frame.Width == 80 && frame.Height == 24 && frame.X >= window.X && frame.Y >= window.Y &&
            frame.X + frame.Width <= window.X + window.Width && frame.Y + frame.Height <= window.Y + window.Height, "the button's frame is on the window");
        var hit = Msg.Send(content, Sel.Get("accessibilityHitTest:"), new CGPoint(frame.X + 40, frame.Y + 12));
        Check(hit == button, "the button is found at its place on the screen");
        Check(Msg.Send(content, Sel.Get("accessibilityFocusedUIElement")) == field, "the focused node's element is the view's focus");

        // A link in the text area: its child, read and pressed as AppKit's own links are, and found where it is.
        var links = Msg.Send(area, Sel.Get("accessibilityChildren"));
        var link = links != 0 && Msg.Send(links, Sel.Get("count")) == 1 ? Msg.Send(links, Sel.Get("objectAtIndex:"), 0) : 0;
        Check(link != 0 && NSString.ToManaged(Msg.Send(link, Sel.Get("accessibilityRole"))) == "AXLink" &&
            NSString.ToManaged(Msg.Send(link, Sel.Get("accessibilityLabel"))) == "on to the lamps", "the text area's child is its link, read by its words");
        if (link != 0)
        {
            Check(Msg.Send(link, Sel.Get("accessibilityParent")) == area, "the link's parent is the text area");
            var linkFrame = Msg.SendRect(link, Sel.Get("accessibilityFrame"));
            Check(Msg.Send(content, Sel.Get("accessibilityHitTest:"), new CGPoint(linkFrame.X + 50, linkFrame.Y + 10)) == link, "the link is found at its place on the screen");
            Check(Msg.SendBool(link, Sel.Get("accessibilityPerformPress")) && tree.Link.Presses == 1, "pressing the link's element presses its node");
        }

        // A radio group of radio buttons, and a toggle button: read as AppKit's segmented control and push-on-push-off
        // button are, whether each is chosen or in as its value.
        Check(NSString.ToManaged(Msg.Send(choice, Sel.Get("accessibilityRole"))) == "AXRadioGroup" &&
            NSString.ToManaged(Msg.Send(choice, Sel.Get("accessibilityLabel"))) == "View", "the radio group reads as one, by its label");
        var segments = Msg.Send(choice, Sel.Get("accessibilityChildren"));
        Check(segments != 0 && Msg.Send(segments, Sel.Get("count")) == 2, "the radio group's children are its two radio buttons");
        if (segments != 0 && Msg.Send(segments, Sel.Get("count")) == 2)
        {
            var grid = Msg.Send(segments, Sel.Get("objectAtIndex:"), 0);
            var list = Msg.Send(segments, Sel.Get("objectAtIndex:"), 1);
            Check(NSString.ToManaged(Msg.Send(grid, Sel.Get("accessibilityRole"))) == "AXRadioButton" &&
                NSString.ToManaged(Msg.Send(grid, Sel.Get("accessibilityLabel"))) == "Grid", "a radio button reads as one, by its label");
            Check(Msg.Send(grid, Sel.Get("accessibilityParent")) == choice, "a radio button's parent is its group");
            var gridValue = Msg.Send(grid, Sel.Get("accessibilityValue"));
            var listValue = Msg.Send(list, Sel.Get("accessibilityValue"));
            Check(gridValue != 0 && listValue != 0 && Msg.Send(gridValue, Sel.Get("integerValue")) == 1 &&
                Msg.Send(listValue, Sel.Get("integerValue")) == 0, "the chosen radio button's value is 1, the other's 0");
            Check(Msg.SendBool(list, Sel.Get("accessibilityPerformPress")) && tree.List.Presses == 1, "pressing a radio button's element presses its node");
        }
        // A toolbar, read as AppKit's own is, whose children are its controls.
        Check(NSString.ToManaged(Msg.Send(formatting, Sel.Get("accessibilityRole"))) == "AXToolbar" &&
            NSString.ToManaged(Msg.Send(formatting, Sel.Get("accessibilityLabel"))) == "Formatting", "the toolbar reads as one, by its label");
        var tools = Msg.Send(formatting, Sel.Get("accessibilityChildren"));
        Check(tools != 0 && Msg.Send(tools, Sel.Get("count")) == 1, "the toolbar's child is its toggle button");
        var bold = tools != 0 && Msg.Send(tools, Sel.Get("count")) == 1 ? Msg.Send(tools, Sel.Get("objectAtIndex:"), 0) : 0;
        Check(bold != 0 && Msg.Send(bold, Sel.Get("accessibilityParent")) == formatting, "the toggle button's parent is the toolbar");
        Check(NSString.ToManaged(Msg.Send(bold, Sel.Get("accessibilityRole"))) == "AXCheckBox" &&
            NSString.ToManaged(Msg.Send(bold, Sel.Get("accessibilitySubrole"))) == "AXToggle", "the toggle button reads as a check box of the toggle subrole");
        var boldValue = Msg.Send(bold, Sel.Get("accessibilityValue"));
        Check(boldValue != 0 && Msg.Send(boldValue, Sel.Get("integerValue")) == 1, "the toggle button that is in has the value 1");
        // A tab group of tabs, read as NSTabView's are: radio buttons of the tab button subrole, the chosen one's value 1.
        Check(NSString.ToManaged(Msg.Send(panels, Sel.Get("accessibilityRole"))) == "AXTabGroup" &&
            NSString.ToManaged(Msg.Send(panels, Sel.Get("accessibilityLabel"))) == "Panels", "the tab group reads as one, by its label");
        var tabs = Msg.Send(panels, Sel.Get("accessibilityChildren"));
        Check(tabs != 0 && Msg.Send(tabs, Sel.Get("count")) == 2, "the tab group's children are its two tabs");
        if (tabs != 0 && Msg.Send(tabs, Sel.Get("count")) == 2)
        {
            var console = Msg.Send(tabs, Sel.Get("objectAtIndex:"), 0);
            var events = Msg.Send(tabs, Sel.Get("objectAtIndex:"), 1);
            Check(NSString.ToManaged(Msg.Send(console, Sel.Get("accessibilityRole"))) == "AXRadioButton" &&
                NSString.ToManaged(Msg.Send(console, Sel.Get("accessibilitySubrole"))) == "AXTabButton" &&
                NSString.ToManaged(Msg.Send(console, Sel.Get("accessibilityLabel"))) == "Console", "a tab reads as a radio button of the tab button subrole, by its label");
            var consoleValue = Msg.Send(console, Sel.Get("accessibilityValue"));
            var eventsValue = Msg.Send(events, Sel.Get("accessibilityValue"));
            Check(consoleValue != 0 && eventsValue != 0 && Msg.Send(consoleValue, Sel.Get("integerValue")) == 1 &&
                Msg.Send(eventsValue, Sel.Get("integerValue")) == 0, "the chosen tab's value is 1, the other's 0");
            Check(Msg.SendBool(events, Sel.Get("accessibilityPerformPress")) && tree.Events.Presses == 1, "pressing a tab's element presses its node");
        }
        // A disclosure triangle, its value 1 while it shows what is under it.
        Check(NSString.ToManaged(Msg.Send(details, Sel.Get("accessibilityRole"))) == "AXDisclosureTriangle" &&
            NSString.ToManaged(Msg.Send(details, Sel.Get("accessibilityLabel"))) == "Details", "the disclosure triangle reads as one, by its label");
        var detailsValue = Msg.Send(details, Sel.Get("accessibilityValue"));
        Check(detailsValue != 0 && Msg.Send(detailsValue, Sel.Get("integerValue")) == 1, "the disclosure triangle showing what is under it has the value 1");
        Check(Msg.SendBool(details, Sel.Get("accessibilityPerformPress")) && tree.Details.Presses == 1, "pressing the disclosure triangle's element presses its node");

        Check(NSString.ToManaged(Msg.Send(hour, Sel.Get("accessibilityRole"))) == "AXIncrementor" &&
            NSString.ToManaged(Msg.Send(hour, Sel.Get("accessibilityLabel"))) == "Hour" &&
            NSString.ToManaged(Msg.Send(hour, Sel.Get("accessibilityValue"))) == "9", "a spin button reads as an incrementor, by its label, its value its text");
        Check(Msg.SendBool(hour, Sel.Get("accessibilityPerformIncrement")) && Msg.SendBool(hour, Sel.Get("accessibilityPerformIncrement")) &&
            Msg.SendBool(hour, Sel.Get("accessibilityPerformDecrement")) && tree.Hour.Steps == 1, "stepping the spin button's element steps its node");

        ReadTable(content, files, tree);

        Check(Msg.SendBool(button, Sel.Get("accessibilityPerformPress")) && tree.Button.Presses == 1, "pressing the element presses the node");
        Check(Msg.SendBool(button, Sel.Get("isAccessibilitySelectorAllowed:"), Sel.Get("accessibilityPerformPress")), "pressing is allowed for a button");
        Check(!Msg.SendBool(field, Sel.Get("isAccessibilitySelectorAllowed:"), Sel.Get("accessibilityPerformPress")), "but not for a field");
        var buttonActions = Msg.Send(button, Sel.Get("accessibilityActionNames"));
        Check(buttonActions != 0 && Msg.SendBool(buttonActions, Sel.Get("containsObject:"), NSString.Create("AXShowMenu")),
            "a node with a context menu lists showing it among its actions");
        Check(Msg.SendBool(button, Sel.Get("accessibilityPerformShowMenu")) && tree.Button.MenusShown == 1, "showing the element's menu shows the node's");
        Msg.SendVoid(button, Sel.Get("accessibilityPerformAction:"), NSString.Create("AXShowMenu"));
        Check(tree.Button.MenusShown == 2, "and so does performing the action by name");
        Check(!Msg.SendBool(field, Sel.Get("isAccessibilitySelectorAllowed:"), Sel.Get("accessibilityPerformShowMenu")), "a node without one doesn't allow it");
        Check(NSString.ToManaged(Msg.Send(button, Sel.Get("accessibilityHelp"))) == "Presses the button", "a node's help is its element's");
        Check(!Msg.SendBool(field, Sel.Get("isAccessibilitySelectorAllowed:"), Sel.Get("accessibilityHelp")), "a node without help doesn't allow asking for it");

        // Removed, the field's element stays valid but answers with nothing.
        tree.Field.IsAlive = false;
        view.NotifyAccessibilityChanged(tree.Field, AccessibilityChanges.Removed);
        view.NotifyAccessibilityChanged(null, AccessibilityChanges.Children);
        Check(!Msg.SendBool(field, Sel.Get("isAccessibilityElement")) && Msg.Send(field, Sel.Get("accessibilityValue")) == 0, "a removed node's element answers with nothing");
        Check(Msg.Send(Msg.Send(content, Sel.Get("accessibilityChildren")), Sel.Get("count")) == 8, "the view has eight children left");
        _tree = null;
    }

    /// <summary>
    /// A table read as NSTableView's is: its rows apart from its column headers, which are sort buttons; a row's index
    /// and cells, each cell's row and column, and a cell found by both.
    /// </summary>
    private void ReadTable(nint content, nint files, ScriptTree tree)
    {
        Check(NSString.ToManaged(Msg.Send(files, Sel.Get("accessibilityRole"))) == "AXTable" &&
            NSString.ToManaged(Msg.Send(files, Sel.Get("accessibilityLabel"))) == "Files", "the table reads as one, by its label");
        var all = Msg.Send(files, Sel.Get("accessibilityChildren"));
        Check(all != 0 && Msg.Send(all, Sel.Get("count")) == 3, "the table's children are its two column headers and its row made");
        Check(Msg.Send(files, Sel.Get("accessibilityRowCount")) == 2 && Msg.Send(files, Sel.Get("accessibilityColumnCount")) == 2,
            "the table counts its rows, made or not, and its columns");
        var rows = Msg.Send(files, Sel.Get("accessibilityRows"));
        Check(rows != 0 && Msg.Send(rows, Sel.Get("count")) == 1, "the table's rows are its row made, not its column headers");
        var row = rows != 0 && Msg.Send(rows, Sel.Get("count")) == 1 ? Msg.Send(rows, Sel.Get("objectAtIndex:"), 0) : 0;
        var selected = Msg.Send(files, Sel.Get("accessibilitySelectedRows"));
        Check(selected != 0 && Msg.Send(selected, Sel.Get("count")) == 1 && Msg.Send(selected, Sel.Get("objectAtIndex:"), 0) == row,
            "the selected row is among the table's selected rows");
        var headers = Msg.Send(files, Sel.Get("accessibilityColumnHeaderUIElements"));
        Check(headers != 0 && Msg.Send(headers, Sel.Get("count")) == 2, "the table's column headers are its two");
        if (headers != 0 && Msg.Send(headers, Sel.Get("count")) == 2)
        {
            var name = Msg.Send(headers, Sel.Get("objectAtIndex:"), 0);
            var size = Msg.Send(headers, Sel.Get("objectAtIndex:"), 1);
            Check(NSString.ToManaged(Msg.Send(name, Sel.Get("accessibilityRole"))) == "AXButton" &&
                NSString.ToManaged(Msg.Send(name, Sel.Get("accessibilitySubrole"))) == "AXSortButton" &&
                NSString.ToManaged(Msg.Send(name, Sel.Get("accessibilityLabel"))) == "Name", "a column header reads as a sort button, by its label");
            Check(Msg.Send(name, Sel.Get("accessibilitySortDirection")) == 1 && Msg.Send(size, Sel.Get("accessibilitySortDirection")) == 0,
                "the column the rows are sorted by reads ascending, the other unknown");
            Check(Msg.SendBool(size, Sel.Get("accessibilityPerformPress")) && tree.SizeHeader.Presses == 1, "pressing a column header's element presses its node");
            Check(!Msg.SendBool(name, Sel.Get("isAccessibilitySelectorAllowed:"), Sel.Get("accessibilityRows")), "a column header has no rows");
        }
        if (row == 0) return;
        Check(NSString.ToManaged(Msg.Send(row, Sel.Get("accessibilityRole"))) == "AXRow" &&
            NSString.ToManaged(Msg.Send(row, Sel.Get("accessibilitySubrole"))) == "AXTableRow" &&
            Msg.Send(row, Sel.Get("accessibilityIndex")) == 1, "the row reads as a table's row, at its index among the rows");
        var cells = Msg.Send(row, Sel.Get("accessibilityChildren"));
        Check(cells != 0 && Msg.Send(cells, Sel.Get("count")) == 2, "the row's children are its two cells");
        var cell = Msg.Send(files, Sel.Get("accessibilityCellForColumn:row:"), 1, 1);
        Check(cell != 0 && cells != 0 && Msg.Send(cells, Sel.Get("objectAtIndex:"), 1) == cell, "the table finds a cell by its column and row");
        Check(Msg.Send(files, Sel.Get("accessibilityCellForColumn:row:"), 0, 0) == 0, "but none in a row not made");
        if (cell == 0) return;
        Check(NSString.ToManaged(Msg.Send(cell, Sel.Get("accessibilityRole"))) == "AXCell", "a cell reads as one");
        var rowRange = Msg.SendRange(cell, Sel.Get("accessibilityRowIndexRange"));
        var columnRange = Msg.SendRange(cell, Sel.Get("accessibilityColumnIndexRange"));
        Check(rowRange.Location == 1 && rowRange.Length == 1 && columnRange.Location == 1 && columnRange.Length == 1,
            $"a cell reads its row and column: {rowRange}, {columnRange}");
        var text = Msg.Send(cell, Sel.Get("accessibilityChildren"));
        Check(text != 0 && Msg.Send(text, Sel.Get("count")) == 1 &&
            NSString.ToManaged(Msg.Send(Msg.Send(text, Sel.Get("objectAtIndex:"), 0), Sel.Get("accessibilityValue"))) == "4 KB", "a cell's child is what it shows");
        var cellFrame = Msg.SendRect(cell, Sel.Get("accessibilityFrame"));
        Check(Msg.Send(content, Sel.Get("accessibilityHitTest:"), new CGPoint(cellFrame.X + 80, cellFrame.Y + 4)) == cell, "the cell is found at its place on the screen");
    }

    private static unsafe void SetMarkedText(nint view, string text, NSRange selection, NSRange replacement) =>
        ((delegate* unmanaged<nint, nint, nint, NSRange, NSRange, void>)Msg.Handle)(
            view, Sel.Get("setMarkedText:selectedRange:replacementRange:"), NSString.Create(text), selection, replacement);

    private static unsafe string? AttributedSubstring(nint view, NSRange range, out NSRange actual)
    {
        NSRange result;
        var attributed = ((delegate* unmanaged<nint, nint, NSRange, NSRange*, nint>)Msg.Handle)(
            view, Sel.Get("attributedSubstringForProposedRange:actualRange:"), range, &result);
        actual = result;
        return attributed == 0 ? null : NSString.ToManaged(Msg.Send(attributed, Sel.Get("string")));
    }

    private static unsafe CGRect FirstRect(nint view, NSRange range, out NSRange actual)
    {
        NSRange result;
        var rect = ((delegate* unmanaged<nint, nint, NSRange, NSRange*, CGRect>)Msg.Handle)(
            view, Sel.Get("firstRectForCharacterRange:actualRange:"), range, &result);
        actual = result;
        return rect;
    }

    private static unsafe nuint CharacterIndex(nint view, CGPoint point) =>
        ((delegate* unmanaged<nint, nint, CGPoint, nuint>)Msg.Handle)(view, Sel.Get("characterIndexForPoint:"), point);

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
        if (_continuous) _view.RequestFrame();
        if (_resizeEveryFrame) _view.TryResize(_frames % 2 == 0 ? new Size(400, 300) : new Size(460, 340));
        var frame = _frame;
        _frame = null;
        frame?.SetResult();
        return null;
    }

    public void OnPointer(in PointerEvent e)
    {
        _pointers.Add(e);
        if (e.Kind == PointerEventKind.Down && _dragOnPress is { } start)
        {
            _dragOnPress = null;
            _dragSession = _view!.StartDrag(start);
        }
        if (_closeOnPointerUp && e.Kind == PointerEventKind.Up) _view!.Dispose();
    }

    public void OnScroll(in ScrollEvent e) => _scrolls.Add(e);

    public void OnGesture(in GestureEvent e) => _gestures.Add(e);

    public DropEffects OnDrag(in DragEvent e)
    {
        _drags.Add(e);
        return _dropAnswer;
    }

    public bool OnEditCommand(EditCommand command, bool perform)
    {
        _editCommands.Add((command, perform));
        return _editCommandsTaken.Contains(command);
    }

    public bool OnKey(in KeyEvent e)
    {
        _keys.Add(e);
        return _useKeys;
    }

    public void OnFocusChanged(bool focused) => _focusChanges.Add(focused);

    public void OnVisibilityChanged(bool visible)
    {
        if (!visible) Volatile.Write(ref _hiddenSince, Stopwatch.GetTimestamp());
        _hidden = !visible;
        // A step that covers the window waits by time while it is hidden: a frame it waits for won't come. Taken away
        // as it is answered, as a frame does, so the frame that comes next doesn't answer it again.
        if (!visible && _coveredOnPurpose && _frame is { } frame)
        {
            _frame = null;
            frame.TrySetResult();
        }
        Volatile.Write(ref _progress, Stopwatch.GetTimestamp());
        // No frames come while hidden: the gap across it says nothing about resizing.
        _lastFrame = default;
    }

    public void OnMetricsChanged(in ViewMetrics metrics)
    {
    }

    public void OnColorSchemeChanged(ColorScheme scheme) => _schemes.Add(scheme);

    public void OnScrollBarStyleChanged(ScrollBarStyle style)
    {
    }

    public void OnReducesMotionChanged(bool reduces) => _motions.Add(reduces);

    public void OnContrastChanged(in ContrastPreference contrast) => _contrasts.Add(contrast);

    public void OnTextScaleChanged(float scale) => _textScales.Add(scale);

    // The placements the view told, in order.
    private readonly List<WindowPlacement> _placements = [];

    public void OnPopupPlaced(Rect? bounds)
    {
    }

    public void OnPlacementChanged(in WindowPlacement placement) => _placements.Add(placement);

    public WindowRegion HitTestWindow(Point position) => WindowRegion.Content;

    public bool OnCloseRequested() => true;

    public void OnClosed() => _closed = true;

    public IAccessibilityTree? Accessibility => _tree;

    public void OnSuspended()
    {
    }

    public void OnResumed()
    {
    }

    public void OnLowMemory()
    {
    }

    public void OnExiting()
    {
    }

    // Run rethrows the exception, and the host reports it (exit code 2).
    public void OnNotificationResponse(NotificationResponse response)
    {
    }

    public void OnNotificationDismissed(string notificationId)
    {
    }

    public void OnOpenFiles(IReadOnlyList<PickedFile> files) => _opened.Add([.. files.Select(f => f.Path!)]);

    public void OnOpenUrls(IReadOnlyList<Uri> urls) => _opened.Add([.. urls.Select(url => "link " + url.AbsoluteUri)]);

    public void OnSecondInstance(SecondInstance instance) => _opened.Add(["second instance " + string.Join(" ", instance.Arguments)]);

    public void OnSystemEvent(SystemEvent e) => _systemEvents.Add(e);

    public void OnUnhandledException(Exception exception)
    {
    }

    // ---- helpers -------------------------------------------------------------------------------------------

    /// <summary>Records where the script waits, which a run the watchdog cuts short says.</summary>
    private void WaitingAt(string file, int line) => _waitingAt = $"{System.IO.Path.GetFileName(file)}:{line}";

    private void Step(string name)
    {
        lock (_failures) _steps.Add(name);
        _step = name;
        Volatile.Write(ref _progress, Stopwatch.GetTimestamp());
    }

    /// <summary>Completes after <paramref name="count"/> more frames were produced.</summary>
    private async Task Frames(int count, [CallerFilePath] string file = "", [CallerLineNumber] int line = 0)
    {
        WaitingAt(file, line);
        for (var i = 0; i < count; i++)
        {
            // In a step that covers the window, none comes while it is hidden (see OnVisibilityChanged).
            if (_hidden && _coveredOnPurpose) return;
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
        SyntheticEvents.Key(type, keyCode, flags, characters, characters, WindowNumber);

    private nint MouseEvent(nint type, double x, double y) => MouseAt(type, x, y, WindowNumber);

    private nint CommandC() => KeyEvent(KeyDown, 0x08, NS.ModifierCommand | NS.DeviceLeftCommand, "c");

    private static nint App => Msg.Send(ObjCRuntime.GetClass("NSApplication"), Sel.Get("sharedApplication"));

    /// <summary>The items of <paramref name="menu"/> and of its submenus, all the way down.</summary>
    private static IEnumerable<nint> MenuItems(nint menu)
    {
        var count = Msg.Send(menu, Sel.Get("numberOfItems"));
        for (nint i = 0; i < count; i++)
        {
            var item = Msg.Send(menu, Sel.Get("itemAtIndex:"), i);
            yield return item;
            var submenu = Msg.Send(item, Sel.Get("submenu"));
            if (submenu == 0) continue;
            foreach (var inner in MenuItems(submenu)) yield return inner;
        }
    }

    /// <summary>
    /// The icon the app sets is the one AppKit shows, pixel for pixel (colors, see-through parts, which way up), and
    /// setting none puts the default back.
    /// </summary>
    private void CheckApplicationIcon()
    {
        var generic = AppIcon.Read(AppIcon.Current());
        // Each pixel its own: red across, green down, blue along the diagonal; the left half opaque, the right ever
        // more see-through.
        const int Side = 64;
        var rgba = new byte[Side * Side * 4];
        for (var y = 0; y < Side; y++)
        {
            for (var x = 0; x < Side; x++)
            {
                var i = ((y * Side) + x) * 4;
                rgba[i] = (byte)(x * 4);
                rgba[i + 1] = (byte)(y * 4);
                rgba[i + 2] = (byte)(255 - ((x + y) * 2));
                rgba[i + 3] = (byte)(x < Side / 2 ? 255 : 255 - (x + y));
            }
        }
        var icon = Bitmap.FromStraightRgba(Side, Side, rgba);
        _platform!.SetApplicationIcon(icon);
        var shown = AppIcon.Read(AppIcon.Current());
        Check(shown.Width == Side && shown.Height == Side, $"the icon shown is the one set, {Side} pixels square (got {shown.Width}×{shown.Height})");
        if (shown.Width == Side && shown.Height == Side)
        {
            // AppKit keeps a copy it draws itself, through the screen's color space: opacity comes back exactly, color
            // within two steps of 8 bits (measured: opaque within one, see-through within two). A swapped channel
            // order, an upside-down copy or color taken as not premultiplied would be off by tens.
            var mismatch = -1;
            for (var i = 0; i < rgba.Length && mismatch < 0; i++)
            {
                var allowed = i % 4 == 3 ? 0 : 2;
                if (Math.Abs(shown.Pixels[i] - icon.Pixels[i]) > allowed) mismatch = i;
            }
            Check(mismatch < 0, mismatch < 0 ? "" : $"the icon shown has the pixels set: byte {mismatch % 4} of pixel ({mismatch / 4 % Side}, {mismatch / 4 / Side}) is {shown.Pixels[mismatch]}, set {icon.Pixels[mismatch]}");
        }

        _platform.SetApplicationIcon(null);
        var back = AppIcon.Read(AppIcon.Current());
        Check(back.Width == generic.Width && back.Pixels.SequenceEqual(generic.Pixels), "setting no icon puts the default back");
    }

    /// <summary>A bundle whose Info.plist names an icon, by either key, has one of its own; one that names none doesn't.</summary>
    private void CheckBundleIcons()
    {
        var root = Directory.CreateTempSubdirectory("cis-bundle-icons-").FullName;
        try
        {
            foreach (var (name, entry, hasIcon) in (ReadOnlySpan<(string, string, bool)>)[
                ("File", "<key>CFBundleIconFile</key><string>AppIcon</string>", true),
                ("Name", "<key>CFBundleIconName</key><string>AppIcon</string>", true),
                ("Empty", "<key>CFBundleIconFile</key><string></string>", false),
                ("None", "", false),
            ])
            {
                var contents = System.IO.Path.Combine(root, name + ".app", "Contents");
                Directory.CreateDirectory(contents);
                File.WriteAllText(System.IO.Path.Combine(contents, "Info.plist"), $$"""
                    <?xml version="1.0" encoding="UTF-8"?>
                    <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
                    <plist version="1.0"><dict><key>CFBundleIdentifier</key><string>org.example.{{name}}</string>{{entry}}</dict></plist>
                    """);
                var bundle = Msg.Send(ObjCRuntime.GetClass("NSBundle"), Sel.Get("bundleWithPath:"), NSString.Create(System.IO.Path.Combine(root, name + ".app")));
                Check(bundle != 0 && MacPlatform.BundleNamesIcon(bundle) == hasIcon, $"a bundle with '{entry}' in its Info.plist {(hasIcon ? "has" : "has no")} icon of its own");
            }
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private nint WindowNumber => Msg.Send(_view!.Window, Sel.Get("windowNumber"));

    private static string Describe(List<PointerEvent> pointers) =>
        string.Join(" ", pointers.Select(p => $"{p.Kind}@{p.Position.X},{p.Position.Y}"));

    private void Check(bool condition, string what)
    {
        if (!condition) Fail(what);
    }

    /// <summary>A check that could not be made here; reported, and the run counts as passed only for what it checked.</summary>
    private void NotChecked(string what)
    {
        lock (_failures) _notChecked.Add(what);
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
            foreach (var what in _notChecked) Console.WriteLine($"NOT CHECKED: {what}");
            if (!_closed) Console.Error.WriteLine("FAILED: the view did not close");
            return _failures.Count == 0 && _closed ? 0 : 1;
        }
    }

    /// <summary>
    /// What a run cut short by the watchdog got through: the steps begun, and the checks that failed or couldn't be made
    /// by then, so the steps before the one it stopped in count for what they checked.
    /// </summary>
    private void ReportCutShort()
    {
        lock (_failures)
        {
            Console.Error.WriteLine($"window tests: steps begun before it stopped: {string.Join(", ", _steps)}");
            Console.Error.WriteLine($"window tests: it last waited at {_waitingAt}");
            foreach (var failure in _failures) Console.Error.WriteLine($"FAILED: {failure}");
            foreach (var what in _notChecked) Console.WriteLine($"NOT CHECKED: {what}");
            if (_failures.Count == 0) Console.Error.WriteLine("window tests: no check had failed by then");
        }
    }

    /// <summary>Says why the platform has the script's window hidden or not, and what AppKit says of it now.</summary>
    private void ReportWindowNow()
    {
        Console.Error.WriteLine($"window tests: the script's window is {_view?.DescribeVisibility()}");
        // What AppKit says now, asked on the UI thread (idle in its loop, waiting for a frame that doesn't come).
        using (var asked = new ManualResetEventSlim())
        {
            var now = "(the UI thread didn't answer)";
            _platform?.Dispatcher.Post(() =>
            {
                now = _view?.DescribeWindowNow() ?? "(no window)";
                asked.Set();
            });
            asked.Wait(TimeSpan.FromSeconds(2));
            Console.Error.WriteLine($"window tests: AppKit has the script's window at {now}");
        }
    }

    /// <summary>Called periodically on a thread pool thread; exits the process when the script stalled.</summary>
    public void CheckProgress()
    {
        if (_hidden && !_coveredOnPurpose)
        {
            var hidden = Stopwatch.GetElapsedTime(Volatile.Read(ref _hiddenSince));
            if (hidden < HiddenLimit) return;
            Console.Error.WriteLine($"window tests: the window stayed hidden for {hidden.TotalSeconds:F0} s during '{_step}' (covered by other windows, or the screen locked or asleep?)");
            ReportWindowNow();
            Console.Error.WriteLine($"window tests: on screen, front to back, down to this process's windows:{Environment.NewLine}{OnScreenWindows.DescribeDownToOurs()}");
            ReportCutShort();
            Environment.Exit(4);
        }
        var idle = Stopwatch.GetElapsedTime(Volatile.Read(ref _progress));
        if (idle < StallLimit) return;
        Console.Error.WriteLine($"window tests: no progress for {idle.TotalSeconds:F0} s during '{_step}' after {Volatile.Read(ref _frames)} frames");
        ReportWindowNow();
        ReportCutShort();
        Environment.Exit(3);
    }

    /// <summary>A mouse event at (<paramref name="x"/>, <paramref name="y"/>) in the window's coordinates (origin at the bottom left).</summary>
    internal static nint MouseAt(nint type, double x, double y, nint window) =>
        SyntheticEvents.Mouse(type, new CGPoint(x, y), 0, window, 1, type == LeftMouseUp ? 0 : 1);
}
