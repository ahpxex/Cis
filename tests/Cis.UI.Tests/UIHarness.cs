using Cis.Graphics;
using Cis.Platform;
using Cis.Platform.Headless;
using Cis.Testing;
using Cis.Text;

namespace Cis.UI.Tests;

/// <summary>
/// A window on the headless platform, with every frame checked (its damage against a full redraw, and that producing
/// it left the scene before alone for the renderer that may still be drawing it), and the input a user would give it. Its system fonts are the repository's test fonts (Noto Sans, falling back to Arabic and CJK
/// subsets), unless the options give others.
/// </summary>
internal sealed class UIHarness : IDisposable
{
    private static readonly SystemFont s_sans = Font("NotoSans-Subset.ttf", "Noto Sans");
    private static readonly SystemFont s_arabic = Font("NotoSansArabic-Subset.ttf", "Noto Sans Arabic");
    private static readonly SystemFont s_cjk = Font("NotoSansCJKsc-Subset.otf", "Noto Sans CJK SC");

    /// <param name="checkFrames">
    /// Whether to check every frame's damage, the previous scene's lifetime, and that every change to the accessibility
    /// tree was told (which reads the tree, so the window builds it); turn it off only to measure the window's own cost.
    /// </param>
    /// <param name="auditLayout">
    /// Whether the idle window's layout is audited (<see cref="Window.AuditLayout"/>) after <see cref="Frames"/>, as it
    /// is by default when frames are checked; turn it off only for a test that means its elements to overflow, and say
    /// why there.
    /// </param>
    public UIHarness(Element? content = null, Size? size = null, HeadlessOptions? options = null, bool checkFrames = true, bool? auditLayout = null)
        : this(new Window { InitialSize = size ?? new Size(200, 150), Content = content }, options, checkFrames, auditLayout)
    {
    }

    /// <summary>Opens <paramref name="window"/> (one the <c>Window</c> function made, say).</summary>
    public UIHarness(Window window, HeadlessOptions? options = null, bool checkFrames = true, bool? auditLayout = null)
    {
        _auditLayout = auditLayout ?? checkFrames;
        options ??= new HeadlessOptions();
        if (options.Fonts.Count == 0) options = options with { Fonts = [s_sans, s_arabic, s_cjk], InterfaceFont = s_sans, FallbackFonts = [s_arabic, s_cjk] };
        Platform = new HeadlessPlatform(options with { CheckDamage = checkFrames, CheckSceneLifetime = checkFrames, CheckAccessibility = checkFrames });
        Fonts = new FontLibrary(new SystemFontSource(Platform.Fonts));
        Window = window;
        Window.Open(Platform, Fonts);
        View = Platform.Views[^1];
        View.SetFocus(true);
    }

    private readonly bool _auditLayout;

    private static SystemFont Font(string file, string family) =>
        new(TestFonts.Font(file), FontFile.Load(TestFonts.Font(file)).Faces[0].PostScriptName, family);

    public HeadlessPlatform Platform { get; }

    public FontLibrary Fonts { get; }

    public Window Window { get; }

    public HeadlessView View { get; }

    /// <summary>
    /// Produces frames until none is requested; returns how many there were. When checking frames, the idle window's
    /// accessibility tree is then checked too, which catches changes told to nobody that ask for no frame.
    /// </summary>
    public int Frames()
    {
        var count = 0;
        while (Platform.RenderFrames() > 0)
        {
            if (++count > 20) throw new InvalidOperationException("The window kept asking for frames.");
        }
        if (Platform.Options.CheckAccessibility && !View.IsClosed) View.CheckAccessibility();
        if (_auditLayout && !View.IsClosed) CheckLayout();
        return count;
    }

    /// <summary>Fails if the window, as last laid out, has layout problems (see <see cref="Window.AuditLayout"/>), describing it.</summary>
    public void CheckLayout()
    {
        if (Window.AuditLayout().Count > 0) Assert.Fail($"The window's layout has problems:\n{Window.DescribeLayout()}");
    }

    /// <param name="clicks">For a press or release, which press in a row it is (see <see cref="PointerEvent.ClickCount"/>).</param>
    public void Pointer(PointerEventKind kind, float x, float y, PointerButtons buttons = PointerButtons.None,
        PointerButtons changed = PointerButtons.None, long id = 1, PointerType type = PointerType.Mouse,
        KeyModifiers modifiers = KeyModifiers.None, int clicks = 1) =>
        View.SendPointer(new PointerEvent(kind, type, id, new Point(x, y), buttons, changed, modifiers, 0.5f, Platform.Time,
            kind is PointerEventKind.Down or PointerEventKind.Up ? clicks : 0));

    public void Move(float x, float y, long id = 1, PointerType type = PointerType.Mouse, PointerButtons buttons = PointerButtons.None) =>
        Pointer(PointerEventKind.Move, x, y, buttons, PointerButtons.None, id, type);

    public void Down(float x, float y, long id = 1, PointerType type = PointerType.Mouse, KeyModifiers modifiers = KeyModifiers.None,
        int clicks = 1) =>
        Pointer(PointerEventKind.Down, x, y, PointerButtons.Primary, PointerButtons.Primary, id, type, modifiers, clicks);

    public void Up(float x, float y, long id = 1, PointerType type = PointerType.Mouse, KeyModifiers modifiers = KeyModifiers.None,
        int clicks = 1) =>
        Pointer(PointerEventKind.Up, x, y, PointerButtons.None, PointerButtons.Primary, id, type, modifiers, clicks);

    /// <summary>
    /// Presses and releases the primary button; <paramref name="clicks"/> 2 makes it the second click of a double click.
    /// A window the press closes gets no release, as a closed view gets no events.
    /// </summary>
    public void Click(float x, float y, KeyModifiers modifiers = KeyModifiers.None, int clicks = 1)
    {
        Down(x, y, modifiers: modifiers, clicks: clicks);
        if (!View.IsClosed) Up(x, y, modifiers: modifiers, clicks: clicks);
    }

    /// <summary>
    /// Presses and releases <paramref name="key"/>; returns whether the window used the key down. A window the press
    /// closes or leaves without focus gets no release, as a real view gets no key events then.
    /// </summary>
    public bool Press(Key key, KeyModifiers modifiers = KeyModifiers.None)
    {
        var used = View.SendKey(new KeyEvent(KeyEventKind.Down, key, key, modifiers, false, Platform.Time));
        if (!View.IsClosed && View.IsFocused) View.SendKey(new KeyEvent(KeyEventKind.Up, key, key, modifiers, false, Platform.Time));
        return used;
    }

    public void Dispose()
    {
        if (!View.IsClosed) View.Dispose();
    }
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
