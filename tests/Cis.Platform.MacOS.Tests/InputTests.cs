using Cis.Graphics;
using Cis.Interop.ObjC;

namespace Cis.Platform.MacOS.Tests;

/// <summary>Reading AppKit's input into platform events, from events synthesized the way the system creates them.</summary>
public unsafe partial class InputTests
{
    private const nint KeyDown = 10;
    private const nint KeyUp = 11;
    private const nint FlagsChanged = 12;

    static InputTests() => Frameworks.EnsureAppKitLoaded();

    /// <summary><c>+[NSEvent keyEventWithType:...]</c>; autoreleased.</summary>
    private static nint KeyEvent(nint type, ushort keyCode, nint flags = 0, bool repeat = false, double timestamp = 1.5, string characters = "")
    {
        var chars = NSString.Create(characters);
        return ((delegate* unmanaged<nint, nint, nint, CGPoint, nint, double, nint, nint, nint, nint, byte, ushort, nint>)Msg.Handle)(
            ObjCRuntime.GetClass("NSEvent"),
            Sel.Get("keyEventWithType:location:modifierFlags:timestamp:windowNumber:context:characters:charactersIgnoringModifiers:isARepeat:keyCode:"),
            type, default, flags, timestamp, 0, 0, chars, chars, repeat ? (byte)1 : (byte)0, keyCode);
    }

    [Fact]
    public void Physical_keys_are_named_by_position()
    {
        Assert.Equal(Key.A, KeyCodes.Physical(0x00));
        Assert.Equal(Key.Q, KeyCodes.Physical(0x0C));
        Assert.Equal(Key.Digit6, KeyCodes.Physical(0x16));
        Assert.Equal(Key.Backquote, KeyCodes.Physical(0x32));
        Assert.Equal(Key.IntlBackslash, KeyCodes.Physical(0x0A));
        Assert.Equal(Key.Enter, KeyCodes.Physical(0x24));
        Assert.Equal(Key.NumpadEnter, KeyCodes.Physical(0x4C));
        Assert.Equal(Key.MetaRight, KeyCodes.Physical(0x36));
        Assert.Equal(Key.F12, KeyCodes.Physical(0x6F));
        Assert.Equal(Key.ArrowUp, KeyCodes.Physical(0x7E));
        Assert.Equal(Key.Unidentified, KeyCodes.Physical(0x34));
        Assert.Equal(Key.Unidentified, KeyCodes.Physical(0x7F));
        Assert.Equal(Key.Unidentified, KeyCodes.Physical(ushort.MaxValue));
    }

    [Fact]
    public void Every_named_key_has_one_position_at_most()
    {
        var seen = new HashSet<Key>();
        for (ushort code = 0; code < 0x80; code++)
        {
            var key = KeyCodes.Physical(code);
            if (key != Key.Unidentified) Assert.True(seen.Add(key), $"{key} appears twice");
        }
        // Every letter and digit is on the keyboard.
        for (var key = Key.A; key <= Key.Digit9; key++) Assert.Contains(key, seen);
    }

    [Fact]
    public void Layout_characters_name_logical_keys()
    {
        Assert.Equal(Key.Q, KeyCodes.FromCharacter('q'));
        Assert.Equal(Key.Z, KeyCodes.FromCharacter('Z'));
        Assert.Equal(Key.Digit0, KeyCodes.FromCharacter('0'));
        Assert.Equal(Key.Slash, KeyCodes.FromCharacter('/'));
        Assert.Equal(Key.Unidentified, KeyCodes.FromCharacter('é'));
        Assert.Equal(Key.Unidentified, KeyCodes.FromCharacter('')); // AppKit's private-use arrow character
        Assert.True(KeyCodes.TypesCharacter(Key.Semicolon));
        Assert.True(KeyCodes.TypesCharacter(Key.IntlRo));
        Assert.False(KeyCodes.TypesCharacter(Key.Space));
        Assert.False(KeyCodes.TypesCharacter(Key.Numpad1));
    }

    [Fact]
    public void Key_events_carry_position_modifiers_repeat_and_time()
    {
        using var pool = AutoreleasePool.Push();
        var down = EventTranslation.Key(KeyEvent(KeyDown, 0x7B, NS.ModifierShift | NS.ModifierCommand, repeat: true, characters: ""), KeyEventKind.Down);
        Assert.Equal(new KeyEvent(KeyEventKind.Down, Key.ArrowLeft, Key.ArrowLeft, KeyModifiers.Shift | KeyModifiers.Meta, true, TimeSpan.FromSeconds(1.5)), down);

        // Keys that type characters read the active layout, which AppKit does on the main thread (a dispatch_sync to
        // the main queue): only the app's event loop can exercise them, as the Gallery does.
        var escape = EventTranslation.Key(KeyEvent(KeyUp, 0x35, characters: "\u001B"), KeyEventKind.Up);
        Assert.Equal((KeyEventKind.Up, Key.Escape, Key.Escape, false), (escape.Kind, escape.Key, escape.PhysicalKey, escape.IsRepeat));
    }

    [Fact]
    public void Modifier_keys_go_down_and_up_with_their_flags()
    {
        using var pool = AutoreleasePool.Push();
        Assert.True(EventTranslation.ModifierKey(KeyEvent(FlagsChanged, 0x38, NS.ModifierShift | NS.DeviceLeftShift), out var shiftDown));
        Assert.Equal((KeyEventKind.Down, Key.ShiftLeft, KeyModifiers.Shift), (shiftDown.Kind, shiftDown.Key, shiftDown.Modifiers));

        // Right Shift released while the left one is still held: the generic flag stays, the device bit tells.
        Assert.True(EventTranslation.ModifierKey(KeyEvent(FlagsChanged, 0x3C, NS.ModifierShift | NS.DeviceLeftShift), out var rightUp));
        Assert.Equal((KeyEventKind.Up, Key.ShiftRight), (rightUp.Kind, rightUp.Key));

        // Without device bits (some keyboards, synthesized events) only the generic flag is known.
        Assert.True(EventTranslation.ModifierKey(KeyEvent(FlagsChanged, 0x3B, NS.ModifierControl), out var control));
        Assert.Equal((KeyEventKind.Down, Key.ControlLeft), (control.Kind, control.Key));
        Assert.True(EventTranslation.ModifierKey(KeyEvent(FlagsChanged, 0x37, 0), out var command));
        Assert.Equal((KeyEventKind.Up, Key.MetaLeft), (command.Kind, command.Key));

        Assert.True(EventTranslation.ModifierKey(KeyEvent(FlagsChanged, 0x39, NS.ModifierCapsLock), out var caps));
        Assert.Equal((KeyEventKind.Down, Key.CapsLock), (caps.Kind, caps.Key));
        Assert.False(EventTranslation.ModifierKey(KeyEvent(FlagsChanged, 0x00), out _));
    }

    [Fact]
    public void Modifiers_phases_and_buttons_map_from_AppKit_values()
    {
        Assert.Equal(KeyModifiers.Alt | KeyModifiers.Control, EventTranslation.Modifiers(NS.ModifierOption | NS.ModifierControl | NS.ModifierCapsLock));
        Assert.Equal(GesturePhase.None, EventTranslation.Phase(0));
        Assert.Equal(GesturePhase.MayBegin, EventTranslation.Phase(NS.PhaseMayBegin));
        Assert.Equal(GesturePhase.Began, EventTranslation.Phase(NS.PhaseBegan));
        Assert.Equal(GesturePhase.Changed, EventTranslation.Phase(NS.PhaseStationary));
        Assert.Equal(GesturePhase.Ended, EventTranslation.Phase(NS.PhaseEnded));
        Assert.Equal(GesturePhase.Cancelled, EventTranslation.Phase(NS.PhaseCancelled));
        Assert.Equal(PointerButtons.Secondary, EventTranslation.Button(1));
        Assert.Equal(PointerButtons.Forward, EventTranslation.Button(4));
        Assert.Equal(PointerButtons.None, EventTranslation.Button(9));
        // A right press made with mouseEventWithType: reads button number 0; its type says which button it is.
        Assert.Equal(PointerButtons.Secondary, EventTranslation.Button(NS.EventTypeRightMouseDown, 0));
        Assert.Equal(PointerButtons.Secondary, EventTranslation.Button(NS.EventTypeRightMouseUp, 0));
        Assert.Equal(PointerButtons.Primary, EventTranslation.Button(NS.EventTypeLeftMouseUp, 0));
        Assert.Equal(PointerButtons.Middle, EventTranslation.Button(25, 2));
    }

    [Fact]
    public void A_right_press_made_without_a_button_number_is_the_right_buttons()
    {
        using var pool = AutoreleasePool.Push();
        var e = SyntheticEvents.Mouse(NS.EventTypeRightMouseDown, default, 0, 0, 1, 1);
        Assert.Equal(PointerButtons.Secondary, EventTranslation.Button(Msg.Send(e, Sel.Get("type")), Msg.Send(e, Sel.Get("buttonNumber"))));
    }

    [Fact]
    public void Wheel_clicks_scroll_by_lines_toward_the_end_of_the_content()
    {
        using var pool = AutoreleasePool.Push();
        // A wheel turned toward the user (negative in Quartz) scrolls down: toward the end of the content.
        var cgEvent = CGEventCreateScrollWheelEvent2(0, ScrollUnitLine, 2, -3, 1, 0);
        try
        {
            var e = Msg.Send(ObjCRuntime.GetClass("NSEvent"), Sel.Get("eventWithCGEvent:"), cgEvent);
            var scroll = EventTranslation.Scroll(e, new Point(4, 5));
            Assert.Equal(ScrollUnit.Line, scroll.Unit);
            Assert.Equal(GesturePhase.None, scroll.Phase);
            Assert.False(scroll.IsMomentum);
            Assert.Equal(new Point(4, 5), scroll.Position);
            Assert.True(scroll.Delta.Y > 0, $"delta {scroll.Delta}");
            Assert.True(scroll.Delta.X < 0, $"delta {scroll.Delta}");
        }
        finally
        {
            CoreFoundation.CFRelease(cgEvent);
        }
    }

    [Fact]
    public void Input_timestamps_and_frame_times_share_one_clock()
    {
        // NSEvent.timestamp counts from system startup like systemUptime; display link times come from
        // CACurrentMediaTime. FrameTiming promises they are the same clock.
        var processInfo = Msg.Send(ObjCRuntime.GetClass("NSProcessInfo"), Sel.Get("processInfo"));
        _ = CoreAnimation.CACurrentMediaTime(); // loads QuartzCore, which would otherwise fall between the readings
        var before = Msg.SendDouble(processInfo, Sel.Get("systemUptime"));
        var media = CoreAnimation.CACurrentMediaTime();
        var after = Msg.SendDouble(processInfo, Sel.Get("systemUptime"));
        // Read between two uptimes, the media time lies between them (to rounding) only if it is the same clock.
        Assert.InRange(media, before - 0.001, after + 0.001);
    }

    [Fact]
    public void A_pointer_enters_before_it_acts_and_leaves_only_once_released()
    {
        var handler = new RecordingHandler();
        var pointer = new PointerTracker(handler);
        var t = TimeSpan.Zero;
        pointer.Pressed(PointerButtons.Primary, new Point(1, 1), PointerType.Mouse, KeyModifiers.None, 1, t, 1);
        pointer.Moved(new Point(2, 2), PointerType.Mouse, KeyModifiers.None, 1, t);
        pointer.Exited(new Point(-5, 2), KeyModifiers.None, t); // dragged out of the view
        pointer.Moved(new Point(-9, 2), PointerType.Mouse, KeyModifiers.None, 1, t);
        pointer.Pressed(PointerButtons.Secondary, new Point(-9, 2), PointerType.Mouse, KeyModifiers.None, 1, t, 1);
        pointer.Released(PointerButtons.Primary, new Point(-9, 2), PointerType.Mouse, KeyModifiers.None, t, 1);
        pointer.Released(PointerButtons.Secondary, new Point(-9, 2), PointerType.Mouse, KeyModifiers.None, t, 1);
        pointer.Released(PointerButtons.Secondary, new Point(-9, 2), PointerType.Mouse, KeyModifiers.None, t, 1); // not held: ignored

        Assert.Equal(
            ["Enter None", "Down Primary", "Move Primary", "Move Primary", "Down Primary, Secondary", "Up Secondary", "Up None", "Leave None"],
            handler.Pointers.Select(p => $"{p.Kind} {p.Buttons}"));
        Assert.All(handler.Pointers, p => Assert.Equal(EventTranslation.MousePointerId, p.PointerId));
        Assert.Equal([0f, 0.5f, 0.5f, 0.5f, 0.5f, 0f, 0f, 0f], handler.Pointers.Select(p => p.Pressure));
        Assert.False(pointer.IsHovering);
    }

    [Fact]
    public void Returning_inside_during_a_drag_cancels_the_leave_and_a_lost_press_is_cancelled()
    {
        var handler = new RecordingHandler();
        var pointer = new PointerTracker(handler);
        var t = TimeSpan.Zero;
        pointer.Entered(new Point(1, 1), KeyModifiers.None, t);
        pointer.Pressed(PointerButtons.Primary, new Point(1, 1), PointerType.Pen, KeyModifiers.None, 0.8f, t, 1);
        pointer.Exited(new Point(-1, 1), KeyModifiers.None, t);
        pointer.Entered(new Point(1, 1), KeyModifiers.None, t);
        pointer.Released(PointerButtons.Primary, new Point(1, 1), PointerType.Pen, KeyModifiers.None, t, 1);
        Assert.True(pointer.IsHovering);
        pointer.Pressed(PointerButtons.Middle, new Point(3, 3), PointerType.Mouse, KeyModifiers.Alt, 1, t, 2);
        pointer.Exited(new Point(-1, 1), KeyModifiers.None, t);
        pointer.Cancel(t);

        Assert.Equal(["Enter", "Down", "Up", "Down", "Cancel", "Leave"], handler.Pointers.Select(p => p.Kind.ToString()));
        Assert.Equal((PointerType.Pen, EventTranslation.PenPointerId, 0.8f), (handler.Pointers[1].Type, handler.Pointers[1].PointerId, handler.Pointers[1].Pressure));
        Assert.Equal(new Point(3, 3), handler.Pointers[^1].Position);
        // Presses carry AppKit's count of presses in a row; other events none.
        Assert.Equal([0, 1, 1, 2, 0, 0], handler.Pointers.Select(p => p.ClickCount));
        Assert.Equal(PointerButtons.None, pointer.Buttons);
    }

    private const int ScrollUnitLine = 1;

    [System.Runtime.InteropServices.LibraryImport(Frameworks.CoreGraphics)]
    private static partial nint CGEventCreateScrollWheelEvent2(nint source, int units, uint wheelCount, int wheel1, int wheel2, int wheel3);

    private sealed class RecordingHandler : IViewHandler
    {
        public List<PointerEvent> Pointers { get; } = [];

        public void OnPointer(in PointerEvent e) => Pointers.Add(e);

        public void OnMetricsChanged(in ViewMetrics metrics)
        {
        }

        public void OnColorSchemeChanged(ColorScheme scheme)
        {
        }

        public void OnScrollBarStyleChanged(ScrollBarStyle style)
        {
        }

        public void OnReducesMotionChanged(bool reduces)
        {
        }

        public void OnPlacementChanged(in WindowPlacement placement)
        {
        }

        public WindowRegion HitTestWindow(Point position) => WindowRegion.Content;

        public void OnScroll(in ScrollEvent e)
        {
        }

        public void OnGesture(in GestureEvent e)
        {
        }

        public DropEffects OnDrag(in DragEvent e) => DropEffects.None;

        public bool OnEditCommand(EditCommand command, bool perform) => false;

        public bool OnKey(in KeyEvent e) => false;

        public void OnFocusChanged(bool focused)
        {
        }

        public void OnVisibilityChanged(bool visible)
        {
        }

        public Rect? OnFrame(Scene target, in FrameTiming timing) => null;

        public bool OnCloseRequested() => true;

        public void OnClosed()
        {
        }

        public IAccessibilityTree? Accessibility => null;
    }
}
