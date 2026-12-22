using System.Runtime.InteropServices;
using Cis.Interop.Windows;
using static Cis.Interop.Windows.User32;

namespace Cis.Platform.Windows;

/// <summary>
/// How the UI thread waits for a view's render thread (<see cref="RenderLoop"/>): it answers the messages other threads
/// send it meanwhile, and handles nothing else.
/// </summary>
/// <remarks>
/// <para>
/// A thread that waits without answering what other threads send it deadlocks the moment one of them sends it a
/// message and waits for the answer, as anything handed the window may (the system, a driver, an accessibility
/// client, another process moving the window). The runtime's own waits on the UI thread, which is an STA thread (see
/// <c>WinPlatform.Run</c>), run COM's modal loop: that answers sent messages, but also handles <c>WM_PAINT</c>, other
/// messages and calls into the thread's COM objects, so the window procedure ran in the middle of a frame, while its
/// scene was with the render thread or the view was being torn down.
/// </para>
/// <para>
/// This waits with <c>MsgWaitForMultipleObjectsEx</c> for the handle or a sent message only (<c>QS_SENDMESSAGE</c>,
/// including those already waiting: <c>MWMO_INPUTAVAILABLE</c>), and answers sent messages with <c>PeekMessage</c>
/// and <c>PM_QS_SENDMESSAGE</c>, which removes nothing posted. Posted messages, input and paints wait for the message
/// loop, as they do while the UI thread produces a frame. So do calls from other apartments into the UI thread's COM
/// objects, which come as posted messages: the render thread makes none (its Direct3D, DXGI and DirectComposition
/// objects are its own and free-threaded), so none can be what it waits for.
/// </para>
/// </remarks>
internal static unsafe class SentMessageWait
{
    /// <summary>Waits until <paramref name="signaled"/> is set, answering the messages other threads send meanwhile.</summary>
    public static void Wait(WaitHandle signaled)
    {
        var handle = signaled.SafeWaitHandle;
        var added = false;
        handle.DangerousAddRef(ref added);
        try
        {
            var raw = handle.DangerousGetHandle();
            while (true)
            {
                var woke = MsgWaitForMultipleObjectsEx(1, &raw, Kernel32.INFINITE, QS_SENDMESSAGE, MWMO_INPUTAVAILABLE);
                if (woke == Kernel32.WAIT_OBJECT_0) return;
                if (woke != Kernel32.WAIT_OBJECT_0 + 1)
                {
                    var error = Marshal.GetLastPInvokeError();
                    throw new WindowsException($"MsgWaitForMultipleObjectsEx failed: {error}.", error);
                }
                // Answers the messages sent so far; nothing posted is taken.
                MSG message;
                _ = PeekMessageW(&message, 0, 0, 0, PM_NOREMOVE | PM_QS_SENDMESSAGE);
            }
        }
        finally
        {
            if (added) handle.DangerousRelease();
        }
    }
}
