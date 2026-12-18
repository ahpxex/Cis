using System.Runtime.InteropServices;

namespace Cis.Interop.Windows;

/// <summary>Terminal Services (<c>wtsapi32.dll</c>): the user's session, whether it is locked or connected, and hearing it change.</summary>
internal static unsafe partial class Wtsapi32
{
    /// <summary>The changes of the session the window's thread runs in alone (<c>NOTIFY_FOR_THIS_SESSION</c>).</summary>
    public const uint NOTIFY_FOR_THIS_SESSION = 0;

    /// <summary>
    /// Has <paramref name="window"/> told of its session's changes (<see cref="User32.WM_WTSSESSION_CHANGE"/>) until
    /// <see cref="WTSUnRegisterSessionNotification"/>.
    /// </summary>
    [LibraryImport("wtsapi32.dll", SetLastError = true)]
    public static partial int WTSRegisterSessionNotification(nint window, uint flags);

    [LibraryImport("wtsapi32.dll", SetLastError = true)]
    public static partial int WTSUnRegisterSessionNotification(nint window);

    /// <summary>The server the process runs on (<c>WTS_CURRENT_SERVER_HANDLE</c>).</summary>
    public const nint WTS_CURRENT_SERVER_HANDLE = 0;

    /// <summary>The process's own session (<c>WTS_CURRENT_SESSION</c>).</summary>
    public const uint WTS_CURRENT_SESSION = 0xFFFFFFFF;

    /// <summary>What <see cref="WTSQuerySessionInformationW"/> reads: the session's state and flags, a <c>WTSINFOEXW</c> (<c>WTSSessionInfoEx</c>).</summary>
    public const int WTSSessionInfoEx = 25;

    /// <summary>
    /// What <paramref name="infoClass"/> names of the session, in a buffer the caller frees with <see cref="WTSFreeMemory"/>;
    /// false with the last error set if it couldn't be read.
    /// </summary>
    [LibraryImport("wtsapi32.dll", SetLastError = true)]
    public static partial int WTSQuerySessionInformationW(nint server, uint sessionId, int infoClass, void** buffer, uint* bytes);

    [LibraryImport("wtsapi32.dll")]
    public static partial void WTSFreeMemory(void* memory);

    // Where WTSINFOEXW's level 1 has the session's connection state and its flags: after the level, the union aligned
    // for the 64-bit times it holds.
    public const int WTSINFOEX_SESSION_STATE_OFFSET = 12;
    public const int WTSINFOEX_SESSION_FLAGS_OFFSET = 16;

    /// <summary>The session is connected and in use, on the console or remotely (<c>WTSActive</c>, of <c>WTS_CONNECTSTATE_CLASS</c>).</summary>
    public const int WTSActive = 0;

    /// <summary>The session's lock screen is up (<c>WTS_SESSIONSTATE_LOCK</c>, in the flags; Windows 7 had the two the other way round).</summary>
    public const int WTS_SESSIONSTATE_LOCK = 0;

    // WM_WTSSESSION_CHANGE's events (wParam).
    public const uint WTS_CONSOLE_CONNECT = 0x1;
    public const uint WTS_CONSOLE_DISCONNECT = 0x2;
    public const uint WTS_REMOTE_CONNECT = 0x3;
    public const uint WTS_REMOTE_DISCONNECT = 0x4;
    public const uint WTS_SESSION_LOCK = 0x7;
    public const uint WTS_SESSION_UNLOCK = 0x8;
}
