using Cis.Platform;
using Cis.Reactive;

namespace Cis.UI;

/// <summary>
/// The gamepads connected (<see cref="Application.Gamepads"/>, <see cref="IGamepads"/>). A game reads each one's state as it
/// draws a frame (<see cref="Gamepad.State"/> read with <c>Peek()</c> in a <c>Clock</c>), a menu listens to
/// <see cref="Pressed"/>. Used on the UI thread; the platform looks for gamepads only once something here is used.
/// </summary>
public sealed class GamepadCenter
{
    private readonly Application _app;
    private readonly Signal<IReadOnlyList<Gamepad>> _connected = new([], ReferenceEqualityComparer.Instance);
    private IGamepads? _platform;
    private Action<Gamepad, GamepadButtons>? _pressed;

    internal GamepadCenter(Application app) => _app = app;

    /// <summary>Whether the platform reads gamepads; false before launch.</summary>
    public bool IsSupported => _app.LaunchedPlatform?.Gamepads is not null;

    /// <summary>Those connected now, in the order they came; none before launch. Tracked.</summary>
    public IReadOnlyList<Gamepad> Connected
    {
        get
        {
            Listen();
            return _connected.Value;
        }
    }

    /// <summary>
    /// Buttons were pressed on a gamepad: those down now that weren't before. What is held repeats nothing; its state says so.
    /// </summary>
    public event Action<Gamepad, GamepadButtons>? Pressed
    {
        add
        {
            Listen();
            _pressed += value;
        }
        remove => _pressed -= value;
    }

    internal void RaisePressed(Gamepad gamepad, GamepadButtons buttons) => _pressed?.Invoke(gamepad, buttons);

    private void Listen()
    {
        if (_platform is not null || _app.LaunchedPlatform?.Gamepads is not { } platform) return;
        _platform = platform;
        platform.ConnectionChanged += Follow;
        _connected.Value = [.. platform.Connected.Select(gamepad => new Gamepad(this, gamepad))];
    }

    private void Follow(IGamepad gamepad)
    {
        var connected = _connected.Peek();
        _connected.Value = gamepad.IsConnected
            ? [.. connected, new Gamepad(this, gamepad)]
            : [.. connected.Where(known => !ReferenceEquals(known.Platform, gamepad))];
    }
}

/// <summary>A gamepad connected (<see cref="GamepadCenter.Connected"/>): its state as a signal, and its motors.</summary>
public sealed class Gamepad
{
    private readonly GamepadCenter _center;
    private readonly Signal<GamepadState> _state;

    internal Gamepad(GamepadCenter center, IGamepad platform)
    {
        _center = center;
        Platform = platform;
        _state = new Signal<GamepadState>(platform.State);
        platform.Changed += Take;
    }

    /// <summary>Its name as the system says it.</summary>
    public string Name => Platform.Name;

    /// <summary>What it is now: the buttons held, the sticks and triggers. Tracked; at rest once disconnected.</summary>
    public IReadOnlySignal<GamepadState> State => _state;

    /// <summary>Whether all of <paramref name="buttons"/> are held down. Tracked.</summary>
    public bool IsDown(GamepadButtons buttons) => _state.Value.IsDown(buttons);

    /// <summary>Whether it can rumble.</summary>
    public bool CanRumble => Platform.CanRumble;

    /// <inheritdoc cref="IGamepad.Rumble"/>
    public void Rumble(float low, float high, TimeSpan duration) => Platform.Rumble(low, high, duration);

    internal IGamepad Platform { get; }

    private void Take()
    {
        var before = _state.Peek().Buttons;
        var state = Platform.State;
        _state.Value = state;
        var pressed = state.Buttons & ~before;
        if (pressed != 0) _center.RaisePressed(this, pressed);
    }
}
