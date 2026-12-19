using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using Cis.Graphics;
using Cis.Platform;
using Cis.Platform.Headless;
using Cis.Reactive;

namespace Cis.UI.Tests;

/// <summary>
/// Random use of a window: trees of every control built, moved, removed and disposed while they hold focus, pointer
/// captures, hover or a composition; pointer, scroll, key and text input; signals the elements bind changed; theme,
/// size, scale, focus and visibility changed; the content swapped and the window closed, also from a click handler.
/// Every frame is checked (damage, scene lifetime, accessibility notices), and once the run ends nothing it removed is
/// kept alive and the signals it bound have no observers left.
/// </summary>
/// <remarks>
/// A run is a seed and a number of steps, so a failure is replayed exactly: it reports the seed, the step, the
/// operation and the operations before it. <c>CIS_FUZZ_SEED</c> runs only that seed, <c>CIS_FUZZ_SEEDS</c> runs seeds
/// 1 to that many instead of the fixed list, and <c>CIS_FUZZ_STEPS</c> sets the steps a run takes. A failure lists the
/// last 60 lines of the run's log; <c>CIS_FUZZ_LOG</c> sets how many, or <c>all</c> keeps the whole run, to follow an
/// element from where it was made.
/// </remarks>
public class FuzzTests
{
    private const int DefaultSteps = 400;

    public static TheoryData<int> Seeds()
    {
        var data = new TheoryData<int>();
        if (int.TryParse(Environment.GetEnvironmentVariable("CIS_FUZZ_SEED"), out var seed))
        {
            data.Add(seed);
        }
        else if (int.TryParse(Environment.GetEnvironmentVariable("CIS_FUZZ_SEEDS"), out var count))
        {
            for (var i = 1; i <= count; i++) data.Add(i);
        }
        else
        {
            foreach (var s in new[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12 }) data.Add(s);
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(Seeds))]
    public void Random_use_keeps_every_frame_right_and_leaves_nothing_behind(int seed)
    {
        var steps = int.TryParse(Environment.GetEnvironmentVariable("CIS_FUZZ_STEPS"), out var s) ? s : DefaultSteps;
        using var fuzzer = new UIFuzzer(seed);
        var removed = fuzzer.Run(steps);
        CheckCollected(removed, fuzzer, "removed during the run");
        var all = fuzzer.Finish();
        CheckCollected(all, fuzzer, "made during the run, once the run ended");
        fuzzer.CheckSignalsUnobserved();
    }

    /// <summary>
    /// Two windows taking the same random steps, one whose elements keep their measurings for other spaces and one whose
    /// elements measure again each time: every step leaves them laid out alike, so what was kept answered as measuring
    /// again would have.
    /// </summary>
    [Theory]
    [MemberData(nameof(Seeds))]
    public void Random_use_lays_out_as_measuring_again_each_time_would(int seed)
    {
        var steps = int.TryParse(Environment.GetEnvironmentVariable("CIS_FUZZ_STEPS"), out var s) ? s : DefaultSteps;
        using var keeping = new UIFuzzer(seed);
        using var measuring = new UIFuzzer(seed, keepsMeasures: false);
        keeping.Start();
        measuring.Start();
        Assert.Equal(measuring.DescribeLayout(), keeping.DescribeLayout());
        while (keeping.StepsTaken < steps)
        {
            var open = keeping.TakeStep();
            Assert.Equal(open, measuring.TakeStep());
            var expected = measuring.DescribeLayout();
            var actual = keeping.DescribeLayout();
            if (expected != actual)
            {
                Assert.Fail($"Seed {seed}, step {keeping.StepsTaken}: laid out unlike measuring again (replay with CIS_FUZZ_SEED={seed}).\n" +
                    $"Measuring again:\n{expected}\nKeeping:\n{actual}\n{keeping.Recent}");
            }
            if (!open) break;
        }
        keeping.End(steps);
        measuring.End(steps);
    }

    private static void CheckCollected(List<(WeakReference<Element> Element, string Name)> elements, UIFuzzer fuzzer, string which)
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        var alive = elements.Where(e => e.Element.TryGetTarget(out _)).Select(e => e.Name).ToList();
        Assert.True(alive.Count == 0, $"Seed {fuzzer.Seed}: {alive.Count} of {elements.Count} elements {which} are still alive: {string.Join(", ", alive.Take(10))}. {fuzzer.Recent}");
        GC.KeepAlive(fuzzer);
    }
}

/// <summary>The fuzzer's window and what it made; see <see cref="FuzzTests"/>.</summary>
internal sealed class UIFuzzer : IDisposable
{
    private static readonly string[] s_texts = ["", "a", "Hello world", "مرحبا بالعالم", "你好世界", "one two\nthree", "x\ty", "a\u0301b", "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"];
    private static readonly Key[] s_keys =
    [
        Key.Tab, Key.Enter, Key.Space, Key.Escape, Key.Backspace, Key.Delete, Key.ArrowLeft, Key.ArrowRight, Key.ArrowUp,
        Key.ArrowDown, Key.Home, Key.End, Key.PageUp, Key.PageDown, Key.A, Key.C, Key.V, Key.X, Key.Z, Key.F10, Key.ContextMenu, Key.P,
        Key.Digit1, Key.Digit7,
    ];
    private static readonly string[] s_compositions = ["n", "ni", "nih", "你", ""];
    private static readonly float[] s_scales = [1, 1.5f, 2, 3];
    private static readonly double[] s_steps = [0, 0, 0.1, 1, 2.5, 25];
    // With Shift, the moves that extend a selection: by character and line, by word (Option on the Mac, Control
    // elsewhere), and to the ends (Command).
    private static readonly KeyModifiers[] s_modifiers =
    [
        KeyModifiers.None, KeyModifiers.None, KeyModifiers.Shift, KeyModifiers.Meta, KeyModifiers.Meta | KeyModifiers.Shift, KeyModifiers.Alt,
        KeyModifiers.Alt | KeyModifiers.Shift, KeyModifiers.Control, KeyModifiers.Control | KeyModifiers.Shift,
    ];

    private readonly Random _random;
    private readonly UIHarness _ui;
    // Long-lived state the elements bind, as an application's model.
    private readonly Signal<string> _text = new("Hello");
    private readonly Signal<int> _count = new(3);
    private readonly Signal<bool> _flag = new(false);
    private readonly Signal<float> _shade = new(0.5f);
    private readonly Signal<bool> _readOnly = new(false);
    private readonly Signal<double> _level = new(0.5);
    // Which of the radio buttons bound to it is chosen.
    private readonly Signal<int> _choice = new(0);
    // Whether the progress bars sweep: the window doesn't rest while one does, so the frames stop it (see Frames).
    private readonly Signal<bool> _busy = new(false);
    // Elements the fuzzer made and hasn't seen disposed; those out of any tree it may put back.
    private readonly List<Element> _mine = new();
    // Panels inside controls (a toolbar's items) that the fuzzer adds to and removes from, though it didn't make them.
    private readonly List<Panel> _hosts = new();
    private readonly List<(WeakReference<Element> Element, string Name)> _made = new();
    private readonly List<(WeakReference<Element> Element, string Name)> _disposed = new();
    private static readonly object s_placedMark = new();
    // Elements a block placed (NewPresence), which its region holds while the block lives; see Placed.
    private readonly ConditionalWeakTable<Element, object> _placed = new();
    private readonly Queue<string> _log = new();
    // How many lines of the log are kept (CIS_FUZZ_LOG), and how many were let go.
    private readonly int _logLength = LogLength();
    private int _logDropped;
    private int _step;
    // The most observers the signals had at once, to show the check that none are left at the end checks something.
    private int _peakObservers;
    private int _madeCount;
    private Point _pointer;
    private bool _down;
    private bool _cancelClose;

    /// <param name="keepsMeasures">Whether the window's elements keep their measurings for other spaces (<see cref="Window.KeepsMeasures"/>).</param>
    public UIFuzzer(int seed, bool keepsMeasures = true)
    {
        Seed = seed;
        _random = new Random(seed);
        // Half the seeds follow the Mac's key conventions (Command shortcuts, Option by word, the Emacs bindings).
        // The random tree is given random sizes in a small window, so it overflows as it likes: its layout isn't audited.
        _ui = new UIHarness(null, new Size(320, 240), new HeadlessOptions { KeyBindings = seed % 2 == 0 ? KeyBindingStyle.Pc : KeyBindingStyle.Apple },
            auditLayout: false);
        _ui.Window.KeepsMeasures = keepsMeasures;
        _ui.Window.Closing += request => request.Cancel = _cancelClose;
        // A bound label beside the random tree, so that every run binds the signals and the check that none are
        // observed at the end checks something.
        _ui.Window.Content = Track(new StackPanel { Track(NewLabel()), NewElement(0) });
        Log($"start: {Describe(_ui.Window.Content)}");
    }

    /// <summary>The fuzzer's elements in <paramref name="element"/>'s subtree, nested in brackets.</summary>
    private string Describe(Element element)
    {
        var text = new StringBuilder(Name(element));
        var children = new List<string>();
        for (var i = 0; i < element.ChildCount; i++)
        {
            var child = element.GetChild(i);
            if (Owns(child) || child.ChildCount > 0) children.Add(Owns(child) ? Describe(child) : Describe(child));
        }
        if (children.Count > 0) text.Append(" [").Append(string.Join(", ", children)).Append(']');
        return text.ToString();
    }

    public int Seed { get; }

    /// <summary>The last operations taken, for a failure's message.</summary>
    public string Recent
    {
        get
        {
            var recent = new StringBuilder("Recent operations:\n");
            if (_logDropped > 0)
            {
                recent.Append(CultureInfo.InvariantCulture, $"  ({_logDropped} lines before these let go; CIS_FUZZ_LOG=all keeps them)\n");
            }
            foreach (var line in _log) recent.Append("  ").AppendLine(line);
            return recent.ToString();
        }
    }

    private Window Window => _ui.Window;

    private bool IsOpen => !_ui.View.IsClosed;

    /// <summary>Takes <paramref name="steps"/> random steps, or fewer if the window closes; returns the elements disposed.</summary>
    public List<(WeakReference<Element> Element, string Name)> Run(int steps)
    {
        Start();
        while (_step < steps && TakeStep())
        {
        }
        return End(steps);
    }

    /// <summary>Lays the window out the first time, before the first step (see <see cref="TakeStep"/>).</summary>
    public void Start()
    {
        Do("first frames", () => _ui.Frames());
        _peakObservers = Observers();
        _step = 0;
    }

    /// <summary>Takes one random step, with frames after it or not; returns whether the window is still open.</summary>
    public bool TakeStep()
    {
        if (!IsOpen) return false;
        Step();
        if (IsOpen && _random.Next(10) < 6) Do("frames", Frames);
        _peakObservers = Math.Max(_peakObservers, Observers());
        _step++;
        return IsOpen;
    }

    /// <summary>The step the run is at: how many it took.</summary>
    public int StepsTaken => _step;

    /// <summary>
    /// The window's layout as text (<see cref="Window.DescribeLayout"/>): null once it closed, and only whether it is to
    /// be laid out when it is (the step took no frames).
    /// </summary>
    public string? DescribeLayout() => !IsOpen ? null : Window.IsLayoutDirty ? "to be laid out" : Window.DescribeLayout();

    /// <summary>Ends a run of <paramref name="steps"/> steps taken one at a time; returns the elements disposed.</summary>
    public List<(WeakReference<Element> Element, string Name)> End(int steps)
    {
        _step = steps;
        // What was posted (a popup the tree closed being told) runs, as the platform's dispatcher goes on to run it
        // whether the window is open or not.
        Do("run what was posted", () => _ui.Platform.RunPending());
        // Elements out of the tree go, and the window draws once more, so nothing should hold the disposed ones.
        Do("dispose the elements out of the tree", () =>
        {
            foreach (var element in _mine.ToArray())
            {
                if (!element.IsDisposed && element.Parent is null && element.Window is null) Dispose(element);
            }
        });
        if (IsOpen)
        {
            Do("release the pointer", () =>
            {
                if (_down) _ui.Up(_pointer.X, _pointer.Y);
                // Letting go runs handlers, which may close the window.
                if (IsOpen) _ui.Pointer(PointerEventKind.Leave, -10, -10);
            });
            if (IsOpen) Do("frames", Frames);
        }
        Forget();
        return _disposed;
    }

    /// <summary>
    /// Produces frames until the window asks for none, the clock moving on a frame's time between them while it keeps
    /// asking, as it does on a display: so that what animates (a page sliding into place) comes to rest.
    /// </summary>
    /// <remarks>
    /// A progress bar sweeping in view asks for frames for as long as it sweeps, and a drag selecting text at the edge
    /// of a reader's column for as long as there is more to scroll to: after some frames of either, the bars are
    /// stopped and the pointer let go, and from then on the window has the usual frames to come to rest.
    /// </remarks>
    private void Frames()
    {
        var limit = 100;
        for (var i = 0; i < limit; i++)
        {
            if (_ui.Platform.RenderFrames() == 0)
            {
                _ui.Frames();
                CheckDrawers(laidOut: true);
                return;
            }
            _ui.Platform.AdvanceTime(TimeSpan.FromMilliseconds(16));
            if (i != 29) continue;
            if (_busy.Value)
            {
                _busy.Value = false;
                Note("busy = false, to rest");
                limit = i + 1 + 100;
            }
            if (_down)
            {
                _down = false;
                _ui.Up(_pointer.X, _pointer.Y);
                Note($"up at {_pointer}, to rest");
                limit = i + 1 + 100;
                // Letting go runs handlers, which may close the window.
                if (_ui.View.IsClosed) return;
            }
        }
        throw new InvalidOperationException($"The window kept asking for frames: {Window.DescribeFrameRequests()}");
    }

    /// <summary>Closes the window and disposes everything; returns every element made.</summary>
    public List<(WeakReference<Element> Element, string Name)> Finish()
    {
        Do("close", () =>
        {
            if (_random.Next(2) == 0 && IsOpen)
            {
                var content = Window.Content;
                Window.Content = null;
                // Frames with time passing: an animation of an element taken out moves on until it arrives.
                Frames();
                content?.Dispose();
                Frames();
            }
            if (IsOpen) Window.Close();
            // Content given to the window after it closed (by a handler that ran as it closed) stays with it, as the
            // window closing disposed what it had then: what an app gives it after it closes is the app's to dispose.
            Window.Content?.Dispose();
            // What closing posted (a popup closed by a handler that ran as the window closed is told so in posted work)
            // runs, as the app's loop goes on after a window closes: until it has, it holds what it tells of. Pass after
            // pass, as the loop would: being told posts more (a context menu disposes itself in posted work once told).
            while (_ui.Platform.RunPending() > 0)
            {
            }
            foreach (var element in _mine) element.Dispose();
        });
        _mine.Clear();
        return _made;
    }

    public void CheckSignalsUnobserved()
    {
        Assert.True(_peakObservers > 0, $"Seed {Seed}: no element ever bound the signals, so their observers say nothing");
        Assert.True(Observers() == 0, $"Seed {Seed}: the signals still have observers ({_text.ObserverCount} text, {_count.ObserverCount} count, " +
            $"{_flag.ObserverCount} flag, {_shade.ObserverCount} shade, {_readOnly.ObserverCount} read-only, {_level.ObserverCount} level, " +
            $"{_busy.ObserverCount} busy, {_choice.ObserverCount} choice) once every element is gone. {Recent}");
    }

    private int Observers() =>
        _text.ObserverCount + _count.ObserverCount + _flag.ObserverCount + _shade.ObserverCount + _readOnly.ObserverCount + _level.ObserverCount +
        _busy.ObserverCount + _choice.ObserverCount;

    private void Step()
    {
        switch (_random.Next(100))
        {
            case < 14: Do("move", Move); break;
            case < 24: Do("press or release", PressOrRelease); break;
            case < 29: Do("scroll", Scroll); break;
            case < 38: Do("key", PressKey); break;
            case < 47: Do("text input", TextInput); break;
            case < 54: Do("add", Add); break;
            case < 60: Do("remove", Remove); break;
            case < 66: Do("dispose what holds input", DisposeHolder); break;
            case < 70: Do("put back", PutBack); break;
            case < 73: Do("move element", MoveElement); break;
            case < 81: Do("change signal", ChangeSignal); break;
            case < 86: Do("change element", ChangeElement); break;
            case < 88: Do("theme", ChangeTheme); break;
            case < 91: Do("resize", Resize); break;
            case < 93: Do("view focus or visibility", ViewState); break;
            case < 95: Do("swap content", SwapContent); break;
            case < 96: Do("advance time", () => _ui.Platform.AdvanceTime(TimeSpan.FromMilliseconds(_random.Next(1, 700)))); break;
            case < 97: Do("rest on a tooltip", RestOnToolTip); break;
            case < 99: Do("popup", _random.Next(7) switch { 0 or 1 => OpenMenu, 2 => ShowDialog, 3 => ShowOrCloseToast, _ => ShowOrClosePopup }); break;
            default: Do("request close", RequestClose); break;
        }
        Do("check the tooltip", CheckToolTip);
        Do("check the toolbars", CheckToolbars);
        Do("check the questions", CheckQuestions);
        Do("check the drawers", CheckDrawers);
        Do("check the toasts", CheckToasts);
    }

    /// <summary>At most three toasts show, each showing and not closed; those closed aren't listed.</summary>
    private void CheckToasts()
    {
        Assert.True(Window.Toasts.Count <= Window.MaxShownToasts, $"{Window.Toasts.Count} toasts shown");
        foreach (var toast in Window.Toasts)
        {
            Assert.True(toast.IsShowing && !toast.IsClosed, $"{toast} is listed but not showing");
        }
    }

    /// <summary>
    /// Shows a toast of any style, with or without an action, for a while or until closed, or closes one; its action and
    /// its closing react as any handler.
    /// </summary>
    private void ShowOrCloseToast()
    {
        if (!IsOpen) return;
        if (Window.Toasts.Count > 0 && _random.Next(3) == 0)
        {
            var shown = Window.Toasts[_random.Next(Window.Toasts.Count)];
            Note($"close {shown}");
            shown.Close();
            return;
        }
        var withAction = _random.Next(2) == 0;
        var toast = new Toast(s_texts[_random.Next(s_texts.Length)])
        {
            Style = (NoticeStyle)_random.Next(4),
            Duration = _random.Next(3) switch { 0 => null, 1 => Timeout.InfiniteTimeSpan, _ => TimeSpan.FromMilliseconds(Next(50, 3000)) },
            ActionText = withAction ? "Undo" : null,
            Action = withAction ? () =>
            {
                Log($"{_step}: toast action");
                if (Window.Content is { } content && _random.Next(2) == 0) React(content, "toast action");
            }
            : null,
        };
        toast.Closed += reason =>
        {
            Log($"{_step}: {toast} closed: {reason}");
            Assert.True(toast.IsClosed);
            Assert.False(toast.IsShowing);
            Assert.DoesNotContain(toast, Window.Toasts);
            if (_random.Next(3) == 0 && Window.Content is { } content) React(content, "toast closed");
        };
        Window.ShowToast(toast);
        Note($"{toast}, {toast.Style}, {(withAction ? "with" : "without")} an action, {(toast.IsShowing ? "showing" : "waiting")}");
    }

    /// <summary>A drawer shows its body exactly while open; laid out with room for its header, the header is within it.</summary>
    private void CheckDrawers(bool laidOut)
    {
        if (!IsOpen) return;
        foreach (var drawer in TreeElements().OfType<Drawer>())
        {
            Assert.True(drawer.Body.IsVisible == drawer.IsOpen, $"{Name(drawer)} shows its body {(drawer.IsOpen ? "not " : "")}while open");
            if (!laidOut || !drawer.IsVisible) continue;
            var bounds = drawer.BoundsInWindow;
            var along = drawer.Edge is DrawerEdge.Start or DrawerEdge.End ? bounds.Width : bounds.Height;
            if (along < drawer.ClosedLength + SplitView.DividerThickness + 0.5f) continue;
            var header = drawer.Header.Parent!.BoundsInWindow;
            Assert.True(header.X >= bounds.X - 0.5f && header.Y >= bounds.Y - 0.5f && header.Right <= bounds.Right + 0.5f && header.Bottom <= bounds.Bottom + 0.5f,
                $"{Name(drawer)}'s header, at {header}, is within it, at {bounds}");
        }
    }

    private void CheckDrawers() => CheckDrawers(laidOut: false);

    /// <summary>A step asking first shows its question exactly while it asks, and what it holds otherwise.</summary>
    private void CheckQuestions()
    {
        if (!IsOpen) return;
        foreach (var ask in TreeElements().OfType<AskFirst>())
        {
            Assert.True(ask.ConfirmButton.Parent!.IsVisible == ask.IsAsking, $"{Name(ask)} shows its question {(ask.IsAsking ? "not " : "")}while it asks");
            Assert.True(ask.Content.IsVisible != ask.IsAsking, $"{Name(ask)} shows what it holds {(ask.IsAsking ? "" : "not ")}while it asks");
        }
    }

    /// <summary>What a toolbar puts away is a command or a separator, and never holds focus.</summary>
    private void CheckToolbars()
    {
        if (!IsOpen) return;
        foreach (var toolbar in TreeElements().OfType<Toolbar>())
        {
            foreach (var child in toolbar.Items)
            {
                if (!child.IsPutAway) continue;
                Assert.True(Toolbar.IsCommand(child) || child is Separator, $"{Name(child)} was put away by {Name(toolbar)}");
                Assert.False(child.IsVisible);
                if (Window.FocusedElement is { } focused)
                {
                    for (var e = focused; e is not null; e = e.Parent) Assert.NotSame(child, e);
                }
            }
        }
    }

    /// <summary>
    /// A tooltip shown is in the window's popups, says what its element's tooltip says, and shows only while the window
    /// has the keyboard; an element whose tooltip is marked has it shown or waiting.
    /// </summary>
    private void CheckToolTip()
    {
        if (!IsOpen) return;
        // One waiting shows, or nothing does: no element is left marked with neither.
        if (Window.ToolTipOwner is not null) Assert.True(Window.ToolTipPopup is not null || Window.IsToolTipPending, "A tooltip's element is marked, but none shows or waits to.");
        if (Window.ToolTipPopup is not { } popup) return;
        Assert.True(popup.IsOpen && popup.PassesThrough);
        Assert.Contains(popup, Window.Popups);
        var owner = Assert.IsType<Element>(Window.ToolTipOwner, exactMatch: false);
        Assert.Same(owner, popup.Anchor);
        Assert.Same(Window, owner.Window);
        Assert.Equal(owner.ToolTip, Assert.IsType<ToolTipView>(popup.Content).Text);
        Assert.True(Window.HasFocus);
    }

    private void Do(string operation, Action action)
    {
        Log($"{_step}: {operation}");
        try
        {
            action();
        }
        catch (Exception e)
        {
            throw new InvalidOperationException($"Seed {Seed}, step {_step}, operation '{operation}' failed (replay with CIS_FUZZ_SEED={Seed}). {Recent}", e);
        }
    }

    private void Log(string line)
    {
        _log.Enqueue(line);
        if (_log.Count <= _logLength) return;
        _log.Dequeue();
        _logDropped++;
    }

    /// <summary>The lines of the log a failure lists: <c>CIS_FUZZ_LOG</c>, a number or <c>all</c>; 60 without it.</summary>
    private static int LogLength()
    {
        var setting = Environment.GetEnvironmentVariable("CIS_FUZZ_LOG");
        if (string.IsNullOrEmpty(setting)) return 60;
        if (setting == "all") return int.MaxValue;
        if (int.TryParse(setting, NumberStyles.None, CultureInfo.InvariantCulture, out var lines) && lines > 0) return lines;
        throw new InvalidOperationException($"CIS_FUZZ_LOG is a number of lines or \"all\", not \"{setting}\".");
    }

    /// <summary>Adds what the current operation did to the log, to replay a failure by hand.</summary>
    private void Note(string detail) => Log("    " + detail);

    private string Name(Element? element)
    {
        if (element is null) return "nothing";
        foreach (var (reference, name) in _made)
        {
            if (reference.TryGetTarget(out var e) && ReferenceEquals(e, element)) return name;
        }
        return element.GetType().Name;
    }

    // ---- Elements ----------------------------------------------------------------------------------------------

    private Element NewElement(int depth)
    {
        var element = (depth >= 3 ? _random.Next(5) : _random.Next(13)) switch
        {
            0 => _random.Next(8) switch
            {
                0 or 1 => NewIcon(),
                2 => NewBadge(),
                3 => new Separator { Orientation = _random.Next(2) == 0 ? Orientation.Horizontal : Orientation.Vertical, Thickness = Next(1, 3) },
                _ => NewLabel(),
            },
            1 => _random.Next(8) switch
            {
                0 or 1 => NewCheckBox(),
                6 => NewRadioButton(),
                7 => _random.Next(7) switch
                {
                    0 => NewComboBox(),
                    1 => NewToggleButton(),
                    2 => NewSwatchPicker(),
                    3 => NewMenuButton(),
                    4 => NewAskFirst(),
                    5 => NewLink(),
                    _ => NewSegmentedControl(),
                },
                2 => NewSlider(),
                3 => NewProgress(),
                _ => NewButton(),
            },
            2 => _random.Next(9) switch
            {
                0 or 1 => NewNumberBox(),
                2 => NewCalendar(),
                3 => NewDatePicker(),
                4 => NewTimePicker(),
                _ => NewTextBox(),
            },
            3 => new Box { Width = Next(4, 60), Height = Next(4, 40) }
                .With(() => _flag.Value ? Colors.Red : Color.FromRgba(0, 0, 255, (byte)(_shade.Value * 255)), static (b, v) => b.Background = v),
            4 => new Box { Margin = Next(0, 6) }.With(() => 0.4f + (_shade.Value * 0.6f), static (b, v) => b.Opacity = v),
            5 => Fill(new StackPanel { Orientation = _random.Next(2) == 0 ? Orientation.Vertical : Orientation.Horizontal, Spacing = Next(0, 8) }, depth),
            6 => Fill(new Grid { Rows = [GridLength.Auto, GridLength.Fill(), 30], Columns = [GridLength.Fill(), GridLength.Auto] }, depth),
            7 => _random.Next(8) switch
            {
                0 => Fill(new Card(), depth),
                7 => _random.Next(4) switch
                {
                    0 => NewExpander(depth),
                    1 => NewTabs(depth),
                    2 => NewPresence(depth),
                    _ => NewDrawer(depth),
                },
                5 => NewNavigationList(),
                6 => NewToolbar(depth),
                1 => NewGroup(depth),
                2 => NewKeyValueList(depth),
                3 => _random.Next(2) == 0 ? NewEmptyState(depth) : NewInfoBar(depth),
                _ => Fill(new Box { Padding = Next(0, 10), Background = Colors.Gray, CornerRadius = new CornerRadius(4, 4, 4, 4) }, depth),
            },
            8 => new ScrollView(NewScrollContent(depth)) { Height = Next(40, 160) },
            9 => _random.Next(3) switch
            {
                0 => NewListBox(),
                1 => NewTable(),
                _ => NewReader(),
            },
            10 => NewSplitView(depth),
            11 => NewTree(),
            _ => NewList(),
        };
        if (_random.Next(8) == 0) element.With(() => !_flag.Value, static (e, v) => e.IsVisible = v);
        // Now and then a modal: focus, Tab and the accessibility tree keep within it while it shows.
        if (_random.Next(12) == 0) element.With(() => _count.Value % 4 == 1, static (e, v) => e.IsModal = v);
        if (_random.Next(8) == 0)
        {
            var shadow = new BoxShadow(Color.FromRgba(0, 0, 0, 90), Next(-4, 4), Next(0, 8), Next(0, 16), Next(-2, 4));
            element.With(() => _count.Value % 2 == 0 ? shadow : (BoxShadow?)null, static (e, v) => e.Shadow = v);
        }
        if (_random.Next(10) == 0) element.With(() => _count.Value % 3 != 0, static (e, v) => e.IsEnabled = v);
        if (_random.Next(8) == 0) element.ContextMenu = () => NewMenu(0);
        if (_random.Next(6) == 0)
        {
            var tip = s_texts[_random.Next(1, s_texts.Length)];
            element.With(() => _count.Value % 5 == 0 ? null : tip, static (e, v) => e.ToolTip = v);
        }
        if (_random.Next(8) == 0) AnimateOpacity(element);
        // Focus handlers that change the tree or move focus again, as an editor committing when focus leaves it.
        if (element.Focusable && _random.Next(3) == 0) element.LostFocus += () => React(element, "lost focus");
        if (element.Focusable && _random.Next(5) == 0) element.GotFocus += () => React(element, "got focus");
        // Hover handlers that change the tree under the pointer, as a row showing its buttons while hovered.
        if (_random.Next(6) == 0) TrackHover(element);
        return Track(element);
    }

    /// <summary>
    /// Fades <paramref name="element"/> as the flag and shade change, over a random duration (zero now and then), with
    /// an easing that may overshoot; the animation goes with the element, as <c>Animate</c>'s goes with its block, so
    /// it may be retargeted, cut short or left moving by whatever happens to the element.
    /// </summary>
    private void AnimateOpacity(Element element)
    {
        var duration = TimeSpan.FromMilliseconds(_random.Next(4) == 0 ? 0 : _random.Next(1, 400));
        var easing = _random.Next(5) switch
        {
            0 => Easing.Linear,
            1 => Easing.EaseIn,
            2 => Easing.EaseOut,
            3 => Easing.CubicBezier(0.3f, 1.6f, 0.7f, -0.4f),
            _ => Easing.Ease,
        };
        var animation = new Animation<float>(Window, 1, duration, easing, static (a, b, t) => Interpolate.Number(a, b, t), Name(element) + " opacity");
        element.Bind(() => _flag.Value ? 0.2f + (_shade.Value * 0.6f) : 1f, value => animation.Target = value);
        element.With(() => Math.Clamp(animation.Value.Value, 0, 1), static (e, v) => e.Opacity = v);
        using (element.Enter()) Reactive.Reactive.OnCleanup(animation.Dispose);
    }

    /// <summary>
    /// Listens for the pointer coming and going, reacting to either, and checks each comes only to an element in the
    /// open window whose hover matches it. (That they alternate is the window's own bookkeeping; the input tests pin
    /// it down, here it only has to hold up under handlers changing the tree.)
    /// </summary>
    private void TrackHover(Element element)
    {
        element.PointerEnter += () =>
        {
            Assert.True(element.Window == Window && Window.IsOpen && element.IsPointerOver, $"{Name(element)} was entered while not hovered in the open window.");
            if (_random.Next(3) == 0) React(element, "pointer enter");
        };
        element.PointerLeave += () =>
        {
            Assert.True(element.Window == Window && Window.IsOpen && !element.IsPointerOver, $"{Name(element)} was left while hovered or out of the open window.");
            if (_random.Next(3) == 0) React(element, "pointer leave");
        };
    }

    private StackPanel NewScrollContent(int depth)
    {
        var panel = new StackPanel();
        for (var i = _random.Next(3, 12); i > 0; i--) panel.Add(NewElement(depth + 1));
        return Track(panel);
    }

    private T Fill<T>(T panel, int depth) where T : Panel
    {
        for (var i = _random.Next(4); i > 0; i--) AddTo(panel, NewElement(depth + 1));
        return panel;
    }

    private Label NewLabel() =>
        new Label
        {
            Wrapping = _random.Next(2) == 0 ? TextWrapping.Wrap : TextWrapping.NoWrap,
            FontSize = _random.Next(3) == 0 ? 9 : 14,
        }.With(() => $"{_text.Value} {_count.Value}", static (l, v) => l.Text = v);

    private Badge NewBadge() =>
        new Badge { Style = (BadgeStyle)_random.Next(3) }.With(() => _count.Value % 4 == 0 ? "" : $"{_count.Value}", static (b, v) => b.Text = v);

    /// <summary>Facts in two columns, their keys changing width with the text, now and then with other elements among the rows.</summary>
    private KeyValueList NewKeyValueList(int depth)
    {
        var list = new KeyValueList { RowSpacing = Next(0, 8) };
        for (var i = _random.Next(5); i > 0; i--)
        {
            if (_random.Next(4) == 0)
            {
                AddTo(list, NewElement(depth + 1));
                continue;
            }
            var row = Track(new KeyValue { Key = s_texts[_random.Next(s_texts.Length)] }.With(() => _flag.Value ? $"{_text.Value} {_count.Value}" : "", static (r, v) => r.Value = v));
            if (_random.Next(2) == 0) row.With(() => _count.Value % 3 == 0 ? _text.Value : "Key", static (r, v) => r.Key = v);
            if (_random.Next(3) == 0) Fill(row.Values, depth + 1);
            AddTo(list, row);
        }
        return list;
    }

    /// <summary>An empty state whose title, message and icon come and go, with actions of any kind.</summary>
    private EmptyState NewEmptyState(int depth)
    {
        var empty = new EmptyState { Icon = _random.Next(2) == 0 ? Icons.Document : null }
            .With(() => _flag.Value ? "" : _text.Value, static (e, v) => e.Title = v)
            .With(() => _count.Value % 2 == 0 ? "Nothing here yet." : "", static (e, v) => e.Message = v);
        Fill(empty.Actions, depth + 1);
        return empty;
    }

    /// <summary>
    /// A bar in the page, of a style that follows the level, opened and closed by a signal its close button doesn't
    /// write, now and then closable, its closing reacting as any handler.
    /// </summary>
    private InfoBar NewInfoBar(int depth)
    {
        var bar = new InfoBar { IsClosable = _random.Next(2) == 0 }
            .With(() => _flag.Value ? "" : _text.Value, static (e, v) => e.Title = v)
            .With(() => _count.Value % 2 == 0 ? "Something to know about." : "", static (e, v) => e.Message = v)
            .With(() => (NoticeStyle)(Math.Abs((int)_level.Value) % 4), static (e, v) => e.Style = v);
        if (_random.Next(2) == 0) bar.With(() => !_busy.Value, static (e, v) => e.IsOpen = v);
        bar.Closed += () => React(bar, "info bar closed");
        if (_random.Next(2) == 0) Fill(bar.Actions, depth + 1);
        return bar;
    }

    /// <summary>A group of rows, some of them form rows holding elements of any kind, its heading and note coming and going.</summary>
    /// <summary>
    /// A toolbar of commands and separators with other things among them, now and then given a width that changes
    /// with the shade, so that commands go into its "More" menu and come back.
    /// </summary>
    private Toolbar NewToolbar(int depth)
    {
        var toolbar = new Toolbar { Spacing = Next(0, 8) };
        _hosts.Add(toolbar.Items);
        for (var i = _random.Next(1, 7); i > 0; i--)
        {
            var item = _random.Next(6) switch
            {
                0 or 1 => NewButton(),
                2 => NewMenuButton(),
                3 => new Separator { Orientation = Orientation.Vertical },
                4 => _random.Next(2) == 0 ? new Spacer() : NewToggleButton(),
                _ => NewElement(depth + 1),
            };
            AddTo(toolbar.Items, _mine.Contains(item) ? item : Track(item));
        }
        if (_random.Next(2) == 0) toolbar.With(() => 40 + (_shade.Value * 320), static (t, v) => t.Width = v);
        return toolbar;
    }

    /// <summary>
    /// An expander holding elements of any kind, shown and hidden by its heading and now and then by the count, and
    /// sometimes something after its heading's words.
    /// </summary>
    private Expander NewExpander(int depth)
    {
        var expander = new Expander { IsExpanded = _random.Next(2) == 0 }.With(() => _text.Value, static (e, v) => e.Header = v);
        _hosts.Add(expander.Content);
        for (var i = _random.Next(1, 4); i > 0; i--) AddTo(expander.Content, NewElement(depth + 1));
        if (_random.Next(2) == 0) expander.HeaderContent.Add(Track(NewLabel()));
        if (_random.Next(3) == 0) expander.With(() => _count.Value % 2 == 0, static (e, v) => e.IsExpanded = v);
        expander.ExpandedChanged += _ => React(expander, "expanded changed");
        return expander;
    }

    /// <summary>
    /// A panel whose children a block builds with <c>Show</c> and <c>Switch</c> fading (or not) between branches as the
    /// flag and count change, a branch now and then holding a fading <c>Show</c> of its own: what leaves stays drawn,
    /// inert, until it has faded, and may be moved, removed or disposed by the run meanwhile, or the panel with it.
    /// </summary>
    private StackPanel NewPresence(int depth)
    {
        var panel = new StackPanel { Spacing = Next(0, 6) };
        Transition? Fade() => _random.Next(4) == 0 ? null : Transition.Fade(TimeSpan.FromMilliseconds(_random.Next(5) == 0 ? 0 : _random.Next(1, 300)));
        void Branch(int level)
        {
            Builder.Place(Placed(NewElement(depth + 1)));
            if (level == 0 && _random.Next(3) == 0) Markup.Show(() => _count.Value % 2 == 0, () => Branch(level + 1), transition: Fade());
        }
        var theme = new Signal<Theme>(Theme.Light);
        using (panel.Enter())
        {
            Builder.Fill(new Region(new PanelHost(panel), theme, Window, null), () =>
            {
                if (_random.Next(2) == 0) Builder.Place(Placed(Track(NewLabel())));
                if (_random.Next(2) == 0) Markup.Show(() => _flag.Value, () => Branch(0), _random.Next(2) == 0 ? () => Branch(0) : null, Fade());
                else Markup.Switch(() => _count.Value % 3, _ => Branch(0), Fade());
                if (_random.Next(2) == 0) Builder.Place(Placed(Track(NewLabel())));
            });
        }
        return panel;
    }

    /// <summary>
    /// A drawer on any edge with elements of any kind in its content, header and body, opened and closed and given its
    /// length by the signals now and then (as by its button and divider otherwise), sometimes in a bounded height.
    /// </summary>
    private Drawer NewDrawer(int depth)
    {
        var drawer = new Drawer
        {
            Edge = (DrawerEdge)_random.Next(4),
            MinContentLength = Next(0, 80),
            Length = Next(0, 220),
            IsOpen = _random.Next(2) == 0,
            ShowsOpenButton = _random.Next(4) != 0,
        };
        if (_random.Next(2) == 0) drawer.With(() => _flag.Value, static (d, v) => d.IsOpen = v);
        if (_random.Next(2) == 0) drawer.With(() => 40 + (_shade.Value * 200), static (d, v) => d.Length = v);
        if (_random.Next(2) == 0) drawer.Height = Next(60, 300);
        foreach (var panel in new[] { drawer.Content, drawer.Header, drawer.Body })
        {
            _hosts.Add(panel);
            for (var i = _random.Next(3); i > 0; i--) AddTo(panel, NewElement(depth + 1));
        }
        drawer.OpenChanged += _ => React(drawer, "open changed");
        return drawer;
    }

    /// <summary>
    /// Tabs chosen by the choice signal, some closable (the app taking them out, or not): in a view, each with a page of
    /// an element of any kind built the first time it is chosen; alone, a bar that now and then shows no tab chosen.
    /// Other things go among the tabs, and tabs come and go there.
    /// </summary>
    private Element NewTabs(int depth)
    {
        var inView = _random.Next(2) == 0;
        var view = inView ? new TabView() : null;
        var bar = view?.Bar ?? new TabBar();
        _hosts.Add(bar.Items);
        if (view is null && _random.Next(2) == 0) bar.With(() => !_flag.Value, static (b, v) => b.ShowsSelection = v);
        for (var i = _random.Next(1, 5); i > 0; i--)
        {
            if (_random.Next(5) == 0)
            {
                AddTo(bar.Items, NewElement(depth + 1));
                continue;
            }
            var value = _random.Next(4);
            var tab = Track(new TabItem { Icon = _random.Next(3) == 0 ? Icons.Document : null, IsClosable = _random.Next(2) == 0 })
                .With(() => _choice.Value == value, static (t, v) => t.IsSelected = v);
            if (_random.Next(2) == 0) tab.With(() => _text.Value, static (t, v) => t.Text = v);
            else tab.Text = s_texts[_random.Next(1, s_texts.Length)];
            if (_random.Next(3) == 0) tab.With(() => _count.Value % 2 == 0 ? _count.Value : (int?)null, static (t, v) => t.Count = v);
            tab.Chosen += () =>
            {
                Note($"chose {Name(tab)}");
                _choice.Value = value;
                React(tab, "chosen");
            };
            tab.CloseRequested += () =>
            {
                React(tab, "close requested");
                if (tab.IsDisposed || tab.Parent is not Panel panel || _random.Next(3) == 0) return;
                Note($"closed {Name(tab)}");
                if (_random.Next(2) == 0) panel.Remove(tab);
                else Dispose(tab);
            };
            // Given its page before it is placed, or after, as the TabItem function does.
            var pageFirst = _random.Next(2) == 0;
            if (view is not null && pageFirst) tab.SetPage(() => Builder.Place(NewElement(depth + 1)), new Signal<Theme>(Theme.Light), null, null);
            AddTo(bar.Items, tab);
            if (view is not null && !pageFirst) tab.SetPage(() => Builder.Place(NewElement(depth + 1)), new Signal<Theme>(Theme.Light), null, null);
        }
        return view ?? (Element)bar;
    }

    /// <summary>Whether <paramref name="element"/> may go into <paramref name="panel"/>: a tab with a page goes in no bar but a view's.</summary>
    private static bool Fits(Element element, Panel panel)
    {
        if (element is not TabItem { Page: not null }) return true;
        for (var e = panel.Parent; e is not null; e = e.Parent)
        {
            if (e is TabBar bar) return !ReferenceEquals(panel, bar.Items) || bar.Parent is TabView;
        }
        return true;
    }

    private Group NewGroup(int depth)
    {
        var group = new Group().With(() => _flag.Value ? "" : _text.Value, static (g, v) => g.Header = v);
        if (_random.Next(2) == 0) group.With(() => _count.Value % 2 == 0 ? "A note." : "", static (g, v) => g.Footer = v);
        for (var i = _random.Next(4); i > 0; i--)
        {
            if (_random.Next(2) == 0)
            {
                AddTo(group.Rows, NewElement(depth + 1));
            }
            else
            {
                var row = Track(new FormRow { Title = s_texts[_random.Next(s_texts.Length)] }.With(() => _flag.Value ? _text.Value : "", static (r, v) => r.Description = v));
                Fill(row.Controls, depth + 1);
                AddTo(group.Rows, row);
            }
        }
        return group;
    }

    private Icon NewIcon()
    {
        var first = Icons.All[_random.Next(Icons.All.Count)].Value;
        var second = Icons.All[_random.Next(Icons.All.Count)].Value;
        var icon = new Icon { Size = Next(0, 40), Padding = Next(0, 6) }.With(() => _flag.Value ? second : first, static (i, v) => i.Source = v);
        // Now and then named, as an icon that stands alone: it joins and leaves the accessibility tree with its name.
        if (_random.Next(3) == 0) icon.With(() => _count.Value % 3 == 0 ? null : _text.Value, static (i, v) => i.AccessibilityLabel = v);
        return icon;
    }

    private ToggleButton NewToggleButton() =>
        new ToggleButton(s_texts[_random.Next(s_texts.Length)]) { Style = (ButtonStyle)_random.Next(4) }
            .With(() => _flag.Value, static (b, v) => b.IsChecked = v);

    private Button NewButton()
    {
        var button = _random.Next(2) == 0 ? new Button(s_texts[_random.Next(s_texts.Length)]) : new Button(Track(NewLabel()));
        button.Style = (ButtonStyle)_random.Next(5);
        button.Click += () => React(button, "click");
        return button;
    }

    /// <summary>A link, underlined or not, to a URL or none (the platform records what it opens), reacting as it is pressed.</summary>
    private Link NewLink()
    {
        var link = new Link(s_texts[_random.Next(s_texts.Length)]) { IsUnderlined = _random.Next(2) == 0 };
        if (_random.Next(2) == 0) link.Url = new Uri("https://example.com/" + _random.Next(100).ToString(CultureInfo.InvariantCulture));
        link.Click += () => React(link, "link pressed");
        return link;
    }

    /// <summary>
    /// A step that asks first: its button asks, and the signals ask and stop asking now and then; an answer reacts as
    /// any handler.
    /// </summary>
    private AskFirst NewAskFirst()
    {
        var ask = new AskFirst { IsDestructive = _random.Next(2) == 0, ConfirmText = s_texts[_random.Next(1, s_texts.Length)] }
            .With(() => _text.Value, static (a, v) => a.Question = v);
        var button = new Button(s_texts[_random.Next(1, s_texts.Length)]);
        button.Click += ask.Ask;
        ask.Content.Add(button);
        _hosts.Add(ask.Content);
        if (_random.Next(2) == 0) ask.With(() => _count.Value % 3 == 2, static (a, v) => a.IsAsking = v);
        ask.Confirmed += () => React(ask, "confirmed");
        ask.Cancelled += () => React(ask, "cancelled");
        return ask;
    }

    /// <summary>A number box over the level, bounded or not, stepped by any amount, committing as any handler reacts.</summary>
    private NumberBox NewNumberBox()
    {
        var box = new NumberBox { Decimals = _random.Next(3), Step = _random.Next(3) == 0 ? 0.25 : 1 };
        if (_random.Next(2) == 0)
        {
            box.Minimum = -5;
            box.Maximum = _random.Next(2) == 0 ? 5 : 500;
        }
        box.With(() => _level.Value * 10, static (b, v) => b.Value = v);
        box.ValueChanged += _ => React(box, "value changed");
        return box;
    }

    /// <summary>
    /// A calendar whose date follows the level (not the count, which handlers move: calendars reacting to their own
    /// changes would feed each other), bounded or not, its weeks starting on any day, reacting as it changes.
    /// </summary>
    private Calendar NewCalendar()
    {
        var calendar = new Calendar { FirstDayOfWeek = (DayOfWeek)_random.Next(7) };
        var start = new DateOnly(2026, 1, 1).AddDays(_random.Next(-400, 400));
        if (_random.Next(2) == 0)
        {
            calendar.Minimum = start.AddDays(-_random.Next(60));
            calendar.Maximum = start.AddDays(_random.Next(60));
        }
        calendar.With(() => _level.Value < 0 ? null : (DateOnly?)start.AddDays((int)_level.Value), static (c, v) => c.SelectedDate = v);
        calendar.SelectedDateChanged += _ => React(calendar, "date changed");
        calendar.DateChosen += _ => React(calendar, "date chosen");
        return calendar;
    }

    /// <summary>A date picker whose date follows the level, bounded or not, its calendar opened by presses and keys, reacting as its date changes.</summary>
    private DatePicker NewDatePicker()
    {
        var picker = new DatePicker { Placeholder = _random.Next(2) == 0 ? "Date" : null };
        var start = new DateOnly(2026, 1, 1).AddDays(_random.Next(-400, 400));
        if (_random.Next(2) == 0) picker.Minimum = start.AddDays(-_random.Next(60));
        picker.With(() => _level.Value < 0 ? null : (DateOnly?)start.AddDays((int)_level.Value), static (p, v) => p.SelectedDate = v);
        picker.SelectedDateChanged += _ => React(picker, "date changed");
        return picker;
    }

    /// <summary>
    /// A time picker whose time follows the level, with seconds or not, its minutes stepped by one or by a quarter,
    /// its seconds shown or hidden as the flag changes (its parts built again), reacting as its time changes.
    /// </summary>
    private TimePicker NewTimePicker()
    {
        var picker = new TimePicker { MinuteIncrement = _random.Next(2) == 0 ? 1 : 15 };
        var start = new TimeOnly(_random.Next(24), _random.Next(60), _random.Next(60));
        if (_random.Next(2) == 0) picker.With(() => _flag.Value, static (p, v) => p.ShowsSeconds = v);
        picker.With(() => _level.Value < 0 ? null : (TimeOnly?)start.AddMinutes(_level.Value * 7), static (p, v) => p.SelectedTime = v);
        picker.SelectedTimeChanged += _ => React(picker, "time changed");
        return picker;
    }

    private CheckBox NewCheckBox()
    {
        var box = _random.Next(2) == 0 ? new CheckBox(s_texts[_random.Next(s_texts.Length)]) : new CheckBox { Content = Track(NewLabel()) };
        // A switch's knob slides when it is switched in a window.
        box.Style = (CheckBoxStyle)_random.Next(3);
        // Bound both ways to the flag that hides elements, as the CheckBox function binds a signal: a tick can hide the
        // box itself.
        if (_random.Next(2) == 0)
        {
            box.With(() => _flag.Value, static (b, v) => b.IsChecked = v);
            box.CheckedChanged += value => _flag.Value = value;
        }
        box.Click += () => React(box, "click");
        return box;
    }

    /// <summary>
    /// A radio button chosen while the choice holds its number, choosing sets it, as the RadioButton function binds a
    /// signal; bound ones are one set wherever they are, the others a set with their siblings.
    /// </summary>
    private RadioButton NewRadioButton()
    {
        var radio = _random.Next(2) == 0 ? new RadioButton(s_texts[_random.Next(s_texts.Length)]) : new RadioButton { Content = Track(NewLabel()) };
        if (_random.Next(3) > 0)
        {
            var value = _random.Next(3);
            radio.Group = _choice;
            radio.With(() => _choice.Value == value, static (r, v) => r.IsChecked = v);
            radio.CheckedChanged += chosen =>
            {
                if (chosen) _choice.Value = value;
            };
        }
        radio.Click += () => React(radio, "click");
        return radio;
    }

    /// <summary>
    /// A combo box of some of the texts: its choice bound to the shared choice (which the radio buttons hold too), or its
    /// texts changing with the count; choosing may set the shared choice or react as any handler.
    /// </summary>
    private ComboBox NewComboBox()
    {
        var items = Enumerable.Range(0, _random.Next(0, 7)).Select(_ => s_texts[_random.Next(s_texts.Length)]).ToArray();
        var combo = new ComboBox { Items = items };
        if (_random.Next(2) == 0) combo.Placeholder = s_texts[_random.Next(s_texts.Length)];
        if (_random.Next(2) == 0)
        {
            // The choice follows the shared one, within the texts there are.
            combo.With(() => (Math.Abs(_choice.Value) % (items.Length + 1)) - 1, static (c, v) => c.SelectedIndex = v);
            combo.SelectedIndexChanged += index =>
            {
                if (index >= 0) _choice.Value = index + 1;
            };
        }
        else if (_random.Next(2) == 0)
        {
            var others = Enumerable.Range(0, _random.Next(0, 7)).Select(_ => s_texts[_random.Next(s_texts.Length)]).ToArray();
            combo.With(() => _count.Value % 2 == 0, (c, v) => c.Items = v ? items : others);
        }
        if (_random.Next(3) == 0) combo.SelectedIndexChanged += _ => React(combo, "selection changed");
        return combo;
    }

    /// <summary>
    /// A segmented control of some of the texts, with icons now and then (alone while the flag is up): its choice bound
    /// to the shared one, or its texts changing with the count (which may leave nothing chosen); its pill slides as
    /// either changes.
    /// </summary>
    private SegmentedControl NewSegmentedControl()
    {
        var items = Enumerable.Range(0, _random.Next(0, 6)).Select(_ => s_texts[_random.Next(s_texts.Length)]).ToArray();
        var control = new SegmentedControl { Items = items, AccessibilityLabel = "Choice" };
        if (_random.Next(2) == 0)
        {
            control.Icons = items.Select(_ => _random.Next(3) == 0 ? null : Icons.All[_random.Next(Icons.All.Count)].Value).ToArray();
            control.With(() => _flag.Value, static (c, v) => c.IconsOnly = v);
        }
        if (_random.Next(2) == 0)
        {
            control.With(() => (Math.Abs(_choice.Value) % (items.Length + 1)) - 1, static (c, v) => c.SelectedIndex = v);
            control.SelectedIndexChanged += index =>
            {
                if (index >= 0) _choice.Value = index + 1;
            };
        }
        else if (_random.Next(2) == 0)
        {
            var others = Enumerable.Range(0, _random.Next(0, 6)).Select(_ => s_texts[_random.Next(s_texts.Length)]).ToArray();
            if (items.Length > 0) control.SelectedIndex = _random.Next(items.Length);
            control.With(() => _count.Value % 2 == 0, (c, v) => c.Items = v ? items : others);
        }
        if (_random.Next(3) == 0) control.SelectedIndexChanged += _ => React(control, "selection changed");
        return control;
    }

    /// <summary>
    /// A navigation list of a few items under headings, each chosen while the shared choice holds its number and
    /// choosing it sets that (going with the arrow keys too); some with counts that follow the count, some hidden or
    /// disabled with the flag, so the items are numbered again as they come and go.
    /// </summary>
    /// <summary>
    /// A swatch picker whose colors follow the shade and, in how many there are, the count; its choice follows the steps' or
    /// is made once, and choosing may react as any handler.
    /// </summary>
    private SwatchPicker NewSwatchPicker()
    {
        var count = _random.Next(0, 9);
        var picker = new SwatchPicker { AccessibilityLabel = "Color", SwatchSize = Next(12, 30), Spacing = Next(0, 8) };
        picker.With(() => (_shade.Value, _count.Value), (p, v) =>
            p.Colors = Enumerable.Range(0, (v.Item2 + count) % 9).Select(i => Color.FromHsl(i * 40, 0.7f, Math.Clamp(v.Item1, 0, 1))).ToArray());
        if (_random.Next(2) == 0) picker.Names = Enumerable.Range(0, count).Select(i => s_texts[i % s_texts.Length]).ToArray();
        if (_random.Next(2) == 0)
        {
            picker.With(() => (Math.Abs(_choice.Value) % (picker.Colors.Count + 1)) - 1, static (p, v) => p.SelectedIndex = Math.Min(v, p.Colors.Count - 1));
            picker.SelectedIndexChanged += index =>
            {
                if (index >= 0) _choice.Value = index + 1;
            };
        }
        if (_random.Next(3) == 0) picker.SelectedIndexChanged += _ => React(picker, "selection changed");
        return picker;
    }

    /// <summary>A menu button whose menu, made anew at each opening, holds items, separators and submenus; choosing may react as any handler.</summary>
    private MenuButton NewMenuButton()
    {
        var button = new MenuButton(s_texts[_random.Next(s_texts.Length)])
        {
            ShowsChevron = _random.Next(3) != 0,
            Placement = (PopupPlacement)_random.Next(4),
            Style = _random.Next(2) == 0 ? ButtonStyle.Standard : ButtonStyle.Borderless,
        };
        button.Menu = () => NewMenu(0);
        return button;
    }

    /// <summary>
    /// A menu of up to eight entries: items (an icon, a check, keys, some disabled or hidden by the flag, some opening a
    /// submenu two deep at most) and separators. An item chosen counts, or reacts as any handler.
    /// </summary>
    private Menu NewMenu(int level)
    {
        var menu = Watch(new Menu());
        Log($"{_step}: made {Name(menu)}");
        var entries = _random.Next(0, 9);
        for (var i = 0; i < entries; i++)
        {
            if (_random.Next(5) == 0)
            {
                menu.Add(Watch(new MenuSeparator()));
                continue;
            }
            var item = Watch(new MenuItem(s_texts[_random.Next(s_texts.Length)]));
            if (_random.Next(3) == 0) item.Icon = Icons.All[_random.Next(Icons.All.Count)].Value;
            if (_random.Next(4) == 0) item.With(() => _count.Value % 2 == 0, static (m, v) => m.IsChecked = v);
            if (_random.Next(3) == 0) item.Shortcut = KeyGesture.Shortcut(s_keys[_random.Next(s_keys.Length)], _random.Next(3) == 0 ? KeyModifiers.Shift : KeyModifiers.None);
            if (_random.Next(6) == 0) item.With(() => _flag.Value, static (m, v) => m.IsEnabled = v);
            if (_random.Next(8) == 0) item.With(() => !_flag.Value, static (m, v) => m.IsVisible = v);
            if (level < 2 && _random.Next(3) == 0) item.Submenu = () => NewMenu(level + 1);
            if (_random.Next(2) == 0) item.Click += () => React(item, "menu item chosen");
            else item.Click += () => _count.Value++;
            menu.Add(item);
        }
        return menu;
    }

    private NavigationList NewNavigationList()
    {
        var list = new NavigationList { AccessibilityLabel = "Places" };
        var items = _random.Next(0, 6);
        for (var i = 0; i < items; i++)
        {
            if (_random.Next(3) == 0) list.Add(Track(new NavigationHeader(s_texts[_random.Next(s_texts.Length)])));
            var value = i;
            var item = new NavigationItem { Text = s_texts[_random.Next(s_texts.Length)] };
            if (_random.Next(2) == 0) item.Icon = Icons.All[_random.Next(Icons.All.Count)].Value;
            if (_random.Next(4) == 0) item.Leading.Add(Track(NewIcon()));
            if (_random.Next(3) == 0) item.With(() => _count.Value % 3 == 0 ? (int?)null : _count.Value, static (n, v) => n.Count = v);
            item.With(() => _choice.Value == value, static (n, v) => n.IsSelected = v);
            item.Chosen += () => _choice.Value = value;
            if (_random.Next(5) == 0) item.With(() => !_flag.Value, static (n, v) => n.IsVisible = v);
            if (_random.Next(5) == 0) item.With(() => _flag.Value, static (n, v) => n.IsEnabled = v);
            if (_random.Next(4) == 0) item.Chosen += () => React(item, "chosen");
            list.Add(Track(item));
        }
        return list;
    }

    private Slider NewSlider()
    {
        var slider = new Slider
        {
            Minimum = Next(-10, 10),
            Step = s_steps[_random.Next(s_steps.Length)],
            Width = Next(20, 220),
            AccessibilityLabel = "Level",
        };
        if (_random.Next(3) == 0) slider.With(() => slider.Minimum + (_count.Value % 7), static (s, v) => s.Maximum = v);
        else slider.Maximum = slider.Minimum + Next(-5, 100);
        // Bound both ways to a signal, as the Slider function binds one: setting the bounds moves the value, and that
        // goes back to the signal.
        if (_random.Next(2) == 0)
        {
            slider.With(() => _level.Value, static (s, v) => s.Value = v);
            slider.ValueChanged += value => _level.Value = value;
        }
        if (_random.Next(4) == 0) slider.ValueChanged += _ => React(slider, "value changed");
        if (_random.Next(3) == 0) slider.ValueText = v => $"{v} pt";
        return slider;
    }

    private SplitView NewSplitView(int depth)
    {
        var view = new SplitView
        {
            Orientation = _random.Next(2) == 0 ? Orientation.Horizontal : Orientation.Vertical,
            MinFirst = Next(0, 80),
            MinSecond = Next(0, 80),
            Height = Next(40, 200),
            AccessibilityLabel = "Split",
        };
        if (_random.Next(3) != 0) view.Position = Next(0, 300);
        if (_random.Next(4) != 0) view.First = NewElement(depth + 1);
        if (_random.Next(4) != 0) view.Second = NewElement(depth + 1);
        // Bound both ways to the signal the sliders bind, as the SplitView function binds one: a drag moves the sliders.
        if (_random.Next(2) == 0)
        {
            view.With(() => (float)Math.Max(0, _level.Value + 100), static (v, p) => v.Position = p);
            // Half (NaN) isn't a level.
            view.PositionChanged += position =>
            {
                if (!float.IsNaN(position)) _level.Value = position - 100;
            };
        }
        if (_random.Next(4) == 0) view.PositionChanged += _ => React(view, "position changed");
        return view;
    }

    /// <summary>A progress bar or, as often, a ring of any size, following the level or the shade and going round with the busy signal.</summary>
    private ProgressBase NewProgress()
    {
        if (_random.Next(2) == 0) return NewProgressBar();
        var ring = new ProgressRing { Diameter = Next(6, 48), AccessibilityLabel = "Work" };
        if (_random.Next(2) == 0) ring.With(() => _level.Value / 10, static (r, v) => r.Value = v);
        else ring.With(() => _shade.Value, static (r, v) => r.Value = v);
        ring.With(() => _busy.Value, static (r, v) => r.IsIndeterminate = v);
        return ring;
    }

    private ProgressBar NewProgressBar()
    {
        var bar = new ProgressBar { Width = Next(10, 200), AccessibilityLabel = "Work" };
        if (_random.Next(2) == 0) bar.With(() => _level.Value / 10, static (b, v) => b.Value = v);
        else bar.With(() => _shade.Value, static (b, v) => b.Value = v);
        // Every bar sweeps with the signal that the frames can stop.
        bar.With(() => _busy.Value, static (b, v) => b.IsIndeterminate = v);
        if (_random.Next(3) == 0) bar.ValueText = v => $"{v * 4:0} of 4";
        return bar;
    }

    private TextBox NewTextBox()
    {
        // Now and then a search box: a text box with a glass and a clear button of its own, Escape clearing it.
        var box = _random.Next(4) == 0
            ? new SearchBox(s_texts[_random.Next(s_texts.Length)])
            : new TextBox(s_texts[_random.Next(s_texts.Length)])
            {
                IsMultiline = _random.Next(3) == 0,
                IsPassword = _random.Next(5) == 0,
            };
        if (_random.Next(2) == 0) BindBothWays(box, _text);
        if (_random.Next(4) == 0) box.With(() => _readOnly.Value, static (b, v) => b.IsReadOnly = v);
        box.Width = Next(40, 200);
        return box;
    }

    /// <summary>Binds the box's text to <paramref name="text"/> both ways, as the <c>TextBox</c> function binds a signal.</summary>
    private static void BindBothWays(TextBox box, Signal<string> text)
    {
        box.With(() => text.Value, static (b, v) => b.Text = v);
        box.TextChanged += value => text.Value = value;
    }

    private VirtualList NewList()
    {
        // Rows belong to the list; they are only watched, to check they are collected once the list is gone.
        var list = new VirtualList(index => Watch(new Box(new Label().With(() => $"{index.Value}: {_text.Value}", static (l, v) => l.Text = v))
            .With(() => index.Value % 2 == _count.Value % 2 ? Color.FromRgba(210, 210, 210, 255) : (Brush?)null, static (b, v) => b.Background = v)))
        {
            Count = _random.Next(0, 3) == 0 ? 0 : _random.Next(1, 500),
            RowHeight = Next(12, 40),
        };
        list.Height = Next(40, 160);
        return list;
    }

    /// <summary>
    /// A list box over a reactive list of its own, as an app keeps one: one or many selected, keyed or not; its items
    /// change under the selection as the steps go (<see cref="ChangeElement"/>), and choosing may react as any handler.
    /// </summary>
    private ListBox<int> NewListBox()
    {
        var items = new ReactiveList<int>(Enumerable.Range(0, _random.Next(0, 60)));
        // Rows belong to the list; their content is only watched, to check it is collected once the list is gone.
        var list = new ListBox<int>(items, item => Watch(new Label().With(() => $"{item.Value} {_text.Value}", static (l, v) => l.Text = v)),
            _random.Next(2) == 0 ? null : static i => i)
        {
            AllowsMultipleSelection = _random.Next(2) == 0,
            RowHeight = _random.Next(3) == 0 ? float.NaN : Next(14, 30),
            AccessibilityLabel = "Items",
        };
        list.Height = Next(40, 180);
        if (_random.Next(3) == 0) list.SelectionChanged += () => React(list, "selection changed");
        if (_random.Next(4) == 0) list.ItemActivated += _ => React(list, "activated");
        _listItems.Add(list, items);
        return list;
    }

    /// <summary>
    /// A tree over an outline of its own, as an app keeps one: it expands and collapses what the user asks, and its
    /// items are keyed, so a row showing another item at the same index is a new node.
    /// </summary>
    private TreeView NewTree()
    {
        var outline = new FuzzOutline(_random);
        // Rows belong to the tree; they are only watched, to check they are collected once the tree is gone.
        var tree = new TreeView(index => Watch(new Label().With(() => $"{outline.At(index.Value)?.Name} {_text.Value}", static (l, v) => l.Text = v)))
        {
            Level = outline.LevelAt,
            Expanded = outline.ExpandedAt,
            ItemKey = _random.Next(4) == 0 ? null : outline.At,
            RowHeight = Next(14, 30),
            AccessibilityLabel = "Outline",
        };
        tree.Height = Next(40, 180);
        tree.With(() => outline.Rows.Value.Count, static (t, v) => t.Count = v);
        tree.ExpandRequested += (index, expand) =>
        {
            outline.Expand(index, expand);
            if (_random.Next(3) == 0) React(tree, "expand requested");
        };
        if (_random.Next(3) == 0) tree.SelectedIndexChanged += _ => React(tree, "selection changed");
        _outlines.Add(tree, outline);
        return tree;
    }

    /// <summary>
    /// A table over a reactive list of its own, as <see cref="NewListBox"/>: two to four columns, some filling, some
    /// sortable, of text or of cells the table is given; the app reorders nothing, so sorting only shows on the
    /// headings. Its columns change widths and sort as the steps go (<see cref="ChangeElement"/>).
    /// </summary>
    private Table<int> NewTable()
    {
        var items = new ReactiveList<int>(Enumerable.Range(0, _random.Next(0, 60)));
        var columns = new TableColumn<int>[_random.Next(2, 5)];
        for (var i = 0; i < columns.Length; i++)
        {
            var index = i;
            var header = $"Column {i}";
            var fills = _random.Next(3) == 0;
            var sortable = _random.Next(2) == 0;
            var alignment = _random.Next(3) switch { 0 => Alignment.Start, 1 => Alignment.Center, _ => Alignment.End };
            var minWidth = Next(20, 60);
            columns[i] = _random.Next(3) == 0
                // Cells belong to the table; they are only watched, to check they are collected once it is gone.
                ? new TableColumn<int>(header, item => Watch(new Label().With(() => $"{item.Value} {_text.Value}", static (l, v) => l.Text = v)))
                {
                    Fills = fills,
                    Sortable = sortable,
                    Alignment = alignment,
                    MinWidth = minWidth,
                }
                : new TableColumn<int>(header, item => item % 7 == 3 ? null : $"{item} {index}")
                {
                    Fills = fills,
                    Sortable = sortable,
                    Alignment = alignment,
                    MinWidth = minWidth,
                };
            columns[i].Width = Next(10, 200);
        }
        var table = new Table<int>(items, columns, _random.Next(2) == 0 ? null : static i => i)
        {
            AllowsMultipleSelection = _random.Next(2) == 0,
            RowHeight = _random.Next(3) == 0 ? float.NaN : Next(14, 30),
            AccessibilityLabel = "Table",
        };
        table.Height = Next(40, 200);
        if (_random.Next(3) == 0) table.SelectionChanged += () => React(table, "selection changed");
        if (_random.Next(3) == 0) table.SortChanged += () => React(table, "sort changed");
        _listItems.Add(table, items);
        return table;
    }

    private readonly ConditionalWeakTable<TreeView, FuzzOutline> _outlines = new();
    private readonly ConditionalWeakTable<ListBox<int>, ReactiveList<int>> _listItems = new();
    private int _nextItem = 1000;

    /// <summary>A small random hierarchy, which items are expanded, and the items showing.</summary>
    private sealed class FuzzOutline
    {
        public sealed class Node(string name, Node[] children)
        {
            public string Name => name;
            public Node[] Children => children;
        }

        private readonly Node[] _roots;
        private readonly HashSet<Node> _open = new(ReferenceEqualityComparer.Instance);

        public FuzzOutline(Random random)
        {
            var made = 0;
            Node Make(int depth) => new($"Item {made++}", depth >= 3 || random.Next(3) != 0 ? [] : [.. Enumerable.Range(0, random.Next(1, 5)).Select(_ => Make(depth + 1))]);
            _roots = [.. Enumerable.Range(0, random.Next(0, 12)).Select(_ => Make(0))];
            Rows = new Signal<IReadOnlyList<(Node Node, int Level)>>(Flatten());
        }

        public Signal<IReadOnlyList<(Node Node, int Level)>> Rows { get; }

        // Each answers for an index past the items, which a row still showing one of more items than are left asks.
        public Node? At(int index) => index < Rows.Value.Count ? Rows.Value[index].Node : null;

        public int LevelAt(int index) => index < Rows.Value.Count ? Rows.Value[index].Level : 0;

        public bool? ExpandedAt(int index) => At(index) is not { } node || node.Children.Length == 0 ? null : _open.Contains(node);

        public void Expand(int index, bool expand)
        {
            if (At(index) is not { } node) return;
            if (expand) _open.Add(node);
            else _open.Remove(node);
            Rows.Value = Flatten();
        }

        private List<(Node, int)> Flatten()
        {
            var rows = new List<(Node, int)>();
            void Add(Node node, int level)
            {
                rows.Add((node, level));
                if (!_open.Contains(node)) return;
                foreach (var child in node.Children) Add(child, level + 1);
            }
            foreach (var root in _roots) Add(root, 0);
            return rows;
        }
    }

    private FlowDocumentReader NewReader()
    {
        var reader = new FlowDocumentReader
        {
            Mode = (ReadingMode)_random.Next(2),
            Spread = (PageSpread)_random.Next(3),
            PageProgression = (PageProgression)_random.Next(2),
            PageMargins = Next(0, 30),
            Height = Next(30, 220),
            Layout = _random.Next(6) == 0 ? null : NewFlowLayout(),
        };
        if (_random.Next(3) == 0) reader.With(() => Math.Max(0, _count.Value * 7), static (r, v) => r.Position = v);
        if (_random.Next(3) == 0) reader.TurnedPast += direction => React(reader, $"turned past {direction}");
        if (_random.Next(4) == 0) reader.PositionChanged += _ => _shade.Value = _random.NextSingle();
        return reader;
    }

    /// <summary>A small document of the fuzzer's texts: headings, paragraphs, a picture, a rule, a table.</summary>
    private Cis.Text.FlowDocumentLayout NewFlowLayout()
    {
        var blocks = new List<Cis.Text.Block>();
        var count = _random.Next(0, 12);
        for (var i = 0; i < count; i++)
        {
            var text = s_texts[_random.Next(s_texts.Length)].Replace('\n', '\u2028');
            blocks.Add(_random.Next(8) switch
            {
                0 => new Cis.Text.TextBlock(text, role: Cis.Text.BlockRole.Heading, headingLevel: 1, scale: 1.5f,
                    spacing: new Cis.Text.BlockSpacing(Above: 1, Below: 0.5f, PageBreakBefore: _random.Next(2) == 0, KeepWithNext: true)),
                1 => new Cis.Text.ImageBlock(new Cis.Text.ImageSource("p.png", _random.Next(1, 800), _random.Next(1, 800))),
                2 => new Cis.Text.RuleBlock(),
                3 => new Cis.Text.TableBlock([[new Cis.Text.TextBlock(text.Replace('\t', ' ')), new Cis.Text.TextBlock("b")], [new Cis.Text.TextBlock("c")]]),
                _ => new Cis.Text.TextBlock(string.Join(' ', Enumerable.Repeat(text, _random.Next(1, 30))), firstLineIndent: 1),
            });
        }
        var settings = new Cis.Text.FlowSettings { Size = Next(8, 24), Justify = _random.Next(2) == 0, Hyphenate = _random.Next(2) == 0 };
        return new Cis.Text.FlowDocumentLayout(new Cis.Text.FlowDocument(blocks, "en"), _ui.Fonts, settings, Next(0, 400), Next(1, 400));
    }

    /// <summary>A click does what a handler might: change state, dispose its button or more, swap the content or close.</summary>
    /// <summary>What an app's handler (a click's, a focus change's) might do: change the tree, the state, the focus.</summary>
    private void React(Element element, string what)
    {
        Log($"{_step}: {what} handler on {Name(element)}");
        switch (_random.Next(11))
        {
            case 0:
                Note("dispose the element");
                Dispose(element);
                break;
            case 1:
                if (element.Parent is { } parent && Owns(parent))
                {
                    Note($"dispose its parent {Name(parent)}");
                    Dispose(parent);
                }
                break;
            case 2:
                SwapContent();
                break;
            case 3:
                if (_random.Next(4) == 0)
                {
                    Note("close the window");
                    Window.Close();
                }
                break;
            case 4:
                Add();
                break;
            case 5:
                if (TreeElements().Where(e => e.Focusable).ToList() is { Count: > 0 } focusable)
                {
                    var next = focusable[_random.Next(focusable.Count)];
                    Note($"focus {Name(next)}: {next.Focus()}");
                }
                break;
            default:
                _count.Value++;
                Note($"count = {_count.Value}");
                break;
        }
    }

    private T Track<T>(T element) where T : Element
    {
        _mine.Add(element);
        return Watch(element);
    }

    private T Watch<T>(T element) where T : Element
    {
        var name = $"{element.GetType().Name} #{_madeCount++} (step {_step})";
        _made.Add((new WeakReference<Element>(element), name));
        return element;
    }

    private bool Owns(Element element) => _mine.Contains(element) && !element.IsDisposed;

    /// <summary>Whether the fuzzer adds to and removes from <paramref name="panel"/>: one it made, or one inside a control it made.</summary>
    private bool Hosts(Panel panel) => Owns(panel) || (_hosts.Contains(panel) && !panel.IsDisposed);

    private void Dispose(Element element)
    {
        if (element.IsDisposed) return;
        element.Dispose();
        Forget();
    }

    /// <summary>
    /// Notes <paramref name="element"/> as one a block placed: the block's region knows it by its place among what the
    /// block built until the block builds again or goes, so disposing it alone leaves it to be collected with the
    /// block, once the run ends, not at once.
    /// </summary>
    private T Placed<T>(T element) where T : Element
    {
        _placed.AddOrUpdate(element, s_placedMark);
        return element;
    }

    /// <summary>Drops the elements seen disposed, noting them to check they are collected (those a block placed, with the block).</summary>
    private void Forget()
    {
        for (var i = _mine.Count - 1; i >= 0; i--)
        {
            if (!_mine[i].IsDisposed) continue;
            var reference = _made.Find(m => m.Element.TryGetTarget(out var e) && ReferenceEquals(e, _mine[i]));
            if (!_placed.TryGetValue(_mine[i], out _)) _disposed.Add(reference);
            _mine.RemoveAt(i);
        }
    }

    private void AddTo(Panel panel, Element child)
    {
        if (panel is Grid grid)
        {
            grid.Add(child, _random.Next(3), _random.Next(2), _random.Next(1, 3), _random.Next(1, 3));
        }
        else if (panel.ChildCount > 0 && _random.Next(2) == 0)
        {
            panel.Insert(_random.Next(panel.ChildCount + 1), child);
        }
        else
        {
            panel.Add(child);
        }
    }

    /// <summary>Every element in the window's tree, the fuzzer's or not.</summary>
    private List<Element> TreeElements()
    {
        var elements = new List<Element>();
        void Walk(Element element)
        {
            elements.Add(element);
            for (var i = 0; i < element.ChildCount; i++) Walk(element.GetChild(i));
        }
        if (Window.Content is { } content) Walk(content);
        // The popups' elements are the window's too: what the operations do to elements, they do to them.
        foreach (var popup in Window.Popups) Walk(popup.Content);
        return elements;
    }

    private Panel? RandomPanel()
    {
        var panels = TreeElements().OfType<Panel>().Where(Hosts).ToList();
        return panels.Count == 0 ? null : panels[_random.Next(panels.Count)];
    }

    /// <summary>A random element the fuzzer made that sits in one of its panels.</summary>
    private Element? RandomChild()
    {
        var children = TreeElements().Where(e => Owns(e) && e.Parent is Panel p && Hosts(p)).ToList();
        return children.Count == 0 ? null : children[_random.Next(children.Count)];
    }

    private List<Element> Detached() => _mine.Where(e => !e.IsDisposed && e.Parent is null && e.Window is null).ToList();

    // ---- Operations --------------------------------------------------------------------------------------------

    private void Move()
    {
        var size = Window.Metrics.Size;
        _pointer = _random.Next(8) == 0
            ? new Point(Next(-20, size.Width + 20), Next(-20, size.Height + 20))
            : new Point(Next(0, size.Width), Next(0, size.Height));
        _ui.Move(_pointer.X, _pointer.Y, buttons: _down ? PointerButtons.Primary : PointerButtons.None);
    }

    /// <summary>Moves the mouse onto an element with a tooltip and rests there until it shows.</summary>
    private void RestOnToolTip()
    {
        var owners = TreeElements().Where(e => e.ToolTip is { Length: > 0 } && e.Bounds.Width > 0 && e.Bounds.Height > 0).ToList();
        if (owners.Count == 0) return;
        var owner = owners[_random.Next(owners.Count)];
        var bounds = owner.BoundsInWindow;
        _pointer = new Point(bounds.X + Next(0, bounds.Width), bounds.Y + Next(0, bounds.Height));
        Note($"rest on {Name(owner)} at {_pointer}");
        _ui.Move(_pointer.X, _pointer.Y, buttons: _down ? PointerButtons.Primary : PointerButtons.None);
        if (_ui.View.IsClosed) return;
        _ui.Platform.AdvanceTime(InputSettings.Default.ToolTipDelay);
    }

    private void PressOrRelease()
    {
        // Moving first runs hover handlers, which may close the window.
        if (_random.Next(3) == 0) Move();
        if (_ui.View.IsClosed) return;
        Note($"{(_down ? "up" : "down")} at {_pointer} on {Name(Window.HitTest(_pointer))}");
        if (_down)
        {
            _down = false;
            _ui.Up(_pointer.X, _pointer.Y);
        }
        else if (_random.Next(8) == 0)
        {
            // A right click, or a Control-click (one on Apple platforms where there is a menu), which may show a
            // context menu.
            if (_random.Next(3) == 0)
            {
                Note("control click");
                _ui.Driver.Click(_pointer, KeyModifiers.Control);
            }
            else
            {
                Note("secondary click");
                _ui.Driver.Click(_pointer, button: PointerButtons.Secondary);
            }
        }
        else
        {
            _down = true;
            _ui.Down(_pointer.X, _pointer.Y, clicks: _random.Next(1, 4));
        }
    }

    private void Scroll()
    {
        if (_random.Next(2) == 0) Move();
        if (_ui.View.IsClosed) return;
        if (_random.Next(3) == 0)
        {
            // A trackpad: a gesture's phases, and momentum after it, in any order a broken stream of events might have.
            var phase = (GesturePhase)_random.Next(1, 6);
            var momentum = _random.Next(4) == 0;
            var swipe = new System.Numerics.Vector2(Next(-80, 80), Next(-120, 120));
            Note($"swipe {phase}{(momentum ? " momentum" : "")} {swipe}");
            _ui.View.SendScroll(new ScrollEvent(_pointer, swipe, ScrollUnit.Logical, phase, momentum, KeyModifiers.None, _ui.Platform.Time));
            return;
        }
        var delta = new System.Numerics.Vector2(Next(-3, 3), Next(-5, 5));
        _ui.View.SendScroll(new ScrollEvent(_pointer, delta, ScrollUnit.Line, GesturePhase.None, false, KeyModifiers.None, _ui.Platform.Time));
    }

    private void PressKey()
    {
        if (!_ui.View.IsFocused) return;
        var key = s_keys[_random.Next(s_keys.Length)];
        var modifiers = s_modifiers[_random.Next(s_modifiers.Length)];
        Note($"{modifiers} {key} to {Name(Window.FocusedElement)}");
        _ui.Press(key, modifiers);
    }

    private void TextInput()
    {
        if (_ui.View.TextInput is not { } client)
        {
            // Focus an editable to type into, as the user would by clicking it.
            var boxes = TreeElements().OfType<TextBox>().Where(b => b.IsVisible && b.IsEnabled).ToList();
            if (boxes.Count == 0 || !_ui.View.IsFocused) return;
            var box = boxes[_random.Next(boxes.Count)];
            Note($"focus {Name(box)}: {box.Focus()}");
            return;
        }
        Note($"into {Name(Window.FocusedElement)}, text '{client.GetText(new TextRange(0, client.Length))}', selection {client.Selection}, composition {client.Composition}");
        var readOnly = _ui.View.TextInputOptions.IsReadOnly;
        switch (readOnly ? 3 : _random.Next(5))
        {
            case 0:
                var text = s_texts[_random.Next(s_texts.Length)];
                Note($"commit '{text}'");
                _ui.View.SendText(text);
                break;
            case 1:
                var composed = s_compositions[_random.Next(s_compositions.Length)];
                var at = _random.Next(composed.Length + 1);
                Note($"compose '{composed}' at {at}");
                _ui.View.SendComposition(composed, TextRange.Caret(at));
                break;
            case 2:
                Note("finish composition");
                _ui.View.FinishComposition();
                break;
            default:
                var a = _random.Next(client.Length + 1);
                var b = _random.Next(client.Length + 1);
                if (client.Composition is not null) break;
                Note($"select {Math.Min(a, b)}..{Math.Max(a, b)}");
                _ui.View.SendSelection(new TextRange(Math.Min(a, b), Math.Max(a, b)));
                break;
        }
    }

    private void Add()
    {
        if (RandomPanel() is not { } panel) return;
        var element = NewElement(2);
        Note($"{Name(element)} into {Name(panel)}");
        AddTo(panel, element);
    }

    private void Remove()
    {
        if (RandomChild() is not { } child) return;
        var panel = (Panel)child.Parent!;
        if (_random.Next(2) == 0)
        {
            Note($"{Name(child)} from {Name(panel)}");
            panel.Remove(child);
        }
        else
        {
            Note($"disposed {Name(child)}");
            Dispose(child);
        }
    }

    /// <summary>Removes or disposes what holds focus, the pointer's hover or capture, or one of its ancestors.</summary>
    private void DisposeHolder()
    {
        var holder = _random.Next(2) == 0 ? Window.FocusedElement : Window.HitTest(_pointer);
        for (var e = holder; e is not null; e = e.Parent)
        {
            if (!Owns(e) || e == Window.Content && _random.Next(2) == 0) continue;
            if (_random.Next(3) == 0) continue;
            if (_random.Next(3) == 0 && e.Parent is Panel panel && Owns(panel))
            {
                Note($"{Name(e)} from {Name(panel)}");
                panel.Remove(e);
            }
            else
            {
                Note($"disposed {Name(e)}");
                Dispose(e);
            }
            return;
        }
    }

    private void PutBack()
    {
        var detached = Detached();
        if (detached.Count == 0 || RandomPanel() is not { } panel) return;
        var element = detached[_random.Next(detached.Count)];
        if (IsAncestor(element, panel) || !Fits(element, panel)) return;
        Note($"{Name(element)} into {Name(panel)}");
        AddTo(panel, element);
    }

    /// <summary>Moves an element from one panel to another in one step, while it may hold input.</summary>
    private void MoveElement()
    {
        if (RandomChild() is not { } child || RandomPanel() is not { } panel || IsAncestor(child, panel) || !Fits(child, panel)) return;
        Note($"{Name(child)} from {Name(child.Parent)} to {Name(panel)}");
        ((Panel)child.Parent!).Remove(child);
        // Leaving ran handlers (a popup anchored in it closing), which may have disposed either.
        if (child.IsDisposed || panel.IsDisposed)
        {
            Note("disposed as it left");
            return;
        }
        AddTo(panel, child);
    }

    private static bool IsAncestor(Element element, Element of)
    {
        for (var e = of; e is not null; e = e.Parent)
        {
            if (e == element) return true;
        }
        return false;
    }

    private void ChangeSignal()
    {
        switch (_random.Next(7))
        {
            case 0: _text.Value = s_texts[_random.Next(s_texts.Length)]; Note($"text = '{_text.Value}'"); break;
            case 1: _count.Value = _random.Next(-2, 1000); Note($"count = {_count.Value}"); break;
            case 2: _flag.Value = !_flag.Value; Note($"flag = {_flag.Value}"); break;
            case 3: _shade.Value = _random.NextSingle(); Note($"shade = {_shade.Value}"); break;
            case 4: _level.Value = Next(-20, 120); Note($"level = {_level.Value}"); break;
            case 5: _busy.Value = !_busy.Value; Note($"busy = {_busy.Value}"); break;
            default: _readOnly.Value = !_readOnly.Value; Note($"read-only = {_readOnly.Value}"); break;
        }
    }

    private void ChangeElement()
    {
        var elements = TreeElements().Where(Owns).ToList();
        if (elements.Count == 0) return;
        var element = elements[_random.Next(elements.Count)];
        Note(Name(element));
        switch (element)
        {
            case TextBox box:
                switch (_random.Next(5))
                {
                    case 0: box.IsMultiline = !box.IsMultiline; Note($"multiline {box.IsMultiline}"); break;
                    case 1: box.IsPassword = !box.IsPassword; Note($"password {box.IsPassword}"); break;
                    case 2: box.IsReadOnly = !box.IsReadOnly; Note($"read-only {box.IsReadOnly}"); break;
                    case 3: box.Text = s_texts[_random.Next(s_texts.Length)]; Note($"text '{box.Text}'"); break;
                    default: box.SelectAll(); Note("select all"); break;
                }
                break;
            case Slider slider:
                switch (_random.Next(4))
                {
                    case 0: slider.Value = Next(-20, 120); Note($"value {slider.Value}"); break;
                    case 1: slider.Minimum = Next(-20, 50); Note($"minimum {slider.Minimum}"); break;
                    case 2: slider.Step = s_steps[_random.Next(s_steps.Length)]; Note($"step {slider.Step}"); break;
                    default: slider.Maximum = Next(-20, 120); Note($"maximum {slider.Maximum}"); break;
                }
                break;
            case TreeView tree when _outlines.TryGetValue(tree, out var outline):
                switch (_random.Next(3))
                {
                    case 0 when tree.Count > 0:
                        // The app expands or collapses an item, as another view of the same data might.
                        var index = _random.Next(tree.Count);
                        var expand = outline.ExpandedAt(index) != true;
                        outline.Expand(index, expand);
                        Note($"{(expand ? "expand" : "collapse")} {index}");
                        break;
                    case 1:
                        tree.SelectedIndex = _random.Next(-1, tree.Count + 3);
                        Note($"select {tree.SelectedIndex}");
                        break;
                    default:
                        if (tree.Count == 0) break;
                        var shown = _random.Next(tree.Count);
                        Note($"scroll to {shown}");
                        tree.ScrollToIndex(shown);
                        break;
                }
                break;
            case Table<int> table when _random.Next(3) == 0:
                var columns = table.TableColumns;
                var column = columns[_random.Next(columns.Count)];
                switch (_random.Next(3))
                {
                    case 0:
                        column.Width = Next(1, 300);
                        Note($"{column.Key} width {column.Width}");
                        break;
                    case 1:
                        table.Sort = _random.Next(4) == 0 ? null : new TableSort(column.Key, _random.Next(2) == 0 ? SortDirection.Ascending : SortDirection.Descending);
                        Note($"sort {table.Sort}");
                        break;
                    default:
                        table.Offset = new Point(Next(0, 400), table.Offset.Y);
                        Note($"scroll across to {table.Offset.X}");
                        break;
                }
                break;
            case ListBox<int> listBox when _listItems.TryGetValue(listBox, out var items):
                var count = items.Peek().Count;
                switch (_random.Next(7))
                {
                    case 0:
                        var at = _random.Next(count + 1);
                        items.Insert(at, _nextItem++);
                        Note($"insert at {at}");
                        break;
                    case 1 when count > 0:
                        var from = _random.Next(count);
                        var taken = Math.Min(count - from, _random.Next(1, 4));
                        items.RemoveRange(from, taken);
                        Note($"remove {taken} at {from}");
                        break;
                    case 2 when count > 1:
                        var source = _random.Next(count);
                        var target = _random.Next(count);
                        items.Move(source, target);
                        Note($"move {source} to {target}");
                        break;
                    case 3 when count > 0:
                        var replaced = _random.Next(count);
                        items[replaced] = _random.Next(2) == 0 ? items[replaced] : _nextItem++;
                        Note($"replace {replaced}");
                        break;
                    case 4:
                        items.Reset(Enumerable.Range(_nextItem, _random.Next(0, 40)).Concat(items.Peek().Take(_random.Next(count + 1))));
                        _nextItem += 40;
                        Note($"reset to {items.Peek().Count}");
                        break;
                    case 5 when count > 0:
                        listBox.SetSelection(Enumerable.Range(0, _random.Next(1, 5)).Select(_ => items[_random.Next(count)]));
                        Note($"select {listBox.SelectedItems.Count}");
                        break;
                    default:
                        listBox.AllowsMultipleSelection = !listBox.AllowsMultipleSelection;
                        Note($"multiple {listBox.AllowsMultipleSelection}");
                        break;
                }
                break;
            case SplitView split:
                switch (_random.Next(5))
                {
                    case 0: split.Position = _random.Next(4) == 0 ? float.NaN : Next(0, 400); Note($"position {split.Position}"); break;
                    case 1: split.Orientation = split.Orientation == Orientation.Horizontal ? Orientation.Vertical : Orientation.Horizontal; Note($"{split.Orientation}"); break;
                    case 2: split.MinFirst = Next(0, 200); Note($"least first {split.MinFirst}"); break;
                    case 3: split.MinSecond = Next(0, 200); Note($"least second {split.MinSecond}"); break;
                    default:
                        // Another pane, or none: the one before is out of the tree, to be put back somewhere else.
                        var pane = _random.Next(3) == 0 ? null : NewElement(2);
                        if (_random.Next(2) == 0) split.First = pane;
                        else split.Second = pane;
                        Note(pane is null ? "pane removed" : $"pane {Name(pane)}");
                        break;
                }
                break;
            case ProgressBar bar:
                bar.Value = _random.NextDouble();
                Note($"value {bar.Value}");
                break;
            case Icon icon:
                icon.Size = Next(0, 40);
                Note($"size {icon.Size}");
                break;
            case Badge badge:
                badge.Style = (BadgeStyle)_random.Next(3);
                Note($"style {badge.Style}");
                break;
            case Separator separator:
                separator.Orientation = separator.Orientation == Orientation.Horizontal ? Orientation.Vertical : Orientation.Horizontal;
                Note($"orientation {separator.Orientation}");
                break;
            case Group group:
                group.SeparatorInset = Next(0, 24);
                Note($"inset {group.SeparatorInset}");
                break;
            case KeyValueList facts:
                facts.ColumnSpacing = Next(0, 20);
                Note($"column spacing {facts.ColumnSpacing}");
                break;
            case EmptyState empty:
                empty.Icon = empty.Icon is null ? Icons.Search : null;
                Note(empty.Icon is null ? "icon removed" : "icon");
                break;
            case VirtualList list:
                if (_random.Next(2) == 0)
                {
                    list.Count = _random.Next(0, 2000);
                    Note($"count {list.Count}");
                }
                else if (list.Count > 0)
                {
                    var index = _random.Next(list.Count);
                    Note($"scroll to {index}");
                    list.ScrollToIndex(index);
                }
                break;
            case ScrollView scroll:
                scroll.ScrollBy(Next(-100, 100), Next(-300, 300));
                Note($"offset {scroll.Offset}");
                break;
            case FlowDocumentReader reader:
                switch (_random.Next(9))
                {
                    case 0: reader.Mode = reader.Mode == ReadingMode.Paged ? ReadingMode.Scroll : ReadingMode.Paged; Note($"mode {reader.Mode}"); break;
                    case 6:
                        reader.PageProgression = reader.PageProgression == PageProgression.LeftToRight ? PageProgression.RightToLeft : PageProgression.LeftToRight;
                        Note($"pages run {reader.PageProgression}");
                        break;
                    case 1: reader.Spread = (PageSpread)_random.Next(3); Note($"spread {reader.Spread}"); break;
                    case 2: reader.Position = _random.Next(0, 400); Note($"position {reader.Position}"); break;
                    case 3: reader.Layout = _random.Next(5) == 0 ? null : NewFlowLayout(); Note("another document"); break;
                    case 4: reader.SelectAll(); Note("select all"); break;
                    case 5: reader.PageMargins = Next(0, 40); Note($"margins {reader.PageMargins}"); break;
                    default: Note($"turn: {reader.TurnPage(_random.Next(2) == 0 ? 1 : -1)}"); break;
                }
                break;
            default:
                switch (_random.Next(5))
                {
                    case 0: element.IsVisible = !element.IsVisible; Note($"visible {element.IsVisible}"); break;
                    case 1: element.IsEnabled = !element.IsEnabled; Note($"enabled {element.IsEnabled}"); break;
                    case 2: element.Margin = Next(0, 12); Note($"margin {element.Margin}"); break;
                    case 3:
                        // Its menu given or taken while shown: the actions of the nodes in it change.
                        element.ContextMenu = element.ContextMenu is null ? () => NewMenu(0) : null;
                        Note($"context menu {(element.ContextMenu is null ? "taken" : "given")}");
                        break;
                    default: element.Width = _random.Next(3) == 0 ? float.NaN : Next(10, 300); Note($"width {element.Width}"); break;
                }
                break;
        }
    }

    private void ChangeTheme()
    {
        if (_random.Next(2) == 0)
        {
            Window.Theme = Window.Theme == Theme.Dark ? Theme.Light : Theme.Dark;
            Note($"window {(Window.Theme == Theme.Dark ? "dark" : "light")}");
        }
        else
        {
            var elements = TreeElements().Where(Owns).ToList();
            if (elements.Count == 0) return;
            var element = elements[_random.Next(elements.Count)];
            var dark = _random.Next(2) == 0;
            Note($"{Name(element)} {(dark ? "dark" : "light")}");
            element.Theme = dark ? Theme.Dark : Theme.Light;
        }
    }

    private void Resize()
    {
        if (_random.Next(4) == 0)
        {
            _ui.View.SetMetrics(Window.Metrics with { Scale = s_scales[_random.Next(s_scales.Length)] });
            Note($"scale {Window.Metrics.Scale}");
        }
        else
        {
            _ui.View.Resize(new Size(Next(1, 600), Next(1, 500)));
            Note($"size {Window.Metrics.Size}");
        }
    }

    private void ViewState()
    {
        if (_random.Next(2) == 0)
        {
            _ui.View.SetFocus(!_ui.View.IsFocused);
            Note($"focused {_ui.View.IsFocused}");
        }
        else
        {
            _ui.View.SetVisible(!_ui.View.IsVisible);
            Note($"visible {_ui.View.IsVisible}");
        }
    }

    private void SwapContent()
    {
        var old = Window.Content;
        var detached = Detached();
        Window.Content = detached.Count > 0 && _random.Next(3) == 0 ? detached[_random.Next(detached.Count)] : NewElement(0);
        Note($"{Name(Window.Content)} for {Name(old)}");
        if (old is not null && _random.Next(2) == 0)
        {
            Note($"disposed {Name(old)}");
            Dispose(old);
        }
    }

    /// <summary>
    /// Shows a popup beside an element in the tree (one in a popup, too), taking focus or not, dismissed lightly or
    /// not; or closes one, or disposes its element. When one closes its handler may react as any, or dispose its element.
    /// </summary>
    private void ShowOrClosePopup()
    {
        if (Window.Popups.Count > 0 && _random.Next(3) == 0)
        {
            var open = Window.Popups[_random.Next(Window.Popups.Count)];
            if (_random.Next(2) == 0)
            {
                Note($"close the popup of {Name(open.Content)}");
                open.Close();
            }
            else
            {
                Note($"dispose the popup's {Name(open.Content)}");
                Dispose(open.Content);
            }
            return;
        }
        var anchors = TreeElements();
        if (anchors.Count == 0) return;
        // Now and then on the window itself.
        var anchor = _random.Next(6) == 0 ? null : anchors[_random.Next(anchors.Count)];
        var detached = Detached();
        var content = detached.Count > 0 && _random.Next(3) == 0 ? detached[_random.Next(detached.Count)]
            : _random.Next(4) == 0 ? Track(new Popover { NewElement(1), NewElement(1) }) : NewElement(1);
        if (_random.Next(2) == 0) content.Background = Colors.White;
        // Beside the whole anchor, or a point or stretch of it (a menu where the pointer is, a submenu beside its item).
        Rect? part = anchor is not null && _random.Next(3) == 0 ? new Rect(Next(-10, 60), Next(-10, 60), _random.Next(2) == 0 ? 0 : Next(0, 40), Next(0, 20)) : null;
        var popup = Window.ShowPopup(content, anchor, (PopupPlacement)_random.Next(5), takesFocus: _random.Next(2) == 0,
            lightDismiss: _random.Next(4) != 0, matchAnchorWidth: anchor is not null && _random.Next(2) == 0, alignment: (PopupAlignment)_random.Next(3), anchorRect: part,
            gap: _random.Next(3) == 0 ? Next(0, 12) : 0, offset: _random.Next(3) == 0 ? Next(-20, 20) : 0);
        Note($"{Name(content)} {(anchor is null ? "on the window" : $"beside {Name(anchor)}")}, {(popup.TakesFocus ? "taking focus" : "not taking focus")}, " +
            $"{(popup.LightDismiss ? "dismissed lightly" : "not dismissed lightly")}");
        popup.Closed += reason =>
        {
            Log($"{_step}: popup of {Name(content)} closed: {reason}");
            Assert.False(popup.IsOpen);
            Assert.DoesNotContain(popup, Window.Popups);
            switch (_random.Next(3))
            {
                case 0:
                    React(content, "popup closed");
                    break;
                case 1:
                    Note($"dispose {Name(content)}");
                    Dispose(content);
                    break;
            }
        };
    }

    /// <summary>
    /// Shows a dialog over the window, now and then holding elements of any kind and buttons of the app's own, or answers
    /// or closes one open; an answer reacts as any handler, and a closed one is disposed now and then.
    /// </summary>
    private void ShowDialog()
    {
        if (!IsOpen || Window.Content is null) return;
        var open = Window.Popups.Select(p => p.Content.ChildCount > 0 ? p.Content.GetChild(0) : null).OfType<Dialog>().ToList();
        if (open.Count > 0 && _random.Next(2) == 0)
        {
            var shown = open[_random.Next(open.Count)];
            switch (_random.Next(3))
            {
                case 0:
                    Note($"confirm {Name(shown)}");
                    shown.Confirm();
                    break;
                case 1:
                    Note($"cancel {Name(shown)}");
                    shown.Cancel();
                    break;
                default:
                    Note($"close {Name(shown)}");
                    shown.Close();
                    break;
            }
            return;
        }
        var dialog = Track(new Dialog
        {
            Title = s_texts[_random.Next(s_texts.Length)],
            Message = _random.Next(2) == 0 ? "" : s_texts[_random.Next(s_texts.Length)],
            ConfirmText = _random.Next(4) == 0 ? null : s_texts[_random.Next(1, s_texts.Length)],
            IsDestructive = _random.Next(3) == 0,
            CancelsOnOutsidePress = _random.Next(2) == 0,
        });
        if (_random.Next(2) == 0) dialog.ConfirmButton.With(() => _count.Value % 2 == 0, static (b, v) => b.IsEnabled = v);
        dialog.Confirmed += () => React(dialog, "confirmed");
        dialog.Cancelled += () => React(dialog, "cancelled");
        dialog.Closed += reason =>
        {
            Log($"{_step}: {Name(dialog)} closed: {reason}");
            Assert.False(dialog.IsOpen);
            if (_random.Next(3) == 0)
            {
                Note($"dispose {Name(dialog)}");
                Dispose(dialog);
            }
        };
        _hosts.Add(dialog.Body);
        Note($"show {Name(dialog)}");
        _ = dialog.Show(Window);
        // Focus moving in runs handlers, which may have closed it already (and its window), or disposed it.
        if (!dialog.IsOpen) return;
        for (var i = _random.Next(3); i > 0; i--) AddTo(dialog.Body, NewElement(1));
        if (_random.Next(3) == 0) AddTo(dialog.ExtraButtons, Track(NewButton()));
        dialog.FocusFirst();
    }

    /// <summary>
    /// Opens a menu: a submenu of an item in a menu open, a menu button's (as a press or the keys would), or a menu at a
    /// point in any element or beside it (as a context menu opens), disposed once it has closed.
    /// </summary>
    private void OpenMenu()
    {
        var open = Window.Popups.Select(p => p.Content).OfType<Menu>().ToList();
        if (open.Count > 0 && _random.Next(2) == 0)
        {
            var menu = open[_random.Next(open.Count)];
            var items = menu.Entries.Children.ToArray().OfType<MenuItem>().Where(i => i.HasSubmenu).ToList();
            if (items.Count > 0)
            {
                var item = items[_random.Next(items.Count)];
                Note($"open the submenu of {Name(item)} in {Name(menu)}");
                menu.ShowSubmenu(item, highlightFirst: _random.Next(2) == 0);
                return;
            }
        }
        var buttons = TreeElements().OfType<MenuButton>().ToList();
        if (buttons.Count > 0 && _random.Next(2) == 0)
        {
            var button = buttons[_random.Next(buttons.Count)];
            Note($"open the menu of {Name(button)}");
            button.ShowMenu(highlightFirst: _random.Next(2) == 0);
            return;
        }
        var anchors = TreeElements();
        if (anchors.Count == 0) return;
        var anchor = anchors[_random.Next(anchors.Count)];
        if (_random.Next(2) == 0)
        {
            // Its context menu, or its ancestors', as the keys or assistive technology ask for it.
            Note($"show the context menu for {Name(anchor)}: {Window.ShowContextMenu(anchor, _random.Next(2) == 0 ? new Point(Next(0, 40), Next(0, 30)) : null, _random.Next(2) == 0)}");
            return;
        }
        var made = NewMenu(0);
        Point? at = _random.Next(2) == 0 ? new Point(Next(-10, 80), Next(-10, 60)) : null;
        Note($"open {Name(made)} at {Name(anchor)}{(at is { } p ? $" {p}" : "")}");
        var window = Window;
        made.Closed += reason =>
        {
            Log($"{_step}: {Name(made)} closed: {reason}");
            window.Dispatcher.Post(made.Dispose);
        };
        _ = made.Open(anchor, (PopupPlacement)_random.Next(4), at, highlightFirst: _random.Next(2) == 0, holdsAnchorFocus: _random.Next(3) == 0);
    }

    private void RequestClose()
    {
        _cancelClose = _random.Next(3) != 0;
        _ui.View.RequestClose();
    }

    public void Dispose() => _ui.Dispose();

    private float Next(float min, float max) => min + (_random.NextSingle() * (max - min));
}
