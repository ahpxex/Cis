using System.Runtime.InteropServices;

namespace Cis.Interop.Linux;

/// <summary>
/// The kernel's input devices (<c>/dev/input/event*</c>, evdev) and the watching of a folder (inotify): what
/// <c>linux/input.h</c>, <c>linux/input-event-codes.h</c> and <c>sys/inotify.h</c> define, for 64-bit Linux.
/// </summary>
internal static unsafe partial class Libc
{
    public const int O_RDWR = 2;

    /// <summary><c>ENODEV</c>: the device was unplugged.</summary>
    public const int ENODEV = 19;

    public const uint IN_ATTRIB = 0x4;
    public const uint IN_CREATE = 0x100;
    public const uint IN_DELETE = 0x200;
    public const int IN_NONBLOCK = 0x800;
    public const int IN_CLOEXEC = 0x80000;

    // Event types.
    public const ushort EV_SYN = 0;
    public const ushort EV_KEY = 1;
    public const ushort EV_ABS = 3;
    public const ushort EV_FF = 0x15;
    public const ushort SYN_REPORT = 0;
    public const ushort SYN_DROPPED = 3;

    // Buttons (Documentation/input/gamepad.rst: named by where they are).
    public const ushort BTN_SOUTH = 0x130;
    public const ushort BTN_EAST = 0x131;
    public const ushort BTN_NORTH = 0x133;
    public const ushort BTN_WEST = 0x134;
    public const ushort BTN_TL = 0x136;
    public const ushort BTN_TR = 0x137;
    public const ushort BTN_TL2 = 0x138;
    public const ushort BTN_TR2 = 0x139;
    public const ushort BTN_SELECT = 0x13a;
    public const ushort BTN_START = 0x13b;
    public const ushort BTN_MODE = 0x13c;
    public const ushort BTN_THUMBL = 0x13d;
    public const ushort BTN_THUMBR = 0x13e;
    public const ushort BTN_DPAD_UP = 0x220;
    public const ushort BTN_DPAD_DOWN = 0x221;
    public const ushort BTN_DPAD_LEFT = 0x222;
    public const ushort BTN_DPAD_RIGHT = 0x223;

    // Axes.
    public const ushort ABS_X = 0;
    public const ushort ABS_Y = 1;
    public const ushort ABS_Z = 2;
    public const ushort ABS_RX = 3;
    public const ushort ABS_RY = 4;
    public const ushort ABS_RZ = 5;
    public const ushort ABS_GAS = 9;
    public const ushort ABS_BRAKE = 10;
    public const ushort ABS_HAT0X = 0x10;
    public const ushort ABS_HAT0Y = 0x11;

    public const ushort FF_RUMBLE = 0x50;

    /// <summary>The bytes of a bitmap of every key (<c>KEY_CNT</c>, 0x300 bits).</summary>
    public const int KeyBytes = 0x300 / 8;

    /// <summary>The number of axes (<c>ABS_CNT</c>).</summary>
    public const int AxisCount = 0x40;

    private const uint IocWrite = 1;
    private const uint IocRead = 2;

    [LibraryImport("libc", SetLastError = true)]
    public static partial int inotify_init1(int flags);

    [LibraryImport("libc", SetLastError = true)]
    public static partial int inotify_add_watch(int fd, byte* path, uint mask);

    // ioctl is variadic; on the 64-bit Linux ABIs (x86-64, AArch64) an integer or pointer argument is passed alike.
    [LibraryImport("libc", SetLastError = true, EntryPoint = "ioctl")]
    private static partial int Ioctl(int fd, nuint request, void* argument);

    [LibraryImport("libc", SetLastError = true, EntryPoint = "ioctl")]
    private static partial int Ioctl(int fd, nuint request, nint argument);

    // _IOC of asm-generic/ioctl.h, for input devices ('E').
    private static nuint Request(uint direction, uint number, int size) => (direction << 30) | ((uint)size << 16) | ('E' << 8) | number;

    /// <summary>Opens <paramref name="path"/> for reading, and writing where <paramref name="flags"/> say; -1 when it can't be.</summary>
    public static int OpenDevice(string path, int flags)
    {
        fixed (byte* name = GLib.Utf8Z(path)) return open(name, flags | O_CLOEXEC | O_NONBLOCK, 0);
    }

    /// <summary><c>EVIOCGID</c>: what bus the device is on, and who made it.</summary>
    public static bool ReadInputId(int fd, out InputId id)
    {
        fixed (InputId* read = &id) return Ioctl(fd, Request(IocRead, 0x02, sizeof(InputId)), read) >= 0;
    }

    /// <summary><c>EVIOCGNAME</c>: the device's name, as its driver has it; empty when it has none.</summary>
    public static string ReadInputName(int fd)
    {
        var name = stackalloc byte[256];
        var length = Ioctl(fd, Request(IocRead, 0x06, 256), name);
        return length <= 0 ? "" : System.Text.Encoding.UTF8.GetString(name, length).TrimEnd('\0');
    }

    /// <summary><c>EVIOCGBIT</c>: which codes of <paramref name="type"/> the device has, a bit each (type 0: which types).</summary>
    public static bool ReadInputBits(int fd, ushort type, Span<byte> bits)
    {
        bits.Clear();
        fixed (byte* read = bits) return Ioctl(fd, Request(IocRead, 0x20u + type, bits.Length), read) >= 0;
    }

    /// <summary><c>EVIOCGKEY</c>: the keys and buttons held now, a bit each.</summary>
    public static bool ReadInputKeys(int fd, Span<byte> bits)
    {
        bits.Clear();
        fixed (byte* read = bits) return Ioctl(fd, Request(IocRead, 0x18, bits.Length), read) >= 0;
    }

    /// <summary><c>EVIOCGABS</c>: where an axis is, and its range.</summary>
    public static bool ReadInputAxis(int fd, ushort axis, out InputAxis read)
    {
        fixed (InputAxis* into = &read) return Ioctl(fd, Request(IocRead, 0x40u + axis, sizeof(InputAxis)), into) >= 0;
    }

    /// <summary><c>EVIOCSFF</c>: gives the device an effect to play, or changes one it has; its id goes into the effect.</summary>
    public static bool UploadEffect(int fd, ref ForceEffect effect)
    {
        fixed (ForceEffect* upload = &effect) return Ioctl(fd, Request(IocWrite, 0x80, sizeof(ForceEffect)), upload) >= 0;
    }

    /// <summary><c>EVIOCRMFF</c>: takes an effect back.</summary>
    public static void RemoveEffect(int fd, int id) => _ = Ioctl(fd, Request(IocWrite, 0x81, sizeof(int)), (nint)id);

    /// <summary>Whether bit <paramref name="code"/> is set in a bitmap the kernel wrote.</summary>
    public static bool IsSet(ReadOnlySpan<byte> bits, int code) => (bits[code >> 3] & (1 << (code & 7))) != 0;

    /// <summary><c>struct input_event</c>.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct InputEvent
    {
        public long Seconds;
        public long Microseconds;
        public ushort Type;
        public ushort Code;
        public int Value;
    }

    /// <summary><c>struct input_id</c>.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct InputId
    {
        public ushort Bus;
        public ushort Vendor;
        public ushort Product;
        public ushort Version;
    }

    /// <summary><c>struct input_absinfo</c>.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct InputAxis
    {
        public int Value;
        public int Minimum;
        public int Maximum;
        public int Fuzz;
        public int Flat;
        public int Resolution;
    }

    /// <summary><c>struct ff_effect</c>, for a rumble: the union after its head is 32 bytes, for its largest kind.</summary>
    [StructLayout(LayoutKind.Explicit, Size = 48)]
    public struct ForceEffect
    {
        [FieldOffset(0)]
        public ushort Type;

        /// <summary>-1 for a new one.</summary>
        [FieldOffset(2)]
        public short Id;

        /// <summary>How long it plays, in milliseconds.</summary>
        [FieldOffset(10)]
        public ushort Length;

        /// <summary>The heavy motor's strength.</summary>
        [FieldOffset(16)]
        public ushort Strong;

        /// <summary>The light motor's.</summary>
        [FieldOffset(18)]
        public ushort Weak;
    }
}
