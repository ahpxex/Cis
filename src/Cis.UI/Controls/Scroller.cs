using Cis.Graphics;
using Cis.Platform;
using Cis.Threading;

namespace Cis.UI;

/// <summary>
/// The base of elements that show part of something larger and scroll through it: they clip their content to a
/// viewport, move it by a scroll offset, and draw thumbs that show where the viewport is and can be dragged.
/// </summary>
/// <remarks>
/// <para>
/// Scrolling moves the content without laying it out again: the content is drawn, hit-tested and placed in the window
/// shifted by the offset (rounded to device pixels, so it stays sharp). A scroll the scroller can't take (it is at
/// its end, or doesn't scroll that way) goes on to the scroller around it.
/// </para>
/// <para>
/// Subclasses add their content with <see cref="AddContent"/> and lay it out in <see cref="MeasureContent"/> and
/// <see cref="ArrangeContent"/>.
/// </para>
/// </remarks>
public abstract class Scroller : Element
{
    /// <summary>How far a line of a mouse wheel scrolls, in logical units.</summary>
    public const float LineHeight = 40;

    private readonly ViewportElement _viewport;
    private readonly ScrollTrack _verticalTrack;
    private readonly ScrollTrack _horizontalTrack;
    private readonly ScrollThumb _verticalThumb;
    private readonly ScrollThumb _horizontalThumb;
    private HeaderElement? _header;
    private Point _offset;
    private Size _extent;
    private bool _horizontal;
    private bool _vertical = true;
    private bool _followsEnd;
    // How the window shows scroll bars, as last laid out; and, where they always show, whether a track is set aside
    // beside the viewport (right) and under it (bottom) for content that runs past it.
    private ScrollBarStyle _style;
    private bool _trackRight;
    private bool _trackBottom;

    protected Scroller()
    {
        _viewport = new ViewportElement(this);
        _verticalTrack = new ScrollTrack();
        _horizontalTrack = new ScrollTrack();
        _verticalThumb = new ScrollThumb(this, Orientation.Vertical);
        _horizontalThumb = new ScrollThumb(this, Orientation.Horizontal);
        AddChild(_viewport);
        AddChild(_verticalTrack);
        AddChild(_horizontalTrack);
        AddChild(_verticalThumb);
        AddChild(_horizontalThumb);
    }

    /// <summary>How wide a track set aside for a scroll bar is: the thumb and the space around it.</summary>
    private float TrackWidth => Theme.ScrollBarWidth + (2 * ScrollThumb.Inset);

    /// <summary>Raised when the offset changes.</summary>
    public event Action? Scrolled;

    /// <summary>
    /// Whether the content scrolls across: it is given unlimited width to measure in, or with a least width for it
    /// (<see cref="ScrollView.MinContentWidth"/>), the view's width or that, whichever is more.
    /// </summary>
    public bool HorizontalScroll
    {
        get => _horizontal;
        set
        {
            if (_horizontal == value) return;
            _horizontal = value;
            InvalidateMeasure();
        }
    }

    /// <summary>Whether the content scrolls up and down (it is given unlimited height to measure in); the default.</summary>
    public bool VerticalScroll
    {
        get => _vertical;
        set
        {
            if (_vertical == value) return;
            _vertical = value;
            InvalidateMeasure();
            NotifyAccessibilityChanged(AccessibilityChanges.States);
        }
    }

    /// <summary>
    /// Whether, scrolled to the bottom, the scroller stays at the bottom as the content grows: a log, a console, a
    /// chat, where what comes last is what to see. Scrolled up, it stays where it is; scrolled back to the bottom, it
    /// follows again. Content that fits counts as at the bottom.
    /// </summary>
    public bool FollowsEnd
    {
        get => _followsEnd;
        set
        {
            if (_followsEnd == value) return;
            _followsEnd = value;
            if (value) InvalidateArrange();
        }
    }

    /// <summary>How far the content is scrolled: the point of it at the viewport's top-left corner.</summary>
    /// <remarks>Kept between zero and how far the content extends past the viewport.</remarks>
    public Point Offset
    {
        get => _offset;
        set => SetOffset(value);
    }

    /// <summary>The size of the content, as last arranged.</summary>
    public Size Extent => _extent;

    /// <summary>The size of the area the content shows in, as last arranged.</summary>
    public Size ViewportSize => _viewport.Bounds.Size;

    /// <summary>The farthest the content can be scrolled.</summary>
    public Point MaxOffset => new(MathF.Max(0, _extent.Width - ViewportSize.Width), MathF.Max(0, _extent.Height - ViewportSize.Height));

    /// <summary>Adds <paramref name="content"/> to what the scroller shows (in its viewport, which clips it and moves it by the offset).</summary>
    protected void AddContent(Element content) => _viewport.Add(content);

    /// <summary>Removes <paramref name="content"/> from what the scroller shows, without disposing it.</summary>
    protected void RemoveContent(Element content) => _viewport.Remove(content);

    /// <summary>
    /// <paramref name="content"/> left what the scroller shows: removed with <see cref="RemoveContent"/>, or disposed
    /// (which removes an element from its parent), so it is not to be laid out again.
    /// </summary>
    protected virtual void OnContentRemoved(Element content)
    {
    }

    /// <summary>
    /// Puts <paramref name="header"/> in a strip above the viewport, as wide as it, that scrolls across with the content
    /// but stays where it is as the content scrolls down: a table's column headers. It is laid out as wide as the
    /// content (scrolling across, its extent), as tall as it asks for; it comes before the content in reading and Tab
    /// order. Once only.
    /// </summary>
    private protected void SetHeader(Element header)
    {
        ArgumentNullException.ThrowIfNull(header);
        if (_header is not null) throw new InvalidOperationException("A scroller has one header.");
        _header = new HeaderElement(this, header);
        InsertChild(0, _header);
    }

    /// <summary>Measures and arranges the content again in the next frame (<see cref="MeasureContent"/> and <see cref="ArrangeContent"/> run).</summary>
    protected void InvalidateContentMeasure() => _viewport.InvalidateMeasure();

    /// <summary>
    /// Forgets what the content (and what holds the scroller) kept for other spaces than its last, measuring nothing
    /// again: what <see cref="MeasureContent"/> reads changed without changing its answer in the space it has now.
    /// </summary>
    private protected void ForgetContentMeasures() => _viewport.ForgetKeptMeasures();

    /// <summary>Arranges the content again in the next frame (<see cref="ArrangeContent"/> runs), keeping its measure.</summary>
    protected void InvalidateContentArrange() => _viewport.InvalidateArrange();

    /// <summary>What the scroller shows, in the order added.</summary>
    protected ReadOnlySpan<Element> Contents => _viewport.Contents;

    /// <summary>Scrolls by <paramref name="dx"/> and <paramref name="dy"/>; returns whether the offset changed.</summary>
    public bool ScrollBy(float dx, float dy) => SetOffset(new Point(_offset.X + dx, _offset.Y + dy));

    /// <summary>Scrolls as little as needed to show <paramref name="rect"/>, given in the content's coordinates.</summary>
    public void ScrollIntoView(Rect rect)
    {
        var viewport = ViewportSize;
        static float Axis(float offset, float start, float length, float view)
        {
            if (start < offset) return start;
            if (start + length > offset + view) return MathF.Min(start, start + length - view);
            return offset;
        }
        SetOffset(new Point(Axis(_offset.X, rect.X, rect.Width, viewport.Width), Axis(_offset.Y, rect.Y, rect.Height, viewport.Height)));
    }

    /// <summary>
    /// Scrolls as little as needed to show <paramref name="descendant"/>, an element in the content, or the part of it
    /// <paramref name="area"/> covers (in its coordinates).
    /// </summary>
    internal void ShowDescendant(Element descendant, Rect? area = null)
    {
        var target = descendant.BoundsInWindow;
        if (area is { } part) target = new Rect(target.X + part.X, target.Y + part.Y, part.Width, part.Height);
        if (_header is { } header && IsInHeader(descendant))
        {
            // In the header, which only scrolls across: shown across, wherever the content is scrolled down to.
            var strip = header.BoundsInWindow;
            ScrollIntoView(new Rect(target.X - strip.X + header.ChildOffset.X, _offset.Y, target.Width, 0));
            return;
        }
        var viewport = _viewport.BoundsInWindow;
        var shift = _viewport.ChildOffset;
        ScrollIntoView(new Rect(target.X - viewport.X + shift.X, target.Y - viewport.Y + shift.Y, target.Width, target.Height));
    }

    private bool IsInHeader(Element element)
    {
        for (var each = element.Parent; each is not null && each != this; each = each.Parent)
        {
            if (each == _header) return true;
        }
        return false;
    }

    /// <summary>
    /// From <see cref="ArrangeContent"/>: moves the offset to <paramref name="offset"/>, kept within
    /// <paramref name="extent"/>, the extent the content is being arranged to (not the one it had), as a list does
    /// to keep the same item at the top when its layout changes.
    /// </summary>
    private protected void MoveOffsetWhileArranging(Point offset, Size extent)
    {
        _extent = extent;
        SetOffset(offset);
    }

    /// <summary>
    /// Measures the content in <paramref name="available"/> (unlimited along the axes the scroller scrolls) and
    /// returns what it asks for.
    /// </summary>
    protected abstract Size MeasureContent(Size available);

    /// <summary>Arranges the content in the viewport's coordinates, at the viewport's <paramref name="size"/>; returns its extent.</summary>
    protected abstract Size ArrangeContent(Size size);

    /// <summary>The offset changed (it is already in <see cref="Offset"/>).</summary>
    protected virtual void OnOffsetChanged()
    {
    }

    /// <remarks>
    /// Where scroll bars always show (<see cref="Window.ScrollBarStyle"/>), the content is measured in the room left
    /// beside the tracks set aside at the last arrange, and asks for them on top of what it needs.
    /// </remarks>
    protected override Size MeasureOverride(Size available)
    {
        // Read while measuring: when the system's setting changes, the scroller lays out again.
        _style = Window?.ScrollBarStyle ?? ScrollBarStyle.Overlay;
        if (_style != ScrollBarStyle.Always) _trackRight = _trackBottom = false;
        var tracks = Tracks();
        var width = MathF.Max(0, available.Width - tracks.Width);
        var header = Size.Zero;
        if (_header is not null)
        {
            _header.Measure(new Size(width, float.PositiveInfinity));
            header = _header.DesiredSize;
        }
        _viewport.Measure(new Size(width, MathF.Max(0, available.Height - tracks.Height - header.Height)));
        _verticalTrack.Measure(available);
        _horizontalTrack.Measure(available);
        _verticalThumb.Measure(available);
        _horizontalThumb.Measure(available);
        var desired = _viewport.DesiredSize;
        return new Size(MathF.Max(desired.Width, header.Width) + tracks.Width, desired.Height + header.Height + tracks.Height);
    }

    /// <summary>The room the tracks set aside take: across for the one on the right, down for the one at the bottom.</summary>
    private Size Tracks() => new(_trackRight ? TrackWidth : 0, _trackBottom ? TrackWidth : 0);

    /// <remarks>
    /// Where scroll bars always show, a track is set aside along each way the content runs past the viewport, which
    /// is known only once it is arranged: when that differs from what the content was measured for, it is measured and
    /// arranged again in the room left (setting one aside can make the content run past the other way).
    /// </remarks>
    protected override void ArrangeOverride(Rect content)
    {
        // At the bottom as last laid out (before the content and the viewport change), it stays at the bottom.
        var following = _followsEnd && _vertical && _offset.Y >= MaxOffset.Y - 0.5f;
        // The header's strip along the top, the rest for the viewport and its tracks.
        var all = content;
        var headerHeight = _header is null ? 0 : MathF.Min(_header.DesiredSize.Height, content.Height);
        content = new Rect(content.X, content.Y + headerHeight, content.Width, content.Height - headerHeight);
        var viewport = ViewportIn(content);
        _viewport.Arrange(viewport);
        var changed = false;
        for (var pass = 0; _style == ScrollBarStyle.Always && pass < 2; pass++)
        {
            var right = _vertical && _extent.Height > viewport.Height + 0.5f;
            var bottom = _horizontal && _extent.Width > viewport.Width + 0.5f;
            if (right == _trackRight && bottom == _trackBottom) break;
            _trackRight = right;
            _trackBottom = bottom;
            changed = true;
            viewport = ViewportIn(content);
            _viewport.Measure(viewport.Size);
            _viewport.Arrange(viewport);
        }
        // What the scroller asks for changed with its tracks: measured again, in the window's next layout pass.
        if (changed) InvalidateMeasure();
        // The extent may have shrunk under the offset.
        SetOffset(following ? new Point(_offset.X, float.MaxValue) : _offset);
        var width = TrackWidth;
        _verticalTrack.IsVisible = _trackRight;
        _horizontalTrack.IsVisible = _trackBottom;
        _verticalTrack.Arrange(_trackRight ? new Rect(viewport.Right, viewport.Y, width, viewport.Height) : new Rect(content.X, content.Y, 0, 0));
        _horizontalTrack.Arrange(_trackBottom ? new Rect(viewport.X, viewport.Bottom, viewport.Width, width) : new Rect(content.X, content.Y, 0, 0));
        _verticalThumb.Arrange(_verticalThumb.Place(viewport, content));
        _horizontalThumb.Arrange(_horizontalThumb.Place(viewport, content));
        // As wide as the viewport, its content as wide as the viewport's (known now that it is arranged).
        _header?.Arrange(new Rect(all.X, all.Y, viewport.Width, headerHeight));
    }

    /// <summary>Where the viewport goes in <paramref name="content"/>: all of it, less the tracks set aside.</summary>
    private Rect ViewportIn(Rect content)
    {
        var tracks = Tracks();
        return new Rect(content.X, content.Y, MathF.Max(0, content.Width - tracks.Width), MathF.Max(0, content.Height - tracks.Height));
    }

    protected internal override AccessibilityRole? DefaultAccessibilityRole => Platform.AccessibilityRole.ScrollArea;

    /// <summary>Paging, where the scroller scrolls vertically: how assistive technology reaches what is out of view.</summary>
    protected internal override AccessibilityActions DefaultAccessibilityActions =>
        _vertical ? AccessibilityActions.ScrollForward | AccessibilityActions.ScrollBackward : AccessibilityActions.None;

    protected internal override bool OnAccessibilityAction(AccessibilityActions action) => action switch
    {
        AccessibilityActions.ScrollForward => ScrollBy(0, ViewportSize.Height),
        AccessibilityActions.ScrollBackward => ScrollBy(0, -ViewportSize.Height),
        _ => false,
    };

    /// <summary>The scroller is hit where nothing in it is, so that it scrolls over empty space too.</summary>
    protected internal override bool HitTestCore(Point point) => true;

    /// <summary>
    /// A finger pans the scroller the ways it scrolls where its content runs past the viewport (as Android's scroll
    /// views take a drag where they have somewhere to scroll, at an end too): across, down, or both.
    /// </summary>
    protected internal override bool TakesTouchPan(Orientation axis) =>
        axis == Orientation.Horizontal ? _horizontal && MaxOffset.X > 0 : _vertical && MaxOffset.Y > 0;

    protected internal override void OnScroll(ScrollEventArgs e)
    {
        base.OnScroll(e);
        if (e.Handled) return;
        var scale = e.Unit == ScrollUnit.Line ? LineHeight : 1;
        // A scroll this scroller can't take goes on to the one around it.
        if (ScrollBy(_horizontal ? e.Delta.X * scale : 0, _vertical ? e.Delta.Y * scale : 0)) e.Handled = true;
    }

    private bool SetOffset(Point offset)
    {
        if (float.IsNaN(offset.X) || float.IsNaN(offset.Y)) throw new ArgumentException("An offset can't be NaN.", nameof(offset));
        var max = MaxOffset;
        var clamped = new Point(Math.Clamp(offset.X, 0, max.X), Math.Clamp(offset.Y, 0, max.Y));
        if (clamped == _offset) return false;
        var movedAcross = clamped.X != _offset.X;
        var movedDown = clamped.Y != _offset.Y;
        _offset = clamped;
        // Overlaid thumbs show while the content moves along them.
        if (movedDown) _verticalThumb.Reveal();
        if (movedAcross) _horizontalThumb.Reveal();
        var scale = Window?.LayoutScale ?? 1;
        // On device pixels, so the content stays sharp.
        _viewport.ChildOffset = new Point(MathF.Round(clamped.X * scale) / scale, MathF.Round(clamped.Y * scale) / scale);
        _header?.ChildOffset = new Point(_viewport.ChildOffset.X, 0);
        _verticalThumb.InvalidateArrange();
        _horizontalThumb.InvalidateArrange();
        OnOffsetChanged();
        Scrolled?.Invoke();
        return true;
    }

    /// <summary>Holds the content: clips it, moves it by the offset, and has the scroller lay it out.</summary>
    private sealed class ViewportElement : Element
    {
        private readonly Scroller _owner;

        public ViewportElement(Scroller owner)
        {
            _owner = owner;
            ClipToBounds = true;
        }

        private protected override bool SizeDependsOnChildren => _owner.ViewportSizeDependsOnContent;

        public ReadOnlySpan<Element> Contents => Children;

        public void Add(Element content) => AddChild(content);

        public void Remove(Element content) => RemoveChild(content);

        protected override void OnChildRemoved(int index, Element child)
        {
            base.OnChildRemoved(index, child);
            _owner.OnContentRemoved(child);
        }

        protected override Size MeasureOverride(Size available)
        {
            var content = _owner.MeasureContent(new Size(_owner._horizontal ? _owner.WidthAcross(available.Width) : available.Width,
                _owner._vertical ? float.PositiveInfinity : available.Height));
            // At its least, a view counts none of what scrolls in it along the way it scrolls: it can be as short as
            // anything there.
            return IsMeasuringLeast ? new Size(_owner._horizontal ? 0 : content.Width, _owner._vertical ? 0 : content.Height) : content;
        }

        protected override void ArrangeOverride(Rect content)
        {
            _owner._extent = _owner.ArrangeContent(content.Size);
        }

        protected internal override bool HitTestCore(Point point) => false;
    }

    /// <summary>
    /// Holds the header (see <see cref="SetHeader"/>): clips it to the viewport's width and moves it across with the
    /// content.
    /// </summary>
    private sealed class HeaderElement : Element
    {
        private readonly Scroller _owner;
        private readonly Element _content;

        public HeaderElement(Scroller owner, Element content)
        {
            _owner = owner;
            _content = content;
            ClipToBounds = true;
            AddChild(content);
        }

        protected override Size MeasureOverride(Size available)
        {
            var across = _owner._horizontal ? _owner.WidthAcross(available.Width) : available.Width;
            _content.Measure(new Size(across, float.PositiveInfinity));
            var desired = _content.DesiredSize;
            // No wider than the view; at its least, scrolling across, as narrow as anything, as what scrolls in it is.
            var width = _owner._horizontal && IsMeasuringLeast ? 0 : MathF.Min(desired.Width, available.Width);
            return new Size(width, desired.Height);
        }

        protected override void ArrangeOverride(Rect content)
        {
            var width = _owner._horizontal ? MathF.Max(content.Width, _owner._extent.Width) : content.Width;
            _content.Arrange(new Rect(0, 0, width, content.Height));
        }

        protected internal override bool HitTestCore(Point point) => false;
    }

    /// <summary>The width content that scrolls across is offered in a view <paramref name="viewport"/> wide: unlimited, unless a subclass sets a least width.</summary>
    private protected virtual float WidthAcross(float viewport) => float.PositiveInfinity;

    /// <summary>Whether what the content asks for changes what the scroller asks for (false for fixed-size rows).</summary>
    private protected virtual bool ViewportSizeDependsOnContent => true;

    /// <summary>The track set aside for a scroll bar beside the content, where scroll bars always show.</summary>
    private sealed class ScrollTrack : Element
    {
        protected override Size MeasureOverride(Size available) => Size.Zero;

        protected override void OnRender(DrawingContext context) =>
            context.FillRectangle(new Rect(0, 0, Bounds.Width, Bounds.Height), Theme.ScrollTrack);
    }

    /// <summary>
    /// A scroll bar's thumb along one edge, shown when the content extends past the viewport: in its track where
    /// scroll bars always show; else over the content while it scrolls, or while the pointer is on the thumb or drags
    /// it, fading out a moment after (the pointer coming over where it is shows it again).
    /// </summary>
    internal sealed class ScrollThumb : Element
    {
        public const float Inset = 2;
        private const float MinLength = 24;

        /// <summary>How long an overlaid thumb stays after the content stops moving and the pointer leaves it.</summary>
        public static readonly TimeSpan HoldTime = TimeSpan.FromSeconds(1);

        /// <summary>How long it takes to fade out.</summary>
        public static readonly TimeSpan FadeTime = TimeSpan.FromMilliseconds(300);

        private readonly Scroller _owner;
        private readonly Orientation _orientation;
        private bool _dragging;
        private long _pointer;
        private float _dragStart;
        private float _offsetStart;
        private bool _hovered;
        // Whether the content ran past the viewport along the thumb at the last arrange.
        private bool _needed;
        private DispatcherTimer? _hold;
        // Its opacity, which fades out once held long enough; made while it is in a window.
        private Animation<float>? _fade;

        public ScrollThumb(Scroller owner, Orientation orientation)
        {
            _owner = owner;
            _orientation = orientation;
            // Overlaid, it shows when it is first needed, and only then: until the content moves.
            Opacity = 0;
            PointerEnter += () =>
            {
                _hovered = true;
                Reveal();
            };
            PointerLeave += () =>
            {
                _hovered = false;
                Hold();
            };
        }

        private bool IsVertical => _orientation == Orientation.Vertical;

        private bool Overlaid => _owner._style == ScrollBarStyle.Overlay;

        /// <summary>
        /// Shows an overlaid thumb fully, for a moment from now (or for as long as the pointer is on it or drags it);
        /// nothing for one that always shows.
        /// </summary>
        public void Reveal()
        {
            if (!Overlaid) return;
            _fade?.JumpTo(1);
            Opacity = 1;
            Hold();
        }

        /// <summary>Starts the moment an overlaid thumb stays before fading, unless the pointer is on it or drags it.</summary>
        private void Hold()
        {
            if (!Overlaid || _hovered || _dragging || Opacity == 0 || Window is not { } window) return;
            _hold ??= window.Dispatcher.CreateTimer(Fade);
            _hold.Start(HoldTime);
        }

        private void Fade()
        {
            if (_hovered || _dragging || !Overlaid) return;
            _fade?.Target = 0;
        }

        protected override void OnAttached()
        {
            base.OnAttached();
            if (Window is not { } window) return;
            _fade = new Animation<float>(window, Opacity, FadeTime, Easing.Linear, static (from, to, t) => Interpolate.Number(from, to, t), "a scroll bar fading out");
            _fade.ValueChanged += opacity => Opacity = opacity;
        }

        protected override void OnDetached()
        {
            base.OnDetached();
            _hold?.Dispose();
            _hold = null;
            _fade?.Dispose();
            _fade = null;
            _hovered = false;
            if (Overlaid) Opacity = 0;
        }

        /// <summary>
        /// Where the thumb goes, along the side of <paramref name="viewport"/> it scrolls, at the edge of the
        /// scroller's <paramref name="content"/> area: in the track beside the viewport where scroll bars always
        /// show, over the content's edge where they are overlaid.
        /// </summary>
        public Rect Place(Rect viewport, Rect content)
        {
            var extent = IsVertical ? _owner._extent.Height : _owner._extent.Width;
            var view = IsVertical ? viewport.Height : viewport.Width;
            var scrolls = IsVertical ? _owner._vertical : _owner._horizontal;
            var needed = scrolls && extent > view + 0.5f;
            // Overlaid, one that comes to be needed shows, so it can be seen that the content scrolls.
            if (needed && !_needed) Reveal();
            _needed = needed;
            IsVisible = needed;
            if (!Overlaid)
            {
                _hold?.Stop();
                _fade?.JumpTo(1);
                Opacity = 1;
            }
            if (!IsVisible) return new Rect(content.X, content.Y, 0, 0);
            var width = Theme.ScrollBarWidth;
            var (track, max) = Track(viewport);
            // Never longer than its track: a scroller too short for the least length is all thumb, and one with no
            // track has none.
            var length = MathF.Min(track, MathF.Max(MinLength, track * view / extent));
            if (length <= 0) return new Rect(content.X, content.Y, 0, 0);
            var offset = IsVertical ? _owner._offset.Y : _owner._offset.X;
            var position = Inset + (track - length) * (max > 0 ? offset / max : 0);
            return IsVertical
                ? new Rect(content.Right - width - Inset, viewport.Y + position, width, length)
                : new Rect(viewport.X + position, content.Bottom - width - Inset, length, width);
        }

        private (float Track, float MaxOffset) Track(Rect viewport)
        {
            var view = IsVertical ? viewport.Height : viewport.Width;
            var extent = IsVertical ? _owner._extent.Height : _owner._extent.Width;
            return (MathF.Max(0, view - 2 * Inset), MathF.Max(0, extent - view));
        }

        protected override Size MeasureOverride(Size available) => Size.Zero;

        protected override void OnRender(DrawingContext context)
        {
            var bounds = new Rect(0, 0, Bounds.Width, Bounds.Height);
            context.FillRectangle(bounds, Theme.ScrollThumb, new CornerRadius(MathF.Min(bounds.Width, bounds.Height) / 2));
        }

        protected internal override bool HitTestCore(Point point) => true;

        protected internal override bool UsesPresses => true;

        /// <summary>
        /// A thumb that always shows is a scroll bar, dragged along by a finger as by the mouse; an overlaid one only
        /// shows where the content is, as a phone's does, and a finger on it scrolls the content.
        /// </summary>
        private protected override TouchDrags DefaultTouchDrags =>
            Overlaid ? TouchDrags.None : IsVertical ? TouchDrags.Vertical : TouchDrags.Horizontal;

        protected internal override void OnPointerDown(PointerEventArgs e)
        {
            base.OnPointerDown(e);
            if (e.Handled || e.ChangedButton != PointerButtons.Primary) return;
            e.Capture(this);
            _dragging = true;
            _pointer = e.PointerId;
            _dragStart = IsVertical ? e.Position.Y : e.Position.X;
            _offsetStart = IsVertical ? _owner._offset.Y : _owner._offset.X;
            Reveal();
            e.Handled = true;
        }

        protected internal override void OnPointerMove(PointerEventArgs e)
        {
            base.OnPointerMove(e);
            if (!_dragging || e.PointerId != _pointer) return;
            var content = _owner._viewport.Bounds;
            var (track, max) = Track(content);
            var length = IsVertical ? Bounds.Height : Bounds.Width;
            var room = track - length;
            if (room > 0)
            {
                var moved = (IsVertical ? e.Position.Y : e.Position.X) - _dragStart;
                var offset = _offsetStart + moved * max / room;
                _owner.SetOffset(IsVertical ? new Point(_owner._offset.X, offset) : new Point(offset, _owner._offset.Y));
            }
            e.Handled = true;
        }

        protected internal override void OnPointerUp(PointerEventArgs e)
        {
            base.OnPointerUp(e);
            if (!_dragging || e.PointerId != _pointer) return;
            _dragging = false;
            Hold();
            e.Handled = true;
        }

        protected internal override void OnPointerCancel(PointerEventArgs e)
        {
            base.OnPointerCancel(e);
            _dragging = false;
            Hold();
        }
    }

    internal override void AddDetails(ElementDetails details)
    {
        details.Add("Offset", ElementDetails.Point(Offset));
        details.Add("Extent", ElementDetails.Size(Extent));
        details.Add("Viewport", ElementDetails.Size(ViewportSize));
        details.Add("Scrolls", HorizontalScroll && VerticalScroll ? "both ways" : HorizontalScroll ? "horizontally" : VerticalScroll ? "vertically" : "no");
    }
}

/// <summary>Shows one element, scrolled when it is larger than the scroll view: up and down by default, or across.</summary>
public class ScrollView : Scroller
{
    private Element? _content;
    private bool _contentShrinks;
    // The content's least width as last measured, while it shrinks.
    private float _leastWidth;
    private float _minContentWidth = float.NaN;

    public ScrollView()
    {
    }

    public ScrollView(Element content)
    {
        Content = content;
    }

    /// <summary>What the scroll view shows.</summary>
    /// <exception cref="InvalidOperationException">The element is already in a tree.</exception>
    public Element? Content
    {
        get => _content;
        set
        {
            if (ReferenceEquals(_content, value)) return;
            if (_content is not null) RemoveContent(_content);
            _content = value;
            if (value is not null) AddContent(value);
        }
    }

    /// <summary>
    /// With <see cref="Scroller.HorizontalScroll"/>, the least width the content is laid out at: the content is as
    /// wide as the view (text wraps at its width) until the view is narrower than this, and then this wide, scrolling
    /// across; as a web page with a least width scrolls sideways only in a narrow window. NaN (the default) gives the
    /// content unlimited width, so it is as wide as it asks for.
    /// </summary>
    public float MinContentWidth
    {
        get => _minContentWidth;
        set
        {
            if (!float.IsNaN(value) && !(value >= 0 && float.IsFinite(value)))
            {
                throw new ArgumentOutOfRangeException(nameof(value), value, "A least width is zero or more and finite, or NaN for none.");
            }
            if (_minContentWidth.Equals(value)) return;
            _minContentWidth = value;
            InvalidateContentMeasure();
        }
    }

    /// <summary>
    /// With <see cref="Scroller.HorizontalScroll"/>, whether the content is laid out as wide as the view, what shrinks in
    /// it (a flex row's children) shrinking down to its least width (CSS's min-content, see
    /// <see cref="Element.MeasureLeast"/>), and only narrower than that scrolls across, at that width: as a flex row in
    /// a box that scrolls sideways does on the web, as a tab strip does. With <see cref="MinContentWidth"/> as well, it
    /// is laid out at least that wide too. False (the default) gives it the width <see cref="MinContentWidth"/> says.
    /// </summary>
    public bool ContentShrinks
    {
        get => _contentShrinks;
        set
        {
            if (_contentShrinks == value) return;
            _contentShrinks = value;
            InvalidateContentMeasure();
        }
    }

    private protected override float WidthAcross(float viewport)
    {
        var least = _contentShrinks ? MathF.Max(_leastWidth, float.IsNaN(_minContentWidth) ? 0 : _minContentWidth) : _minContentWidth;
        return _contentShrinks || !float.IsNaN(least) ? MathF.Max(viewport, least) : float.PositiveInfinity;
    }

    protected override void OnContentRemoved(Element content)
    {
        base.OnContentRemoved(content);
        if (ReferenceEquals(content, _content)) _content = null;
    }

    protected override Size MeasureContent(Size available)
    {
        if (_content is null) return Size.Zero;
        if (_contentShrinks && HorizontalScroll)
        {
            // How narrow it can be, then as wide as the view (offered as available) unless narrower than that.
            _content.MeasureLeast(new Size(0, available.Height));
            _leastWidth = _content.DesiredSize.Width;
            available = new Size(MathF.Max(available.Width, _leastWidth), available.Height);
        }
        _content.Measure(available);
        return _content.DesiredSize;
    }

    protected override Size ArrangeContent(Size size)
    {
        if (_content is null) return size;
        // At least as large as the viewport (and as wide as the least width given), so content that fits fills it.
        var desired = _content.DesiredSize;
        var across = WidthAcross(size.Width);
        var extent = new Size(HorizontalScroll ? MathF.Max(desired.Width, float.IsFinite(across) ? across : size.Width) : size.Width,
            VerticalScroll ? MathF.Max(desired.Height, size.Height) : size.Height);
        _content.Arrange(new Rect(0, 0, extent.Width, extent.Height));
        return extent;
    }
}
