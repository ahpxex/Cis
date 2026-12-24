using Cis.Platform;
using static Cis.UI.Markup;

namespace Cis.UI;

/// <summary>
/// The panel a <see cref="StatusItem"/> opens (<see cref="StatusItem.Panel"/>): a card in a borderless, see-through
/// window of <see cref="WindowKind.NonActivating"/>, beside the item, put away by Escape or by turning to another window.
/// </summary>
/// <remarks>
/// <para>
/// It goes where the system's own flyouts do: on the side of the item away from the screen's edge the bar is at (under a
/// bar along the top, over one along the bottom), centered on the item and kept inside the screen's work area; it
/// stays put on that side as what it shows grows or shrinks. Where the system doesn't say where the item is, it goes to
/// the pointer, which has just pressed it; where windows have no place of their choosing (Wayland), wherever the
/// compositor puts it.
/// </para>
/// <para>
/// A press of the item while the panel is open puts it away, also where that press took the keyboard from it, and so
/// closed it, before the item was told (Windows).
/// </para>
/// </remarks>
internal sealed class StatusItemPanel(StatusItem item, Application app)
{
    /// <summary>Between the item (or the edge of the screen's work area) and the card.</summary>
    private const float Gap = 6;

    /// <summary>Room around the card for its shadow, which a borderless window has none of the system's for.</summary>
    internal const float ShadowRoom = 24;

    /// <summary>How long after a press on the item closed the panel that press may still reach the item.</summary>
    private static readonly TimeSpan s_samePress = TimeSpan.FromMilliseconds(700);

    private Window? _window;
    private Root? _root;
    private Size _fitted;
    private bool _refitting;
    // What the panel was put beside: kept while it is open, so growing doesn't chase the pointer.
    private Rect? _anchor;
    private long _closedByPress = long.MinValue;

    public Window? Window => _window;

    /// <summary>The item was pressed: opens the panel, or puts it away.</summary>
    public void Toggle()
    {
        if (_window is { } open)
        {
            open.Close();
            return;
        }
        var time = app.Dispatcher.Time;
        var closed = _closedByPress;
        _closedByPress = long.MinValue;
        if (closed != long.MinValue && time.GetElapsedTime(closed) < s_samePress) return;
        Open();
    }

    public void Open()
    {
        if (_window is { } open)
        {
            open.Activate();
            return;
        }
        if (item.Panel is not { } content) return;
        _anchor = item.Bounds ?? (app.PointerPosition is { } at ? new Rect(at.X, at.Y, 0, 0) : null);
        var room = Room();
        Root? root = null;
        var window = Window(item.PanelTitle ?? item.ShownToolTip,
            theme: (scheme, contrast) => item.PanelTheme?.Invoke(scheme, contrast) ?? (app.MainWindow is { IsOpen: true } main ? main.ThemeSource.Value : Theme.For(scheme, contrast)),
            sizeToContent: SizeToContent.WidthAndHeight,
            kind: WindowKind.NonActivating,
            borderless: true,
            transparent: true,
            content: () =>
            {
                root = Builder.Place(new Root(() => _window?.Close()) { Padding = new Thickness(ShadowRoom), MayOverflow = true });
                Builder.FillPanel(root, () => Card(content, width: item.PanelWidth, maxHeight: room, padding: item.PanelPadding,
                    shadow: Themed(theme => theme.PopupShadow), clipToBounds: true), Builder.ThemeFor(null));
            });
        _window = window;
        _root = root;
        window.LostKeyboard += OnLostKeyboard;
        window.LayoutUpdated += OnLayoutUpdated;
        window.Closed += OnClosed;
        window.Open(app);
        _fitted = root!.WantedSize;
        Place();
        window.Activate();
        item.OnPanelChanged(true);
    }

    public void Close() => _window?.Close();

    private void OnClosed()
    {
        _window = null;
        _root = null;
        item.OnPanelChanged(false);
    }

    private void OnLostKeyboard()
    {
        // The press that took the keyboard is on the item when the pointer is: the item is told of it next.
        if (item.Bounds is { } bounds && app.PointerPosition is { } at && bounds.Contains(at)) _closedByPress = app.Dispatcher.Time.GetTimestamp();
        _window?.Close();
    }

    /// <summary>What the panel shows asks for another size than the window was fitted to: it is fitted again, after this frame.</summary>
    private void OnLayoutUpdated()
    {
        if (_refitting || _root is not { } root || root.WantedSize == _fitted) return;
        _refitting = true;
        app.Dispatcher.Post(() =>
        {
            _refitting = false;
            if (_window is not { IsOpen: true } window || _root is not { } now) return;
            window.FitToContentAgain();
            _fitted = now.WantedSize;
            Place();
        });
    }

    /// <summary>The tallest the card may be: the work area beside the item, less the gaps.</summary>
    private float Room() => ScreenOf(_anchor) is { } screen ? Math.Max(100, screen.WorkArea.Height - 2 * Gap) : float.PositiveInfinity;

    private Screen? ScreenOf(Rect? anchor)
    {
        if (anchor is { } at)
        {
            var center = new Point(at.X + at.Width / 2, at.Y + at.Height / 2);
            foreach (var screen in app.Platform.Screens)
            {
                if (screen.Bounds.Contains(center)) return screen;
            }
        }
        return app.Platform.Screens is [var main, ..] ? main : null;
    }

    private void Place()
    {
        if (_window is not { View: { } view } window || _anchor is not { } anchor || ScreenOf(anchor) is not { } screen) return;
        var size = view.Metrics.Size;
        var card = new Size(size.Width - 2 * ShadowRoom, size.Height - 2 * ShadowRoom);
        var corner = PlaceBeside(anchor, card, screen);
        _ = window.Move(new Point(corner.X - ShadowRoom, corner.Y - ShadowRoom));
    }

    /// <summary>The top-left corner of a card of <paramref name="card"/>'s size beside <paramref name="anchor"/> on <paramref name="screen"/>.</summary>
    internal static Point PlaceBeside(Rect anchor, Size card, Screen screen)
    {
        var area = screen.WorkArea;
        var center = new Point(anchor.X + anchor.Width / 2, anchor.Y + anchor.Height / 2);
        float x, y;
        if (center.X < area.X || center.X >= area.Right)
        {
            // A bar along the left or right edge.
            x = center.X < area.X ? area.X + Gap : area.Right - Gap - card.Width;
            y = center.Y - card.Height / 2;
        }
        else
        {
            x = center.X - card.Width / 2;
            // Outside the work area, the bar's edge; inside it (a bar that hides itself), the nearer half's.
            y = center.Y < area.Y || (center.Y < area.Bottom && center.Y < area.Y + area.Height / 2)
                ? Math.Max(anchor.Bottom, area.Y) + Gap
                : Math.Min(anchor.Y, area.Bottom) - Gap - card.Height;
        }
        return new Point(Within(x, card.Width, area.X, area.Right), Within(y, card.Height, area.Y, area.Bottom));

        // Kept inside, its start shown when it is larger.
        static float Within(float at, float length, float start, float end) => Math.Max(start + Gap, Math.Min(at, end - Gap - length));
    }

    /// <summary>
    /// The window's content, and where Escape arrives. The card is laid out as large as it asks to be, whatever the window
    /// is now: until the window has been fitted to it again, it is drawn whole rather than squeezed.
    /// </summary>
    private sealed class Root(Action cancel) : Box
    {
        private Size _wanted;

        protected override Size MeasureOverride(Size availableSize) => _wanted = base.MeasureOverride(new Size(float.PositiveInfinity, float.PositiveInfinity));

        protected override void ArrangeOverride(Rect content) => base.ArrangeOverride(new Rect(content.Position, _wanted));

        protected internal override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.Handled || e.Kind != KeyEventKind.Down || e.Key != Key.Escape || e.Modifiers != KeyModifiers.None) return;
            e.Handled = true;
            cancel();
        }
    }
}
