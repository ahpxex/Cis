using System.Runtime.InteropServices;
using Cis.Interop.ObjC;

namespace Cis.Platform.MacOS;

/// <summary>
/// The user's settings of how input behaves (<see cref="InputSettings"/>), read where macOS keeps them: the caret's
/// blink (the user defaults <c>NSTextInsertionPointBlinkPeriodOn</c> and <c>NSTextInsertionPointBlinkPeriodOff</c>, and
/// the Accessibility setting to prefer a caret that doesn't blink), the tooltip delay (<c>NSInitialToolTipDelay</c>)
/// and the key repeat (<c>NSEvent.keyRepeatDelay</c>, <c>keyRepeatInterval</c>, the Keyboard settings').
/// </summary>
/// <remarks>
/// <para>
/// Where a default isn't set, AppKit's own value is kept, as its controls have it (seen on macOS 26): a text view's
/// caret shows for 650 milliseconds and hides for 350 (each period that is unset or 0 is that one), and a tooltip
/// shows after 1.5 seconds (an <c>NSInitialToolTipDelay</c> that is set, even 0, is taken). The periods and the delay
/// are in milliseconds.
/// </para>
/// <para>
/// A caret that doesn't blink is the Accessibility setting <c>AXPrefersNonBlinkingTextInsertionIndicator</c> answers
/// (macOS 15 and later, the first with a public way to read it; before, the caret blinks). AppKit has no setting of the
/// drag threshold, the submenu delay or the underlining of access keys (its menus have no access keys), so those are
/// <see cref="InputSettings.Default"/>'s.
/// </para>
/// </remarks>
internal static unsafe class MacInputSettings
{
    /// <summary>How long AppKit shows a caret in each blink where the user's defaults don't say.</summary>
    internal static readonly TimeSpan AppKitCaretShown = TimeSpan.FromMilliseconds(650);

    /// <summary>How long AppKit hides a caret in each blink where the user's defaults don't say.</summary>
    internal static readonly TimeSpan AppKitCaretHidden = TimeSpan.FromMilliseconds(350);

    /// <summary>How long the pointer rests before an AppKit tooltip shows where the user's defaults don't say.</summary>
    internal static readonly TimeSpan AppKitToolTipDelay = TimeSpan.FromMilliseconds(1500);

    private static readonly Lazy<nint> s_prefersNonBlinking = new(() =>
        NativeLibrary.TryGetExport(Frameworks.AccessibilityHandle, "AXPrefersNonBlinkingTextInsertionIndicator", out var function) ? function : 0);

    /// <summary>
    /// The name of the notification the Accessibility framework posts to the default notification center when the
    /// setting to prefer a caret that doesn't blink changes; 0 before macOS 15.
    /// </summary>
    public static nint NonBlinkingChangedNotification =>
        NativeLibrary.TryGetExport(Frameworks.AccessibilityHandle, "AXPrefersNonBlinkingTextInsertionIndicatorDidChangeNotification", out var name)
            ? *(nint*)name
            : 0;

    /// <summary>Reads the settings as they are now: on any thread (user defaults and <c>NSEvent</c>'s class properties are thread-safe).</summary>
    public static InputSettings Read()
    {
        using var pool = AutoreleasePool.Push();
        var defaults = Msg.Send(ObjCRuntime.GetClass("NSUserDefaults"), Sel.Get("standardUserDefaults"));
        var shown = Msg.SendFloat(defaults, Sel.Get("floatForKey:"), NSString.Create("NSTextInsertionPointBlinkPeriodOn"));
        var hidden = Msg.SendFloat(defaults, Sel.Get("floatForKey:"), NSString.Create("NSTextInsertionPointBlinkPeriodOff"));
        var toolTipKey = NSString.Create("NSInitialToolTipDelay");
        float? toolTip = Msg.Send(defaults, Sel.Get("objectForKey:"), toolTipKey) != 0 ? Msg.SendFloat(defaults, Sel.Get("floatForKey:"), toolTipKey) : null;
        var events = ObjCRuntime.GetClass("NSEvent");
        var repeatDelay = Msg.SendDouble(events, Sel.Get("keyRepeatDelay"));
        var repeatInterval = Msg.SendDouble(events, Sel.Get("keyRepeatInterval"));
        var nonBlinking = s_prefersNonBlinking.Value is var function and not 0 && ((delegate* unmanaged<byte>)function)() != 0;
        return Convert(shown, hidden, toolTip, repeatDelay, repeatInterval, nonBlinking);
    }

    /// <summary>
    /// The settings from what macOS answered: the caret's periods and the tooltip delay in milliseconds as the user
    /// defaults have them (0 for an unset period, null for an unset delay), the key repeat in seconds as
    /// <c>NSEvent</c> has it.
    /// </summary>
    internal static InputSettings Convert(float caretShown, float caretHidden, float? toolTipDelay, double keyRepeatDelay, double keyRepeatInterval, bool prefersNonBlinking)
    {
        var defaults = InputSettings.Default;
        return defaults with
        {
            CaretBlink = prefersNonBlinking ? null : new CaretBlink(Period(caretShown, AppKitCaretShown), Period(caretHidden, AppKitCaretHidden)),
            ToolTipDelay = toolTipDelay is { } delay && float.IsFinite(delay) ? TimeSpan.FromMilliseconds(Math.Max(0, delay)) : AppKitToolTipDelay,
            RepeatDelay = double.IsFinite(keyRepeatDelay) && keyRepeatDelay >= 0 ? TimeSpan.FromSeconds(keyRepeatDelay) : defaults.RepeatDelay,
            RepeatInterval = double.IsFinite(keyRepeatInterval) && keyRepeatInterval > 0 ? TimeSpan.FromSeconds(keyRepeatInterval) : defaults.RepeatInterval,
        };
    }

    /// <summary>A period of the caret's blink as AppKit takes it: the user's, in milliseconds, where more than 0; else AppKit's own.</summary>
    private static TimeSpan Period(float milliseconds, TimeSpan appKit) =>
        float.IsFinite(milliseconds) && milliseconds > 0 ? TimeSpan.FromMilliseconds(milliseconds) : appKit;
}
