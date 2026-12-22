using Cis.Graphics;

namespace Cis.Platform.Linux.WindowTests;

/// <summary>
/// The handler of the popup windows' steps, an owner's or a popup's: it fills the part of its view inside
/// <see cref="Outset"/> with <see cref="Fill"/> (the rest is left transparent, as a popup's shadow would be drawn
/// there), and records where it was placed, what reached it and whether it had the keyboard.
/// </summary>
internal sealed class PopupWindow(Color fill) : IViewHandler
{
    private readonly DrawingContext _context = new();

    public LinuxView? View { get; set; }

    public Color Fill { get; } = fill;

    /// <summary>How far the view reaches past the part it fills, as its placement asked.</summary>
    public Thickness Outset { get; set; }

    /// <summary>Each placement the view heard (null where it was taken off the screen), and the view's size as it heard it.</summary>
    public List<(Rect? Bounds, Size Size)> Placements { get; } = [];

    /// <summary>The order in which views were taken off the screen, shared by the handlers of one step.</summary>
    public List<string>? Dismissals { get; set; }

    public string Name { get; set; } = "";

    public List<PointerEvent> Pointers { get; } = [];

    public List<bool> FocusChanges { get; } = [];

    public bool Visible { get; private set; }

    public int Frames { get; private set; }

    /// <summary>The view's size as its last frame was drawn.</summary>
    public Size FrameSize { get; private set; }

    public Rect? OnFrame(Scene target, in FrameTiming timing)
    {
        Frames++;
        var size = View!.Metrics.Size;
        FrameSize = size;
        var outset = Outset;
        _context.FillRectangle(new Rect(outset.Left, outset.Top, size.Width - outset.Horizontal, size.Height - outset.Vertical), Fill);
        _context.FinishScene(target, View.IsTransparent ? Colors.Transparent : Colors.White);
        return null;
    }

    public void OnPopupPlaced(Rect? bounds)
    {
        Placements.Add((bounds, View!.Metrics.Size));
        if (bounds is null) Dismissals?.Add(Name);
    }

    public void OnPointer(in PointerEvent e) => Pointers.Add(e);

    public void OnVisibilityChanged(bool visible) => Visible = visible;

    public void OnFocusChanged(bool focused) => FocusChanges.Add(focused);

    public bool OnCloseRequested() => true;

    public void OnClosed()
    {
    }

    public WindowRegion HitTestWindow(Point position) => WindowRegion.Content;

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

    public IAccessibilityTree? Accessibility => null;
}
