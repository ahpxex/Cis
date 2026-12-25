using Cis.Interop.ObjC;

namespace Cis.Platform.MacOS.WindowTests;

internal sealed partial class WindowScript
{
    /// <summary>
    /// What the system says of itself, as AppKit and IOKit have it: the screens and the one the window is on, the
    /// pointer, the user's colors, power; keeping the computer awake (the assertion the power manager lists, gone once
    /// released). Hiding the app and the activation policy are <see cref="HidingTheApp"/>'s, late in the script.
    /// </summary>
    private async Task SystemState(MacView view)
    {
        Step("system state");
        var platform = _platform!;
        var screens = platform.Screens;
        Check(screens.Count > 0 && screens[0].IsMain && screens.Skip(1).All(s => !s.IsMain), $"the main screen comes first, and only it is main: {string.Join("; ", screens)}");
        Check(screens.Count > 0 && screens[0].Bounds.Position == Point.Zero, $"desktop coordinates start at the main screen's top-left: {(screens.Count > 0 ? screens[0] : null)}");
        Check(screens.Select(s => s.Id).Distinct().Count() == screens.Count, "each screen has its own id");
        foreach (var screen in screens)
        {
            Check(screen.Scale >= 1 && screen.Name.Length > 0 && screen.Bounds.Contains(screen.WorkArea), $"a screen has a name, a scale and a work area within it: {screen}");
        }
        Check(screens.Count > 0 && screens[0].WorkArea.Y > screens[0].Bounds.Y, $"the main screen's work area is below the menu bar: {(screens.Count > 0 ? screens[0] : null)}");
        Check(ReferenceEquals(platform.Screens, screens), "the screens are read once until they change");
        Check(view.Screen is { } on && screens.Contains(on), $"the window is on one of them: {view.Screen}");
        Check(platform.PointerPosition is not null, "the pointer is somewhere on the desktop");

        foreach (var scheme in (ReadOnlySpan<ColorScheme>)[ColorScheme.Light, ColorScheme.Dark])
        {
            var colors = platform.GetSystemColors(scheme);
            Check(colors is { Accent.A: 1, TextSelection.A: 1 }, $"the user's {scheme} colors are opaque: {colors}");
        }
        var light = platform.GetSystemColors(ColorScheme.Light);
        var dark = platform.GetSystemColors(ColorScheme.Dark);
        // macOS gives text selection a lighter highlight in the light appearance than in the dark one.
        Check(light is { } l && dark is { } d && l.TextSelection.RelativeLuminance > d.TextSelection.RelativeLuminance,
            $"the highlight is resolved in each appearance: {light} / {dark}");

        var power = platform.Power;
        Check(power.Source != PowerSource.Unknown && power.BatteryLevel is null or (>= 0 and <= 1), $"what powers the computer is known: {power}");

        // Keeping awake: the power manager lists the assertion by its name until released.
        var reason = $"Cis window tests {Environment.ProcessId}";
        var awake = platform.PreventSleep(SleepPrevention.System, reason);
        var screensOn = platform.PreventSleep(SleepPrevention.Display, reason + " (display)");
        Check(awake is not null && screensOn is not null, "the power manager takes the assertions");
        var held = MacPower.AssertionsOfThisProcess();
        Check(held.Contains(reason) && held.Contains(reason + " (display)"), $"it lists them: {string.Join(", ", held)}");
        awake?.Dispose();
        awake?.Dispose();
        screensOn?.Dispose();
        held = MacPower.AssertionsOfThisProcess();
        Check(!held.Contains(reason) && !held.Contains(reason + " (display)"), $"released, they are gone: {string.Join(", ", held)}");

        // What AppKit announces in the app's own notification centers, told to the application as it comes. (The lock
        // is announced system-wide, and isn't posted here; nor are real sleep, power or activation: see the roadmap.)
        _systemEvents.Clear();
        var before = platform.Screens;
        PostWorkspaceNotification("NSWorkspaceWillSleepNotification");
        PostWorkspaceNotification("NSWorkspaceDidWakeNotification");
        PostAppNotification("NSSystemColorsDidChangeNotification", 0);
        PostAppNotification("NSApplicationDidChangeScreenParametersNotification", Msg.Send(ObjCRuntime.GetClass("NSApplication"), Sel.Get("sharedApplication")));
        Check(_systemEvents.SequenceEqual([SystemEvent.WillSleep, SystemEvent.Woke, SystemEvent.ColorsChanged, SystemEvent.ScreensChanged]),
            $"sleep, wake, the colors and the screens changing are told: {string.Join(", ", _systemEvents)}");
        Check(!ReferenceEquals(platform.Screens, before) && platform.Screens.SequenceEqual(before), "told the screens changed, they are read again");

        // How the Mac and its user are doing. Low Power Mode and the heat can't be changed from here: that they are read
        // again as Foundation announces them, on a queue of its own, is seen by nothing being told of no change.
        Check(platform.ThermalState != ThermalState.Unknown, $"the thermal state is known: {platform.ThermalState}");
        Check(platform.IdleTime is { } idle && idle >= TimeSpan.Zero, $"how long since the last input is known: {platform.IdleTime}");
        Check(platform.PreferredLanguages is { Count: > 0 } languages && languages.All(language => language.Length >= 2), $"the user's languages are known: {string.Join(", ", platform.PreferredLanguages)}");
        Check(System.IO.Path.IsPathFullyQualified(platform.Folders.Data), $"the app's folders are known: {platform.Folders}");
        _systemEvents.Clear();
        await Task.Run(static () =>
        {
            PostProcessNotification("NSProcessInfoThermalStateDidChangeNotification");
            PostProcessNotification("NSProcessInfoPowerStateDidChangeNotification");
        });
        await Frames(2);
        Check(_systemEvents.Count == 0, $"no change of either is told: {string.Join(", ", _systemEvents)}");
        PostWorkspaceNotification("NSWorkspaceWillPowerOffNotification");
        Check(_systemEvents.SequenceEqual([SystemEvent.SessionEnding]), $"the user logging out or shutting down is told: {string.Join(", ", _systemEvents)}");
    }

    private static void PostProcessNotification(string name) =>
        Msg.SendVoid(Msg.Send(ObjCRuntime.GetClass("NSNotificationCenter"), Sel.Get("defaultCenter")), Sel.Get("postNotificationName:object:"),
            Frameworks.ReadPointerConstant(Frameworks.FoundationHandle, name), Msg.Send(ObjCRuntime.GetClass("NSProcessInfo"), Sel.Get("processInfo")));

    private static void PostAppNotification(string name, nint sender) =>
        Msg.SendVoid(Msg.Send(ObjCRuntime.GetClass("NSNotificationCenter"), Sel.Get("defaultCenter")), Sel.Get("postNotificationName:object:"),
            Frameworks.ReadPointerConstant(Frameworks.AppKitHandle, name), sender);

    /// <summary>
    /// The app in front as the script started: the terminal it was started from, as a rule. Hiding the app while it is
    /// the active one makes macOS bring forward another, whichever it picks; activation goes back to this one instead, so
    /// the user's desktop is left as it was.
    /// </summary>
    private readonly int _frontBefore = FrontmostProcess();

    private static int FrontmostProcess()
    {
        Frameworks.EnsureAppKitLoaded();
        using var pool = AutoreleasePool.Push();
        var front = Msg.Send(Msg.Send(ObjCRuntime.GetClass("NSWorkspace"), Sel.Get("sharedWorkspace")), Sel.Get("frontmostApplication"));
        return front == 0 ? 0 : (int)Msg.Send(front, Sel.Get("processIdentifier"));
    }

    /// <summary>Hands activation back to the app in front as the script started, if this one has it, and waits until it went.</summary>
    private async Task HandActivationBack()
    {
        var platform = _platform!;
        if (!platform.IsActive || _frontBefore <= 0 || _frontBefore == Environment.ProcessId) return;
        MacPlatform.ActivateProcess(_frontBefore);
        await WithoutFrames(s_windowAnimation, () => !platform.IsActive);
    }

    /// <summary>
    /// The app hidden (as Command-H hides it) and shown again: told to the application, its window on no screen
    /// meanwhile; and the app leaving the Dock and coming back. Late in the script, because after either the app is no
    /// longer active and its window may be behind the active app's (macOS doesn't let it take activation back from the
    /// terminal it was started from), and the steps that check the keyboard and the view's visibility need both.
    /// </summary>
    private async Task HidingTheApp(MacView view)
    {
        Step("hiding the app");
        var platform = _platform!;
        await HandActivationBack();
        if (platform.IsActive)
        {
            NotChecked("hiding the app: it is the active one and couldn't hand activation back, and hidden it would bring forward whichever app macOS picks");
            return;
        }
        _systemEvents.Clear();
        Check(platform.TryHide(true), "the app is asked to hide");
        // Waited for by the clock: a hidden window draws no frames.
        Check(await WithoutFrames(s_windowAnimation, () => _systemEvents.Contains(SystemEvent.Hidden)), $"hiding is told: {string.Join(", ", _systemEvents)}");
        Check(_systemEvents.IndexOf(SystemEvent.Deactivated) is -1 or > 0, $"hidden is told first, as Headless has it: {string.Join(", ", _systemEvents)}");
        Check(platform.IsHidden, "AppKit has it hidden");
        Check(view.Screen is null, $"a hidden app's window is on no screen: {view.Screen}");
        Check(platform.TryHide(false), "the app is asked to show again");
        Check(await WithoutFrames(s_windowAnimation, () => _systemEvents.Contains(SystemEvent.Unhidden)), $"showing again is told: {string.Join(", ", _systemEvents)}");
        Check(!platform.IsHidden && view.Screen is not null, $"shown, its window is on a screen again: {view.Screen}");
        Check(!platform.IsActive, "shown again, the app isn't made active as well");
        await ShowAgain(view);

        // Asked to activate while hidden, it is shown first; whether it then becomes active is macOS's to decide.
        Check(platform.TryHide(true) && await WithoutFrames(s_windowAnimation, () => platform.IsHidden), "the app hides again");
        _systemEvents.Clear();
        Check(platform.TryActivate(), "the hidden app asks to become active");
        Check(await WithoutFrames(s_windowAnimation, () => _systemEvents.Contains(SystemEvent.Unhidden)), $"asking to activate shows a hidden app: {string.Join(", ", _systemEvents)}");
        if (await WithoutFrames(TimeSpan.FromSeconds(1), () => _systemEvents.Contains(SystemEvent.Activated)))
        {
            Check(platform.IsActive, "told it is active, it is");
            await HandActivationBack();
        }
        else
        {
            NotChecked("the app becoming active when it asks: macOS kept the app in front (from macOS 14 it decides)");
        }
        await ShowAgain(view);

        Step("activation policy");
        // An app of the menu bar's right, and back to an ordinary one.
        Check(platform.ActivationPolicy == ActivationPolicy.Regular, "a run starts as an ordinary app");
        Check(platform.TrySetActivationPolicy(ActivationPolicy.Accessory) && platform.ActivationPolicy == ActivationPolicy.Accessory, "it can leave the Dock");
        Check(platform.TrySetActivationPolicy(ActivationPolicy.Regular) && platform.ActivationPolicy == ActivationPolicy.Regular, "and come back");
        await ShowAgain(view);
    }

    /// <summary>
    /// Puts the script's window back in front, as it was: shown again without being activated, or after the app came
    /// back to the Dock, it is behind the active app's.
    /// </summary>
    private async Task ShowAgain(MacView view)
    {
        var shown = await WithoutFrames(s_windowAnimation, () =>
        {
            if (_hidden) Msg.SendVoid(view.Window, Sel.Get("orderFrontRegardless"));
            return !_hidden;
        });
        Check(shown, "the window is seen again");
        await Frames(2);
    }

    /// <summary>
    /// Whether <paramref name="done"/> came true within <paramref name="limit"/>, asked every 50 ms on the UI thread:
    /// waiting by the clock, for while the script's window is hidden and draws no frames.
    /// </summary>
    private static async Task<bool> WithoutFrames(TimeSpan limit, Func<bool> done)
    {
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        while (System.Diagnostics.Stopwatch.GetElapsedTime(started) < limit)
        {
            if (done()) return true;
            await Task.Delay(50);
        }
        return done();
    }
}
