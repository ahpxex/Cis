using System.Numerics;
using Cis.Graphics;

namespace Cis.UI;

/// <summary>
/// Composes the frames of one of a window's surfaces (its view, or a window of a popup's own: see
/// <see cref="PopupSurface"/>) from its elements' display lists, and keeps what each element drew there, so that a frame
/// reports as damage only what changed on that surface (see <see cref="Window"/>).
/// </summary>
/// <remarks>
/// <para>
/// Each surface's scenes are drawn by a render thread of its own, which may still be reading the scene before while the
/// next is produced: so each surface records display lists with its own recorder and recycler, advanced as it starts
/// each of its frames (see <see cref="Recycler"/>). An element is drawn by one surface at a time (a popup's elements by
/// the popup's), and one drawn by another's recorder before is recorded again (see <c>Element.Render</c>).
/// </para>
/// <para>
/// Frames are numbered by the window, across all its surfaces, so the frame in an element's composition state names the
/// surface that drew it: what the window forgets of an element leaving goes to that surface's damage.
/// </para>
/// </remarks>
internal sealed class FrameComposer
{
    private readonly Window _window;
    private Element[] _drawn = new Element[64];
    private int _drawnCount;
    private Element[] _drawnBefore = new Element[64];
    private int _drawnBeforeCount;
    private Color _lastBackground;
    private float _scale = 1;
    // The frame before the one being composed: what an element drawn then was drawn in.
    private int _previous = -1;
    // The web views drawn in the frame, and in the one before: what shows over them, or not at all, is settled after it.
    private WebPlace[] _webs = [];
    private int _webCount;
    private WebPlace[] _websBefore = [];
    private int _webBeforeCount;

    public FrameComposer(Window window)
    {
        _window = window;
        Recorder = new DrawingContext(Recycler);
    }

    /// <summary>Reuses the display lists and glyph runs this surface's scenes no longer hold.</summary>
    public Recycler Recycler { get; } = new();

    /// <summary>Records the display lists of the elements this surface draws.</summary>
    public DrawingContext Recorder { get; }

    /// <summary>Composes this surface's scenes.</summary>
    public DrawingContext Context { get; } = new();

    /// <summary>The window's number of the frame being composed, or last composed; -1 before the first.</summary>
    public int Frame { get; private set; } = -1;

    /// <summary>How many frames this surface composed: the number a tool reading the window's frames is told.</summary>
    public int Count { get; private set; } = 1;

    /// <summary>Whether all of the next frame is new (the surface's size or scale changed, or it was never drawn).</summary>
    public bool FullDamage { get; set; } = true;

    /// <summary>What changed in the frame being composed, in the surface's coordinates.</summary>
    public Rect Damage { get; set; }

    /// <summary>What elements drawn in the last frame left uncovered as they left the tree, to repaint in the next.</summary>
    public Rect DetachedDamage { get; set; }

    /// <summary>
    /// Starts composing frame <paramref name="frame"/> (the window's number) at <paramref name="scale"/>, on
    /// <paramref name="background"/>: a new background is new everywhere.
    /// </summary>
    public void Begin(int frame, float scale, Color background)
    {
        _previous = Frame;
        Frame = frame;
        Count++;
        _scale = scale;
        Damage = DetachedDamage;
        DetachedDamage = Rect.Empty;
        (_drawn, _drawnBefore) = (_drawnBefore, _drawn);
        (_drawnCount, _drawnBeforeCount) = (0, _drawnCount);
        (_webs, _websBefore) = (_websBefore, _webs);
        (_webCount, _webBeforeCount) = (0, _webCount);
        if (background != _lastBackground) FullDamage = true;
        _lastBackground = background;
    }

    /// <summary>
    /// After the roots are composed: what was drawn in the last frame and isn't now (hidden, scrolled out of a clip)
    /// leaves its pixels to repaint. What left the tree was accounted for as it left, and may since be drawn by another
    /// window or surface, in the state read here.
    /// </summary>
    public void LeaveUndrawn()
    {
        for (var i = 0; i < _drawnBeforeCount; i++)
        {
            var element = _drawnBefore[i];
            _drawnBefore[i] = null!;
            if (element.Window != _window || element.Composition.Frame == Frame) continue;
            Damage = Damage.Union(element.Composition.Painted);
            element.Composition = default;
        }
        _drawnBeforeCount = 0;
    }

    /// <summary>
    /// After everything is composed: the pages of the web views in the frame go where they were drawn on
    /// <paramref name="view"/>, or make way for what was drawn over them, and those no longer drawn hide (see
    /// <see cref="WebView"/>).
    /// </summary>
    public void SettleWebViews(Cis.Platform.IPlatformView? view)
    {
        if (_webCount == 0 && _webBeforeCount == 0) return;
        for (var i = 0; i < _webBeforeCount; i++)
        {
            var web = _websBefore[i].Element;
            _websBefore[i] = default;
            // What left the tree hid its page as it left.
            if (web.Window == _window && web.Composition.Frame != Frame) web.Unseen(this);
        }
        _webBeforeCount = 0;
        if (view is null) return;
        for (var i = 0; i < _webCount; i++)
        {
            ref var web = ref _webs[i];
            web.Element.Settle(this, view, web.Area, web.Clip, web.IsCovered);
        }
    }

    /// <summary>Whether the last frame drew a web view.</summary>
    public bool DrawsWebViews => _webCount > 0;

    /// <summary>Adds the web views the last frame drew to <paramref name="views"/>.</summary>
    public void CollectWebViews(List<WebView> views)
    {
        for (var i = 0; i < _webCount; i++) views.Add(_webs[i].Element);
    }

    // What is painted over a web view, enough to count, covers it: the page is drawn by the system over all of this. A
    // scroll bar that comes and goes doesn't: the page would freeze whenever what it is in scrolls.
    private void CoverWebViews(Rect painted)
    {
        for (var i = 0; i < _webCount; i++)
        {
            ref var web = ref _webs[i];
            if (web.IsCovered) continue;
            var over = painted.Intersect(web.Clip).Intersect(web.Area);
            web.IsCovered = over.Width > WebView.CoverAllowance && over.Height > WebView.CoverAllowance;
        }
    }

    private void AddWebView(WebView element, Rect area, Rect clip, float opacity)
    {
        if (_webCount == _webs.Length) Array.Resize(ref _webs, Math.Max(2, _webs.Length * 2));
        _webs[_webCount++] = new WebPlace { Element = element, Area = area, Clip = clip, IsCovered = opacity < 1 };
    }

    /// <summary>A web view drawn in the frame: where, and whether something drawn after it is over it (or it is faded).</summary>
    private struct WebPlace
    {
        public WebView Element;
        public Rect Area;
        public Rect Clip;
        public bool IsCovered;
    }

    /// <summary>Finishes the frame into <paramref name="target"/>: the damage, or null when all of it is new.</summary>
    public Rect? Finish(Scene target, Color background)
    {
        Context.FinishScene(target, background);
        if (FullDamage)
        {
            FullDamage = false;
            return null;
        }
        return Damage;
    }

    /// <summary>
    /// What content with bounds <paramref name="rect"/> inside <paramref name="clip"/> damages, in logical units. Like
    /// all damage it is geometric: renderers pad it by a device pixel, since ink lands up to a pixel outside geometric
    /// bounds (see <see cref="IRenderer"/>: edges are antialiased, glyphs snap to the pixel grid). Both are snapped out
    /// to whole pixels first, so content and a clip that only meet inside a pixel keep that pixel.
    /// </summary>
    private Rect Covered(Rect rect, Rect clip)
    {
        var scale = _scale;
        var content = rect.SnapOut(scale);
        var limit = clip.SnapOut(scale);
        var covered = content.Intersect(limit);
        if (!covered.IsEmpty || content.IsEmpty) return covered;
        // Content wholly outside the clip draws nothing inside it, except that its ink, up to a pixel out, may reach
        // the pixels along the clip's edge (a glyph just past the bottom of the view, snapped up into its last row).
        return content.Inflate(1 / scale).Intersect(limit);
    }

    /// <summary>Composes <paramref name="element"/> and its subtree, its parent's top-left corner at (<paramref name="parentX"/>, <paramref name="parentY"/>) on the surface.</summary>
    /// <returns>What the element and its subtree painted, on the surface.</returns>
    public Rect Compose(Element element, float parentX, float parentY, Rect clip, float opacity)
    {
        if (!element.IsVisible || element.ComposedOpacity <= 0) return Rect.Empty;
        var bounds = element.Bounds;
        var x = parentX + bounds.X;
        var y = parentY + bounds.Y;
        var area = new Rect(x, y, bounds.Width, bounds.Height);
        var clips = element.ClipToBounds;
        // A clipped element out of view draws nothing, and nor do its children; its shadow may still reach into view.
        if (clips && !element.DrawingReach(area).Intersects(clip)) return Rect.Empty;

        var list = element.Render(Recorder);
        var painted = list.PrimitiveCount == 0 ? Rect.Empty : Covered(list.Bounds.Offset(x, y), clip);
        var composed = element.ComposedOpacity;
        var effectiveOpacity = opacity * composed;
        ref var state = ref element.Composition;
        var compositionChanged = element.TakeCompositionChange();
        var drawnBefore = state.Frame == _previous && _previous >= 0;
        var (layeredBefore, subtreeBefore) = (state.Layered, state.SubtreePainted);
        if (drawnBefore)
        {
            // Clipping or opacity of the subtree changed: everything it covered, before and now.
            if (compositionChanged) Damage = Damage.Union(Covered(state.Area, state.Clip)).Union(Covered(area, clip));
            if (state.RenderVersion != element.RenderVersion || state.X != x || state.Y != y || state.Clip != clip ||
                state.Opacity != effectiveOpacity)
            {
                Damage = Damage.Union(state.Painted).Union(painted);
            }
        }
        else
        {
            Damage = Damage.Union(painted);
        }
        state = new CompositionState
        {
            Frame = Frame,
            RenderVersion = element.RenderVersion,
            X = x,
            Y = y,
            Clip = clip,
            Opacity = effectiveOpacity,
            Painted = painted,
            Area = area,
        };
        if (_drawnCount == _drawn.Length) Array.Resize(ref _drawn, _drawn.Length * 2);
        _drawn[_drawnCount++] = element;
        if ((element.IsAnimating || element.MovesAtTimes) && area.Intersects(clip)) _window.OnAnimatedDrawn(element);
        if (_webCount > 0 && !painted.IsEmpty && element is not Scroller.ScrollThumb) CoverWebViews(painted);
        if (element is WebView web) AddWebView(web, area, clip, effectiveOpacity);

        var group = composed < 1;
        if (group) Context.PushOpacity(composed);
        Context.DrawDisplayList(list, Matrix3x2.CreateTranslation(x, y));
        var subtree = painted;
        var children = element.Children;
        if (children.Length > 0)
        {
            var childClip = clip;
            if (clips)
            {
                Context.PushClip(area, element.CornerRadius);
                childClip = clip.Intersect(area);
            }
            var offset = element.ChildOffset;
            foreach (var child in children) subtree = subtree.Union(Compose(child, x - offset.X, y - offset.Y, childClip, effectiveOpacity));
            if (clips) Context.PopClip();
        }
        var layered = group && Context.PopOpacity();
        // A group drawn through a layer and one faded primitive by primitive agree only to within rounding: when what
        // it holds switches it from one to the other, all of it is drawn anew.
        if (drawnBefore && layered != layeredBefore) Damage = Damage.Union(subtreeBefore).Union(subtree);
        state.Layered = layered;
        state.SubtreePainted = subtree;
        return subtree;
    }

    /// <summary>
    /// <paramref name="state"/>, an element's as it leaves the tree, was drawn in this surface's last frame: what it
    /// painted is repainted in the next. Returns whether it was.
    /// </summary>
    public bool TakeDetached(in CompositionState state)
    {
        if (state.Frame != Frame || Frame < 0) return false;
        DetachedDamage = DetachedDamage.Union(state.Painted);
        return true;
    }

    /// <summary>
    /// Drops the elements that left the tree from those the last frame drew, which the next frame would let go of: a
    /// surface that shows no frames until it shows again would keep them alive meanwhile.
    /// </summary>
    public void ForgetDrawnThatLeft()
    {
        // What left had its composition forgotten; what stayed was drawn in the last frame.
        var kept = 0;
        for (var i = 0; i < _drawnCount; i++)
        {
            if (_drawn[i].Composition.Frame == Frame) _drawn[kept++] = _drawn[i];
        }
        Array.Clear(_drawn, kept, _drawnCount - kept);
        _drawnCount = kept;
    }

    /// <summary>Forgets every element drawn, for a surface that draws no more (its window closed, or its popup did); all of its next frame is new.</summary>
    public void Clear()
    {
        Array.Clear(_drawn, 0, _drawnCount);
        Array.Clear(_drawnBefore, 0, _drawnBeforeCount);
        _drawnCount = _drawnBeforeCount = 0;
        Array.Clear(_webs);
        Array.Clear(_websBefore);
        _webCount = _webBeforeCount = 0;
        DetachedDamage = Rect.Empty;
        FullDamage = true;
    }
}
