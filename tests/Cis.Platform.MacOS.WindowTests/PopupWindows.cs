using Cis.Interop.ObjC;

namespace Cis.Platform.MacOS.WindowTests;

internal sealed partial class WindowScript
{
    /// <summary>
    /// A popup window (<see cref="WindowKind.Popup"/>) as AppKit has it: a borderless, see-through, non-activating panel
    /// that is a child window of its owner's and never key; a press on it reaches its handler and leaves the keyboard
    /// with the owner; it moves with the owner and closes before it.
    /// </summary>
    private async Task PopupWindows(MacView view)
    {
        Step("popup windows");
        Check(_platform!.SupportsPopupWindows, "the platform has popup windows");
        var popupApp = new RecordingApp(_ => { });
        var popup = (MacView)_platform.CreateView(new ViewOptions
        {
            Title = "Cis window tests (popup)",
            Size = new Size(120, 80),
            Kind = WindowKind.Popup,
            Owner = view,
            Transparent = true,
            Hidden = true,
        }, popupApp);
        try
        {
            // Put past the owner's right edge, as a menu reaching out of a small window, and shown.
            var owner = view.DesktopBounds!.Value;
            Check(popup.TryMove(new Point(owner.Right - 40, owner.Y + 20)), "the popup window is moved");
            var wasKey = Msg.SendBool(view.Window, Sel.Get("isKeyWindow"));
            var wasActive = Msg.SendBool(App, Sel.Get("isActive"));
            Check(popup.TrySetHidden(false), "the popup window is shown");
            await FramesOrTime(2);

            Check(Msg.SendBool(popup.Window, Sel.Get("isVisible")), "it is on screen");
            Check(Msg.Send(popup.Window, Sel.Get("parentWindow")) == view.Window, "a child window of its owner's");
            Check(Msg.Send(popup.Window, Sel.Get("level")) == Msg.Send(view.Window, Sel.Get("level")), "at its owner's level");
            Check(Msg.SendBool(popup.Window, Sel.Get("isKindOfClass:"), ObjCRuntime.GetClass("NSPanel")), "a panel");
            var style = Msg.Send(popup.Window, Sel.Get("styleMask"));
            Check((style & NS.WindowStyleTitled) == 0 && (style & NS.WindowStyleNonactivatingPanel) != 0 && (style & NS.WindowStyleResizable) == 0,
                $"borderless, not activating the app, not resized by its edges: style {style:X}");
            Check(!Msg.SendBool(popup.Window, Sel.Get("canBecomeKeyWindow")), "it never becomes key");
            Check(!Msg.SendBool(popup.Window, Sel.Get("canBecomeMainWindow")), "nor main");
            Check(!Msg.SendBool(popup.Window, Sel.Get("hasShadow")), "it has no shadow of the system's");
            Check(!Msg.SendBool(popup.Window, Sel.Get("isOpaque")) && popup.IsTransparent, "it is see-through");
            Check(!Msg.SendBool(popup.Window, Sel.Get("ignoresMouseEvents")), "it takes the mouse");
            Check(!Msg.SendBool(popup.Window, Sel.Get("hidesOnDeactivate")), "it doesn't hide by itself as the app goes to the background");
            var behavior = Msg.Send(popup.Window, Sel.Get("collectionBehavior"));
            Check((behavior & NS.WindowCollectionTransient) != 0 && (behavior & NS.WindowCollectionIgnoresCycle) != 0,
                $"in no window switching or Mission Control: behavior {behavior:X}");
            Check(Msg.SendBool(popup.Window, Sel.Get("isExcludedFromWindowsMenu")), "nor in the Window menu");
            Check(Msg.SendBool(App, Sel.Get("isActive")) == wasActive, "showing it leaves the app's activation as it was");
            var bounds = popup.DesktopBounds!.Value;
            Check(bounds.X == owner.Right - 40 && bounds.Y == owner.Y + 20 && bounds.Width == 120 && bounds.Height == 80,
                $"where it was put, reaching past the owner: {bounds}");

            // A press on it reaches its handler, and the keyboard stays where it was: never on the popup.
            var number = Msg.Send(popup.Window, Sel.Get("windowNumber"));
            popupApp.Calls.Clear();
            SendTo(popup, MouseAt(LeftMouseDown, 20, 20, number));
            SendTo(popup, MouseAt(LeftMouseUp, 20, 20, number));
            Check(popupApp.Calls.Contains("pointer Down") && popupApp.Calls.Contains("pointer Up"), $"its handler hears the press: {popupApp.Describe()}");
            Check(!Msg.SendBool(popup.Window, Sel.Get("isKeyWindow")), "the popup didn't become key");
            Check(Msg.SendBool(view.Window, Sel.Get("isKeyWindow")) == wasKey, $"the owner's key status is as it was ({(wasKey ? "key" : "not key")})");
            Check(!popupApp.Calls.Contains("focused"), $"its handler never hears it has the keyboard: {popupApp.Describe()}");
            Msg.SendVoid(popup.Window, Sel.Get("makeKeyWindow"));
            Check(!Msg.SendBool(popup.Window, Sel.Get("isKeyWindow")), "asked to become key, it doesn't");
            Check(!popup.TryActivate(), "it isn't activated");
            var refused = false;
            try
            {
                _ = popup.TakeFocus();
            }
            catch (InvalidOperationException)
            {
                refused = true;
            }
            Check(refused, "automation can't give it the keyboard either");
        }
        finally
        {
            popup.Dispose();
        }

        await PopupPlacedWhileHidden(view);
        await PopupMovesAndClosesWithOwner(view);
        await FramesOrTime(2);
    }

    /// <summary>
    /// A popup window opened hidden at the smallest size, sized and moved before it first shows, as Cis.UI places one
    /// for a popup: it shows where it was put, not centered as a new window that never drew is when it is resized.
    /// </summary>
    private async Task PopupPlacedWhileHidden(MacView view)
    {
        var popup = (MacView)_platform!.CreateView(new ViewOptions
        {
            Title = "Cis window tests (popup placed hidden)",
            Size = new Size(1, 1),
            Kind = WindowKind.Popup,
            Owner = view,
            Transparent = true,
            Hidden = true,
        }, new RecordingApp(_ => { }));
        try
        {
            var owner = view.DesktopBounds!.Value;
            var wanted = new Rect(owner.Right - 30, owner.Bottom - 10, 140, 90);
            Check(popup.TryResize(wanted.Size), "the hidden popup window is resized");
            Check(popup.TryMove(wanted.Position), "and moved");
            Check(popup.DesktopBounds is null, "hidden, it is nowhere on the desktop");
            Check(popup.TrySetHidden(false), "it is shown");
            await FramesOrTime(2);
            var bounds = popup.DesktopBounds!.Value;
            Check(Near(bounds, wanted), $"it shows where it was put, at the size asked for: {bounds}, asked {wanted}");
            // Again, as Cis.UI places one kept for another popup: a new size and place while hidden.
            Check(popup.TrySetHidden(true), "hidden again");
            wanted = new Rect(owner.X + 10, owner.Bottom - 20, 90, 160);
            Check(popup.TryResize(wanted.Size) && popup.TryMove(wanted.Position), "resized and moved while hidden");
            Check(popup.TrySetHidden(false), "shown again");
            await FramesOrTime(2);
            bounds = popup.DesktopBounds!.Value;
            Check(Near(bounds, wanted), $"it shows where it was put this time: {bounds}, asked {wanted}");
        }
        finally
        {
            popup.Dispose();
        }
    }

    /// <summary>Whether two places on the desktop are the same but for rounding through AppKit's coordinates.</summary>
    private static bool Near(Rect a, Rect b) =>
        MathF.Abs(a.X - b.X) < 0.01f && MathF.Abs(a.Y - b.Y) < 0.01f && MathF.Abs(a.Width - b.Width) < 0.01f && MathF.Abs(a.Height - b.Height) < 0.01f;

    /// <summary>A popup window moves with its owner, and closes before it.</summary>
    private async Task PopupMovesAndClosesWithOwner(MacView view)
    {
        _coveredOnPurpose = true;
        var ownerApp = new RecordingApp(_ => { });
        var popupApp = new RecordingApp(_ => { });
        var owner = (MacView)_platform!.CreateView(new ViewOptions { Title = "Cis window tests (popup's owner)", Size = new Size(220, 160) }, ownerApp);
        MacView? popup = null;
        try
        {
            MoveAside(view, owner);
            Msg.SendVoid(owner.Window, Sel.Get("orderFrontRegardless"));
            popup = (MacView)_platform.CreateView(new ViewOptions
            {
                Title = "Cis window tests (popup of the owner)",
                Size = new Size(100, 60),
                Kind = WindowKind.Popup,
                Owner = owner,
                Transparent = true,
                IgnoresPointer = true,
            }, popupApp);
            await FramesOrTime(2);
            Check(Msg.SendBool(popup.Window, Sel.Get("ignoresMouseEvents")), "one the pointer passes through ignores the mouse");

            var at = owner.DesktopBounds!.Value;
            Check(popup.TryMove(new Point(at.X + 160, at.Bottom - 20)), "the popup window is moved past the owner's corner");
            var before = popup.DesktopBounds!.Value;
            Check(owner.TryMove(new Point(at.X, at.Y + 30)), "the owner is moved");
            var after = popup.DesktopBounds!.Value;
            Check(after.X == before.X && after.Y == before.Y + 30, $"the popup moves with it: {after}, was {before}");

            Check(owner.TrySetHidden(true), "the owner is hidden");
            Check(!Msg.SendBool(popup.Window, Sel.Get("isVisible")) && popup.DesktopBounds is null, "the popup goes with it");
            Check(owner.TrySetHidden(false), "the owner is shown");
            Check(Msg.SendBool(popup.Window, Sel.Get("isVisible")), "the popup comes back with it");

            ownerApp.Calls.Clear();
            popupApp.Calls.Clear();
            owner.Dispose();
            Check(popupApp.Calls.Contains("closed") && ownerApp.Calls.Contains("closed"), $"closing the owner closes the popup: {popupApp.Describe()}; {ownerApp.Describe()}");
        }
        finally
        {
            popup?.Dispose();
            owner.Dispose();
            _coveredOnPurpose = false;
        }
        Msg.SendVoid(view.Window, Sel.Get("makeKeyAndOrderFront:"), 0);
        Msg.SendVoid(view.Window, Sel.Get("orderFrontRegardless"));
    }
}
