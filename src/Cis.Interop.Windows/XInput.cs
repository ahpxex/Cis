using System.Runtime.InteropServices;

namespace Cis.Interop.Windows;

/// <summary>Xbox's gamepads, and those that speak as one (Xinput.h), in four numbered places.</summary>
internal static unsafe partial class XInput
{
    private const string Library = "xinput1_4.dll";

    /// <summary>How many places there are (XUSER_MAX_COUNT).</summary>
    public const int Users = 4;

    public const uint ERROR_SUCCESS = 0;

    // XINPUT_GAMEPAD's buttons.
    public const ushort DPadUp = 0x0001;
    public const ushort DPadDown = 0x0002;
    public const ushort DPadLeft = 0x0004;
    public const ushort DPadRight = 0x0008;
    public const ushort Start = 0x0010;
    public const ushort Back = 0x0020;
    public const ushort LeftThumb = 0x0040;
    public const ushort RightThumb = 0x0080;
    public const ushort LeftShoulder = 0x0100;
    public const ushort RightShoulder = 0x0200;
    public const ushort A = 0x1000;
    public const ushort B = 0x2000;
    public const ushort X = 0x4000;
    public const ushort Y = 0x8000;

    /// <summary>The state of the gamepad in place <paramref name="user"/>; fails (ERROR_DEVICE_NOT_CONNECTED) when it is empty.</summary>
    [LibraryImport(Library)]
    public static partial uint XInputGetState(uint user, XINPUT_STATE* state);

    /// <summary>Has its motors run as said, until said otherwise.</summary>
    [LibraryImport(Library)]
    public static partial uint XInputSetState(uint user, XINPUT_VIBRATION* vibration);

    [StructLayout(LayoutKind.Sequential)]
    public struct XINPUT_STATE
    {
        /// <summary>Goes up with each change.</summary>
        public uint dwPacketNumber;
        public ushort wButtons;
        public byte bLeftTrigger;
        public byte bRightTrigger;

        /// <summary>The sticks, from -32768 to 32767, up positive.</summary>
        public short sThumbLX;
        public short sThumbLY;
        public short sThumbRX;
        public short sThumbRY;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct XINPUT_VIBRATION
    {
        /// <summary>The heavy motor's strength.</summary>
        public ushort wLeftMotorSpeed;

        /// <summary>The light one's.</summary>
        public ushort wRightMotorSpeed;
    }
}
