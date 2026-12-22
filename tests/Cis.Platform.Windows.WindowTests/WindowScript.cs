using System.Diagnostics;
using System.Runtime.CompilerServices;
using Cis.Graphics;
using Cis.Interop.Windows;
using Cis.Reactive;
using static Cis.Interop.Windows.User32;

namespace Cis.Platform.Windows.WindowTests;

/// <summary>
/// Opens a window and checks the backend in it, with one renderer (<paramref name="software"/>: the CPU renderer's
/// GDI copies, else Direct3D 11's swap chain): frames paced by the display and drawn into the window (read back from
/// it, a partial frame and the system's own repainting included), input as the system delivers it (messages
/// sent to the window, and keys posted through the message loop, which makes their characters), resizing with a frame
/// drawn before it returns, sizes kept to limits, moving, maximizing, minimizing, hiding and cloaking, a window whose
/// content reaches into its title bar, the user's settings, pens and touch (injected as a digitizer would), input sent by automation (with
/// the keyboard held while another window has it), the dispatcher, the clipboard, drops, and closing, as the user asks and as
/// the app does.
/// </summary>
/// <remarks>
/// A watchdog (<see cref="CheckProgress"/>) ends the process when the script stops making progress for
/// <see cref="StallLimit"/> while the window is visible; hidden for longer than <see cref="HiddenLimit"/> (not by a step
/// of its own), the run cannot proceed and ends too.
/// </remarks>
internal sealed partial class WindowScript(int mainThread, bool software) : IApplication, IViewHandler
{
    /// <summary>The renderer the window draws with, as its statistics name it.</summary>
    public string Renderer => software ? "Software" : "Direct3D 11";

    /// <summary>The step the script is at, for a failure of the backend's to name.</summary>
    public string CurrentStep => _step;

    /// <summary>The longest wait for the next frame or step while the window is visible.</summary>
    public static readonly TimeSpan StallLimit = TimeSpan.FromSeconds(10);

    /// <summary>The longest the window may stay hidden before the run gives up.</summary>
    public static readonly TimeSpan HiddenLimit = TimeSpan.FromSeconds(30);

    /// <summary>The longest acceptable time between frames while the window is resized on every frame.</summary>
    private static readonly TimeSpan s_maxResizeGap = TimeSpan.FromMilliseconds(250);

    /// <summary>The longest a step waits for something the system delivers later (a posted key's character, the pointer leaving).</summary>
    private static readonly TimeSpan s_patience = TimeSpan.FromSeconds(3);

    private static readonly Color s_background = Color.FromRgba(40, 120, 200, 255);
    private static readonly Color s_red = Color.FromRgba(200, 30, 30, 255);
    private static readonly Color s_green = Color.FromRgba(0, 160, 60, 255);
    private static readonly Color s_blue = Color.FromRgba(30, 40, 220, 255);
    // Where the partial frame draws, in the lower half: copied from the wrong rows, it would show the background.
    private static readonly Rect s_partial = new(100, 200, 40, 40);

    private readonly List<string> _failures = [];
    private readonly List<string> _steps = [];
    private readonly List<string> _notChecked = [];
    private readonly List<PointerEvent> _pointers = [];
    private readonly List<KeyEvent> _keys = [];
    private readonly List<ScrollEvent> _scrolls = [];
    private readonly List<bool> _visibility = [];
    private readonly List<bool> _focusChanges = [];
    private readonly List<WindowPlacement> _placements = [];
    private readonly List<string> _settingsHeard = [];
    private readonly List<SystemEvent> _systemEvents = [];
    private readonly List<(EditCommand Command, bool Perform)> _editCommands = [];
    private readonly HashSet<EditCommand> _editCommandsTaken = [];
    private readonly List<string> _calls = [];
    private readonly DrawingContext _context = new();
    // Made on the main thread before the run, as an app's state is (its own signals, the app object's): the UI thread
    // must be able to use it.
    private readonly Signal<int> _madeBeforeRun = new(0);
    private string? _stateFromBeforeRun;
    private IPlatform? _platform;
    private WinView? _view;
    private TaskCompletionSource? _frame;
    private int _frames;
    private int _uiThread;
    private ApartmentState _uiApartment;
    private FrameTiming _lastTiming;
    private TimeSpan _lastFrameAt;
    private Size _lastFrameSize;
    private TimeSpan _lastGapFrame;
    private TimeSpan _maxGap;
    // Each gap between frames while measuring: how long, before which frame, when it ended, and the CPU time the
    // process used over it; and each resize call's length, from the frame it was made in.
    // And for each gap, how far the frame's target time moved on (a follow-up frame drawn at once for a resize keeps
    // the last one's; a frame of the next refresh moves it a refresh on), how long the handler had returned, and how
    // long the render thread took to draw and show the frame before (a synchronous frame waits for it).
    private readonly List<(TimeSpan Gap, int Frame, TimeSpan At, TimeSpan Cpu, TimeSpan Target, TimeSpan SinceReturn, TimeSpan Drawn, TimeSpan Composition, long Ticks, TimeSpan Delivery, long Busy)> _gaps = [];
    private readonly List<(TimeSpan Took, int Frame)> _resizeCalls = [];
    private TimeSpan _lastGapCpu;
    private TimeSpan _lastGapTarget;
    private TimeSpan _lastReturn;
    private bool _measureGaps;
    private bool _resizeEveryFrame;
    private bool _useKeys = true;
    private bool _continuous = true;
    // What the frames draw: a color changing with each frame, or the fixed pattern the pixel checks read.
    private bool _pattern;
    // Whether the pattern's frames draw the blue square too, and say only it changed.
    private bool _partial;
    private bool _closed;
    private volatile string _step = "starting";
    private volatile bool _hidden;
    private long _progress = Stopwatch.GetTimestamp();
    private long _hiddenSince;
    private volatile string _waitingAt = "";
    // Whether a step hides the window on purpose (minimizing, hiding): hidden then is no locked screen.
    private volatile bool _hiddenOnPurpose;

    public void OnLaunched(IPlatform platform)
    {
        _platform = platform;
        _uiThread = Environment.CurrentManagedThreadId;
        _uiApartment = Thread.CurrentThread.GetApartmentState();
        try
        {
            _madeBeforeRun.Value++;
            _stateFromBeforeRun = _madeBeforeRun.Value == 1 ? null : $"the signal read {_madeBeforeRun.Value} after it was set to 1";
        }
        catch (InvalidOperationException ex)
        {
            _stateFromBeforeRun = ex.Message;
        }
        _view = (WinView)platform.CreateView(new ViewOptions { Title = "Cis window tests", Size = new Size(400, 300) }, this);
        _ = RunAsync();
    }

    private async Task RunAsync()
    {
        try
        {
            await Script();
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

    private nint Hwnd => _view!.Handle;

    private float Scale => _view!.Metrics.Scale;

    private async Task Script()
    {
        var view = _view!;
        Step("first frames");
        await Frames(3);
        Check(_uiApartment == ApartmentState.STA, $"the UI thread is a single-threaded apartment: {_uiApartment}");
        Check(_uiThread == mainThread, "the UI thread is the thread that called Run, the main thread, though .NET made it a multithreaded apartment");
        Check(_stateFromBeforeRun is null, $"the app's state made on the main thread before the run is the UI thread's: {_stateFromBeforeRun}");
        Check(view.Statistics.Renderer == Renderer, $"the window draws with {Renderer}: {view.Statistics.Renderer}");
        Check(AreDpiAwarenessContextsEqual(GetWindowDpiAwarenessContext(Hwnd), DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2) != 0,
            "the window is aware of each monitor's DPI (Per-Monitor V2), though the process (dotnet) has no manifest saying so");
        var dpi = GetDpiForWindow(Hwnd);
        Check(view.Metrics.Scale == dpi / 96f, $"the scale is the window's DPI over 96: {view.Metrics.Scale} at {dpi} DPI");
        var client = ClientRect();
        Check(MathF.Abs((view.Metrics.Size.Width * Scale) - client.Width) < 0.5f && MathF.Abs((view.Metrics.Size.Height * Scale) - client.Height) < 0.5f,
            $"the view's size is the client area's: {view.Metrics.Size} at {Scale}, client {client.Width}×{client.Height}");
        Check(view.Metrics.Size == new Size(400, 300) || Scale != MathF.Round(Scale), $"the view opened at the size asked: {view.Metrics.Size}");
        var interval = _lastTiming.RefreshInterval;
        Check(interval >= TimeSpan.FromMilliseconds(4) && interval <= TimeSpan.FromMilliseconds(50), $"the refresh interval is a display's: {interval.TotalMilliseconds:F2} ms");
        var ahead = _lastTiming.TargetTime - _lastFrameAt;
        Check(ahead >= -interval && ahead <= interval * 3, $"a frame targets the next refresh: {ahead.TotalMilliseconds:F1} ms ahead of the clock (interval {interval.TotalMilliseconds:F2} ms)");
        Check(!_visibility.Contains(false), $"the view was never told it is hidden: {string.Join(", ", _visibility)}");
        var screens = _platform!.Screens;
        Check(screens.Count(s => s.IsMain) == 1, $"one screen is the main one: {string.Join("; ", screens)}");
        Check(view.Screen is { } screen && view.DesktopBounds is { } bounds && screen.Bounds.Intersects(bounds),
            $"the view's screen holds it: {view.Screen} and {view.DesktopBounds}");

        await Pixels(view);
        Keys();
        await Characters(view);
        TextServicesInput(view);
        await AltAndF10();
        await Mouse(view);
        Wheel();
        await PensAndTouch(view);
        // After pens: the pointer automation moves stays in the window, as a real one left there would.
        await Automation(view);
        await UiAutomation(view);
        await Resizing(view);
        await DpiChanges(view);
        await FrameAtATime(view);
        Limits(view);
        Moving(view);
        await States(view);
        await FullScreen(view);
        await Cloaking(view);
        await OverlaidTitleBar(view);
        await WindowShapes(view);
        UserSettings(view);
        InputSettingsStep();
        await Dispatching();
        await Clipboard();
        await FilesWithTheSystem();
        await RecentDocumentsStep();
        await Spelling();
        await Sharing();
        await PermissionsAndHello();
        await SystemState();
        await GlobalShortcuts();
        await TaskbarButton();
        await NotificationIcon();
        await ToastNotifications();
        await AppIcon();
        await ScreenCapture(view);
        await Media();
        Drops(view);
        await DragOut(view);
        // Last before closing: a dialog takes the keyboard automation held.
        await Dialogs(view);
        await Closing();
    }

    // ---- pixels --------------------------------------------------------------------------------------------

    /// <summary>
    /// What the frames draw reaches the window: read back from it, a frame that redraws a part only (copied from the
    /// right rows), and the system's own repainting: the CPU renderer's window copies the frame drawn last again, a
    /// swap chain's keeps what it showed.
    /// </summary>
    private async Task Pixels(WinView view)
    {
        Step("pixels");
        _continuous = false;
        _pattern = true;
        await Frames(2);
        view.WaitUntilRendered();
        var size = view.Metrics.Size;
        await CheckPixel(new Point(5, 5), s_background, "the background");
        await CheckPixel(new Point(40, 40), s_red, "the red square at the top left");
        await CheckPixel(new Point(size.Width - 40, size.Height - 40), s_green, "the green square at the bottom right");

        Step("a frame that draws a part");
        if (software)
        {
            // Painted over behind the view's back: a frame that copied more than it drew would bring the red back. (A
            // swap chain's window shows the swap chain, which GDI doesn't paint.)
            PaintBlack(new Rect(20, 20, 40, 40));
            await CheckPixel(new Point(40, 40), Colors.Black, "the square painted over");
        }
        _partial = true;
        await Frames(1);
        view.WaitUntilRendered();
        await CheckPixel(s_partial.Center, s_blue, "the blue square the partial frame drew");
        // Rows taken from the bottom instead of the top would land here.
        await CheckPixel(new Point(s_partial.Center.X, size.Height - s_partial.Center.Y), s_background, "the background where rows counted from the wrong end would put it");
        if (software) await CheckPixel(new Point(40, 40), Colors.Black, "the square painted over, which the partial frame didn't copy");
        await CheckPixel(new Point(size.Width - 40, size.Height - 40), s_green, "the green square, which the partial frame left");

        Step("the system repaints");
        InvalidateAll();
        _ = Native.UpdateWindow(Hwnd);
        await CheckPixel(new Point(40, 40), s_red, software
            ? "the red square again, as the window repainted from the last frame (WM_PAINT)"
            : "the red square still, as the compositor keeps what the swap chain showed");
        await CheckPixel(s_partial.Center, s_blue, "and the blue square");
        _partial = false;
        _pattern = false;
        _continuous = true;
        await Frames(1);
    }

    private unsafe RECT ClientRect()
    {
        RECT client;
        _ = GetClientRect(Hwnd, &client);
        return client;
    }

    private unsafe RECT WindowRect()
    {
        RECT window;
        _ = GetWindowRect(Hwnd, &window);
        return window;
    }

    /// <summary>Paints <paramref name="area"/> of the window black with GDI, as another app drawing over it would.</summary>
    private void PaintBlack(Rect area)
    {
        var hdc = GetDC(Hwnd);
        _ = Native.PatBlt(hdc, Physical(area.X), Physical(area.Y), Physical(area.Width), Physical(area.Height), Native.BLACKNESS);
        _ = ReleaseDC(Hwnd, hdc);
    }

    private int Physical(float logical) => (int)MathF.Round(logical * Scale);

    private unsafe void InvalidateAll() => _ = InvalidateRect(Hwnd, null, 0);

    /// <summary>
    /// Checks what the window shows at <paramref name="at"/>, read where its renderer puts it: the CPU renderer's
    /// window from its GDI surface, which the frames are copied into and painting over changes; a swap chain's from
    /// what the compositor shows of the window (<c>PrintWindow</c>), as its frames never reach the GDI surface. (The
    /// screen itself may have another window over this one.)
    /// </summary>
    /// <remarks>
    /// The compositor takes a swap chain's frames when it next composes, which a desktop that composes on time does
    /// within two of its passes; but <c>DwmFlush</c> returns at once when it has nothing to compose, and a desktop with
    /// no display to keep pace with (a CI runner's) composes when it gets to it. So the read is made again until the
    /// frame shows, for as long as a step waits for what the system delivers later (<see cref="s_patience"/>), and the
    /// longest wait is reported with the run.
    /// </remarks>
    private async Task CheckPixel(Point at, Color expected, string what)
    {
        var (x, y) = ((int)(at.X * Scale), (int)(at.Y * Scale));
        var rgba = expected.ToRgba32();
        var (er, eg, eb) = ((byte)(rgba >> 24), (byte)(rgba >> 16), (byte)(rgba >> 8));
        var clock = Stopwatch.StartNew();
        var before = _view!.Statistics;
        uint pixel;
        bool close;
        while (true)
        {
            pixel = software ? ReadGdiPixel(x, y) : ReadComposedPixel(x, y);
            var (r, g, b) = ((byte)pixel, (byte)(pixel >> 8), (byte)(pixel >> 16));
            close = pixel != Native.CLR_INVALID && Math.Abs(r - er) <= 2 && Math.Abs(g - eg) <= 2 && Math.Abs(b - eb) <= 2;
            // The CPU renderer's surface has the frame once it was rendered: nothing to wait for.
            if (close || software || clock.Elapsed >= s_patience) break;
            // The UI thread goes on meanwhile: a frame the renderer skipped is asked for again, and shown by the next.
            await Delay(TimeSpan.FromMilliseconds(10));
        }
        if (close && clock.Elapsed > _longestPixelWait) _longestPixelWait = clock.Elapsed;
        var (pr, pg, pb) = ((byte)pixel, (byte)(pixel >> 8), (byte)(pixel >> 16));
        var after = _view.Statistics;
        // Whether the frame was presented at all (presented counts up, skipped doesn't) tells a frame the compositor
        // showed late from one that never reached it.
        Check(close, $"{what}: at {at} the window shows {pr},{pg},{pb}{(pixel == Native.CLR_INVALID ? " (invalid)" : "")}, not {er},{eg},{eb}" +
            (software ? "" : $" (read for {clock.Elapsed.TotalMilliseconds:F0} ms; {after.Produced} frames produced, {after.Presented} presented, {after.Skipped} skipped, " +
                $"{after.Produced - before.Produced}, {after.Presented - before.Presented} and {after.Skipped - before.Skipped} of them while reading)"));
    }

    // The longest a swap chain's frame took to show in what the compositor gives of the window.
    private TimeSpan _longestPixelWait;

    private uint ReadGdiPixel(int x, int y)
    {
        var hdc = GetDC(Hwnd);
        var pixel = Native.GetPixel(hdc, x, y);
        _ = ReleaseDC(Hwnd, hdc);
        return pixel;
    }

    private uint ReadComposedPixel(int x, int y)
    {
        _ = Dwm.DwmFlush();
        var client = ClientRect();
        var screen = GetDC(0);
        var memory = Native.CreateCompatibleDC(screen);
        var bitmap = Native.CreateCompatibleBitmap(screen, Math.Max(1, client.Width), Math.Max(1, client.Height));
        var previous = Native.SelectObject(memory, bitmap);
        var printed = Native.PrintWindow(Hwnd, memory, Native.PW_CLIENTONLY | Native.PW_RENDERFULLCONTENT) != 0;
        var pixel = printed ? Native.GetPixel(memory, x, y) : Native.CLR_INVALID;
        _ = Native.SelectObject(memory, previous);
        _ = Native.DeleteObject(bitmap);
        _ = Native.DeleteDC(memory);
        _ = ReleaseDC(0, screen);
        return pixel;
    }

    // ---- keys ----------------------------------------------------------------------------------------------

    private const int VK_A = 0x41;
    private const int VK_B = 0x42;
    private const int VK_C = 0x43;
    private const int VK_RIGHT = 0x27;
    private const int VK_NUMPAD6 = 0x66;
    private const int VK_LSHIFT = 0xA0;
    private const int VK_LCONTROL = 0xA2;

    /// <summary>The <c>lParam</c> of a key message: one press, the key's scan code, whether it is extended, and its transition.</summary>
    private static nint KeyParam(int scan, bool up = false, bool extended = false, bool repeat = false) =>
        (nint)(1 | ((long)scan << 16) | (extended ? 1L << 24 : 0) | (up || repeat ? 1L << 30 : 0) | (up ? 1L << 31 : 0));

    private void SendKey(uint message, int vk, int scan, bool extended = false, bool repeat = false) =>
        SendMessageW(Hwnd, message, (nuint)vk, KeyParam(scan, message is WM_KEYUP or WM_SYSKEYUP, extended, repeat));

    private void SendCharacter(char c) => SendMessageW(Hwnd, WM_CHAR, c, KeyParam(0));

    /// <summary>Holds <paramref name="keys"/> down in the UI thread's key state, which the backend reads modifiers from, until disposed.</summary>
    private static unsafe KeysHeld Holding(params int[] keys)
    {
        var state = stackalloc byte[256];
        _ = Native.GetKeyboardState(state);
        var before = new byte[256];
        for (var i = 0; i < 256; i++) before[i] = state[i];
        foreach (var key in keys) state[key] |= 0x80;
        _ = Native.SetKeyboardState(state);
        return new KeysHeld(before);
    }

    private sealed class KeysHeld(byte[] before) : IDisposable
    {
        public unsafe void Dispose()
        {
            fixed (byte* state = before) _ = Native.SetKeyboardState(state);
        }
    }

    private void Keys()
    {
        Step("keys");
        _keys.Clear();
        SendKey(WM_KEYDOWN, VK_A, 0x1E);
        SendKey(WM_KEYDOWN, VK_A, 0x1E, repeat: true);
        SendKey(WM_KEYUP, VK_A, 0x1E);
        Check(_keys.Count == 3, $"three key events arrived: {string.Join(", ", _keys)}");
        if (_keys.Count == 3)
        {
            Check(_keys[0] is { Kind: KeyEventKind.Down, PhysicalKey: Key.A, IsRepeat: false, Modifiers: KeyModifiers.None }, $"key down at the A position: {_keys[0]}");
            Check(_keys[0].Key is >= Key.A and <= Key.Z, $"the layout names the key: {_keys[0].Key}");
            Check(_keys[1] is { Kind: KeyEventKind.Down, PhysicalKey: Key.A, IsRepeat: true }, $"held, the key repeats: {_keys[1]}");
            Check(_keys[2] is { Kind: KeyEventKind.Up, PhysicalKey: Key.A }, $"key up: {_keys[2]}");
        }

        _keys.Clear();
        // The arrow keys share their scan codes with the number pad's; the extended bit tells them apart.
        SendKey(WM_KEYDOWN, VK_RIGHT, 0x4D, extended: true);
        SendKey(WM_KEYDOWN, VK_NUMPAD6, 0x4D);
        Check(_keys.Count == 2 && _keys[0] is { Key: Key.ArrowRight, PhysicalKey: Key.ArrowRight } && _keys[1] is { Key: Key.Numpad6, PhysicalKey: Key.Numpad6 },
            $"an extended key is told apart from the number pad's: {string.Join(", ", _keys)}");

        _keys.Clear();
        using (Holding(VK_SHIFT, VK_LSHIFT)) SendKey(WM_KEYDOWN, VK_SHIFT, 0x2A);
        SendKey(WM_KEYUP, VK_SHIFT, 0x2A);
        Check(_keys.Count == 2 && _keys[0] is { Kind: KeyEventKind.Down, Key: Key.ShiftLeft, Modifiers: KeyModifiers.Shift }
            && _keys[1] is { Kind: KeyEventKind.Up, Key: Key.ShiftLeft, Modifiers: KeyModifiers.None },
            $"the left Shift goes down and up, and is a modifier while down: {string.Join(", ", _keys)}");
    }

    /// <summary>
    /// Characters reach the text input client, from the window's character messages and from keys posted through the
    /// message loop, which translates them; keys something used type nothing, and keys bound to editing commands are
    /// those commands.
    /// </summary>
    private async Task Characters(WinView view)
    {
        Step("characters");
        _useKeys = false;
        var client = new TextRecorder();
        view.SetTextInput(client);
        SendCharacter('é');
        SendCharacter('\uD83D');
        SendCharacter('\uDE00');
        // Control characters (Ctrl+A makes one) are keys', never text; a low surrogate alone is no character.
        SendCharacter('\u0001');
        SendCharacter('\uDE00');
        Check(client.Committed.SequenceEqual(["é", "😀"]), $"characters are committed, a surrogate pair as one: {string.Join(" | ", client.Committed)}");

        client.Committed.Clear();
        _useKeys = true;
        SendKey(WM_KEYDOWN, VK_A, 0x1E);
        SendCharacter('a');
        SendKey(WM_KEYUP, VK_A, 0x1E);
        _useKeys = false;
        Check(client.Committed.Count == 0, $"a key the handler used types nothing: {string.Join(" | ", client.Committed)}");

        view.SetTextInput(client, new TextInputOptions(IsReadOnly: true));
        SendCharacter('x');
        Check(client.Committed.Count == 0, $"a read-only client is given no text: {string.Join(" | ", client.Committed)}");
        view.SetTextInput(client);

        // A character typed by other means (an on-screen keyboard, automation) comes as the key VK_PACKET: only text,
        // though the handler uses keys.
        _useKeys = true;
        _keys.Clear();
        SendKey(WM_KEYDOWN, VK_PACKET, 0);
        SendCharacter('ü');
        SendKey(WM_KEYUP, VK_PACKET, 0);
        _useKeys = false;
        Check(client.Committed.SequenceEqual(["ü"]) && _keys.Count == 0, $"a typed character is text, not a key: {string.Join(" | ", client.Committed)}; keys {string.Join(", ", _keys)}");
        client.Committed.Clear();

        Step("editing commands");
        SendKey(WM_KEYDOWN, VK_BACK, 0x0E);
        using (Holding(VK_CONTROL, VK_LCONTROL))
        {
            SendKey(WM_KEYDOWN, VK_A, 0x1E);
            SendCharacter('\u0001');
        }
        Check(client.Commands.SequenceEqual([new TextInputCommand(TextCommandKind.DeleteBackward), new TextInputCommand(TextCommandKind.SelectAll)]),
            $"Backspace deletes backward and Ctrl+A selects all: {string.Join(", ", client.Commands)}");
        Check(client.Committed.Count == 0, $"and they type nothing: {string.Join(" | ", client.Committed)}");

        Step("keys through the message loop");
        // Posted, as the system posts keys: the loop translates the key into its character for the layout.
        _ = PostMessageW(Hwnd, WM_KEYDOWN, VK_B, KeyParam(0x30));
        _ = PostMessageW(Hwnd, WM_KEYUP, VK_B, KeyParam(0x30, up: true));
        await Until(() => client.Committed.Count > 0);
        Check(client.Committed is [{ Length: 1 } typed] && char.IsLetter(typed[0]), $"the key posted types the layout's letter: {string.Join(" | ", client.Committed)}");

        Step("the Edit menu's commands");
        view.SetTextInput(null);
        _editCommandsTaken.Add(EditCommand.Copy);
        _editCommands.Clear();
        using (Holding(VK_CONTROL, VK_LCONTROL)) SendKey(WM_KEYDOWN, VK_C, 0x2E);
        Check(_editCommands.SequenceEqual([(EditCommand.Copy, false), (EditCommand.Copy, true)]),
            $"without text being edited, Ctrl+C asks the handler to copy, then has it copy: {string.Join(", ", _editCommands)}");
        _useKeys = true;
    }

    // ---- the mouse -----------------------------------------------------------------------------------------

    private nint PointParam(Point logical) => (nint)((uint)(Physical(logical.X) & 0xFFFF) | ((long)(uint)(Physical(logical.Y) & 0xFFFF) << 16));

    private void SendMouse(uint message, Point at, nuint buttons) => SendMessageW(Hwnd, message, buttons, PointParam(at));

    private unsafe POINT ToScreen(Point logical)
    {
        var point = new POINT { X = Physical(logical.X), Y = Physical(logical.Y) };
        _ = ClientToScreen(Hwnd, &point);
        return point;
    }

    private unsafe string DescribePointer(POINT at)
    {
        POINT now;
        _ = GetCursorPos(&now);
        var under = Native.WindowFromPoint(at);
        return $"the pointer is at {now.X},{now.Y}; the window there is {(under == Hwnd ? "this one" : $"0x{under:X} '{Native.TitleOf(under)}'")}";
    }

    private static string Describe(List<PointerEvent> pointers) =>
        string.Join(" ", pointers.Select(p => $"{p.Kind}@{p.Position.X},{p.Position.Y}"));

    private async Task Mouse(WinView view)
    {
        Step("mouse");
        // The real pointer is put over the window first, so what the system tracks of it (leaving, the cursor) agrees
        // with the messages sent: on top, so it is the window under the pointer. Something the system keeps above
        // every app's windows (the Start menu, open) may still cover it there: then the real pointer can't be checked.
        view.TrySetTopmost(true);
        var inside = ToScreen(new Point(60, 50));
        var moved = Native.SetCursorPos(inside.X, inside.Y) != 0;
        var reachable = moved && Native.WindowFromPoint(inside) == Hwnd;
        if (reachable)
        {
            await Until(() => _pointers.Count > 0 && _pointers[^1].Kind == PointerEventKind.Move);
            Check(_pointers.Count > 0 && _pointers[0].Kind == PointerEventKind.Enter, $"the real pointer entered: {Describe(_pointers)}");
        }
        else
        {
            NotChecked($"the real pointer entering and leaving the window: {(moved ? "" : "it could not be moved; ")}{DescribePointer(inside)}");
        }
        _pointers.Clear();

        SendMouse(WM_MOUSEMOVE, new Point(62, 52), 0);
        SendMouse(WM_LBUTTONDOWN, new Point(62, 52), MK_LBUTTON);
        Check(GetCapture() == Hwnd, "the window holds the mouse while a button is down");
        SendMouse(WM_MOUSEMOVE, new Point(70, 55), MK_LBUTTON);
        SendMouse(WM_LBUTTONUP, new Point(70, 55), 0);
        Check(GetCapture() == 0, "and lets it go once released");
        var expected = (reachable ? "" : "Enter@62,52 ") + "Move@62,52 Down@62,52 Move@70,55 Up@70,55";
        Check(Describe(_pointers) == expected, $"pointer events: {Describe(_pointers)}");
        Check(_pointers.Find(p => p.Kind == PointerEventKind.Down) is { Buttons: PointerButtons.Primary, ChangedButton: PointerButtons.Primary, Type: PointerType.Mouse, ClickCount: 1 },
            $"the press holds the primary button, a first press: {_pointers.Find(p => p.Kind == PointerEventKind.Down)}");

        // The last press was a few pixels away, outside the double-click rectangle: these start over.
        _pointers.Clear();
        for (var i = 0; i < 2; i++)
        {
            SendMouse(WM_LBUTTONDOWN, new Point(70, 55), MK_LBUTTON);
            SendMouse(WM_LBUTTONUP, new Point(70, 55), 0);
        }
        SendMouse(WM_RBUTTONDOWN, new Point(70, 55), MK_RBUTTON);
        SendMouse(WM_RBUTTONUP, new Point(70, 55), 0);
        var presses = _pointers.Where(p => p.Kind == PointerEventKind.Down).ToList();
        Check(presses is [{ ChangedButton: PointerButtons.Primary, ClickCount: 1 }, { ChangedButton: PointerButtons.Primary, ClickCount: 2 }, { ChangedButton: PointerButtons.Secondary, ClickCount: 1 }],
            $"a second press of the button in place is a double click, another button's starts over: {string.Join(", ", presses.Select(p => $"{p.ChangedButton} ×{p.ClickCount}"))}");

        _pointers.Clear();
        var window = WindowRect();
        _ = Native.SetCursorPos(window.Left - 40 < 0 ? window.Right + 40 : window.Left - 40, window.Top + 20);
        await Until(() => _pointers.Exists(p => p.Kind == PointerEventKind.Leave));
        // Not over the window, as far as the system knows, the pointer has left it already.
        Check(_pointers.Exists(p => p.Kind == PointerEventKind.Leave), $"the pointer left as it moved off the window: {Describe(_pointers)}");
        view.TrySetTopmost(false);
    }

    private unsafe void Wheel()
    {
        Step("wheel");
        uint lines = 3;
        _ = SystemParametersInfoW(SPI_GETWHEELSCROLLLINES, 0, &lines, 0);
        var at = ToScreen(new Point(100, 100));
        var position = (nint)((uint)(at.X & 0xFFFF) | ((long)(uint)(at.Y & 0xFFFF) << 16));
        _scrolls.Clear();
        // A notch toward the user (a negative delta) scrolls toward the end.
        _ = SendMessageW(Hwnd, WM_MOUSEWHEEL, unchecked((nuint)(uint)(-WHEEL_DELTA << 16)), position);
        _ = SendMessageW(Hwnd, WM_MOUSEHWHEEL, (nuint)(uint)(WHEEL_DELTA << 16), position);
        Check(_scrolls.Count == 2, $"two scrolls: {string.Join(", ", _scrolls)}");
        if (_scrolls.Count != 2) return;
        Check(_scrolls[0] is { Unit: ScrollUnit.Line, Delta.X: 0 } && _scrolls[0].Delta.Y == (lines == uint.MaxValue ? _scrolls[0].Delta.Y : lines),
            $"a notch down scrolls the user's lines toward the end: {_scrolls[0]} ({lines} lines a notch)");
        Check(_scrolls[0].Position == new Point(100, 100), $"at the pointer, in the view: {_scrolls[0].Position}");
        Check(_scrolls[1] is { Unit: ScrollUnit.Line, Delta.X: > 0, Delta.Y: 0 }, $"a notch right scrolls right: {_scrolls[1]}");
    }

    // ---- size, placement, states ---------------------------------------------------------------------------

    private async Task Resizing(WinView view)
    {
        Step("resize");
        _continuous = false;
        await Frames(1);
        var before = _frames;
        view.TryResize(new Size(460, 340));
        Check(_frames > before && _lastFrameSize == view.Metrics.Size, $"a frame of the new size was drawn before the resize returned: {_frames - before} frames, the last at {_lastFrameSize}");
        Check(view.Metrics.Size == new Size(460, 340) || Scale != MathF.Round(Scale), $"the view has the size asked: {view.Metrics.Size}");
        _pattern = true;
        await Frames(1);
        view.WaitUntilRendered();
        await CheckPixel(new Point(view.Metrics.Size.Width - 40, view.Metrics.Size.Height - 40), s_green, "the green square at the new bottom right");
        _pattern = false;

        Step("resized on every frame");
        _continuous = true;
        _resizeEveryFrame = true;
        _measureGaps = true;
        _lastGapFrame = default;
        _maxGap = default;
        _gaps.Clear();
        _resizeCalls.Clear();
        var statistics = view.Statistics;
        using (var probe = new WakeProbe())
        {
            await Frames(60);
            _resizeEveryFrame = false;
            _measureGaps = false;
            var after = view.Statistics;
            // What a long gap was: the frames waited for the renderer (a resize call is synchronous, so a long one waited
            // for its frame: whether the renderer skipped any says if it was a buffer it waited a second for and didn't
            // get), the process waited for a core (the probe woke as late, and the process used little CPU), or the DWM
            // didn't compose (no tick comes until it does: its wait was as long).
            var longest = string.Join(", ", _gaps.OrderByDescending(g => g.Gap).Take(3).Select(g =>
                $"{g.Gap.TotalMilliseconds:F0} ms before frame {g.Frame}, using {g.Cpu.TotalMilliseconds:F0} ms of CPU, " +
                $"{g.SinceReturn.TotalMilliseconds:F0} ms after the last frame's handler returned, its target {g.Target.TotalMilliseconds:F0} ms on, " +
                $"the frame drawn last taking {g.Drawn.TotalMilliseconds:F0} ms to draw and show, the DWM taking up to {g.Composition.TotalMilliseconds:F0} ms to compose, " +
                $"{g.Ticks} ticks posted and taken up to {g.Delivery.TotalMilliseconds:F0} ms after, {g.Busy} refreshes finding both scenes busy"));
            var calls = string.Join(", ", _resizeCalls.OrderByDescending(c => c.Took).Take(3).Select(c => $"{c.Took.TotalMilliseconds:F0} ms in frame {c.Frame}"));
            var (late, lateAt) = probe.Latest;
            var worst = _gaps.Count == 0 ? default : _gaps.MaxBy(g => g.Gap);
            var lateWhen = worst.Gap > TimeSpan.Zero && lateAt <= worst.At && lateAt >= worst.At - worst.Gap ? "during the longest gap" : "not during the longest gap";
            Check(_maxGap <= s_maxResizeGap, $"frames kept coming while the window was resized on every one: the longest gap {_maxGap.TotalMilliseconds:F0} ms " +
                $"({longest}; the longest resize calls {calls}; over the 60 frames {after.Produced - statistics.Produced} produced, " +
                $"{after.Presented - statistics.Presented} presented, {after.Skipped - statistics.Skipped} skipped; a thread sleeping 5 ms at a time " +
                $"woke up to {late.TotalMilliseconds:F0} ms late, {lateWhen})");
        }
        view.TryResize(new Size(400, 300));
        await Frames(1);
    }

    /// <summary>
    /// Moved to a monitor of another DPI (as Windows tells it, with the size it suggests for the new scale), the view
    /// takes that scale and size: the same logical size, positions and pixels at 1.5 times as many pixels.
    /// </summary>
    private async Task DpiChanges(WinView view)
    {
        Step("another DPI");
        _continuous = false;
        await Frames(1);
        var before = view.Metrics;
        SendDpiChanged(144);
        Check(view.Metrics.Scale == 1.5f, $"at 144 DPI the scale is 1.5: {view.Metrics.Scale}");
        var client = ClientRect();
        Check(Near(view.Metrics.Size, before.Size) && client.Width == (int)MathF.Round(before.Size.Width * 1.5f),
            $"the window took the size suggested, the same logical size: {view.Metrics.Size} ({client.Width}×{client.Height} pixels), was {before.Size}");
        _pointers.Clear();
        _ = SendMessageW(Hwnd, WM_MOUSEMOVE, 0, 90 | (75 << 16));
        Check(_pointers.Count > 0 && _pointers[^1].Position == new Point(60, 50), $"a pointer at pixel (90, 75) is at (60, 50): {Describe(_pointers)}");
        _pattern = true;
        await Frames(1);
        view.WaitUntilRendered();
        Check(_lastFrameSize == before.Size, $"the frame is of the logical size: {_lastFrameSize}");
        await CheckPixel(new Point(40, 40), s_red, "the red square, drawn at 1.5 times");
        await CheckPixel(new Point(15, 15), s_background, "the background beside it");
        await CheckPixel(new Point(view.Metrics.Size.Width - 40, view.Metrics.Size.Height - 40), s_green, "the green square at the bottom right");
        _pattern = false;

        SendDpiChanged(96);
        Check(view.Metrics.Scale == 1f && Near(view.Metrics.Size, before.Size), $"back at 96 DPI: {view.Metrics}");
        _continuous = true;
        await Frames(1);
    }

    /// <summary>
    /// Tells the window its DPI changed to <paramref name="dpi"/>, as Windows does when it moves to such a monitor,
    /// suggesting the window rectangle that keeps its client area's logical size (its frame, drawn at the system's
    /// DPI, stays as it is).
    /// </summary>
    private unsafe void SendDpiChanged(uint dpi)
    {
        var window = WindowRect();
        var client = ClientRect();
        var size = _view!.Metrics.Size;
        var scale = dpi / 96f;
        var suggested = new RECT
        {
            Left = window.Left,
            Top = window.Top,
            Right = window.Right + (int)MathF.Round(size.Width * scale) - client.Width,
            Bottom = window.Bottom + (int)MathF.Round(size.Height * scale) - client.Height,
        };
        _ = SendMessageW(Hwnd, WM_DPICHANGED, dpi | (dpi << 16), (nint)(&suggested));
    }

    private async Task FrameAtATime(WinView view)
    {
        Step("a frame at a time");
        _continuous = false;
        await Frames(1);
        var due = WinClock.Now + TimeSpan.FromMilliseconds(300);
        var count = _frames;
        _frame = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        view.RequestFrameAt(due);
        WaitingAt(nameof(FrameAtATime), 0);
        await _frame.Task;
        var early = due - _lastFrameAt;
        Check(_frames == count + 1 && early <= _lastTiming.RefreshInterval, $"the frame asked for at a time came no sooner than a refresh before it: {early.TotalMilliseconds:F1} ms early");
        Check(_lastFrameAt - due < TimeSpan.FromMilliseconds(150), $"nor much later: {(_lastFrameAt - due).TotalMilliseconds:F1} ms late");
        _continuous = true;
        await Frames(1);
    }

    private void Limits(WinView view)
    {
        Step("limits");
        view.TrySetMinSize(new Size(300, 250));
        view.TryResize(new Size(100, 100));
        Check(Near(view.Metrics.Size, new Size(300, 250)), $"a window resized smaller than its minimum stays at it: {view.Metrics.Size}");
        view.TrySetMinSize(Size.Zero);
        view.TrySetMaxSize(new Size(500, 400));
        view.TryResize(new Size(800, 800));
        Check(Near(view.Metrics.Size, new Size(500, 400)), $"nor larger than its maximum: {view.Metrics.Size}");
        view.TrySetMaxSize(new Size(float.PositiveInfinity, float.PositiveInfinity));
        view.TryResize(new Size(400, 300));
        Check(Near(view.Metrics.Size, new Size(400, 300)), $"back to its size: {view.Metrics.Size}");
    }

    private bool Near(Size size, Size expected) =>
        MathF.Abs(size.Width - expected.Width) <= 1 / Scale && MathF.Abs(size.Height - expected.Height) <= 1 / Scale;

    private void Moving(WinView view)
    {
        Step("move");
        var work = view.Screen!.WorkArea;
        var target = new Point(work.X + 120, work.Y + 140);
        _placements.Clear();
        view.TryMove(target);
        var bounds = view.DesktopBounds;
        Check(bounds is { } b && MathF.Abs(b.X - target.X) <= 1 && MathF.Abs(b.Y - target.Y) <= 1, $"the content moved to {target}: {bounds}");
        Check(_placements.Count > 0 && _placements[^1].Bounds.Position == bounds?.Position, $"and the placement was told: {string.Join(", ", _placements)}");
    }

    private async Task States(WinView view)
    {
        Step("maximize");
        var normal = view.Placement!.Value.Bounds;
        view.TrySetMaximized(true);
        Check(view.Placement is { IsMaximized: true } maximized && maximized.Bounds == normal, $"maximized, the placement keeps the bounds it goes back to: {view.Placement}");
        Check(view.Metrics.Size.Width > 400 && view.Metrics.Size.Height > 300, $"and the view fills the screen: {view.Metrics.Size}");
        await Frames(1);
        view.TrySetMaximized(false);
        Check(view.Placement is { IsMaximized: false } restored && restored.Bounds == normal, $"restored, it is where it was: {view.Placement}, was {normal}");

        Step("minimize");
        _hiddenOnPurpose = true;
        _visibility.Clear();
        view.TrySetMinimized(true);
        await Until(() => _visibility.Contains(false));
        Check(_visibility.SequenceEqual([false]), $"minimized, the view is hidden: {string.Join(", ", _visibility)}");
        Check(view.Placement is { IsMinimized: true } && view.DesktopBounds is null, $"and its placement says so: {view.Placement}, {view.DesktopBounds}");
        var count = _frames;
        _continuous = false;
        view.RequestFrame();
        await Delay(TimeSpan.FromMilliseconds(300));
        Check(_frames == count, $"no frames while minimized: {_frames - count}");
        view.TrySetMinimized(false);
        await Until(() => _visibility.Contains(true) && _frames > count);
        Check(_visibility.SequenceEqual([false, true]) && _frames > count, $"restored, it shows again with the frame asked for: {string.Join(", ", _visibility)}, {_frames - count} frames");

        Step("hide");
        _visibility.Clear();
        view.TrySetHidden(true);
        Check(view.IsHidden && IsWindowVisible(Hwnd) == 0 && _visibility.SequenceEqual([false]), $"hidden: {string.Join(", ", _visibility)}");
        view.TrySetHidden(false);
        Check(!view.IsHidden && IsWindowVisible(Hwnd) != 0 && _visibility.SequenceEqual([false, true]), $"shown again: {string.Join(", ", _visibility)}");
        _hiddenOnPurpose = false;
        _continuous = true;
        await Frames(2);
    }

    /// <summary>
    /// The DWM cloaking the window (as it does for another virtual desktop; an app may cloak its own) hides the view,
    /// with no frames meanwhile, and uncloaking shows it again.
    /// </summary>
    private async Task Cloaking(WinView view)
    {
        Step("cloaked");
        _hiddenOnPurpose = true;
        _visibility.Clear();
        _continuous = false;
        if (!SetCloak(true))
        {
            NotChecked("cloaking: the DWM refused to cloak the window");
            _hiddenOnPurpose = false;
            _continuous = true;
            return;
        }
        await Until(() => _visibility.Contains(false));
        Check(_visibility.SequenceEqual([false]), $"cloaked, the view is hidden: {string.Join(", ", _visibility)}; {view.DescribeVisibility()}");
        var count = _frames;
        view.RequestFrame();
        await Delay(TimeSpan.FromMilliseconds(300));
        Check(_frames == count, $"no frames while cloaked: {_frames - count}");
        _ = SetCloak(false);
        await Until(() => _visibility.Contains(true) && _frames > count);
        Check(_visibility.SequenceEqual([false, true]) && _frames > count,
            $"uncloaked, it shows again with the frame asked for: {string.Join(", ", _visibility)}, {_frames - count} frames");
        _hiddenOnPurpose = false;
        _continuous = true;
        await Frames(2);
    }

    private unsafe bool SetCloak(bool cloak)
    {
        var value = cloak ? 1 : 0;
        return Dwm.DwmSetWindowAttribute(Hwnd, Dwm.DWMWA_CLOAK, &value, sizeof(int)) >= 0;
    }

    // ---- the rest ------------------------------------------------------------------------------------------

    private async Task Dispatching()
    {
        Step("dispatcher");
        var dispatcher = _platform!.Dispatcher;
        var ranOn = 0;
        await Task.Run(() => dispatcher.Post(() => ranOn = Environment.CurrentManagedThreadId));
        await Until(() => ranOn != 0);
        Check(ranOn == _uiThread, $"work posted from another thread runs on the UI thread: {ranOn}, not {_uiThread}");
        var posted = Stopwatch.StartNew();
        var after = TimeSpan.Zero;
        using (dispatcher.PostDelayed(TimeSpan.FromMilliseconds(150), () => after = posted.Elapsed))
        {
            await Until(() => after != TimeSpan.Zero);
        }
        Check(after >= TimeSpan.FromMilliseconds(149), $"delayed work runs no sooner than asked: after {after.TotalMilliseconds:F1} ms");
    }

    private async Task Clipboard()
    {
        Step("clipboard");
        var clipboard = _platform!.Clipboard;
        const string Text = "Cis on Windows: é, 中文, 😀\r\nand a second line";
        clipboard.SetText(Text);
        Check(clipboard.Formats.HasFlag(ClipboardFormats.Text), $"the clipboard holds text: {clipboard.Formats}");
        Check(await clipboard.GetTextAsync() == Text, "the text written is read back as it was");
        Check(ReadAnsiText() is { } ansi && ansi.StartsWith("Cis on Windows", StringComparison.Ordinal),
            $"and an app reading ANSI text (CF_TEXT, which the system makes from it) reads it: {ReadAnsiText()}");

        var folder = Directory.CreateTempSubdirectory("cis-clipboard-");
        try
        {
            var file = System.IO.Path.Combine(folder.FullName, "copied é.txt");
            File.WriteAllText(file, "copied");
            var image = Bitmap.FromStraightRgba(2, 2, [255, 0, 0, 255, 0, 255, 0, 128, 0, 0, 255, 0, 255, 255, 255, 255]);
            var content = new ClipboardContent
            {
                Text = "several kinds",
                Image = image,
                Files = [file],
                Html = "<p>copied <i>HTML</i> 中文</p>",
                Rtf = @"{\rtf1\ansi caf\'e9}",
                Data = new Dictionary<string, byte[]> { ["com.example.cis-tests.note"] = [5, 6, 7, 8], ["com.example.cis-tests.odd"] = [.. Enumerable.Range(0, 4099).Select(i => (byte)i)] },
            };
            clipboard.Set(content);
            const ClipboardFormats Written = ClipboardFormats.Text | ClipboardFormats.Image | ClipboardFormats.Files | ClipboardFormats.Html | ClipboardFormats.Rtf;
            Check(clipboard.Formats == Written, $"the clipboard holds each kind written: {clipboard.Formats}");
            Check(await clipboard.GetTextAsync() == content.Text, "its text");
            Check((await clipboard.GetFilesAsync()).Select(f => f.Path).SequenceEqual([file]), "its files");
            Check(await clipboard.GetHtmlAsync() == content.Html, $"its HTML: {await clipboard.GetHtmlAsync()}");
            Check(await clipboard.GetRtfAsync() == content.Rtf, $"its RTF: {await clipboard.GetRtfAsync()}");
            var read = await clipboard.GetImageAsync();
            Check(read is { Width: 2, Height: 2 } && Enumerable.Range(0, 4).All(i => read.GetPixel(i % 2, i / 2) == image.GetPixel(i % 2, i / 2)),
                $"its image, alpha and all (the PNG): {(read is null ? "none" : string.Join(", ", Enumerable.Range(0, 4).Select(i => read.GetPixel(i % 2, i / 2))))}");
            Check(clipboard.HasData("com.example.cis-tests.note") && (await clipboard.GetDataAsync("com.example.cis-tests.note"))?.SequenceEqual(content.Data["com.example.cis-tests.note"]) == true,
                "the app's own kind, as it was");
            // The block's size is where the data ends: exactly, for a size no allocator rounds to.
            Check((await clipboard.GetDataAsync("com.example.cis-tests.odd"))?.SequenceEqual(content.Data["com.example.cis-tests.odd"]) == true,
                $"one of an odd size, to its last byte: {(await clipboard.GetDataAsync("com.example.cis-tests.odd"))?.Length.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "none"} bytes");
            Check(!clipboard.HasData("com.example.cis-tests.absent") && await clipboard.GetDataAsync("com.example.cis-tests.absent") is null, "a kind not there isn't");
            Check(DibOnClipboard() is { } dib && Dib.Decode(dib) is { Width: 2, Height: 2 } plain && plain.GetPixel(0, 0) == image.GetPixel(0, 0) && plain.GetPixel(0, 1).A == 1,
                "an app reading a plain bitmap (CF_DIB) reads the image too, opaque");

            // Another app holding the clipboard for a moment (a clipboard manager reading what was copied): reading waits for it.
            using (var held = new ManualResetEventSlim())
            {
                var holder = new Thread(() =>
                {
                    // It waits its turn too: a clipboard manager may hold it just then.
                    var waited = Stopwatch.StartNew();
                    while (OpenClipboard(0) == 0)
                    {
                        if (waited.Elapsed >= TimeSpan.FromSeconds(1)) return;
                        Thread.Sleep(1);
                    }
                    held.Set();
                    Thread.Sleep(40);
                    _ = CloseClipboard();
                });
                holder.Start();
                Check(held.Wait(TimeSpan.FromSeconds(2)), "another thread holds the clipboard");
                Check(await clipboard.GetTextAsync() == content.Text, "while another app holds the clipboard for a moment, reading waits for it");
                holder.Join();
            }

            clipboard.Set(new ClipboardContent { Url = new Uri("https://example.com/a?b=c") });
            Check(clipboard.Formats == (ClipboardFormats.Url | ClipboardFormats.Text) && await clipboard.GetUrlAsync() == new Uri("https://example.com/a?b=c")
                    && await clipboard.GetTextAsync() == "https://example.com/a?b=c",
                $"a URL is one, and text too: {clipboard.Formats}, {await clipboard.GetUrlAsync()}, {await clipboard.GetTextAsync()}");
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    /// <summary>
    /// Opens the clipboard as another app reading it would, trying again for a moment while a clipboard manager (the
    /// system's history, the remote viewer's sync) holds it after a copy.
    /// </summary>
    private bool OpenClipboardOnceFree()
    {
        var waited = Stopwatch.StartNew();
        while (OpenClipboard(Hwnd) == 0)
        {
            if (waited.Elapsed >= WinClipboard.HeldWait) return false;
            Thread.Sleep(1);
        }
        return true;
    }

    /// <summary>The clipboard's text as an app reading ANSI text reads it.</summary>
    private unsafe string? ReadAnsiText()
    {
        if (!OpenClipboardOnceFree()) return null;
        try
        {
            var memory = GetClipboardData(DataFormats.CF_TEXT);
            if (memory == 0) return null;
            var bytes = (byte*)Kernel32.GlobalLock(memory);
            try
            {
                return bytes is null ? null : DataFormats.AnsiText(new ReadOnlySpan<byte>(bytes, (int)Kernel32.GlobalSize(memory)));
            }
            finally
            {
                _ = Kernel32.GlobalUnlock(memory);
            }
        }
        finally
        {
            _ = CloseClipboard();
        }
    }

    /// <summary>The clipboard's <c>CF_DIB</c>, as an app reading a plain bitmap gets it.</summary>
    private unsafe byte[]? DibOnClipboard()
    {
        if (!OpenClipboardOnceFree()) return null;
        try
        {
            var memory = GetClipboardData(DataFormats.CF_DIB);
            if (memory == 0) return null;
            var bytes = (byte*)Kernel32.GlobalLock(memory);
            try
            {
                return bytes is null ? null : new ReadOnlySpan<byte>(bytes, (int)Kernel32.GlobalSize(memory)).ToArray();
            }
            finally
            {
                _ = Kernel32.GlobalUnlock(memory);
            }
        }
        finally
        {
            _ = CloseClipboard();
        }
    }

    private async Task Closing()
    {
        Step("a second window");
        var second = new SecondWindow();
        var other = (WinView)_platform!.CreateView(new ViewOptions { Title = "Cis window tests (second)", Size = new Size(200, 120) }, second);
        _ = PostMessageW(other.Handle, WM_CLOSE, 0, 0);
        await Until(() => second.Asked > 0);
        Check(second.Asked == 1 && !second.Closed && IsWindow(other.Handle) != 0, "a window whose handler refuses to close stays open");
        second.Allow = true;
        _ = PostMessageW(other.Handle, WM_CLOSE, 0, 0);
        await Until(() => second.Closed);
        Check(second.Asked == 2 && second.Closed && IsWindow(other.Handle) == 0, "allowed, it closes");
        await Frames(1);
        Check(!_closed, "the other window, and the app, go on");

        Step("closing");
        _calls.Clear();
        _ = PostMessageW(Hwnd, WM_CLOSE, 0, 0);
        WaitingAt(nameof(Closing), 0);
        await Until(() => _closed);
        Check(_calls.SequenceEqual(["close requested", "closed"]), $"the user closing the window asks the handler, then closes it: {string.Join(", ", _calls)}");
    }

    // ---- handler -------------------------------------------------------------------------------------------

    public Rect? OnFrame(Scene target, in FrameTiming timing)
    {
        Volatile.Write(ref _progress, Stopwatch.GetTimestamp());
        var now = WinClock.Now;
        var cpu = _measureGaps ? Environment.CpuUsage.TotalTime : default;
        // The DWM's longest wait to compose since the frame before (taken each frame, so it is this gap's alone).
        var composition = ((WinPlatform)_platform!).TakeLongestComposition();
        // The ticks the clock posted since the frame before, how late the UI thread took them, and the refreshes the view
        // let pass with both scenes busy: which of the clock, the UI thread and the render thread a long gap was.
        var (ticks, delivery) = ((WinPlatform)_platform!).TakeTicks();
        var busy = _view!.TakeScenesBusy();
        if (_measureGaps && _lastGapFrame != default)
        {
            _gaps.Add((now - _lastGapFrame, _frames + 1, now, cpu - _lastGapCpu, timing.TargetTime - _lastGapTarget, now - _lastReturn, _view!.LastRenderTime, composition, ticks, delivery, busy));
            if (now - _lastGapFrame > _maxGap) _maxGap = now - _lastGapFrame;
        }
        _lastGapFrame = now;
        _lastGapCpu = cpu;
        _lastGapTarget = timing.TargetTime;
        _lastFrameAt = now;
        _lastTiming = timing;
        _frames++;
        var size = _view!.Metrics.Size;
        _lastFrameSize = size;
        Rect? damage = null;
        if (_pattern)
        {
            _context.FillRectangle(new Rect(0, 0, size.Width, size.Height), s_background);
            _context.FillRectangle(new Rect(20, 20, 40, 40), s_red);
            _context.FillRectangle(new Rect(size.Width - 60, size.Height - 60, 40, 40), s_green);
            if (_partial)
            {
                _context.FillRectangle(s_partial, s_blue);
                damage = s_partial;
            }
        }
        else
        {
            _context.FillRectangle(new Rect(0, 0, size.Width, size.Height), Color.FromRgba((byte)(_frames * 8), 120, 200, 255));
            _context.FillRectangle(new Rect(10, 10, size.Width - 20, 20), Colors.White, new CornerRadius(4, 4, 4, 4));
        }
        _context.FinishScene(target, Colors.White);
        if (_continuous) _view.RequestFrame();
        if (_resizeEveryFrame)
        {
            var resizedIn = _frames;
            var started = WinClock.Now;
            _view.TryResize(_frames % 2 == 0 ? new Size(400, 300) : new Size(460, 340));
            if (_measureGaps) _resizeCalls.Add((WinClock.Now - started, resizedIn));
        }
        var frame = _frame;
        _frame = null;
        frame?.SetResult();
        _lastReturn = WinClock.Now;
        return damage;
    }

    public void OnPointer(in PointerEvent e)
    {
        _pointers.Add(e);
        StartDragIfAsked(e);
    }

    public void OnScroll(in ScrollEvent e) => _scrolls.Add(e);

    public void OnGesture(in GestureEvent e)
    {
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
        _visibility.Add(visible);
        if (!visible) Volatile.Write(ref _hiddenSince, Stopwatch.GetTimestamp());
        _hidden = !visible;
        Volatile.Write(ref _progress, Stopwatch.GetTimestamp());
        // No frames come while hidden: the gap across it says nothing about resizing.
        _lastGapFrame = default;
    }

    public void OnMetricsChanged(in ViewMetrics metrics)
    {
    }

    public void OnColorSchemeChanged(ColorScheme scheme) => _settingsHeard.Add($"color scheme {scheme}");

    public void OnScrollBarStyleChanged(ScrollBarStyle style) => _settingsHeard.Add($"scroll bars {style}");

    public void OnReducesMotionChanged(bool reduces) => _settingsHeard.Add($"reduces motion {reduces}");

    public void OnContrastChanged(in ContrastPreference contrast) => _settingsHeard.Add($"contrast {contrast}");

    public void OnTextScaleChanged(float scale) => _settingsHeard.Add($"text scale {scale}");

    public void OnPopupPlaced(Rect? bounds)
    {
    }

    public void OnPlacementChanged(in WindowPlacement placement) => _placements.Add(placement);

    public WindowRegion HitTestWindow(Point position) => WindowRegion.Content;

    public bool OnCloseRequested()
    {
        _calls.Add("close requested");
        return true;
    }

    public void OnClosed()
    {
        _calls.Add("closed");
        _closed = true;
    }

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

    public void OnNotificationResponse(NotificationResponse response) =>
        _notificationResponses.Add((response, Environment.CurrentManagedThreadId == mainThread));

    public void OnOpenFiles(IReadOnlyList<PickedFile> files)
    {
    }

    public void OnOpenUrls(IReadOnlyList<Uri> urls)
    {
    }

    public void OnSecondInstance(SecondInstance instance)
    {
    }

    public void OnSystemEvent(SystemEvent e) => _systemEvents.Add(e);

    // Run rethrows the exception, and the host reports it (exit code 2).
    public void OnUnhandledException(Exception exception)
    {
    }

    // ---- helpers -------------------------------------------------------------------------------------------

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
            _frame = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _view!.RequestFrame();
            await _frame.Task;
        }
    }

    /// <summary>Completes once <paramref name="condition"/> holds, checked every few milliseconds, or after <see cref="s_patience"/>.</summary>
    private Task Until(Func<bool> condition, [CallerFilePath] string file = "", [CallerLineNumber] int line = 0) =>
        Until(condition, s_patience, file, line);

    /// <summary>
    /// Completes once <paramref name="condition"/> holds, or after <paramref name="patience"/>; a wait longer than the
    /// watchdog's limit counts as progress while it lasts.
    /// </summary>
    private async Task Until(Func<bool> condition, TimeSpan patience, [CallerFilePath] string file = "", [CallerLineNumber] int line = 0)
    {
        WaitingAt(file, line);
        var waited = Stopwatch.StartNew();
        while (!condition() && waited.Elapsed < patience)
        {
            await Delay(TimeSpan.FromMilliseconds(10));
            if (patience > s_patience) Volatile.Write(ref _progress, Stopwatch.GetTimestamp());
        }
        Volatile.Write(ref _progress, Stopwatch.GetTimestamp());
    }

    /// <summary>Completes after <paramref name="time"/>, on the UI thread, the messages going on meanwhile.</summary>
    private Task Delay(TimeSpan time)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _ = _platform!.Dispatcher.PostDelayed(time, done.SetResult);
        return done.Task;
    }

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

    /// <summary>Checks the thread that ran the platform once the run returned: its apartment is the one it had before.</summary>
    /// <summary>
    /// Checks what the run left behind: the main thread back in its apartment (unless <paramref name="heldByOthers"/>
    /// says COM another component initialized still holds it, see <see cref="ComInitializations"/>), and nothing the
    /// app put in the shell.
    /// </summary>
    public void CheckAfterRun(ApartmentState before, string? heldByOthers)
    {
        var after = Thread.CurrentThread.GetApartmentState();
        if (after != before && heldByOthers is not null) NotChecked($"the main thread a {before} apartment again after the run: {heldByOthers}");
        else Check(after == before, $"after the run the main thread is a {before} apartment again: {after}");
        CheckJumpListGone();
        CheckStatusItemGone();
        CheckToastsGone();
    }

    public int Report()
    {
        lock (_failures)
        {
            foreach (var failure in _failures) Console.Error.WriteLine($"FAILED: ({Renderer}) {failure}");
            foreach (var what in _notChecked) Console.WriteLine($"NOT CHECKED: ({Renderer}) {what}");
            if (!_closed) Console.Error.WriteLine($"FAILED: ({Renderer}) the view did not close");
            Console.WriteLine($"window tests with {Renderer}: {_steps.Count} steps, {_frames} frames" +
                (software ? "" : $"; frames showed in the compositor's view of the window within {_longestPixelWait.TotalMilliseconds:F0} ms"));
            return _failures.Count == 0 && _closed ? 0 : 1;
        }
    }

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

    /// <summary>Says what the platform and Windows say of the script's window, asked on the UI thread.</summary>
    private void ReportWindowNow()
    {
        using var asked = new ManualResetEventSlim();
        var now = "(the UI thread didn't answer)";
        _platform?.Dispatcher.Post(() =>
        {
            now = _view?.DescribeVisibility() ?? "(no window)";
            asked.Set();
        });
        asked.Wait(TimeSpan.FromSeconds(2));
        Console.Error.WriteLine($"window tests: the script's window is {now}");
        Console.Error.WriteLine($"window tests: the process has {Native.DescribeProcess()}");
    }

    /// <summary>Called periodically on a thread pool thread; exits the process when the script stalled.</summary>
    public void CheckProgress()
    {
        if (_hidden && !_hiddenOnPurpose)
        {
            var hidden = Stopwatch.GetElapsedTime(Volatile.Read(ref _hiddenSince));
            if (hidden < HiddenLimit) return;
            Console.Error.WriteLine($"window tests: the window stayed hidden for {hidden.TotalSeconds:F0} s during '{_step}'");
            ReportWindowNow();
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

    /// <summary>A second window's handler, which refuses to close until allowed.</summary>
    private sealed class SecondWindow : IViewHandler
    {
        public bool Allow { get; set; }

        public int Asked { get; private set; }

        public bool Closed { get; private set; }

        public bool OnCloseRequested()
        {
            Asked++;
            return Allow;
        }

        public void OnClosed() => Closed = true;

        public Rect? OnFrame(Scene target, in FrameTiming timing) => null;

        public void OnMetricsChanged(in ViewMetrics metrics)
        {
        }

        public void OnColorSchemeChanged(ColorScheme scheme)
        {
        }

        public void OnScrollBarStyleChanged(ScrollBarStyle style)
        {
        }

        public void OnReducesMotionChanged(bool reduces)
        {
        }

        public void OnContrastChanged(in ContrastPreference contrast)
        {
        }

        public void OnTextScaleChanged(float scale)
        {
        }

        public void OnPopupPlaced(Rect? bounds)
        {
        }

        public void OnPlacementChanged(in WindowPlacement placement)
        {
        }

        public WindowRegion HitTestWindow(Point position) => WindowRegion.Content;

        public void OnPointer(in PointerEvent e)
        {
        }

        public void OnScroll(in ScrollEvent e)
        {
        }

        public void OnGesture(in GestureEvent e)
        {
        }

        /// <summary>The drags that came over it.</summary>
        public List<DragEvent> Drags { get; } = [];

        /// <summary>What it answers a drag.</summary>
        public DropEffects Answer { get; set; }

        public DropEffects OnDrag(in DragEvent e)
        {
            Drags.Add(e);
            return Answer;
        }

        public bool OnEditCommand(EditCommand command, bool perform) => false;

        public bool OnKey(in KeyEvent e) => false;

        public List<bool> FocusChanges { get; } = [];

        public void OnFocusChanged(bool focused) => FocusChanges.Add(focused);

        public void OnVisibilityChanged(bool visible)
        {
        }

        public IAccessibilityTree? Accessibility => null;
    }
}
