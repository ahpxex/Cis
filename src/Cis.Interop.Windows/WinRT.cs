using System.Runtime.InteropServices;

namespace Cis.Interop.Windows;

/// <summary>
/// Making Windows Runtime objects and their strings (<c>combase.dll</c>), for the few system settings only the Windows
/// Runtime gives (the user's colors). A runtime object is a COM object: its interfaces are called as the others are
/// (<see cref="Com"/>), its first six slots <c>IInspectable</c>'s.
/// </summary>
internal static unsafe partial class Combase
{
    /// <summary>A string the runtime owns (HSTRING), made from <paramref name="length"/> characters; the caller deletes it.</summary>
    [LibraryImport("combase.dll")]
    public static partial int WindowsCreateString(char* text, uint length, nint* hstring);

    [LibraryImport("combase.dll")]
    public static partial int WindowsDeleteString(nint hstring);

    /// <summary>
    /// A new object of the runtime class named <paramref name="classId"/>, made with its default constructor, as an
    /// <c>IInspectable</c> the caller owns. The thread must be in a COM apartment.
    /// </summary>
    [LibraryImport("combase.dll")]
    public static partial int RoActivateInstance(nint classId, void** instance);

    /// <summary>A new object of the runtime class <paramref name="name"/>, queried for <paramref name="iid"/>, which the caller owns; null where the system has neither.</summary>
    public static void* Activate(string name, Guid iid)
    {
        nint classId;
        fixed (char* text = name)
        {
            if (WindowsCreateString(text, (uint)name.Length, &classId) < 0) return null;
        }
        try
        {
            void* inspectable;
            if (RoActivateInstance(classId, &inspectable) < 0 || inspectable is null) return null;
            void* wanted = null;
            _ = ((IUnknown*)inspectable)->QueryInterface(&iid, &wanted);
            _ = ((IUnknown*)inspectable)->Release();
            return wanted;
        }
        finally
        {
            _ = WindowsDeleteString(classId);
        }
    }
}

/// <summary>A color as the Windows Runtime gives it (<c>Windows.UI.Color</c>): sRGB, straight alpha, alpha first.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct WinRTColor
{
    public byte A;
    public byte R;
    public byte G;
    public byte B;
}

/// <summary>Which of the user's colors <see cref="IUISettings3.GetColorValue"/> gives (<c>Windows.UI.ViewManagement.UIColorType</c>).</summary>
internal static class UIColorType
{
    public const int Background = 0;
    public const int Foreground = 1;
    public const int AccentDark3 = 2;
    public const int AccentDark2 = 3;
    public const int AccentDark1 = 4;
    public const int Accent = 5;
    public const int AccentLight1 = 6;
    public const int AccentLight2 = 7;
    public const int AccentLight3 = 8;
}

/// <summary>
/// The user's text size (<c>Windows.UI.ViewManagement.IUISettings2</c>, Windows 10 and later): Text size in the
/// Accessibility settings, and hearing it change.
/// </summary>
internal unsafe struct IUISettings2
{
    public static Guid Iid => new(0xbad82401, 0x2721, 0x44f9, 0xbb, 0x91, 0x2b, 0xb2, 0x28, 0xbe, 0x44, 0x2f);

    /// <summary>
    /// <c>TypedEventHandler&lt;UISettings, IInspectable&gt;</c>, the handler <see cref="AddTextScaleFactorChanged"/>
    /// takes: the id of that instance, as the SDK's windows.ui.viewmanagement.h gives it.
    /// </summary>
    public static Guid ChangedHandlerIid => new(0x2dbdba9d, 0x20da, 0x519d, 0x90, 0x78, 0x09, 0xf8, 0x35, 0xbc, 0x5b, 0xc7);

    /// <summary>How much larger than standard the user has text, from 1 to 2.25. Slot 6: IInspectable's 6 first.</summary>
    public int GetTextScaleFactor(double* value) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IUISettings2*, double*, int>)Com.Slot(ref this, 6))(Com.This(ref this), value);

    /// <summary>Hears each change of the text size: a <see cref="ChangedHandlerIid"/>, called on a thread of the system's.</summary>
    public int AddTextScaleFactorChanged(void* handler, long* token) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IUISettings2*, void*, long*, int>)Com.Slot(ref this, 7))(Com.This(ref this), handler, token);

    public int RemoveTextScaleFactorChanged(long token) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IUISettings2*, long, int>)Com.Slot(ref this, 8))(Com.This(ref this), token);
}

/// <summary>The user's colors (<c>Windows.UI.ViewManagement.IUISettings3</c>, Windows 10 1511 and later).</summary>
internal unsafe struct IUISettings3
{
    /// <summary>The runtime class whose objects have it.</summary>
    public const string ClassName = "Windows.UI.ViewManagement.UISettings";

    public static Guid Iid => new(0x03021be4, 0x5254, 0x4781, 0x81, 0x94, 0x51, 0x68, 0xf7, 0xd0, 0x6d, 0x7b);

    /// <summary>One of the colors (<see cref="UIColorType"/>): the foreground and background of the user's light or dark mode, the accent and its shades. Slot 6: IInspectable's 6 first.</summary>
    public int GetColorValue(int type, WinRTColor* value) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IUISettings3*, int, WinRTColor*, int>)Com.Slot(ref this, 6))(Com.This(ref this), type, value);
}

/// <summary>Whether the user lets scroll bars hide (<c>Windows.UI.ViewManagement.IUISettings5</c>, Windows 10 2004 and later).</summary>
internal unsafe struct IUISettings5
{
    public static Guid Iid => new(0x5349d588, 0x0cb5, 0x5f05, 0xbd, 0x34, 0x70, 0x6b, 0x32, 0x31, 0xf0, 0xbd);

    /// <summary>Whether scroll bars hide while not used: off when the user chose to always show them. Slot 6: IInspectable's 6 first.</summary>
    public int GetAutoHideScrollBars(byte* value) =>
        ((delegate* unmanaged[Stdcall, MemberFunction]<IUISettings5*, byte*, int>)Com.Slot(ref this, 6))(Com.This(ref this), value);
}
