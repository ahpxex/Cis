using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Cis.Graphics;
using Cis.Interop.Linux;

namespace Cis.Platform.Linux.WindowTests;

/// <summary>
/// Opens a window and checks the backend in it: frames paced by the compositor and drawn into the window (read back),
/// the keyboard and pointer as the compositor delivers them from its virtual devices (keys, text through the keymap,
/// repeating, presses counted in a row, a wheel's notches, a touchpad's scroll), an input method composing and committing
/// text (as the compositor's input method, <c>zwp_input_method_v2</c>), automation's input, the clipboard and the
/// primary selection with another client (<c>wl-copy</c>, <c>wl-paste</c>), drags into the window, out of it and
/// within it (with another client's window, <see cref="DragPeer"/>), resizing, full screen, the output's scale
/// changing, a window that draws its own frame moved by its title bar and resized by its edge, popup windows the
/// compositor places, media played on the event loop, and closing as the compositor asks.
/// </summary>
/// <remarks>
/// It expects a wlroots compositor (sway) that floats the window, so it keeps the size it asks for, with one output;
/// the steps that ask sway for something (its scale, closing the window) need <c>SWAYSOCK</c>. A watchdog
/// (<see cref="CheckProgress"/>) ends the process when the script stops making progress for <see cref="StallLimit"/>.
/// </remarks>
internal sealed partial class WindowScript(InputDevices devices) : IApplication, IViewHandler
{
    /// <summary>
    /// The longest wait for the next frame or step, longer by <c>CIS_WAIT_SCALE</c> on a busy machine: Mesa's llvmpipe
    /// compiling the OpenGL renderer's shaders beside other tests on CI's few cores takes most of the unscaled limit.
    /// </summary>
    public static readonly TimeSpan StallLimit = TimeSpan.FromSeconds(15 * WaitScale);

    /// <summary>The longest a step waits for what the compositor or another client delivers later, longer by <c>CIS_WAIT_SCALE</c>.</summary>
    private static readonly TimeSpan s_patience = TimeSpan.FromSeconds(5 * WaitScale);

    /// <summary>How much longer than the limits waits may take: <c>CIS_WAIT_SCALE</c>, at least 1.</summary>
    private static double WaitScale =>
        double.TryParse(Environment.GetEnvironmentVariable("CIS_WAIT_SCALE"), NumberStyles.Float, CultureInfo.InvariantCulture, out var scale) && scale >= 1 ? scale : 1;

    /// <summary>How long a step that stands for a user's hand waits for the app to have had what came before.</summary>
    private static readonly TimeSpan s_handTime = TimeSpan.FromMilliseconds(150);

    private const string Title = "Cis window tests";
    // The title of a window that draws its own frame: the tests' window's (sway floats both), with more after it.
    private const string FramedTitle = Title + ": frame";
    private const uint BTN_LEFT = 0x110, BTN_RIGHT = 0x111;
    // Linux event codes of the keys pressed.
    private const uint KEY_A = 30, KEY_LEFTSHIFT = 42, KEY_LEFTCTRL = 29, KEY_BACKSPACE = 14;

    // The pointer shapes the views and their frames ask for.
    private static readonly WpCursorShapeDeviceV1.Shape[] s_shapes =
    [
        WpCursorShapeDeviceV1.Shape.Default, WpCursorShapeDeviceV1.Shape.Text, WpCursorShapeDeviceV1.Shape.Pointer,
        WpCursorShapeDeviceV1.Shape.EwResize, WpCursorShapeDeviceV1.Shape.NsResize, WpCursorShapeDeviceV1.Shape.NwseResize, WpCursorShapeDeviceV1.Shape.NeswResize,
    ];

    private static readonly Color s_background = Color.FromRgba(40, 120, 200, 255);
    private static readonly Color s_red = Color.FromRgba(200, 30, 30, 255);

    private readonly List<string> _failures = [];
    private readonly List<string> _notChecked = [];
    private readonly List<PointerEvent> _pointers = [];
    private readonly List<KeyEvent> _keys = [];
    private readonly List<ScrollEvent> _scrolls = [];
    private readonly List<bool> _focusChanges = [];
    private readonly List<WindowPlacement> _placements = [];
    private readonly DrawingContext _context = new();
    private readonly TextRecorder _text = new();
    private IPlatform? _platform;
    private LinuxView? _view;
    private TaskCompletionSource? _frame;
    private int _frames;
    private bool _focused;
    private bool _closed;
    private bool _mayClose;
    private int _closeRequests;
    private volatile string _step = "starting";
    private long _progress = Stopwatch.GetTimestamp();

    /// <summary>The step the script is at, for a failure of the backend's to name.</summary>
    public string CurrentStep => _step;

    public void OnLaunched(IPlatform platform)
    {
        _platform = platform;
        _view = (LinuxView)platform.CreateView(new ViewOptions { Title = Title, Size = new Size(400, 300) }, this);
        _ = RunAsync();
    }

    private async Task RunAsync()
    {
        try
        {
            await Script();
            if (!_closed)
            {
                Fail("the script ended with the view still open");
                _view?.Dispose();
            }
        }
        catch (Exception ex)
        {
            Fail(ex.ToString());
            _view?.Dispose();
        }
    }

    private async Task Script()
    {
        var view = _view!;
        Step("first frames");
        await Frames(3);
        Check(view.Statistics.Renderer is "Software" or "OpenGL", $"the window draws with a renderer of Linux's: {view.Statistics.Renderer}");
        Console.WriteLine($"renderer: {view.Statistics.Renderer}");
        Check(view.Metrics.Size == new Size(400, 300), $"the view opened at the size asked: {view.Metrics.Size}");
        Check(view.Metrics.Scale == 1, $"the view's scale is the output's, 1: {view.Metrics.Scale}");
        Check(view.Screen is { Id: "HEADLESS-1", Scale: 1 } screen && screen.Bounds.Size == new Size(1280, 800) && _platform!.Screens.Contains(screen),
            $"the view is on sway's one output, one of the platform's screens: {view.Screen}");
        Check(!view.IsHidden && view.Placement is { IsFullScreen: false }, $"the view is shown, not full screen: {view.Placement}");

        await Capture(view, 400, 300, 1);
        await Keyboard(view);
        await InputMethod(view);
        await Pointer(view);
        await Automation(view);
        await Clipboard();
        await PrimarySelection();
        await DragAndDrop(view);
        await Resizing(view);
        await WindowTraits(view);
        await OutputScale(view);
        await OwnFrame();
        await OwnedWindows();
        await Popups();
        await Media();
        await Closing(view);
    }

    // ---- frames ----------------------------------------------------------------------------------------------

    private async Task Capture(LinuxView view, int width, int height, float scale)
    {
        Step($"capture at {width}×{height}");
        await Frames(1);
        var frame = await view.CaptureAsync();
        Check(frame.PixelWidth == width && frame.PixelHeight == height && frame.Scale == scale,
            $"the captured frame is {width}×{height} at {scale}: {frame.PixelWidth}×{frame.PixelHeight} at {frame.Scale}, the view {view.Metrics.Size} at {view.Metrics.Scale}");
        if (frame.PixelWidth < 100 || frame.PixelHeight < 100) return;
        CheckPixel(frame, frame.PixelWidth / 2, frame.PixelHeight / 2, s_background, "the middle");
        CheckPixel(frame, (int)(40 * scale), (int)(40 * scale), s_red, "the red square");
    }

    private void CheckPixel(CapturedFrame frame, int x, int y, Color expected, string where)
    {
        var at = ((y * frame.PixelWidth) + x) * 4;
        var (b, g, r) = (frame.Pixels[at], frame.Pixels[at + 1], frame.Pixels[at + 2]);
        var rgba = expected.ToRgba32();
        var (er, eg, eb) = ((byte)(rgba >> 24), (byte)(rgba >> 16), (byte)(rgba >> 8));
        Check(Math.Abs(r - er) <= 2 && Math.Abs(g - eg) <= 2 && Math.Abs(b - eb) <= 2,
            $"{where} ({x}, {y}) is drawn as {expected}: rgb({r}, {g}, {b})");
    }

    // ---- the keyboard ----------------------------------------------------------------------------------------

    private async Task Keyboard(LinuxView view)
    {
        Step("the keyboard comes");
        await Until(() => _focused);
        Check(_focused, "the window has the keyboard: the compositor gave the new window focus and the seat's virtual keyboard entered it");
        Check(view.Focus == InputFocus.Platform, $"automation sees the compositor's focus: {view.Focus}");
        view.SetTextInput(_text);

        Step("a key");
        _keys.Clear();
        devices.Key(KEY_A, down: true);
        devices.Key(KEY_A, down: false);
        await Until(() => _keys.Count >= 2);
        Check(_keys is [{ Kind: KeyEventKind.Down, Key: Key.A, PhysicalKey: Key.A, Modifiers: KeyModifiers.None, IsRepeat: false }, { Kind: KeyEventKind.Up, Key: Key.A }],
            $"A went down and up: {Describe(_keys)}");
        Check(_text.Committed is ["a"], $"A typed a: {string.Join(", ", _text.Committed)}");

        Step("Shift with a key");
        _keys.Clear();
        _text.Committed.Clear();
        devices.Key(KEY_LEFTSHIFT, down: true);
        devices.Hold(KeyModifiers.Shift);
        devices.Key(KEY_A, down: true);
        devices.Key(KEY_A, down: false);
        devices.Hold(KeyModifiers.None);
        devices.Key(KEY_LEFTSHIFT, down: false);
        await Until(() => _keys.Count >= 4);
        Check(_keys.Any(k => k is { Kind: KeyEventKind.Down, Key: Key.A, Modifiers: KeyModifiers.Shift }), $"A went down with Shift: {Describe(_keys)}");
        Check(_keys.Any(k => k is { Kind: KeyEventKind.Down, Key: Key.ShiftLeft }), $"Shift itself went down: {Describe(_keys)}");
        Check(_text.Committed is ["A"], $"Shift and A typed A: {string.Join(", ", _text.Committed)}");

        Step("Control with a key");
        _keys.Clear();
        _text.Committed.Clear();
        devices.Key(KEY_LEFTCTRL, down: true);
        devices.Hold(KeyModifiers.Control);
        devices.Key(KEY_A, down: true);
        devices.Key(KEY_A, down: false);
        devices.Hold(KeyModifiers.None);
        devices.Key(KEY_LEFTCTRL, down: false);
        await Until(() => _keys.Count >= 4);
        Check(_keys.Any(k => k is { Kind: KeyEventKind.Down, Key: Key.A, Modifiers: KeyModifiers.Control }), $"A went down with Control: {Describe(_keys)}");
        Check(_text.Committed.Count == 0, $"Control and A typed nothing: {string.Join(", ", _text.Committed)}");
        Check(_text.Commands.Any(c => c.Kind == TextCommandKind.SelectAll), $"Control and A is select all for the text client: {string.Join(", ", _text.Commands)}");

        Step("Backspace");
        _text.Commands.Clear();
        devices.Key(KEY_BACKSPACE, down: true);
        devices.Key(KEY_BACKSPACE, down: false);
        await Until(() => _text.Commands.Count > 0);
        Check(_text.Commands is [{ Kind: TextCommandKind.DeleteBackward }], $"Backspace deletes backward: {string.Join(", ", _text.Commands)}");
        Check(_text.Committed.Count == 0, $"Backspace typed nothing: {string.Join(", ", _text.Committed)}");

        Step("a held key repeats");
        _keys.Clear();
        _text.Committed.Clear();
        devices.Key(KEY_A, down: true);
        await Delay(TimeSpan.FromMilliseconds(1200));
        devices.Key(KEY_A, down: false);
        await Until(() => _keys.Any(k => k.Kind == KeyEventKind.Up));
        var repeats = _keys.Count(k => k is { Kind: KeyEventKind.Down, IsRepeat: true });
        Check(repeats >= 2, $"A held for 1.2 s repeated after the compositor's delay: {repeats} repeats");
        Check(_text.Committed.Count == repeats + 1 && _text.Committed.All(t => t == "a"), $"each repeat typed a: {string.Join("", _text.Committed)}");
        var downsAfter = _keys.SkipWhile(k => k.Kind != KeyEventKind.Up).Count(k => k.Kind == KeyEventKind.Down);
        Check(downsAfter == 0, "no repeat after the key went up");
        view.SetTextInput(null);
    }

    // ---- an input method ------------------------------------------------------------------------------------

    private async Task InputMethod(LinuxView view)
    {
        Step("an input method comes");
        using var ime = FakeInputMethod.Create(out var missing);
        if (ime is null)
        {
            NotChecked($"text input with an input method: {missing}");
            return;
        }
        var field = new TextField("hello ");
        var text = new TextInputOptions(TextInputKind.Text, IsMultiline: false, IsReadOnly: false);
        view.SetTextInput(field, text);
        await UntilRead(ime, () => ime.IsActive && ime.Surrounding is not null);
        Check(ime.IsActive, "the text input came on for the editable, and the compositor activated the input method");
        Check(ime is { Surrounding: "hello ", Caret: (6, 6) }, $"the input method read the text and the caret: {Describe(ime)}");
        Check(ime.ContentType == (ZwpTextInputV3.ContentHint.Completion | ZwpTextInputV3.ContentHint.Spellcheck, ZwpTextInputV3.ContentPurpose.Normal),
            $"plain text is normal, with completion and spell checking: {ime.ContentType}");
        Check(ime.Cause == ZwpTextInputV3.ChangeCause.Other, $"the app's text is told as changed by other than the input method: {ime.Cause}");

        Step("composing");
        ime.Send(preedit: "ni", cursorBegin: 2, cursorEnd: 2);
        await UntilRead(ime, () => field.Composition is not null && ime.Cause == ZwpTextInputV3.ChangeCause.InputMethod);
        Check(field is { Text: "hello ni", Composition: { Start: 6, End: 8 } } && field.Selection == TextRange.Caret(8),
            $"the composition is in the text, the caret at its end: {Describe(field)}");
        Check(ime is { Surrounding: "hello ", Caret: (6, 6), Cause: ZwpTextInputV3.ChangeCause.InputMethod },
            $"the input method reads the text without the composition, the caret where it starts: {Describe(ime)}");

        Step("committing");
        ime.Send(commit: "你好");
        await UntilRead(ime, () => field.Composition is null && ime.Surrounding == "hello 你好");
        Check(field is { Text: "hello 你好", Composition: null } && field.Selection == TextRange.Caret(8), $"the commit replaced the composition: {Describe(field)}");
        Check(ime is { Surrounding: "hello 你好", Caret: (12, 12) }, $"the input method reads the committed text, offsets in UTF-8: {Describe(ime)}");

        Step("deleting around the caret");
        ime.Send(commit: "们", deleteBefore: 3);
        await UntilRead(ime, () => ime.Surrounding == "hello 你们");
        Check(field is { Text: "hello 你们" } && field.Selection == TextRange.Caret(8), $"the character before the caret went, the commit took its place: {Describe(field)}");

        Step("composing over a commit");
        ime.Send(preedit: "ma", cursorBegin: 0, cursorEnd: 2);
        await UntilRead(ime, () => field.Composition is not null);
        Check(field is { Text: "hello 你们ma", Composition: { Start: 8, End: 10 } } && field.Selection == new TextRange(8, 10),
            $"the composition's clause is selected: {Describe(field)}");
        ime.Send(commit: "吗", preedit: "");
        await UntilRead(ime, () => field.Composition is null && ime.Surrounding == "hello 你们吗");
        Check(field is { Text: "hello 你们吗", Composition: null } && field.Selection == TextRange.Caret(9), $"the commit replaced the composition: {Describe(field)}");

        Step("a single line gets no line breaks");
        ime.Send(commit: "a\r\nb");
        await UntilRead(ime, () => ime.Surrounding == "hello 你们吗a b");
        Check(field.Text == "hello 你们吗a b", $"the line break became a space: {Describe(field)}");

        Step("the app ends a composition");
        ime.Send(preedit: "x", cursorBegin: 1, cursorEnd: 1);
        await UntilRead(ime, () => field.Composition is not null);
        field.FinishComposition();
        view.NotifyTextInputChanged(TextInputChanges.CompositionEnded | TextInputChanges.Selection);
        await UntilRead(ime, () => ime.Surrounding == "hello 你们吗a bx");
        Check(ime is { Surrounding: "hello 你们吗a bx", Cause: ZwpTextInputV3.ChangeCause.Other },
            $"the input method reads the kept composition as text the app changed: {Describe(ime)}");

        Step("the app's own edit and selection");
        field.Reset("abc", new TextRange(0, 3));
        view.NotifyTextInputChanged(TextInputChanges.Text | TextInputChanges.Selection);
        await UntilRead(ime, () => ime.Surrounding == "abc");
        Check(ime is { Surrounding: "abc", Caret: (3, 0), Cause: ZwpTextInputV3.ChangeCause.Other }, $"the input method reads the new text and its selection: {Describe(ime)}");

        Step("a typed key");
        devices.Key(KEY_A, down: true);
        devices.Key(KEY_A, down: false);
        await UntilRead(ime, () => ime.Surrounding == "a");
        Check(field.Text == "a" && ime is { Surrounding: "a", Caret: (1, 1) }, $"the key typed over the selection, which the input method hears: {Describe(field)}; {Describe(ime)}");

        Step("a password turns it off");
        view.SetTextInput(field, text with { Kind = TextInputKind.Password });
        await UntilRead(ime, () => !ime.IsActive);
        Check(!ime.IsActive, "no input method for a password");

        Step("an email address");
        view.SetTextInput(field, text with { Kind = TextInputKind.Email });
        await UntilRead(ime, () => ime.IsActive && ime.Surrounding is not null);
        Check(ime.IsActive && ime.ContentType == (ZwpTextInputV3.ContentHint.Latin, ZwpTextInputV3.ContentPurpose.Email),
            $"an email address is told as one, in Latin letters: {ime.IsActive}, {ime.ContentType}");

        Step("read-only text turns it off");
        view.SetTextInput(field, text with { IsReadOnly = true });
        await UntilRead(ime, () => !ime.IsActive);
        Check(!ime.IsActive, "no input method for read-only text");

        Step("several lines");
        view.SetTextInput(field, text with { IsMultiline = true });
        await UntilRead(ime, () => ime.IsActive && ime.Surrounding is not null);
        Check((ime.ContentType.Hint & ZwpTextInputV3.ContentHint.Multiline) != 0, $"several lines are told: {ime.ContentType}");
        ime.Send(commit: "\nz");
        await UntilRead(ime, () => ime.Surrounding == "a\nz");
        Check(field.Text == "a\nz", $"several lines keep a line break: {Describe(field)}");

        Step("no editable turns it off");
        view.SetTextInput(null);
        await UntilRead(ime, () => !ime.IsActive);
        Check(!ime.IsActive, "the input method went off with the editable");
    }

    /// <summary>Waits as <see cref="Until"/> does, the input method reading what the compositor sends meanwhile.</summary>
    private Task UntilRead(FakeInputMethod ime, Func<bool> condition) => Until(() =>
    {
        ime.Dispatch();
        return condition();
    });

    private static string Describe(TextField field) => $"\"{field.Text}\" selection {field.Selection.Start}..{field.Selection.End} composition {field.Composition?.Start}..{field.Composition?.End}";

    private static string Describe(FakeInputMethod ime) => $"{(ime.IsActive ? "active" : "inactive")} \"{ime.Surrounding}\" cursor {ime.Caret.Cursor} anchor {ime.Caret.Anchor} cause {ime.Cause}";

    private static string Describe(List<KeyEvent> keys) => string.Join(", ", keys.Select(k => $"{k.Kind} {k.Key}/{k.PhysicalKey} {k.Modifiers}{(k.IsRepeat ? " repeat" : "")}"));

    // ---- the pointer -----------------------------------------------------------------------------------------

    private async Task Pointer(LinuxView view)
    {
        // The pointer starts at the output's corner, outside the floating window, so it comes in only once the
        // window covers the output. Full screen, the window's corner is the output's: the virtual pointer's
        // positions are the window's.
        devices.MoveTo(0, 0, 1, 1);
        await Frames(2);
        _pointers.Clear();
        Step("full screen");
        Check(view.TrySetFullScreen(true), "the window goes full screen");
        await Until(() => view.Placement is { IsFullScreen: true } && view.Metrics.Size.Width > 400);
        Check(view.Placement is { IsFullScreen: true }, $"the compositor made the window full screen: {view.Placement}");
        Check(_placements.Any(p => p.IsFullScreen), "the handler heard the window went full screen");
        var size = view.Metrics.Size;
        var (width, height) = ((uint)size.Width, (uint)size.Height);

        Step("the pointer moves in");
        devices.MoveTo(100, 120, width, height);
        await Until(() => _pointers.Any(p => p is { Kind: PointerEventKind.Move } && p.Position == new Point(100, 120)));
        Check(_pointers.FirstOrDefault().Kind == PointerEventKind.Enter, $"the pointer entered first: {Describe(_pointers)}");
        Check(_pointers.Any(p => p is { Kind: PointerEventKind.Move } && p.Position == new Point(100, 120)), $"the pointer moved to (100, 120): {Describe(_pointers)}");

        Step("presses in a row");
        _pointers.Clear();
        for (var i = 0; i < 3; i++)
        {
            devices.Button(BTN_LEFT, down: true);
            devices.Button(BTN_LEFT, down: false);
        }
        await Until(() => _pointers.Count(p => p.Kind == PointerEventKind.Up) >= 3);
        var counts = _pointers.Where(p => p.Kind == PointerEventKind.Down).Select(p => p.ClickCount).ToArray();
        Check(counts is [1, 2, 3], $"three presses in a row count 1, 2, 3: {string.Join(", ", counts)}");
        Check(_pointers.All(p => p.Kind is not (PointerEventKind.Down or PointerEventKind.Up) || p.ChangedButton == PointerButtons.Primary),
            $"the presses are the primary button's: {Describe(_pointers)}");

        Step("the secondary button");
        _pointers.Clear();
        devices.MoveTo(300, 200, width, height);
        devices.Button(BTN_RIGHT, down: true);
        devices.Button(BTN_RIGHT, down: false);
        await Until(() => _pointers.Any(p => p.Kind == PointerEventKind.Up));
        Check(_pointers.Any(p => p is { Kind: PointerEventKind.Down, ChangedButton: PointerButtons.Secondary, ClickCount: 1 } && p.Position == new Point(300, 200)),
            $"the secondary button pressed once at (300, 200): {Describe(_pointers)}");

        Step("a wheel");
        _scrolls.Clear();
        devices.Wheel(1);
        devices.Wheel(-2);
        await Until(() => _scrolls.Count >= 2);
        Check(_scrolls is [{ Unit: ScrollUnit.Line, Phase: GesturePhase.None }, { Unit: ScrollUnit.Line }] && _scrolls[0].Delta.Y == 3 && _scrolls[1].Delta.Y == -6,
            $"a notch toward the user scrolls 3 lines toward the end, two away 6 lines back: {DescribeScrolls()}");
        Check(_scrolls.All(s => s.Position == new Point(300, 200)), $"the scrolls are where the pointer is: {DescribeScrolls()}");

        Step("a touchpad");
        _scrolls.Clear();
        // Still for a moment before lifting: nothing is thrown on after.
        devices.FingerScroll([10, 5], interval: 10, lift: 200);
        await Until(() => _scrolls.Any(s => s.Phase == GesturePhase.Ended));
        Check(_scrolls is [{ Phase: GesturePhase.Began, Unit: ScrollUnit.Logical }, { Phase: GesturePhase.Changed }, { Phase: GesturePhase.Ended }]
            && _scrolls[0].Delta.Y == 10 && _scrolls[1].Delta.Y == 5 && _scrolls.All(s => !s.IsMomentum) && !view.HasMomentum,
            $"fingers scroll by what they moved, as a gesture that ends as they lift: {DescribeScrolls()}");

        Step("a touchpad's momentum");
        _scrolls.Clear();
        // 20 every 10 ms, lifted while moving: thrown on at 2000 a second, coasting about 2000 × τ (0.25 s).
        double[] flick = [.. Enumerable.Repeat(20.0, 12)];
        devices.FingerScroll(flick, interval: 10, lift: 5);
        await Until(() => _scrolls.Any(s => s is { IsMomentum: true, Phase: GesturePhase.Ended }));
        var gesture = _scrolls.TakeWhile(s => !s.IsMomentum).ToList();
        var momentum = _scrolls.Skip(gesture.Count).ToList();
        Check(gesture is [{ Phase: GesturePhase.Began }, .., { Phase: GesturePhase.Ended }] && gesture.Sum(s => s.Delta.Y) == 240,
            $"the fingers' own gesture comes first, ending as they lift: {DescribeScrolls()}");
        Check(momentum is [{ Phase: GesturePhase.Began }, .., { Phase: GesturePhase.Ended }] && momentum.All(s => s.IsMomentum && s.Unit == ScrollUnit.Logical)
            && momentum.Skip(1).SkipLast(1).All(s => s.Phase == GesturePhase.Changed) && momentum.All(s => s.Position == gesture[^1].Position),
            $"the momentum follows as a gesture of its own where the fingers lifted: {DescribeScrolls()}");
        var thrown = momentum.Sum(s => s.Delta.Y);
        // The speed thrown at is measured from the events' times, which a busy machine puts a little off 10 ms either
        // way (500.3 seen once), so the distance is held to a tenth of the nominal on both sides.
        Check(thrown is > 450 and < 550 && momentum.All(s => s.Delta.Y >= 0 && s.Delta.X == 0) && !view.HasMomentum,
            $"it coasts on about {2000 * KineticScroll.TimeConstant} the way the fingers went, then stops: {thrown}");

        Step("a press stops the momentum");
        _scrolls.Clear();
        _pointers.Clear();
        devices.FingerScroll(flick, interval: 10, lift: 5);
        await Until(() => _scrolls.Any(s => s is { IsMomentum: true, Phase: GesturePhase.Changed }));
        devices.Button(BTN_LEFT, down: true);
        devices.Button(BTN_LEFT, down: false);
        await Until(() => _pointers.Any(p => p.Kind == PointerEventKind.Up));
        Check(!view.HasMomentum, "the press stopped the momentum");
        momentum = [.. _scrolls.Where(s => s.IsMomentum)];
        Check(momentum is [.., { Phase: GesturePhase.Ended }] && momentum.Count(s => s.Phase == GesturePhase.Ended) == 1 && momentum.Sum(s => s.Delta.Y) < 450,
            $"it ended where it was, short of where it would have coasted: {DescribeScrolls()}");

        Step("a new scroll stops the momentum");
        _scrolls.Clear();
        devices.FingerScroll(flick, interval: 10, lift: 5);
        await Until(() => _scrolls.Any(s => s is { IsMomentum: true, Phase: GesturePhase.Changed }));
        devices.FingerScroll([10], interval: 10, lift: 200);
        await Until(() => _scrolls.Count(s => s is { IsMomentum: false, Phase: GesturePhase.Ended }) == 2);
        var stopped = _scrolls.FindIndex(s => s is { IsMomentum: true, Phase: GesturePhase.Ended });
        var next = _scrolls.FindLastIndex(s => s is { IsMomentum: false, Phase: GesturePhase.Began });
        Check(stopped >= 0 && stopped < next && !_scrolls.Skip(next).Any(s => s.IsMomentum) && !view.HasMomentum,
            $"the momentum ends before the new scroll begins, and none follows the still one: {DescribeScrolls()}");

        Step("the pointer shape");
        view.SetCursor(PointerCursor.Text);
        Check(view.Cursor == PointerCursor.Text, "the view shows the text cursor");
        // Each shape, one made of an image and none at all, over the window: the compositor takes them (a request it
        // doesn't would end the connection).
        foreach (var cursor in PointerCursor.Shapes) view.SetCursor(cursor);
        view.SetCursor(PointerCursor.FromImage(new Bitmap(16, 12, new byte[16 * 12 * 4]), new Point(3, 4)));
        await Frames(1);
        view.SetCursor(PointerCursor.Hidden);
        await Frames(1);
        view.SetCursor(PointerCursor.Arrow);

        await PointerLockSteps(view, width, height);

        Step("the pointer theme");
        // What a compositor without cursor-shape-v1 is shown: every shape has an image, at each scale (the library's
        // own few cursors where no theme is installed).
        var theme = ((LinuxPlatform)_platform!).Wayland.CursorTheme;
        foreach (var shape in s_shapes)
        {
            foreach (var scale in (int[])[1, 2])
            {
                var found = theme.TryGet(shape, scale, out var image);
                Check(found && image.Buffer != 0 && image.Width > 0 && image.Height > 0 && image.HotspotX <= image.Width && image.HotspotY <= image.Height,
                    $"the theme has the {shape} pointer at scale {scale}: {(found ? image.ToString() : "none")}");
            }
        }

        Step("out of full screen");
        Check(view.TrySetFullScreen(false), "the window leaves full screen");
        await Until(() => view.Placement is { IsFullScreen: false });
        Check(view.Placement is { IsFullScreen: false }, $"the compositor took the window out of full screen: {view.Placement}");
        await Until(() => view.Metrics.Size == new Size(400, 300));
        Check(view.Metrics.Size == new Size(400, 300), $"the window has its size again: {view.Metrics.Size}");
    }

    private static string Describe(List<PointerEvent> pointers) =>
        string.Join(", ", pointers.Select(p => $"{p.Kind} {p.ChangedButton} ({p.Position.X}, {p.Position.Y}) ×{p.ClickCount}"));

    private string DescribeScrolls() => string.Join(", ", _scrolls.Select(s => $"{(s.IsMomentum ? "momentum " : "")}{s.Phase} {s.Unit} ({s.Delta.X}, {s.Delta.Y}) at ({s.Position.X}, {s.Position.Y})"));

    // ---- automation ------------------------------------------------------------------------------------------

    private async Task Automation(LinuxView view)
    {
        Step("automation's input");
        view.SetTextInput(_text);
        _text.Committed.Clear();
        _keys.Clear();
        Check(view.Focus == InputFocus.Platform, $"the view has the compositor's keyboard: {view.Focus}");
        Check(view.SendKey(KeyEventKind.Down, Key.A, KeyModifiers.Shift), "automation's Shift+A is used");
        _ = view.SendKey(KeyEventKind.Up, Key.A, KeyModifiers.Shift);
        Check(_text.Committed is ["A"], $"automation's Shift+A typed A through the keymap: {string.Join(", ", _text.Committed)}");
        Check(_keys is [{ Kind: KeyEventKind.Down, Key: Key.A, PhysicalKey: Key.A, Modifiers: KeyModifiers.Shift }, { Kind: KeyEventKind.Up }],
            $"automation's keys reached the handler: {Describe(_keys)}");
        view.SendText("é");
        Check(_text.Committed is ["A", "é"], $"automation's text was committed: {string.Join(", ", _text.Committed)}");
        _pointers.Clear();
        view.SendMouse(PointerEventKind.Down, new Point(50, 60), PointerButtons.Primary, KeyModifiers.None, 1);
        view.SendMouse(PointerEventKind.Up, new Point(50, 60), PointerButtons.Primary, KeyModifiers.None, 1);
        Check(_pointers.Any(p => p is { Kind: PointerEventKind.Down, ChangedButton: PointerButtons.Primary } && p.Position == new Point(50, 60)),
            $"automation's press reached the handler: {Describe(_pointers)}");
        view.SetTextInput(null);
        await Frames(1);
    }

    // ---- the clipboard ---------------------------------------------------------------------------------------

    private async Task Clipboard()
    {
        var clipboard = _platform!.Clipboard;
        Step("copying for another client");
        clipboard.SetText("copied by Cis ✓");
        Check(await clipboard.GetTextAsync() == "copied by Cis ✓", "the app reads its own copy back");
        Check(clipboard.Formats == ClipboardFormats.Text, $"the clipboard holds text: {clipboard.Formats}");
        var (pasted, pasteError) = await RunTool("wl-paste", "--no-newline");
        if (pasteError is not null)
        {
            NotChecked($"another client pasting the app's copy: {pasteError}");
        }
        else
        {
            Check(pasted == "copied by Cis ✓", $"wl-paste pasted the app's copy: \"{pasted}\"");
        }

        Step("pasting another client's copy");
        var (_, copyError) = await RunTool("wl-copy", "from another client ✓");
        if (copyError is not null)
        {
            NotChecked($"pasting another client's copy: {copyError}");
            return;
        }
        // The app's own copy is text too: wait for the compositor to have replaced it, as wl-copy may set its copy
        // after it returned.
        await Until(() => clipboard is WaylandClipboard { HoldsOwnCopy: false } && clipboard.Formats.HasFlag(ClipboardFormats.Text));
        var text = await clipboard.GetTextAsync();
        Check(text == "from another client ✓", $"the app read wl-copy's copy: \"{text}\"");
        // wl-copy stays until its copy is replaced; the app can't replace it now (no input since, the compositor would
        // take the app's request as older than wl-copy's), so wl-copy clears it.
        _ = await RunTool("wl-copy", "--clear");
    }

    /// <summary>Runs a tool, the UI thread dispatching meanwhile (the app answers it): its output, or why it couldn't run.</summary>
    private static async Task<(string Output, string? Error)> RunTool(string tool, params string[] arguments)
    {
        try
        {
            var start = new ProcessStartInfo(tool) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            foreach (var argument in arguments) start.ArgumentList.Add(argument);
            using var process = Process.Start(start)!;
            var output = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEndAsync();
            using var timeout = new CancellationTokenSource(s_patience);
            await process.WaitForExitAsync(timeout.Token);
            return process.ExitCode == 0 ? (await output, null) : ("", $"{tool} exited with {process.ExitCode}: {(await error).Trim()}");
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or OperationCanceledException)
        {
            return ("", $"{tool} couldn't run: {ex.Message}");
        }
    }

    // ---- sizes and scale -------------------------------------------------------------------------------------

    private async Task Resizing(LinuxView view)
    {
        Step("resizing");
        Check(view.TryResize(new Size(500, 350)), "the window resizes");
        Check(view.Metrics.Size == new Size(500, 350), $"the window has the new size at once: {view.Metrics.Size}");
        await Capture(view, 500, 350, 1);
        Check(view.TrySetMinSize(new Size(450, 320)) && view.TryResize(new Size(200, 200)) && view.Metrics.Size == new Size(450, 320),
            $"a size under the minimum is kept to it: {view.Metrics.Size}");
        Check(view.TrySetMinSize(Size.Zero) && view.TryResize(new Size(400, 300)), "the window goes back to its size");
    }

    private async Task OutputScale(LinuxView view)
    {
        Step("the output's scale changes");
        if (Environment.GetEnvironmentVariable("SWAYSOCK") is null)
        {
            NotChecked("the output's scale changing: no SWAYSOCK to ask sway");
            return;
        }
        var (_, error) = await RunTool("swaymsg", "output * scale 1.5");
        if (error is not null)
        {
            NotChecked($"the output's scale changing: {error}");
            return;
        }
        try
        {
            await Until(() => view.Metrics.Scale == 1.5f);
            Check(view.Metrics.Scale == 1.5f, $"the view's scale follows the output's, 1.5 (fractional): {view.Metrics.Scale}");
            Check(view.Metrics.Size == new Size(400, 300), $"the logical size stays: {view.Metrics.Size}");
            await Capture(view, 600, 450, 1.5f);
        }
        finally
        {
            // Sway keeps the scale after the tests; the next run starts from 1.
            _ = await RunTool("swaymsg", "output * scale 1");
        }
        await Until(() => view.Metrics.Scale == 1);
        Check(view.Metrics.Scale == 1, $"the view's scale is 1 again: {view.Metrics.Scale}");
    }

    // ---- a window's own frame ---------------------------------------------------------------------------------

    private async Task OwnFrame()
    {
        Step("a window's own frame");
        if (Environment.GetEnvironmentVariable("SWAYSOCK") is null)
        {
            NotChecked("a window's own frame: no SWAYSOCK to ask sway where the window is");
            return;
        }
        var framed = new FramedWindow();
        var view = (LinuxView)_platform!.CreateView(new ViewOptions { Title = FramedTitle, Size = new Size(300, 200), TitleBar = TitleBarStyle.Overlay }, framed);
        framed.View = view;
        try
        {
            // An overlaid title bar asks the compositor for no frame: its title bar would be one.
            Check(view.HandlerDrawsTitleBar && view.HandlerDrawsWindowButtons, "the handler draws the overlaid title bar's buttons");
            Check(view.Metrics.SafeArea.Top == LinuxView.TitleBarHeight, $"the title bar's strip is the top of the safe area: {view.Metrics.SafeArea}");
            await Until(() => framed.Visible && framed.Frames > 0);

            // Clear of the tests' window, which sway put in the middle of the output.
            _ = await RunTool("swaymsg", $"[title=\"{FramedTitle}\"] move position 20 20");
            var at = await SwayRect(FramedTitle, r => r.X == 20 && r.Y == 20);
            Check(at is { X: 20, Y: 20 }, $"sway put the window at (20, 20): {at}");
            if (at is not { } start) return;

            // The corners are cut round: what is behind the window (sway's background, or the tests' own window) shows
            // in them, under its shadow, instead of its colors.
            Check(view.IsRounded, "a floating window that draws its own frame has rounded corners");
            var strip = (Func<Color, bool>)(seen => Near(seen, FramedWindow.Strip));
            var content = (Func<Color, bool>)(seen => Near(seen, FramedWindow.Content));
            var behind = (Func<Color, bool>)(seen => !strip(seen) && !content(seen));
            await OnScreen("the window's rounded corners",
            [
                (21, 21, behind, "the top left corner", "what is behind it"), (318, 21, behind, "the top right corner", "what is behind it"),
                (21, 218, behind, "the bottom left corner", "what is behind it"), (318, 218, behind, "the bottom right corner", "what is behind it"),
                (26, 26, strip, "inside the top left corner", "the strip"), (313, 213, content, "inside the bottom right corner", "the content"),
                (170, 20, strip, "the top edge", "the strip"), (20, 120, content, "the left edge", "the content"),
            ]);

            Step("moving the window by its title bar");
            framed.Pointers.Clear();
            Point(start.X + 60, start.Y + 12);
            await Frames(1);
            // Sway takes a request to move or resize only while the press it answers is the latest button event it
            // had, so each step waits for the app to have had the last: a user's hand is slower than these.
            devices.Button(BTN_LEFT, down: true);
            await Delay(s_handTime);
            // The window moves once the pointer goes past the drag threshold, from there on.
            Point(start.X + 64, start.Y + 14);
            await Delay(s_handTime);
            Point(start.X + 100, start.Y + 52);
            Point(start.X + 140, start.Y + 92);
            var moved = await SwayRect(FramedTitle, r => r.X > start.X + 30 && r.Y > start.Y + 30);
            devices.Button(BTN_LEFT, down: false);
            Check(moved is { } m && m.X > start.X + 30 && m.Y > start.Y + 30 && m.Size == start.Size,
                $"the window moved with the pointer: from {start} to {moved}");
            Check(!framed.Pointers.Any(p => p.Kind is PointerEventKind.Down or PointerEventKind.Up),
                $"the press on the title bar didn't reach the content: {Describe(framed.Pointers)}");
            if (moved is not { } after) return;

            Step("resizing the window by its edge");
            framed.Pointers.Clear();
            var edge = new Point(after.Right - 2, after.Y + 100);
            Point(edge.X, edge.Y);
            await Frames(1);
            devices.Button(BTN_LEFT, down: true);
            await Delay(s_handTime);
            Point(edge.X + 30, edge.Y);
            await Until(() => view.Metrics.Size.Width >= 320);
            var first = view.Metrics.Size;
            Point(edge.X + 60, edge.Y);
            await Until(() => view.Metrics.Size.Width >= 350);
            var resized = await SwayRect(FramedTitle, r => r.Width >= 350);
            devices.Button(BTN_LEFT, down: false);
            Check(view.Metrics.Size is { Width: >= 350, Height: 200 }, $"the window grew rightward with the pointer: {first}, then {view.Metrics.Size} (sway: {resized})");
            Check(!framed.Pointers.Any(p => p.Kind is PointerEventKind.Down or PointerEventKind.Up),
                $"the press on the edge didn't reach the content: {Describe(framed.Pointers)}");

            Step("a press on the content");
            framed.Pointers.Clear();
            Point(after.X + 150, after.Y + 120);
            devices.Button(BTN_LEFT, down: true);
            devices.Button(BTN_LEFT, down: false);
            await Until(() => framed.Pointers.Any(p => p.Kind == PointerEventKind.Up));
            Check(framed.Pointers.Any(p => p is { Kind: PointerEventKind.Down, ChangedButton: PointerButtons.Primary }) && framed.Pointers.Any(p => p.Kind == PointerEventKind.Up),
                $"a press inside the window reached the content: {Describe(framed.Pointers)}");
            var still = await SwayRect(FramedTitle, _ => true);
            Check(still is { } s && s.X == after.X && s.Y == after.Y, $"the window stayed where it was: {still}");
        }
        finally
        {
            view.Dispose();
            devices.MoveTo(0, 0, 1, 1);
        }

        // In the output's layout (the one output's, 1280×800).
        void Point(float x, float y) => devices.MoveTo((uint)x, (uint)y, 1280, 800);
    }

    /// <summary>
    /// Where sway shows the window titled <paramref name="title"/> in the output's layout, once <paramref name="until"/>
    /// holds of it (or the patience runs out: as it was then); null where sway can't say.
    /// </summary>
    private async Task<Rect?> SwayRect(string title, Func<Rect, bool> until)
    {
        var deadline = Stopwatch.GetTimestamp() + (long)(s_patience.TotalSeconds * Stopwatch.Frequency);
        Rect? rect = null;
        while (true)
        {
            Volatile.Write(ref _progress, Stopwatch.GetTimestamp());
            var (output, error) = await RunTool("swaymsg", "-r", "-t", "get_tree");
            if (error is not null) return null;
            using (var tree = JsonDocument.Parse(output)) rect = Find(tree.RootElement);
            if (rect is { } found && until(found) || Stopwatch.GetTimestamp() > deadline) return rect;
            await Delay(TimeSpan.FromMilliseconds(50));
        }

        Rect? Find(JsonElement node)
        {
            if (node.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String && name.GetString() == title
                && node.TryGetProperty("rect", out var r))
            {
                return new Rect(r.GetProperty("x").GetSingle(), r.GetProperty("y").GetSingle(), r.GetProperty("width").GetSingle(), r.GetProperty("height").GetSingle());
            }
            foreach (var children in new[] { "nodes", "floating_nodes" })
            {
                if (!node.TryGetProperty(children, out var list)) continue;
                foreach (var child in list.EnumerateArray())
                {
                    if (Find(child) is { } found) return found;
                }
            }
            return null;
        }
    }

    // ---- closing ---------------------------------------------------------------------------------------------

    private async Task Closing(LinuxView view)
    {
        Step("the compositor asks to close");
        if (Environment.GetEnvironmentVariable("SWAYSOCK") is null)
        {
            NotChecked("closing as the compositor asks: no SWAYSOCK to ask sway");
            view.Dispose();
            return;
        }
        _mayClose = false;
        _ = await RunTool("swaymsg", $"[title=\"{Title}\"] kill");
        await Until(() => _closeRequests > 0);
        Check(_closeRequests == 1 && !_closed, $"the handler was asked once and kept the window open: {_closeRequests} asks");
        _mayClose = true;
        _ = await RunTool("swaymsg", $"[title=\"{Title}\"] kill");
        await Until(() => _closed);
        Check(_closed, "the window closed when the handler let it");
    }

    // ---- the handler -----------------------------------------------------------------------------------------

    public Rect? OnFrame(Scene target, in FrameTiming timing)
    {
        Volatile.Write(ref _progress, Stopwatch.GetTimestamp());
        _frames++;
        var size = _view!.Metrics.Size;
        _context.FillRectangle(new Rect(0, 0, size.Width, size.Height), s_background);
        _context.FillRectangle(new Rect(20, 20, 40, 40), s_red);
        _context.FinishScene(target, Colors.White);
        var frame = _frame;
        _frame = null;
        frame?.SetResult();
        return null;
    }

    public void OnPointer(in PointerEvent e)
    {
        _pointers.Add(e);
        _onPointer?.Invoke(e);
    }

    public void OnPointerMotion(in PointerMotion motion) => _motions.Add(motion);

    public void OnPointerLockEnded() => _lockEnds++;

    public void OnScroll(in ScrollEvent e) => _scrolls.Add(e);

    public bool OnKey(in KeyEvent e)
    {
        _keys.Add(e);
        return false;
    }

    public void OnFocusChanged(bool focused)
    {
        _focused = focused;
        _focusChanges.Add(focused);
    }

    public void OnPlacementChanged(in WindowPlacement placement) => _placements.Add(placement);

    public void OnPopupPlaced(Rect? bounds)
    {
    }

    public bool OnCloseRequested()
    {
        _closeRequests++;
        return _mayClose;
    }

    public void OnClosed()
    {
        _closed = true;
        _frame?.TrySetResult();
    }

    public void OnMetricsChanged(in ViewMetrics metrics) => Volatile.Write(ref _progress, Stopwatch.GetTimestamp());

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

    public WindowRegion HitTestWindow(Point position) => WindowRegion.Content;

    public void OnGesture(in GestureEvent e)
    {
    }

    public DropEffects OnDrag(in DragEvent e)
    {
        _drags.Add(e);
        return _dropAnswer;
    }

    public bool OnEditCommand(EditCommand command, bool perform) => false;

    public void OnVisibilityChanged(bool visible)
    {
    }

    public IAccessibilityTree? Accessibility => null;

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

    public void OnUnhandledException(Exception exception) => Fail($"the app failed: {exception}");

    public void OnNotificationResponse(NotificationResponse response)
    {
    }

    public void OnNotificationDismissed(string notificationId)
    {
    }

    public void OnOpenFiles(IReadOnlyList<PickedFile> files)
    {
    }

    public void OnOpenUrls(IReadOnlyList<Uri> urls)
    {
    }

    public void OnSecondInstance(SecondInstance instance)
    {
    }

    public void OnSystemEvent(SystemEvent e)
    {
    }

    // ---- the script's own ------------------------------------------------------------------------------------

    private void Step(string name)
    {
        _step = name;
        Volatile.Write(ref _progress, Stopwatch.GetTimestamp());
        Console.WriteLine($"step: {name}");
    }

    /// <summary>Completes after <paramref name="count"/> more frames were produced.</summary>
    private async Task Frames(int count)
    {
        for (var i = 0; i < count && !_closed; i++)
        {
            _frame = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _view!.RequestFrame();
            await _frame.Task;
        }
    }

    /// <summary>Completes once <paramref name="condition"/> holds, checked every few milliseconds, or after <see cref="s_patience"/>.</summary>
    private async Task Until(Func<bool> condition)
    {
        var waited = Stopwatch.StartNew();
        while (!condition() && waited.Elapsed < s_patience) await Delay(TimeSpan.FromMilliseconds(10));
        Volatile.Write(ref _progress, Stopwatch.GetTimestamp());
    }

    /// <summary>Completes after <paramref name="time"/>, on the UI thread, the event loop going on meanwhile.</summary>
    private Task Delay(TimeSpan time)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _platform!.Dispatcher.PostDelayed(time, () => done.SetResult());
        return done.Task;
    }

    private void Check(bool condition, string what, [CallerLineNumber] int line = 0)
    {
        if (!condition) Fail($"{what} (line {line})");
    }

    private void NotChecked(string what)
    {
        lock (_failures) _notChecked.Add($"{_step}: {what}");
    }

    private void Fail(string what)
    {
        lock (_failures) _failures.Add($"{_step}: {what}");
    }

    /// <summary>Ends the process when the script stopped making progress: called every second off the UI thread.</summary>
    public void CheckProgress()
    {
        if (Stopwatch.GetElapsedTime(Volatile.Read(ref _progress)) <= StallLimit) return;
        Console.Error.WriteLine($"window tests: stalled at \"{_step}\" for {StallLimit.TotalSeconds:F0} s");
        Environment.Exit(3);
    }

    /// <summary>Prints what was checked and returns the exit code: 0 when every check made passed, 1 when one failed.</summary>
    public int Report()
    {
        lock (_failures)
        {
            foreach (var notChecked in _notChecked) Console.WriteLine($"NOT CHECKED: {notChecked}");
            foreach (var failure in _failures) Console.Error.WriteLine($"FAILED: {failure}");
            Console.WriteLine(_failures.Count == 0 ? $"window tests: passed ({_frames} frames)" : $"window tests: {_failures.Count} failed");
            return _failures.Count == 0 ? 0 : 1;
        }
    }
}
