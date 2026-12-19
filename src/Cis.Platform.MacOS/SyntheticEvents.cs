using System.Runtime.InteropServices;
using Cis.Interop.ObjC;

namespace Cis.Platform.MacOS;

/// <summary>
/// AppKit events made the way the system makes them, for automation (<see cref="MacView"/>'s <see cref="IViewInput"/>)
/// and the end-to-end tests, which give them to <c>-[NSWindow sendEvent:]</c>. Each is autoreleased.
/// </summary>
internal static unsafe partial class SyntheticEvents
{
    // CGEventField: the wheels' fixed-point deltas, which carry fractions of a line.
    private const int ScrollWheelEventFixedPtDeltaAxis1 = 93;
    private const int ScrollWheelEventFixedPtDeltaAxis2 = 94;
    private const int ScrollEventUnitPixel = 0;
    private const int ScrollEventUnitLine = 1;

    /// <summary>A mouse event at <paramref name="location"/>, in the window's coordinates (origin at the bottom left).</summary>
    public static nint Mouse(nint type, CGPoint location, nint flags, nint windowNumber, nint clickCount, float pressure) =>
        ((delegate* unmanaged<nint, nint, nint, CGPoint, nint, double, nint, nint, nint, nint, float, nint>)Msg.Handle)(
            ObjCRuntime.GetClass("NSEvent"),
            Sel.Get("mouseEventWithType:location:modifierFlags:timestamp:windowNumber:context:eventNumber:clickCount:pressure:"),
            type, location, flags, CoreAnimation.CACurrentMediaTime(), windowNumber, 0, 0, clickCount, pressure);

    /// <summary>A key down, key up or flags-changed event.</summary>
    public static nint Key(nint type, ushort keyCode, nint flags, string characters, string charactersIgnoringModifiers, nint windowNumber) =>
        ((delegate* unmanaged<nint, nint, nint, CGPoint, nint, double, nint, nint, nint, nint, byte, ushort, nint>)Msg.Handle)(
            ObjCRuntime.GetClass("NSEvent"),
            Sel.Get("keyEventWithType:location:modifierFlags:timestamp:windowNumber:context:characters:charactersIgnoringModifiers:isARepeat:keyCode:"),
            type, default, flags, CoreAnimation.CACurrentMediaTime(), windowNumber, 0, NSString.Create(characters),
            NSString.Create(charactersIgnoringModifiers), 0, keyCode);

    /// <summary>
    /// A key event of <paramref name="keyCode"/>, with the characters the active keyboard layout gives it with
    /// <paramref name="flags"/>, as AppKit reads them from the layout for an event of the system's.
    /// </summary>
    public static nint KeyFromLayout(nint type, ushort keyCode, nint flags, nint windowNumber)
    {
        var bare = Key(type, keyCode, flags, "", "", windowNumber);
        // The characters ignoring modifiers keep Shift, as AppKit's own do.
        var characters = Characters(bare, flags);
        var ignoring = Characters(bare, flags & NS.ModifierShift);
        return Key(type, keyCode, flags, characters, ignoring, windowNumber);
    }

    /// <summary>
    /// The virtual key code of the key the active layout has <paramref name="key"/> on: a letter, digit or punctuation
    /// key is looked for among the keys whose meaning the layout gives (on a French layout, A is where a US one has
    /// Q); a key the layout doesn't have (a Latin letter on a Cyrillic layout), and every other key, is at its US
    /// position.
    /// </summary>
    public static ushort CodeInLayout(Key key, nint windowNumber = 0)
    {
        if (LayoutKeys.TypesCharacter(key))
        {
            foreach (var code in KeyCodes.CharacterCodes())
            {
                var characters = Characters(Key(NS.EventTypeKeyDown, (ushort)code, 0, "", "", windowNumber), 0);
                if (characters.Length > 0 && LayoutKeys.FromCharacter(characters[0]) == key) return (ushort)code;
            }
        }
        var position = KeyCodes.CodeOf(key);
        if (position < 0) throw new ArgumentException($"No key of a Mac keyboard is {key}.", nameof(key));
        return (ushort)position;
    }

    /// <summary>What the active layout types on <paramref name="keyEvent"/>'s key with <paramref name="flags"/>; empty for a dead key.</summary>
    public static string Characters(nint keyEvent, nint flags) =>
        NSString.ToManaged(Msg.Send(keyEvent, Sel.Get("charactersByApplyingModifiers:"), flags));

    /// <summary>
    /// A wheel's scroll event: <paramref name="dx"/> and <paramref name="dy"/> move the content as AppKit's deltas do
    /// (positive: right, down), in lines or in points. AppKit carries a wheel's point deltas as whole points, so those
    /// are rounded; lines keep their fractions.
    /// </summary>
    public static nint ScrollWheel(bool lines, double dx, double dy, nint flags)
    {
        var wheel = lines
            ? CGEventCreateScrollWheelEvent2(0, ScrollEventUnitLine, 2, (int)Math.Truncate(dy), (int)Math.Truncate(dx), 0)
            : CGEventCreateScrollWheelEvent2(0, ScrollEventUnitPixel, 2, (int)Math.Round(dy), (int)Math.Round(dx), 0);
        if (wheel == 0) throw new InvalidOperationException("CoreGraphics made no scroll event.");
        try
        {
            if (lines)
            {
                CGEventSetDoubleValueField(wheel, ScrollWheelEventFixedPtDeltaAxis1, dy);
                CGEventSetDoubleValueField(wheel, ScrollWheelEventFixedPtDeltaAxis2, dx);
            }
            // NSEvent's flags mean the same bits as CoreGraphics' (kCGEventFlagMask*).
            CGEventSetFlags(wheel, (ulong)flags);
            return Msg.Send(ObjCRuntime.GetClass("NSEvent"), Sel.Get("eventWithCGEvent:"), wheel);
        }
        finally
        {
            CoreFoundation.CFRelease(wheel);
        }
    }

    [LibraryImport(Frameworks.CoreGraphics)]
    private static partial nint CGEventCreateScrollWheelEvent2(nint source, int units, uint wheelCount, int wheel1, int wheel2, int wheel3);

    [LibraryImport(Frameworks.CoreGraphics)]
    private static partial void CGEventSetDoubleValueField(nint e, int field, double value);

    [LibraryImport(Frameworks.CoreGraphics)]
    private static partial void CGEventSetFlags(nint e, ulong flags);
}
