using System.Numerics;
using Cis.Interop.ObjC;

namespace Cis.Platform.MacOS;

/// <summary>
/// Reads AppKit events into the platform's input events. Stateless: the pointer state that spans events (hover,
/// held buttons) is kept by <see cref="PointerTracker"/>.
/// </summary>
internal static class EventTranslation
{
    /// <summary>The pointer id of the mouse (and trackpad); there is one per system.</summary>
    public const long MousePointerId = 1;

    /// <summary>The pointer id of a graphics tablet's pen.</summary>
    public const long PenPointerId = 2;

    public static KeyModifiers Modifiers(nint flags)
    {
        var modifiers = KeyModifiers.None;
        if ((flags & NS.ModifierShift) != 0) modifiers |= KeyModifiers.Shift;
        if ((flags & NS.ModifierControl) != 0) modifiers |= KeyModifiers.Control;
        if ((flags & NS.ModifierOption) != 0) modifiers |= KeyModifiers.Alt;
        if ((flags & NS.ModifierCommand) != 0) modifiers |= KeyModifiers.Meta;
        return modifiers;
    }

    /// <summary>The phase of a trackpad gesture or its momentum (<c>NSEventPhase</c>); a mouse wheel has none.</summary>
    public static GesturePhase Phase(nint phase) => phase switch
    {
        _ when (phase & NS.PhaseMayBegin) != 0 => GesturePhase.MayBegin,
        _ when (phase & NS.PhaseBegan) != 0 => GesturePhase.Began,
        _ when (phase & (NS.PhaseChanged | NS.PhaseStationary)) != 0 => GesturePhase.Changed,
        _ when (phase & NS.PhaseEnded) != 0 => GesturePhase.Ended,
        _ when (phase & NS.PhaseCancelled) != 0 => GesturePhase.Cancelled,
        _ => GesturePhase.None,
    };

    /// <summary>
    /// The button an event of <paramref name="type"/> pressed or released: the left and right types name theirs, as
    /// <c>NSEvent.buttonNumber</c> isn't set on events made with <c>mouseEventWithType:</c> (it reads 0 on a right
    /// press); the other buttons' are numbered.
    /// </summary>
    public static PointerButtons Button(nint type, nint buttonNumber) => type switch
    {
        NS.EventTypeLeftMouseDown or NS.EventTypeLeftMouseUp => PointerButtons.Primary,
        NS.EventTypeRightMouseDown or NS.EventTypeRightMouseUp => PointerButtons.Secondary,
        _ => Button(buttonNumber),
    };

    /// <summary><c>NSEvent.buttonNumber</c> as a button: 0 left, 1 right, 2 middle, 3 back, 4 forward.</summary>
    public static PointerButtons Button(nint buttonNumber) => buttonNumber switch
    {
        0 => PointerButtons.Primary,
        1 => PointerButtons.Secondary,
        2 => PointerButtons.Middle,
        3 => PointerButtons.Back,
        4 => PointerButtons.Forward,
        _ => PointerButtons.None,
    };

    public static TimeSpan Timestamp(nint e) => TimeSpan.FromSeconds(Msg.SendDouble(e, Sel.Get("timestamp")));

    /// <summary>The event's position in the coordinates of <paramref name="view"/> (a flipped view: y down, logical units).</summary>
    public static Point Position(nint e, nint view)
    {
        var inWindow = Msg.SendPoint(e, Sel.Get("locationInWindow"));
        var local = Msg.SendPoint(view, Sel.Get("convertPoint:fromView:"), inWindow, 0);
        return new Point((float)local.X, (float)local.Y);
    }

    public static bool IsPen(nint e) => AppKitMsg.SendInt16(e, Sel.Get("subtype")) == NS.EventSubtypeTabletPoint;

    public static ScrollEvent Scroll(nint e, Point position)
    {
        var precise = Msg.SendBool(e, Sel.Get("hasPreciseScrollingDeltas"));
        // AppKit's deltas move the content (positive: content moves right or down, toward the start); the platform's
        // delta moves the viewport toward the end.
        var delta = new Vector2(
            -(float)Msg.SendDouble(e, Sel.Get("scrollingDeltaX")),
            -(float)Msg.SendDouble(e, Sel.Get("scrollingDeltaY")));
        var momentum = Msg.Send(e, Sel.Get("momentumPhase"));
        var phase = momentum != 0 ? Phase(momentum) : Phase(Msg.Send(e, Sel.Get("phase")));
        return new ScrollEvent(position, delta, precise ? ScrollUnit.Logical : ScrollUnit.Line, phase, momentum != 0,
            Modifiers(Msg.Send(e, Sel.Get("modifierFlags"))), Timestamp(e));
    }

    public static GestureEvent Magnify(nint e, Point position) =>
        new(GestureKind.Magnify, position, (float)Msg.SendDouble(e, Sel.Get("magnification")),
            Phase(Msg.Send(e, Sel.Get("phase"))), Modifiers(Msg.Send(e, Sel.Get("modifierFlags"))), Timestamp(e));

    public static GestureEvent Rotate(nint e, Point position) =>
        // AppKit: degrees, counterclockwise. The platform: radians, clockwise (positive angles turn clockwise with y down).
        new(GestureKind.Rotate, position, -Msg.SendFloat(e, Sel.Get("rotation")) * MathF.PI / 180,
            Phase(Msg.Send(e, Sel.Get("phase"))), Modifiers(Msg.Send(e, Sel.Get("modifierFlags"))), Timestamp(e));

    /// <summary>A key down or up event (<c>NSEventTypeKeyDown</c>/<c>KeyUp</c>; not <c>FlagsChanged</c>).</summary>
    /// <remarks>
    /// Must run on the main thread for keys that type characters: AppKit reads the keyboard layout there, and from
    /// another thread waits for the main queue.
    /// </remarks>
    public static KeyEvent Key(nint e, KeyEventKind kind)
    {
        var physical = KeyCodes.Physical(AppKitMsg.SendUInt16(e, Sel.Get("keyCode")));
        var logical = physical;
        if (KeyCodes.TypesCharacter(physical))
        {
            // What the active layout types on this key without modifiers. Dead keys type nothing yet.
            var characters = Msg.Send(e, Sel.Get("charactersByApplyingModifiers:"), 0);
            logical = characters != 0 && Msg.Send(characters, Sel.Get("length")) > 0
                ? KeyCodes.FromCharacter((char)AppKitMsg.SendUInt16(characters, Sel.Get("characterAtIndex:"), 0))
                : Cis.Platform.Key.Unidentified;
        }
        return new KeyEvent(kind, logical, physical, Modifiers(Msg.Send(e, Sel.Get("modifierFlags"))),
            kind == KeyEventKind.Down && Msg.SendBool(e, Sel.Get("isARepeat")), Timestamp(e));
    }

    /// <summary>
    /// A modifier key's event (<c>NSEventTypeFlagsChanged</c>), which AppKit sends for both press and release: whether
    /// it went down follows from the flags after the event. Caps Lock reports its lock state instead, so a press that
    /// turns it on is a down and the next press, which turns it off, an up.
    /// </summary>
    /// <returns>False for keys that are not modifiers.</returns>
    public static bool ModifierKey(nint e, out KeyEvent key)
    {
        var physical = KeyCodes.Physical(AppKitMsg.SendUInt16(e, Sel.Get("keyCode")));
        var flags = Msg.Send(e, Sel.Get("modifierFlags"));
        bool down;
        if (physical == Cis.Platform.Key.CapsLock)
        {
            down = (flags & NS.ModifierCapsLock) != 0;
        }
        else if (physical == Cis.Platform.Key.Fn)
        {
            down = (flags & NS.ModifierFunction) != 0;
        }
        else
        {
            var (modifier, deviceFlag) = KeyCodes.ModifierOf(physical);
            if (modifier == KeyModifiers.None)
            {
                key = default;
                return false;
            }
            // Some keyboards (and synthesized events) leave the device-dependent bits clear: then only the modifier
            // itself tells, without left and right.
            down = (flags & KeyCodes.DeviceFlagsOf(modifier)) != 0
                ? (flags & deviceFlag) != 0
                : (Modifiers(flags) & modifier) != 0;
        }
        key = new KeyEvent(down ? KeyEventKind.Down : KeyEventKind.Up, physical, physical, Modifiers(flags), false, Timestamp(e));
        return true;
    }
}
