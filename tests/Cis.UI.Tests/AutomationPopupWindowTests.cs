using System.Net.Sockets;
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
        Text(Send(client, $$"""{"command": "screenshot", "path": "{{whole}}"}"""));
        var (_, wholeHeight, _) = Png.Decode(File.ReadAllBytes(whole));
        Assert.True(wholeHeight >= (int)MathF.Ceiling(popup.Surface!.Area.Bottom));
        Assert.True(wholeHeight > (int)height);
        // An item outside the window is no longer "outside the window".
        var item = Path.Combine(_folder, "item.png");
        var shot = Text(Send(client, $$"""{"command": "screenshot", "path": "{{item}}", "label": "Dragon fruit", "role": "MenuItem", "pad": 0}"""));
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

    private Socket Connect()
    {
        var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        socket.Connect(new UnixDomainSocketEndPoint(SocketPath));
        return socket;
    }

    /// <summary>Sends <paramref name="request"/> and waits for the reply, pumping the app's UI thread meanwhile, the clock standing still.</summary>
    private JsonElement Send(Socket client, string request)
    {
        string? reply = null;
        _ = Task.Run(() =>
        {
            var stream = new NetworkStream(client, ownsSocket: false);
            stream.Write(Encoding.UTF8.GetBytes(request + "\n"));
            var bytes = new List<byte>();
            var one = new byte[1];
            while (stream.Read(one, 0, 1) == 1 && one[0] != (byte)'\n') bytes.Add(one[0]);
            var text = Encoding.UTF8.GetString(bytes.ToArray());
            _platform.Dispatcher.Post(() => reply = text);
        }, TestContext.Current.CancellationToken);
        _platform.RunUntil(() => reply is not null, TimeSpan.FromSeconds(20));
        return JsonDocument.Parse(reply!).RootElement.Clone();
    }

    private static string Text(JsonElement reply)
    {
        Assert.True(reply.GetProperty("ok").GetBoolean(), reply.TryGetProperty("error", out var error) ? error.GetString() : reply.ToString());
        return reply.GetProperty("text").GetString()!;
    }
}
