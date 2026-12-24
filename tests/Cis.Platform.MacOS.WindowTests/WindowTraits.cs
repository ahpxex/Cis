using Cis.Interop.ObjC;

namespace Cis.Platform.MacOS.WindowTests;

internal sealed partial class WindowScript
{
    private static readonly nint[] s_buttonKinds = [NS.WindowCloseButton, NS.WindowMiniaturizeButton, NS.WindowZoomButton];

    /// <summary>
    /// What an app asks of a window beyond its size and place, as AppKit has it: its opacity, whether captures have it,
    /// its content's ratio, whether it is on every desktop and listed, and its buttons, hidden, moved and back where
    /// AppKit had them. Kiosk mode and the pointer's lock take the whole screen and the user's pointer, so they are
    /// checked by hand.
    /// </summary>
    private async Task WindowTraits(MacView view)
    {
        Step("window traits");
        _coveredOnPurpose = true;
        try
        {
            await Traits(view);
        }
        finally
        {
            _coveredOnPurpose = false;
        }
    }

    private async Task Traits(MacView view)
    {
        var window = (MacView)_platform!.CreateView(
            new ViewOptions { Title = "Cis window tests (traits)", Size = new Size(320, 200), TitleBar = TitleBarStyle.Overlay }, new RecordingApp(_ => { }));
        try
        {
            MoveAside(view, window);
            await FramesOrTime(2);

            Check(window.TrySetOpacity(0.5f) && Msg.SendDouble(window.Window, Sel.Get("alphaValue")) == 0.5, "the window is drawn at half opacity");
            Check(window.TrySetOpacity(1) && Msg.SendDouble(window.Window, Sel.Get("alphaValue")) == 1, "and opaque again");

            Check(window.TrySetContentProtected(true) && Msg.Send(window.Window, Sel.Get("sharingType")) == NS.WindowSharingNone, "captures don't have it");
            Check(window.TrySetContentProtected(false) && Msg.Send(window.Window, Sel.Get("sharingType")) == NS.WindowSharingReadOnly, "and have it again");

            Check(window.TrySetAspectRatio(1.5f), "its content keeps a ratio");
            var ratio = Msg.SendSize(window.Window, Sel.Get("contentAspectRatio"));
            Check(ratio.Height > 0 && Math.Abs((ratio.Width / ratio.Height) - 1.5) < 1e-6, $"which AppKit has: {ratio.Width}×{ratio.Height}");
            Check(!window.TrySetAspectRatio(1.5f, new Size(0, 20)), "AppKit keeps the ratio of the whole content only, and the view says so");
            Check(window.TrySetAspectRatio(null), "and gives it up");
            ratio = Msg.SendSize(window.Window, Sel.Get("contentAspectRatio"));
            Check(ratio.Width == 0 && ratio.Height == 0, $"AppKit too: {ratio.Width}×{ratio.Height}");

            Check(window.TrySetOnAllDesktops(true) && Behavior(window, NS.WindowCollectionCanJoinAllSpaces), "it is on every desktop");
            Check(window.TrySetListed(false) && Behavior(window, NS.WindowCollectionTransient | NS.WindowCollectionIgnoresCycle | NS.WindowCollectionCanJoinAllSpaces)
                && !Behavior(window, NS.WindowCollectionManaged), $"not listed, Mission Control and the cycle leave it out: {Behavior(window):X}");
            Check(Msg.SendBool(window.Window, Sel.Get("isExcludedFromWindowsMenu")), "and so does the Window menu");
            Check(window.TrySetOnAllDesktops(false) && window.TrySetListed(true), "it is put back");
            Check(Behavior(window, NS.WindowCollectionManaged | NS.WindowCollectionParticipatesInCycle) && !Behavior(window, NS.WindowCollectionCanJoinAllSpaces)
                && !Msg.SendBool(window.Window, Sel.Get("isExcludedFromWindowsMenu")), $"as it was: {Behavior(window):X}");

            await TraitButtons(window);
        }
        finally
        {
            window.Dispose();
        }
        await FramesOrTime(2);
    }

    private static nint Behavior(MacView view) => Msg.Send(view.Window, Sel.Get("collectionBehavior"));

    private static bool Behavior(MacView view, nint all) => (Behavior(view) & all) == all;

    private async Task TraitButtons(MacView window)
    {
        var before = ButtonPlaces(window);
        Check(before.All(b => b.Width > 0), $"the window has its buttons: {string.Join(", ", before)}");
        Check(window.TrySetWindowButtons(false), "the buttons are hidden");
        Check(ButtonsHidden(window), "all of them");
        Check(window.TrySetWindowButtons(true) && !ButtonsHidden(window), "and shown again");

        Check(window.TrySetWindowButtons(true, new Point(20, 18)), "the buttons are moved");
        CheckMoved("where they were asked to be");
        Check(window.Metrics.SafeArea.Top >= 18 + before[0].Height, $"the title bar's strip is as high as takes them: {window.Metrics.SafeArea}");
        // AppKit lays its title bar out anew as the window changes size or appearance.
        Check(window.TryResize(new Size(420, 260)), "the window changes size");
        await FramesOrTime(2);
        CheckMoved("after the window changed size");
        window.SetAppearance(ColorScheme.Dark);
        await FramesOrTime(2);
        CheckMoved("after its appearance changed");
        window.SetAppearance(null);
        Check(window.TryResize(new Size(320, 200)), "the window is given back its size");
        await FramesOrTime(2);

        Check(window.TrySetWindowButtons(true), "the buttons are the system's to place again");
        var after = ButtonPlaces(window);
        Check(after.SequenceEqual(before), $"back where AppKit had them: {string.Join(", ", after)}, were {string.Join(", ", before)}");

        void CheckMoved(string when)
        {
            var now = ButtonPlaces(window);
            Check(Math.Abs(now[0].X - 20) < 0.6 && Math.Abs(now[0].Y - 18) < 0.6, $"the first button is at 20,18 {when}: {now[0]}");
            Check(Math.Abs(now[1].X - now[0].X - (before[1].X - before[0].X)) < 0.6 && Math.Abs(now[2].X - now[0].X - (before[2].X - before[0].X)) < 0.6
                && now[1].Y == now[0].Y, $"the others beside it as they were: {string.Join(", ", now)}");
        }
    }

    private static bool ButtonsHidden(MacView window) =>
        s_buttonKinds.All(kind => Msg.SendBool(Msg.Send(window.Window, Sel.Get("standardWindowButton:"), kind), Sel.Get("isHidden")));

    /// <summary>Where the window's buttons are, from the window's top-left corner.</summary>
    private static Rect[] ButtonPlaces(MacView window)
    {
        var height = Msg.SendRect(window.Window, Sel.Get("frame")).Height;
        return [.. s_buttonKinds.Select(kind =>
        {
            var button = Msg.Send(window.Window, Sel.Get("standardWindowButton:"), kind);
            var frame = Msg.SendRect(button, Sel.Get("frame"));
            var origin = Msg.SendPoint(Msg.Send(button, Sel.Get("superview")), Sel.Get("convertPoint:toView:"), frame.Origin, 0);
            return new Rect((float)origin.X, (float)(height - origin.Y - frame.Height), (float)frame.Width, (float)frame.Height);
        })];
    }
}
