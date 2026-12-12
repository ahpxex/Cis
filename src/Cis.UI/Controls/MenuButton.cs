using System.Numerics;
using Cis.Graphics;
using Cis.Platform;

namespace Cis.UI;

/// <summary>
/// A button that opens a <see cref="Menu"/> of commands below it (above where there is more room): a pull-down
/// button, a toolbar's "More" button.
/// </summary>
/// <remarks>
/// <para>
/// A press opens the menu at once, nothing highlighted until the pointer moves onto an item; Space, Enter or Down open
/// it with the first item highlighted. While it is open the button is drawn pressed, and a press on it closes the
/// menu. The menu is made each time it opens (<see cref="Menu"/>) and disposed when it closes; focus goes back to the
/// button when it closes, before what a chosen item does runs.
/// </para>
/// <para>
/// A chevron after the content says it opens a menu, unless <see cref="ShowsChevron"/> is false (an icon that says so
/// itself, like "More"). It reads as a pop-up button, expanded while the menu is open.
/// </para>
/// </remarks>
public class MenuButton : Button
{
    /// <summary>The room at the end for the chevron, beside the padding.</summary>
    public const float ChevronRoom = 16;

    private const float ChevronWidth = 7;
    private const float ChevronHeight = 4;
    private static readonly Graphics.Path s_chevron = new PathBuilder()
        .MoveTo(new Point(0, 0)).LineTo(new Point(ChevronWidth / 2, ChevronHeight)).LineTo(new Point(ChevronWidth, 0)).Build();

    private Popup? _popup;
    private Menu? _menu;
    private bool _showsChevron = true;

    public MenuButton()
    {
    }

    public MenuButton(string text)
        : base(text)
    {
    }

    /// <summary>Makes the menu, each time it opens; disposed when it closes. Without it, the button opens nothing.</summary>
    public Func<Menu>? Menu { get; set; }

    /// <summary>Which side of the button the menu goes on where there is room: below by default.</summary>
    public PopupPlacement Placement { get; set; } = PopupPlacement.Below;

    /// <summary>Whether a chevron after the content says the button opens a menu: true by default.</summary>
    public bool ShowsChevron
    {
        get => _showsChevron;
        set
        {
            if (_showsChevron == value) return;
            _showsChevron = value;
            InvalidateMeasure();
        }
    }

    /// <summary>Whether its menu is open.</summary>
    public bool IsMenuOpen => _popup is { IsOpen: true };

    /// <summary>The menu open now, if any.</summary>
    public Menu? OpenMenu => IsMenuOpen ? _menu : null;

    /// <summary>
    /// Opens the menu, as a press does (or, with <paramref name="highlightFirst"/>, as a key does); nothing while it is
    /// open, has nothing to make it, is disabled, or isn't in an open window.
    /// </summary>
    public void ShowMenu(bool highlightFirst = false)
    {
        if (IsMenuOpen || Menu is null || !IsEffectivelyEnabled || Window is not { IsOpen: true } window) return;
        // Focus is on the button first, so that it comes back here when the menu closes; a toolbar's button, which a
        // press leaves focus alone for, takes it only from the keyboard (it has it then).
        if (FocusOnPress || highlightFirst) _ = Focus();
        // Taking focus ran the app's handlers, which may have opened the menu, disabled the button or taken it out.
        if (IsMenuOpen || Menu is not { } make || !IsEffectivelyEnabled || Window != window || !window.IsOpen) return;
        var menu = make();
        // Told before it opens: opening it moves focus, whose handlers may close it at once.
        menu.Closed += _ => OnMenuClosed(menu, window);
        var popup = menu.Open(this, Placement, highlightFirst: highlightFirst, holdsAnchorFocus: IsFocused);
        if (!popup.IsOpen) return;
        _popup = popup;
        _menu = menu;
        InvalidateVisual();
        NotifyAccessibilityChanged(AccessibilityChanges.States);
    }

    /// <summary>Closes its menu, if it is open.</summary>
    public void CloseMenu() => _popup?.Close();

    /// <summary>
    /// A menu closed: the one open now unless another opened since (see <see cref="Popup.Closed"/>). Its elements go
    /// either way, once what closed it is done: an item chosen closes it before it does what it does.
    /// </summary>
    private void OnMenuClosed(Menu menu, Window window)
    {
        if (ReferenceEquals(_menu, menu))
        {
            _popup = null;
            _menu = null;
            if (!IsDisposed)
            {
                InvalidateVisual();
                NotifyAccessibilityChanged(AccessibilityChanges.States);
            }
        }
        window.Dispatcher.Post(menu.Dispose);
    }

    protected override void OnDisposed()
    {
        CloseMenu();
        base.OnDisposed();
    }

    private protected override bool ShowsPressed => IsMenuOpen;

    protected override Thickness DefaultPadding
    {
        get
        {
            var padding = base.DefaultPadding;
            return _showsChevron ? new Thickness(padding.Left, padding.Top, padding.Right + ChevronRoom, padding.Bottom) : padding;
        }
    }

    protected override void OnRender(DrawingContext context)
    {
        base.OnRender(context);
        if (!_showsChevron) return;
        var theme = Theme;
        // Centered in the room at the end, in the color of the button's text.
        var x = Bounds.Width - base.DefaultPadding.Right - ((ChevronRoom + ChevronWidth) / 2);
        var y = MathF.Round((Bounds.Height - ChevronHeight) / 2);
        using (context.PushTransform(Matrix3x2.CreateTranslation(x, y)))
        {
            context.StrokePath(s_chevron, new StrokeStyle(1.5f, LineCap.Round, LineJoin.Round),
                IsEffectivelyEnabled ? InheritedForeground : theme.DisabledForeground);
        }
    }

    /// <summary>A press opens the menu at once, as a pull-down button does; while it is open, a press here only closes it (see <see cref="Popup"/>).</summary>
    protected internal override void OnPointerDown(PointerEventArgs e)
    {
        if (e.ChangedButton == PointerButtons.Primary && !e.Handled && IsEffectivelyEnabled)
        {
            e.Handled = true;
            ShowMenu();
            return;
        }
        base.OnPointerDown(e);
    }

    protected internal override void OnKeyDown(KeyEventArgs e)
    {
        if (!e.Handled && e.Kind == KeyEventKind.Down && e.Modifiers == KeyModifiers.None && e.Key == Key.ArrowDown)
        {
            e.Handled = true;
            ShowMenu(highlightFirst: true);
            return;
        }
        base.OnKeyDown(e);
    }

    /// <summary>Space and Enter (the presses left: the pointer's opens it on the way down) open the menu, its first item highlighted.</summary>
    protected override void OnClick() => ShowMenu(highlightFirst: true);

    protected internal override AccessibilityRole? DefaultAccessibilityRole => Platform.AccessibilityRole.PopUpButton;

    protected internal override AccessibilityStates DefaultAccessibilityStates =>
        AccessibilityStates.Expandable | (IsMenuOpen ? AccessibilityStates.Expanded : AccessibilityStates.None);

    internal override void AddDetails(ElementDetails details)
    {
        base.AddDetails(details);
        details.Add("IsMenuOpen", ElementDetails.Bool(IsMenuOpen));
    }
}
