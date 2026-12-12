using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace Cis.DevTools.Tests;

/// <summary>
/// DevTools inspecting an app built with an older Cis: one from before the process and the console were told of, or
/// one from before stopping was. The app refuses a subscription that names an event it doesn't know, and DevTools
/// still gets the events the app has, and says what it doesn't.
/// </summary>
public sealed class OlderAppTests : IDisposable
{
    private readonly string _folder;
    private readonly Socket _listener;
    private readonly List<string> _subscriptions = new();
    private readonly CancellationTokenSource _stop = new();
    // The events the app doesn't know; set by each test before DevTools connects.
    private string[] _unknown = [];

    public OlderAppTests()
    {
        _folder = Directory.CreateTempSubdirectory("cis-devtools-old-").FullName;
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(_folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        _listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        _listener.Bind(new UnixDomainSocketEndPoint(SocketPath));
        _listener.Listen(1);
        _ = Task.Run(ServeAsync);
    }

    private string SocketPath => Path.Combine(_folder, "old");

    public void Dispose()
    {
        _stop.Cancel();
        _listener.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    /// <summary>Answers as an older app does: no events it doesn't know (<see cref="_unknown"/>), and no windows.</summary>
    private async Task ServeAsync()
    {
        try
        {
            using var client = await _listener.AcceptAsync(_stop.Token);
            using var stream = new NetworkStream(client);
            using var reader = new StreamReader(stream);
            while (await reader.ReadLineAsync(_stop.Token) is { } line)
            {
                using var request = JsonDocument.Parse(line);
                var root = request.RootElement;
                var id = root.GetProperty("id").GetRawText();
                var unknown = root.GetProperty("command").GetString() == "subscribe"
                    ? root.GetProperty("events").GetString()!.Split(',').FirstOrDefault(_unknown.Contains)
                    : null;
                var reply = root.GetProperty("command").GetString() switch
                {
                    "subscribe" when unknown is not null =>
                        $$"""{"id": {{id}}, "ok": false, "error": "There is no event \"{{unknown}}\"."}""",
                    "subscribe" => $$"""{"id": {{id}}, "ok": true, "text": "Subscribed."}""",
                    "windows" => $$"""{"id": {{id}}, "ok": true, "text": "", "windows": []}""",
                    _ => $$"""{"id": {{id}}, "ok": false, "error": "No window."}""",
                };
                if (root.GetProperty("command").GetString() == "subscribe")
                {
                    lock (_subscriptions) _subscriptions.Add(root.GetProperty("events").GetString()!);
                }
                await stream.WriteAsync(Encoding.UTF8.GetBytes(reply + "\n"), _stop.Token);
            }
        }
        catch (Exception e) when (e is OperationCanceledException or IOException or SocketException or ObjectDisposedException)
        {
        }
    }

    [Fact]
    public void An_app_that_doesnt_report_its_process_still_sends_its_other_events_and_its_panes_say_so()
    {
        _unknown = ["process", "console", "stopping"];
        using var devTools = new DevToolsHarness(SocketPath);
        devTools.Await(() => !devTools.Inspector.AppReportsProcess.Peek());
        devTools.Await(() =>
        {
            lock (_subscriptions) return _subscriptions.Count == 3;
        });
        lock (_subscriptions)
        {
            Assert.Equal("tree,focus,windows,reload,process,console,stopping", _subscriptions[0]);
            Assert.Equal("tree,focus,windows,reload,process,console", _subscriptions[1]);
            Assert.Equal("tree,focus,windows,reload", _subscriptions[2]);
        }
        Assert.DoesNotContain(devTools.Inspector.Log.Peek(), entry => entry.Kind == LogKind.Error);
        Assert.Contains(devTools.Driver.Nodes(), n => n.Label?.StartsWith("This app's Cis is older than DevTools", StringComparison.Ordinal) == true);
        devTools.Driver.Click("Performance", Cis.Platform.AccessibilityRole.Button);
        devTools.Session.Frames();
        Assert.Contains(devTools.Driver.Nodes(), n => n.Label?.StartsWith("This app's Cis is older than DevTools", StringComparison.Ordinal) == true);
    }

    [Fact]
    public void An_app_that_doesnt_tell_of_stopping_still_reports_its_process_and_console()
    {
        _unknown = ["stopping"];
        using var devTools = new DevToolsHarness(SocketPath);
        devTools.Await(() =>
        {
            lock (_subscriptions) return _subscriptions.Count == 2;
        });
        devTools.RunFor(TimeSpan.FromMilliseconds(200));
        lock (_subscriptions) Assert.Equal("tree,focus,windows,reload,process,console", _subscriptions[^1]);
        Assert.True(devTools.Inspector.AppReportsProcess.Peek());
        Assert.DoesNotContain(devTools.Inspector.Log.Peek(), entry => entry.Kind == LogKind.Error);
        Assert.DoesNotContain(devTools.Driver.Nodes(), n => n.Label?.StartsWith("This app's Cis is older than DevTools", StringComparison.Ordinal) == true);
    }
}
