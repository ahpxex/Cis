using Cis.Threading;

namespace Cis.Platform.Tests;

/// <summary>What the backends' gamepads share: no press missed by a UI thread that was busy, and at rest behind other apps.</summary>
public sealed class SystemGamepadTests
{
    private readonly Dispatcher _dispatcher = new(static () => { });
    private readonly Pad _pad;
    private readonly List<GamepadState> _seen = [];

    public SystemGamepadTests()
    {
        _pad = new Pad(_dispatcher);
        _pad.Changed += () => _seen.Add(_pad.State);
    }

    [Fact]
    public void A_busy_ui_thread_misses_no_press_and_skips_a_sticks_steps()
    {
        _pad.Report(Held(GamepadButtons.South));
        _pad.Report(default);
        for (var i = 1; i <= 10; i++) _pad.Report(new GamepadState { LeftStick = new Point(i / 10f, 0) });
        Assert.Empty(_seen);
        _dispatcher.RunPending();
        Assert.Equal([Held(GamepadButtons.South), new GamepadState { LeftStick = new Point(1, 0) }], _seen);
    }

    [Fact]
    public void Behind_other_apps_it_reads_at_rest_and_what_is_held_shows_again_in_front()
    {
        _pad.Report(Held(GamepadButtons.South));
        _pad.SetInFront(false);
        _pad.Report(Held(GamepadButtons.South | GamepadButtons.East));
        _dispatcher.RunPending();
        Assert.Equal([Held(GamepadButtons.South), default], _seen);

        _pad.SetInFront(true);
        _dispatcher.RunPending();
        Assert.Equal(GamepadButtons.South | GamepadButtons.East, _pad.State.Buttons);
        Assert.Equal(3, _seen.Count);
    }

    [Fact]
    public void Gone_it_is_at_rest_and_what_was_waiting_is_dropped()
    {
        _pad.Report(Held(GamepadButtons.North));
        _dispatcher.RunPending();
        _pad.Report(Held(GamepadButtons.West));
        _pad.Disconnect();
        _dispatcher.RunPending();
        Assert.Equal([Held(GamepadButtons.North), default], _seen);
        Assert.False(_pad.IsConnected);
        _pad.Rumble(1, 1, TimeSpan.FromSeconds(1));
        Assert.Equal(0, _pad.Rumbles);
    }

    private static GamepadState Held(GamepadButtons buttons) => new() { Buttons = buttons };

    private sealed class Pad(Dispatcher dispatcher) : SystemGamepad(dispatcher, "Pad")
    {
        public int Rumbles { get; private set; }

        public override bool CanRumble => true;

        protected override void StartRumble(float low, float high, TimeSpan duration) => Rumbles++;
    }
}
