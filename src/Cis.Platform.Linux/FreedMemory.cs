using Cis.Interop.Linux;
using Cis.Threading;

namespace Cis.Platform.Linux;

/// <summary>
/// Gives what closed windows' renderers freed back to the system, a moment after the last of them closed.
/// </summary>
/// <remarks>
/// <para>
/// glibc keeps freed memory in the arena it came from, for that arena's threads. Every window has a render thread, and
/// Mesa's software renderer adds one per core; the driver compiles the renderer's shaders on them, which takes tens of
/// megabytes for a moment. The next window's threads come to other arenas, so an app that opens and closes windows ends
/// with every arena as large as its largest moment: nothing leaks, but the process stays as large as if it did.
/// Measured over the Gallery's soak (four windows a cycle) on llvmpipe: with 17 cores, what was in use stayed at 95 to
/// 100 MB while what lay free grew from 36 to 150 MB; on CI's machines of 4 cores the process ended at 478 to 482 MB
/// after twenty cycles, and at about 400 MB with this.
/// </para>
/// <para>
/// So it is given back once windows closed: off the UI thread, and not as part of closing, which the UI thread waits
/// for (5 ms with 81 arenas). Menus and tool tips are windows too, closing often and one after another: those that
/// close within <see cref="Delay"/> of the first are done with it in one go. That leaves what lies free at the arenas'
/// ends, which the allocator gives back itself as it is freed, once it is told to
/// (<see cref="Libc.KeepLittleFreedMemory"/>, as the platform starts). Neither costs CPU time that could be measured.
/// </para>
/// </remarks>
internal sealed class FreedMemory : IDisposable
{
    /// <summary>How long after a window closed: long enough for a menu's submenus, or a menu bar's menus, to go together.</summary>
    internal static readonly TimeSpan Delay = TimeSpan.FromSeconds(1);

    private readonly DispatcherTimer _timer;

    public FreedMemory(Dispatcher dispatcher)
        : this(dispatcher, static () => ThreadPool.UnsafeQueueUserWorkItem(static _ => Libc.ReturnFreedMemory(), null))
    {
    }

    /// <param name="giveBack">Called on the UI thread when it is time.</param>
    internal FreedMemory(Dispatcher dispatcher, Action giveBack) => _timer = dispatcher.CreateTimer(giveBack);

    /// <summary>A window's renderer is gone (UI thread).</summary>
    public void OnRendererClosed()
    {
        // Not put off by those that follow: an app that keeps opening and closing windows gets there too.
        if (!_timer.IsScheduled) _timer.Start(Delay);
    }

    public void Dispose() => _timer.Dispose();
}
