using System.Net.Sockets;

namespace Cis.DevTools.Tests;

/// <summary>
/// DevTools opened by the app (<c>--close-with-target</c>) goes when the app quits, and only then: it stays when the
/// app fails, to show what it wrote last, and when the connection just ends, as when <c>dotnet watch</c> restarts the
/// app, to connect again.
/// </summary>
public sealed class CloseWithTargetTests
{
    [Fact]
    public void It_closes_when_the_app_quits()
    {
        using var target = new TargetApp();
        using var devTools = new DevToolsHarness(target.SocketPath, closeWithTarget: true);
        devTools.Await(() => devTools.Inspector.Tree.Peek() is not null);

        target.Quit();

        devTools.Platform.RunInRealTime(() => devTools.View.IsClosed);
        Assert.Contains(devTools.Inspector.Log.Peek(), entry => entry.Text == "The app quit.");
    }

    [Fact]
    public void It_stays_when_the_app_fails_with_the_failure_in_the_console()
    {
        using var target = new TargetApp();
        using var devTools = new DevToolsHarness(target.SocketPath, closeWithTarget: true);
        devTools.Await(() => devTools.Inspector.Tree.Peek() is not null);
        var marker = Guid.NewGuid().ToString("N");

        target.Fail(new InvalidOperationException($"boom {marker}"));

        var inspector = devTools.Inspector;
        devTools.Await(() => inspector.Connection.Peek() == ConnectionState.Connecting);
        Assert.False(devTools.View.IsClosed);
        Assert.Contains(inspector.Log.Peek(), entry => entry.Kind == LogKind.Error && entry.Text.StartsWith("The app failed", StringComparison.Ordinal));
        var lines = Enumerable.Range(0, inspector.Console.Count).Select(i => inspector.Console[i].Text);
        Assert.Contains($"The app failed: System.InvalidOperationException: boom {marker}", lines);
    }

    [Fact]
    public void It_stays_when_the_connection_ends_without_the_app_saying_it_quit()
    {
        var folder = Directory.CreateTempSubdirectory("cis-dt-").FullName;
        try
        {
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            var path = Path.Combine(folder, "app");
            // An app that serves, then is gone without a word, as a process killed (or restarted by dotnet watch) is.
            using var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            listener.Bind(new UnixDomainSocketEndPoint(path));
            listener.Listen(1);
            using var devTools = new DevToolsHarness(path, closeWithTarget: true);
            Socket? accepted = null;
            var accepting = listener.AcceptAsync(TestContext.Current.CancellationToken).AsTask().ContinueWith(
                t => accepted = t.Result, TestContext.Current.CancellationToken, TaskContinuationOptions.OnlyOnRanToCompletion, TaskScheduler.Default);
            devTools.Await(() => Volatile.Read(ref accepted) is not null);
            // Gone: nothing serves at the path any more, so DevTools keeps trying.
            listener.Dispose();
            accepted!.Dispose();

            var inspector = devTools.Inspector;
            devTools.Await(() => inspector.Log.Peek().Any(entry => entry.Text.StartsWith("The connection ended", StringComparison.Ordinal)));
            Assert.False(devTools.View.IsClosed);
            Assert.Equal(ConnectionState.Connecting, inspector.Connection.Peek());
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
