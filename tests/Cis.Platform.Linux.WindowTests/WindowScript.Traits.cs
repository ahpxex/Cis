namespace Cis.Platform.Linux.WindowTests;

internal sealed partial class WindowScript
{
    /// <summary>
    /// What an app asks of a window beyond its size and place: what Wayland gives no client is refused; the opacity goes
    /// by whether the compositor has alpha modifiers; sized by the compositor, the window keeps its ratio; and in kiosk
    /// mode it goes back into full screen as the compositor takes it out.
    /// </summary>
    private async Task WindowTraits(LinuxView view)
    {
        Step("window traits");
        Check(!view.TrySetContentProtected(true), "Wayland gives an app no way out of captures");
        Check(!view.TrySetOnAllDesktops(true), "nor onto every desktop");
        Check(!view.TrySetListed(false), "nor out of the desktop's lists");
        Check(!view.TrySetWindowButtons(false), "nor the compositor's buttons");
        var fades = ((LinuxPlatform)_platform!).Wayland.AlphaModifier != 0;
        Check(view.TrySetOpacity(0.5f) == fades, $"the window's opacity is taken where the compositor has alpha modifiers: {(fades ? "it has" : "it hasn't")}");
        await Frames(2);
        Check(view.TrySetOpacity(1) == fades, "and so is being opaque again");
        await Frames(2);

        if (Environment.GetEnvironmentVariable("SWAYSOCK") is null)
        {
            NotChecked("a window's ratio and kiosk mode against the compositor's: no SWAYSOCK to ask sway");
            return;
        }

        Step("a ratio kept");
        var before = view.Metrics.Size;
        Check(view.TrySetAspectRatio(2), "the window takes a ratio");
        // Sway's sizes are the window's with its borders and title: what is left of them for the content is offered.
        _ = await RunTool("swaymsg", $"[title=\"{Title}\"] resize set width 500 height 400");
        await Until(() => view.Metrics.Size.Width > before.Width);
        var kept = view.Metrics.Size;
        Check(kept.Width > before.Width && kept.Width == 2 * kept.Height, $"offered something near 500×400, it takes what of it is twice as wide as high: {kept}");
        Check(view.TrySetAspectRatio(null), "it gives the ratio up");
        _ = await RunTool("swaymsg", $"[title=\"{Title}\"] resize set width 480 height 400");
        await Until(() => view.Metrics.Size.Width < kept.Width);
        Check(view.Metrics.Size.Height > kept.Height, $"and is sized as offered: {view.Metrics.Size}");
        Check(view.TryResize(before), "the window goes back to its size");
        await Frames(2);

        Step("sizes that cross");
        // The compositor gives the window a size and the window takes another at once, before or after the first came,
        // and before its answer to the frame of it: one of the two sizes stays, and the window comes to rest.
        for (var i = 0; i < 12; i++)
        {
            _ = await RunTool("swaymsg", $"[title=\"{Title}\"] resize set width {460 + (4 * i)} height 400");
            if (i % 2 == 1) await Until(() => view.Metrics.Size != before);
            Check(view.TryResize(before), "the window takes its own size as the compositor's comes");
            // Sized about its middle and then from its corner, it would wander out of the output, where it gets no frames.
            _ = await RunTool("swaymsg", $"[title=\"{Title}\"] move position center");
        }
        await Task.Delay(500);
        var (size, drawn) = (view.Metrics.Size, _frames);
        await Task.Delay(300);
        Check(view.Metrics.Size == size && _frames - drawn <= 1, $"and rests at one: {size}, then {view.Metrics.Size}, {_frames - drawn} frames later");
        Check(view.TryResize(before), "sized once more, it keeps its size");
        await Task.Delay(300);
        Check(view.Metrics.Size == before, $"with nothing left to answer: {view.Metrics.Size}");

        Step("kiosk mode");
        Check(view.TrySetKiosk(true), "the window goes into kiosk mode");
        await Until(() => view.Placement is { IsFullScreen: true });
        Check(view.Placement is { IsFullScreen: true }, $"in full screen: {view.Placement}");
        _placements.Clear();
        _ = await RunTool("swaymsg", $"[title=\"{Title}\"] fullscreen disable");
        await Until(() => _placements is [.., { IsFullScreen: true }]);
        Check(view.Placement is { IsFullScreen: true }, $"taken out by the compositor, it goes back in: {string.Join(", ", _placements)}");
        Check(!view.TrySetFullScreen(false), "the app's full screen doesn't leave it");
        Check(view.TrySetKiosk(false), "the window leaves kiosk mode");
        await Until(() => view.Placement is { IsFullScreen: false } && view.Metrics.Size == before);
        Check(view.Placement is { IsFullScreen: false } && view.Metrics.Size == before, $"and is as it was: {view.Placement}, {view.Metrics.Size}");
    }
}
