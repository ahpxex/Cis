using System.Runtime.CompilerServices;
using Cis.Graphics;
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
    protected internal void InvalidateMeasureTree()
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
