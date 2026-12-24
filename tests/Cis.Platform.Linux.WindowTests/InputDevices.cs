using System.Runtime.InteropServices;
using Cis.Interop.Linux;

namespace Cis.Platform.Linux.WindowTests;

/// <summary>
/// The compositor's virtual keyboard and pointer (<c>zwp_virtual_keyboard_v1</c>, <c>zwlr_virtual_pointer_v1</c>), on a
/// Wayland connection of their own: input the compositor delivers to the window as a user's, through the seat, as no
/// client can make input any other way. They join the compositor's first seat; its keyboard has the default keymap
/// (US English unless the environment says otherwise), the one this side presses keys of.
/// </summary>
internal sealed unsafe partial class InputDevices : IDisposable, WlRegistry.IEvents
{
    private nint _display;
    private nint _registry;
    private nint _seat;
    private nint _keyboardManager;
    private nint _pointerManager;
    private nint _keyboard;
    private nint _pointer;
    private uint _shiftMask, _controlMask, _altMask;

    private InputDevices()
    {
    }

    /// <summary>Connects to the compositor and makes the devices; null, saying why, where it has none.</summary>
    public static InputDevices? Create(out string? missing)
    {
        var devices = new InputDevices();
        devices._display = WaylandClient.wl_display_connect(null);
        if (devices._display == 0)
        {
            missing = "no Wayland compositor (WAYLAND_DISPLAY) to connect to";
            return null;
        }
        devices._registry = WlDisplay.GetRegistry(devices._display);
        WlRegistry.Listen(devices._registry, devices);
        _ = WaylandClient.wl_display_roundtrip(devices._display);
        WaylandProxies.ThrowIfDispatchFailed();
        missing = devices._seat == 0 ? "no seat" : devices._keyboardManager == 0 ? "no virtual keyboards (zwp_virtual_keyboard_manager_v1)"
            : devices._pointerManager == 0 ? "no virtual pointers (zwlr_virtual_pointer_manager_v1)" : null;
        if (missing is not null)
        {
            devices.Dispose();
            return null;
        }
        devices._pointer = ZwlrVirtualPointerManagerV1.CreateVirtualPointer(devices._pointerManager, devices._seat);
        devices._keyboard = ZwpVirtualKeyboardManagerV1.CreateVirtualKeyboard(devices._keyboardManager, devices._seat);
        devices.UploadKeymap();
        _ = WaylandClient.wl_display_roundtrip(devices._display);
        return devices;
    }

    void WlRegistry.IEvents.Global(nint proxy, uint name, string? @interface, uint versionValue)
    {
        switch (@interface)
        {
            case "wl_seat" when _seat == 0:
                _seat = WlRegistry.Bind(proxy, name, WlSeat.Interface, Math.Min(versionValue, 5));
                break;
            case "zwp_virtual_keyboard_manager_v1":
                _keyboardManager = WlRegistry.Bind(proxy, name, ZwpVirtualKeyboardManagerV1.Interface, 1);
                break;
            case "zwlr_virtual_pointer_manager_v1":
                _pointerManager = WlRegistry.Bind(proxy, name, ZwlrVirtualPointerManagerV1.Interface, Math.Min(versionValue, 2));
                break;
        }
    }

    /// <summary>Gives the virtual keyboard libxkbcommon's default keymap, and finds its modifiers' masks.</summary>
    private void UploadKeymap()
    {
        var context = Xkb.xkb_context_new(0);
        var keymap = Xkb.xkb_keymap_new_from_names(context, null, 0);
        if (keymap == 0) throw new InvalidOperationException("libxkbcommon has no default keymap.");
        _shiftMask = Mask(keymap, "Shift"u8);
        _controlMask = Mask(keymap, "Control"u8);
        _altMask = Mask(keymap, "Mod1"u8);
        var text = Xkb.xkb_keymap_get_as_string(keymap, Xkb.XKB_KEYMAP_FORMAT_TEXT_V1);
        try
        {
            var length = (int)new ReadOnlySpan<byte>(text, int.MaxValue).IndexOf((byte)0) + 1;
            var name = "cis-keymap\0"u8;
            int fd;
            fixed (byte* n = name) fd = Libc.memfd_create(n, Libc.MFD_CLOEXEC);
            if (fd < 0 || Libc.ftruncate(fd, length) != 0) throw new InvalidOperationException("No memory file for the keymap.");
            var map = Libc.mmap(0, (nuint)length, Libc.PROT_READ | Libc.PROT_WRITE, Libc.MAP_SHARED, fd, 0);
            new ReadOnlySpan<byte>(text, length).CopyTo(new Span<byte>((void*)map, length));
            _ = Libc.munmap(map, (nuint)length);
            ZwpVirtualKeyboardV1.Keymap(_keyboard, (uint)WlKeyboard.KeymapFormat.XkbV1, fd, (uint)length);
            _ = Libc.close(fd);
        }
        finally
        {
            free(text);
            Xkb.xkb_keymap_unref(keymap);
            Xkb.xkb_context_unref(context);
        }

        static uint Mask(nint keymap, ReadOnlySpan<byte> name)
        {
            var bytes = stackalloc byte[name.Length + 1];
            name.CopyTo(new Span<byte>(bytes, name.Length));
            bytes[name.Length] = 0;
            var index = Xkb.xkb_keymap_mod_get_index(keymap, bytes);
            return index == Xkb.XKB_MOD_INVALID ? 0 : 1u << (int)index;
        }
    }

    [LibraryImport("libc")]
    private static partial void free(void* pointer);

    private static uint Now => (uint)Environment.TickCount64;

    /// <summary>Holds <paramref name="modifiers"/> (Shift, Control, Alt), as the keymap's state says.</summary>
    public void Hold(KeyModifiers modifiers)
    {
        var mask = ((modifiers & KeyModifiers.Shift) != 0 ? _shiftMask : 0) | ((modifiers & KeyModifiers.Control) != 0 ? _controlMask : 0)
            | ((modifiers & KeyModifiers.Alt) != 0 ? _altMask : 0);
        ZwpVirtualKeyboardV1.Modifiers(_keyboard, mask, 0, 0, 0);
        Flush();
    }

    /// <summary>Presses or releases the key at the Linux event code <paramref name="code"/>.</summary>
    public void Key(uint code, bool down)
    {
        ZwpVirtualKeyboardV1.Key(_keyboard, Now, code, down ? 1u : 0u);
        Flush();
    }

    /// <summary>Moves the pointer to <paramref name="x"/>, <paramref name="y"/> of an output layout <paramref name="width"/> by <paramref name="height"/>.</summary>
    public void MoveTo(uint x, uint y, uint width, uint height)
    {
        ZwlrVirtualPointerV1.MotionAbsolute(_pointer, Now, x, y, width, height);
        ZwlrVirtualPointerV1.Frame(_pointer);
        Flush();
    }

    /// <summary>Moves the pointer by <paramref name="dx"/>, <paramref name="dy"/>, as a mouse does.</summary>
    public void MoveBy(double dx, double dy)
    {
        ZwlrVirtualPointerV1.Motion(_pointer, Now, dx, dy);
        ZwlrVirtualPointerV1.Frame(_pointer);
        Flush();
    }

    /// <summary>Presses or releases the button at the Linux event code <paramref name="button"/> (<c>BTN_LEFT</c> 0x110).</summary>
    public void Button(uint button, bool down)
    {
        ZwlrVirtualPointerV1.Button(_pointer, Now, button, down ? WlPointer.ButtonState.Pressed : WlPointer.ButtonState.Released);
        ZwlrVirtualPointerV1.Frame(_pointer);
        Flush();
    }

    /// <summary>Turns a wheel <paramref name="notches"/> notches, positive toward the user, which scrolls down the page.</summary>
    public void Wheel(int notches)
    {
        ZwlrVirtualPointerV1.AxisSource(_pointer, WlPointer.AxisSource.Wheel);
        ZwlrVirtualPointerV1.AxisDiscrete(_pointer, Now, WlPointer.Axis.VerticalScroll, notches * 15.0, notches);
        ZwlrVirtualPointerV1.Frame(_pointer);
        Flush();
    }

    /// <summary>
    /// Scrolls with fingers on a touchpad by <paramref name="deltas"/>, one frame each <paramref name="interval"/> ms
    /// apart, then lifts them <paramref name="lift"/> ms after the last: stamped so that they lift now, which decides
    /// whether the scroll is thrown on (fingers still for a while before lifting throw nothing).
    /// </summary>
    public void FingerScroll(ReadOnlySpan<double> deltas, uint interval, uint lift)
    {
        var lifted = Now;
        var time = unchecked(lifted - lift - (uint)Math.Max(0, deltas.Length - 1) * interval);
        foreach (var delta in deltas)
        {
            ZwlrVirtualPointerV1.AxisSource(_pointer, WlPointer.AxisSource.Finger);
            ZwlrVirtualPointerV1.Axis(_pointer, time, WlPointer.Axis.VerticalScroll, delta);
            ZwlrVirtualPointerV1.Frame(_pointer);
            time = unchecked(time + interval);
        }
        ZwlrVirtualPointerV1.AxisSource(_pointer, WlPointer.AxisSource.Finger);
        ZwlrVirtualPointerV1.AxisStop(_pointer, lifted, WlPointer.Axis.VerticalScroll);
        ZwlrVirtualPointerV1.Frame(_pointer);
        Flush();
    }

    private void Flush()
    {
        if (WaylandClient.wl_display_flush(_display) < 0) throw new InvalidOperationException("The input devices' connection broke.");
    }

    public void Dispose()
    {
        if (_display == 0) return;
        if (_keyboard != 0) ZwpVirtualKeyboardV1.Destroy(_keyboard);
        if (_pointer != 0) ZwlrVirtualPointerV1.Destroy(_pointer);
        _ = WaylandClient.wl_display_flush(_display);
        WaylandClient.wl_display_disconnect(_display);
        _display = 0;
    }
}
