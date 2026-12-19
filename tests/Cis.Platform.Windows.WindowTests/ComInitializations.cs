using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace Cis.Platform.Windows.WindowTests;

/// <summary>
/// Records each COM initialization and uninitialization of the thread it was started on (COM's
/// <c>IInitializeSpy</c>), and who made it, so a check that a run put the thread back in its apartment can tell a
/// failure of the platform's from COM another component still holds on the thread.
/// </summary>
/// <remarks>
/// Windows' input method initializes COM on a thread in a window's default handling of its activation
/// (<c>DefWindowProc</c> with <c>WM_ACTIVATE</c>) and normally undoes it when its IME window is destroyed with the
/// thread's last window. On the Windows Server CI runners it sometimes doesn't (about one run in a hundred that
/// activated a window, never on Windows 11 in 240 runs), whatever the platform does: the windows' messages were the
/// same in both, and ending the text services first or dispatching what was left on the queue changed nothing. The
/// thread then stays a single-threaded apartment, held by an initialization the platform didn't make and can't take
/// back (an extra <c>CoUninitialize</c> would release the input method's reference under it).
/// </remarks>
internal sealed unsafe partial class ComInitializations : IDisposable
{
    private readonly Spy _spy = new();
    private readonly ulong _cookie;
    private readonly int _thread = Environment.CurrentManagedThreadId;

    private ComInitializations()
    {
        var pointer = ComInterfaceMarshaller<IInitializeSpy>.ConvertToUnmanaged(_spy);
        try
        {
            ulong cookie;
            Marshal.ThrowExceptionForHR(CoRegisterInitializeSpy(pointer, &cookie));
            _cookie = cookie;
        }
        finally
        {
            ComInterfaceMarshaller<IInitializeSpy>.Free(pointer);
        }
    }

    /// <summary>Starts recording the calling thread's COM initializations, until disposed on the same thread.</summary>
    public static ComInitializations Start() => new();

    /// <summary>
    /// When the thread still has COM initializations the platform didn't make (see the remarks), what holds them;
    /// otherwise null, and an apartment left changed is the platform's doing. Read after the run, on the thread.
    /// </summary>
    public string? HeldByOthers()
    {
        var events = _spy.Events;
        if (events.Count == 0) return null;
        var others = 0;
        var inDefaultHandling = true;
        foreach (var e in events)
        {
            if (!e.Succeeded || e.ByPlatform) continue;
            others += e.Initializes ? 1 : -1;
            if (e.Initializes) inDefaultHandling &= e.InDefaultHandling;
        }
        // Every reference left on the thread is another component's, made in a window's default handling: the
        // platform's own (the runtime's apartment changes, OLE's) all balanced.
        var left = events[^1].References;
        return others > 0 && left == others && inDefaultHandling
            ? $"Windows' input method still holds COM on the thread ({others} initialization{(others == 1 ? "" : "s")} made in a window's default handling of its activation and not undone when its windows closed)"
            : null;
    }

    public void Dispose()
    {
        if (Environment.CurrentManagedThreadId != _thread) throw new InvalidOperationException("The recording is ended on the thread it started on.");
        _ = CoRevokeInitializeSpy(_cookie);
    }

    [LibraryImport("ole32.dll")]
    private static partial int CoRegisterInitializeSpy(void* spy, ulong* cookie);

    [LibraryImport("ole32.dll")]
    private static partial int CoRevokeInitializeSpy(ulong cookie);

    /// <summary>A recorded call: whether it initialized, succeeded, by whom, and the thread's references after it.</summary>
    private readonly record struct Event(bool Initializes, bool Succeeded, bool ByPlatform, bool InDefaultHandling, uint References);

    [GeneratedComClass]
    private sealed partial class Spy : IInitializeSpy
    {
        private (bool ByPlatform, bool InDefaultHandling) _caller;

        public List<Event> Events { get; } = [];

        public int PreInitialize(uint coInit, uint currentReferences)
        {
            _caller = Caller();
            return 0;
        }

        public int PostInitialize(int result, uint coInit, uint newReferences)
        {
            Events.Add(new Event(true, result >= 0, _caller.ByPlatform, _caller.InDefaultHandling, newReferences));
            return result;
        }

        public int PreUninitialize(uint currentReferences)
        {
            _caller = Caller();
            return 0;
        }

        public int PostUninitialize(uint newReferences)
        {
            Events.Add(new Event(false, true, _caller.ByPlatform, _caller.InDefaultHandling, newReferences));
            return 0;
        }

        /// <summary>
        /// Who is calling, from the managed frames: the platform initializes COM only through the runtime's apartment
        /// changes and OLE; another component calls from native code under a managed call into the system, such as
        /// <c>DefWindowProcW</c>.
        /// </summary>
        private static (bool ByPlatform, bool InDefaultHandling) Caller()
        {
            var stack = Environment.StackTrace;
            var byPlatform = stack.Contains(".SetApartmentState(", StringComparison.Ordinal)
                || stack.Contains("Ole32.OleInitialize(", StringComparison.Ordinal)
                || stack.Contains("Ole32.OleUninitialize(", StringComparison.Ordinal);
            return (byPlatform, stack.Contains("User32.DefWindowProcW(", StringComparison.Ordinal));
        }
    }
}

/// <summary>COM's <c>IInitializeSpy</c>: told before and after each <c>CoInitializeEx</c> and <c>CoUninitialize</c> on the thread it was registered on.</summary>
[GeneratedComInterface]
[Guid("00000034-0000-0000-C000-000000000046")]
internal partial interface IInitializeSpy
{
    [PreserveSig]
    int PreInitialize(uint coInit, uint currentReferences);

    [PreserveSig]
    int PostInitialize(int result, uint coInit, uint newReferences);

    [PreserveSig]
    int PreUninitialize(uint currentReferences);

    [PreserveSig]
    int PostUninitialize(uint newReferences);
}
