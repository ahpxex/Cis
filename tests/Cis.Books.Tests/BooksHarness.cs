using Cis.Books.Reading;
using Cis.Books.Tests.Online;
using Cis.Platform;
using Cis.Platform.Headless;
using Cis.UI;
using Cis.UI.Testing;

namespace Cis.Books.Tests;

/// <summary>
/// The app launched on the headless platform in the repository's test fonts, over a library in a folder of its own,
/// with every frame checked (damage, scene lifetime, accessibility, layout), and a user's way of looking at it: by what
/// assistive technology reads.
/// </summary>
internal sealed class BooksHarness : IDisposable
{
    /// <param name="http">The servers the app reaches, in memory: by default none answers, so a test never reaches the network.</param>
    /// <param name="checkFrames">Whether to check every frame (damage, scene lifetime, accessibility, layout); off for tests
    /// that measure time or allocations, as checking takes both and reading the accessibility tree makes its nodes.</param>
    /// <param name="weights">Whether the sans-serif face is the variable one, with every weight (the default has one).</param>
    /// <param name="opened">Files the app is launched to open, as the Finder launches it with them (the system tells it once it has launched).</param>
    /// <param name="secrets">The user's keychain, in memory: one given to several runs keeps what one kept for the next; a new one by default.</param>
    /// <param name="hasSecrets">Whether the system keeps secrets at all.</param>
    public BooksHarness(string folder, IReadOnlyList<string>? imports = null, Size? size = null, ColorScheme colorScheme = ColorScheme.Light,
        HttpMessageHandler? http = null, bool checkFrames = true, bool weights = false, IReadOnlyList<string>? opened = null,
        HeadlessSecretStore? secrets = null, bool hasSecrets = true)
    {
        Platform = new HeadlessPlatform(TestSystemFonts.With(new HeadlessOptions
        {
            CheckDamage = checkFrames,
            CheckSceneLifetime = checkFrames,
            CheckAccessibility = checkFrames,
            StartTime = new DateTimeOffset(2026, 12, 9, 12, 0, 0, TimeSpan.Zero),
            ColorScheme = colorScheme,
            Secrets = hasSecrets ? secrets ?? new() : null,
        }, weights ? TestSystemFonts.SansWeights : TestSystemFonts.Sans, [TestSystemFonts.Cjk]));
        App = new BooksApp(folder, imports, http ?? new FakeHttp((_, _) => Task.FromException<HttpResponseMessage>(new HttpRequestException("No network in tests."))));
        if (opened is not null) Platform.OpenFiles([.. opened]);
        Platform.Launch(App);
        View = Platform.Views[^1];
        if (size is { } given) View.Resize(given);
        View.SetFocus(true);
        // Frames a refresh interval apart, so what slides gets there.
        Session = new WindowSession(Platform, View, App.MainWindow!, FramePacing.RefreshInterval, auditLayout: checkFrames, frameLimit: 60);
        Frames();
    }

    public HeadlessPlatform Platform { get; }

    public BooksApp App { get; }

    public AppState State => App.State!;

    public HeadlessView View { get; }

    /// <summary>The window's frames, checks and waits.</summary>
    public WindowSession Session { get; }

    /// <summary>Finds things in the window by what assistive technology reads, and sends it input as a user does.</summary>
    public WindowDriver Driver => Session.Driver;

    /// <summary>Runs the app's work until <paramref name="task"/> is done, then produces the frames it asks for.</summary>
    public void WaitFor(Task task) => Session.WaitFor(task);

    /// <summary>
    /// Produces frames, a display's refresh interval apart (so what slides gets there), until none is asked for, then
    /// checks the idle window's accessibility tree and layout.
    /// </summary>
    public void Frames() => Session.Frames();

    /// <summary>
    /// Starts <paramref name="work"/> on the UI thread, as the app's own events do (so the code after each of its
    /// <c>await</c>s carries on there), and waits for it as <see cref="WaitFor"/> does.
    /// </summary>
    public void Do(Func<Task> work) => Session.Do(work);

    /// <summary>Runs the app's work until <paramref name="condition"/> holds, then produces the frames it asks for.</summary>
    public void WaitUntil(Func<bool> condition, [System.Runtime.CompilerServices.CallerArgumentExpression(nameof(condition))] string? expression = null) =>
        Session.WaitUntil(condition, expression);

    /// <summary>The one node read as <paramref name="label"/>, of <paramref name="role"/> if given.</summary>
    public IAccessibilityNode Find(string label, AccessibilityRole? role = null) => Driver.Find(label, role);

    /// <summary>Moves to the middle of the node read as <paramref name="label"/> and clicks it.</summary>
    public void Click(string label, AccessibilityRole? role = null)
    {
        Driver.Click(label, role);
        Frames();
    }

    /// <summary>Moves to <paramref name="point"/>, in the view's logical coordinates, and clicks there.</summary>
    public void Click(Point point)
    {
        Driver.MoveTo(point);
        Driver.Click(point);
        Frames();
    }

    /// <summary>Moves the mouse to <paramref name="point"/>, in the view's logical coordinates, pressing nothing.</summary>
    public void MovePointer(Point point)
    {
        Driver.MoveTo(point);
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
    public string Footer() => Driver.Find(node => node.Label?.StartsWith("Page ", StringComparison.Ordinal) == true, "the footer (\"Page …\")").Label!;

    /// <summary>Presses and releases <paramref name="key"/>; returns whether the window used the key down.</summary>
    public bool Press(Key key, KeyModifiers modifiers = KeyModifiers.None)
    {
        var used = Driver.Press(key, modifiers);
        Frames();
        return used;
    }

    /// <summary>Every node in the window's accessibility tree, parents before their children.</summary>
    public List<IAccessibilityNode> Nodes() => Driver.Nodes();

    public bool Has(string label) => Driver.Has(label);

    /// <summary>The labels of the books on the shelf: what reads as list items, but the sidebar's places.</summary>
    public List<string?> Books()
    {
        var places = Find("Places", AccessibilityRole.List);
        return [.. Nodes().Where(node => node.Role == AccessibilityRole.ListItem && node.Parent != places).Select(node => node.Label)];
    }

    /// <summary>The sidebar's places, each read with its count if it has one: "All Books, 4".</summary>
    public List<string?> Places()
    {
        var places = Find("Places", AccessibilityRole.List);
        return [.. Nodes().Where(node => node.Role == AccessibilityRole.ListItem && node.Parent == places).Select(node => node.Label)];
    }

    /// <summary>The shelf or catalog <paramref name="name"/> in the sidebar, read with its count if it has one.</summary>
    public IAccessibilityNode Place(string name) =>
        Driver.Find(node => node.Role == AccessibilityRole.ListItem && node.Label is { } label && (label == name || label.StartsWith(name + ", ", StringComparison.Ordinal)),
            $"the place \"{name}\" in the sidebar");

    /// <summary>Shows the shelf or catalog <paramref name="name"/>, as a click on it in the sidebar does.</summary>
    public void Show(string name)
    {
        Driver.Click(Place(name));
        Frames();
    }

    /// <summary>Puts the books in the order <paramref name="order"/> ("Title"), as a click on it beside the shelf's name does.</summary>
    public void SortBy(string order) => Click(order, AccessibilityRole.RadioButton);

    /// <summary>
    /// Closes the window and ends the app as a real one ends, which waits for the library to finish its work and close,
    /// so its files can go.
    /// </summary>
    public void Dispose()
    {
        if (!View.IsClosed) View.Dispose();
        Platform.Exit();
    }
}
