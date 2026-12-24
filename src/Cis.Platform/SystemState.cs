namespace Cis.Platform;

/// <summary>A display the system shows the desktop on (<see cref="IPlatform.Screens"/>).</summary>
/// <param name="Id">
/// What names the screen for as long as it is connected (on macOS, its display id), to tell screens apart in two reads of
/// <see cref="IPlatform.Screens"/>.
/// </param>
/// <param name="Name">The screen's name as the system shows it to the user ("Built-in Retina Display").</param>
/// <param name="Bounds">
/// The screen on the desktop, in logical units: from the top-left corner of the main screen, y down, as
/// <see cref="WindowPlacement.Bounds"/> are.
/// </param>
/// <param name="WorkArea">
/// The part of <paramref name="Bounds"/> windows are put in: the screen less what the system keeps there (on macOS, the
/// menu bar and the Dock).
/// </param>
/// <param name="Scale">Device pixels per logical unit.</param>
/// <param name="RefreshRate">How many times a second the screen shows a new frame at most; 0 when the system doesn't say.</param>
/// <param name="IsMain">Whether it is the main screen, the one desktop coordinates start from (on macOS, with the menu bar).</param>
public sealed record Screen(string Id, string Name, Rect Bounds, Rect WorkArea, float Scale, double RefreshRate, bool IsMain);

/// <summary>Something the system tells the app (<see cref="IApplication.OnSystemEvent"/>); what it is now is read from <see cref="IPlatform"/>.</summary>
public enum SystemEvent : byte
{
    /// <summary>Screens were connected, disconnected, rearranged or set to another resolution: <see cref="IPlatform.Screens"/> changed.</summary>
    ScreensChanged,

    /// <summary>The user chose another accent or highlight color: <see cref="IPlatform.GetSystemColors"/> changed.</summary>
    ColorsChanged,

    /// <summary>The app became the active one, in front (<see cref="IPlatform.IsActive"/>).</summary>
    Activated,

    /// <summary>The app is no longer the active one: the user went to another.</summary>
    Deactivated,

    /// <summary>The app hid itself, or the user hid it (on macOS, Command-H): its windows are off screen.</summary>
    Hidden,

    /// <summary>The app's hidden windows are shown again.</summary>
    Unhidden,

    /// <summary>
    /// The user asked for the running app again (on macOS, clicked its Dock icon or opened it again in the Finder): an app
    /// without a window open shows one. The platform brings back what it can itself (a minimized window).
    /// </summary>
    Reopened,

    /// <summary>The computer is about to sleep: finish what can't wait, quickly (the system gives the app a few seconds).</summary>
    WillSleep,

    /// <summary>The computer woke from sleep: what ran by the clock may be behind, and connections may have dropped.</summary>
    Woke,

    /// <summary>The screens went to sleep (the computer may stay awake): nothing is seen until they wake.</summary>
    ScreensSlept,

    /// <summary>The screens woke.</summary>
    ScreensWoke,

    /// <summary>The user's session was locked, or switched away from: the user isn't at the app (<see cref="IPlatform.IsSessionLocked"/>).</summary>
    SessionLocked,

    /// <summary>The user's session was unlocked, or switched back to.</summary>
    SessionUnlocked,

    /// <summary>What powers the computer changed, or its battery's charge: <see cref="IPlatform.Power"/> changed.</summary>
    PowerChanged,

    /// <summary>
    /// The user changed how input behaves (the caret's blink, the drag threshold, a delay, the key repeat, the
    /// underlining of access keys): <see cref="IPlatform.InputSettings"/> changed.
    /// </summary>
    InputSettingsChanged,

    /// <summary>
    /// Whether the user can be asked to authenticate, or the biometry they can authenticate with, changed:
    /// <see cref="IUserAuthentication.CanAuthenticate"/> or <see cref="IUserAuthentication.Biometry"/> of
    /// <see cref="IPlatform.UserAuthentication"/> (the user set up a password or a fingerprint, the system read what it
    /// hadn't by the launch).
    /// </summary>
    UserAuthenticationChanged,

    /// <summary>The computer grew hotter or cooled down: <see cref="IPlatform.ThermalState"/> changed.</summary>
    ThermalStateChanged,

    /// <summary>The user, or a low battery, turned the system's saving of power on or off: <see cref="IPlatform.IsLowPowerMode"/> changed.</summary>
    LowPowerModeChanged,

    /// <summary>
    /// The user's session is about to end: they log out, restart or shut the computer down. Save what can't wait, quickly.
    /// The app is still asked to quit as the user's Quit does, and another app may refuse, so the session may go on after
    /// all; the app isn't told so.
    /// </summary>
    SessionEnding,
}

/// <summary>
/// How hot the computer is, as the system judges it (<see cref="IPlatform.ThermalState"/>): what an app with heavy work
/// slows down by, before the system slows it.
/// </summary>
public enum ThermalState : byte
{
    /// <summary>The system doesn't say.</summary>
    Unknown,

    /// <summary>Nothing need be done.</summary>
    Nominal,

    /// <summary>Warm; fans may be heard. Work the user doesn't wait for can wait.</summary>
    Fair,

    /// <summary>Hot; the system may be slowing down. Use less of the processor, the GPU and the disk where possible.</summary>
    Serious,

    /// <summary>Very hot; the system has slowed down to cool. Do only what the user asks for.</summary>
    Critical,
}

/// <summary>What powers the computer (<see cref="PowerState.Source"/>).</summary>
public enum PowerSource : byte
{
    /// <summary>The system doesn't say.</summary>
    Unknown,

    /// <summary>The mains, through a power adapter (or a computer without a battery).</summary>
    External,

    /// <summary>The computer's battery.</summary>
    Battery,

    /// <summary>An uninterruptible power supply, after the mains failed.</summary>
    Ups,
}

/// <summary>What powers the computer and how charged its battery is (<see cref="IPlatform.Power"/>).</summary>
/// <param name="Source">What powers it now.</param>
/// <param name="BatteryLevel">The battery's charge from 0 to 1; null without a battery.</param>
/// <param name="IsCharging">Whether the battery is charging.</param>
public readonly record struct PowerState(PowerSource Source, double? BatteryLevel, bool IsCharging);

/// <summary>What the app keeps from sleeping while it works (<see cref="IPlatform.PreventSleep"/>).</summary>
public enum SleepPrevention : byte
{
    /// <summary>The computer: it doesn't sleep for want of the user, the screens may (a download, an export).</summary>
    System,

    /// <summary>The screens, and so the computer: for what the user watches without touching anything (a video, a slide show).</summary>
    Display,
}

/// <summary>How the app shows itself to the user (<see cref="IPlatform.ActivationPolicy"/>).</summary>
public enum ActivationPolicy : byte
{
    /// <summary>An ordinary app: in the Dock and the app switcher, with its menu bar when in front.</summary>
    Regular,

    /// <summary>
    /// An app of the menu bar's right (a status item) or of floating windows: not in the Dock or the app switcher, no
    /// menu bar of its own, though its windows can still be in front.
    /// </summary>
    Accessory,

    /// <summary>An app without a face: no windows in front, nothing in the Dock.</summary>
    Background,
}

/// <summary>Colors the user chose for the system, which apps follow (<see cref="IPlatform.GetSystemColors"/>).</summary>
/// <param name="Accent">The accent color: of controls in their on state, of what is selected and has focus.</param>
/// <param name="TextSelection">The highlight behind selected text.</param>
public readonly record struct SystemColors(Color Accent, Color TextSelection);
