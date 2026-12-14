using Cis.Graphics;
using Cis.Platform;
using Cis.Platform.Headless;
using Cis.Testing;
using Cis.Text;
using Cis.UI.Testing;
using Cis.UI.Testing.Xunit;

[assembly: CisSessions]

namespace Cis.UI.Tests;

/// <summary>
/// A window on the headless platform, with every frame checked (its damage against a full redraw, that producing it
/// left the scene before alone for the renderer that may still be drawing it, and its layout), and the input a user
/// would give it, through the window driver. Its system fonts are the repository's test fonts (Noto Sans, falling back
/// to Arabic and CJK subsets), unless the options give others.
/// </summary>
internal sealed class UIHarness : IDisposable
{
    /// <param name="checkFrames">
    /// Whether to check every frame's damage, the previous scene's lifetime, its layout, and that every change to the
    /// accessibility tree was told (which reads the tree, so the window builds it); turn it off only to measure the
    /// window's own cost.
    /// </param>
    /// <param name="auditLayout">
    /// Whether every frame's layout is audited (<see cref="Window.AuditLayout"/>), as it is by default when frames are
    /// checked; turn it off only for a test that means its elements to overflow, and say why there.
    /// </param>
    /// <param name="firstFrames">Whether opening produces the first frames; off for a test of the window before them.</param>
    public UIHarness(Element? content = null, Size? size = null, HeadlessOptions? options = null, bool checkFrames = true, bool? auditLayout = null,
        bool firstFrames = true)
        : this(new Window { InitialSize = size ?? new Size(200, 150), Content = content }, options, checkFrames, auditLayout, firstFrames)
    {
    }

    /// <summary>Opens <paramref name="window"/> (one the <c>Window</c> function made, say), and produces its first frames.</summary>
    public UIHarness(Window window, HeadlessOptions? options = null, bool checkFrames = true, bool? auditLayout = null, bool firstFrames = true)
    {
        options ??= new HeadlessOptions();
        if (options.Fonts.Count == 0) options = TestSystemFonts.With(options);
        Ui = AppSession.Open(window, new AppSessionOptions { Platform = options, CheckFrames = checkFrames, AuditLayout = auditLayout, FirstFrames = firstFrames });
    }

    /// <summary>The session the window is open in: its platform, frames, checks, waits, locators and trace.</summary>
    public AppSession Ui { get; }

    public HeadlessPlatform Platform => Ui.Platform;

    public FontLibrary Fonts => Ui.Fonts!;

    public Window Window => Ui.Window;

    public HeadlessView View => Ui.View;

    /// <summary>The window's frames, checks and waits.</summary>
    public WindowSession Session => Ui.Session;

    /// <summary>Finds things in the window by what assistive technology reads, and sends it input as a user does.</summary>
    public WindowDriver Driver => Ui.Driver;

    /// <summary>
    /// Produces frames until none is requested, all at the same moment; returns how many there were. When checking
    /// frames, the idle window's accessibility tree and layout are then checked too.
    /// </summary>
    public int Frames() => Session.Frames();

    /// <summary>Produces frames <paramref name="step"/> apart (40 ms) until none is requested: lets what moves by itself run its course.</summary>
    public void Settle(double step = 40) => Session.Settle(TimeSpan.FromMilliseconds(step));

    /// <summary>Fails if the window, as last laid out, has layout problems (see <see cref="Window.AuditLayout"/>), describing it.</summary>
    public void CheckLayout() => Session.CheckLayout();

    /// <summary>
    /// Sends a pointer event as it is given, for what the window driver's mouse doesn't make: pens, touches, other
    /// pointers, a button's state given outright.
    /// </summary>
    /// <param name="clicks">For a press or release, which press in a row it is (see <see cref="PointerEvent.ClickCount"/>).</param>
    public void Pointer(PointerEventKind kind, float x, float y, PointerButtons buttons = PointerButtons.None,
        PointerButtons changed = PointerButtons.None, long id = 1, PointerType type = PointerType.Mouse,
        KeyModifiers modifiers = KeyModifiers.None, int clicks = 1) =>
        View.SendPointer(new PointerEvent(kind, type, id, new Point(x, y), buttons, changed, modifiers, 0.5f, Platform.Time,
            kind is PointerEventKind.Down or PointerEventKind.Up ? clicks : 0));

    /// <summary>Moves the mouse, with whatever buttons the driver holds down; another pointer (an id or type given) goes as given.</summary>
    public void Move(float x, float y, long id = 1, PointerType type = PointerType.Mouse, PointerButtons buttons = PointerButtons.None)
    {
        if (id == 1 && type == PointerType.Mouse) Driver.MoveTo(new Point(x, y));
        else Pointer(PointerEventKind.Move, x, y, buttons, PointerButtons.None, id, type);
    }

    public void Down(float x, float y, long id = 1, PointerType type = PointerType.Mouse, KeyModifiers modifiers = KeyModifiers.None,
        int clicks = 1)
    {
        if (id == 1 && type == PointerType.Mouse) Driver.Down(new Point(x, y), modifiers: modifiers, clickCount: clicks);
        else Pointer(PointerEventKind.Down, x, y, PointerButtons.Primary, PointerButtons.Primary, id, type, modifiers, clicks);
    }

    public void Up(float x, float y, long id = 1, PointerType type = PointerType.Mouse, KeyModifiers modifiers = KeyModifiers.None,
        int clicks = 1)
    {
        if (id == 1 && type == PointerType.Mouse) Driver.Up(new Point(x, y), modifiers: modifiers, clickCount: clicks);
        else Pointer(PointerEventKind.Up, x, y, PointerButtons.None, PointerButtons.Primary, id, type, modifiers, clicks);
    }

    /// <summary>
    /// Presses and releases the primary button, without moving there first; <paramref name="clicks"/> 2 makes it the
    /// second click of a double click. A window the press closes gets no release.
    /// </summary>
    public void Click(float x, float y, KeyModifiers modifiers = KeyModifiers.None, int clicks = 1) =>
        Driver.Click(new Point(x, y), modifiers, clicks);

    /// <summary>
    /// Presses and releases <paramref name="key"/>; returns whether the window used the key down. A window the press
    /// closes or leaves without focus gets no release, as a real view gets no key events then.
    /// </summary>
    public bool Press(Key key, KeyModifiers modifiers = KeyModifiers.None) => Driver.Press(key, modifiers);

    public void Dispose() => Ui.Dispose();
}

/// <summary>An element for tests: a size to ask for, a fill to draw, children anyone can add, and counters of its work.</summary>
internal sealed class TestBox : Element
{
    private Size _size;
    private Color? _fill;

    public TestBox(float width = 0, float height = 0, Color? fill = null)
    {
        _size = new Size(width, height);
        _fill = fill;
    }

    public Size ContentSize
    {
        get => _size;
        set
        {
            _size = value;
            InvalidateMeasure();
        }
    }

    public Color? Fill
    {
        get => _fill;
        set
        {
            _fill = value;
            InvalidateVisual();
        }
    }

    public int Measures { get; private set; }

    public int Renders { get; private set; }

    public int Arranges { get; private set; }

    /// <summary>Called while measuring, inside the measure's tracking: read signals here to measure with them.</summary>
    public Func<Size>? MeasureWith { get; set; }

    /// <summary>Called while drawing, inside the drawing's tracking.</summary>
    public Action<DrawingContext>? RenderWith { get; set; }

    public new void AddChild(Element child) => base.AddChild(child);

    public new void InsertChild(int index, Element child) => base.InsertChild(index, child);

    public new void RemoveChildAt(int index) => base.RemoveChildAt(index);

    public new bool RemoveChild(Element child) => base.RemoveChild(child);

    /// <summary>
    /// Records the element's input in <paramref name="log"/> as "name event", for every event and hook; listening to
    /// pointer events makes the element hit-testable.
    /// </summary>
    public TestBox Listen(List<string> log, string name, bool handle = false)
    {
        _log = log;
        _name = name;
        PointerDown += e => Record(e, "down", handle);
        PointerMove += e => Record(e, "move", handle);
        PointerUp += e => Record(e, "up", handle);
        KeyDown += e => Record(e, $"key {e.Key}", handle);
        Scroll += e => Record(e, "scroll", handle);
        return this;
    }

    private List<string>? _log;
    private string _name = "";

    private void Record(RoutedEventArgs e, string what, bool handle)
    {
        _log!.Add($"{_name} {what}");
        e.Handled = handle;
    }

    /// <summary>Runs when the element is told it lost the pointer it held, after it is logged: as a control's handler would.</summary>
    public Action? Canceled { get; set; }

    protected internal override void OnPointerCancel(PointerEventArgs e)
    {
        _log?.Add($"{_name} cancel");
        Canceled?.Invoke();
    }

    protected internal override void OnGotFocus() => _log?.Add($"{_name} got focus");

    protected internal override void OnLostFocus() => _log?.Add($"{_name} lost focus");

    protected override Size MeasureOverride(Size available)
    {
        Measures++;
        var children = base.MeasureOverride(available);
        var own = MeasureWith?.Invoke() ?? _size;
        return Size.Max(children, own);
    }

    protected override void ArrangeOverride(Rect content)
    {
        Arranges++;
        base.ArrangeOverride(content);
    }

    protected override void OnRender(DrawingContext context)
    {
        Renders++;
        if (_fill is { } fill) context.FillRectangle(new Rect(0, 0, Bounds.Width, Bounds.Height), fill);
        RenderWith?.Invoke(context);
    }
}
