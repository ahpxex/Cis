namespace Cis.Platform;

/// <summary>
/// The buttons of a gamepad in the standard layout, by where they are rather than what is printed on them (as the web's
/// standard gamepad has them): <see cref="South"/> is Xbox's A and PlayStation's cross.
/// </summary>
[Flags]
public enum GamepadButtons : uint
{
    None = 0,

    /// <summary>The lower of the four on the right: A on Xbox, cross on PlayStation, B on Nintendo's.</summary>
    South = 1 << 0,

    /// <summary>The right one: B on Xbox, circle on PlayStation, A on Nintendo's.</summary>
    East = 1 << 1,

    /// <summary>The left one: X on Xbox, square on PlayStation, Y on Nintendo's.</summary>
    West = 1 << 2,

    /// <summary>The upper one: Y on Xbox, triangle on PlayStation, X on Nintendo's.</summary>
    North = 1 << 3,

    LeftShoulder = 1 << 4,
    RightShoulder = 1 << 5,

    /// <summary>The left trigger, pressed past half (<see cref="GamepadState.LeftTrigger"/> says how far).</summary>
    LeftTrigger = 1 << 6,

    /// <summary>The right trigger, pressed past half (<see cref="GamepadState.RightTrigger"/> says how far).</summary>
    RightTrigger = 1 << 7,

    /// <summary>The small one left of the middle: View on Xbox, Create on PlayStation, minus on Nintendo's.</summary>
    Select = 1 << 8,

    /// <summary>The small one right of the middle: Menu on Xbox, Options on PlayStation, plus on Nintendo's.</summary>
    Start = 1 << 9,

    /// <summary>The left stick pressed in.</summary>
    LeftStick = 1 << 10,

    /// <summary>The right stick pressed in.</summary>
    RightStick = 1 << 11,

    DPadUp = 1 << 12,
    DPadDown = 1 << 13,
    DPadLeft = 1 << 14,
    DPadRight = 1 << 15,

    /// <summary>The one with the maker's sign in the middle; the system often keeps it for itself.</summary>
    Home = 1 << 16,
}

/// <summary>What a gamepad's buttons and sticks are at one moment (<see cref="IGamepad.State"/>).</summary>
/// <param name="Buttons">The buttons held down.</param>
/// <param name="LeftStick">
/// The left stick, from -1 to 1 each way: x to the right, y <em>down</em>, as positions on screen are. Zero at rest: what
/// the stick strays from its middle by itself is taken out (<see cref="DeadZone"/>).
/// </param>
/// <param name="RightStick">The right stick, likewise.</param>
/// <param name="LeftTrigger">How far the left trigger is pressed, from 0 to 1.</param>
/// <param name="RightTrigger">How far the right trigger is pressed, from 0 to 1.</param>
public readonly record struct GamepadState(GamepadButtons Buttons, Point LeftStick, Point RightStick, float LeftTrigger, float RightTrigger)
{
    /// <summary>How far from its middle a stick reads as at rest: 0.15 of the way.</summary>
    public const float DeadZone = 0.15f;

    /// <summary>Whether all of <paramref name="buttons"/> are held down.</summary>
    public bool IsDown(GamepadButtons buttons) => (Buttons & buttons) == buttons;

    /// <summary>
    /// A stick at <paramref name="x"/> and <paramref name="y"/> (down), as an app is given it: at rest within
    /// <see cref="DeadZone"/> of its middle, from there to the rim going evenly from 0 to 1, and never past 1 from the middle.
    /// </summary>
    public static Point Stick(float x, float y)
    {
        var length = MathF.Sqrt((x * x) + (y * y));
        if (!(length > DeadZone)) return default;
        var reach = MathF.Min(1, (length - DeadZone) / (1 - DeadZone));
        return new Point(x / length * reach, y / length * reach);
    }

    /// <summary>The state with its triggers, <see cref="GamepadButtons.LeftTrigger"/> and the right one set from how far they are pressed.</summary>
    public GamepadState WithTriggers(float left, float right)
    {
        left = Math.Clamp(left, 0, 1);
        right = Math.Clamp(right, 0, 1);
        var buttons = Buttons & ~(GamepadButtons.LeftTrigger | GamepadButtons.RightTrigger);
        if (left > 0.5f) buttons |= GamepadButtons.LeftTrigger;
        if (right > 0.5f) buttons |= GamepadButtons.RightTrigger;
        return this with { Buttons = buttons, LeftTrigger = left, RightTrigger = right };
    }
}

/// <summary>
/// The gamepads connected (<see cref="IPlatform.Gamepads"/>): on macOS through GameController, on Windows XInput (Xbox's
/// and what speaks as one), on Linux evdev. On the UI thread. The platform looks for gamepads only once something here is
/// first read.
/// </summary>
/// <remarks>The systems give an app the gamepads while it is in front; in the background their buttons read as at rest.</remarks>
public interface IGamepads
{
    /// <summary>Those connected now, in the order they came.</summary>
    IReadOnlyList<IGamepad> Connected { get; }

    /// <summary>One was connected (it is in <see cref="Connected"/>), or disconnected (it no longer is). Raised on the UI thread.</summary>
    event Action<IGamepad>? ConnectionChanged;
}

/// <summary>A gamepad (<see cref="IGamepads.Connected"/>). On the UI thread.</summary>
public interface IGamepad
{
    /// <summary>Its name as the system says it ("Xbox Wireless Controller").</summary>
    string Name { get; }

    /// <summary>Whether it is connected still. One connected again is another object.</summary>
    bool IsConnected { get; }

    /// <summary>
    /// What it is now; all at rest once disconnected. A game reads it each frame (reading allocates nothing), which misses
    /// nothing held for a frame; <see cref="Changed"/> tells each press.
    /// </summary>
    GamepadState State { get; }

    /// <summary><see cref="State"/> changed. Raised on the UI thread, as often as the gamepad reports, a stick in motion a hundred times a second or more.</summary>
    event Action? Changed;

    /// <summary>Whether it can rumble.</summary>
    bool CanRumble { get; }

    /// <summary>
    /// Rumbles for <paramref name="duration"/>, in place of what it rumbled: <paramref name="low"/> is the strength of the
    /// heavy motor, <paramref name="high"/> of the light one, each from 0 to 1; both zero stops it. Does nothing when it
    /// can't.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">A strength is outside 0 to 1, or the duration negative or longer than ten seconds.</exception>
    void Rumble(float low, float high, TimeSpan duration);
}
