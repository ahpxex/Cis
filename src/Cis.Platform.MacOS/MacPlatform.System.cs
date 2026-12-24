using System.Runtime.InteropServices;
using Cis.Interop.ObjC;

namespace Cis.Platform.MacOS;

// What the system tells the app and what it is now: screens, the pointer, the user's colors, activation and hiding,
// sleep, the session's lock and power.
public sealed partial class MacPlatform
{
    private IReadOnlyList<Screen>? _screens;
    private PowerState _power;
    private nint _powerSource;
    private readonly List<SleepAssertion> _sleepAssertions = [];
    private bool _quitsWithLastView = true;

    /// <summary>The running platform, for callbacks that carry no object of it (IOKit's power source notification).</summary>
    internal static MacPlatform? Running => s_current is { Failed: false } platform ? platform : null;

    /// <summary>The notifications of <see cref="SystemEvent"/>s the delegate observes, besides those of the screens' visibility.</summary>
    private static readonly (string Selector, string Name)[] s_systemWorkspaceNotifications =
    [
        ("cisWillSleep:", "NSWorkspaceWillSleepNotification"),
        ("cisDidWake:", "NSWorkspaceDidWakeNotification"),
        ("cisWillPowerOff:", "NSWorkspaceWillPowerOffNotification"),
    ];

    /// <summary>Selectors of the delegate's that tell a <see cref="SystemEvent"/> (see <see cref="OnSystemNotification"/>).</summary>
    internal static readonly string[] SystemEventSelectors =
    [
        "cisWillSleep:", "cisDidWake:", "cisSystemColorsChanged:",
        "applicationDidBecomeActive:", "applicationDidResignActive:", "applicationDidHide:", "applicationDidUnhide:",
        "applicationDidChangeScreenParameters:", "cisInputSettingsChanged:", "cisWillPowerOff:", ConditionSelector,
    ];

    private void ObserveSystem()
    {
        var workspace = WorkspaceCenter();
        foreach (var (selector, name) in s_systemWorkspaceNotifications)
            Msg.SendVoid(workspace, Sel.Get("addObserver:selector:name:object:"), _delegate, Sel.Get(selector), Frameworks.ReadPointerConstant(Frameworks.AppKitHandle, name), 0);
        Msg.SendVoid(DefaultCenter(), Sel.Get("addObserver:selector:name:object:"), _delegate, Sel.Get("cisSystemColorsChanged:"),
            Frameworks.ReadPointerConstant(Frameworks.AppKitHandle, "NSSystemColorsDidChangeNotification"), 0);
        ObserveInputSettings();
        ObserveCondition();
        _power = MacPower.Read();
        _powerSource = MacPower.Observe();
        _screens = null;
    }

    /// <summary>Stops observing what <see cref="ObserveSystem"/> started (the notification centers are left by <see cref="StopObservingScreens"/>) and lets the computer sleep.</summary>
    private void StopObservingSystem()
    {
        MacPower.Stop(_powerSource);
        _powerSource = 0;
        foreach (var assertion in _sleepAssertions.ToArray()) assertion.Dispose();
    }

    /// <summary>Tells the application <paramref name="e"/> once it heard it launched, unless it failed; what it throws is its failure, as the callers catch.</summary>
    private void TellSystem(SystemEvent e)
    {
        if (Failed || !_launched || _exited) return;
        _application.OnSystemEvent(e);
    }

    /// <summary>One of <see cref="SystemEventSelectors"/> was sent to the delegate (its selector names which).</summary>
    internal void OnSystemNotification(nint selector)
    {
        // Off the UI thread, unlike the others.
        if (selector == Sel.Get(ConditionSelector))
        {
            Dispatcher.Post(UpdateCondition);
            return;
        }
        if (selector == Sel.Get("cisInputSettingsChanged:"))
        {
            UpdateInputSettings();
            return;
        }
        // The user may have changed one in System Settings meanwhile, which macOS doesn't announce (MacInputSettings,
        // MacUserAuthentication).
        if (selector == Sel.Get("applicationDidBecomeActive:"))
        {
            UpdateInputSettings();
            _userAuthentication?.Update();
        }
        if (Failed) return;
        SystemEvent e;
        if (selector == Sel.Get("cisWillSleep:")) e = SystemEvent.WillSleep;
        else if (selector == Sel.Get("cisDidWake:")) e = SystemEvent.Woke;
        else if (selector == Sel.Get("cisWillPowerOff:")) e = SystemEvent.SessionEnding;
        else if (selector == Sel.Get("cisSystemColorsChanged:")) e = SystemEvent.ColorsChanged;
        else if (selector == Sel.Get("applicationDidBecomeActive:")) e = SystemEvent.Activated;
        else if (selector == Sel.Get("applicationDidResignActive:")) e = SystemEvent.Deactivated;
        else if (selector == Sel.Get("applicationDidHide:")) e = SystemEvent.Hidden;
        else if (selector == Sel.Get("applicationDidUnhide:")) e = SystemEvent.Unhidden;
        else if (selector == Sel.Get("applicationDidChangeScreenParameters:")) e = SystemEvent.ScreensChanged;
        else return;
        if (e == SystemEvent.ScreensChanged) _screens = null;
        TellSystem(e);
    }

    /// <summary>IOKit says the power sources changed: told when what the app reads of them did.</summary>
    internal void OnPowerChanged()
    {
        var power = MacPower.Read();
        if (power == _power) return;
        _power = power;
        TellSystem(SystemEvent.PowerChanged);
    }

    /// <summary>
    /// The visibility of the screens or the session changed (<see cref="OnScreenNotification"/>): tells what of it the
    /// application hears of, given what it was before.
    /// </summary>
    private void TellScreenChange(bool wasAsleep, bool wasLocked)
    {
        if (wasAsleep != _screensAsleep) TellSystem(_screensAsleep ? SystemEvent.ScreensSlept : SystemEvent.ScreensWoke);
        if (wasLocked != IsSessionLocked) TellSystem(IsSessionLocked ? SystemEvent.SessionLocked : SystemEvent.SessionUnlocked);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// <c>NSScreen.screens</c>, read once and again after AppKit says they changed
    /// (<c>applicationDidChangeScreenParameters:</c>). The id is the display's <c>CGDirectDisplayID</c>.
    /// </remarks>
    public IReadOnlyList<Screen> Screens
    {
        get
        {
            Dispatcher.VerifyAccess();
            return _screens ??= ReadScreens();
        }
    }

    private static Screen[] ReadScreens()
    {
        using var pool = AutoreleasePool.Push();
        var screens = Msg.Send(ObjCRuntime.GetClass("NSScreen"), Sel.Get("screens"));
        var count = Msg.Send(screens, Sel.Get("count"));
        if (count == 0) return [];
        // Desktop coordinates are the main screen's (the first, with the menu bar), y down from its top.
        var first = Msg.SendRect(Msg.Send(screens, Sel.Get("objectAtIndex:"), 0), Sel.Get("frame"));
        var top = first.Y + first.Height;
        var result = new Screen[count];
        var hasName = Sel.Get("localizedName");
        var hasRate = Sel.Get("maximumFramesPerSecond");
        for (nint i = 0; i < count; i++)
        {
            var screen = Msg.Send(screens, Sel.Get("objectAtIndex:"), i);
            var number = Msg.Send(Msg.Send(screen, Sel.Get("deviceDescription")), Sel.Get("objectForKey:"), NSString.Create("NSScreenNumber"));
            var id = number == 0 ? i.ToString(System.Globalization.CultureInfo.InvariantCulture)
                : ((ulong)Msg.Send(number, Sel.Get("unsignedLongLongValue"))).ToString(System.Globalization.CultureInfo.InvariantCulture);
            var name = Msg.SendBool(screen, Sel.Get("respondsToSelector:"), hasName) ? NSString.ToManaged(Msg.Send(screen, hasName)) : "";
            double rate = Msg.SendBool(screen, Sel.Get("respondsToSelector:"), hasRate) ? Msg.Send(screen, hasRate) : 0;
            result[i] = new Screen(id, name, ToDesktop(Msg.SendRect(screen, Sel.Get("frame")), top), ToDesktop(Msg.SendRect(screen, Sel.Get("visibleFrame")), top),
                (float)Msg.SendDouble(screen, Sel.Get("backingScaleFactor")), rate, i == 0);
        }
        return result;
    }

    /// <summary><paramref name="rect"/>, in AppKit's screen coordinates (y up from the main screen's bottom), on the desktop.</summary>
    internal static Rect? OnDesktop(CGRect rect)
    {
        var screens = Msg.Send(ObjCRuntime.GetClass("NSScreen"), Sel.Get("screens"));
        if (Msg.Send(screens, Sel.Get("count")) == 0) return null;
        var first = Msg.SendRect(Msg.Send(screens, Sel.Get("objectAtIndex:"), 0), Sel.Get("frame"));
        return ToDesktop(rect, first.Y + first.Height);
    }

    private static Rect ToDesktop(CGRect rect, double top) =>
        new((float)rect.X, (float)(top - (rect.Y + rect.Height)), (float)rect.Width, (float)rect.Height);

    /// <summary>The screen of <see cref="Screens"/> whose display <paramref name="nsScreen"/> (an <c>NSScreen</c>) is, if any.</summary>
    internal Screen? ScreenOf(nint nsScreen)
    {
        if (nsScreen == 0) return null;
        using var pool = AutoreleasePool.Push();
        var number = Msg.Send(Msg.Send(nsScreen, Sel.Get("deviceDescription")), Sel.Get("objectForKey:"), NSString.Create("NSScreenNumber"));
        if (number == 0) return null;
        var id = ((ulong)Msg.Send(number, Sel.Get("unsignedLongLongValue"))).ToString(System.Globalization.CultureInfo.InvariantCulture);
        foreach (var screen in Screens)
        {
            if (screen.Id == id) return screen;
        }
        return null;
    }

    /// <inheritdoc/>
    /// <remarks><c>+[NSEvent mouseLocation]</c>, in the desktop's coordinates.</remarks>
    public Point? PointerPosition
    {
        get
        {
            Dispatcher.VerifyAccess();
            var location = Msg.SendPoint(ObjCRuntime.GetClass("NSEvent"), Sel.Get("mouseLocation"));
            var screens = Screens;
            var top = screens.Count == 0 ? 0 : screens[0].Bounds.Height;
            return new Point((float)location.X, (float)(top - location.Y));
        }
    }

    /// <inheritdoc/>
    /// <remarks>
    /// <c>NSColor.controlAccentColor</c> and <c>selectedTextBackgroundColor</c>, resolved in the Aqua or Dark Aqua
    /// appearance (<c>performAsCurrentDrawingAppearance:</c>) and converted to sRGB.
    /// </remarks>
    public unsafe SystemColors? GetSystemColors(ColorScheme scheme)
    {
        Dispatcher.VerifyAccess();
        using var pool = AutoreleasePool.Push();
        var name = Frameworks.ReadPointerConstant(Frameworks.AppKitHandle, scheme == ColorScheme.Dark ? "NSAppearanceNameDarkAqua" : "NSAppearanceNameAqua");
        var appearance = Msg.Send(ObjCRuntime.GetClass("NSAppearance"), Sel.Get("appearanceNamed:"), name);
        if (appearance == 0) return null;
        var read = new ColorsRead();
        using (var block = new NativeBlock((nint)(delegate* unmanaged<nint, void>)&ReadColors, (nint)(&read)))
        {
            Msg.SendVoid(appearance, Sel.Get("performAsCurrentDrawingAppearance:"), block.Handle);
        }
        return read.Read == 0 ? null : new SystemColors(read.Accent, read.Selection);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ColorsRead
    {
        public Color Accent;
        public Color Selection;
        public int Read;
    }

    [UnmanagedCallersOnly]
    private static unsafe void ReadColors(nint block)
    {
        try
        {
            var read = (ColorsRead*)NativeBlock.GetContext(block);
            var color = ObjCRuntime.GetClass("NSColor");
            read->Accent = Srgb(Msg.Send(color, Sel.Get("controlAccentColor")));
            read->Selection = Srgb(Msg.Send(color, Sel.Get("selectedTextBackgroundColor")));
            read->Read = 1;
        }
        catch (Exception ex)
        {
            ReportFailure(ex);
        }
    }

    /// <summary>An <c>NSColor</c> in sRGB (straight alpha); transparent black when it has no such form (a pattern).</summary>
    private static Color Srgb(nint color)
    {
        var space = Msg.Send(ObjCRuntime.GetClass("NSColorSpace"), Sel.Get("sRGBColorSpace"));
        var converted = color == 0 ? 0 : Msg.Send(color, Sel.Get("colorUsingColorSpace:"), space);
        if (converted == 0) return default;
        return new Color(
            (float)Math.Clamp(Msg.SendDouble(converted, Sel.Get("redComponent")), 0, 1),
            (float)Math.Clamp(Msg.SendDouble(converted, Sel.Get("greenComponent")), 0, 1),
            (float)Math.Clamp(Msg.SendDouble(converted, Sel.Get("blueComponent")), 0, 1),
            (float)Math.Clamp(Msg.SendDouble(converted, Sel.Get("alphaComponent")), 0, 1));
    }

    /// <inheritdoc/>
    /// <remarks><c>-[NSApplication isActive]</c>.</remarks>
    public bool IsActive
    {
        get
        {
            Dispatcher.VerifyAccess();
            return Msg.SendBool(_app, Sel.Get("isActive"));
        }
    }

    /// <inheritdoc/>
    /// <remarks>The screen is locked, or the session isn't the one on the console (fast user switching).</remarks>
    public bool IsSessionLocked => _screenLocked || _sessionInactive;

    /// <inheritdoc/>
    /// <remarks>IOKit's power sources (<c>IOPSCopyPowerSourcesInfo</c>): what provides power, and the internal battery's.</remarks>
    public PowerState Power
    {
        get
        {
            Dispatcher.VerifyAccess();
            return _power;
        }
    }

    /// <inheritdoc/>
    /// <remarks>
    /// An IOKit power assertion (<c>IOPMAssertionCreateWithName</c>, <c>PreventUserIdleSystemSleep</c> or
    /// <c>PreventUserIdleDisplaySleep</c>) named by <paramref name="reason"/>, which <c>pmset -g assertions</c> and
    /// Activity Monitor show. Released when disposed, from any thread, or when the run ends.
    /// </remarks>
    public IDisposable? PreventSleep(SleepPrevention what, string reason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        Dispatcher.VerifyAccess();
        if (_stopping) throw new InvalidOperationException("The application is shutting down.");
        var id = MacPower.Assert(what, reason);
        if (id == 0) return null;
        var assertion = new SleepAssertion(this, id);
        lock (_sleepAssertions) _sleepAssertions.Add(assertion);
        return assertion;
    }

    private sealed class SleepAssertion(MacPlatform platform, uint id) : IDisposable
    {
        private int _released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) != 0) return;
            MacPower.Release(id);
            lock (platform._sleepAssertions) platform._sleepAssertions.Remove(this);
        }
    }

    /// <inheritdoc/>
    /// <remarks><c>NSBeep</c>.</remarks>
    public void Beep()
    {
        Dispatcher.VerifyAccess();
        Native.NSBeep();
    }

    /// <inheritdoc/>
    /// <remarks><c>-[NSApplication activationPolicy]</c>; each run starts as an ordinary app.</remarks>
    public ActivationPolicy ActivationPolicy
    {
        get
        {
            Dispatcher.VerifyAccess();
            return Msg.Send(_app, Sel.Get("activationPolicy")) switch
            {
                NS.ApplicationActivationPolicyAccessory => ActivationPolicy.Accessory,
                NS.ApplicationActivationPolicyProhibited => ActivationPolicy.Background,
                _ => ActivationPolicy.Regular,
            };
        }
    }

    /// <inheritdoc/>
    /// <remarks><c>-[NSApplication setActivationPolicy:]</c>.</remarks>
    public bool TrySetActivationPolicy(ActivationPolicy policy)
    {
        Dispatcher.VerifyAccess();
        var value = policy switch
        {
            ActivationPolicy.Regular => NS.ApplicationActivationPolicyRegular,
            ActivationPolicy.Accessory => NS.ApplicationActivationPolicyAccessory,
            ActivationPolicy.Background => NS.ApplicationActivationPolicyProhibited,
            _ => throw new ArgumentOutOfRangeException(nameof(policy)),
        };
        return Msg.SendBool(_app, Sel.Get("setActivationPolicy:"), value);
    }

    /// <inheritdoc/>
    /// <remarks><c>-[NSApplication isHidden]</c>.</remarks>
    public bool IsHidden
    {
        get
        {
            Dispatcher.VerifyAccess();
            return Msg.SendBool(_app, Sel.Get("isHidden"));
        }
    }

    /// <inheritdoc/>
    /// <remarks>
    /// <c>hide:</c>, or <c>unhideWithoutActivation</c>: shown again, the app isn't made active as well (that is
    /// <see cref="TryActivate"/>'s). AppKit tells the delegate once done, which tells the application.
    /// </remarks>
    public bool TryHide(bool hidden)
    {
        Dispatcher.VerifyAccess();
        if (hidden) Msg.SendVoid(_app, Sel.Get("hide:"), 0);
        else Msg.SendVoid(_app, Sel.Get("unhideWithoutActivation"));
        return true;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// A hidden app is shown first (<c>unhideWithoutActivation</c>), then <c>-[NSApplication activate]</c>, macOS 14's
    /// cooperative activation.
    /// </remarks>
    public bool TryActivate()
    {
        Dispatcher.VerifyAccess();
        if (Msg.SendBool(_app, Sel.Get("isHidden"))) Msg.SendVoid(_app, Sel.Get("unhideWithoutActivation"));
        Activate();
        return true;
    }

    /// <summary>The user asked for the running app again (<c>applicationShouldHandleReopen:hasVisibleWindows:</c>).</summary>
    internal void OnReopen() => TellSystem(SystemEvent.Reopened);

    /// <inheritdoc/>
    /// <remarks>Each run starts with it true.</remarks>
    public bool QuitsWithLastView
    {
        get => _quitsWithLastView;
        set
        {
            Dispatcher.VerifyAccess();
            _quitsWithLastView = value;
            if (value && !HasStandardView) Stop();
        }
    }

    /// <summary>
    /// The activation policy the main bundle's Info.plist declares: <c>LSUIElement</c> an accessory, <c>LSBackgroundOnly</c>
    /// one without a face, else (and outside a bundle) an ordinary app.
    /// </summary>
    private static nint DeclaredActivationPolicy()
    {
        using var pool = AutoreleasePool.Push();
        var bundle = Msg.Send(ObjCRuntime.GetClass("NSBundle"), Sel.Get("mainBundle"));
        if (InfoFlag(bundle, "LSBackgroundOnly")) return NS.ApplicationActivationPolicyProhibited;
        if (InfoFlag(bundle, "LSUIElement")) return NS.ApplicationActivationPolicyAccessory;
        return NS.ApplicationActivationPolicyRegular;
    }

    /// <summary>Whether a bundle's Info.plist sets <paramref name="key"/> (a boolean, or a string or number Launch Services reads as one).</summary>
    private static bool InfoFlag(nint bundle, string key)
    {
        if (bundle == 0) return false;
        var value = Msg.Send(bundle, Sel.Get("objectForInfoDictionaryKey:"), NSString.Create(key));
        return value != 0 && Msg.SendBool(value, Sel.Get("respondsToSelector:"), Sel.Get("boolValue")) && Msg.SendBool(value, Sel.Get("boolValue"));
    }
}
