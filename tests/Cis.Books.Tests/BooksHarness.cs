using Cis.Books.Reading;
using Cis.Books.Tests.Online;
using Cis.Platform;
using Cis.Platform.Headless;
using Cis.Testing;
using Cis.Text;

namespace Cis.Books.Tests;

/// <summary>
/// The app launched on the headless platform in the repository's test fonts, over a library in a folder of its own,
/// with every frame checked (damage, scene lifetime, accessibility), and a user's way of looking at it: by what
/// assistive technology reads.
/// </summary>
internal sealed class BooksHarness : IDisposable
{
    private static readonly SystemFont s_sans = Font("NotoSans-Subset.ttf", "Noto Sans");
    private static readonly SystemFont s_cjk = Font("NotoSansCJKsc-Subset.otf", "Noto Sans CJK SC");
    // Every weight, in fewer characters (ASCII and Latin-1): for tests that show text of more than one weight.
    private static readonly SystemFont s_sansWeights = Font("NotoSans-VF-Subset.ttf", "Noto Sans");

    /// <param name="http">The servers the app reaches, in memory: by default none answers, so a test never reaches the network.</param>
    /// <param name="checkFrames">Whether to check every frame (damage, scene lifetime, accessibility); off for tests
    /// that measure time or allocations, as checking takes both and reading the accessibility tree makes its nodes.</param>
    /// <param name="weights">Whether the sans-serif face is the variable one, with every weight (the default has one).</param>
    public BooksHarness(string folder, IReadOnlyList<string>? imports = null, Size? size = null, ColorScheme colorScheme = ColorScheme.Light,
        HttpMessageHandler? http = null, bool checkFrames = true, bool weights = false)
    {
        var sans = weights ? s_sansWeights : s_sans;
        Platform = new HeadlessPlatform(new HeadlessOptions
        {
            Fonts = [sans, s_cjk],
            InterfaceFont = sans,
            FallbackFonts = [s_cjk],
            CheckDamage = checkFrames,
            CheckSceneLifetime = checkFrames,
            CheckAccessibility = checkFrames,
            StartTime = new DateTimeOffset(2026, 12, 9, 12, 0, 0, TimeSpan.Zero),
            ColorScheme = colorScheme,
        });
        App = new BooksApp(folder, imports, http ?? new FakeHttp((_, _) => Task.FromException<HttpResponseMessage>(new HttpRequestException("No network in tests."))));
        Platform.Launch(App);
        View = Platform.Views[^1];
        if (size is { } given) View.Resize(given);
        View.SetFocus(true);
        Frames();
    }

    public HeadlessPlatform Platform { get; }

    public BooksApp App { get; }

    public AppState State => App.State!;

    public HeadlessView View { get; }

    /// <summary>Runs the app's work until <paramref name="task"/> is done, then produces the frames it asks for.</summary>
    public void WaitFor(Task task)
    {
        Platform.RunUntil(() => task.IsCompleted);
        task.GetAwaiter().GetResult();
        Frames();
    }

    /// <summary>
    /// Produces frames, a display's refresh interval apart (so what slides gets there), until none is asked for, then
    /// checks the idle window's accessibility tree.
    /// </summary>
    public void Frames()
    {
        var count = 0;
        while (Platform.RenderFrames() > 0)
        {
            if (++count > 60) throw new InvalidOperationException("The window kept asking for frames.");
            Platform.AdvanceTime(Platform.Options.RefreshInterval);
        }
        View.CheckAccessibility();
        if (Platform.Options.CheckAccessibility && !View.IsClosed) CheckLayout();
    }

    /// <summary>Fails if the window, as last laid out, has layout problems (see <see cref="UI.Window.AuditLayout"/>), describing it.</summary>
    public void CheckLayout()
    {
        var window = App.MainWindow!;
        if (window.AuditLayout().Count > 0) Assert.Fail($"The window's layout has problems:\n{window.DescribeLayout()}");
    }

    /// <summary>
    /// Starts <paramref name="work"/> on the UI thread, as the app's own events do (so the code after each of its
    /// <c>await</c>s carries on there), and waits for it as <see cref="WaitFor"/> does.
    /// </summary>
    public void Do(Func<Task> work)
    {
        Task? started = null;
        Platform.Dispatcher.Post(() => started = work());
        Platform.RunUntil(() => started is { IsCompleted: true });
        started!.GetAwaiter().GetResult();
        Frames();
    }

    /// <summary>Runs the app's work until <paramref name="condition"/> holds, then produces the frames it asks for.</summary>
    public void WaitUntil(Func<bool> condition)
    {
        Platform.RunUntil(condition);
        Frames();
    }

    /// <summary>The one node read as <paramref name="label"/>, of <paramref name="role"/> if given.</summary>
    public IAccessibilityNode Find(string label, AccessibilityRole? role = null) =>
        Assert.Single(Nodes(), node => node.Label == label && (role is null || node.Role == role));

    /// <summary>Clicks the middle of the node read as <paramref name="label"/>.</summary>
    public void Click(string label, AccessibilityRole? role = null) => Click(Find(label, role).Bounds.Center);

    /// <summary>Clicks at <paramref name="point"/>, in the view's logical coordinates.</summary>
    public void Click(Point point)
    {
        // As a mouse does: it comes to the place, then presses.
        Pointer(PointerEventKind.Move, point, PointerButtons.None);
        Pointer(PointerEventKind.Down, point, PointerButtons.Primary);
        Pointer(PointerEventKind.Up, point, PointerButtons.None);
        Frames();
    }

    /// <summary>Moves the mouse to <paramref name="point"/>, in the view's logical coordinates, pressing nothing.</summary>
    public void MovePointer(Point point)
    {
        Pointer(PointerEventKind.Move, point, PointerButtons.None);
        Frames();
    }

    /// <summary>Clicks the book titled <paramref name="title"/> on the shelf, and waits for its first page.</summary>
    public ReadingSession OpenFromShelf(string title)
    {
        Click(title, AccessibilityRole.ListItem);
        WaitUntil(() => State.Reading.Peek()?.Shown.Peek() is not null);
        return State.Reading.Peek()!;
    }

    /// <summary>The page, as read: the book's text area, labelled with its title.</summary>
    public IAccessibilityNode Page(string title) => Find(title, AccessibilityRole.TextArea);

    /// <summary>What the footer says, below the page.</summary>
    public string Footer() => Assert.Single(Nodes(), node => node.Label?.StartsWith("Page ", StringComparison.Ordinal) == true).Label!;

    /// <summary>Presses and releases <paramref name="key"/>; returns whether the window used the key down.</summary>
    public bool Press(Key key, KeyModifiers modifiers = KeyModifiers.None)
    {
        var used = View.SendKey(new KeyEvent(KeyEventKind.Down, key, key, modifiers, false, Platform.Time));
        if (View.IsFocused) View.SendKey(new KeyEvent(KeyEventKind.Up, key, key, modifiers, false, Platform.Time));
        Frames();
        return used;
    }

    private void Pointer(PointerEventKind kind, Point at, PointerButtons buttons)
    {
        var move = kind == PointerEventKind.Move;
        View.SendPointer(new PointerEvent(kind, PointerType.Mouse, 1, at, buttons, move ? PointerButtons.None : PointerButtons.Primary, KeyModifiers.None,
            move ? 0 : 0.5f, Platform.Time, move ? 0 : 1));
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

    private static void Walk(IAccessibilityNode node, List<IAccessibilityNode> nodes)
    {
        nodes.Add(node);
        var children = new List<IAccessibilityNode>();
        node.GetChildren(children);
        foreach (var child in children) Walk(child, nodes);
    }

    public bool Has(string label) => Nodes().Any(node => node.Label == label);

    /// <summary>The labels of what reads as list items: the books on the shelf.</summary>
    public List<string?> Books() => [.. Nodes().Where(node => node.Role == AccessibilityRole.ListItem).Select(node => node.Label)];

    /// <summary>Closes the window and waits for the library to close, so its files can go.</summary>
    public void Dispose()
    {
        if (!View.IsClosed) View.Dispose();
        if (App.State is { Closed: { } closed }) Platform.RunUntil(() => closed.IsCompleted);
    }

    private static SystemFont Font(string file, string family) =>
        new(TestFonts.Font(file), FontFile.Load(TestFonts.Font(file)).Faces[0].PostScriptName, family);
}
