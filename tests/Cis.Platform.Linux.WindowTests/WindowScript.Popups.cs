using System.Diagnostics;
using Cis.Graphics;

namespace Cis.Platform.Linux.WindowTests;

/// <summary>
/// Popup windows: <c>xdg_popup</c>s the compositor places beside a rectangle of their owner or of another popup,
/// reaching past the owner's edges, flipped and slid to stay on the output, moved where asked again, taking the
/// pointer but never the keyboard (no grab), or letting the pointer through, drawn with what is under their outset
/// showing, dismissed before their owner hides and closed with it.
/// </summary>
internal sealed partial class WindowScript
{
    // The title of the popups' owner: the tests' window's (sway floats both), with more after it.
    private const string PopupsTitle = Title + ": popups";

    private static readonly Color s_ownerFill = Color.FromRgba(30, 160, 60, 255);
    private static readonly Color s_menuFill = Color.FromRgba(200, 40, 40, 255);
    private static readonly Color s_submenuFill = Color.FromRgba(230, 200, 40, 255);

    private async Task Popups()
    {
        Step("popup windows");
        if (Environment.GetEnvironmentVariable("SWAYSOCK") is null)
        {
            NotChecked("popup windows: no SWAYSOCK to ask sway where their owner is");
            return;
        }
        var platform = (LinuxPlatform)_platform!;
        Check(platform is { SupportsPopupWindows: true, PlacesPopupWindows: true }, "Linux has popup windows, which the compositor places");
        var dismissals = new List<string>();
        var owner = new PopupWindow(s_ownerFill) { Name = "owner" };
        var menu = new PopupWindow(s_menuFill) { Name = "menu", Dismissals = dismissals, Outset = new Thickness(8) };
        var submenu = new PopupWindow(s_submenuFill) { Name = "submenu", Dismissals = dismissals, Outset = new Thickness(8) };
        var tip = new PopupWindow(s_submenuFill) { Name = "tip", Dismissals = dismissals };
        var ownerView = (LinuxView)platform.CreateView(new ViewOptions { Title = PopupsTitle, Size = new Size(200, 120), Borderless = true }, owner);
        owner.View = ownerView;
        LinuxView? menuView = null, submenuView = null, tipView = null;
        try
        {
            await Until(() => owner.Visible && owner.Frames > 0);
            Check(!ownerView.IsTransparent, "a window not asked to be transparent isn't");
            var at = await MoveOwner(100, 100);
            if (at is null) return;

            Step("a popup window reaching past its owner");
            menuView = (LinuxView)platform.CreateView(new ViewOptions { Kind = WindowKind.Popup, Owner = ownerView, Transparent = true, Hidden = true }, menu);
            menu.View = menuView;
            Check(menuView.IsTransparent, "the popup window is transparent, as asked");
            Check(!menuView.TryResize(new Size(10, 10)) && !menuView.TryMove(default), "the app neither sizes nor moves a popup window");
            var request = new PopupPosition
            {
                Parent = ownerView,
                Anchor = new Rect(150, 90, 40, 20),
                Size = new Size(160, 300),
                Side = PopupSide.Below,
                Gap = 4,
                Adjustments = PopupAdjustments.FlipY | PopupAdjustments.SlideX | PopupAdjustments.ResizeX | PopupAdjustments.ResizeY,
                Outset = new Thickness(8),
            };
            Check(menuView.TryPlacePopup(request), "the popup window is asked for beside its owner");
            Check(menuView.TrySetHidden(false), "and shown");
            await Until(() => menu.Placements.Count > 0 && menu.Frames > 0);
            Check(menu.Placements is [({ } placed, var told)] && placed == new Rect(150, 114, 160, 300) && told == new Size(176, 316),
                $"placed below its anchor, past the owner's foot and right edge, its size told first: {DescribePlacements(menu)}");
            Check(menuView.Metrics.Size == new Size(176, 316) && menu.FrameSize == new Size(176, 316),
                $"its view is the placed part and the outset, and drew that: {menuView.Metrics.Size}, {menu.FrameSize}");
            Check(menuView.Metrics.Scale == ownerView.Metrics.Scale, $"at its owner's scale: {menuView.Metrics.Scale}");
            await Frames(2);
            await OnScreen("the popup window on the output",
                (330, 364, s_menuFill, "inside it, below the owner"),
                (390, 250, s_menuFill, "inside it, right of the owner"),
                (270, 216, s_menuFill, "inside it, over the owner"),
                (270, 209, s_ownerFill, "its outset over the owner, transparent"),
                (140, 160, s_ownerFill, "the owner beside it"));

            Step("the pointer on the popup window");
            var ownerKeyboard = ownerView.Focus == InputFocus.Platform;
            var focusChanges = owner.FocusChanges.Count;
            menu.Pointers.Clear();
            owner.Pointers.Clear();
            Point(330, 364);
            await Until(() => menu.Pointers.Any(p => p.Kind == PointerEventKind.Move));
            devices.Button(BTN_LEFT, down: true);
            devices.Button(BTN_LEFT, down: false);
            await Until(() => menu.Pointers.Any(p => p.Kind == PointerEventKind.Up));
            Check(menu.Pointers.Any(p => p is { Kind: PointerEventKind.Down, ChangedButton: PointerButtons.Primary } && p.Position == new Point(88, 158)),
                $"a press on it reaches it, where it is on its view: {Describe(menu.Pointers)}");
            Check(!owner.Pointers.Any(p => p.Kind is PointerEventKind.Down or PointerEventKind.Up), $"and not its owner: {Describe(owner.Pointers)}");
            Check(menu.FocusChanges.Count == 0 && menuView.Focus == InputFocus.None, "the popup window never took the keyboard");
            if (ownerKeyboard) Check(ownerView.Focus == InputFocus.Platform && !owner.FocusChanges.Skip(focusChanges).Contains(false), "its owner kept the keyboard");
            else NotChecked("the owner keeping the keyboard: sway didn't give it the keyboard as it opened");
            Check(Throws<InvalidOperationException>(() => menuView.TakeFocus()), "automation can't give a popup window the keyboard");

            Step("a submenu beside the popup window");
            submenuView = (LinuxView)platform.CreateView(new ViewOptions { Kind = WindowKind.Popup, Owner = ownerView, Transparent = true, Hidden = true }, submenu);
            submenu.View = submenuView;
            var submenuRequest = new PopupPosition
            {
                Parent = menuView,
                Anchor = new Rect(8, 48, 160, 24),
                Size = new Size(120, 100),
                Side = PopupSide.Right,
                Offset = -4,
                Adjustments = PopupAdjustments.FlipX | PopupAdjustments.SlideY | PopupAdjustments.ResizeX | PopupAdjustments.ResizeY,
                Outset = new Thickness(8),
            };
            Check(submenuView.TryPlacePopup(submenuRequest) && submenuView.TrySetHidden(false), "the submenu is asked for beside the popup window");
            await Until(() => submenu.Placements.Count > 0 && submenu.Frames > 0);
            Check(submenu.Placements is [({ } beside, _)] && beside == new Rect(168, 44, 120, 100),
                $"placed at the popup window's right, in its coordinates: {DescribePlacements(submenu)}");
            await Frames(2);
            // The menu's view at (242, 206) on the output: the submenu's placed part at (410, 250).
            await OnScreen("the submenu on the output", (470, 300, s_submenuFill, "inside it"), (405, 300, s_menuFill, "the menu left of it"));
            submenu.Pointers.Clear();
            Point(470, 300);
            devices.Button(BTN_LEFT, down: true);
            devices.Button(BTN_LEFT, down: false);
            await Until(() => submenu.Pointers.Any(p => p.Kind == PointerEventKind.Up));
            Check(submenu.Pointers.Any(p => p is { Kind: PointerEventKind.Down } && p.Position == new Point(68, 58)),
                $"a press on the submenu reaches it: {Describe(submenu.Pointers)}");

            Step("moved where asked again");
            if (platform.Wayland.WmBaseVersion >= 3)
            {
                var placements = menu.Placements.Count;
                Check(menuView.TryPlacePopup(request with { Size = new Size(180, 300) }) && menuView.TryPlacePopup(request with { Size = new Size(200, 300) }),
                    "the popup window is asked for twice more");
                await Until(() => menu.Placements.Count > placements && menu.Placements[^1].Bounds?.Width == 200 && menu.FrameSize.Width == 216);
                Check(menu.Placements.Skip(placements).All(p => p.Bounds == new Rect(150, 114, 200, 300)),
                    $"only the latest request is followed: {DescribePlacements(menu)}");
                Check(menuView.Metrics.Size == new Size(216, 316) && menu.FrameSize == new Size(216, 316), $"and drawn at its size: {menuView.Metrics.Size}, {menu.FrameSize}");
                Check(!submenuView.IsHidden, "its submenu stays");
            }
            else
            {
                // Before reposition (sway 1.9's wlroots 0.17 has xdg_wm_base 2) the popup window is made anew for each
                // request, its submenu dismissed first, as the protocol has a parent's popups go before it.
                var placements = menu.Placements.Count;
                dismissals.Clear();
                Check(menuView.TryPlacePopup(request with { Size = new Size(180, 300) }) && menuView.TryPlacePopup(request with { Size = new Size(200, 300) }),
                    "the popup window is asked for twice more");
                await Until(() => menu.Placements.Count > placements && menu.Placements[^1].Bounds?.Width == 200 && menu.FrameSize.Width == 216);
                Check(menu.Placements.Skip(placements).All(p => p.Bounds == new Rect(150, 114, 200, 300)),
                    $"made anew where the latest request puts it: {DescribePlacements(menu)}");
                Check(menuView.Metrics.Size == new Size(216, 316) && menu.FrameSize == new Size(216, 316), $"and drawn at its size: {menuView.Metrics.Size}, {menu.FrameSize}");
                Check(dismissals is ["submenu"] && submenuView.IsHidden && submenu.Placements[^1].Bounds is null,
                    $"its submenu is dismissed first, and hears it: {string.Join(", ", dismissals)}");
                var submenuPlacements = submenu.Placements.Count;
                Check(submenuView.TrySetHidden(false), "the submenu shows again");
                await Until(() => submenu.Placements.Count > submenuPlacements && submenu.Placements[^1].Bounds is not null && submenu.Visible);
                Check(submenu.Placements[^1].Bounds == new Rect(168, 44, 120, 100), $"beside its item on the menu made anew: {DescribePlacements(submenu)}");
            }

            Step("dismissed as their owner hides");
            dismissals.Clear();
            Check(ownerView.TrySetHidden(true), "the owner hides");
            Check(dismissals is ["submenu", "menu"], $"the submenu, then the menu, are taken off the screen: {string.Join(", ", dismissals)}");
            Check(menuView.IsHidden && submenuView.IsHidden && menu.Placements[^1].Bounds is null, "both are hidden, and heard it");
            Check(ownerView.TrySetHidden(false), "the owner shows again");
            await Until(() => owner.Visible);
            at = await MoveOwner(100, 100);
            if (at is null) return;
            Check(menuView.TrySetHidden(false), "the menu shows again");
            await Until(() => menu.Placements[^1].Bounds is not null && menu.Visible);
            Check(menu.Placements[^1].Bounds is { Y: 114 }, $"placed anew beside its owner: {DescribePlacements(menu)}");

            Step("near the output's foot, flipped above its anchor");
            Check(menuView.TrySetHidden(true), "the menu hides");
            at = await MoveOwner(100, 680);
            if (at is null) return;
            Check(menuView.TryPlacePopup(request) && menuView.TrySetHidden(false), "the menu is asked for below its anchor");
            await Until(() => menu.Placements[^1].Bounds is { Y: < 0 } && menu.Visible);
            Check(menu.Placements[^1].Bounds == new Rect(150, 90 - 4 - 300, 160, 300), $"put above it, as there is no room below: {DescribePlacements(menu)}");
            await Frames(2);
            await OnScreen("the flipped popup window on the output", (330, 616, s_menuFill, "inside it, above the owner"), (200, 790, s_ownerFill, "the owner beside it, below"));

            Step("near the output's right edge, slid back");
            Check(menuView.TrySetHidden(true), "the menu hides");
            at = await MoveOwner(1080, 100);
            if (at is null) return;
            Check(menuView.TryPlacePopup(request) && menuView.TrySetHidden(false), "the menu is asked for below its anchor");
            await Until(() => menu.Placements[^1].Bounds is { Y: 114 } && menu.Visible);
            Check(menu.Placements[^1].Bounds == new Rect(1280 - 1080 - 160, 114, 160, 300), $"slid left onto the output: {DescribePlacements(menu)}");

            Step("a popup window the pointer passes through");
            Check(menuView.TrySetHidden(true), "the menu hides");
            tipView = (LinuxView)platform.CreateView(new ViewOptions { Kind = WindowKind.Popup, Owner = ownerView, Transparent = true, IgnoresPointer = true, Hidden = true }, tip);
            tip.View = tipView;
            Check(tipView.TryPlacePopup(new PopupPosition { Parent = ownerView, Anchor = new Rect(20, 20, 40, 20), Size = new Size(80, 30) }) && tipView.TrySetHidden(false),
                "a tooltip is asked for over the owner");
            await Until(() => tip.Placements.Count > 0 && tip.Frames > 0);
            Check(tip.Placements is [({ } over, _)] && over == new Rect(20, 40, 80, 30), $"placed below its anchor: {DescribePlacements(tip)}");
            owner.Pointers.Clear();
            Point(1080 + 60, 100 + 55);
            await Until(() => owner.Pointers.Any(p => p.Kind is PointerEventKind.Enter or PointerEventKind.Move && p.Position == new Point(60, 55)));
            Check(owner.Pointers.Any(p => p.Kind is PointerEventKind.Enter or PointerEventKind.Move && p.Position == new Point(60, 55)) && tip.Pointers.Count == 0,
                $"the pointer over it reaches its owner under it: {Describe(owner.Pointers)}; the tooltip had {Describe(tip.Pointers)}");
            Check(Throws<InvalidOperationException>(() => tipView.SendMouse(PointerEventKind.Move, new Point(1, 1), PointerButtons.None, KeyModifiers.None, 0)),
                "automation sends no pointer to a view the pointer passes through");

            Step("closed with their owner");
            Check(menuView.TrySetHidden(false), "the menu shows again");
            await Until(() => menu.Visible);
            dismissals.Clear();
            ownerView.Dispose();
            Check(menuView.IsClosed && submenuView.IsClosed && tipView.IsClosed, "the popup windows closed with their owner");
            Check(dismissals is ["menu", "tip"] or ["tip", "menu"], $"those shown were taken off the screen first: {string.Join(", ", dismissals)}");
        }
        finally
        {
            foreach (var view in (LinuxView?[])[tipView, submenuView, menuView, ownerView])
            {
                if (view is { IsClosed: false }) view.Dispose();
            }
            devices.MoveTo(0, 0, 1, 1);
        }

        void Point(float x, float y) => devices.MoveTo((uint)x, (uint)y, 1280, 800);

        async Task<Rect?> MoveOwner(float x, float y)
        {
            _ = await RunTool("swaymsg", $"[title=\"{PopupsTitle}\"] move position {x} {y}");
            var moved = await SwayRect(PopupsTitle, r => r.X == x && r.Y == y);
            Check(moved is { } m && m.X == x && m.Y == y, $"sway put the owner at ({x}, {y}): {moved}");
            return moved is { } done && done.X == x && done.Y == y ? done : null;
        }
    }

    private static string DescribePlacements(PopupWindow window) =>
        string.Join(", ", window.Placements.Select(p => p.Bounds is { } b ? $"{b} at {p.Size.Width}×{p.Size.Height}" : "dismissed"));

    private static bool Throws<TException>(Action action) where TException : Exception
    {
        try
        {
            action();
            return false;
        }
        catch (TException)
        {
            return true;
        }
    }

    /// <summary>
    /// Checks each point of the output (in its layout) shows the color given, near enough; see
    /// <see cref="OnScreen(string, ValueTuple{int, int, Func{Color, bool}, string, string}[])"/>.
    /// </summary>
    private Task OnScreen(string what, params (int X, int Y, Color Color, string Where)[] points) =>
        OnScreen(what, [.. points.Select(p => (p.X, p.Y, (Func<Color, bool>)(seen => Near(seen, p.Color)), p.Where, $"{p.Color}"))]);

    /// <summary>
    /// Checks the output's pixels at <paramref name="points"/> (in the output's layout), from <c>grim</c>'s screenshots
    /// until they all hold or the patience runs out: sway draws a change once every client it involves answered it (a
    /// transaction), so what is on the output trails what sway says by up to its timeout, longer while windows of an
    /// earlier step are still going. Not checked where grim can't read the output.
    /// </summary>
    private async Task OnScreen(string what, (int X, int Y, Func<Color, bool> Holds, string Where, string Expected)[] points)
    {
        var file = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"cis-popups-{Environment.ProcessId}.png");
        var deadline = Stopwatch.GetTimestamp() + (long)(s_patience.TotalSeconds * Stopwatch.Frequency);
        try
        {
            while (true)
            {
                Volatile.Write(ref _progress, Stopwatch.GetTimestamp());
                var (_, error) = await RunTool("grim", file);
                if (error is not null)
                {
                    NotChecked($"{what}: {error}");
                    return;
                }
                var shot = PngDecoder.Decode(File.ReadAllBytes(file));
                var seen = points.Select(point => shot.GetPixel(point.X, point.Y)).ToArray();
                var matches = points.Select((point, i) => point.Holds(seen[i])).ToArray();
                if (matches.All(match => match) || Stopwatch.GetTimestamp() > deadline)
                {
                    for (var i = 0; i < points.Length; i++)
                    {
                        var (x, y, _, where, expected) = points[i];
                        Check(matches[i], $"{what}: {where} at ({x}, {y}) is {expected}: {seen[i]}");
                    }
                    return;
                }
                await Delay(TimeSpan.FromMilliseconds(50));
            }
        }
        finally
        {
            File.Delete(file);
        }
    }

    private static bool Near(Color seen, Color color) =>
        MathF.Abs(seen.R - color.R) < 0.05f && MathF.Abs(seen.G - color.G) < 0.05f && MathF.Abs(seen.B - color.B) < 0.05f;
}
