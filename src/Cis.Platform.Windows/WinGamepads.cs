using Cis.Interop.Windows;
using Cis.Threading;

namespace Cis.Platform.Windows;

/// <summary>
/// The gamepads (<see cref="IGamepads"/>) through XInput: Xbox's, and those that speak as one, up to four. A thread reads
/// them, as XInput tells of nothing: each one connected every four milliseconds, an empty place now and then.
/// </summary>
/// <remarks>
/// XInput answers whichever program asks: that those behind see a gamepad at rest is done here (<see cref="SetInFront"/>).
/// It doesn't say what a gamepad is called.
/// </remarks>
internal sealed unsafe class WinGamepads : IGamepads, IDisposable
{
    private static readonly TimeSpan s_readEvery = TimeSpan.FromMilliseconds(4);

    // Asking of an empty place takes the system a while: one is asked each time, so a gamepad is found within two seconds.
    private const uint LookEveryMilliseconds = 500;

    private readonly Dispatcher _dispatcher;
    private readonly SystemGamepadList<WinGamepad> _pads = new();
    private readonly nint _stop;
    private readonly Thread _thread;
    private bool _inFront;
    private volatile bool _stopping;

    public WinGamepads(Dispatcher dispatcher, bool inFront)
    {
        _dispatcher = dispatcher;
        _inFront = inFront;
        _stop = Kernel32.CreateEventW(null, 1, 0, null);
        // Those there already are in the list as it is first read.
        var places = new WinGamepad?[XInput.Users];
        for (var user = 0u; user < XInput.Users; user++)
        {
            XInput.XINPUT_STATE state;
            if (XInput.XInputGetState(user, &state) != XInput.ERROR_SUCCESS) continue;
            var pad = new WinGamepad(dispatcher, user);
            pad.SetInFront(inFront);
            pad.Report(StateOf(state));
            places[user] = pad;
            _pads.Add(pad);
        }
        _thread = new Thread(() => Run(places)) { IsBackground = true, Name = "Cis gamepads" };
        _thread.Start();
    }

    /// <inheritdoc/>
    public IReadOnlyList<IGamepad> Connected => _pads.Connected;

    /// <inheritdoc/>
    public event Action<IGamepad>? ConnectionChanged
    {
        add => _pads.ConnectionChanged += value;
        remove => _pads.ConnectionChanged -= value;
    }

    /// <summary>The app came to the front, or left it.</summary>
    internal void SetInFront(bool inFront)
    {
        if (_inFront == inFront) return;
        _inFront = inFront;
        foreach (var pad in _pads.Connected) pad.SetInFront(inFront);
    }

    /// <summary>Stops the thread as the run ends; no motor is left running.</summary>
    public void Dispose()
    {
        if (_stopping) return;
        _stopping = true;
        _ = Kernel32.SetEvent(_stop);
        _thread.Join();
        _ = Kernel32.CloseHandle(_stop);
        foreach (var pad in _pads.Connected.ToArray()) pad.StopRumble();
    }

    /// <summary>What XInput says a gamepad is at, as the standard layout: its Y goes up, the platform's down.</summary>
    internal static GamepadState StateOf(in XInput.XINPUT_STATE state)
    {
        var pressed = state.wButtons;
        var buttons = GamepadButtons.None;
        Add(XInput.A, GamepadButtons.South);
        Add(XInput.B, GamepadButtons.East);
        Add(XInput.X, GamepadButtons.West);
        Add(XInput.Y, GamepadButtons.North);
        Add(XInput.LeftShoulder, GamepadButtons.LeftShoulder);
        Add(XInput.RightShoulder, GamepadButtons.RightShoulder);
        Add(XInput.Back, GamepadButtons.Select);
        Add(XInput.Start, GamepadButtons.Start);
        Add(XInput.LeftThumb, GamepadButtons.LeftStick);
        Add(XInput.RightThumb, GamepadButtons.RightStick);
        Add(XInput.DPadUp, GamepadButtons.DPadUp);
        Add(XInput.DPadDown, GamepadButtons.DPadDown);
        Add(XInput.DPadLeft, GamepadButtons.DPadLeft);
        Add(XInput.DPadRight, GamepadButtons.DPadRight);
        return new GamepadState(
            buttons,
            GamepadState.Stick(Axis(state.sThumbLX), -Axis(state.sThumbLY)),
            GamepadState.Stick(Axis(state.sThumbRX), -Axis(state.sThumbRY)),
            0,
            0).WithTriggers(state.bLeftTrigger / 255f, state.bRightTrigger / 255f);

        void Add(ushort bit, GamepadButtons button)
        {
            if ((pressed & bit) != 0) buttons |= button;
        }

        // -32768 to 32767: each half by its own end, so both ends are whole.
        static float Axis(short value) => value < 0 ? value / 32768f : value / 32767f;
    }

    private void Run(WinGamepad?[] places)
    {
        // The system's plain waits end at its clock's ticks, 16 ms apart: too coarse to follow a stick.
        var timer = Kernel32.CreateWaitableTimerExW(null, null, Kernel32.TimerHighResolution, Kernel32.TimerAccess);
        try
        {
            var looked = Environment.TickCount64;
            var look = 0u;
            while (!_stopping)
            {
                var reading = Array.Exists(places, pad => pad is not null);
                if (reading && timer != 0)
                {
                    var due = -s_readEvery.Ticks;
                    _ = Kernel32.SetWaitableTimer(timer, &due, 0, null, null, 0);
                    _ = Kernel32.WaitForSingleObjectEx(timer, Kernel32.INFINITE, 0);
                }
                else
                {
                    _ = Kernel32.WaitForSingleObjectEx(_stop, reading ? 1 : LookEveryMilliseconds, 0);
                }
                if (_stopping) return;

                XInput.XINPUT_STATE state;
                for (var user = 0u; user < XInput.Users; user++)
                {
                    if (places[user] is not { } pad) continue;
                    if (XInput.XInputGetState(user, &state) == XInput.ERROR_SUCCESS)
                    {
                        pad.Report(StateOf(state));
                        continue;
                    }
                    places[user] = null;
                    _dispatcher.Post(() => _pads.Remove(pad));
                }
                if (Environment.TickCount64 - looked < LookEveryMilliseconds) continue;
                looked = Environment.TickCount64;
                look = (look + 1) % XInput.Users;
                if (places[look] is null && XInput.XInputGetState(look, &state) == XInput.ERROR_SUCCESS)
                {
                    var found = new WinGamepad(_dispatcher, look);
                    var first = StateOf(state);
                    places[look] = found;
                    _dispatcher.Post(() =>
                    {
                        if (_stopping) return;
                        found.SetInFront(_inFront);
                        _pads.Add(found);
                    });
                    found.Report(first);
                }
            }
        }
        catch (Exception e)
        {
            WinPlatform.ReportFailure(e);
        }
        finally
        {
            if (timer != 0) _ = Kernel32.CloseHandle(timer);
        }
    }
}

/// <summary>A gamepad in one of XInput's places. A rumble goes on until told to stop, which a timer does.</summary>
internal sealed unsafe class WinGamepad : SystemGamepad
{
    private readonly uint _user;
    private readonly DispatcherTimer _rumbled;

    public WinGamepad(Dispatcher dispatcher, uint user)
        : base(dispatcher, "Xbox Controller")
    {
        _user = user;
        _rumbled = dispatcher.CreateTimer(StopRumble);
    }

    /// <inheritdoc/>
    /// <remarks>XInput doesn't say of all that can't; one asked anyway stays still.</remarks>
    public override bool CanRumble => true;

    /// <inheritdoc/>
    protected override void StartRumble(float low, float high, TimeSpan duration)
    {
        Set(low, high);
        if (duration > TimeSpan.Zero && (low > 0 || high > 0)) _rumbled.Start(duration);
        else StopRumble();
    }

    /// <summary>Stops the motors.</summary>
    internal void StopRumble()
    {
        _rumbled.Stop();
        Set(0, 0);
    }

    private void Set(float low, float high)
    {
        var vibration = new XInput.XINPUT_VIBRATION
        {
            wLeftMotorSpeed = (ushort)MathF.Round(low * ushort.MaxValue),
            wRightMotorSpeed = (ushort)MathF.Round(high * ushort.MaxValue),
        };
        _ = XInput.XInputSetState(_user, &vibration);
    }
}
