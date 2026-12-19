using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Cis.Platform.Headless;
using Cis.Reactive;
using Cis.Testing;
using Cis.UI.Automation;
using static Cis.UI.Markup;

namespace Cis.UI.Tests;

/// <summary>
/// The automation server on a platform with popup windows: what an agent clicks, finds and takes screenshots of in a
/// popup reaching past the window's edges, on its own window, is where the user sees it.
/// </summary>
[Collection(nameof(ConsoleTests))]
public sealed class AutomationPopupWindowTests : IDisposable
{
    private static readonly string[] s_fruit = ["Apple", "Banana", "Cherry", "Dragon fruit"];

    private readonly string _folder;
    private readonly HeadlessPlatform _platform;
    private readonly Application _app;
    private readonly Window _window;
    private readonly Signal<string> _choice = new("Banana");
    // How long each request took to answer, for a reply that never comes to say.
    private readonly List<TimeSpan> _took = new();

    public AutomationPopupWindowTests()
    {
        _folder = Directory.CreateTempSubdirectory("cis-automation-").FullName;
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(_folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        _platform = new HeadlessPlatform(TestSystemFonts.With(new HeadlessOptions { SupportsPopupWindows = true }));
        _window = Window("Fruit", size: new Size(260, 110), content: () =>
            StackPanel(horizontalAlignment: Alignment.Start, verticalAlignment: Alignment.End, margin: 12, content: () =>
                ComboBox(_choice, s_fruit, accessibilityLabel: "Fruit")));
        _app = new Application(() => _window);
        _platform.Launch(_app);
        _platform.RenderFrames();
    }

    public void Dispose()
    {
        if (_window.IsOpen) _window.Close();
        Directory.Delete(_folder, recursive: true);
    }

    private string SocketPath => Path.Combine(_folder, "s");

    [Fact]
    public void An_agent_clicks_finds_and_takes_screenshots_of_a_list_reaching_past_the_window()
    {
        using var server = AutomationServer.Start(_app, SocketPath);
        using var client = Connect();
        Text(Send(client, """{"command": "click", "label": "Fruit"}"""));
        var popup = Assert.Single(_window.Popups);
        Assert.True(popup.IsOnOwnWindow);
        var height = _window.Metrics.Size.Height;

        // Found where it is, past the window's foot, and listed with the window's popups.
        var found = Text(Send(client, """{"command": "find", "label": "Dragon fruit", "role": "MenuItem"}"""));
        Assert.StartsWith("MenuItem \"Dragon fruit\"", found, StringComparison.Ordinal);
        Assert.True(popup.Content.BoundsInWindow.Bottom > height);
        Assert.Single(Send(client, """{"command": "elements"}""").GetProperty("popups").EnumerateArray().ToList());

        // The window and the list as the user sees them: the image reaches as far as the list does.
        var whole = Path.Combine(_folder, "whole.png");
        Text(Send(client, $$"""{"command": "screenshot", "path": "{{Escaped(whole)}}"}"""));
        var (_, wholeHeight, _) = Png.Decode(File.ReadAllBytes(whole));
        Assert.True(wholeHeight >= (int)MathF.Ceiling(popup.Surface!.Area.Bottom));
        Assert.True(wholeHeight > (int)height);
        // An item outside the window is no longer "outside the window".
        var item = Path.Combine(_folder, "item.png");
        var shot = Text(Send(client, $$"""{"command": "screenshot", "path": "{{Escaped(item)}}", "label": "Dragon fruit", "role": "MenuItem", "pad": 0}"""));
        Assert.Contains("of MenuItem", shot, StringComparison.Ordinal);
        var row = Assert.IsType<MenuItem>(((Menu)popup.Content).OfType<MenuItem>().Single(each => each.Text == "Dragon fruit"));
        var (itemWidth, itemHeight, rgba) = Png.Decode(File.ReadAllBytes(item));
        // The headless window draws at scale 1: the row's pixels, out to whole ones.
        Assert.InRange(itemHeight, (int)row.BoundsInWindow.Height, (int)row.BoundsInWindow.Height + 2);
        Assert.InRange(itemWidth, (int)row.BoundsInWindow.Width, (int)row.BoundsInWindow.Width + 2);
        // Drawn: the menu's surface under the row, not the nothing around the window.
        Assert.Equal(255, rgba[3]);

        // A click on it goes to the list's window, and chooses it.
        Assert.StartsWith("Clicked MenuItem \"Dragon fruit\"", Text(Send(client, """{"command": "click", "label": "Dragon fruit", "role": "MenuItem"}""")), StringComparison.Ordinal);
        Assert.Equal("Dragon fruit", _choice.Value);
        Assert.Empty(_window.Popups);
    }

    /// <summary>A connection to the server, as any client's: a socket, a named pipe on Windows.</summary>
    private Stream Connect() => PrivateChannel.TryConnect(SocketPath) ?? throw new InvalidOperationException($"Nothing serves at {SocketPath}.");

    /// <summary>
    /// Sends <paramref name="request"/> and waits for the reply, pumping the app's UI thread meanwhile, the clock standing
    /// still. A reply that never comes says how far the exchange got: on Windows CI it has stalled now and then (never
    /// on macOS, nor on a Windows machine run after run), at a different request each time.
    /// </summary>
    private JsonElement Send(Stream client, string request)
    {
        string? reply = null;
        var written = 0;
        var read = 0;
        var posted = 0;
        var clock = Stopwatch.StartNew();
        _ = Task.Run(() =>
        {
            client.Write(Encoding.UTF8.GetBytes(request + "\n"));
            client.Flush();
            Volatile.Write(ref written, 1);
            var bytes = new List<byte>();
            var one = new byte[1];
            while (client.Read(one, 0, 1) == 1 && one[0] != (byte)'\n')
            {
                bytes.Add(one[0]);
                Interlocked.Increment(ref read);
            }
            var text = Encoding.UTF8.GetString(bytes.ToArray());
            Volatile.Write(ref posted, 1);
            _platform.Dispatcher.Post(() => reply = text);
        }, TestContext.Current.CancellationToken);
        try
        {
            _platform.RunUntil(() => reply is not null, TimeSpan.FromSeconds(20));
        }
        catch (TimeoutException e)
        {
            ThreadPool.GetAvailableThreads(out var workers, out var ports);
            throw new TimeoutException(string.Create(CultureInfo.InvariantCulture,
                $"No reply to {request} after {clock.Elapsed.TotalSeconds:0.#} s: the request was {(Volatile.Read(ref written) == 1 ? "written" : "not written")}, " +
                $"{Volatile.Read(ref read)} bytes of the reply read, the reply {(Volatile.Read(ref posted) == 1 ? "posted" : "not posted")}; " +
                $"earlier requests took {string.Join(", ", _took.Select(each => each.TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture)))} s; " +
                $"{_window.Popups.Count} popups open; the pool has {ThreadPool.ThreadCount} threads, {ThreadPool.PendingWorkItemCount} items waiting, " +
                $"{workers} workers and {ports} I/O threads available."), e);
        }
        _took.Add(clock.Elapsed);
        return JsonDocument.Parse(reply!).RootElement.Clone();
    }

    /// <summary><paramref name="value"/> escaped to stand inside a JSON string (a Windows path's backslashes).</summary>
    private static string Escaped(string value) => JsonEncodedText.Encode(value).ToString();

    private static string Text(JsonElement reply)
    {
        Assert.True(reply.GetProperty("ok").GetBoolean(), reply.TryGetProperty("error", out var error) ? error.GetString() : reply.ToString());
        return reply.GetProperty("text").GetString()!;
    }
}
