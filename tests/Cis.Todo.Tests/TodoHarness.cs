using Cis.Platform;
using Cis.Platform.Headless;
using Cis.Testing;
using Cis.Text;

namespace Cis.Todo.Tests;

/// <summary>
/// The todo app launched on the headless platform in the repository's test fonts, with every frame checked (damage
/// against a full redraw, the scene before left alone, every accessibility change told), and a user's way of using it:
/// finding what is on screen by what assistive technology reads it as, clicking it, typing and pressing keys.
/// </summary>
internal sealed class TodoHarness : IDisposable
{
    private static readonly SystemFont s_sans = Font("NotoSans-Subset.ttf", "Noto Sans");
    private static readonly SystemFont s_arabic = Font("NotoSansArabic-Subset.ttf", "Noto Sans Arabic");
    private static readonly SystemFont s_cjk = Font("NotoSansCJKsc-Subset.otf", "Noto Sans CJK SC");

    private readonly bool _checkFrames;

    /// <summary>The day the tests are set on: a Wednesday.</summary>
    public static readonly DateOnly Today = new(2026, 12, 9);

    /// <summary>A store on <see cref="Today"/> at noon, whose clock moves a minute each time it is read (so ticks are ordered).</summary>
    public static TodoStore NewStore()
    {
        var now = new DateTimeOffset(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);
        return new TodoStore(Today, () => now = now.AddMinutes(1));
    }

    /// <summary>A store holding the app's sample data, on <see cref="Today"/>.</summary>
    public static TodoStore Sample()
    {
        var store = NewStore();
        SampleData.Fill(store);
        return store;
    }

    /// <summary>When the platform's clock starts: <see cref="Today"/> at noon, UTC (its local time zone).</summary>
    public static readonly DateTimeOffset StartTime = new(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);

    /// <param name="checkFrames">Whether to check every frame (damage, scene lifetime, accessibility); off for tests
    /// that measure allocations, as checking allocates and reading the accessibility tree makes its nodes.</param>
    /// <param name="followClock">Whether the app moves the day on with the platform's clock.</param>
    /// <param name="startTime">When the platform's clock starts: <see cref="StartTime"/> unless given.</param>
    public TodoHarness(TodoStore? store = null, Size? size = null, TodoStorage? storage = null, bool checkFrames = true,
        ColorScheme colorScheme = ColorScheme.Light, KeyBindingStyle keyBindings = KeyBindingStyle.Pc,
        bool followClock = false, DateTimeOffset? startTime = null)
    {
        Platform = new HeadlessPlatform(new HeadlessOptions
        {
            Fonts = [s_sans, s_arabic, s_cjk],
            InterfaceFont = s_sans,
            FallbackFonts = [s_arabic, s_cjk],
            ColorScheme = colorScheme,
            KeyBindings = keyBindings,
            CheckDamage = checkFrames,
            CheckSceneLifetime = checkFrames,
            CheckAccessibility = checkFrames,
            StartTime = startTime ?? StartTime,
        });
        App = new TodoApp(store ?? Sample(), storage, followClock);
        Platform.Launch(App);
        View = Platform.Views[^1];
        if (size is { } resized) View.Resize(resized);
        View.SetFocus(true);
        _checkFrames = checkFrames;
        Frames();
    }

    public HeadlessPlatform Platform { get; }

    /// <summary>The modifier of app shortcuts on the platform under test: Control, or Command with Apple's bindings.</summary>
    public KeyModifiers Shortcut => Platform.KeyBindings.ShortcutModifier();

    public TodoApp App { get; }

    public TodoStore Store => App.Store;

    public HeadlessView View { get; }

    /// <summary>Produces frames until none is asked for, then checks the idle window's accessibility tree.</summary>
    public void Frames()
    {
        if (!_checkFrames)
        {
            Frame();
            return;
        }
        var count = 0;
        while (Platform.RenderFrames() > 0)
        {
            if (++count > 20) throw new InvalidOperationException("The window kept asking for frames.");
        }
        View.CheckAccessibility();
        if (!View.IsClosed) CheckLayout();
    }

    /// <summary>Fails if the window, as last laid out, has layout problems (see <see cref="UI.Window.AuditLayout"/>), describing it.</summary>
    public void CheckLayout()
    {
        var window = App.MainWindow!;
        if (window.AuditLayout().Count > 0) Assert.Fail($"The window's layout has problems:\n{window.DescribeLayout()}");
    }

    /// <summary>Produces one frame, a refresh interval on, without checking anything (it runs inside allocation measurements).</summary>
    public void Frame()
    {
        Platform.AdvanceTime(Platform.Options.RefreshInterval);
        Platform.RenderFrames();
    }

    /// <summary>Scrolls by <paramref name="dy"/> with the pointer at (<paramref name="x"/>, <paramref name="y"/>), as a trackpad does.</summary>
    public void Scroll(float x, float y, float dy) =>
        View.SendScroll(new ScrollEvent(new Point(x, y), new System.Numerics.Vector2(0, dy), ScrollUnit.Logical, GesturePhase.Changed,
            false, KeyModifiers.None, Platform.Time));

    /// <summary>Moves the pointer to (<paramref name="x"/>, <paramref name="y"/>) with no button down.</summary>
    public void Move(float x, float y)
    {
        Pointer(PointerEventKind.Move, x, y, PointerButtons.None, 0);
        Frames();
    }

    /// <summary>Every node in the window's accessibility tree, parents before their children.</summary>
    public List<IAccessibilityNode> Nodes()
    {
        var nodes = new List<IAccessibilityNode>();
        var children = new List<IAccessibilityNode>();
        View.Accessibility!.GetChildren(children);
        foreach (var child in children) Walk(child, nodes);
        return nodes;
    }

    /// <summary>The nodes with <paramref name="role"/>, by their labels, in order.</summary>
    public List<string?> Labels(AccessibilityRole role) => [.. Nodes().Where(node => node.Role == role).Select(node => node.Label)];

    /// <summary>The one node read as <paramref name="label"/>, of <paramref name="role"/> if given.</summary>
    public IAccessibilityNode Find(string label, AccessibilityRole? role = null) =>
        Assert.Single(Nodes(), node => node.Label == label && (role is null || node.Role == role));

    /// <summary>Whether a node is read as <paramref name="label"/>.</summary>
    public bool Has(string label) => Nodes().Any(node => node.Label == label);

    /// <summary>The titles of the reminders shown, top to bottom (a blank one reads as New Reminder).</summary>
    public List<string?> Rows() => Labels(AccessibilityRole.ListItem);

    /// <summary>The one node with the keyboard.</summary>
    public IAccessibilityNode Focused() => Assert.Single(Nodes(), node => node.States.HasFlag(AccessibilityStates.Focused));

    /// <summary>The title box of the reminder titled <paramref name="title"/>.</summary>
    public IAccessibilityNode TitleField(string title) =>
        Assert.Single(Nodes(), node => node.Label == "Title" && node.Value == title);

    /// <summary>Clicks the middle of <paramref name="node"/>.</summary>
    public void Click(IAccessibilityNode node) => Click(node.Bounds.Center.X, node.Bounds.Center.Y);

    /// <summary>Clicks the middle of the node read as <paramref name="label"/>; <paramref name="clicks"/> 2 makes it a double click's second.</summary>
    public void Click(string label, AccessibilityRole? role = null, int clicks = 1)
    {
        var center = Find(label, role).Bounds.Center;
        Click(center.X, center.Y, clicks);
    }

    public void Click(float x, float y, int clicks = 1)
    {
        if (clicks == 2) Click(x, y, 1);
        Pointer(PointerEventKind.Down, x, y, PointerButtons.Primary, clicks);
        Pointer(PointerEventKind.Up, x, y, PointerButtons.None, clicks);
        Frames();
    }

    /// <summary>Types <paramref name="text"/> into what has focus, as an input method would commit it.</summary>
    public void Type(string text)
    {
        View.SendText(text);
        Frames();
    }

    /// <summary>Presses and releases <paramref name="key"/>; returns whether the window used the key down.</summary>
    public bool Press(Key key, KeyModifiers modifiers = KeyModifiers.None)
    {
        var used = View.SendKey(new KeyEvent(KeyEventKind.Down, key, key, modifiers, false, Platform.Time));
        if (View.IsFocused) View.SendKey(new KeyEvent(KeyEventKind.Up, key, key, modifiers, false, Platform.Time));
        Frames();
        return used;
    }

    /// <summary>Replaces all of the focused text box's text with <paramref name="text"/>, as typing over a full selection does.</summary>
    public void Retype(string text)
    {
        View.SendText(text, new TextRange(0, View.TextInput!.Length));
        Frames();
    }

    public void Dispose()
    {
        if (!View.IsClosed) View.Dispose();
    }

    private void Pointer(PointerEventKind kind, float x, float y, PointerButtons buttons, int clicks) =>
        View.SendPointer(new PointerEvent(kind, PointerType.Mouse, 1, new Point(x, y), buttons, PointerButtons.Primary,
            KeyModifiers.None, 0.5f, Platform.Time, clicks));

    private static void Walk(IAccessibilityNode node, List<IAccessibilityNode> nodes)
    {
        nodes.Add(node);
        var children = new List<IAccessibilityNode>();
        node.GetChildren(children);
        foreach (var child in children) Walk(child, nodes);
    }

    private static SystemFont Font(string file, string family) =>
        new(TestFonts.Font(file), FontFile.Load(TestFonts.Font(file)).Faces[0].PostScriptName, family);
}
