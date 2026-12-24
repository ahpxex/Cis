using System.Runtime.InteropServices;
using System.Text;
using Cis.Interop.Linux.Tests;
using static Cis.Interop.Linux.Libc;

namespace Cis.Platform.Linux.Tests;

/// <summary>
/// Gamepads through the kernel (<see cref="LinuxGamepads"/>): made by the test with <c>/dev/uinput</c> where the user may
/// use it, and read back as real ones, motors included. <c>CIS_REQUIRE_UINPUT=1</c> (CI's Linux job, which allows it)
/// makes them fail rather than skip without.
/// </summary>
public sealed partial class GamepadTests(PrivateBus bus) : IClassFixture<PrivateBus>
{
    [Fact]
    public async Task A_gamepad_comes_is_read_rumbles_and_goes()
    {
        RequireUinput();
        bus.Require();
        await using var session = await ShellSession.StartAsync(bus);
        var gamepads = (await session.Ui.Run(() => session.Platform.Gamepads))!;
        var told = new List<string>();
        await session.Ui.Run(() => gamepads.ConnectionChanged += pad => told.Add($"{pad.Name} {pad.IsConnected}"));
        using (var device = new VirtualGamepad("Cis Test Pad", vendor: 0x1209))
        {
            await BusChecks.Until(() => session.Ui.Run(() => Find(gamepads, "Cis Test Pad") is not null), "the gamepad");
            var pad = (await session.Ui.Run(() => Find(gamepads, "Cis Test Pad")))!;
            Assert.Equal(default, await session.Ui.Run(() => pad.State));

            device.Tell((EV_KEY, BTN_SOUTH, 1), (EV_KEY, BTN_WEST, 1), (EV_ABS, ABS_X, 32767), (EV_ABS, ABS_RY, -32768), (EV_ABS, ABS_Z, 255), (EV_ABS, ABS_HAT0Y, -1));
            const GamepadButtons Held = GamepadButtons.South | GamepadButtons.West | GamepadButtons.DPadUp | GamepadButtons.LeftTrigger;
            await BusChecks.Until(() => session.Ui.Run(() => pad.State.Buttons == Held), "what is held");
            var state = await session.Ui.Run(() => pad.State);
            Assert.Equal((1f, -1f, 1f, 0f), (state.LeftStick.X, state.RightStick.Y, state.LeftTrigger, state.RightTrigger), Near);

            Assert.True(pad.CanRumble);
            var asked = device.TakeRumbleAsync();
            await session.Ui.Run(() => pad.Rumble(1, 0.5f, TimeSpan.FromMilliseconds(200)));
            Assert.Equal((ushort.MaxValue, ushort.MaxValue / 2, 200), await asked.Within());
        }
        await BusChecks.Until(() => session.Ui.Run(() => told.Count == 2), "it to be gone");
        Assert.Equal(["Cis Test Pad True", "Cis Test Pad False"], told);
        Assert.Null(await session.Ui.Run(() => Find(gamepads, "Cis Test Pad")));
    }

    /// <summary>Xbox's kernel driver names the buttons by their letters: X, on the left, comes as the kernel's upper button.</summary>
    [Fact]
    public async Task An_xbox_gamepads_letters_are_read_by_place()
    {
        RequireUinput();
        bus.Require();
        using var device = new VirtualGamepad("Cis Test Xbox Pad", vendor: 0x045e);
        await using var session = await ShellSession.StartAsync(bus);
        var gamepads = (await session.Ui.Run(() => session.Platform.Gamepads))!;
        await BusChecks.Until(() => session.Ui.Run(() => Find(gamepads, "Cis Test Xbox Pad") is not null), "the gamepad");
        var pad = (await session.Ui.Run(() => Find(gamepads, "Cis Test Xbox Pad")))!;
        device.Tell((EV_KEY, BTN_NORTH, 1));
        await BusChecks.Until(() => session.Ui.Run(() => pad.State.Buttons == GamepadButtons.West), "X on the left");
    }

    private static IGamepad? Find(IGamepads gamepads, string name) => gamepads.Connected.FirstOrDefault(pad => pad.Name == name);

    private static bool Near((float, float, float, float) a, (float, float, float, float) b) =>
        Math.Abs(a.Item1 - b.Item1) < 0.01f && Math.Abs(a.Item2 - b.Item2) < 0.01f && Math.Abs(a.Item3 - b.Item3) < 0.01f && Math.Abs(a.Item4 - b.Item4) < 0.01f;

    private static void RequireUinput()
    {
        var device = open("/dev/uinput", O_RDWR);
        if (device >= 0)
        {
            _ = close(device);
            return;
        }
        const string Why = "/dev/uinput isn't the user's to use";
        if (Environment.GetEnvironmentVariable("CIS_REQUIRE_UINPUT") == "1") Assert.Fail($"{Why}, and CIS_REQUIRE_UINPUT is set.");
        Assert.Skip($"{Why}: no gamepad of the test's own can be made.");
    }

    [LibraryImport("libc", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int open(string path, int flags);

    [LibraryImport("libc", SetLastError = true)]
    private static partial int ioctl(int device, nuint request, nint argument);

    /// <summary>A gamepad in the kernel, as an Xbox's reads: sticks, triggers, a directional pad and two motors.</summary>
    private sealed unsafe class VirtualGamepad : IDisposable
    {
        // linux/uinput.h.
        private const nuint UI_DEV_CREATE = 0x5501;
        private const nuint UI_DEV_DESTROY = 0x5502;
        private const nuint UI_DEV_SETUP = 0x405C5503;
        private const nuint UI_ABS_SETUP = 0x401C5504;
        private const nuint UI_SET_EVBIT = 0x40045564;
        private const nuint UI_SET_KEYBIT = 0x40045565;
        private const nuint UI_SET_FFBIT = 0x4004556B;
        private const nuint UI_BEGIN_FF_UPLOAD = 0xC06855C8;
        private const nuint UI_END_FF_UPLOAD = 0x406855C9;
        private const ushort EV_UINPUT = 0x0101;
        private const ushort UI_FF_UPLOAD = 1;

        private readonly int _device;

        public VirtualGamepad(string name, ushort vendor)
        {
            _device = open("/dev/uinput", O_RDWR);
            Assert.True(_device >= 0, "uinput opens");
            foreach (var type in (ReadOnlySpan<ushort>)[EV_KEY, EV_ABS, EV_FF]) Ask(UI_SET_EVBIT, type);
            foreach (var key in (ReadOnlySpan<ushort>)[BTN_SOUTH, BTN_EAST, BTN_NORTH, BTN_WEST, BTN_TL, BTN_TR, BTN_SELECT, BTN_START, BTN_MODE, BTN_THUMBL, BTN_THUMBR]) Ask(UI_SET_KEYBIT, key);
            Ask(UI_SET_FFBIT, FF_RUMBLE);
            foreach (var stick in (ReadOnlySpan<ushort>)[ABS_X, ABS_Y, ABS_RX, ABS_RY]) Axis(stick, -32768, 32767);
            Axis(ABS_Z, 0, 255);
            Axis(ABS_RZ, 0, 255);
            Axis(ABS_HAT0X, -1, 1);
            Axis(ABS_HAT0Y, -1, 1);
            // struct uinput_setup: the id (bus, vendor, product, version), the name, how many effects it keeps.
            var setup = stackalloc byte[92];
            new Span<byte>(setup, 92).Clear();
            *(ushort*)setup = 3;
            *(ushort*)(setup + 2) = vendor;
            *(ushort*)(setup + 4) = 1;
            Encoding.UTF8.GetBytes(name, new Span<byte>(setup + 8, 79));
            *(uint*)(setup + 88) = 4;
            Ask(UI_DEV_SETUP, (nint)setup);
            Ask(UI_DEV_CREATE, 0);
        }

        /// <summary>Events told together, as the device's driver would.</summary>
        public void Tell(params (ushort Type, ushort Code, int Value)[] events)
        {
            foreach (var (type, code, value) in events) Write(type, code, value);
            Write(EV_SYN, SYN_REPORT, 0);
        }

        /// <summary>Takes the effect the app uploads as the driver would, and waits for it to be played.</summary>
        public Task<(int Strong, int Weak, int Milliseconds)> TakeRumbleAsync() => Task.Run(() =>
        {
            (int, int, int) effect = default;
            var id = -1;
            InputEvent told;
            var upload = stackalloc byte[104];
            while (read(_device, &told, (nuint)sizeof(InputEvent)) == sizeof(InputEvent))
            {
                if (told.Type == EV_UINPUT && told.Code == UI_FF_UPLOAD)
                {
                    // struct uinput_ff_upload: the request, the answer, the effect, the one it replaces.
                    new Span<byte>(upload, 104).Clear();
                    *(int*)upload = told.Value;
                    Ask(UI_BEGIN_FF_UPLOAD, (nint)upload);
                    var asked = (ForceEffect*)(upload + 8);
                    effect = (asked->Strong, asked->Weak, asked->Length);
                    id = asked->Id;
                    *(int*)(upload + 4) = 0;
                    Ask(UI_END_FF_UPLOAD, (nint)upload);
                }
                else if (told.Type == EV_FF && told.Code == id && told.Value == 1)
                {
                    return effect;
                }
            }
            throw new InvalidOperationException("The device went before it was rumbled.");
        });

        public void Dispose()
        {
            _ = ioctl(_device, UI_DEV_DESTROY, 0);
            _ = close(_device);
        }

        // struct uinput_abs_setup: the axis, and its input_absinfo (value, minimum, maximum, fuzz, flat, resolution).
        private void Axis(ushort axis, int minimum, int maximum)
        {
            var setup = stackalloc int[7];
            new Span<int>(setup, 7).Clear();
            *(ushort*)setup = axis;
            setup[2] = minimum;
            setup[3] = maximum;
            Ask(UI_ABS_SETUP, (nint)setup);
        }

        private void Write(ushort type, ushort code, int value)
        {
            var told = new InputEvent { Type = type, Code = code, Value = value };
            Assert.Equal(sizeof(InputEvent), write(_device, &told, (nuint)sizeof(InputEvent)));
        }

        private void Ask(nuint request, nint argument) =>
            Assert.True(ioctl(_device, request, argument) >= 0, $"uinput takes 0x{request:x} (error {Marshal.GetLastPInvokeError()})");
    }
}
