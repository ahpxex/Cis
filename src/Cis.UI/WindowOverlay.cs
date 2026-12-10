using Cis.Graphics;

namespace Cis.UI;

/// <summary>
/// What development tools draw over a window's content (see <see cref="Window.Overlay"/>): an element highlighted as
/// browser developer tools do (its content, padding and margin in their own colors), each frame's redrawn area
/// flashed (paint flashing), and picking an element with the pointer. It isn't an element: it has no layout, no
/// accessibility node, and isn't audited; the window draws it after the content, and what it covers is redrawn as it
/// changes, so it shows in every frame the renderer draws, with the window's damage still exact.
/// </summary>
/// <remarks>Used on the UI thread only, like the window.</remarks>
internal sealed class WindowOverlay
{
    /// <summary>How long a redrawn area stays flashed, fading out.</summary>
    public static readonly TimeSpan FlashTime = TimeSpan.FromMilliseconds(400);

    private static readonly Color s_content = Color.FromRgba(111, 168, 220, 140);
    private static readonly Color s_padding = Color.FromRgba(147, 196, 125, 140);
    private static readonly Color s_margin = Color.FromRgba(246, 178, 107, 140);
    private static readonly Color s_outline = Color.FromRgb(46, 112, 199);
    private static readonly Color s_flash = Color.FromRgba(60, 200, 80, 110);

    private readonly List<(Rect Area, TimeSpan Start)> _flashes = new();
    private Action<Element?>? _picked;

    public WindowOverlay(object owner)
    {
        Owner = owner;
    }

    /// <summary>Who set it (an automation connection): it goes when they do (<see cref="Window.ClearOverlay"/>).</summary>
    public object Owner { get; }

    /// <summary>The element highlighted, if any; one no longer shown in the window draws nothing.</summary>
    public Element? Highlighted { get; set; }

    /// <summary>Whether each frame's redrawn area is flashed.</summary>
    public bool FlashesDamage { get; set; }

    /// <summary>Whether it is left out of the frames drawn now (a screenshot of the window as the app draws it).</summary>
    public bool Hidden { get; set; }

    /// <summary>Whether the pointer picks an element: it highlights what it is over, and a click picks that.</summary>
    public bool IsPicking => _picked is not null;

    /// <summary>The element the pointer is over while picking.</summary>
    public Element? Hovered { get; set; }

    /// <summary>What it drew in the last frame, in the window: redrawn when it changes or goes.</summary>
    public Rect Painted { get; private set; }

    /// <summary>
    /// Starts picking: <paramref name="picked"/> is called once, with the element clicked, or null if picking ends
    /// without one (Escape, <see cref="EndPicking"/>). A picking already under way ends first, with null.
    /// </summary>
    public void StartPicking(Action<Element?> picked)
    {
        EndPicking(null);
        _picked = picked;
    }

    /// <summary>Ends picking, if it is under way, with <paramref name="element"/> picked (or none).</summary>
    public void EndPicking(Element? element)
    {
        if (_picked is not { } picked) return;
        _picked = null;
        Hovered = null;
        picked(element);
    }

    /// <summary>Notes a frame's redrawn area (the content's, not the overlay's own), to flash.</summary>
    public void NoteDamage(Rect area, TimeSpan time)
    {
        if (FlashesDamage && !area.IsEmpty) _flashes.Add((area, time));
    }

    /// <summary>
    /// Draws the overlay over the content; returns what it painted, and whether it changes by itself (a flash fading)
    /// and so wants the next frame.
    /// </summary>
    public Rect Draw(DrawingContext context, Window window, TimeSpan time, float scale, out bool animating)
    {
        animating = false;
        var painted = Rect.Empty;
        if (Hidden)
        {
            Painted = painted;
            return painted;
        }
        for (var i = _flashes.Count - 1; i >= 0; i--)
        {
            var (area, start) = _flashes[i];
            var age = time - start;
            if (age >= FlashTime || !FlashesDamage)
            {
                _flashes.RemoveAt(i);
                continue;
            }
            var fade = 1 - (float)(age / FlashTime);
            context.FillRectangle(area, s_flash with { A = s_flash.A * fade });
            painted = painted.Union(area.SnapOut(scale));
            animating = true;
        }
        if ((IsPicking ? Hovered : Highlighted) is { } element && element.Window == window && Window.IsShownInTree(element))
        {
            painted = painted.Union(DrawBoxes(context, element).SnapOut(scale));
        }
        Painted = painted;
        return painted;
    }

    /// <summary>The element's margin, padding and content, each in its color, and an outline of its bounds; returns what that covers.</summary>
    private static Rect DrawBoxes(DrawingContext context, Element element)
    {
        var (outer, bounds, content) = BoxesOf(element);
        FillRing(context, outer, bounds, s_margin);
        FillRing(context, bounds, content, s_padding);
        if (!content.IsEmpty) context.FillRectangle(content, s_content);
        context.DrawBorder(bounds, 1, s_outline);
        return outer.Union(bounds);
    }

    /// <summary>
    /// An element's boxes in the window, as browser developer tools show them: the outer box takes in its
    /// margin, the bounds are the element (its border drawn just inside), the content box is
    /// within its padding. The highlight draws these, and automation reports them (the <c>element</c> command's box).
    /// </summary>
    internal static (Rect Outer, Rect Bounds, Rect Content) BoxesOf(Element element)
    {
        var bounds = element.BoundsInWindow;
        var margin = element.Margin;
        var outer = new Rect(bounds.X - margin.Left, bounds.Y - margin.Top,
            MathF.Max(0, bounds.Width + margin.Left + margin.Right), MathF.Max(0, bounds.Height + margin.Top + margin.Bottom));
        return (outer, bounds, bounds.Deflate(element.Padding));
    }

    /// <summary>Fills what of <paramref name="outer"/> is outside <paramref name="inner"/> (which lies within it, or is empty).</summary>
    private static void FillRing(DrawingContext context, Rect outer, Rect inner, Color color)
    {
        if (outer.IsEmpty) return;
        if (inner.IsEmpty)
        {
            context.FillRectangle(outer, color);
            return;
        }
        var top = inner.Y - outer.Y;
        var bottom = outer.Bottom - inner.Bottom;
        var left = inner.X - outer.X;
        var right = outer.Right - inner.Right;
        if (top > 0) context.FillRectangle(new Rect(outer.X, outer.Y, outer.Width, top), color);
        if (bottom > 0) context.FillRectangle(new Rect(outer.X, inner.Bottom, outer.Width, bottom), color);
        if (left > 0) context.FillRectangle(new Rect(outer.X, inner.Y, left, inner.Height), color);
        if (right > 0) context.FillRectangle(new Rect(inner.Right, inner.Y, right, inner.Height), color);
    }
}
