using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace Cis.DevTools.Tests;

/// <summary>
/// DevTools inspecting an app built with a Cis from before the process and the console were told of: the app refuses
/// a subscription that names them, and DevTools still gets the events the app has, and says what it doesn't.
/// </summary>
public sealed class OlderAppTests : IDisposable
{
    private readonly string _folder;
    private readonly Socket _listener;
    private readonly List<string> _subscriptions = new();
    private readonly CancellationTokenSource _stop = new();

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

    /// <summary>Answers as an older app does: no "process" or "console" events, and no windows.</summary>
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
                var reply = root.GetProperty("command").GetString() switch
                {
                    "subscribe" when root.GetProperty("events").GetString()!.Contains("process", StringComparison.Ordinal) =>
                        $$"""{"id": {{id}}, "ok": false, "error": "There is no event \"process\": frames, tree, focus, windows, reload, or all."}""",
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
        using var devTools = new DevToolsHarness(SocketPath);
        devTools.Await(() => !devTools.Inspector.AppReportsProcess.Peek());
        devTools.Await(() =>
        {
            lock (_subscriptions) return _subscriptions.Count == 2;
        });
        lock (_subscriptions)
        {
            Assert.Contains("process", _subscriptions[0], StringComparison.Ordinal);
            Assert.Equal("tree,focus,windows,reload", _subscriptions[1]);
        }
        Assert.DoesNotContain(devTools.Inspector.Log.Peek(), entry => entry.Kind == LogKind.Error);
        Assert.Contains(devTools.Driver.Nodes(), n => n.Label?.StartsWith("This app's Cis is older than DevTools", StringComparison.Ordinal) == true);
        devTools.Driver.Click("Performance", Cis.Platform.AccessibilityRole.Button);
        devTools.Session.Frames();
        Assert.Contains(devTools.Driver.Nodes(), n => n.Label?.StartsWith("This app's Cis is older than DevTools", StringComparison.Ordinal) == true);
    }
}
