using System.Net.Sockets;
using Cis.Platform;
using Cis.Platform.Headless;
using Cis.Testing;
using Cis.UI;
using Cis.UI.Automation;

namespace Cis.Desktop.Tests;

/// <summary>
/// One run of an app per id (<see cref="DesktopOptions.SingleInstance"/>): the first holds the id, a later run hands
/// its arguments and folder over and learns the first's process; a killed run's socket doesn't hold the id, a run that
/// quit lets go of it, and two runs starting together don't both get it. Runs are played in this process: the lock is
/// on the file each run opens, which holds between two opens in one process as between two processes.
/// </summary>
public sealed class SingleInstanceTests : IDisposable
{
    private static readonly TimeSpan s_wait = TimeSpan.FromSeconds(10);
    private readonly ShortFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    private SingleInstance? Claim(string id, out int other, params string[] arguments) =>
        SingleInstance.Claim(id, _folder.Path, arguments, TestPaths.Rooted("/Users/someone/Books"), s_wait, out other);

    [Fact]
    public void The_first_run_holds_the_id_and_a_later_one_hands_its_arguments_over_and_learns_its_process()
    {
        using var first = Claim("com.example.books", out var other)!;
        Assert.Equal(0, other);
        Assert.Equal(Path.Combine(_folder.Path, SingleInstance.NameOf("com.example.books") + ".sock"), first.SocketPath);

        // Handed over before the app launched: kept until it hears.
        Assert.Null(Claim("com.example.books", out other, "--open", "Walden.epub", "Émile.epub"));
        Assert.Equal(Environment.ProcessId, other);
        var heard = new List<SecondInstance>();
        first.Deliver(instance =>
        {
            lock (heard) heard.Add(instance);
        });
        Assert.Null(Claim("com.example.books", out _, "Walden.epub"));
        SpinWait.SpinUntil(() =>
        {
            lock (heard) return heard.Count == 2;
        }, s_wait);

        lock (heard)
        {
            Assert.Equal(["--open", "Walden.epub", "Émile.epub"], heard[0].Arguments);
            Assert.Equal(TestPaths.Rooted("/Users/someone/Books"), heard[0].WorkingDirectory);
            Assert.Equal(TestPaths.Rooted("/Users/someone/Books/Walden.epub"), heard[1].ResolvePath(heard[1].Arguments[0]));
            Assert.Equal(TestPaths.Rooted("/Library/Walden.epub"), heard[1].ResolvePath(TestPaths.Rooted("/Library/Walden.epub")));
        }

        // Another id (the same app on other data) runs beside it.
        using var beside = Claim("com.example.books:/Users/someone/Other Library", out _);
        Assert.NotNull(beside);
    }

    [Fact]
    public void A_killed_runs_socket_doesnt_hold_the_id_and_a_run_that_quit_lets_go_of_it()
    {
        var socket = Path.Combine(_folder.Path, SingleInstance.NameOf("app") + ".sock");
        File.WriteAllText(socket, "");
        var first = Claim("app", out _)!;
        Assert.NotNull(first);
        Assert.Null(Claim("app", out _));

        first.Dispose();
        first.Dispose();
        Assert.False(File.Exists(socket));
        using var next = Claim("app", out _);
        Assert.NotNull(next);
    }

    [Fact]
    public void Of_runs_starting_together_one_holds_the_id_and_the_others_hand_over_to_it()
    {
        const int Runs = 6;
        var claims = new SingleInstance?[Runs];
        using var start = new Barrier(Runs);
        var threads = Enumerable.Range(0, Runs).Select(i => new Thread(() =>
        {
            start.SignalAndWait();
            claims[i] = Claim("together", out _, $"run {i}");
        })).ToArray();
        foreach (var thread in threads) thread.Start();
        foreach (var thread in threads) thread.Join();

        var held = Assert.Single(claims, claim => claim is not null)!;
        var heard = new List<string>();
        held.Deliver(instance =>
        {
            lock (heard) heard.Add(instance.Arguments[0]);
        });
        lock (heard) Assert.Equal(Runs - 1, heard.Count);
        held.Dispose();
    }

    [Fact]
    public void A_run_holding_the_id_that_doesnt_answer_keeps_a_later_one_from_running()
    {
        var lockPath = Path.Combine(_folder.Path, SingleInstance.NameOf("stuck") + ".lock");
        using (new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
        {
            var error = Assert.Throws<InvalidOperationException>(() =>
                SingleInstance.Claim("stuck", _folder.Path, [], TestPaths.Rooted("/"), TimeSpan.FromMilliseconds(300), out _));
            Assert.StartsWith("Another run of the app holds", error.Message, StringComparison.Ordinal);
        }
        // Let go (the stuck run ended): the next run is the first.
        using var next = Claim("stuck", out _);
        Assert.NotNull(next);
    }

    [Fact]
    public void A_socket_fits_in_a_sandboxed_apps_temporary_folder_and_where_none_does_no_run_is_claimed()
    {
        // A sandboxed app's temporary folder is in its container: the socket's path fits a usual id beside the user's.
        var container = TestPaths.Rooted("/Users/someone/Library/Containers/org.example.reminders-app/Data/tmp/cis-someone");
        const string Id = "org.example.reminders-app:/Users/someone/Library/Containers/org.example.reminders-app/Data/todos.json";
        Assert.True(SingleInstance.Fits(Id, container, out var socket));
        Assert.Equal(Path.Combine(container, SingleInstance.NameOf(Id) + ".sock"), socket);
        Assert.Equal(16, SingleInstance.NameOf("x").Length);

        // A socket's path has a limit on Unix; a pipe's name, a hash of the path, has none on Windows.
        var deep = Path.Combine(_folder.Path, new string('d', 90));
        Assert.Equal(OperatingSystem.IsWindows(), SingleInstance.Fits("app", deep, out _));
        if (OperatingSystem.IsWindows()) return;
        Assert.Throws<ArgumentException>(() => SingleInstance.Claim("app", deep, [], TestPaths.Rooted("/"), s_wait, out _));
        Assert.False(Directory.Exists(deep));
    }

    [Fact]
    public void What_isnt_a_run_is_dropped_and_the_first_serves_on()
    {
        using var first = Claim("app", out _)!;
        var heard = new List<SecondInstance>();
        first.Deliver(instance =>
        {
            lock (heard) heard.Add(instance);
        });
        // A header that isn't one, and a length past the limit, are dropped as they come: the channel closes without
        // an answer. A run that says nothing at all is dropped as it goes.
        foreach (var junk in new byte[][] { "hello, world"u8.ToArray(), [.. "CIS1"u8, 0xff, 0xff, 0xff, 0x7f], [] })
        {
            using var channel = PrivateChannel.TryConnect(first.SocketPath)!;
            if (junk.Length == 0) continue;
            channel.Write(junk);
            channel.Flush();
            Assert.Equal(0, ReadAnswer(channel));
        }
        Assert.Null(Claim("app", out _, "real"));
        SpinWait.SpinUntil(() =>
        {
            lock (heard) return heard.Count == 1;
        }, s_wait);
        lock (heard) Assert.Equal("real", Assert.Single(heard).Arguments[0]);
    }

    /// <summary>
    /// The bytes of an answer read from <paramref name="channel"/>: none when the other end closed it without one. Linux
    /// tells the close of a Unix socket that left bytes it was sent unread (the junk's tail past its header) as a reset
    /// rather than the stream's end: that too is a close without an answer.
    /// </summary>
    private static int ReadAnswer(Stream channel)
    {
        try
        {
            return channel.Read(new byte[4]);
        }
        catch (IOException e) when (OperatingSystem.IsLinux() && e.InnerException is SocketException { SocketErrorCode: SocketError.ConnectionReset })
        {
            return 0;
        }
    }

    [Fact]
    public void A_message_is_read_within_its_limits()
    {
        var folder = TestPaths.Rooted("/folder");
        var message = SingleInstance.Encode(["a", "ü"], folder);
        var decoded = SingleInstance.Decode(message.AsSpan(8))!;
        Assert.Equal(["a", "ü"], decoded.Arguments);
        Assert.Equal(folder, decoded.WorkingDirectory);

        Assert.Throws<ArgumentException>(() => SingleInstance.Encode(new string[SecondInstance.MaxArguments + 1], folder));
        Assert.Throws<ArgumentException>(() => SingleInstance.Encode([new string('a', SecondInstance.MaxBytes)], folder));

        // A relative folder, bytes after the end, a length past it, invalid UTF-8, a NUL: none is a run.
        Assert.Null(SingleInstance.Decode(SingleInstance.Encode(["a"], "folder").AsSpan(8)));
        Assert.Null(SingleInstance.Decode([.. message.AsSpan(8), 0]));
        Assert.Null(SingleInstance.Decode(message.AsSpan(8, message.Length - 9)));
        var invalid = SingleInstance.Encode(["a"], folder);
        invalid[16] = 0xff;
        Assert.Null(SingleInstance.Decode(invalid.AsSpan(8)));
        Assert.Null(SingleInstance.Decode(SingleInstance.Encode(["a\0b"], folder).AsSpan(8)));
        Assert.Null(SingleInstance.Decode([0xff, 0xff, 0xff, 0xff, 0, 0, 0, 0]));
    }

    [Fact]
    public void The_app_hears_of_each_later_run_on_its_UI_thread_once_launched_and_lets_go_of_the_id_as_it_exits()
    {
        var held = Claim("app", out _)!;
        Assert.Null(Claim("app", out _, "before"));
        var app = new Application(() => new Window { Title = "App" });
        var heard = new List<string>();
        app.SecondInstanceStarted += instance => heard.Add(instance.Arguments[0]);
        var platform = new HeadlessPlatform(TestSystemFonts.With(new HeadlessOptions()));

        platform.Launch(new SingleInstanceApplication(app, held, NotTheSystems));
        platform.RunUntil(() => heard.Count == 1);
        Assert.Equal(["before"], heard);
        Assert.Null(Claim("app", out _, "after"));
        platform.RunUntil(() => heard.Count == 2);
        Assert.Equal(["before", "after"], heard);

        Assert.True(platform.Exit());
        using var next = Claim("app", out _);
        Assert.NotNull(next);
    }

    [Fact]
    public void A_run_the_system_started_to_open_a_document_or_a_link_hands_the_app_what_it_opens_not_another_run()
    {
        var held = Claim("app", out _)!;
        var app = new Application(() => new Window { Title = "App" });
        var runs = new List<string>();
        var opened = new List<string>();
        app.SecondInstanceStarted += instance => runs.Add(string.Join(" ", instance.Arguments));
        app.FilesOpened += files => opened.AddRange(files.Select(file => file.Path!));
        app.UrlsOpened += urls => opened.AddRange(urls.Select(url => url.ToString()));
        var platform = new HeadlessPlatform(TestSystemFonts.With(new HeadlessOptions()));
        var book = TestPaths.Rooted("/Users/someone/Walden.epub");

        platform.Launch(new SingleInstanceApplication(app, held, AsTheBackendReads));
        Assert.Null(Claim("app", out _, "--url", "app://show/today"));
        Assert.Null(Claim("app", out _, "--url", "other://x"));
        Assert.Null(Claim("app", out _, "--file", book));
        Assert.Null(Claim("app", out _, "--open", "Walden.epub"));
        platform.RunUntil(() => runs.Count == 1);
        Assert.Equal(["app://show/today", book], opened);
        Assert.Equal(["--open Walden.epub"], runs);
        Assert.True(platform.Exit());

        // As the backend reads them: a system run's arguments start with its switch, and carry what the app opens or not.
        bool AsTheBackendReads(IReadOnlyList<string> arguments, out IReadOnlyList<PickedFile> files, out IReadOnlyList<Uri> links)
        {
            files = arguments is ["--file", var path] ? [new PickedFile(path)] : [];
            links = arguments is ["--url", var text] && text.StartsWith("app:", StringComparison.Ordinal) ? [new Uri(text)] : [];
            return arguments is ["--file" or "--url", ..];
        }
    }

    private static bool NotTheSystems(IReadOnlyList<string> arguments, out IReadOnlyList<PickedFile> files, out IReadOnlyList<Uri> links)
    {
        files = [];
        links = [];
        return false;
    }
}
