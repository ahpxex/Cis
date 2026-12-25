using Cis.Graphics;
using Cis.Platform;
using Cis.Reactive;

namespace Cis.UI;

// Appearance: background, border, corners, shadow, opacity and clipping, and drawing the element and its children.
public abstract partial class Element
{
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

    /// <summary>
    /// Whether the element moves on its own at times it knows, as an animated picture's frames change: as
    /// <see cref="IsAnimating"/>, but its window produces a frame only when the next change is due
    /// (<see cref="NextMoveAt"/>), and counts as settled meanwhile. <see cref="OnAnimationFrame"/> runs at the start of
    /// every frame produced, whatever for: it moves on only what is due by then.
    /// </summary>
    internal bool MovesAtTimes { get; private protected set; }

    /// <summary>
    /// While the element <see cref="MovesAtTimes"/>, called as it is drawn, at least partly in view, in the frame that
    /// reaches the display at <paramref name="frameTime"/>: when it changes next, on the same clock, or null while it
    /// doesn't know (it asks for a frame once it does).
    /// </summary>
    internal virtual TimeSpan? NextMoveAt(TimeSpan frameTime) => null;

    /// <summary>Whether a change to clipping or opacity awaits the next composition; clears it.</summary>
    internal bool TakeCompositionChange()
    {
        var changed = (_dirty & Dirty.Composition) != 0;
        _dirty &= ~Dirty.Composition;
        return changed;
    }
}
