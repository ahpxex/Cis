using Cis.Reactive;

namespace Cis.DevTools;

/// <summary>What the pane under an element's details shows.</summary>
public enum LowerPane
{
    /// <summary>The events log: connections, focus, windows, hot reloads, picks.</summary>
    Events,

    /// <summary>The frames the app makes, as a timeline, and why it asks for them.</summary>
    Frames,
}

/// <summary>
/// How DevTools' window is arranged: where its dividers are and what its lower pane shows. Made with the window and
/// outside its content, as the <see cref="Inspector"/> is, so a hot reload of DevTools keeps them.
/// </summary>
public sealed class ViewState(Inspector inspector)
{
    private readonly Inspector _inspector = inspector;

    /// <summary>The width of the elements pane, beside the details.</summary>
    public Signal<float> TreeWidth { get; } = new(400);

    /// <summary>The height of the details pane, over the lower pane.</summary>
    public Signal<float> DetailsHeight { get; } = new(380);

    /// <summary>What the lower pane shows; change it with <see cref="Show"/>.</summary>
    public Signal<LowerPane> Pane { get; } = new(LowerPane.Events);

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
