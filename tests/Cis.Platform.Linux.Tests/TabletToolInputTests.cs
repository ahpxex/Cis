using Cis.Testing;

namespace Cis.Platform.Linux.Tests;

/// <summary>
/// A graphics tablet's tool as a pen (<see cref="TabletToolInput{TTarget}"/>): fed the protocol's event sequences,
/// frames and all, as <c>zwp_tablet_tool_v2</c> sends them, without a compositor.
/// </summary>
public sealed class TabletToolInputTests
{
    // The tool buttons' event codes (linux/input-event-codes.h).
    private const uint BTN_LEFT = 0x110, BTN_STYLUS3 = 0x149, BTN_STYLUS = 0x14b, BTN_STYLUS2 = 0x14c;

    private sealed class Window(string name)
    {
        public override string ToString() => name;
    }

    private readonly record struct Told(string What, Window Target, PointerType Type, PointerButtons Button, Point Position, float Pressure, uint Serial,
        TimeSpan Time, KeyModifiers Modifiers);

    private sealed class Sink : IPenSink<Window>
    {
        public readonly List<Told> Told = [];

        public void Entered(Window target, PointerType type, Point position, KeyModifiers modifiers, TimeSpan time) =>
            Told.Add(new Told("Entered", target, type, default, position, 0, 0, time, modifiers));

        public void Exited(Window target, Point position, KeyModifiers modifiers, TimeSpan time) =>
            Told.Add(new Told("Exited", target, default, default, position, 0, 0, time, modifiers));

        public void Pressed(Window target, PointerType type, uint serial, PointerButtons button, Point position, KeyModifiers modifiers, float pressure,
            TimeSpan time) => Told.Add(new Told("Pressed", target, type, button, position, pressure, serial, time, modifiers));

        public void Released(Window target, PointerType type, PointerButtons button, Point position, KeyModifiers modifiers, TimeSpan time) =>
            Told.Add(new Told("Released", target, type, button, position, 0, 0, time, modifiers));

        public void Moved(Window target, PointerType type, Point position, KeyModifiers modifiers, float pressure, TimeSpan time) =>
            Told.Add(new Told("Moved", target, type, default, position, pressure, 0, time, modifiers));

        public void Cancelled(Window target, TimeSpan time) => Told.Add(new Told("Cancelled", target, default, default, default, 0, 0, time, default));

        public string Describe() => string.Join("; ", Told.Select(t => t.What switch
        {
            "Pressed" or "Released" => $"{t.Target} {t.What} {t.Button}",
            _ => $"{t.Target} {t.What}",
        }));
    }

    private readonly Window _a = new("a");
    private readonly Window _b = new("b");
    private readonly Sink _sink = new();
    private readonly TabletToolInput<Window> _pen;

    public TabletToolInputTests() => _pen = new TabletToolInput<Window>(_sink) { Kind = TabletToolKind.Pen, HasPressure = true };

    private static TimeSpan Ms(double milliseconds) => TimeSpan.FromMilliseconds(milliseconds);

    /// <summary>The pen comes into proximity over <paramref name="target"/> at <paramref name="at"/>, as the compositor sends it: proximity, then its position, in one frame.</summary>
    private void Approach(Window? target, Point at, double time = 0)
    {
        _pen.ProximityIn(7, target);
        _pen.Motion(at);
        _pen.Frame(Ms(time), KeyModifiers.None);
    }

    [Fact]
    public void A_pen_coming_into_proximity_enters_and_hovers_with_no_pressure()
    {
        Approach(_a, new Point(10, 20));
        _pen.Motion(new Point(12, 20));
        _pen.Frame(Ms(8), KeyModifiers.Control);
        // Reported again where it was, with nothing else new: no move.
        _pen.Motion(new Point(12, 20));
        _pen.Frame(Ms(16), KeyModifiers.None);

        Assert.Equal("a Entered; a Moved", _sink.Describe());
        Assert.Equal((PointerType.Pen, new Point(10, 20)), (_sink.Told[0].Type, _sink.Told[0].Position));
        var move = _sink.Told[1];
        Assert.Equal((PointerType.Pen, new Point(12, 20), 0f, Ms(8), KeyModifiers.Control), (move.Type, move.Position, move.Pressure, move.Time, move.Modifiers));
        Assert.Same(_a, _pen.Target);
    }

    [Fact]
    public void The_tip_in_contact_is_the_primary_button_pressed_as_hard_as_the_pen_is()
    {
        Approach(_a, new Point(10, 10));
        _pen.Down(31);
        _pen.Pressure(16384);
        _pen.Motion(new Point(11, 10));
        _pen.Frame(Ms(8), KeyModifiers.None);
        // Pressing harder without moving is a move: what's drawn thickens.
        _pen.Pressure(49152);
        _pen.Frame(Ms(16), KeyModifiers.None);
        _pen.Motion(new Point(20, 10));
        _pen.Frame(Ms(24), KeyModifiers.None);
        _pen.Up();
        _pen.Pressure(0);
        _pen.Frame(Ms(32), KeyModifiers.None);
        _pen.Motion(new Point(25, 10));
        _pen.Frame(Ms(40), KeyModifiers.None);

        Assert.Equal("a Entered; a Pressed Primary; a Moved; a Moved; a Released Primary; a Moved", _sink.Describe());
        var press = _sink.Told[1];
        // The press carries the frame's position: the frame is one state of the pen.
        Assert.Equal((31u, new Point(11, 10), 16384 / 65535f, PointerType.Pen), (press.Serial, press.Position, press.Pressure, press.Type));
        Assert.Equal((new Point(11, 10), 49152 / 65535f), (_sink.Told[2].Position, _sink.Told[2].Pressure));
        Assert.Equal((new Point(20, 10), 49152 / 65535f), (_sink.Told[3].Position, _sink.Told[3].Pressure));
        Assert.Equal(new Point(20, 10), _sink.Told[4].Position);
        Assert.Equal(0f, _sink.Told[5].Pressure);
        Assert.Equal(PointerButtons.None, _pen.Held);
    }

    [Fact]
    public void A_pen_without_a_pressure_axis_presses_at_half_and_hovering_pressure_is_none()
    {
        var pen = new TabletToolInput<Window>(_sink) { Kind = TabletToolKind.Pen };
        pen.ProximityIn(1, _a);
        pen.Motion(new Point(1, 1));
        pen.Frame(Ms(0), KeyModifiers.None);
        pen.Down(2);
        pen.Frame(Ms(8), KeyModifiers.None);
        pen.Motion(new Point(2, 1));
        pen.Frame(Ms(16), KeyModifiers.None);
        Assert.Equal([0.5f, 0.5f], _sink.Told.Skip(1).Select(t => t.Pressure));

        // A pen with pressure may report some hovering, below the contact threshold: it isn't pressing.
        _sink.Told.Clear();
        Approach(_b, new Point(5, 5));
        _pen.Pressure(900);
        _pen.Motion(new Point(6, 5));
        _pen.Frame(Ms(24), KeyModifiers.None);
        Assert.Equal("b Entered; b Moved", _sink.Describe());
        Assert.Equal(0f, _sink.Told[1].Pressure);
    }

    [Fact]
    public void An_erasers_contact_is_the_eraser_button()
    {
        _pen.Kind = TabletToolKind.Eraser;
        Approach(_a, new Point(10, 10));
        _pen.Down(3);
        _pen.Pressure(30000);
        _pen.Frame(Ms(8), KeyModifiers.None);
        _pen.Up();
        _pen.Frame(Ms(16), KeyModifiers.None);
        Assert.Equal("a Entered; a Pressed Eraser; a Released Eraser", _sink.Describe());
        Assert.Equal(PointerType.Pen, _sink.Told[1].Type);
    }

    [Fact]
    public void Barrel_buttons_are_the_secondary_middle_and_back_buttons_hovering_or_in_contact()
    {
        Approach(_a, new Point(10, 10));
        _pen.Button(40, BTN_STYLUS, pressed: true);
        _pen.Frame(Ms(8), KeyModifiers.None);
        _pen.Button(41, BTN_STYLUS, pressed: false);
        _pen.Frame(Ms(16), KeyModifiers.None);
        _pen.Down(42);
        _pen.Pressure(20000);
        _pen.Frame(Ms(24), KeyModifiers.None);
        _pen.Button(43, BTN_STYLUS2, pressed: true);
        _pen.Frame(Ms(32), KeyModifiers.None);
        _pen.Button(44, BTN_STYLUS3, pressed: true);
        _pen.Button(45, 0x999, pressed: true);
        _pen.Frame(Ms(40), KeyModifiers.None);
        Assert.Equal(PointerButtons.Primary | PointerButtons.Middle | PointerButtons.Back, _pen.Held);
        _pen.Button(46, BTN_STYLUS2, pressed: false);
        _pen.Button(47, BTN_STYLUS3, pressed: false);
        _pen.Up();
        _pen.Frame(Ms(48), KeyModifiers.None);

        Assert.Equal(
            "a Entered; a Pressed Secondary; a Released Secondary; a Pressed Primary; a Pressed Middle; a Pressed Back; "
            + "a Released Middle; a Released Back; a Released Primary", _sink.Describe());
        Assert.Equal(40u, _sink.Told[1].Serial);
        // Hovering, the barrel button presses with no pressure; in contact, with the tip's.
        Assert.Equal(0f, _sink.Told[1].Pressure);
        Assert.Equal(20000 / 65535f, _sink.Told[4].Pressure);
    }

    [Fact]
    public void A_tablets_mouse_is_a_mouse_with_the_mouses_buttons()
    {
        _pen.Kind = TabletToolKind.Mouse;
        Approach(_a, new Point(10, 10));
        _pen.Button(5, BTN_LEFT, pressed: true);
        _pen.Frame(Ms(8), KeyModifiers.None);
        Assert.Equal("a Entered; a Pressed Primary", _sink.Describe());
        Assert.All(_sink.Told, t => Assert.Equal(PointerType.Mouse, t.Type));
    }

    [Fact]
    public void Leaving_proximity_releases_first_as_the_compositor_sends_it()
    {
        Approach(_a, new Point(10, 10));
        _pen.Down(1);
        _pen.Frame(Ms(8), KeyModifiers.None);
        // Lifted out of range in contact: up, then proximity out, in one frame.
        _pen.Up();
        _pen.ProximityOut();
        _pen.Frame(Ms(16), KeyModifiers.None);
        Assert.Equal("a Entered; a Pressed Primary; a Released Primary; a Exited", _sink.Describe());
        Assert.Null(_pen.Target);
    }

    [Fact]
    public void A_pen_that_leaves_a_window_with_a_button_held_has_it_cancelled_there()
    {
        Approach(_a, new Point(10, 10));
        _pen.Button(1, BTN_STYLUS, pressed: true);
        _pen.Frame(Ms(8), KeyModifiers.None);
        // Onto another window with the barrel button held: its release comes there.
        _pen.ProximityOut();
        _pen.ProximityIn(2, _b);
        _pen.Motion(new Point(300, 10));
        _pen.Frame(Ms(16), KeyModifiers.None);
        _pen.Button(3, BTN_STYLUS, pressed: false);
        _pen.Frame(Ms(24), KeyModifiers.None);

        Assert.Equal("a Entered; a Pressed Secondary; a Cancelled; a Exited; b Entered", _sink.Describe());
        // It left a where it was on a, and came onto b where the frame says.
        Assert.Equal(new Point(10, 10), _sink.Told[^2].Position);
        Assert.Equal(new Point(300, 10), _sink.Told[^1].Position);
    }

    [Fact]
    public void A_pen_over_none_of_the_apps_windows_is_told_to_none()
    {
        Approach(null, new Point(10, 10));
        _pen.Down(1);
        _pen.Frame(Ms(8), KeyModifiers.None);
        _pen.Motion(new Point(30, 10));
        _pen.Frame(Ms(16), KeyModifiers.None);
        _pen.Up();
        _pen.ProximityOut();
        _pen.Frame(Ms(24), KeyModifiers.None);
        Assert.Empty(_sink.Told);
    }

    [Fact]
    public void A_tool_removed_in_proximity_leaves()
    {
        Approach(_a, new Point(10, 10));
        _pen.Motion(new Point(20, 20));
        _pen.Removed(Ms(10));
        Assert.Equal("a Entered; a Exited", _sink.Describe());
        // The unfinished frame went with it.
        Assert.Equal(new Point(10, 10), _sink.Told[^1].Position);
    }

    [Fact]
    public void A_closed_window_is_told_no_more_until_the_pen_comes_over_another()
    {
        Approach(_a, new Point(10, 10));
        _pen.Down(1);
        _pen.Frame(Ms(8), KeyModifiers.None);
        _pen.Forget(_a);
        _pen.Motion(new Point(12, 10));
        _pen.Frame(Ms(16), KeyModifiers.None);
        _pen.Up();
        _pen.ProximityOut();
        _pen.Frame(Ms(24), KeyModifiers.None);
        Approach(_b, new Point(50, 50), 32);
        Assert.Equal("a Entered; a Pressed Primary; b Entered", _sink.Describe());
    }

    [Fact]
    public void Steady_frames_of_a_drawing_pen_allocate_nothing()
    {
        var sink = new CountingSink();
        var pen = new TabletToolInput<Window>(sink) { Kind = TabletToolKind.Pen, HasPressure = true };
        pen.ProximityIn(1, _a);
        pen.Motion(new Point(0, 0));
        pen.Frame(Ms(0), KeyModifiers.None);
        pen.Down(2);
        pen.Frame(Ms(1), KeyModifiers.None);
        var x = 0f;
        void Stroke()
        {
            for (var i = 0; i < 100; i++)
            {
                x += 1;
                pen.Motion(new Point(x, 0));
                pen.Pressure((uint)(x * 10 % 65535));
                pen.Frame(Ms(x), KeyModifiers.None);
            }
        }
        Stroke();
        Assert.Equal(0, Allocations.Measure(Stroke));
        Assert.True(sink.Moves > 0);
    }

    private sealed class CountingSink : IPenSink<Window>
    {
        public int Moves;

        public void Entered(Window target, PointerType type, Point position, KeyModifiers modifiers, TimeSpan time) { }

        public void Exited(Window target, Point position, KeyModifiers modifiers, TimeSpan time) { }

        public void Pressed(Window target, PointerType type, uint serial, PointerButtons button, Point position, KeyModifiers modifiers, float pressure,
            TimeSpan time)
        { }

        public void Released(Window target, PointerType type, PointerButtons button, Point position, KeyModifiers modifiers, TimeSpan time) { }

        public void Moved(Window target, PointerType type, Point position, KeyModifiers modifiers, float pressure, TimeSpan time) => Moves++;

        public void Cancelled(Window target, TimeSpan time) { }
    }
}
