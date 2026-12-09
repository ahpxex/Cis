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

    public BooksHarness(string folder, IReadOnlyList<string>? imports = null)
    {
        Platform = new HeadlessPlatform(new HeadlessOptions
        {
            Fonts = [s_sans, s_cjk],
            InterfaceFont = s_sans,
            FallbackFonts = [s_cjk],
            CheckDamage = true,
            CheckSceneLifetime = true,
            CheckAccessibility = true,
            StartTime = new DateTimeOffset(2026, 12, 9, 12, 0, 0, TimeSpan.Zero),
        });
        App = new BooksApp(folder, imports);
        Platform.Launch(App);
        View = Platform.Views[^1];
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
