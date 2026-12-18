using System.ComponentModel;
using System.Diagnostics;
using Cis.Threading;
using Cis.UI;

namespace Cis.Desktop;

/// <summary>
/// Opens DevTools on the app with the developer tools' shortcut: starts it, in a process of its own, on the app's
/// automation socket, and brings it to the front; pressed again while it runs, brings that one to the front.
/// </summary>
/// <remarks>
/// <para>
/// A process of its own, not a window of the app's: what DevTools shows of the app's process (processor, memory,
/// allocation, frames) is then the app's alone; a stuck UI thread doesn't stop the tool that shows it stuck, nor a
/// failure the one that shows what the app wrote last; and the app ends when its own windows close.
/// </para>
/// <para>
/// DevTools closes when the app says it quit (<c>--close-with-target</c>). It stays when the app fails, and when the
/// connection just ends, as it does when <c>dotnet watch</c> restarts the app: the app comes back on the same socket
/// (<see cref="DevelopmentServer"/>), and DevTools connects again.
/// </para>
/// <para>
/// From macOS 14 an app can't activate itself while another is active, so DevTools, started while the app is, would
/// open behind it. The app hands activation on instead (<paramref name="activate"/>), asking until DevTools has
/// finished launching, while it is still the active app the user pressed the shortcut in.
/// </para>
/// </remarks>
/// <param name="activate">
/// Brings a process's app to the front; false while it hasn't finished launching, or has no window up yet (<c>MacPlatform.ActivateProcess</c>, <c>WinPlatform.ActivateProcess</c>).
/// </param>
internal sealed class DevToolsLauncher(DevToolsCommand command, string socket, Dispatcher dispatcher, Func<int, bool> activate) : IDeveloperTools, IDisposable
{
    /// <summary>How often DevTools is asked to come to the front while it launches.</summary>
    public static readonly TimeSpan ActivationInterval = TimeSpan.FromMilliseconds(50);

    /// <summary>How long it is asked for, at most: about as long as a cold start of DevTools may take.</summary>
    public static readonly TimeSpan ActivationLimit = TimeSpan.FromSeconds(15);

    private readonly DevToolsCommand _command = command;
    private readonly string _socket = socket;
    private readonly Dispatcher _dispatcher = dispatcher;
    private readonly Func<int, bool> _activate = activate;
    private Process? _process;
    private IDisposable? _activating;
    private long _activatingSince;

    /// <summary>The DevTools process started last, while it runs; null before, and once it has exited.</summary>
    public Process? Running => _process is { HasExited: false } process ? process : null;

    /// <summary>How many times DevTools was started.</summary>
    public int Started { get; private set; }

    public void Open(Window window)
    {
        _dispatcher.VerifyAccess();
        if (Running is { } running)
        {
            BringToFront(running);
            return;
        }
        _process?.Dispose();
        _process = null;
        if (_command.StartInfo(_socket, DevToolsCommand.FindDotnetHost(), out var whyNot) is not { } info)
        {
            Console.Error.WriteLine($"cis: can't open DevTools: {whyNot}");
            return;
        }
        try
        {
            _process = Process.Start(info);
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException or IOException)
        {
            Console.Error.WriteLine($"cis: can't open DevTools ({info.FileName}): {e.Message}");
            return;
        }
        if (_process is null) return;
        Started++;
        BringToFront(_process);
    }

    private void BringToFront(Process process)
    {
        _activating?.Dispose();
        // On the dispatcher's clock, which its timers run on.
        _activatingSince = _dispatcher.Time.GetTimestamp();
        if (TryActivate(process)) return;
        _activating = _dispatcher.StartTimer(ActivationInterval, () =>
        {
            if (TryActivate(process) || _dispatcher.Time.GetElapsedTime(_activatingSince) >= ActivationLimit)
            {
                _activating?.Dispose();
                _activating = null;
            }
        });
    }

    /// <summary>Asks once; true when there is nothing more to ask (it came, or the process is gone).</summary>
    private bool TryActivate(Process process) => process.HasExited || _activate(process.Id);

    /// <summary>
    /// Stops asking DevTools to the front and lets go of its process, which runs on: it closes when the app says it
    /// quit, or stays to show a failure.
    /// </summary>
    public void Dispose()
    {
        _activating?.Dispose();
        _activating = null;
        _process?.Dispose();
        _process = null;
    }
}
