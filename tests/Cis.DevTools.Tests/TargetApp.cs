using Cis.Platform;
using Cis.Platform.Headless;
using Cis.Reactive;
using Cis.Testing;
using Cis.UI;
using Cis.UI.Automation;
using static Cis.UI.Markup;

namespace Cis.DevTools.Tests;

/// <summary>
/// The app DevTools inspects in the tests, run as a real one runs: on its own thread, with its own headless platform
/// running in real time (posted work as it comes, timers when due, a frame about every 16 ms while one is asked for),
/// serving automation on a socket. The test never touches its objects: it plays the app's user through a client of its
/// own on the same socket (<see cref="Send"/>), as DevTools inspects it through another.
/// </summary>
/// <remarks>
/// The window has what makes inspecting hard: a progress bar that never stops moving (the window never settles), a
/// password box, a list of a thousand rows of which only some are made, and a button that opens a second window.
/// </remarks>
internal sealed class TargetApp : IDisposable
{
    private readonly string _folder;
    private readonly Thread _thread;
    private readonly ManualResetEventSlim _ready = new();
    private volatile bool _stop;
    private Exception? _failure;
    private HeadlessPlatform? _platform;
    private Application? _app;
    private AutomationServer? _server;
    private readonly AutomationClient _user;

    private readonly Func<Application, Window> _window;

    /// <param name="window">The app's window, or null for the one described above.</param>
    public TargetApp(Func<Application, Window>? window = null)
    {
        _window = window ?? MainWindow;
        _folder = Directory.CreateTempSubdirectory("cis-dt-").FullName;
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(_folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        SocketPath = Path.Combine(_folder, "target");
        _thread = new Thread(Run) { Name = "Target app", IsBackground = true };
        _thread.Start();
        if (!_ready.Wait(HeadlessPlatform.DefaultWait)) throw new TimeoutException("The target app didn't start.");
        if (_failure is { } failure) throw new InvalidOperationException("The target app failed to start.", failure);
        _user = AutomationClient.ConnectAsync(SocketPath, TimeSpan.FromSeconds(5)).GetAwaiter().GetResult()
            ?? throw new InvalidOperationException("The target app doesn't serve automation.");
    }

    /// <summary>Where the app serves automation.</summary>
    public string SocketPath { get; }

    /// <summary>Does something in the app as its user, through automation (a click, typing); fails if the app refuses.</summary>
    public AutomationReply Send(string request)
    {
        var reply = _user.SendAsync(request).WaitAsync(HeadlessPlatform.DefaultWait).GetAwaiter().GetResult();
        Assert.True(reply.Ok, $"{request}: {reply.Error}");
        return reply;
    }

    /// <summary>Rebuilds the app's windows as a hot reload does (their elements are made afresh, with new ids).</summary>
    public void Reload() => OnAppThread(() => _app!.Reload([typeof(TargetApp)]));

    /// <summary>Stops serving automation and serves again, as an app restarted by <c>dotnet watch</c> does.</summary>
    public void RestartServer() => OnAppThread(() =>
    {
        _server!.Dispose();
        _server = AutomationServer.Start(_app!, SocketPath);
    });

    /// <summary>Stops serving automation as an app that quits does (<c>DesktopApp.Run</c> returning).</summary>
    public void Quit() => OnAppThread(() => _server!.Dispose());

    /// <summary>Fails as an app does: the platform tells it of the exception, then it stops serving.</summary>
    public void Fail(Exception exception) => OnAppThread(() =>
    {
        ((IApplication)_app!).OnUnhandledException(exception);
        _server!.Dispose();
    });

    private void OnAppThread(Action action)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _platform!.Dispatcher.Post(() =>
        {
            try
            {
                action();
                done.SetResult();
            }
            catch (Exception e)
            {
                done.SetException(e);
            }
        });
        done.Task.WaitAsync(HeadlessPlatform.DefaultWait).GetAwaiter().GetResult();
    }

    public void Dispose()
    {
        _user.Dispose();
        _stop = true;
        _platform?.Dispatcher.Post(static () => { });
        if (!_thread.Join(HeadlessPlatform.DefaultWait)) throw new TimeoutException("The target app didn't stop.");
        _ready.Dispose();
        Directory.Delete(_folder, recursive: true);
        // What failed in the app fails the test that drove it.
        if (_failure is { } failure) throw new InvalidOperationException("The target app failed.", failure);
    }

    private void Run()
    {
        try
        {
            var platform = new HeadlessPlatform(TestSystemFonts.With(new HeadlessOptions { CheckDamage = true, CheckSceneLifetime = true }));
            var app = new Application(_window);
            platform.Launch(app);
            platform.Views[^1].SetFocus(true);
            _server = AutomationServer.Start(app, SocketPath);
            _app = app;
            _platform = platform;
            _ready.Set();
            // A display's refresh: frames asked for are produced at most every tick, as a screen produces them.
            var ticked = false;
            using var tick = platform.Dispatcher.StartTimer(TimeSpan.FromMilliseconds(16), () => ticked = true);
            while (!_stop)
            {
                platform.RunInRealTime(() => _stop || (ticked && platform.Views.Any(v => v.IsFrameRequested && !v.IsClosed)), TimeSpan.FromHours(1));
                ticked = false;
                if (!_stop) platform.RenderFrames();
            }
            _server.Dispose();
        }
        catch (Exception e)
        {
            _failure = e;
        }
        finally
        {
            _ready.Set();
        }
    }

    private static readonly string[] s_sizes = ["Small", "Large"];

    private static Window MainWindow(Application app)
    {
        var added = new Signal<int>(0);
        var name = new Signal<string>("");
        var secret = new Signal<string>("hunter2");
        var size = new Signal<string>("Small");
        return Window("Target", size: new Size(480, 420), content: () =>
        {
            StackPanel(content: () =>
            {
                Button("Add", onClick: () => added.Value++, margin: new Thickness(4, 6, 8, 10));
                Label(() => $"{added.Value} added");
                TextBox(name, placeholder: "Name");
                TextBox(secret, password: true, placeholder: "Password");
                ProgressBar(indeterminate: true, width: 200);
                Button("Open another window", onClick: () => new Window { Title = "Another", Content = new Label("Two") }.Open(app));
                VirtualList(1000, index => Label(() => $"Item {index.Value}"), rowHeight: 20, height: 160);
                ComboBox(size, s_sizes, accessibilityLabel: "Size");
            });
        });
    }
}
