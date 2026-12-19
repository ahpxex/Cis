using Cis.Graphics;
using Cis.Reactive;

namespace Cis.UI;

// Layout: the properties that say where an element goes and how big it is, and measuring and arranging it.
public abstract partial class Element
{
    // ---- Layout properties -----------------------------------------------------------------------------------

    /// <summary>Space around the element, outside its bounds.</summary>
    public Thickness Margin
    {
        get => _margin;
        set => SetMeasured(ref _margin, value);
    }

    /// <summary>Space between the element's border and its content; until set, the element's default (see <see cref="DefaultPadding"/>).</summary>
    public Thickness Padding
    {
        get => _hasPadding ? _padding : DefaultPadding;
        set
        {
            var old = Padding;
            _padding = value;
            _hasPadding = true;
            if (old == value) return;
            InvalidateMeasure();
            InvalidateVisual();
        }
    }

    /// <summary>
    /// The padding of an element whose <see cref="Padding"/> wasn't set: none, unless a control takes it from its
    /// theme (a button's is <see cref="UI.Theme.ControlPadding"/>). A new theme measures the element again.
    /// </summary>
    protected virtual Thickness DefaultPadding => default;

    /// <summary>
    /// The brush for text and icons drawn in the element and its subtree (labels, a text box's text); null (the
    /// default) leaves it to the ancestors, and at the root to the theme. An element's own is used even while it is
    /// disabled; one inherited gives way to the theme's disabled foreground there.
    /// </summary>
    public Brush? Foreground
    {
        get => _foreground;
        set
        {
            if (_foreground == value) return;
            _foreground = value;
            InvalidateVisualTree();
        }
    }

    /// <summary>
    /// The brush the element suggests for text and icons drawn inside it that weren't given their own: its
    /// <see cref="Foreground"/>, else what a control picks (a label in an accent button draws in
    /// <see cref="UI.Theme.AccentForeground"/>), or null to leave it to its ancestors; at the root, the theme's
    /// foreground. An override calls <see cref="InvalidateVisualTree"/> when what it picks changes.
    /// </summary>
    protected internal virtual Brush? ContentForeground => _foreground;

    /// <summary>The foreground for text and icons in the element: the nearest suggestion at or above it, else the theme's.</summary>
    public Brush InheritedForeground
    {
        get
        {
            for (var element = this; element is not null; element = element.InheritsFrom)
            {
                if (element.ContentForeground is { } brush) return brush;
            }
            return Theme.Foreground;
        }
    }

    /// <summary>
    /// The brush the element suggests for secondary text and icons inside it (<see cref="LabelStyle.Secondary"/>, a
    /// count, a caption) that weren't given their own, or null to leave it to its ancestors; at the root, the theme's
    /// <see cref="UI.Theme.SecondaryForeground"/>. What a selected row of a list picks over its theme's
    /// <see cref="UI.Theme.SelectionForeground"/>, as text not in it would no longer read on the selection. An override
    /// calls <see cref="InvalidateVisualTree"/> when what it picks changes.
    /// </summary>
    internal virtual Brush? SecondaryContentForeground => null;

    /// <summary>The foreground for secondary text and icons in the element: the nearest suggestion above it, else the theme's secondary foreground.</summary>
    internal Brush InheritedSecondaryForeground
    {
        get
        {
            for (var element = InheritsFrom; element is not null; element = element.InheritsFrom)
            {
                if (element.SecondaryContentForeground is { } brush) return brush;
            }
            return Theme.SecondaryForeground;
        }
    }

    /// <summary>
    /// The brush the element suggests for text and icons inside it while they are disabled, when they weren't given
    /// their own: what a control picks to fade its content with itself (a label in a disabled accent button draws in its
    /// accent foreground, faded), or null to leave it to its ancestors; at the root, the theme's
    /// <see cref="UI.Theme.DisabledForeground"/>. An override calls <see cref="InvalidateVisualTree"/> when what it
    /// picks changes.
    /// </summary>
    protected internal virtual Brush? DisabledContentForeground => null;

    /// <summary>The foreground for disabled text and icons in the element: the nearest suggestion at or above it, else the theme's disabled foreground.</summary>
    public Brush InheritedDisabledForeground
    {
        get
        {
            for (var element = this; element is not null; element = element.InheritsFrom)
            {
                if (element.DisabledContentForeground is { } brush) return brush;
            }
            return Theme.DisabledForeground;
        }
    }

    /// <summary>
    /// The weight the element suggests for text inside it that wasn't given its own (a button's words are set a step
    /// heavier than body text), or NaN to leave it to its ancestors. Followed up through parents only, not from a popup
    /// to its anchor: a menu opened from a button sets its items as menus do. An override calls
    /// <see cref="InvalidateMeasureTree"/> when what it suggests changes, as the text then takes another width.
    /// </summary>
    protected internal virtual float ContentFontWeight => float.NaN;

    /// <summary>The weight for text in the element without its own: the nearest suggestion at or above it, or NaN for the font's.</summary>
    internal float InheritedFontWeight
    {
        get
        {
            for (var element = this; element is not null; element = element.Parent)
            {
                var weight = element.ContentFontWeight;
                if (!float.IsNaN(weight)) return weight;
            }
            return float.NaN;
        }
    }

    private bool? _scalesText;

    /// <summary>
    /// Whether text in the element and its subtree grows with the user's text size (<see cref="Window.TextScale"/>):
    /// true or false for the element and what is in it (unless something in it says otherwise), or null (the default)
    /// to do as its parent does; at the top of the tree, it does. False keeps sizes as given, for text whose size is part
    /// of a drawing (a glyph used as an icon, digits fitted to a fixed dial) rather than text to read: the user's larger
    /// text is an accessibility need, so keep it for what is read. Followed up through parents only, not from a popup to
    /// its anchor: a menu opened from a fixed-size dial sets its items as menus do.
    /// </summary>
    public bool? ScalesText
    {
        get => _scalesText;
        set
        {
            if (_scalesText == value) return;
            _scalesText = value;
            InvalidateMeasureTree();
        }
    }

    /// <summary>Whether text in the element grows with the user's text size: the nearest <see cref="ScalesText"/> at or above it, else true.</summary>
    internal bool TextScales
    {
        get
        {
            for (var element = this; element is not null; element = element.Parent)
            {
                if (element._scalesText is { } scales) return scales;
            }
            return true;
        }
    }

    /// <summary>
    /// The size text of <paramref name="fontSize"/> logical units shows at in the element: grown by its window's text
    /// scale (<see cref="Window.TextScale"/>, <see cref="TextScaling.Apply"/>) unless the element keeps sizes as given
    /// (<see cref="ScalesText"/>); as given outside a window. Not tracked: for an element setting its text as it
    /// measures, which the window measures again when the text scale changes. A control laying out text of its own
    /// calls it with its size, as labels and text boxes do.
    /// </summary>
    protected internal float ScaleFontSize(float fontSize) =>
        Window is { } window && window.TextScaleNow is var scale && scale != 1 && TextScales ? TextScaling.Apply(fontSize, scale) : fontSize;

    /// <summary>
    /// A fixed <paramref name="length"/> of room for text, given for text at the theme's body size, as it is at the
    /// user's text size: grown in the proportion the body text grows in the element (<see cref="ScaleFontSize"/>), up
    /// to whole device pixels, so the text still fits; exactly <paramref name="length"/> where text keeps its size. For
    /// room a control or an app sets aside for a line of text (a list's rows, a calendar's days), as an em in CSS; not
    /// for icons, borders or spacing, which keep their sizes. Not tracked, as <see cref="ScaleFontSize"/>.
    /// </summary>
    protected internal float GrowWithText(float length)
    {
        var size = Theme.FontSize;
        var grown = ScaleFontSize(size);
        return grown == size ? length : MeasuredLength(length * grown / size, LayoutScale);
    }

    /// <summary>A fixed width, or NaN (the default) for the width the content asks for or the slot gives.</summary>
    public float Width
    {
        get => _width;
        set => SetMeasured(ref _width, CheckLength(value, allowNaN: true));
    }

    /// <summary>A fixed height, or NaN (the default) for the height the content asks for or the slot gives.</summary>
    public float Height
    {
        get => _height;
        set => SetMeasured(ref _height, CheckLength(value, allowNaN: true));
    }

    public float MinWidth
    {
        get => _minWidth;
        set => SetMeasured(ref _minWidth, CheckLength(value, allowNaN: false));
    }

    public float MinHeight
    {
        get => _minHeight;
        set => SetMeasured(ref _minHeight, CheckLength(value, allowNaN: false));
    }

    public float MaxWidth
    {
        get => _maxWidth;
        set => SetMeasured(ref _maxWidth, CheckLength(value, allowNaN: false));
    }

    public float MaxHeight
    {
        get => _maxHeight;
        set => SetMeasured(ref _maxHeight, CheckLength(value, allowNaN: false));
    }

    /// <summary>How the element is placed across its slot's width.</summary>
    public Alignment HorizontalAlignment
    {
        get => _horizontalAlignment;
        set
        {
            if (_horizontalAlignment == value) return;
            _horizontalAlignment = value;
            InvalidateArrange();
        }
    }

    /// <summary>How the element is placed across its slot's height.</summary>
    public Alignment VerticalAlignment
    {
        get => _verticalAlignment;
        set
        {
            if (_verticalAlignment == value) return;
            _verticalAlignment = value;
            InvalidateArrange();
        }
    }

    /// <summary>
    /// Whether the element is shown. A hidden element takes no space, draws nothing and gets no input. It reads false
    /// too while the panel holding it has put it away (a toolbar's command that didn't fit, offered in its "More" menu
    /// instead), or while the control has hidden itself (a closed <see cref="InfoBar"/>), whatever it was set to; set
    /// to true, it shows again once the panel has room for it, or the control shows itself again.
    /// </summary>
    public bool IsVisible
    {
        get => _isVisible;
        set
        {
            if (_wantsVisible == value) return;
            _wantsVisible = value;
            Show(value && !_isPutAway && !_hidesItself, byPanel: false);
        }
    }

    /// <summary>
    /// Whether the control has hidden itself (a closed <see cref="InfoBar"/>), apart from what the app set
    /// <see cref="IsVisible"/> to: hidden then, taking no room, as if the app had hidden it; shown again as the app has
    /// it once the control shows itself.
    /// </summary>
    private protected bool HidesItself
    {
        get => _hidesItself;
        set
        {
            if (_hidesItself == value) return;
            _hidesItself = value;
            Show(_wantsVisible && !_isPutAway && !value, byPanel: false);
        }
    }

    /// <summary>
    /// Whether the panel holding the element has put it away for want of room (<see cref="Toolbar"/>): hidden then
    /// (<see cref="IsVisible"/> reads false) but measured still, at the size it would ask for shown, so that the panel
    /// knows when it fits again.
    /// </summary>
    /// <remarks>
    /// Only the panel holding it sets it, while measuring itself: nothing above it is told, as the panel lays it out
    /// (and hides or shows it) in the same measure.
    /// </remarks>
    internal bool IsPutAway
    {
        get => _isPutAway;
        set
        {
            if (_isPutAway == value) return;
            _isPutAway = value;
            Show(_wantsVisible && !_hidesItself && !value, byPanel: true);
        }
    }

    /// <summary>Whether the element wants to be shown, as the app set <see cref="IsVisible"/> and it hasn't hidden itself, though put away.</summary>
    internal bool WantsVisible => _wantsVisible && !_hidesItself;

    /// <summary>
    /// Shows or hides the element, telling the window. Put away or back by the panel holding it (<paramref name="byPanel"/>),
    /// what it asks for doesn't change (it is measured either way) and the panel, measuring, lays it out: only where it
    /// goes is to be found again.
    /// </summary>
    private void Show(bool value, bool byPanel)
    {
        if (_isVisible == value) return;
        _isVisible = value;
        if (Window is { } listing) listing.ListingVersion++;
        if (byPanel) _dirty |= Dirty.Arrange;
        else InvalidateMeasure();
        if (!value) Window?.OnHidden(this);
        // Shown where it was, it may be under a still pointer without moving.
        else Window?.OnElementsMoved();
        Window?.OnAccessibilityExposureChanged(this);
        OnShownChanged();
        // Showing or hiding it, or what it is in, may change which modal is active.
        if (Window is { HasModals: true } window)
        {
            if (value && ActsModal) window.OnModalShown(this);
            else window.OnModalsChanged();
        }
    }

    /// <summary>The element was shown or hidden (<see cref="IsVisible"/> changed), by the app, its panel or itself.</summary>
    private protected virtual void OnShownChanged()
    {
    }

    // ---- Layout ----------------------------------------------------------------------------------------------

    /// <summary>The size the element asked for in the last measure, margin included.</summary>
    public Size DesiredSize { get; private set; }

    /// <summary>Where the last arrange put the element, in its parent's coordinates (margin excluded).</summary>
    public Rect Bounds { get; private set; }

    /// <summary>The element's bounds in the window's coordinates, as last arranged.</summary>
    public Rect BoundsInWindow
    {
        get
        {
            var bounds = Bounds;
            for (var ancestor = Parent; ancestor is not null; ancestor = ancestor.Parent)
            {
                bounds = bounds.Offset(ancestor.Bounds.X - ancestor._childOffset.X, ancestor.Bounds.Y - ancestor._childOffset.Y);
            }
            return bounds;
        }
    }

    /// <summary>
    /// What of <paramref name="area"/> (in the window's coordinates) the element's ancestors leave visible: cut by
    /// every ancestor that clips its children (<see cref="ClipToBounds"/>), as drawing does. The window's own edges
    /// are left to the platform.
    /// </summary>
    internal Rect VisibleInWindow(Rect area)
    {
        for (var ancestor = Parent; ancestor is not null && !area.IsEmpty; ancestor = ancestor.Parent)
        {
            if (ancestor.ClipToBounds) area = area.Intersect(ancestor.BoundsInWindow);
        }
        return area;
    }

    /// <summary>The area inside the border and padding, in the element's own coordinates: where content goes.</summary>
    public Rect ContentBounds
    {
        get
        {
            var chrome = Chrome;
            return new Rect(chrome.Left, chrome.Top, MathF.Max(0, Bounds.Width - chrome.Horizontal), MathF.Max(0, Bounds.Height - chrome.Vertical));
        }
    }

    /// <summary>The room inside the edge before the content: the padding and the border.</summary>
    internal Thickness Chrome => Padding + new Thickness(_borderWidth > 0 ? _borderWidth : DefaultBorderWidth);

    /// <summary>Whether the element (or one below it) must be measured or arranged again.</summary>
    public bool IsLayoutDirty => (_dirty & (Dirty.Measure | Dirty.Arrange)) != 0;

    /// <summary>
    /// Works out <see cref="DesiredSize"/> for the space <paramref name="available"/> (which may be infinite along an
    /// axis, as a scrolling parent offers): margin, fixed and limiting sizes, border and padding, around what
    /// <see cref="MeasureOverride"/> asks for. Does nothing if neither the element nor the space changed.
    /// </summary>
    /// <remarks>
    /// An element that hasn't changed keeps what it found for the last few spaces it was measured in, and answers from
    /// that when measured in one of them again: a panel that measures its children more than once (a flex panel asks
    /// each for the length it wants, the least it can be and the length it gets) measures again only the children that
    /// changed, not the whole tree under each of the others. Everything the kept measurings read counts: a change to any
    /// of it measures the element again, and forgets what was kept. Arranging measures the content again if what was
    /// kept answered for another space than the content was last measured in, so what it laid out matches.
    /// </remarks>
    public void Measure(Size available)
    {
        if (float.IsNaN(available.Width) || float.IsNaN(available.Height))
        {
            throw new ArgumentException("The available size can't be NaN.", nameof(available));
        }
        var least = s_measuringLeast;
        var unchanged = (_dirty & Dirty.Measure) == 0 && _hasMeasured;
        if (unchanged && available == _lastAvailable && _lastLeast == least) return;
        if (unchanged && _measures is { } kept && kept.TryGet(available, least, LayoutScale, out var desired, out var wanted))
        {
            _lastAvailable = available;
            _lastLeast = least;
            DesiredSize = desired;
            _wanted = wanted;
            _dirty |= Dirty.Arrange;
            return;
        }
        MeasureNow(available, least, alongside: unchanged);
    }

    /// <summary>
    /// Measures the content in <paramref name="available"/>, for the least size if <paramref name="least"/>: alongside
    /// the measurings kept in <see cref="_measures"/> (keeping them, and starting to keep them if it doesn't yet), or
    /// forgetting them, the element having changed since.
    /// </summary>
    private void MeasureNow(Size available, bool least, bool alongside)
    {
        var scale = LayoutScale;
        if (!alongside)
        {
            _measures?.Clear(scale);
        }
        else if (_measures is null && (Window?.KeepsMeasures ?? true))
        {
            // Measured in another space for the first time since it changed: keep what it found for the last one.
            _measures = new MeasureCache();
            _measures.Clear(scale);
            _measures.Add(_lastAvailable, _lastLeast, DesiredSize, _wanted);
        }
        else
        {
            // Kept measurings rounded at another scale are no answer at this one.
            _measures?.ClearIfOtherScale(scale);
        }
        _lastAvailable = available;
        _lastLeast = least;
        _hasMeasured = true;
        _dirty &= ~Dirty.Measure;
        _measuringAlongside = alongside;
        // Put away, it is measured still (see IsPutAway).
        DesiredSize = WantsVisible ? MeasureCore(available) : Size.Zero;
        _measuringAlongside = false;
        _ranAvailable = available;
        _ranLeast = least;
        _measures?.Add(available, least, DesiredSize, _wanted);
        // Where it goes in its slot depends on what it asked for, and where its children go on what they did: arrange
        // again, even in the same slot.
        _dirty |= Dirty.Arrange;
    }

    private Size MeasureCore(Size available)
    {
        var margin = _margin;
        var outer = available.Deflate(margin);
        Limits(_width, _minWidth, _maxWidth, out var minWidth, out var maxWidth);
        Limits(_height, _minHeight, _maxHeight, out var minHeight, out var maxHeight);
        var chrome = Chrome;
        var constraint = new Size(Clamp(outer.Width, minWidth, maxWidth), Clamp(outer.Height, minHeight, maxHeight));
        var content = MeasureContent(constraint.Deflate(chrome));
        var width = Clamp(content.Width + chrome.Horizontal, minWidth, maxWidth) + margin.Horizontal;
        var height = Clamp(content.Height + chrome.Vertical, minHeight, maxHeight) + margin.Vertical;
        _wanted = new Size(width, height);
        // Never more than offered: what doesn't fit overflows the slot it gets. Measured for the least size, all of it,
        // so that the elements around it count it in theirs.
        if (s_measuringLeast) return _wanted;
        return new Size(MathF.Min(width, available.Width), MathF.Min(height, available.Height));
    }

    /// <summary>
    /// Measures the element as <see cref="Measure"/> does, but for the least size it can take in
    /// <paramref name="available"/> without its content running past it (CSS's min-content size; offered no room along
    /// an axis, that is the least it can be along it): text breaks only where it may (between words, not inside one
    /// that is too long for the line), and <see cref="DesiredSize"/> is all the element asks for even where that is more
    /// than offered, so the elements around it count it in theirs. Content that scrolls along an axis counts nothing
    /// along it. A <see cref="Flex"/> asks this of a child it shrinks, to keep it from going shorter. The element is
    /// measured again (for the size it wants) when next measured with <see cref="Measure"/>, even in the same space.
    /// </summary>
    public void MeasureLeast(Size available)
    {
        var outer = s_measuringLeast;
        s_measuringLeast = true;
        try
        {
            Measure(available);
        }
        finally
        {
            s_measuringLeast = outer;
        }
    }

    /// <summary>
    /// Whether the measuring under way is for the least size (<see cref="MeasureLeast"/>): a control that lays text out
    /// in <see cref="MeasureOverride"/> keeps words whole then, and one whose content scrolls counts none of it along
    /// the axes it scrolls.
    /// </summary>
    protected static bool IsMeasuringLeast => s_measuringLeast;

    private Size MeasureContent(Size available)
    {
        if (_measureReaction is null)
        {
            using (Enter()) _measureReaction = new Reaction(InvalidateMeasure, "Measuring");
            _runMeasure = RunMeasure;
        }
        _measureInput = available;
        if (_measuringAlongside) _measureReaction.RunAlongside(_runMeasure!);
        else _measureReaction.Run(_runMeasure!);
        var size = _measureOutput;
        var scale = LayoutScale;
        return new Size(MeasuredLength(size.Width, scale), MeasuredLength(size.Height, scale));
    }

    /// <summary>The scale measured lengths are rounded at: the window's, or 1 outside one.</summary>
    internal float LayoutScale => Window?.LayoutScale ?? 1;

    /// <summary>
    /// A length as measuring gives it: up to whole device pixels at <paramref name="scale"/>, so that the content gets at
    /// least what it asked for once its edges are rounded (text measured at 50.3 and given 50 would wrap); 0 for none.
    /// A control keeping room for content it doesn't show yet rounds it the same way.
    /// </summary>
    internal static float MeasuredLength(float value, float scale) =>
        float.IsFinite(value) && value > 0 ? MathF.Ceiling(value * scale - 1e-3f) / scale : 0;

    private void RunMeasure() => _measureOutput = MeasureOverride(_measureInput);

    /// <summary>
    /// The size the content needs within <paramref name="available"/> (inside padding and border; infinite along an
    /// axis where the parent sets no limit). Measure the children here. The default measures each child with the
    /// whole space and asks for the largest, as for children drawn over one another.
    /// </summary>
    protected virtual Size MeasureOverride(Size available)
    {
        var width = 0f;
        var height = 0f;
        for (var i = 0; i < _childCount; i++)
        {
            var child = _children[i];
            child.Measure(available);
            width = MathF.Max(width, child.DesiredSize.Width);
            height = MathF.Max(height, child.DesiredSize.Height);
        }
        return new Size(width, height);
    }

    /// <summary>
    /// Places the element in <paramref name="slot"/> (in the parent's coordinates) by its alignment and size, then
    /// lets <see cref="ArrangeOverride"/> place the children. Does nothing if neither the element nor the slot changed.
    /// </summary>
    /// <remarks>
    /// The element's edges are rounded to the window's device pixels, so it draws sharp whatever its size, alignment
    /// or the display's scale. Edges are rounded rather than sizes: elements that meet before rounding meet after it.
    /// </remarks>
    public void Arrange(Rect slot)
    {
        if (!float.IsFinite(slot.X) || !float.IsFinite(slot.Y) || float.IsNaN(slot.Width) || float.IsNaN(slot.Height))
        {
            throw new ArgumentException("The slot must have a finite position and a size that isn't NaN.", nameof(slot));
        }
        if ((_dirty & Dirty.Measure) != 0)
        {
            Measure(_hasMeasured ? _lastAvailable : slot.Size);
        }
        else if (_hasMeasured && (_ranAvailable != _lastAvailable || _ranLeast != _lastLeast))
        {
            // What it asked for was kept from measuring in this space before, but the content was last measured in
            // another: measure it here again, so what it laid out (and its children's) is for this space. The children
            // answer from what they kept.
            var outer = s_measuringLeast;
            s_measuringLeast = _lastLeast;
            try
            {
                MeasureNow(_lastAvailable, _lastLeast, alongside: true);
            }
            finally
            {
                s_measuringLeast = outer;
            }
        }
        if ((_dirty & Dirty.Arrange) == 0 && slot == _lastSlot) return;
        _lastSlot = slot;
        _dirty &= ~Dirty.Arrange;
        if (!_isVisible)
        {
            SetBounds(new Rect(slot.X, slot.Y, 0, 0));
            return;
        }
        var inner = Deflate(slot, _margin);
        Limits(_width, _minWidth, _maxWidth, out var minWidth, out var maxWidth);
        Limits(_height, _minHeight, _maxHeight, out var minHeight, out var maxHeight);
        var desired = DesiredSize.Deflate(_margin);
        var width = Clamp(Extent(_horizontalAlignment, _width, inner.Width, desired.Width), minWidth, maxWidth);
        var height = Clamp(Extent(_verticalAlignment, _height, inner.Height, desired.Height), minHeight, maxHeight);
        var x = inner.X + Offset(_horizontalAlignment, inner.Width, width);
        var y = inner.Y + Offset(_verticalAlignment, inner.Height, height);
        SetBounds(RoundToPixels(new Rect(x, y, width, height), Window?.LayoutScale ?? 1));
        ArrangeOverride(ContentBounds);
    }

    /// <summary>
    /// <paramref name="rect"/> with its edges on device pixels. The parent's are already, so rounding in its
    /// coordinates puts them on the window's pixels too.
    /// </summary>
    private static Rect RoundToPixels(Rect rect, float scale)
    {
        static float Round(float value, float scale) => MathF.Round(value * scale, MidpointRounding.AwayFromZero) / scale;
        return Rect.FromLTRB(Round(rect.Left, scale), Round(rect.Top, scale), Round(rect.Right, scale), Round(rect.Bottom, scale));
    }

    /// <summary>
    /// Places the children within <paramref name="content"/> (the area inside padding and border, in the element's
    /// coordinates). The default gives each child the whole area.
    /// </summary>
    protected virtual void ArrangeOverride(Rect content)
    {
        for (var i = 0; i < _childCount; i++) _children[i].Arrange(content);
    }

    private void SetBounds(Rect bounds)
    {
        if (bounds == Bounds) return;
        // What the element draws depends on its size, not on where it is.
        if (bounds.Size != Bounds.Size) _dirty |= Dirty.Render;
        Bounds = bounds;
        // What a still pointer is over may have changed.
        Window?.OnElementsMoved();
    }

    /// <summary>
    /// How far the children are moved up and left from where they were arranged, in the element's coordinates: a
    /// scroll offset. Moving them this way lays nothing out again; drawing, hit testing and window coordinates follow
    /// it.
    /// </summary>
    internal Point ChildOffset
    {
        get => _childOffset;
        set
        {
            if (_childOffset == value) return;
            _childOffset = value;
            if (Window is { } window)
            {
                window.OnElementsMoved();
                window.OnElementInvalidated(this);
            }
        }
    }

    private static float Extent(Alignment alignment, float fixedLength, float slot, float desired) =>
        alignment == Alignment.Stretch && float.IsNaN(fixedLength) && float.IsFinite(slot) ? slot : MathF.Min(desired, slot);

    private static float Offset(Alignment alignment, float slot, float length) => alignment switch
    {
        Alignment.Start => 0,
        Alignment.End => slot - length,
        // Stretched to a different length (fixed, or limited): centered.
        _ => (slot - length) / 2,
    };

    private static Rect Deflate(Rect rect, Thickness thickness) =>
        new(rect.X + thickness.Left, rect.Y + thickness.Top, MathF.Max(0, rect.Width - thickness.Horizontal), MathF.Max(0, rect.Height - thickness.Vertical));

    /// <summary>
    /// The least and most length the element takes along one axis, margin included: its fixed length, or its minimum
    /// and maximum (the maximum infinite without one), as <see cref="Measure"/> keeps to them.
    /// </summary>
    internal (float Min, float Max) LengthLimits(bool horizontal)
    {
        if (horizontal)
        {
            Limits(_width, _minWidth, _maxWidth, out var low, out var high);
            return (low + _margin.Horizontal, high + _margin.Horizontal);
        }
        Limits(_height, _minHeight, _maxHeight, out var top, out var bottom);
        return (top + _margin.Vertical, bottom + _margin.Vertical);
    }

    /// <summary>What the last measure found the element needs, margin included, before it was cut to the space offered.</summary>
    internal Size WantedSizeWithMargin => _wanted;

    private static void Limits(float fixedLength, float min, float max, out float low, out float high)
    {
        low = min;
        high = MathF.Max(min, max);
        if (!float.IsNaN(fixedLength)) low = high = Clamp(fixedLength, low, high);
    }

    private static float Clamp(float value, float min, float max) => MathF.Max(min, MathF.Min(value, max));

    private static float CheckLength(float value, bool allowNaN)
    {
        if (float.IsNaN(value) ? !allowNaN : value < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(value), value, "Lengths are zero or more" + (allowNaN ? ", or NaN for none." : "."));
        }
        return value;
    }
}
