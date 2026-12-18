using System.Runtime.InteropServices;
using Cis.Interop.Windows;
using Cis.Threading;
using static Cis.Interop.Windows.User32;

namespace Cis.Platform.Windows;

/// <summary>
/// One of the system's modal dialogs (a file dialog, a message box), shown on a thread of its own and owned by a view's
/// window (or none, for the app's message box), until the user answers it; the answer is posted to the UI thread.
/// </summary>
/// <remarks>
/// <para>
/// The system's dialogs are modal: each runs a loop of its own until it is answered, disabling its owner meanwhile.
/// Run on the UI thread, that loop would nest in whatever called it, and dialogs of two windows would end last first:
/// the first answered couldn't return until the other was. On a thread of its own (a single-threaded apartment, OLE
/// initialized as the dialogs' drag and drop needs), each dialog's loop is its own, the UI thread goes on running the
/// app's windows and work, and the window it is owned by, on the UI thread, is disabled by the system as for any owned
/// dialog: it takes no input until the dialog is answered, the app's other windows still do.
/// </para>
/// <para>
/// Given up (<see cref="Abandon"/>, as its view closes), it is closed whether its window is up already (a message posted
/// to it) or about to be (its thread checks as its window appears, <see cref="Abandoned"/>), and the task completes as
/// the contract has it for a closed view, whatever the dialog answered.
/// </para>
/// <para>
/// The thread is a background thread: a dialog is never what keeps the process alive. It runs with the common controls
/// of version 6 (<see cref="WinPlatform.CommonControls"/>), which the task dialog needs and the file dialogs' controls
/// look right with.
/// </para>
/// </remarks>
internal sealed unsafe class WinDialog
{
    private readonly Dispatcher _dispatcher;
    private readonly ActivationContext? _commonControls;
    private readonly Thread _thread;
    private readonly uint _closeMessage;
    private readonly nuint _closeWParam;
    private int _abandoned;
    private uint _threadId;
    private nint _window;
    private Action? _finishAbandoned;

    private WinDialog(Dispatcher dispatcher, ActivationContext? commonControls, nint owner, string name, uint closeMessage, nuint closeWParam, Action<WinDialog> run)
    {
        _dispatcher = dispatcher;
        _commonControls = commonControls;
        Owner = owner;
        _closeMessage = closeMessage;
        _closeWParam = closeWParam;
        _thread = new Thread(() => RunOnThread(run)) { IsBackground = true, Name = name };
        _thread.SetApartmentState(ApartmentState.STA);
    }

    /// <summary>The window the dialog is owned by; 0 for none (the app's message box).</summary>
    public nint Owner { get; }

    /// <summary>Whether it was given up (its view closed): the dialog thread closes it as soon as it appears.</summary>
    public bool Abandoned => Volatile.Read(ref _abandoned) != 0;

    /// <summary>
    /// Shows a dialog with <paramref name="show"/>, on a new thread, owned by <paramref name="owner"/>; the task completes
    /// with what it answered, or <paramref name="whenAbandoned"/> once given up, in work posted to the UI thread, where
    /// <paramref name="ended"/> runs first.
    /// </summary>
    /// <param name="show">Shows the dialog on its thread and answers what the user chose; it throws where the system failed.</param>
    /// <param name="closeMessage">The message, posted to the dialog's window, that closes it (with <paramref name="closeWParam"/>).</param>
    public static (WinDialog Dialog, Task<T> Answer) Start<T>(WinPlatform platform, nint owner, string name, uint closeMessage, nuint closeWParam,
        Func<WinDialog, T> show, T whenAbandoned, Action ended)
    {
        var completion = new TaskCompletionSource<T>();
        var done = false;
        // On the UI thread, once: the answer, or what a given-up dialog answers.
        void Finish(Action complete)
        {
            if (done) return;
            done = true;
            ended();
            complete();
        }
        var dialog = new WinDialog(platform.Dispatcher, WinPlatform.CommonControls, owner, name, closeMessage, closeWParam, self =>
        {
            var answer = whenAbandoned;
            Exception? failure = null;
            try
            {
                if (!self.Abandoned) answer = show(self);
            }
            catch (Exception ex)
            {
                failure = ex;
            }
            self._dispatcher.Post(() => Finish(() =>
            {
                if (self.Abandoned) completion.TrySetResult(whenAbandoned);
                else if (failure is not null) completion.TrySetException(new InvalidOperationException($"The system's {name.ToLowerInvariant()} failed: {failure.Message}", failure));
                else completion.TrySetResult(answer);
            }));
        });
        dialog._finishAbandoned = () => dialog._dispatcher.Post(() => Finish(() => completion.TrySetResult(whenAbandoned)));
        dialog._thread.Start();
        return (dialog, completion.Task);
    }

    private void RunOnThread(Action<WinDialog> run)
    {
        Volatile.Write(ref _threadId, Kernel32.GetCurrentThreadId());
        var cookie = _commonControls?.Activate() ?? 0;
        var ole = Ole32.OleInitialize(0) >= 0;
        try
        {
            run(this);
        }
        finally
        {
            if (ole) Ole32.OleUninitialize();
            ActivationContext.Deactivate(cookie);
        }
    }

    /// <summary>
    /// Gives the dialog up as its view closes, on the UI thread: its window, if up, is sent its close message; one about
    /// to appear closes itself as it does (<see cref="Abandoned"/>). The task completes with the answer for a closed
    /// view, in work posted now, not waiting for the dialog's thread.
    /// </summary>
    /// <remarks>
    /// The window is the one the dialog told as it appeared (<see cref="Appeared"/>), not found by its owner: as the
    /// owner is destroyed, the system ends its ownership of windows of other threads, which it can't destroy, before
    /// the owner hears it is going. Setting the flag and reading the window here, writing the window and reading the
    /// flag there, each with a full fence, one side or the other sees the other's.
    /// </remarks>
    public void Abandon()
    {
        if (Interlocked.Exchange(ref _abandoned, 1) != 0) return;
        // The task completes now, whatever the dialog's thread is doing yet; its own answer comes to nothing after.
        _finishAbandoned!();
        if (Interlocked.CompareExchange(ref _window, 0, 0) is not 0 and var window) Close(window);
    }

    /// <summary>
    /// Tells that the dialog's window is <paramref name="window"/>, from its thread as the window is made (as early as
    /// the dialog tells), so that <see cref="Abandon"/> closes that one; the caller checks <see cref="Abandoned"/>
    /// after, and closes the dialog itself if it was given up before.
    /// </summary>
    public void Appeared(nint window) => Interlocked.Exchange(ref _window, window);

    /// <summary>Closes <paramref name="window"/>, the dialog's, from its own thread or another: posts its close message.</summary>
    public void Close(nint window) => _ = PostMessageW(window, _closeMessage, _closeWParam, 0);

    /// <summary>The top-level windows of thread <paramref name="threadId"/> owned by <paramref name="owner"/> (all of them for 0). For the window tests, which answer dialogs as the user would.</summary>
    internal static List<nint> WindowsOf(uint threadId, nint owner)
    {
        var found = new List<nint>();
        var handle = GCHandle.Alloc((found, owner));
        try
        {
            _ = EnumThreadWindows(threadId, &Collect, GCHandle.ToIntPtr(handle));
        }
        finally
        {
            handle.Free();
        }
        return found;
    }

    [UnmanagedCallersOnly]
    private static int Collect(nint window, nint data)
    {
        var (found, owner) = ((List<nint>, nint))GCHandle.FromIntPtr(data).Target!;
        if (owner == 0 || GetWindow(window, GW_OWNER) == owner) found.Add(window);
        return 1;
    }

    /// <summary>The dialog's thread's id; 0 until it began. For the window tests.</summary>
    internal uint ThreadId => Volatile.Read(ref _threadId);

    /// <summary>Whether the dialog's thread is still running: a dialog given up ends it. For the window tests.</summary>
    internal bool IsRunning => _thread.IsAlive;
}
