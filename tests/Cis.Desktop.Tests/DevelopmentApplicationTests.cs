using Cis.Platform;
using Cis.Platform.Headless;
using Cis.Testing;
using Cis.UI;
using Cis.UI.Automation;

namespace Cis.Desktop.Tests;

/// <summary>
/// What <see cref="DesktopApp.Run"/> adds to an app that allows automation, launched here on the headless platform:
/// the automation server, at the socket named or else at a private one in a development build, and DevTools on the
/// shortcut when a DevTools is named.
/// </summary>
public sealed class DevelopmentApplicationTests : IDisposable
{
    private static readonly DesktopOptions s_allowed = new() { AllowAutomation = true };
    private readonly ShortFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    private static Func<string, string?> Environment(params (string Name, string Value)[] values) =>
        name => values.FirstOrDefault(v => v.Name == name).Value;

    private static Func<string, object?> Options(string? devTools) => name => name == DevToolsCommand.RuntimeOption ? devTools : null;

    private static bool Activate(int processId) => true;

    private static Application App() => new(() => new Window { Title = "App" });

    private sealed class OtherApp : IApplication
    {
        public void OnLaunched(IPlatform platform)
        {
        }

        public void OnSuspended()
        {
        }

        public void OnResumed()
        {
        }

        public void OnLowMemory()
        {
        }

        public void OnExiting()
        {
        }

        public void OnNotificationResponse(NotificationResponse response)
        {
        }

        public void OnNotificationDismissed(string notificationId)
        {
        }

        public void OnOpenFiles(IReadOnlyList<PickedFile> files)
        {
        }

        public void OnOpenUrls(IReadOnlyList<Uri> urls)
        {
        }

        public void OnSecondInstance(SecondInstance instance)
        {
        }

        public void OnSystemEvent(SystemEvent e)
        {
        }

        public void OnUnhandledException(Exception exception)
        {
        }
    }

    [Fact]
    public void Nothing_is_added_unless_automation_is_allowed_and_a_socket_or_a_DevTools_is_named()
    {
        var named = Environment((DesktopApp.AutomationVariable, "/tmp/s/app.sock"));
        Assert.Null(DevelopmentApplication.For(App(), options: null, named, Options("/opt/devtools"), Activate));
        Assert.Null(DevelopmentApplication.For(App(), new DesktopOptions(), named, Options("/opt/devtools"), Activate));
        // Allowed, but a published app (no DevTools) run without CIS_AUTOMATION serves nothing.
        Assert.Null(DevelopmentApplication.For(App(), s_allowed, Environment(), Options(null), Activate));

        // A measured run opts out of DevTools: it serves only where it is told to.
        var measured = new DesktopOptions { AllowAutomation = true, AllowDeveloperTools = false };
        Assert.Null(DevelopmentApplication.For(App(), measured, Environment(), Options("/opt/devtools"), Activate));
        Assert.NotNull(DevelopmentApplication.For(App(), measured, named, Options("/opt/devtools"), Activate));

        Assert.NotNull(DevelopmentApplication.For(App(), s_allowed, named, Options(null), Activate));
        Assert.NotNull(DevelopmentApplication.For(App(), s_allowed, Environment(), Options("/opt/devtools"), Activate));
        Assert.NotNull(DevelopmentApplication.For(App(), s_allowed, Environment((DevToolsCommand.Variable, "/opt/devtools")), Options(null), Activate));
    }

    [Fact]
    public void Only_an_app_on_Cis_UI_can_be_driven_and_another_runs_without_DevTools()
    {
        var error = Assert.Throws<ArgumentException>(() =>
            DevelopmentApplication.For(new OtherApp(), s_allowed, Environment((DesktopApp.AutomationVariable, "/tmp/s/app.sock")), Options(null), Activate));
        Assert.StartsWith("Automation drives apps built on Cis.UI's Application.", error.Message, StringComparison.Ordinal);
        Assert.Null(DevelopmentApplication.For(new OtherApp(), s_allowed, Environment(), Options("/opt/devtools"), Activate));
    }

    [Fact]
    public void A_development_build_serves_at_a_private_socket_opens_DevTools_with_the_shortcut_and_tells_DevTools_it_quit()
    {
        var platform = new HeadlessPlatform(TestSystemFonts.With(new HeadlessOptions()));
        var app = App();
        var development = DevelopmentApplication.For(app, s_allowed, Environment(), Options("/opt/devtools/Cis.DevTools.dll"), Activate, _folder.Path)!;

        platform.Launch(development);

        var server = development.Server!;
        var socket = server.SocketPath;
        Assert.Equal(Path.Combine(_folder.Path, "cis-" + DevelopmentServer.SocketName(System.Environment.UserName)), Path.GetDirectoryName(socket));
        Assert.Equal(DevelopmentServer.SocketName(AppDomain.CurrentDomain.FriendlyName) + ".sock", Path.GetFileName(socket));
        Assert.Same(development.Launcher, app.DeveloperTools);

        using var client = Wait(platform, AutomationClient.ConnectAsync(socket, TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken))!;
        Assert.True(Wait(platform, client.SendAsync("""{"command": "subscribe", "events": "stopping"}""", TestContext.Current.CancellationToken)).Ok);
        app.MainWindow!.Close();
        development.Dispose();

        Assert.Null(app.DeveloperTools);
        Assert.False(File.Exists(socket));
        var stopping = Wait(platform, client.ReadEventAsync(TestContext.Current.CancellationToken))!;
        Assert.Equal("stopping", stopping.Name);
        Assert.Contains("\"failed\":false", stopping.Json, StringComparison.Ordinal);
    }

    [Fact]
    public void A_socket_named_is_served_there_and_without_a_DevTools_there_is_no_shortcut()
    {
        var platform = new HeadlessPlatform(TestSystemFonts.With(new HeadlessOptions()));
        var app = App();
        var socket = Path.Combine(_folder.Path, "named.sock");
        var development = DevelopmentApplication.For(app, s_allowed, Environment((DesktopApp.AutomationVariable, socket)), Options(null), Activate)!;

        platform.Launch(development);

        Assert.Equal(socket, development.Server!.SocketPath);
        Assert.Null(development.Launcher);
        Assert.Null(app.DeveloperTools);
        app.MainWindow!.Close();
        development.Dispose();
    }

    [Fact]
    public void A_second_run_of_the_app_serves_at_a_socket_of_its_own()
    {
        var first = App();
        var second = App();
        new HeadlessPlatform(TestSystemFonts.With(new HeadlessOptions())).Launch(first);
        new HeadlessPlatform(TestSystemFonts.With(new HeadlessOptions())).Launch(second);

        using var one = DevelopmentServer.Start(first, "Some App", 101, _folder.Path, "someone")!;
        using var two = DevelopmentServer.Start(second, "Some App", 202, _folder.Path, "someone")!;

        Assert.Equal(Path.Combine(_folder.Path, "cis-someone", "Some-App.sock"), one.SocketPath);
        Assert.Equal(Path.Combine(_folder.Path, "cis-someone", "Some-App-202.sock"), two.SocketPath);
        first.MainWindow!.Close();
        second.MainWindow!.Close();
    }

    [Fact]
    public void A_socket_left_behind_by_a_run_that_was_killed_is_taken_over()
    {
        var platform = new HeadlessPlatform(TestSystemFonts.With(new HeadlessOptions()));
        var app = App();
        platform.Launch(app);
        var folder = DevelopmentServer.Folder(_folder.Path, "someone");
        Assert.True(PrivateFolder.TryCreate(folder, out var problem), problem);
        File.WriteAllText(Path.Combine(folder, "app.sock"), "");

        using var server = DevelopmentServer.Start(app, "app", 7, _folder.Path, "someone")!;

        Assert.Equal(Path.Combine(folder, "app.sock"), server.SocketPath);
        app.MainWindow!.Close();
    }

    [Fact]
    public void Names_are_made_safe_and_cut_to_fit_a_sockets_path()
    {
        Assert.Equal("Cis.Books", DevelopmentServer.SocketName("Cis.Books"));
        Assert.Equal("My-App--1-", DevelopmentServer.SocketName("My App (1)"));
        Assert.Equal("app", DevelopmentServer.SocketName(""));
        Assert.Equal(40, DevelopmentServer.SocketName(new string('a', 100)).Length);
        Assert.Equal("Cis.B", DevelopmentServer.SocketName("Cis.Books", 5));

        Assert.Equal(Path.Combine(TestPaths.Rooted("/var/t"), "cis-me"), DevelopmentServer.Folder(TestPaths.Rooted("/var/t"), "me"));
        Assert.Equal(40, DevelopmentServer.NameRoom(TestPaths.Rooted("/var/t/cis-me")));
        // A socket's path has a limit on Unix, 103 bytes in all: the folder, a slash, the name, "-2147483647.sock". A
        // pipe's name on Windows, a hash of the path, has none.
        var folder = "/" + new string('f', 103 - 1 - 1 - 10 - 16);
        Assert.Equal(OperatingSystem.IsWindows() ? 40 : 10, DevelopmentServer.NameRoom(folder));
        Assert.Equal(OperatingSystem.IsWindows() ? 40 : null, DevelopmentServer.NameRoom(folder + "ffffff/x"));
    }

    [Fact]
    public void A_folder_too_deep_for_a_socket_or_a_link_in_its_place_serves_nothing()
    {
        var platform = new HeadlessPlatform(TestSystemFonts.With(new HeadlessOptions()));
        var app = App();
        platform.Launch(app);
        var deep = Path.Combine(_folder.Path, new string('d', 90));
        Directory.CreateDirectory(deep);
        // A socket's path has a limit on Unix; on Windows the channel is a pipe whose name doesn't grow with the path.
        var inDeep = DevelopmentServer.Start(app, "app", 7, deep, "someone");
        Assert.Equal(OperatingSystem.IsWindows(), inDeep is not null);
        inDeep?.Dispose();

        // A link where the folder goes, as another user could leave in a shared temporary folder: not used, wherever it leads.
        var elsewhere = Directory.CreateDirectory(Path.Combine(_folder.Path, "elsewhere")).FullName;
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(elsewhere, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        Directory.CreateSymbolicLink(DevelopmentServer.Folder(_folder.Path, "someone"), elsewhere);
        Assert.Null(DevelopmentServer.Start(app, "app", 7, _folder.Path, "someone"));
        Assert.Empty(Directory.GetFiles(elsewhere));
        app.MainWindow!.Close();
    }

    /// <summary>
    /// Waits for <paramref name="task"/> (a client's, on another thread), running the app's UI thread meanwhile, where
    /// the server's commands run. Finishing posts an empty callback: that is what wakes the waiting loop.
    /// </summary>
    private static T Wait<T>(HeadlessPlatform platform, Task<T> task)
    {
        var dispatcher = platform.Dispatcher;
        _ = task.ContinueWith(_ => dispatcher.Post(static () => { }), CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        platform.RunUntil(task);
        return task.GetAwaiter().GetResult();
    }
}
