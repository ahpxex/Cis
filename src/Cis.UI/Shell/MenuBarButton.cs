using Cis.Graphics;
using Cis.Platform;

namespace Cis.UI;

/// <summary>
/// The app's menu bar as one button (<see cref="WindowMenuStyle.Button"/>, Linux), as the desktops' own apps have a main
/// menu in the title bar rather than a row of titles: three lines, just before the window's buttons, opening a menu of
/// the app's menus (<see cref="WindowMenus.BuildMain"/>).
/// </summary>
/// <remarks>
/// A press opens the menu, and a press on the button again closes it; F10 opens it with its first item highlighted, and
/// closes it. Alt does nothing here, as there are no titles to reach. It never takes focus: what had it has it still
/// when a command runs. It reads as a menu button named "Main Menu".
/// </remarks>
internal sealed class MenuBarButton : WindowMenuBar
{
    /// <summary>What the button is called, to assistive technology and in its tooltip.</summary>
    internal const string Name = "Main Menu";

    /// <summary>The space beside the button, between it and the window's buttons or the row's end.</summary>
    private const float SideSpace = 4;

    /// <summary>The space above and below the button, inside the strip or row.</summary>
    private const float Inset = 4;

    /// <summary>How much taller than the row a strip lets the button get: a strip is taller than the row.</summary>
    private const float StripExtra = 6;

    private readonly Face _face;
    // The menu open and the popup it shows in.
    private Menu? _menu;
    private Popup? _popup;

    public MenuBarButton(Window window, MenuBarModel model)
        : base(window, model)
    {
        _face = new Face(this);
        AddChild(_face);
    }

    /// <summary>The menu open from the button, if any.</summary>
    internal Menu? OpenMenu => _menu;

    internal override bool IsActive => _menu is not null;

    private void Open(bool keyboard)
    {
        if (IsActive || IsInert || _face.Window != Host || !_face.IsEffectivelyEnabled) return;
        var menu = WindowMenus.BuildMain(Model, Host);
        // Told before it opens: opening it moves focus, whose handlers may close it at once.
        menu.Closed += _ => OnMenuClosed(menu);
        _menu = menu;
        var keeper = Host.FocusHolder ?? Host.FocusedElement;
        // From the button's far edge back over the window, as it is at the window's end.
        var popup = menu.OpenKeepingFocus(_face, keeper, highlightFirst: keyboard, PopupAlignment.End);
        if (!ReferenceEquals(_menu, menu)) return;
        _popup = popup;
        _face.OnOpenChanged();
    }

    private void OnMenuClosed(Menu menu)
    {
        if (ReferenceEquals(_menu, menu))
        {
            _menu = null;
            _popup = null;
            if (!_face.IsDisposed) _face.OnOpenChanged();
        }
        // Not while what closed it may still be running in it (a key it handles).
        Host.Dispatcher.Post(menu.Dispose);
    }

    internal override void Deactivate() => _popup?.Close();

    internal override bool OnKeyBeforeElements(in KeyEvent e) => false;

    /// <summary>F10 opens the menu, or closes it.</summary>
    internal override bool OnKeyAfterElements(in KeyEvent e)
    {
        if (e.Kind != KeyEventKind.Down || IsInert || e.Modifiers != KeyModifiers.None || e.Key != Key.F10 || e.IsRepeat) return false;
        if (IsActive) Deactivate();
        else Open(keyboard: true);
        return true;
    }

    internal override void UpdateActive() => _face.InvalidateVisual();

    /// <summary>In the title bar's strip it is drawn in what is under it, as the window's buttons beside it are.</summary>
    internal override void FollowAppearance()
    {
        if (!HasOwnRow && Host.StripAppearance is { } scheme) Theme = Theme.For(scheme);
        else ClearTheme();
    }

    protected override void OnDisposed()
    {
        _popup?.Close();
        base.OnDisposed();
    }

    private float FaceHeight(float height) => MathF.Max(0, MathF.Min(height, OwnBandHeight + StripExtra) - (2 * Inset));

    protected override Size MeasureOverride(Size available)
    {
        var height = float.IsFinite(available.Height) ? available.Height : OwnBandHeight;
        _face.Measure(new Size(float.PositiveInfinity, FaceHeight(height)));
        var width = _face.DesiredSize.Width + (2 * SideSpace);
        return new Size(float.IsFinite(available.Width) ? MathF.Min(width, available.Width) : width, height);
    }

    protected override void ArrangeOverride(Rect content)
    {
        // At the end of what it is given: all of the row, where it has one.
        var width = MathF.Min(_face.DesiredSize.Width, content.Width);
        var height = FaceHeight(content.Height);
        var x = MathF.Max(content.X, content.Right - SideSpace - width);
        _face.Arrange(new Rect(x, content.Y + MathF.Round((content.Height - height) / 2), width, height));
    }

    internal override void AddDetails(ElementDetails details)
    {
        details.Add("OwnRow", ElementDetails.Bool(HasOwnRow));
        details.Add("Open", ElementDetails.Bool(IsActive));
    }

    /// <summary>
    /// The button itself: three lines in the theme's text color, fainter while the window doesn't have the keyboard as the
    /// window's buttons are; a quiet fill under the pointer, a deeper one while the menu is open.
    /// </summary>
    private sealed class Face : ButtonBase
    {
        private const float FaceWidth = 32;
        private const float LineLength = 12;
        private const float LineGap = 4;

        private readonly MenuBarButton _button;

        public Face(MenuBarButton button)
        {
            _button = button;
            Focusable = false;
            FocusOnPress = false;
            Cursor = PointerCursor.Arrow;
            AccessibilityLabel = Name;
            ToolTip = Name;
        }

        private bool IsOpen => _button.IsActive;

        internal void OnOpenChanged()
        {
            InvalidateVisual();
            NotifyAccessibilityChanged(AccessibilityChanges.States);
        }

        /// <summary>A press opens the menu at once; while it is open, a press here only closes it (see <see cref="Popup"/>).</summary>
        protected internal override void OnPointerDown(PointerEventArgs e)
        {
            if (e.ChangedButton == PointerButtons.Primary && !e.Handled && IsEffectivelyEnabled)
            {
                e.Handled = true;
                _button.Open(keyboard: false);
                return;
            }
            base.OnPointerDown(e);
        }

        /// <summary>Assistive technology's press.</summary>
        protected override void OnClick() => _button.Open(keyboard: true);

        protected override Size MeasureOverride(Size available) => new(FaceWidth, available.Height);

        protected override CornerRadius DefaultCornerRadius => new(MathF.Max(2, Theme.ControlCornerRadius - 2));

        protected override void OnRender(DrawingContext context)
        {
            var theme = Theme;
            var enabled = IsEffectivelyEnabled;
            var over = enabled && IsPointerOver;
            Brush? fill = !enabled ? null : IsOpen ? theme.ControlFillPressed : over ? theme.ControlFillHover : null;
            if (fill is { } brush) context.FillRectangle(new Rect(0, 0, Bounds.Width, Bounds.Height), brush, CornerRadius);
            var color = !enabled ? theme.Disabled(theme.Foreground)
                : Window is { HasFocus: false } && !over && !IsOpen ? theme.SecondaryForeground : theme.Foreground;
            // Lines one device pixel wide, on the device pixels, as the window's buttons beside it have theirs.
            var scale = LayoutScale;
            var line = 1 / scale;
            var gap = MathF.Round(LineGap * scale) / scale;
            var left = MathF.Round((Bounds.Width - LineLength) / 2 * scale) / scale;
            var middle = MathF.Round((Bounds.Height - line) / 2 * scale) / scale;
            for (var i = -1; i <= 1; i++) context.FillRectangle(new Rect(left, middle + (i * gap), LineLength, line), color);
        }

        protected internal override AccessibilityRole? DefaultAccessibilityRole => Platform.AccessibilityRole.MenuButton;

        protected internal override AccessibilityStates DefaultAccessibilityStates =>
            AccessibilityStates.Expandable | (IsOpen ? AccessibilityStates.Expanded : AccessibilityStates.None);
    }
}
