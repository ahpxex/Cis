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

    public TodoHarness(TodoList? list = null)
    {
        Platform = new HeadlessPlatform(new HeadlessOptions
        {
            Fonts = [s_sans, s_arabic, s_cjk],
            InterfaceFont = s_sans,
            FallbackFonts = [s_arabic, s_cjk],
            CheckDamage = true,
            CheckSceneLifetime = true,
            CheckAccessibility = true,
        });
        App = new TodoApp(list ?? new TodoList());
        Platform.Launch(App);
        View = Platform.Views[^1];
        View.SetFocus(true);
        Frames();
    }

    public HeadlessPlatform Platform { get; }

    public TodoApp App { get; }

    public TodoList List => App.List;

    public HeadlessView View { get; }

    /// <summary>Produces frames until none is asked for, then checks the idle window's accessibility tree.</summary>
    public void Frames()
    {
        var count = 0;
        while (Platform.RenderFrames() > 0)
        {
            if (++count > 20) throw new InvalidOperationException("The window kept asking for frames.");
        }
        View.CheckAccessibility();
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
