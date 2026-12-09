using Cis.Graphics;
using Cis.Platform;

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
    private readonly ScrollThumb _verticalThumb;
    private readonly ScrollThumb _horizontalThumb;
    private Point _offset;
    private Size _extent;
    private bool _horizontal;
    private bool _vertical = true;

    protected Scroller()
    {
        _viewport = new ViewportElement(this);
        _verticalThumb = new ScrollThumb(this, Orientation.Vertical);
        _horizontalThumb = new ScrollThumb(this, Orientation.Horizontal);
        AddChild(_viewport);
        AddChild(_verticalThumb);
        AddChild(_horizontalThumb);
    }

    /// <summary>Raised when the offset changes.</summary>
    public event Action? Scrolled;

    /// <summary>Whether the content scrolls across (it is given unlimited width to measure in).</summary>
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

    /// <summary>Measures and arranges the content again in the next frame (<see cref="MeasureContent"/> and <see cref="ArrangeContent"/> run).</summary>
    protected void InvalidateContentMeasure() => _viewport.InvalidateMeasure();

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
        var viewport = _viewport.BoundsInWindow;
        var shift = _viewport.ChildOffset;
        ScrollIntoView(new Rect(target.X - viewport.X + shift.X, target.Y - viewport.Y + shift.Y, target.Width, target.Height));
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

    protected override Size MeasureOverride(Size available)
    {
        _viewport.Measure(available);
        _verticalThumb.Measure(available);
        _horizontalThumb.Measure(available);
        return _viewport.DesiredSize;
    }

    protected override void ArrangeOverride(Rect content)
    {
        _viewport.Arrange(content);
        // The extent may have shrunk under the offset.
        SetOffset(_offset);
        _verticalThumb.Arrange(_verticalThumb.Place(content));
        _horizontalThumb.Arrange(_horizontalThumb.Place(content));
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
        _offset = clamped;
        var scale = Window?.LayoutScale ?? 1;
        // On device pixels, so the content stays sharp.
        _viewport.ChildOffset = new Point(MathF.Round(clamped.X * scale) / scale, MathF.Round(clamped.Y * scale) / scale);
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

        protected override Size MeasureOverride(Size available) =>
            _owner.MeasureContent(new Size(_owner._horizontal ? float.PositiveInfinity : available.Width, _owner._vertical ? float.PositiveInfinity : available.Height));

        protected override void ArrangeOverride(Rect content)
        {
            _owner._extent = _owner.ArrangeContent(content.Size);
        }

        protected internal override bool HitTestCore(Point point) => false;
    }

    /// <summary>Whether what the content asks for changes what the scroller asks for (false for fixed-size rows).</summary>
    private protected virtual bool ViewportSizeDependsOnContent => true;

    /// <summary>A scroll bar's thumb, over the content along one edge, shown when the content extends past the viewport.</summary>
    private sealed class ScrollThumb : Element
    {
        private const float Inset = 2;
        private const float MinLength = 24;

        private readonly Scroller _owner;
        private readonly Orientation _orientation;
        private bool _dragging;
        private long _pointer;
        private float _dragStart;
        private float _offsetStart;

        public ScrollThumb(Scroller owner, Orientation orientation)
        {
            _owner = owner;
            _orientation = orientation;
        }

        private bool IsVertical => _orientation == Orientation.Vertical;

        /// <summary>Where the thumb goes in the scroller's content area.</summary>
        public Rect Place(Rect content)
        {
            var extent = IsVertical ? _owner._extent.Height : _owner._extent.Width;
            var view = IsVertical ? content.Height : content.Width;
            var scrolls = IsVertical ? _owner._vertical : _owner._horizontal;
            IsVisible = scrolls && extent > view + 0.5f;
            if (!IsVisible) return new Rect(content.X, content.Y, 0, 0);
            var width = Theme.ScrollBarWidth;
            var (track, max) = Track(content);
            var length = MathF.Max(MinLength, track * view / extent);
            var offset = IsVertical ? _owner._offset.Y : _owner._offset.X;
            var position = Inset + (track - length) * (max > 0 ? offset / max : 0);
            return IsVertical
                ? new Rect(content.Right - width - Inset, content.Y + position, width, length)
                : new Rect(content.X + position, content.Bottom - width - Inset, length, width);
        }

        private (float Track, float MaxOffset) Track(Rect content)
        {
            var view = IsVertical ? content.Height : content.Width;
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

        protected internal override void OnPointerDown(PointerEventArgs e)
        {
            base.OnPointerDown(e);
            if (e.Handled || e.ChangedButton != PointerButtons.Primary) return;
            e.Capture(this);
            _dragging = true;
            _pointer = e.PointerId;
            _dragStart = IsVertical ? e.Position.Y : e.Position.X;
            _offsetStart = IsVertical ? _owner._offset.Y : _owner._offset.X;
            e.Handled = true;
        }

        protected internal override void OnPointerMove(PointerEventArgs e)
        {
            base.OnPointerMove(e);
            if (!_dragging || e.PointerId != _pointer) return;
            var content = _owner.ContentBounds;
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
            e.Handled = true;
        }

        protected internal override void OnPointerCancel(PointerEventArgs e)
        {
            base.OnPointerCancel(e);
            _dragging = false;
        }
    }
}

/// <summary>Shows one element, scrolled when it is larger than the scroll view: up and down by default, or across.</summary>
public class ScrollView : Scroller
{
    private Element? _content;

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

    protected override void OnContentRemoved(Element content)
    {
        base.OnContentRemoved(content);
        if (ReferenceEquals(content, _content)) _content = null;
    }

    protected override Size MeasureContent(Size available)
    {
        if (_content is null) return Size.Zero;
        _content.Measure(available);
        return _content.DesiredSize;
    }

    protected override Size ArrangeContent(Size size)
    {
        if (_content is null) return size;
        // At least as large as the viewport, so content that fits fills it.
        var desired = _content.DesiredSize;
        var extent = new Size(HorizontalScroll ? MathF.Max(desired.Width, size.Width) : size.Width, VerticalScroll ? MathF.Max(desired.Height, size.Height) : size.Height);
        _content.Arrange(new Rect(0, 0, extent.Width, extent.Height));
        return extent;
    }
}
