using System.Runtime.CompilerServices;
using Cis.Graphics;
using Cis.Platform;
using Cis.Reactive;

namespace Cis.UI;

/// <summary>
/// A node of the retained element tree: it takes part in layout (measure, then arrange), draws itself into a display
/// list it keeps until its appearance changes, and receives input. Containers hold child elements.
/// </summary>
/// <remarks>
/// <para>
/// Elements are owners (<see cref="Owner"/>): bindings made for an element (<see cref="Bind{T}"/>) live as long as it
/// does, and disposing it disposes them, its children and whatever was created in its scope. An element belongs to the
/// owner current when it was created, so elements built for a dynamic part of the tree go when that part does.
/// </para>
/// <para>
/// Layout, drawing and input run on the UI thread, in the window's frame. Reading reactive values in
/// <see cref="MeasureOverride"/> or <see cref="OnRender"/> ties the element to them: when they change, it measures or
/// draws again in the next frame, and nothing else does.
/// </para>
/// <para>
/// Coordinates are logical units. An element's <see cref="Bounds"/> are in its parent's coordinates; it draws, and
/// arranges its children, in its own, with (0, 0) at its top-left corner. <see cref="Margin"/> is space outside the
/// bounds; <see cref="Padding"/> and the border are inside them, around the content.
/// </para>
/// </remarks>
public abstract partial class Element : Owner
{
    private Element[] _children = [];
    private int _childCount;

    private Thickness _margin;
    private Thickness _padding;
    private bool _hasPadding;
    private float _width = float.NaN;
    private float _height = float.NaN;
    private float _minWidth;
    private float _minHeight;
    private float _maxWidth = float.PositiveInfinity;
    private float _maxHeight = float.PositiveInfinity;
    private Alignment _horizontalAlignment;
    private Alignment _verticalAlignment;
    // Whether the element is shown: the app wants it shown, and the panel holding it hasn't put it away.
    private bool _isVisible = true;
    private bool _wantsVisible = true;
    private bool _isPutAway;
    private bool _hidesItself;
    private bool _isEnabled = true;
    private Brush? _foreground;
    private Brush? _background;
    private Brush? _borderBrush;
    private float _borderWidth;
    private CornerRadius _cornerRadius;
    private bool _hasCornerRadius;
    private BoxShadow? _shadow;
    private bool _hasShadow;
    private float _opacity = 1;
    private float _transitionOpacity = 1;
    private bool _isInert;
    private bool _clipToBounds;
    private bool _isAnimating;
    private Point _childOffset;
    private Theme? _theme;

    private Dirty _dirty = Dirty.Measure | Dirty.Arrange | Dirty.Render;
    private bool _hasMeasured;
    private Size _lastAvailable;
    // Whether the last measuring was for the least size (MeasureLeast), which a measuring for the size wanted can't reuse.
    private bool _lastLeast;
    // Whether the measuring under way on this thread is for the least size: set around MeasureLeast, so it reaches the
    // whole subtree measured.
    [ThreadStatic] private static bool s_measuringLeast;
    // What the element found for the last few spaces it was measured in since it last changed, beyond the last one:
    // made the first time it is measured in another space without having changed (see Measure).
    private MeasureCache? _measures;
    // The space the content was last measured in, when the answer to the space last asked for (_lastAvailable,
    // _lastLeast) came from _measures instead: what the content laid out for (text broken into lines, a panel's
    // lengths) is for this one, and arranging measures it again in the space asked for (see Arrange).
    private Size _ranAvailable;
    private bool _ranLeast;
    // Whether the measuring under way adds what it reads to what the measurings kept in _measures read.
    private bool _measuringAlongside;
    private Rect _lastSlot;
    private Reaction? _measureReaction;
    private Action? _runMeasure;
    private Size _measureInput;
    private Size _measureOutput;
    private Reaction? _renderReaction;
    private Action? _runRender;
    private DrawingContext? _recorder;
    private DisplayList? _display;
    // The recorder that recorded _display: the window whose scenes may hold it.
    private DrawingContext? _displayRecorder;

    /// <summary>Creates an element owned by the owner current now (<see cref="Owner.Current"/>), if any.</summary>
    protected Element()
        : base(Current)
    {
    }

    [Flags]
    private enum Dirty : byte
    {
        Measure = 1 << 0,
        Arrange = 1 << 1,
        Render = 1 << 2,
        Composition = 1 << 3,
    }

    // ---- Tree ------------------------------------------------------------------------------------------------

    /// <summary>The element this one is a child of; null for a window's content and for an element not in a tree.</summary>
    public Element? Parent { get; private set; }

    /// <summary>The window whose tree the element is in, or null.</summary>
    public Window? Window { get; private set; }

    /// <summary>
    /// The popup whose element this is, while it is open (see <see cref="UI.Popup"/>): a root of its window's, which takes
    /// what it inherits (its theme, its text color) from the popup's anchor, as though it were inside it.
    /// </summary>
    internal Popup? HostPopup { get; set; }

    /// <summary>What the element inherits from: its parent, or, for a popup's element, the popup's anchor.</summary>
    private Element? InheritsFrom => Parent ?? HostPopup?.Anchor;

    /// <summary>How many children the element has.</summary>
    public int ChildCount => _childCount;

    /// <summary>The child at <paramref name="index"/>, in drawing order (later children draw over earlier ones).</summary>
    public Element GetChild(int index)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)index, (uint)_childCount, nameof(index));
        return _children[index];
    }

    /// <summary>The children, in drawing order (later ones over earlier ones).</summary>
    protected internal ReadOnlySpan<Element> Children => _children.AsSpan(0, _childCount);

    /// <summary>Adds <paramref name="child"/> after the other children.</summary>
    protected void AddChild(Element child) => InsertChild(_childCount, child);

    /// <summary>Inserts <paramref name="child"/> at <paramref name="index"/> among the children.</summary>
    /// <remarks>
    /// The child is among the children, and <see cref="OnChildAdded"/> told, before it joins the window: joining runs
    /// code that isn't this element's (the child's <see cref="OnAttached"/>), and should that throw, what this element
    /// keeps for each child still agrees with its children, so they can be removed and disposed as ever.
    /// </remarks>
    /// <exception cref="InvalidOperationException">The child already has a parent, is a window's content, or is this element or an ancestor of it.</exception>
    protected void InsertChild(int index, Element child)
    {
        ArgumentNullException.ThrowIfNull(child);
        ArgumentOutOfRangeException.ThrowIfGreaterThan((uint)index, (uint)_childCount, nameof(index));
        ObjectDisposedException.ThrowIf(child.IsDisposed, child);
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        if (child.Parent is not null || child.Window is not null)
        {
            throw new InvalidOperationException("The element is already in a tree; remove it from there first.");
        }
        for (var ancestor = this; ancestor is not null; ancestor = ancestor.Parent)
        {
            if (ancestor == child) throw new InvalidOperationException("An element can't be its own descendant.");
        }
        if (_childCount == _children.Length) Array.Resize(ref _children, Math.Max(4, _childCount * 2));
        Array.Copy(_children, index, _children, index + 1, _childCount - index);
        _children[index] = child;
        _childCount++;
        child.Parent = this;
        OnChildAdded(index, child);
        if (Window is { } window && child.Parent == this && child.Window is null)
        {
            child.Attach(window);
            // It may have come under a still pointer.
            window.OnElementsMoved();
        }
        InvalidateMeasure();
        Window?.OnAccessibilityStructureChanged(this);
    }

    /// <summary>Removes the child at <paramref name="index"/>, without disposing it.</summary>
    /// <remarks>
    /// The child is out of the children, and <see cref="OnChildRemoved"/> told with the index it had, before it leaves
    /// the window: leaving runs code that isn't this element's (the holder of a pointer the child held is told it lost
    /// it, and a control's handler may run then), which sees the children without it and may change them, even dispose
    /// this element; removing or disposing the child again then does nothing more. It keeps its parent until it has
    /// left, as the hover and focus it lets go of are counted up through its ancestors.
    /// </remarks>
    protected void RemoveChildAt(int index)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)index, (uint)_childCount, nameof(index));
        var child = _children[index];
        var window = Window;
        _childCount--;
        Array.Copy(_children, index + 1, _children, index, _childCount - index);
        _children[_childCount] = null!;
        OnChildRemoved(index, child);
        if (child.Window is not null) child.Detach();
        child.Parent = null;
        if (IsDisposed) return;
        InvalidateMeasure();
        window?.OnAccessibilityStructureChanged(this);
    }

    /// <summary>Removes <paramref name="child"/>, without disposing it.</summary>
    /// <returns>Whether it was a child of this element.</returns>
    protected bool RemoveChild(Element child)
    {
        var index = IndexOfChild(child);
        if (index < 0) return false;
        RemoveChildAt(index);
        return true;
    }

    /// <summary>Removes every child, without disposing them.</summary>
    protected void ClearChildren()
    {
        while (_childCount > 0) RemoveChildAt(_childCount - 1);
    }

    /// <summary>The index of <paramref name="child"/> among the children, or -1.</summary>
    public int IndexOfChild(Element child) => Array.IndexOf(_children, child, 0, _childCount);

    /// <summary>A child was inserted at <paramref name="index"/>.</summary>
    protected virtual void OnChildAdded(int index, Element child)
    {
    }

    /// <summary>The child that was at <paramref name="index"/> was removed.</summary>
    protected virtual void OnChildRemoved(int index, Element child)
    {
    }

    internal void Attach(Window window)
    {
        Window = window;
        window.ListingVersion++;
        // Laid out and drawn afresh in the new place, whose theme may differ.
        _dirty |= Dirty.Measure | Dirty.Arrange | Dirty.Render;
        for (var i = 0; i < _childCount; i++) _children[i].Attach(window);
        if (ActsModal) window.AddModal(this);
        OnAttached();
    }

    internal void Detach()
    {
        Window!.OnDetaching(this);
        DetachTree();
    }

    private void DetachTree()
    {
        for (var i = 0; i < _childCount; i++) _children[i].DetachTree();
        if (ActsModal) Window!.RemoveModal(this);
        Window = null;
        OnDetached();
    }

    /// <summary>The element joined a window's tree (with its subtree, after its children were told).</summary>
    protected virtual void OnAttached()
    {
    }

    /// <summary>The element left its window's tree (after its children were told).</summary>
    protected virtual void OnDetached()
    {
    }

    /// <summary>Leaves the tree and disposes the children; subclasses that override this must call it.</summary>
    protected override void OnDisposed()
    {
        if (Parent is { } parent) parent.RemoveChild(this);
        else Window?.OnContentDisposed(this);
        for (var i = _childCount - 1; i >= 0; i--)
        {
            // A child removes itself as it is disposed.
            if (i < _childCount) _children[i].Dispose();
        }
        // Not released: disposing may happen between frames, while a renderer draws a scene that holds it.
        _display = null;
        _displayRecorder = null;
    }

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

    // ---- Appearance ------------------------------------------------------------------------------------------

    /// <summary>What fills the element's bounds (within <see cref="CornerRadius"/>) under its content; null for nothing.</summary>
    public Brush? Background
    {
        get => _background;
        set
        {
            if (_background == value) return;
            _background = value;
            InvalidateVisual();
        }
    }

    /// <summary>The color of the border drawn inside the element's bounds, if <see cref="BorderWidth"/> isn't zero.</summary>
    public Brush? BorderBrush
    {
        get => _borderBrush;
        set
        {
            if (_borderBrush == value) return;
            _borderBrush = value;
            InvalidateVisual();
        }
    }

    /// <summary>The width of the border, which lies inside the bounds and around the padding.</summary>
    public float BorderWidth
    {
        get => _borderWidth;
        set => SetMeasured(ref _borderWidth, CheckLength(value, allowNaN: false), redraw: true);
    }

    /// <summary>
    /// The width of the border a control draws of itself while it has no <see cref="BorderWidth"/> of its own (a
    /// card's edge), laid out as an own border is: around the padding, so the content doesn't overlap it. Zero by
    /// default; a control that draws one draws it in <see cref="OnRender"/>, as the element draws only a border it was
    /// given.
    /// </summary>
    private protected virtual float DefaultBorderWidth => 0;

    /// <summary>
    /// The radii of the background's, border's and shadow's corners, and of the clip when <see cref="ClipToBounds"/>;
    /// until set, the element's default (see <see cref="DefaultCornerRadius"/>).
    /// </summary>
    public CornerRadius CornerRadius
    {
        get => _hasCornerRadius ? _cornerRadius : DefaultCornerRadius;
        set
        {
            if (_hasCornerRadius && _cornerRadius == value) return;
            _cornerRadius = value;
            _hasCornerRadius = true;
            InvalidateVisual();
            InvalidateComposition();
        }
    }

    /// <summary>
    /// The corner radius of an element whose <see cref="CornerRadius"/> wasn't set: square, unless a control takes it
    /// from its theme, so that its background, border, shadow and clip round as the surface it draws does. A new theme
    /// draws the element again.
    /// </summary>
    protected virtual CornerRadius DefaultCornerRadius => default;

    /// <summary>
    /// The shadow the element's bounds (within <see cref="CornerRadius"/>) cast, drawn under its background; null for
    /// none. As in CSS it is left out inside the bounds, so a translucent background, or none, shows what is behind
    /// the element rather than the shadow. It is the element's own drawing: <see cref="ClipToBounds"/> does not clip it
    /// (that clips the children), while an ancestor's clip does, and <see cref="Opacity"/> fades it with the rest.
    /// </summary>
    /// <remarks>Until set, it is the control's <see cref="DefaultShadow"/>; set to null, there is none.</remarks>
    public BoxShadow? Shadow
    {
        get => _hasShadow ? _shadow : DefaultShadow;
        set
        {
            if (_hasShadow && _shadow == value) return;
            _shadow = value;
            _hasShadow = true;
            InvalidateVisual();
        }
    }

    /// <summary>
    /// The shadow of an element whose <see cref="Shadow"/> wasn't set: none, unless a control takes one from its theme
    /// (what floats over the window, <see cref="Theme.PopupShadow"/>). A new theme draws the element again.
    /// </summary>
    protected virtual BoxShadow? DefaultShadow => null;

    /// <summary>
    /// Where the element's own drawing can reach when its bounds are <paramref name="area"/>: the bounds, and the
    /// shadow's extent.
    /// </summary>
    internal Rect DrawingReach(Rect area) => Shadow is { IsVisible: true } shadow ? area.Union(shadow.Extent(area)) : area;

    /// <summary>How opaque the element and its subtree are, as one group: 0 hides them, 1 (the default) doesn't fade.</summary>
    public float Opacity
    {
        get => _opacity;
        set
        {
            value = float.IsNaN(value) ? 0 : Math.Clamp(value, 0, 1);
            if (_opacity == value) return;
            _opacity = value;
            InvalidateComposition();
        }
    }

    /// <summary>
    /// How opaque a transition makes the element, over its <see cref="Opacity"/>: a <c>Show</c> or <c>Switch</c> branch
    /// fading in or out (<see cref="Transition"/>), apart from the opacity the app binds.
    /// </summary>
    internal float TransitionOpacity
    {
        get => _transitionOpacity;
        set
        {
            value = float.IsNaN(value) ? 0 : Math.Clamp(value, 0, 1);
            if (_transitionOpacity == value) return;
            _transitionOpacity = value;
            InvalidateComposition();
        }
    }

    /// <summary>How opaque the element and its subtree are composed: its <see cref="Opacity"/> and its <see cref="TransitionOpacity"/>.</summary>
    internal float ComposedOpacity => _opacity * _transitionOpacity;

    /// <summary>
    /// Whether the element is inert, as an HTML element can be: laid out and drawn as before, but nothing in its subtree
    /// is hit by the pointer, takes focus or is read by assistive technology. A branch a transition fades out on its way
    /// out of the tree is: it is still seen, but no longer there to use. Made inert, it lets go of focus, captures and
    /// hover, and the popups shown beside it close, as when it is hidden.
    /// </summary>
    internal bool IsInert
    {
        get => _isInert;
        set
        {
            if (_isInert == value) return;
            _isInert = value;
            if (Window is not { } window) return;
            window.ListingVersion++;
            if (value) window.OnHidden(this);
            // Back under a still pointer, it may be what the pointer is over.
            else window.OnElementsMoved();
            window.OnAccessibilityExposureChanged(this);
            if (window.HasModals) window.OnModalsChanged();
        }
    }

    /// <summary>Whether the children are clipped to the element's bounds (and its <see cref="CornerRadius"/>).</summary>
    public bool ClipToBounds
    {
        get => _clipToBounds;
        set
        {
            if (_clipToBounds == value) return;
            _clipToBounds = value;
            InvalidateComposition();
        }
    }

    /// <summary>
    /// The theme the element draws with: its own if it was given one, else its parent's, else its window's, else
    /// <see cref="Theme.Light"/>. Setting it themes the subtree; <see cref="ClearTheme"/> makes it inherit again.
    /// </summary>
    public Theme Theme
    {
        get
        {
            for (var element = this; element is not null; element = element.InheritsFrom)
            {
                if (element._theme is { } theme) return theme;
            }
            return Window?.Theme ?? Theme.Light;
        }
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            if (ReferenceEquals(_theme, value)) return;
            _theme = value;
            InvalidateTheme();
        }
    }

    /// <summary>Makes the element inherit its theme again.</summary>
    public void ClearTheme()
    {
        if (_theme is null) return;
        _theme = null;
        InvalidateTheme();
    }

    /// <summary>
    /// Whether the element takes input. A disabled element and its subtree get no input or focus, and controls draw
    /// themselves dimmed.
    /// </summary>
    public bool IsEnabled
    {
        get => _isEnabled;
        set
        {
            if (_isEnabled == value) return;
            _isEnabled = value;
            if (Window is { } window) window.ListingVersion++;
            InvalidateVisualTree();
            Window?.OnEnabledChanged(this);
            OnEnabledChanged();
        }
    }

    /// <summary>The element's own <see cref="IsEnabled"/> changed (not an ancestor's).</summary>
    private protected virtual void OnEnabledChanged()
    {
    }

    /// <summary>Whether the element and all its ancestors are enabled.</summary>
    public bool IsEffectivelyEnabled
    {
        get
        {
            for (var element = this; element is not null; element = element.Parent)
            {
                if (!element._isEnabled) return false;
            }
            return true;
        }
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

    // ---- Invalidation ----------------------------------------------------------------------------------------

    /// <summary>
    /// Measures the element (and so its ancestors) again in the next frame: call it when what it asks for may change.
    /// Reactive values read while measuring do this on their own.
    /// </summary>
    public void InvalidateMeasure()
    {
        for (var element = this; element is not null; element = element.Parent)
        {
            if ((element._dirty & Dirty.Measure) != 0) return;
            element._dirty |= Dirty.Measure | Dirty.Arrange;
            if (element.Parent is { } parent && !parent.SizeDependsOnChildren)
            {
                // The parent's size stays the same: arranging it measures the child again (Arrange measures what is
                // invalidated), and nothing above it is laid out again.
                parent.InvalidateArrange();
                return;
            }
            if (element.Parent is null) element.Window?.OnElementInvalidated(this);
        }
    }

    /// <summary>Whether the element changed since it was last measured, or never was: its next <see cref="Measure"/> measures it.</summary>
    internal bool NeedsMeasure => (_dirty & Dirty.Measure) != 0 || !_hasMeasured;

    /// <summary>
    /// Forgets what the element kept for other spaces than the one it was last measured in (see <see cref="Measure"/>),
    /// and what the ancestors whose size follows it kept, measuring nothing again: for an element whose measure read
    /// something that changed without changing what it asks for in the space it has now (a list sizing its rows by the
    /// tallest of those shown, given other items as it scrolls), which would answer otherwise in another space.
    /// </summary>
    internal void ForgetKeptMeasures()
    {
        for (var element = this; element is not null; element = element.Parent)
        {
            element._measures?.Clear(element.LayoutScale);
            if (element.Parent is { } parent && !parent.SizeDependsOnChildren) return;
        }
    }

    /// <summary>
    /// Has the element's next <see cref="Measure"/> measure it again even at the same size, without telling its
    /// ancestors: for a panel that, while measuring, changed what its child's measure reads besides the size it is
    /// given (the width of a column its children share), just before measuring the child.
    /// </summary>
    internal void RemeasureNextTime() => _dirty |= Dirty.Measure | Dirty.Arrange;

    /// <summary>
    /// Whether what the element asks for depends on what its children ask for. An element whose size doesn't (a
    /// virtualized list of fixed-height rows) answers false: a child measured again is then only arranged again,
    /// and nothing above the element is laid out again for it.
    /// </summary>
    private protected virtual bool SizeDependsOnChildren => true;

    /// <summary>Arranges the element's children again in the next frame, keeping what it asked for.</summary>
    public void InvalidateArrange()
    {
        for (var element = this; element is not null; element = element.Parent)
        {
            if ((element._dirty & Dirty.Arrange) != 0) return;
            element._dirty |= Dirty.Arrange;
            if (element.Parent is null) element.Window?.OnElementInvalidated(this);
        }
    }

    /// <summary>
    /// Draws the element again in the next frame: call it when its appearance changes. Reactive values read while
    /// drawing do this on their own.
    /// </summary>
    public void InvalidateVisual()
    {
        if ((_dirty & Dirty.Render) != 0) return;
        _dirty |= Dirty.Render;
        Window?.OnElementInvalidated(this);
    }

    private void InvalidateComposition()
    {
        _dirty |= Dirty.Composition;
        Window?.OnElementInvalidated(this);
    }

    /// <summary>Draws the element and its whole subtree again in the next frame, and the popups anchored in it, which take their text color from it.</summary>
    protected void InvalidateVisualTree() => InvalidateVisualTreeAndPopups();

    internal void InvalidateVisualTreeAndPopups()
    {
        InvalidateVisualSubtree();
        Window?.OnSubtreeRestyled(this, theme: false);
    }

    private void InvalidateVisualSubtree()
    {
        InvalidateVisual();
        for (var i = 0; i < _childCount; i++) _children[i].InvalidateVisualSubtree();
    }

    /// <summary>Measures and draws the whole subtree again (what it inherits that sizes its text changed).</summary>
    protected void InvalidateMeasureTree()
    {
        InvalidateMeasure();
        InvalidateVisual();
        for (var i = 0; i < _childCount; i++) _children[i].InvalidateMeasureTree();
    }

    /// <summary>
    /// Measures and arranges the whole subtree again: the device pixels its measured lengths are rounded up to and its
    /// edges rounded to changed (see <see cref="MeasuredLength"/>).
    /// </summary>
    internal void InvalidateLayoutTree()
    {
        InvalidateMeasure();
        for (var i = 0; i < _childCount; i++) _children[i].InvalidateLayoutTree();
    }

    /// <summary>Lays out and draws the subtree again with its new theme, and the popups anchored in it, which take theirs from it.</summary>
    internal void InvalidateTheme()
    {
        InvalidateThemeSubtree();
        Window?.OnSubtreeRestyled(this, theme: true);
    }

    private void InvalidateThemeSubtree()
    {
        InvalidateMeasure();
        InvalidateVisual();
        // A clip rounded by the theme's radius changes with it.
        if (_clipToBounds && !_hasCornerRadius) InvalidateComposition();
        for (var i = 0; i < _childCount; i++) _children[i].InvalidateThemeSubtree();
    }

    // ---- Drawing ---------------------------------------------------------------------------------------------

    /// <summary>
    /// Draws the element's own content, in its own coordinates, over its background and under its border and its
    /// children. Called when the element was invalidated or resized; the drawing is kept until then.
    /// </summary>
    protected virtual void OnRender(DrawingContext context)
    {
    }

    /// <summary>How many times the element has been drawn; it changes whenever its display list does.</summary>
    internal int RenderVersion { get; private set; }

    /// <summary>What the composition knew of the element in the last frame (see <see cref="Window"/>).</summary>
    internal CompositionState Composition;

    /// <summary>
    /// The element's display list, recorded with <paramref name="recorder"/> if it was invalidated or another window's
    /// recorder made it. Call only while producing a frame: the list it replaces is released to the recorder.
    /// </summary>
    /// <remarks>
    /// What a recorder recycles stays within its window's scenes: a list made by another window's recorder (the
    /// element moved) is recorded again rather than drawn here, and the one it replaces is left to the garbage
    /// collector, as the other window's scenes may still hold it. Drawing again with this window's recorder also has
    /// the element's text drawn with new glyph runs (see <c>TextLayout.Draw</c>).
    /// </remarks>
    internal DisplayList Render(DrawingContext recorder)
    {
        if ((_dirty & Dirty.Render) == 0 && _display is not null && ReferenceEquals(_displayRecorder, recorder)) return _display;
        _dirty &= ~Dirty.Render;
        recorder.Reset();
        var bounds = new Rect(0, 0, Bounds.Width, Bounds.Height);
        var corners = CornerRadius;
        if (Shadow is { } shadow) recorder.DrawBoxShadow(bounds, corners, shadow, outsideOnly: true);
        if (_background is { } background) recorder.FillRectangle(bounds, background, corners);
        if (_renderReaction is null)
        {
            using (Enter()) _renderReaction = new Reaction(InvalidateVisual, "Drawing");
            _runRender = RunRender;
        }
        _recorder = recorder;
        try
        {
            _renderReaction.Run(_runRender!);
        }
        finally
        {
            _recorder = null;
        }
        if (_borderBrush is { } border && _borderWidth > 0) recorder.DrawBorder(bounds, _borderWidth, border, CornerRadius);
        var previous = _display;
        var previousRecorder = _displayRecorder;
        _display = recorder.FinishDisplayList();
        _displayRecorder = recorder;
        // The scene a renderer may be drawing still holds the list replaced: the recorder reuses it once that is done.
        if (previous is not null && ReferenceEquals(previousRecorder, recorder)) recorder.Release(previous);
        RenderVersion++;
        return _display;
    }

    private void RunRender() => OnRender(_recorder!);

    /// <summary>
    /// Whether the element moves on its own, as an indicator of work going on does: while it does and is drawn, its
    /// window produces frame after frame and calls <see cref="OnAnimationFrame"/> at the start of each, before layout.
    /// Drawn means drawn in the last frame, at least partly in view: an element hidden, scrolled out of view or cut
    /// away by a clip asks for no frames, nor does one in a window that shows none (hidden, minimized), and its frames
    /// go on once it is drawn again.
    /// </summary>
    public bool IsAnimating
    {
        get => _isAnimating;
        protected set
        {
            if (_isAnimating == value) return;
            _isAnimating = value;
            // Drawn in the next frame, it asks for the ones after.
            if (value) InvalidateVisual();
        }
    }

    /// <summary>
    /// Moves the element on, at the start of each frame while it animates and was drawn in the last one (see
    /// <see cref="IsAnimating"/>): take the time from <paramref name="timing"/>'s target time, the moment the frame
    /// reaches the display, and invalidate what changed.
    /// </summary>
    protected virtual void OnAnimationFrame(in FrameTiming timing)
    {
    }

    internal void RunAnimationFrame(in FrameTiming timing) => OnAnimationFrame(timing);

    /// <summary>Whether a change to clipping or opacity awaits the next composition; clears it.</summary>
    internal bool TakeCompositionChange()
    {
        var changed = (_dirty & Dirty.Composition) != 0;
        _dirty &= ~Dirty.Composition;
        return changed;
    }

    // ---- Bindings --------------------------------------------------------------------------------------------

    /// <summary>
    /// Calls <paramref name="apply"/> with what <paramref name="value"/> returns, now and whenever the reactive
    /// values it reads change, for as long as the element lives.
    /// </summary>
    /// <remarks>
    /// Only <paramref name="value"/> is tracked. <paramref name="apply"/> runs as an event handler does
    /// (<see cref="Reactive.Reactive.Detached{TState}"/>), since what it sets raises events the app handles (a slider
    /// the app's signal moves reports the change): what the handlers read doesn't run the binding again, and what they
    /// build is the app's, neither disposed when the binding runs again nor kept alive by it.
    /// </remarks>
    /// <param name="what">
    /// What the binding sets, as tools name it (the automation channel's element details): by default the code given as
    /// <paramref name="apply"/>.
    /// </param>
    public void Bind<T>(Func<T> value, Action<T> apply, [CallerArgumentExpression(nameof(apply))] string? what = null)
    {
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(apply);
        using (Enter()) _ = new Effect(() => Reactive.Reactive.Detached((apply, value()), static state => state.apply(state.Item2)), what);
    }

    /// <param name="redraw">Whether the element's drawing depends on the value even at the same size (padding and border do).</param>
    private void SetMeasured<T>(ref T field, T value, bool redraw = false)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        InvalidateMeasure();
        if (redraw) InvalidateVisual();
    }
}

/// <summary>Where and how an element was drawn in the last frame, for working out what changed (damage).</summary>
internal struct CompositionState
{
    /// <summary>The frame the element was last drawn in.</summary>
    public int Frame;

    public int RenderVersion;

    /// <summary>The element's top-left corner in the window.</summary>
    public float X;

    public float Y;

    /// <summary>The clip in force, in window coordinates.</summary>
    public Rect Clip;

    /// <summary>The product of the opacities of the element and its ancestors.</summary>
    public float Opacity;

    /// <summary>What the element's own display list covered, in the window, within the clip.</summary>
    public Rect Painted;

    /// <summary>What the element and its subtree covered, in the window.</summary>
    public Rect SubtreePainted;

    /// <summary>Whether the element's opacity group was drawn through an offscreen layer.</summary>
    public bool Layered;

    /// <summary>The element's bounds in the window.</summary>
    public Rect Area;
}
