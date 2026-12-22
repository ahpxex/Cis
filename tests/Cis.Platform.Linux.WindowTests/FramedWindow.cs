using Cis.Graphics;

namespace Cis.Platform.Linux.WindowTests;

/// <summary>
/// The handler of a window that draws its own frame (an overlaid title bar, which a compositor's frame has no room
/// for): the strip its top safe-area inset covers is its title bar, the rest content; it fills itself and records the
/// presses that reach it.
/// </summary>
internal sealed class FramedWindow : IViewHandler
{
    private readonly DrawingContext _context = new();

    public LinuxView? View { get; set; }

    /// <summary>The pointer's events that reached the content.</summary>
    public List<PointerEvent> Pointers { get; } = [];

    public bool Visible { get; private set; }

    /// <summary>The colors of the title bar's strip and of the rest: like nothing else on the output.</summary>
    public static readonly Color Strip = Color.FromRgba(200, 40, 160, 255), Content = Color.FromRgba(240, 220, 60, 255);

    public int Frames { get; private set; }

    /// <summary>Whether its view closed, the handler told.</summary>
    public bool Closed { get; private set; }

    /// <summary>What it was told in order: shown, hidden, closed.</summary>
    public List<string> Told { get; } = [];

    public WindowRegion HitTestWindow(Point position) =>
        View is { } view && position.Y < view.Metrics.SafeArea.Top ? WindowRegion.TitleBar : WindowRegion.Content;

    public Rect? OnFrame(Scene target, in FrameTiming timing)
    {
        Frames++;
        var metrics = View!.Metrics;
        _context.FillRectangle(new Rect(0, 0, metrics.Size.Width, metrics.Size.Height), Content);
        _context.FillRectangle(new Rect(0, 0, metrics.Size.Width, metrics.SafeArea.Top), Strip);
        _context.FinishScene(target, Colors.White);
        return null;
    }

    public void OnPointer(in PointerEvent e) => Pointers.Add(e);

    public void OnVisibilityChanged(bool visible)
    {
        Visible = visible;
        Told.Add(visible ? "shown" : "hidden");
    }

    public bool OnCloseRequested() => true;

    public void OnClosed()
    {
        Closed = true;
        Told.Add("closed");
    }

    public void OnMetricsChanged(in ViewMetrics metrics)
    {
    }

    public void OnColorSchemeChanged(ColorScheme scheme)
    {
    }

    public void OnScrollBarStyleChanged(ScrollBarStyle style)
    {
    }

    public void OnReducesMotionChanged(bool reduces)
    {
    }

    public void OnContrastChanged(in ContrastPreference contrast)
    {
    }

    public void OnTextScaleChanged(float scale)
    {
    }

    public void OnPopupPlaced(Rect? bounds)
    {
    }

    public void OnPlacementChanged(in WindowPlacement placement)
    {
    }

    public void OnScroll(in ScrollEvent e)
    {
    }

    public void OnGesture(in GestureEvent e)
    {
    }

    public DropEffects OnDrag(in DragEvent e) => DropEffects.None;

    public bool OnKey(in KeyEvent e) => false;

    public bool OnEditCommand(EditCommand command, bool perform) => false;

    public void OnFocusChanged(bool focused) => Focused = focused;

    /// <summary>Whether the view has the keyboard, as last told.</summary>
    public bool Focused { get; private set; }

    public IAccessibilityTree? Accessibility => null;
}
