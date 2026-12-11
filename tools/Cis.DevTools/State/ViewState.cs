using Cis.Reactive;

namespace Cis.DevTools;

/// <summary>What the pane under an element's details shows.</summary>
public enum LowerPane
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
/// How DevTools' window is arranged: where its dividers are and what its lower pane shows. Made with the window and
/// outside its content, as the <see cref="Inspector"/> is, so a hot reload of DevTools keeps them.
/// </summary>
public sealed class ViewState
{
    private readonly Inspector _inspector;

    public ViewState(Inspector inspector)
    {
        _inspector = inspector;
        // Made with the state, not by the block that first reads it: blocks come and go (the strip's actions with the tab).
        ShownConsole = new(FilterConsole);
        ElementMatches = new(() => _inspector.Matches(ElementSearch.Value));
    }

    /// <summary>What the element tree is searched for: words in elements' types or names.</summary>
    public Signal<string> ElementSearch { get; } = new("");

    /// <summary>The elements matching <see cref="ElementSearch"/>, in the tree's order.</summary>
    public Computed<List<ElementNode>> ElementMatches { get; }

    /// <summary>The width of the elements pane, beside the details.</summary>
    public Signal<float> TreeWidth { get; } = new(400);

    /// <summary>The height of the details pane, over the lower pane.</summary>
    public Signal<float> DetailsHeight { get; } = new(380);

    /// <summary>What the lower pane shows; change it with <see cref="Show"/>.</summary>
    public Signal<LowerPane> Pane { get; } = new(LowerPane.Console);

    /// <summary>The words the console's lines are filtered by (case aside); empty for all.</summary>
    public Signal<string> ConsoleFilter { get; } = new("");

    /// <summary>Whether the console shows only what the app wrote to standard error.</summary>
    public Signal<bool> ConsoleErrorsOnly { get; } = new(false);

    /// <summary>The console line clicked, shown in full under the list; null for none.</summary>
    public Signal<ConsoleEntry?> ConsoleLine { get; } = new(null);

    /// <summary>The console's lines shown, by <see cref="ConsoleFilter"/> and <see cref="ConsoleErrorsOnly"/>, the oldest first.</summary>
    public Computed<IReadOnlyList<ConsoleEntry>> ShownConsole { get; }

    private List<ConsoleEntry> FilterConsole()
    {
        var log = _inspector.Console;
        var count = log.Count;
        var words = ConsoleFilter.Value.Trim();
        var errorsOnly = ConsoleErrorsOnly.Value;
        var shown = new List<ConsoleEntry>(words.Length == 0 && !errorsOnly ? count : 0);
        for (var i = 0; i < count; i++)
        {
            var line = log[i];
            if (errorsOnly && line.Kind != ConsoleKind.Error) continue;
            if (words.Length > 0 && !line.Text.Contains(words, StringComparison.OrdinalIgnoreCase)) continue;
            shown.Add(line);
        }
        return shown;
    }

    /// <summary>
    /// Shows <paramref name="pane"/> in the lower pane. The app tells of every frame only while the timeline shows them
    /// (it costs the app a little for each), so showing the frames starts that and showing the log stops it.
    /// </summary>
    public void Show(LowerPane pane)
    {
        Pane.Value = pane;
        _inspector.WatchFrames(pane == LowerPane.Frames);
    }
}
