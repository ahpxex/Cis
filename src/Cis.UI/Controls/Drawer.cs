using Cis.Graphics;
using Cis.Platform;

namespace Cis.UI;

/// <summary>The edge of a <see cref="Drawer"/> its drawer comes out of.</summary>
public enum DrawerEdge
{
    /// <summary>Along the bottom, as a console under a document (the default).</summary>
    Bottom,

    /// <summary>Along the top.</summary>
    Top,

    /// <summary>Along the end (right) side, as an inspector beside a document.</summary>
    End,

    /// <summary>Along the start (left) side.</summary>
    Start,
}

/// <summary>
/// What the app shows (<see cref="Content"/>) with a drawer along one of its edges (<see cref="Edge"/>): a header that
/// always shows (tabs, a title, its actions) and, while the drawer is open, a body beyond it; the user drags the
/// divider between them, or presses the button at the header's end, to open and close it. A developer tool's console
/// under the page, an inspector beside a document.
/// </summary>
/// <remarks>
/// <para>
/// The header runs along the divider: a row across the top of a drawer at the bottom (the bottom of one at the top), a
/// column down the inner side of one at a side. Closed, the drawer is as long as its header (<see cref="ClosedLength"/>,
/// nothing without one), and the body is hidden but kept, as it was left. Open, it is <see cref="Length"/> long and
/// keeps that length as the window grows and shrinks, the content taking the rest; but never past
/// <see cref="MinContentLength"/> of the content, nor so far that the header goes out of view (the header wins where
/// there isn't room for both).
/// </para>
/// <para>
/// Dragged down to its header it closes, and up from there it opens, following the pointer; a drag that ends closed
/// leaves the length as it was before the drag, to open to again (not the lengths passed on the way down). Opened
/// otherwise (its button, the divider's arrow keys, assistive technology, or the app setting <see cref="IsOpen"/>), it
/// opens to its length, at least <see cref="MinLength"/>: one dragged short stays so while open, but opened again has
/// room to show something.
/// </para>
/// <para>
/// Closed with focus in its body, the keyboard stays in the drawer, on its button (on the divider without one).
/// </para>
/// <para>
/// The divider is a stop for Tab and reads as a splitter, and the button as "Open" or "Close" and the drawer's name:
/// give the drawer an <see cref="Element.AccessibilityLabel"/> ("Console"), or they say "Drawer".
/// </para>
/// </remarks>
public class Drawer : Element
{
    /// <summary>The least length the drawer opens to otherwise than by a drag, unless <see cref="MinLength"/> says another.</summary>
    public const float DefaultMinLength = 120;

    private readonly SplitView _split = new();
    private readonly ContentPane _content = new();
    private readonly DrawerPane _pane;
    private readonly Flex _header = new() { AlignItems = Alignment.Center };
    private readonly Flex _headerContent = new() { Spacing = 2, AlignItems = Alignment.Center };
    private readonly DrawerButton _button;
    private readonly ContentPane _body = new() { IsVisible = false, ClipToBounds = true };
    private DrawerEdge _edge;
    private bool _isOpen;
    private float _length = 250;
    private float _minLength = DefaultMinLength;
    private float _minContentLength;
    private float _headerLength = float.NaN;
    // The header's length along the split, as last measured: the drawer's length closed.
    private float _closedLength;
    // Whether the user drags the divider, and the length the drawer had as the drag started.
    private bool _dragging;
    private float _lengthBeforeDrag;
    // Whether the drawer is moving the divider itself, to where it says: not the user's move.
    private bool _placing;

    public Drawer()
    {
        _button = new DrawerButton(this);
        _header.Add(_headerContent);
        _header.SetGrow(_headerContent, 1);
        _header.SetShrink(_headerContent, 1);
        _header.Add(_button);
        _pane = new DrawerPane(this, _header, _body);
        _split.PositionChanged += OnDividerMoved;
        _split.DraggingChanged += OnDraggingChanged;
        AddChild(_split);
        PlaceEdge();
        PlaceDivider();
    }

    /// <summary>What the app shows beside the drawer, taking the room it leaves.</summary>
    public Panel Content => _content;

    /// <summary>What the header holds before its button: tabs, a title, actions; in a row, or a column on a side.</summary>
    public Panel Header => _headerContent;

    /// <summary>What the drawer shows beyond its header while open, over all of the room there.</summary>
    public Panel Body => _body;

    /// <summary>The button at the header's end that opens and closes the drawer.</summary>
    public Button OpenButton => _button;

    /// <summary>The edge the drawer comes out of: <see cref="DrawerEdge.Bottom"/> by default.</summary>
    public DrawerEdge Edge
    {
        get => _edge;
        set
        {
            if (_edge == value) return;
            _edge = value;
            PlaceEdge();
            PlaceDivider();
        }
    }

    /// <summary>
    /// Whether the drawer is open, showing its body. Set true, it opens to its <see cref="Length"/>, at least
    /// <see cref="MinLength"/> (raising <see cref="LengthChanged"/> first if that changes it), as its button does.
    /// </summary>
    public bool IsOpen
    {
        get => _isOpen;
        set
        {
            if (value) Open();
            else Close();
        }
    }

    /// <summary>
    /// How long the drawer is open, along the split, in logical units: kept as the window grows and shrinks; closed,
    /// what it opens to. The user's drags change it.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The length is negative or not finite.</exception>
    public float Length
    {
        get => _length;
        set => SetLength(value);
    }

    /// <summary>The least length the drawer opens to otherwise than by a drag: <see cref="DefaultMinLength"/> unless set.</summary>
    public float MinLength
    {
        get => _minLength;
        set
        {
            if (!(value >= 0 && float.IsFinite(value))) throw new ArgumentOutOfRangeException(nameof(value), value, "A least length is zero or more and finite.");
            _minLength = value;
        }
    }

    /// <summary>The least length of the content beside the drawer, where there is room for it and the header; 0 by default.</summary>
    public float MinContentLength
    {
        get => _minContentLength;
        set
        {
            if (!(value >= 0 && float.IsFinite(value))) throw new ArgumentOutOfRangeException(nameof(value), value, "A least length is zero or more and finite.");
            if (_minContentLength == value) return;
            _minContentLength = value;
            InvalidateMeasure();
        }
    }

    /// <summary>Whether the header ends in the button that opens and closes the drawer: true by default.</summary>
    public bool ShowsOpenButton
    {
        get => _button.IsVisible;
        set => _button.IsVisible = value;
    }

    /// <summary>How long the drawer is closed: its header's length along the split, as last laid out.</summary>
    public float ClosedLength => _closedLength;

    /// <summary>
    /// The header's length along the split (its height at the top or bottom, its width at a side), and so the drawer's
    /// closed: NaN (the default) for as long as what it holds asks.
    /// </summary>
    public float HeaderLength
    {
        get => _headerLength;
        set
        {
            if (!float.IsNaN(value) && !(value >= 0 && float.IsFinite(value)))
            {
                throw new ArgumentOutOfRangeException(nameof(value), value, "A header's length is zero or more and finite, or NaN for its own.");
            }
            if (_headerLength.Equals(value)) return;
            _headerLength = value;
            SizeHeader();
        }
    }

    /// <summary>What fills the header behind what it holds and its button, all along the divider; null (the default) for nothing.</summary>
    public Brush? HeaderBackground
    {
        get => _header.Background;
        set => _header.Background = value;
    }

    /// <summary>Room inside the header around what it holds and its button; none by default.</summary>
    public Thickness HeaderPadding
    {
        get => _header.Padding;
        set => _header.Padding = value;
    }

    /// <summary>Raised with <see cref="IsOpen"/> whenever it changes, by the user or by the app.</summary>
    public event Action<bool>? OpenChanged;

    /// <summary>Raised with <see cref="Length"/> whenever it changes, by the user or by the app.</summary>
    public event Action<float>? LengthChanged;

    /// <summary>Opens the drawer, as its button does: to its length, at least <see cref="MinLength"/>.</summary>
    public void Open()
    {
        if (_isOpen) return;
        // A drag opening it opens it where the pointer is.
        if (!_dragging && _length < _minLength)
        {
            SetLength(_minLength);
            // What that ran may have opened it.
            if (_isOpen) return;
        }
        SetOpen(true);
    }

    /// <summary>Closes the drawer to its header, keeping its length to open to again.</summary>
    public void Close() => SetOpen(false);

    /// <summary>Opens the drawer if it is closed, or closes it.</summary>
    public void Toggle()
    {
        if (_isOpen) Close();
        else Open();
    }

    private bool DrawerFirst => _edge is DrawerEdge.Top or DrawerEdge.Start;

    private bool AlongWidth => _edge is DrawerEdge.Start or DrawerEdge.End;

    private void SetOpen(bool value)
    {
        if (_isOpen == value) return;
        _isOpen = value;
        // Hiding the body takes focus from what has it there, telling nothing.
        var window = Window;
        var focusInBody = !value && window?.FocusedElement is { } focused && IsWithin(focused, _body);
        _body.IsVisible = value;
        _button.OnOpenChanged();
        _pane.InvalidateVisual();
        PlaceDivider();
        OpenChanged?.Invoke(value);
        // The keyboard stays in the drawer: on its button, or its divider without one; unless what was told opened it
        // again or put focus elsewhere.
        if (focusInBody && !_isOpen && Window == window && window!.FocusedElement is null && !IsDisposed)
        {
            _ = _button.IsVisible ? _button.Focus() : _split.Divider.Focus();
        }
    }

    private static bool IsWithin(Element element, Element ancestor)
    {
        for (var e = element; e is not null; e = e.Parent)
        {
            if (ReferenceEquals(e, ancestor)) return true;
        }
        return false;
    }

    private void SetLength(float value)
    {
        if (!(value >= 0 && float.IsFinite(value))) throw new ArgumentOutOfRangeException(nameof(value), value, "A drawer's length is zero or more and finite.");
        if (_length == value) return;
        _length = value;
        if (_isOpen) PlaceDivider();
        LengthChanged?.Invoke(value);
    }

    /// <summary>Puts the divider where the drawer says: its length open, its header's closed (the split view keeps it there).</summary>
    private void PlaceDivider()
    {
        _placing = true;
        try
        {
            _split.Position = _isOpen ? _length : 0;
        }
        finally
        {
            _placing = false;
        }
    }

    /// <summary>The split view's panes, the way it splits and which pane keeps its length, for the edge.</summary>
    private void PlaceEdge()
    {
        _split.First = null;
        _split.Second = null;
        _split.Orientation = AlongWidth ? Orientation.Horizontal : Orientation.Vertical;
        _split.FixedPane = DrawerFirst ? SplitPane.First : SplitPane.Second;
        _split.First = DrawerFirst ? _pane : _content;
        _split.Second = DrawerFirst ? _content : _pane;
        _header.Orientation = AlongWidth ? Orientation.Vertical : Orientation.Horizontal;
        _headerContent.Orientation = _header.Orientation;
        SizeHeader();
        _button.OnOpenChanged();
        _pane.InvalidateMeasure();
    }

    /// <summary>The header's length along the split, if one is given, and its own across it.</summary>
    private void SizeHeader()
    {
        _header.Width = AlongWidth ? _headerLength : float.NaN;
        _header.Height = AlongWidth ? float.NaN : _headerLength;
    }

    /// <summary>
    /// The divider moved by the user (a drag, a key, assistive technology): down to the header closes the drawer and
    /// up from it opens it; a drag follows the pointer, and anything else opening it opens it to its length.
    /// </summary>
    private void OnDividerMoved(float position)
    {
        if (_placing) return;
        var open = position > _closedLength + 0.5f;
        if (open == _isOpen)
        {
            if (open) SetLength(position);
        }
        else if (open)
        {
            if (_dragging) SetLength(position);
            if (!_isOpen) Open();
        }
        else
        {
            Close();
        }
        // Where the drawer says, which a key or a drag past the header may not have left it.
        PlaceDivider();
    }

    private void OnDraggingChanged(bool dragging)
    {
        _dragging = dragging;
        if (dragging) _lengthBeforeDrag = _length;
        // Let go closed: the length it had before, not one it passed on the way down.
        else if (!_isOpen) SetLength(_lengthBeforeDrag);
    }

    // The divider and the button read out the drawer's name.
    private protected override void OnAccessibilityLabelChanged()
    {
        _split.AccessibilityLabel = AccessibilityLabel;
        _button.OnLabelChanged();
    }

    protected override Size MeasureOverride(Size available)
    {
        // Closed, the drawer is its header: measured as its pane will measure it, across the split with unlimited room
        // along it.
        var across = AlongWidth ? available.Height : available.Width;
        _header.Measure(AlongWidth ? new Size(float.PositiveInfinity, across) : new Size(across, float.PositiveInfinity));
        _closedLength = AlongWidth ? _header.DesiredSize.Width : _header.DesiredSize.Height;
        SetLeastLengths(AlongWidth ? available.Width : available.Height);
        _split.Measure(available);
        return _split.DesiredSize;
    }

    // Arranged in other room than it was measured in (measured with unlimited room, in a stack), the least lengths
    // follow the room it has: the split view, told so, is measured again as it is arranged.
    protected override void ArrangeOverride(Rect content)
    {
        SetLeastLengths(AlongWidth ? content.Width : content.Height);
        _split.Arrange(content);
    }

    /// <summary>
    /// The split view's least lengths in <paramref name="along"/>: the header's for the drawer, and the content's,
    /// but the header wins where there isn't room for both.
    /// </summary>
    private void SetLeastLengths(float along)
    {
        var content = float.IsFinite(along)
            ? MathF.Min(_minContentLength, MathF.Max(0, along - SplitView.DividerThickness - _closedLength))
            : _minContentLength;
        if (DrawerFirst) _split.SetLeastLengthsInLayout(_closedLength, content);
        else _split.SetLeastLengthsInLayout(content, _closedLength);
    }

    internal override void AddDetails(ElementDetails details)
    {
        details.Add("Edge", _edge.ToString());
        details.Add("Open", ElementDetails.Bool(_isOpen));
        details.Add("Length", ElementDetails.Number(_length));
        details.Add("ClosedLength", ElementDetails.Number(_closedLength));
        if (!float.IsNaN(_headerLength)) details.Add("HeaderLength", ElementDetails.Number(_headerLength));
    }

    /// <summary>A pane whose children each take all of its room.</summary>
    private sealed class ContentPane : Panel;

    /// <summary>
    /// The drawer's pane: its header along the divider, and while open a line and the body beyond it.
    /// </summary>
    private sealed class DrawerPane : Element
    {
        private readonly Drawer _drawer;
        private readonly Element _header;
        private readonly Element _body;

        public DrawerPane(Drawer drawer, Element header, Element body)
        {
            _drawer = drawer;
            _header = header;
            _body = body;
            AddChild(header);
            AddChild(body);
        }

        private bool AlongWidth => _drawer.AlongWidth;

        protected override Size MeasureOverride(Size available)
        {
            var alongWidth = AlongWidth;
            var across = alongWidth ? available.Height : available.Width;
            var along = alongWidth ? available.Width : available.Height;
            _header.Measure(alongWidth ? new Size(float.PositiveInfinity, across) : new Size(across, float.PositiveInfinity));
            var header = _header.DesiredSize;
            var headerAlong = alongWidth ? header.Width : header.Height;
            var headerAcross = alongWidth ? header.Height : header.Width;
            if (!_body.IsVisible) return alongWidth ? new Size(headerAlong, headerAcross) : new Size(headerAcross, headerAlong);
            var left = MathF.Max(0, along - headerAlong - SplitView.DividerThickness);
            _body.Measure(alongWidth ? new Size(left, across) : new Size(across, left));
            var body = _body.DesiredSize;
            var bodyAlong = alongWidth ? body.Width : body.Height;
            var bodyAcross = alongWidth ? body.Height : body.Width;
            var length = headerAlong + SplitView.DividerThickness + bodyAlong;
            var width = MathF.Max(headerAcross, bodyAcross);
            return alongWidth ? new Size(length, width) : new Size(width, length);
        }

        protected override void ArrangeOverride(Rect content)
        {
            var header = _header.DesiredSize;
            // Past the header and the line, within the pane: none of it where the pane is held to its header.
            var line = SplitView.DividerThickness;
            switch (_drawer._edge)
            {
                case DrawerEdge.Bottom:
                    {
                        var past = MathF.Min(header.Height + line, content.Height);
                        _header.Arrange(new Rect(content.X, content.Y, content.Width, header.Height));
                        _body.Arrange(new Rect(content.X, content.Y + past, content.Width, content.Height - past));
                        break;
                    }
                case DrawerEdge.Top:
                    {
                        var past = MathF.Min(header.Height + line, content.Height);
                        _header.Arrange(new Rect(content.X, content.Bottom - header.Height, content.Width, header.Height));
                        _body.Arrange(new Rect(content.X, content.Y, content.Width, content.Height - past));
                        break;
                    }
                case DrawerEdge.End:
                    {
                        var past = MathF.Min(header.Width + line, content.Width);
                        _header.Arrange(new Rect(content.X, content.Y, header.Width, content.Height));
                        _body.Arrange(new Rect(content.X + past, content.Y, content.Width - past, content.Height));
                        break;
                    }
                default:
                    {
                        var past = MathF.Min(header.Width + line, content.Width);
                        _header.Arrange(new Rect(content.Right - header.Width, content.Y, header.Width, content.Height));
                        _body.Arrange(new Rect(content.X, content.Y, content.Width - past, content.Height));
                        break;
                    }
            }
        }

        /// <summary>The line between the header and the body, while the body shows.</summary>
        protected override void OnRender(DrawingContext context)
        {
            if (!_body.IsVisible) return;
            var header = _header.Bounds;
            var color = Theme.Border;
            var line = SplitView.DividerThickness;
            switch (_drawer._edge)
            {
                case DrawerEdge.Bottom:
                    context.FillRectangle(new Rect(0, header.Height, Bounds.Width, line), color);
                    break;
                case DrawerEdge.Top:
                    context.FillRectangle(new Rect(0, Bounds.Height - header.Height - line, Bounds.Width, line), color);
                    break;
                case DrawerEdge.End:
                    context.FillRectangle(new Rect(header.Width, 0, line, Bounds.Height), color);
                    break;
                default:
                    context.FillRectangle(new Rect(Bounds.Width - header.Width - line, 0, line, Bounds.Height), color);
                    break;
            }
        }
    }

    /// <summary>
    /// The button at the header's end: a chevron pointing the way the drawer goes when pressed, read as "Open" or
    /// "Close" and the drawer's name. Pressing it leaves focus where it is, as a toolbar's buttons do.
    /// </summary>
    private sealed class DrawerButton : Button
    {
        private readonly Drawer _drawer;
        private readonly Icon _chevron;

        public DrawerButton(Drawer drawer)
            : base(new Icon { Size = 16, VerticalAlignment = Alignment.Center, HorizontalAlignment = Alignment.Center })
        {
            _drawer = drawer;
            _chevron = (Icon)Content!;
            Style = ButtonStyle.Borderless;
            FocusOnPress = false;
        }

        public void OnOpenChanged()
        {
            // Toward the edge to close it, away from it to open it.
            var open = _drawer._isOpen;
            _chevron.Source = _drawer._edge switch
            {
                DrawerEdge.Bottom => open ? Icons.ChevronDown : Icons.ChevronUp,
                DrawerEdge.Top => open ? Icons.ChevronUp : Icons.ChevronDown,
                DrawerEdge.End => open ? Icons.ChevronRight : Icons.ChevronLeft,
                _ => open ? Icons.ChevronLeft : Icons.ChevronRight,
            };
            OnLabelChanged();
        }

        public void OnLabelChanged() => NotifyAccessibilityChanged(AccessibilityChanges.Label);

        protected override void OnClick()
        {
            _drawer.Toggle();
            base.OnClick();
        }

        protected override Thickness DefaultPadding => new(6, 4);

        protected internal override string? DefaultAccessibilityLabel =>
            $"{(_drawer._isOpen ? "Close" : "Open")} {_drawer.AccessibilityLabel ?? "Drawer"}";

        /// <summary>The chevron in the secondary text color, unless the app gives the button a foreground.</summary>
        protected internal override Brush? ContentForeground => Foreground ?? Theme.SecondaryForeground;
    }
}
