using Cis.Interop.ObjC;

namespace Cis.Platform.MacOS.WindowTests;

internal sealed partial class WindowScript
{
    /// <summary>
    /// Windows of other shapes as AppKit has them: borderless and see-through, without a title bar, a utility panel, a
    /// panel over other apps on a backdrop, and a window owned by another. On windows of their own, beside the script's.
    /// </summary>
    private async Task WindowShapes(MacView view)
    {
        Step("window shapes");
        _coveredOnPurpose = true;
        try
        {
            await Borderless(view);
            await NoTitleBar(view);
            await Panels(view);
            await Owned(view);
        }
        finally
        {
            _coveredOnPurpose = false;
        }

        Msg.SendVoid(view.Window, Sel.Get("makeKeyAndOrderFront:"), 0);
        Msg.SendVoid(view.Window, Sel.Get("orderFrontRegardless"));
        await Frames(2);
    }

    /// <summary>
    /// Borderless and see-through: no frame, title bar or shadow, nothing drawn where the app draws nothing, and still a
    /// window that takes the keyboard (AppKit's borderless ones don't), whose presses and keys reach the handler.
    /// </summary>
    private async Task Borderless(MacView view)
    {
        var app = new RecordingApp(_ => { });
        var shape = (MacView)_platform!.CreateView(new ViewOptions
        {
            Title = "Cis window tests (borderless)",
            Size = new Size(240, 140),
            Borderless = true,
            Transparent = true,
        }, app);
        try
        {
            MoveAside(view, shape);
            Msg.SendVoid(shape.Window, Sel.Get("orderFrontRegardless"));
            await FramesOrTime(2);

            // What the user may do stays in the mask (a borderless window resizes from its edges); the frame doesn't.
            var style = Msg.Send(shape.Window, Sel.Get("styleMask"));
            Check((style & (NS.WindowStyleTitled | NS.WindowStyleFullSizeContentView)) == 0, $"it has no frame: style {style:X}");
            Check(Msg.SendBool(shape.Window, Sel.Get("canBecomeKeyWindow")), "it can take the keyboard");
            Check(Msg.SendBool(shape.Window, Sel.Get("canBecomeMainWindow")), "it can be the main window");
            Check(!Msg.SendBool(shape.Window, Sel.Get("hasShadow")), "it has no shadow");
            Check(shape.IsTransparent, "the platform says it is see-through");
            Check(!Msg.SendBool(shape.Window, Sel.Get("isOpaque")), "AppKit doesn't take it for opaque");
            var background = Msg.Send(shape.Window, Sel.Get("backgroundColor"));
            Check(Msg.SendDouble(background, Sel.Get("alphaComponent")) == 0, "its background is clear");
            Check(!Msg.SendBool(shape.NativeView, Sel.Get("isOpaque")), "nor is its view opaque");
            var layer = Msg.Send(shape.NativeView, Sel.Get("layer"));
            Check(layer != 0 && !Msg.SendBool(layer, Sel.Get("isOpaque")), "nor the layer it draws into");
            Check(shape.TabCount <= 1 && Msg.Send(shape.Window, Sel.Get("tabbingMode")) == NS.WindowTabbingModeDisallowed, "it is never a tab");

            Check(!shape.TrySetMinimized(true) && !Msg.SendBool(shape.Window, Sel.Get("isMiniaturized")), "it isn't minimized: it has nowhere to come back from");
            Check(!shape.TrySetMaximized(true) && !Msg.SendBool(shape.Window, Sel.Get("isZoomed")), "nor zoomed");
            Check(!shape.TrySetFullScreen(true), "nor put in full screen");

            // A press and a key reach the handler, the press on content as a pointer.
            var number = Msg.Send(shape.Window, Sel.Get("windowNumber"));
            app.Calls.Clear();
            SendTo(shape, MouseAt(LeftMouseDown, 60, 60, number));
            SendTo(shape, MouseAt(LeftMouseUp, 60, 60, number));
            SendTo(shape, SyntheticEvents.Key(KeyDown, 0x00, 0, "a", "a", number));
            Check(app.Calls.Contains("pointer Down") && app.Calls.Contains("pointer Up"), $"the handler hears the press: {app.Describe()}");
            Check(app.Calls.Contains("key Down"), $"and the key: {app.Describe()}");

            await MovesFromAnywhere(shape, app, framed: false);
        }
        finally
        {
            shape.Dispose();
        }
    }

    /// <summary>No title bar: a frame (and its shadow) without the title or the window's buttons, the view filling it.</summary>
    private async Task NoTitleBar(MacView view)
    {
        var app = new RecordingApp(_ => { });
        var shape = (MacView)_platform!.CreateView(new ViewOptions
        {
            Title = "Cis window tests (no title bar)",
            Size = new Size(240, 140),
            TitleBar = TitleBarStyle.None,
        }, app);
        try
        {
            MoveAside(view, shape);
            Msg.SendVoid(shape.Window, Sel.Get("orderFrontRegardless"));
            await FramesOrTime(2);
            var style = Msg.Send(shape.Window, Sel.Get("styleMask"));
            Check((style & NS.WindowStyleFullSizeContentView) != 0, $"the view fills the window: style {style:X}");
            Check(Msg.SendBool(shape.Window, Sel.Get("titlebarAppearsTransparent")), "the title bar draws nothing");
            foreach (var kind in (ReadOnlySpan<nint>)[NS.WindowCloseButton, NS.WindowMiniaturizeButton, NS.WindowZoomButton])
            {
                var button = Msg.Send(shape.Window, Sel.Get("standardWindowButton:"), kind);
                Check(button == 0 || Msg.SendBool(button, Sel.Get("isHidden")), $"window button {kind} is hidden");
            }
            Check(Msg.SendBool(shape.Window, Sel.Get("hasShadow")), "it keeps its shadow");
            await MovesFromAnywhere(shape, app, framed: true);
            Check(shape.TrySetMinimized(true), "it can still be minimized: it has a frame");
            await WithinTime(s_windowAnimation, () => shape.Placement!.Value.IsMinimized);
            shape.TrySetMinimized(false);
            await WithinTime(s_windowAnimation, () => !shape.Placement!.Value.IsMinimized);
        }
        finally
        {
            shape.Dispose();
        }
    }

    /// <summary>
    /// Panels: a utility panel floats over the app's windows and hides while the app isn't active; a panel over other
    /// apps stays, on every desktop and beside full-screen apps, and its backdrop is the system's material, active.
    /// Neither is the main window.
    /// </summary>
    private async Task Panels(MacView view)
    {
        var utility = (MacView)_platform!.CreateView(new ViewOptions { Title = "Cis window tests (utility)", Size = new Size(200, 120), Kind = WindowKind.Utility }, new RecordingApp(_ => { }));
        var over = (MacView)_platform.CreateView(new ViewOptions
        {
            Title = "Cis window tests (over other apps)",
            Size = new Size(200, 120),
            Kind = WindowKind.NonActivating,
            Borderless = true,
            Backdrop = WindowBackdrop.Hud,
        }, new RecordingApp(_ => { }));
        try
        {
            MoveAside(view, utility);
            MoveAside(view, over);
            await FramesOrTime(2);

            var panel = ObjCRuntime.GetClass("NSPanel");
            Check(Msg.SendBool(utility.Window, Sel.Get("isKindOfClass:"), panel), "a utility window is a panel");
            var style = Msg.Send(utility.Window, Sel.Get("styleMask"));
            Check((style & NS.WindowStyleUtility) != 0 && (style & NS.WindowStyleTitled) != 0, $"with a utility frame: style {style:X}");
            Check(Msg.SendBool(utility.Window, Sel.Get("isFloatingPanel")), "it floats");
            Check(Msg.SendBool(utility.Window, Sel.Get("hidesOnDeactivate")), "it hides while the app isn't active");
            Check(Msg.SendBool(utility.Window, Sel.Get("canBecomeKeyWindow")), "it takes the keyboard");
            Check(!Msg.SendBool(utility.Window, Sel.Get("canBecomeMainWindow")), "it is never the main window");
            Check(!Msg.SendBool(utility.Window, Sel.Get("becomesKeyOnlyIfNeeded")), "clicking it gives it the keyboard");
            Check(utility.TrySetTopmost(false) && Msg.Send(utility.Window, Sel.Get("level")) == NS.FloatingWindowLevel, "it stays floating, not topmost");
            Check(!utility.TrySetFullScreen(true), "it isn't put in full screen");

            Check(Msg.SendBool(over.Window, Sel.Get("isKindOfClass:"), panel), "a window over other apps is a panel");
            style = Msg.Send(over.Window, Sel.Get("styleMask"));
            Check((style & NS.WindowStyleNonactivatingPanel) != 0 && (style & NS.WindowStyleTitled) == 0, $"one that doesn't activate the app, borderless: style {style:X}");
            Check(!Msg.SendBool(over.Window, Sel.Get("hidesOnDeactivate")), "it stays while the app isn't active");
            var behavior = Msg.Send(over.Window, Sel.Get("collectionBehavior"));
            Check((behavior & NS.WindowCollectionCanJoinAllSpaces) != 0 && (behavior & NS.WindowCollectionFullScreenAuxiliary) != 0,
                $"on every desktop and beside full-screen apps: behavior {behavior:X}");
            Check(Msg.SendBool(over.Window, Sel.Get("canBecomeKeyWindow")), "it takes the keyboard, borderless as it is");
            Check(!Msg.SendBool(over.Window, Sel.Get("canBecomeMainWindow")), "it is never the main window");
            Check(over.Backdrop == WindowBackdrop.Hud, "the platform says it shows the backdrop");

            var effect = over.EffectView;
            Check(effect != 0 && Msg.Send(over.Window, Sel.Get("contentView")) == effect, "the backdrop is the window's content");
            Check(Msg.SendBool(effect, Sel.Get("isKindOfClass:"), ObjCRuntime.GetClass("NSVisualEffectView")), "a visual effect view");
            Check(Msg.Send(effect, Sel.Get("material")) == NS.VisualEffectMaterialHudWindow, $"of the HUD material: {Msg.Send(effect, Sel.Get("material"))}");
            Check(Msg.Send(effect, Sel.Get("blendingMode")) == NS.VisualEffectBlendingBehindWindow, "blending what's behind the window");
            Check(Msg.Send(effect, Sel.Get("state")) == NS.VisualEffectStateActive, "active though the app isn't");
            Check(Msg.Send(over.NativeView, Sel.Get("superview")) == effect, "the view is drawn on it");
            Check(!Msg.SendBool(over.Window, Sel.Get("isOpaque")), "the window isn't opaque");

            // Shown, it doesn't bring the app forward: whatever was active stays so.
            var wasActive = Msg.SendBool(App, Sel.Get("isActive"));
            Check(over.TryActivate(), "the window over other apps is activated");
            Check(Msg.SendBool(over.Window, Sel.Get("isVisible")), "it is on screen");
            Check(Msg.SendBool(App, Sel.Get("isActive")) == wasActive, "the app's activation is as it was");
        }
        finally
        {
            utility.Dispose();
            over.Dispose();
        }
    }

    /// <summary>
    /// A window owned by another: a child window of the owner's, moving with it, hidden and shown with it, and closed
    /// before it.
    /// </summary>
    private async Task Owned(MacView view)
    {
        var ownerApp = new RecordingApp(_ => { });
        var ownedApp = new RecordingApp(_ => { });
        var owner = (MacView)_platform!.CreateView(new ViewOptions { Title = "Cis window tests (owner)", Size = new Size(260, 180) }, ownerApp);
        MacView? owned = null;
        try
        {
            MoveAside(view, owner);
            Msg.SendVoid(owner.Window, Sel.Get("orderFrontRegardless"));
            owned = (MacView)_platform.CreateView(new ViewOptions
            {
                Title = "Cis window tests (owned)",
                Size = new Size(160, 100),
                Kind = WindowKind.Utility,
                Owner = owner,
            }, ownedApp);
            await FramesOrTime(2);

            Check(Msg.Send(owned.Window, Sel.Get("parentWindow")) == owner.Window, "the owned window is a child of the owner's");
            var children = Msg.Send(owner.Window, Sel.Get("childWindows"));
            Check(children != 0 && Msg.SendBool(children, Sel.Get("containsObject:"), owned.Window), "the owner lists it");

            // Moved with the owner.
            var before = owned.Placement!.Value.Bounds;
            var at = owner.Placement!.Value.Bounds;
            Check(owner.TryMove(new Point(at.X, at.Y + 30)), "the owner is moved");
            var after = owned.Placement!.Value.Bounds;
            Check(after.X == before.X && after.Y == before.Y + 30, $"the owned window moves with it: {after}, was {before}");

            // Hidden and shown with the owner.
            Check(owner.TrySetHidden(true), "the owner is hidden");
            Check(!Msg.SendBool(owned.Window, Sel.Get("isVisible")) && owned.IsHiddenWithOwner && !owned.IsHidden, "the owned window goes with it, not hidden itself");
            Check(owner.TrySetHidden(false), "the owner is shown");
            Check(Msg.SendBool(owned.Window, Sel.Get("isVisible")) && !owned.IsHiddenWithOwner, "the owned window comes back with it");
            Check(Msg.Send(owned.Window, Sel.Get("parentWindow")) == owner.Window, "still its child");

            // Minimized with the owner.
            if (owner.TrySetMinimized(true) && await WithinTime(s_windowAnimation, () => owner.Placement!.Value.IsMinimized))
            {
                Check(!Msg.SendBool(owned.Window, Sel.Get("isVisible")), "the owned window goes with the owner into the Dock");
                owner.TrySetMinimized(false);
                Check(await WithinTime(s_windowAnimation, () => Msg.SendBool(owned.Window, Sel.Get("isVisible"))), "and comes back with it");
            }
            else
            {
                _notChecked.Add($"window shapes: the owner wasn't minimized within {s_windowAnimation.TotalSeconds:F0} s");
            }

            // Closed before the owner.
            ownerApp.Calls.Clear();
            ownedApp.Calls.Clear();
            owner.Dispose();
            var closed = false;
            try
            {
                owned.TryActivate();
            }
            catch (ObjectDisposedException)
            {
                closed = true;
            }
            Check(closed, "closing the owner closes the owned window");
            Check(ownedApp.Calls.Contains("closed") && ownerApp.Calls.Contains("closed"), $"both are told: {ownedApp.Describe()}; {ownerApp.Describe()}");
        }
        finally
        {
            owned?.Dispose();
            owner.Dispose();
        }
    }

    /// <summary>
    /// A window without a title bar of the system's moves where its handler says, anywhere in it: a press there doesn't
    /// reach the handler (going down or up) and, the pointer not moving, moves nothing. A double-click there does what
    /// one on a title bar does (as the system's setting says) to a window with the system's frame, and nothing to one
    /// without, which can't be zoomed or minimized.
    /// </summary>
    private async Task MovesFromAnywhere(MacView shape, RecordingApp app, bool framed)
    {
        var number = Msg.Send(shape.Window, Sel.Get("windowNumber"));
        var height = Msg.SendRect(shape.Window, Sel.Get("frame")).Height;
        var origin = Msg.SendRect(shape.Window, Sel.Get("frame")).Origin;
        app.IsTitleBar = p => p.Y < 30;
        try
        {
            app.Calls.Clear();
            using (AutoreleasePool.Push())
            {
                // The release queued first, for the drag AppKit follows from the press to find.
                Msg.SendVoid(App, Sel.Get("postEvent:atStart:"), MouseAt(LeftMouseUp, 100, height - 10, number), false);
                Msg.SendVoid(shape.Window, Sel.Get("sendEvent:"), MouseAt(LeftMouseDown, 100, height - 10, number));
            }
            await FramesOrTime(3);
            Check(app.Count("pointer Down") == 0 && app.Count("pointer Up") == 0, $"a press where it moves reached the handler neither going down nor up: {app.Describe()}");
            var moved = Msg.SendRect(shape.Window, Sel.Get("frame")).Origin;
            Check((moved.X, moved.Y) == (origin.X, origin.Y), $"without the pointer moving, the window stays put: ({origin.X}, {origin.Y}) to ({moved.X}, {moved.Y})");

            using (AutoreleasePool.Push())
            {
                Msg.SendVoid(shape.Window, Sel.Get("sendEvent:"), SyntheticEvents.Mouse(LeftMouseDown, new CGPoint(100, height - 10), 0, number, 2, 1));
                Msg.SendVoid(shape.Window, Sel.Get("sendEvent:"), SyntheticEvents.Mouse(LeftMouseUp, new CGPoint(100, height - 10), 0, number, 2, 0));
            }
            await FramesOrTime(3);
            var zoomed = Msg.SendBool(shape.Window, Sel.Get("isZoomed"));
            if (framed)
            {
                var defaults = Msg.Send(ObjCRuntime.GetClass("NSUserDefaults"), Sel.Get("standardUserDefaults"));
                var setting = NSString.ToManaged(Msg.Send(defaults, Sel.Get("stringForKey:"), NSString.Create("AppleActionOnDoubleClick")));
                var minimized = await WithinTime(s_windowAnimation, () => Msg.SendBool(shape.Window, Sel.Get("isMiniaturized")) || setting != "Minimize");
                Check(setting switch { "None" => !zoomed, "Minimize" => minimized, _ => zoomed },
                    $"a double-click where it moves does what the system's setting ({setting ?? "unset"}) says a title bar's does");
                if (zoomed) shape.TrySetMaximized(false);
                if (Msg.SendBool(shape.Window, Sel.Get("isMiniaturized")))
                {
                    shape.TrySetMinimized(false);
                    await WithinTime(s_windowAnimation, () => !Msg.SendBool(shape.Window, Sel.Get("isMiniaturized")));
                }
            }
            else
            {
                Check(!zoomed && !Msg.SendBool(shape.Window, Sel.Get("isMiniaturized")), "a double-click where it moves neither zooms nor minimizes it");
            }
            Check(app.Count("pointer Down") == 0, $"nor does it reach the handler: {app.Describe()}");

            // Below where it moves, presses are the handler's.
            using (AutoreleasePool.Push())
            {
                Msg.SendVoid(shape.Window, Sel.Get("sendEvent:"), MouseAt(LeftMouseDown, 100, height - 60, number));
                Msg.SendVoid(shape.Window, Sel.Get("sendEvent:"), MouseAt(LeftMouseUp, 100, height - 60, number));
            }
            Check(app.Count("pointer Down") == 1 && app.Count("pointer Up") == 1, $"a press elsewhere arrived: {app.Describe()}");
        }
        finally
        {
            app.IsTitleBar = _ => false;
        }
    }

    private static void SendTo(MacView view, nint e)
    {
        using var pool = AutoreleasePool.Push();
        Msg.SendVoid(view.Window, Sel.Get("sendEvent:"), e);
    }
}
