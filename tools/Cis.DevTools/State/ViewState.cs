using Cis.Reactive;

namespace Cis.DevTools;

/// <summary>What the drawer under the elements and their details shows: what is the app's as a whole, not an element's.</summary>
public enum DrawerTab
{
    /// <summary>What the app wrote to its console.</summary>
    Console,

    /// <summary>The events log: connections, focus, windows, hot reloads, picks.</summary>
    Events,

    /// <summary>The frames the app makes, as a timeline, and why it asks for them.</summary>
    Frames,

    /// <summary>The app's process over time: CPU, memory, allocation and collections, the UI thread's wait, frames a second, threads.</summary>
    Performance,
}

/// <summary>
/// How DevTools' window is arranged: where its dividers are, which parts of an element's details are open, and what its
/// drawer shows and whether it is open. Made with the window and outside its content, as the <see cref="Inspector"/>
/// is, so a hot reload of DevTools keeps them; disposed with the window.
/// </summary>
public sealed class ViewState : IDisposable
{
    private readonly Inspector _inspector;

    public ViewState(Inspector inspector)
    {
        _inspector = inspector;
        // Made with the state, not by the block that first reads it: blocks come and go (the strip's actions with the tab).
        FilteredConsole = new(FilterConsole);
        ElementMatches = new(() => _inspector.Matches(ElementSearch.Value));
        // What the console shows counts as seen; the count left is what came while it didn't show.
        _consoleSeen = new(() =>
        {
            var written = _inspector.Console.ErrorsWritten;
            if (Tab.Value == DrawerTab.Console && DrawerOpen.Value) _errorsSeen.Value = written;
        });
        UnseenErrors = new(() => (int)Math.Min(int.MaxValue, _inspector.Console.ErrorsWritten - _errorsSeen.Value));
    }

    private readonly Signal<long> _errorsSeen = new(0);

    // Marks the console's lines seen while they show, for the state's life.
    private readonly Effect _consoleSeen;

    /// <summary>Stops following the console.</summary>
    public void Dispose() => _consoleSeen.Dispose();

    /// <summary>
    /// How many lines the app wrote to standard error while the console didn't show (another tab, or the drawer
    /// closed): what the console's tab counts in its badge.
    /// </summary>
    public Computed<int> UnseenErrors { get; }

    /// <summary>What the element tree is searched for: words in elements' types or names.</summary>
    public Signal<string> ElementSearch { get; } = new("");

    /// <summary>The elements matching <see cref="ElementSearch"/>, in the tree's order.</summary>
    public Computed<List<ElementNode>> ElementMatches { get; }

    /// <summary>The width of the details, beside the element tree, which takes the rest as the window grows.</summary>
    public Signal<float> DetailsWidth { get; } = new(420);

    /// <summary>The height of the drawer while it is open, under the elements, which take the rest as the window grows.</summary>
    public Signal<float> DrawerHeight { get; } = new(250);

    /// <summary>
    /// Whether the drawer shows what its tab holds, or only its tabs, the elements and details taking the window's
    /// height; a tab chosen opens it.
    /// </summary>
    public Signal<bool> DrawerOpen { get; } = new(true);

    /// <summary>What the drawer shows; change it with <see cref="Show"/>.</summary>
    public Signal<DrawerTab> Tab { get; } = new(DrawerTab.Console);

    /// <summary>Whether the details show the element's box, its bindings and its properties, or only their headings.</summary>
    public Signal<bool> BoxOpen { get; } = new(true);

    public Signal<bool> BindingsOpen { get; } = new(true);

    public Signal<bool> PropertiesOpen { get; } = new(true);

    /// <summary>The words the console's lines are filtered by (case aside); empty for all.</summary>
    public Signal<string> ConsoleFilter { get; } = new("");

    /// <summary>Whether the console shows only what the app wrote to standard error.</summary>
    public Signal<bool> ConsoleErrorsOnly { get; } = new(false);

    /// <summary>The console line clicked, shown in full under the list; null for none.</summary>
    public Signal<ConsoleEntry?> ConsoleLine { get; } = new(null);

    /// <summary>
    /// The console's lines matching <see cref="ConsoleFilter"/> and <see cref="ConsoleErrorsOnly"/>, the oldest first;
    /// null while neither filters, when the console shows every line, following them as they come.
    /// </summary>
    public Computed<IReadOnlyList<ConsoleEntry>?> FilteredConsole { get; }

    /// <summary>How many lines the console shows; reading it tracks them.</summary>
    public int ShownConsoleCount => FilteredConsole.Value?.Count ?? _inspector.Console.Count;

    /// <summary>The lines the console shows, read without tracking: to copy them.</summary>
    public IReadOnlyList<ConsoleEntry> PeekShownConsole() => FilteredConsole.Peek() ?? _inspector.Console.Lines.Peek();

    private List<ConsoleEntry>? FilterConsole()
    {
        var words = ConsoleFilter.Value.Trim();
        var errorsOnly = ConsoleErrorsOnly.Value;
        if (words.Length == 0 && !errorsOnly) return null;
        var shown = new List<ConsoleEntry>();
        foreach (var line in _inspector.Console.Lines)
        {
            if (errorsOnly && line.Kind != ConsoleKind.Error) continue;
            if (words.Length > 0 && !line.Text.Contains(words, StringComparison.OrdinalIgnoreCase)) continue;
            shown.Add(line);
        }
        return shown;
    }

    /// <summary>
    /// Shows <paramref name="tab"/> in the drawer, opening it. The app tells of every frame only while the timeline
    /// shows them (it costs the app a little for each), so showing the frames starts that and anything else stops it.
    /// </summary>
    public void Show(DrawerTab tab)
    {
        Tab.Value = tab;
        if (!DrawerOpen.Peek()) ToggleDrawer();
        _inspector.WatchFrames(tab == DrawerTab.Frames);
    }

    /// <summary>
    /// The least height the drawer opens to by its button or a tab: one dragged or stepped shorter stays so while it is
    /// open, but opened again it has room for a few lines.
    /// </summary>
    public const float LeastOpenHeight = 120;

    private bool _draggingDrawer;
    private float _heightBeforeDrag;

    /// <summary>
    /// The drawer's divider moved to make it <paramref name="height"/> tall, by a drag or a key: down to its tabs alone
    /// (<paramref name="closed"/>) closes it, and up from there opens it. A drag follows the pointer; a key or assistive
    /// technology opening it opens it to the height it had, as its button does.
    /// </summary>
    public void MoveDrawer(float height, float closed)
    {
        var open = height > closed + 0.5f;
        if (open == DrawerOpen.Peek())
        {
            if (open) DrawerHeight.Value = height;
            return;
        }
        if (open && _draggingDrawer) DrawerHeight.Value = height;
        ToggleDrawer();
    }

    /// <summary>
    /// The drawer's divider taken or let go. A drag that ends with the drawer closed leaves it the height it had before
    /// the drag, to open to again, not the heights it passed through on the way down.
    /// </summary>
    public void DraggingDrawer(bool dragging)
    {
        _draggingDrawer = dragging;
        if (dragging) _heightBeforeDrag = DrawerHeight.Peek();
        else if (!DrawerOpen.Peek()) DrawerHeight.Value = _heightBeforeDrag;
    }

    /// <summary>
    /// Opens the drawer, at least <see cref="LeastOpenHeight"/> tall, or closes it to its tabs; closed, it doesn't watch
    /// the frames.
    /// </summary>
    public void ToggleDrawer()
    {
        var open = !DrawerOpen.Peek();
        if (open && !_draggingDrawer && DrawerHeight.Peek() < LeastOpenHeight) DrawerHeight.Value = LeastOpenHeight;
        DrawerOpen.Value = open;
        _inspector.WatchFrames(open && Tab.Peek() == DrawerTab.Frames);
    }
}
