using Cis.UI.Automation;

namespace Cis.UI.Tests;

/// <summary>The private channel an app serves automation and its later runs on.</summary>
public sealed class PrivateChannelTests : IDisposable
{
    private readonly string _folder;

    public PrivateChannelTests()
    {
        _folder = Directory.CreateTempSubdirectory("cis-channel-").FullName;
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(_folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    /// <summary>
    /// A listener closed while it waits, cancelled or not, ends the wait as it says it does: a socket closed alone answers
    /// with the system's own error (ECANCELED), which nobody waiting expects.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_listener_closed_while_it_waits_says_so(bool cancelled)
    {
        for (var i = 0; i < 100; i++)
        {
            using var stop = new CancellationTokenSource();
            var listener = PrivateChannel.Listen(Path.Combine(_folder, "s"), backlog: 1);
            // Now and then closed before the wait begins, on another thread.
            var waiting = i % 3 == 0 ? Task.Run(() => listener.AcceptAsync(stop.Token), TestContext.Current.CancellationToken) : listener.AcceptAsync(stop.Token);
            if (cancelled) stop.Cancel();
            listener.Dispose();
            var ended = await Record.ExceptionAsync(() => waiting);
            Assert.True(ended is ObjectDisposedException || (cancelled && ended is OperationCanceledException), $"run {i}: {ended}");
        }
    }
}
