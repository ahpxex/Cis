using Cis.Interop.Linux;
using static Cis.Interop.Linux.Libc;

namespace Cis.Platform.Linux;

/// <summary>
/// The gamepads (<see cref="IGamepads"/>) as the kernel's input devices (evdev): those with the buttons its gamepad
/// protocol says one has (<c>BTN_SOUTH</c> and a stick), which the login session lets its user read. One thread waits on
/// them all, and on <c>/dev/input</c> for others to come.
/// </summary>
/// <remarks>
/// <para>
/// The kernel's drivers name buttons by where they are, but the one for Xbox's gamepads (<c>xpad</c>) and the same ones
/// over Bluetooth, which name them by the letters printed on them: X, on the left, is then the kernel's upper button.
/// The right stick and the triggers are <c>RX</c>, <c>RY</c>, <c>Z</c> and <c>RZ</c>, or for gamepads that only follow
/// the HID standard <c>Z</c>, <c>RZ</c>, <c>BRAKE</c> and <c>GAS</c>.
/// </para>
/// <para>
/// Every program of the user's reads the same devices, whichever is in front: that those behind see a gamepad at rest is
/// done here (<see cref="SetInFront"/>).
/// </para>
/// </remarks>
internal sealed unsafe class LinuxGamepads : IGamepads, IDisposable
{
    private readonly LinuxPlatform _platform;
    private readonly string _folder;
    private readonly SystemGamepadList<LinuxGamepad> _pads = new();
    private readonly Thread _thread;
    private readonly int _wake;
    private bool _inFront;
    private volatile bool _stopping;

    /// <param name="platform">The platform, whose UI thread the app is told on.</param>
    /// <param name="folder">Where the devices are.</param>
    public LinuxGamepads(LinuxPlatform platform, string folder = "/dev/input")
    {
        _platform = platform;
        _folder = folder;
        _inFront = platform.IsInFront;
        _wake = eventfd(0, EFD_CLOEXEC | EFD_NONBLOCK);
        // Those there already are in the list as it is first read.
        var watch = Watch(folder);
        var devices = new Dictionary<string, LinuxGamepad>(StringComparer.Ordinal);
        foreach (var name in Devices())
        {
            if (LinuxGamepad.TryOpen(platform.Dispatcher, folder, name) is not { } pad) continue;
            pad.SetInFront(_inFront);
            devices.Add(name, pad);
            _pads.Add(pad);
        }
        _thread = new Thread(() => Run(watch, devices)) { IsBackground = true, Name = "Cis gamepads" };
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

    /// <summary>Stops the thread and lets the devices go, as the run ends.</summary>
    public void Dispose()
    {
        if (_stopping) return;
        _stopping = true;
        ulong one = 1;
        _ = write(_wake, &one, sizeof(ulong));
        _thread.Join();
        _ = close(_wake);
    }

    private static int Watch(string folder)
    {
        var watch = inotify_init1(IN_CLOEXEC | IN_NONBLOCK);
        if (watch < 0) return -1;
        // A new device's permissions are set after it is made: that it can be read may come as a change of them.
        fixed (byte* path = GLib.Utf8Z(folder))
        {
            if (inotify_add_watch(watch, path, IN_CREATE | IN_ATTRIB | IN_DELETE) >= 0) return watch;
        }
        _ = close(watch);
        return -1;
    }

    // The event devices there are, in the order they came.
    private List<string> Devices()
    {
        try
        {
            return [.. System.IO.Directory.EnumerateFileSystemEntries(_folder, "event*").Select(path => Path.GetFileName(path)).OrderBy(name => name.Length).ThenBy(name => name, StringComparer.Ordinal)];
        }
        catch (IOException)
        {
            return [];
        }
        catch (UnauthorizedAccessException)
        {
            return [];
        }
    }

    private void Run(int watch, Dictionary<string, LinuxGamepad> devices)
    {
        try
        {
            var waits = Array.Empty<PollFd>();
            var changed = true;
            var names = new List<string>();
            while (!_stopping)
            {
                if (changed)
                {
                    names = [.. devices.Keys];
                    waits = [new PollFd { Fd = _wake, Events = POLLIN }, new PollFd { Fd = watch, Events = POLLIN }, .. names.Select(name => new PollFd { Fd = devices[name].Device, Events = POLLIN })];
                    changed = false;
                }
                int ready;
                fixed (PollFd* polled = waits) ready = poll(polled, (nuint)waits.Length, -1);
                if (ready < 0 && Errno != EINTR) return;
                if (ready <= 0 || _stopping) continue;
                for (var i = 2; i < waits.Length; i++)
                {
                    if (waits[i].Revents == 0) continue;
                    var pad = devices[names[i - 2]];
                    if ((waits[i].Revents & POLLIN) != 0 && pad.Read()) continue;
                    // Unplugged.
                    _ = devices.Remove(names[i - 2]);
                    Remove(pad);
                    changed = true;
                }
                if (waits[1].Revents == 0) continue;
                Drain(watch);
                foreach (var name in Devices())
                {
                    if (devices.ContainsKey(name) || LinuxGamepad.TryOpen(_platform.Dispatcher, _folder, name) is not { } pad) continue;
                    devices.Add(name, pad);
                    Add(pad);
                    changed = true;
                }
            }
        }
        catch (Exception e)
        {
            LinuxPlatform.ReportFailure(e);
        }
        finally
        {
            foreach (var pad in devices.Values) pad.Close();
            if (watch >= 0) _ = close(watch);
        }
    }

    // What changed is found by looking: the events only say that something did.
    private static void Drain(int watch)
    {
        var buffer = stackalloc byte[4096];
        while (read(watch, buffer, 4096) > 0)
        {
        }
    }

    private void Add(LinuxGamepad pad) => _platform.Dispatcher.Post(() =>
    {
        if (_stopping) return;
        pad.SetInFront(_inFront);
        _pads.Add(pad);
    });

    private void Remove(LinuxGamepad pad)
    {
        pad.Close();
        _platform.Dispatcher.Post(() =>
        {
            if (!_stopping) _pads.Remove(pad);
        });
    }
}

/// <summary>An evdev device as a gamepad: read on the gamepads' thread, rumbled from the UI thread.</summary>
internal sealed unsafe class LinuxGamepad : SystemGamepad
{
    // The buttons as the kernel's gamepad protocol names them, by place.
    private static readonly (ushort Code, GamepadButtons Button)[] s_buttons =
    [
        (BTN_SOUTH, GamepadButtons.South), (BTN_EAST, GamepadButtons.East), (BTN_WEST, GamepadButtons.West), (BTN_NORTH, GamepadButtons.North),
        (BTN_TL, GamepadButtons.LeftShoulder), (BTN_TR, GamepadButtons.RightShoulder), (BTN_SELECT, GamepadButtons.Select), (BTN_START, GamepadButtons.Start),
        (BTN_MODE, GamepadButtons.Home), (BTN_THUMBL, GamepadButtons.LeftStick), (BTN_THUMBR, GamepadButtons.RightStick),
        (BTN_DPAD_UP, GamepadButtons.DPadUp), (BTN_DPAD_DOWN, GamepadButtons.DPadDown), (BTN_DPAD_LEFT, GamepadButtons.DPadLeft), (BTN_DPAD_RIGHT, GamepadButtons.DPadRight),
    ];

    private readonly Lock _closing = new();
    private readonly byte[] _keys = new byte[KeyBytes];
    private readonly InputAxis[] _axes = new InputAxis[AxisCount];
    private readonly bool _lettered;
    private readonly (ushort X, ushort Y) _rightStick;
    private readonly (ushort Left, ushort Right) _triggers;
    private readonly bool _hasTriggers;
    private readonly bool _canRumble;
    private int _device;
    private short _effect = -1;

    private LinuxGamepad(Cis.Threading.Dispatcher dispatcher, int device, string name, bool lettered, ReadOnlySpan<byte> axes, bool canRumble)
        : base(dispatcher, name)
    {
        _device = device;
        _lettered = lettered;
        _canRumble = canRumble;
        var pedals = IsSet(axes, ABS_GAS) && IsSet(axes, ABS_BRAKE);
        _rightStick = IsSet(axes, ABS_RX) && IsSet(axes, ABS_RY) ? (ABS_RX, ABS_RY) : (ABS_Z, ABS_RZ);
        _triggers = pedals ? (ABS_BRAKE, ABS_GAS) : (ABS_Z, ABS_RZ);
        _hasTriggers = pedals || (_rightStick.X == ABS_RX && IsSet(axes, ABS_Z) && IsSet(axes, ABS_RZ));
        ReadWhole();
        Report(Compose());
    }

    /// <summary>The device's file descriptor; -1 once closed.</summary>
    public int Device => _device;

    /// <inheritdoc/>
    public override bool CanRumble => _canRumble;

    /// <summary>The device <paramref name="name"/> of <paramref name="folder"/>, if it is a gamepad the user may read.</summary>
    public static LinuxGamepad? TryOpen(Cis.Threading.Dispatcher dispatcher, string folder, string name)
    {
        var path = Path.Join(folder, name);
        // Written to only to rumble.
        var device = OpenDevice(path, O_RDWR);
        var writes = device >= 0;
        if (device < 0) device = OpenDevice(path, O_RDONLY);
        if (device < 0) return null;
        Span<byte> types = stackalloc byte[4];
        Span<byte> keys = stackalloc byte[KeyBytes];
        Span<byte> axes = stackalloc byte[AxisCount / 8];
        if (!ReadInputBits(device, EV_SYN, types) || !ReadInputBits(device, EV_KEY, keys) || !IsSet(keys, BTN_SOUTH)
            || !ReadInputBits(device, EV_ABS, axes) || !IsSet(axes, ABS_X) || !IsSet(axes, ABS_Y))
        {
            _ = close(device);
            return null;
        }
        var rumbles = false;
        if (writes && IsSet(types, EV_FF))
        {
            Span<byte> effects = stackalloc byte[128 / 8];
            rumbles = ReadInputBits(device, EV_FF, effects) && IsSet(effects, FF_RUMBLE);
        }
        _ = ReadInputId(device, out var id);
        var called = ReadInputName(device);
        const ushort Microsoft = 0x045e;
        var lettered = id.Vendor == Microsoft || DriverOf(name) == "xpad";
        return new LinuxGamepad(dispatcher, device, called.Length == 0 ? "Gamepad" : called, lettered, axes, rumbles);
    }

    // The kernel's driver of the device, by the name its folder in /sys points to.
    private static string? DriverOf(string name)
    {
        try
        {
            return Path.GetFileName(File.ResolveLinkTarget($"/sys/class/input/{name}/device/device/driver", returnFinalTarget: false)?.FullName);
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Takes in what the device tells, on the gamepads' thread; false once it is gone.</summary>
    internal bool Read()
    {
        const int Count = 32;
        var events = stackalloc InputEvent[Count];
        while (true)
        {
            var bytes = read(_device, events, (nuint)(Count * sizeof(InputEvent)));
            if (bytes < 0) return Errno is EAGAIN or EINTR;
            if (bytes == 0) return false;
            for (var i = 0; i < bytes / sizeof(InputEvent); i++) Take(events[i]);
        }
    }

    private void Take(in InputEvent told)
    {
        switch (told.Type)
        {
            case EV_KEY when told.Code < KeyBytes * 8:
                var bit = (byte)(1 << (told.Code & 7));
                if (told.Value != 0) _keys[told.Code >> 3] |= bit;
                else _keys[told.Code >> 3] &= (byte)~bit;
                break;
            case EV_ABS when told.Code < AxisCount:
                _axes[told.Code].Value = told.Value;
                break;
            case EV_SYN when told.Code == SYN_DROPPED:
                // More came than the kernel kept: as it is now.
                ReadWhole();
                break;
            case EV_SYN when told.Code == SYN_REPORT:
                Report(Compose());
                break;
        }
    }

    private void ReadWhole()
    {
        _ = ReadInputKeys(_device, _keys);
        for (ushort axis = 0; axis < ABS_HAT0Y + 1; axis++) _ = ReadInputAxis(_device, axis, out _axes[axis]);
    }

    private GamepadState Compose()
    {
        var buttons = GamepadButtons.None;
        foreach (var (code, button) in s_buttons)
        {
            if (!IsSet(_keys, code)) continue;
            buttons |= !_lettered ? button : button switch
            {
                GamepadButtons.West => GamepadButtons.North,
                GamepadButtons.North => GamepadButtons.West,
                _ => button,
            };
        }
        // A directional pad told as an axis each way.
        if (_axes[ABS_HAT0X].Value < 0) buttons |= GamepadButtons.DPadLeft;
        if (_axes[ABS_HAT0X].Value > 0) buttons |= GamepadButtons.DPadRight;
        if (_axes[ABS_HAT0Y].Value < 0) buttons |= GamepadButtons.DPadUp;
        if (_axes[ABS_HAT0Y].Value > 0) buttons |= GamepadButtons.DPadDown;
        var (left, right) = _hasTriggers
            ? (Along(_triggers.Left), Along(_triggers.Right))
            : (IsSet(_keys, BTN_TL2) ? 1f : 0, IsSet(_keys, BTN_TR2) ? 1f : 0);
        return new GamepadState(buttons, Stick(ABS_X, ABS_Y), Stick(_rightStick.X, _rightStick.Y), 0, 0).WithTriggers(left, right);
    }

    // How far along its range an axis is, from 0 to 1; one the device lacks is nowhere.
    private float Along(ushort axis)
    {
        ref readonly var read = ref _axes[axis];
        return read.Maximum <= read.Minimum ? 0 : ((float)read.Value - read.Minimum) / ((float)read.Maximum - read.Minimum);
    }

    private Point Stick(ushort x, ushort y) =>
        _axes[x].Maximum <= _axes[x].Minimum || _axes[y].Maximum <= _axes[y].Minimum ? default : GamepadState.Stick((Along(x) * 2) - 1, (Along(y) * 2) - 1);

    /// <inheritdoc/>
    protected override void StartRumble(float low, float high, TimeSpan duration)
    {
        lock (_closing)
        {
            if (_device < 0) return;
            if (low <= 0 && high <= 0)
            {
                if (_effect >= 0) Play(0);
                return;
            }
            var effect = new ForceEffect
            {
                Type = FF_RUMBLE,
                Id = _effect,
                Length = (ushort)Math.Max(1, duration.TotalMilliseconds),
                Strong = (ushort)(low * ushort.MaxValue),
                Weak = (ushort)(high * ushort.MaxValue),
            };
            if (!UploadEffect(_device, ref effect)) return;
            _effect = effect.Id;
            Play(1);
        }
    }

    private void Play(int times)
    {
        var play = new InputEvent { Type = EV_FF, Code = (ushort)_effect, Value = times };
        _ = write(_device, &play, (nuint)sizeof(InputEvent));
    }

    /// <summary>Lets the device go, on the gamepads' thread; the kernel stops what it rumbles.</summary>
    internal void Close()
    {
        lock (_closing)
        {
            if (_device < 0) return;
            _ = close(_device);
            _device = -1;
        }
    }
}
