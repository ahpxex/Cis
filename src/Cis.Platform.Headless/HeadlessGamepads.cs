using Cis.Threading;

namespace Cis.Platform.Headless;

/// <summary>Gamepads a test connects (<see cref="Connect"/>) and holds.</summary>
public sealed class HeadlessGamepads : IGamepads
{
    private readonly Dispatcher _dispatcher;
    private readonly SystemGamepadList<Pad> _pads = new();
    private readonly Dictionary<Pad, HeadlessGamepad> _held = [];

    internal HeadlessGamepads(Dispatcher dispatcher) => _dispatcher = dispatcher;

    /// <inheritdoc/>
    public IReadOnlyList<IGamepad> Connected => _pads.Connected;

    /// <inheritdoc/>
    public event Action<IGamepad>? ConnectionChanged
    {
        add => _pads.ConnectionChanged += value;
        remove => _pads.ConnectionChanged -= value;
    }

    /// <summary>The user connects a gamepad; the app is told at once.</summary>
    public HeadlessGamepad Connect(string name = "Headless Gamepad", bool canRumble = true)
    {
        _dispatcher.VerifyAccess();
        var pad = new Pad(_dispatcher, name, canRumble);
        var held = new HeadlessGamepad(this, pad);
        _held[pad] = held;
        _pads.Add(pad);
        return held;
    }

    internal void Disconnect(Pad pad)
    {
        _dispatcher.VerifyAccess();
        if (!_held.Remove(pad)) throw new InvalidOperationException("The gamepad isn't connected.");
        _pads.Remove(pad);
    }

    internal sealed class Pad(Dispatcher dispatcher, string name, bool canRumble) : SystemGamepad(dispatcher, name)
    {
        public (float Low, float High, TimeSpan Duration)? LastRumble { get; private set; }

        public override bool CanRumble => canRumble;

        protected override void StartRumble(float low, float high, TimeSpan duration) => LastRumble = (low, high, duration);
    }
}

/// <summary>A gamepad in the test's hands (<see cref="HeadlessGamepads.Connect"/>). What it does reaches the app in posted work, as a real one's reports do.</summary>
public sealed class HeadlessGamepad
{
    private readonly HeadlessGamepads _gamepads;
    private readonly HeadlessGamepads.Pad _pad;
    private GamepadState _state;

    internal HeadlessGamepad(HeadlessGamepads gamepads, HeadlessGamepads.Pad pad)
    {
        _gamepads = gamepads;
        _pad = pad;
    }

    /// <summary>What the app sees of it.</summary>
    public IGamepad Gamepad => _pad;

    /// <summary>What the app last had it rumble (<see cref="IGamepad.Rumble"/>); null for nothing.</summary>
    public (float Low, float High, TimeSpan Duration)? LastRumble => _pad.LastRumble;

    /// <summary>Presses <paramref name="buttons"/>, holding those held before.</summary>
    public void Press(GamepadButtons buttons) => Set(_state with { Buttons = _state.Buttons | buttons });

    /// <summary>Lets <paramref name="buttons"/> go.</summary>
    public void Release(GamepadButtons buttons) => Set(_state with { Buttons = _state.Buttons & ~buttons });

    /// <summary>Presses the triggers so far, from 0 to 1.</summary>
    public void Pull(float left, float right) => Set(_state.WithTriggers(left, right));

    /// <summary>Moves the sticks, as far as they physically are: the app is given them with the dead zone taken out (<see cref="GamepadState.Stick"/>).</summary>
    public void Move(Point left, Point right = default) => Set(_state with
    {
        LeftStick = GamepadState.Stick(left.X, left.Y),
        RightStick = GamepadState.Stick(right.X, right.Y),
    });

    /// <summary>Unplugs it, or its battery runs out.</summary>
    public void Disconnect() => _gamepads.Disconnect(_pad);

    private void Set(in GamepadState state)
    {
        _state = state;
        _pad.Report(state);
    }
}
