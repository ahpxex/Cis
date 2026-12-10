using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Cis.Platform.Headless;
using Cis.UI.Automation;
using Cis.UI.Testing;

namespace Cis.UI.Tests;

/// <summary>
/// The automation server, driven by a client over its socket as an agent drives it: the app runs on the headless
/// platform, whose UI thread is the test's, pumped while the client waits for each reply on another thread.
/// </summary>
public sealed class AutomationServerTests : IDisposable
{
    private readonly string _folder;
    private readonly HeadlessPlatform _platform;
    private readonly Application _app;
    private readonly Window _window;
    private readonly Label _count = new("0 added");
    private readonly TextBox _name = new() { AccessibilityLabel = "Name" };
    private readonly TextBox _password = new() { AccessibilityLabel = "Password", IsPassword = true };
    private readonly Slider _volume = new() { AccessibilityLabel = "Volume", Minimum = 0, Maximum = 10, Step = 1, Value = 3 };
    private int _added;

    public AutomationServerTests()
    {
        _folder = Directory.CreateTempSubdirectory("cis-automation-").FullName;
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(_folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        _platform = new HeadlessPlatform(TestSystemFonts.With(new HeadlessOptions()));
        var add = new Button("Add");
        add.Click += () => _count.Text = $"{++_added} added";
        _window = new Window
        {
            Title = "Main",
            InitialSize = new Size(300, 240),
            Content = new StackPanel { add, _count, _name, _password, _volume },
        };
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
    public void A_client_reads_the_windows_and_their_trees_clicks_by_label_and_reads_the_change_back()
    {
        using var server = AutomationServer.Start(_app, SocketPath);
        using var client = Connect();

        var windows = Send(client, """{"id": 7, "command": "windows"}""");
        Assert.Equal(7, windows.GetProperty("id").GetInt32());
        Assert.Equal("0: \"Main\" 300×240 at scale 1\n", Text(windows));

        var tree = Text(Send(client, """{"command": "tree"}"""));
        Assert.Contains("Button \"Add\"", tree, StringComparison.Ordinal);
        Assert.Contains("Text \"0 added\"", tree, StringComparison.Ordinal);
        Assert.Contains("Slider \"Volume\" = \"3\" (3 in 0…10)", tree, StringComparison.Ordinal);

        var click = Send(client, """{"command": "click", "label": "Add", "role": "Button"}""");
        Assert.StartsWith("Clicked Button \"Add\"", Text(click), StringComparison.Ordinal);
        Assert.True(click.GetProperty("settled").GetBoolean());
        Assert.Equal(1, _added);
        Assert.StartsWith("Text \"1 added\" (", Text(Send(client, """{"command": "find", "label": "1 added"}""")), StringComparison.Ordinal);

        // A label can be matched by its start or a part of it; a role or value narrows what is sought.
        Assert.StartsWith("Text \"1 added\"", Text(Send(client, """{"command": "find", "label": "1 a", "match": "prefix"}""")), StringComparison.Ordinal);
        Assert.StartsWith("Text \"1 added\"", Text(Send(client, """{"command": "find", "label": "added", "match": "contains"}""")), StringComparison.Ordinal);
        Assert.StartsWith("Slider \"Volume\"", Text(Send(client, """{"command": "find", "label": "Vol", "match": "prefix", "value": "3"}""")), StringComparison.Ordinal);
        Assert.StartsWith("Nothing in the window is read as starting with \"Vol\" valued \"9\". It has:\n",
            Send(client, """{"command": "find", "label": "Vol", "match": "prefix", "value": "9"}""").GetProperty("error").GetString(), StringComparison.Ordinal);
        Assert.Equal("A label matches \"exact\", \"prefix\" or \"contains\", not \"regex\".",
            Send(client, """{"command": "find", "label": "V", "match": "regex"}""").GetProperty("error").GetString());

        var missing = Send(client, """{"command": "click", "label": "Remove"}""");
        Assert.False(missing.GetProperty("ok").GetBoolean());
        Assert.StartsWith("Nothing in the window is read as \"Remove\". It has:\n", missing.GetProperty("error").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Typing_takes_the_keyboard_and_goes_to_the_focused_box_and_a_password_is_read_as_bullets()
    {
        using var server = AutomationServer.Start(_app, SocketPath);
        using var client = Connect();

        var refused = Send(client, """{"command": "type", "text": "x"}""");
        Assert.StartsWith("Nothing that takes text has the keyboard", refused.GetProperty("error").GetString(), StringComparison.Ordinal);
        Assert.True(_window.HasFocus);

        Send(client, """{"command": "click", "label": "Name"}""");
        Send(client, """{"command": "type", "text": "Ada"}""");
        Assert.Equal("Ada", _name.Text);
        var pressed = Send(client, """{"command": "press", "key": "Shortcut+A"}""");
        Assert.Equal("Pressed Shortcut+A.", Text(pressed));
        Send(client, """{"command": "type", "text": "Grace"}""");
        Assert.Equal("Grace", _name.Text);

        Send(client, """{"command": "click", "label": "Password"}""");
        Send(client, """{"command": "type", "text": "secret"}""");
        Assert.Equal("secret", _password.Text);
        var tree = Text(Send(client, """{"command": "tree"}"""));
        Assert.DoesNotContain("secret", tree, StringComparison.Ordinal);
        Assert.Contains("\"Password\" = \"••••••\"", tree, StringComparison.Ordinal);

        var key = Send(client, """{"command": "press", "key": "Shift+Nope"}""");
        Assert.StartsWith("There is no key \"Nope\"", key.GetProperty("error").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Actions_waits_layout_and_screenshots_answer_what_they_did()
    {
        using var server = AutomationServer.Start(_app, SocketPath);
        using var client = Connect();

        Assert.StartsWith("Did Increment on Slider \"Volume\"", Text(Send(client, """{"command": "perform", "label": "Volume", "action": "Increment"}""")), StringComparison.Ordinal);
        Assert.Equal(4, _volume.Value);
        Assert.EndsWith("doesn't take Press.", Send(client, """{"command": "perform", "label": "Volume", "action": "Press"}""").GetProperty("error").GetString(),
            StringComparison.Ordinal);

        // Something that appears later, when work on another thread finishes and posts its result.
        _ = Task.Run(async () =>
        {
            await Task.Delay(200);
            _app.Dispatcher.Post(() => _count.Text = "ready");
        }, TestContext.Current.CancellationToken);
        Assert.StartsWith("Text \"ready\"", Text(Send(client, """{"command": "wait", "label": "ready", "timeout": 5}""")), StringComparison.Ordinal);
        var late = Send(client, """{"command": "wait", "label": "Never", "timeout": 0.2}""");
        Assert.StartsWith("After 0.2 s, nothing is read as \"Never\". The window has:\n", late.GetProperty("error").GetString(), StringComparison.Ordinal);

        // Waiting for a state: a slider's number, a box's text; a box's text never reads out a password.
        Assert.StartsWith("Slider \"Volume\" = \"4\"", Text(Send(client, """{"command": "wait", "label": "Volume", "value": "4", "timeout": 1}""")),
            StringComparison.Ordinal);
        var stale = Send(client, """{"command": "wait", "label": "Volume", "value": "3", "timeout": 0.2}""");
        Assert.StartsWith("After 0.2 s, nothing is read as \"Volume\" valued \"3\".", stale.GetProperty("error").GetString(), StringComparison.Ordinal);
        var notChecked = Send(client, """{"command": "wait", "label": "Volume", "checked": true, "timeout": 0.2}""");
        Assert.StartsWith("After 0.2 s, nothing is read as \"Volume\", checked.", notChecked.GetProperty("error").GetString(), StringComparison.Ordinal);
        _password.Text = "secret";
        var hidden = Send(client, """{"command": "wait", "label": "Password", "value": "secret", "timeout": 0.2}""");
        Assert.False(hidden.GetProperty("ok").GetBoolean());

        Assert.Equal("No layout problems.", Text(Send(client, """{"command": "audit"}""")));
        _count.Width = 1000;
        var audit = Send(client, """{"command": "audit"}""");
        Assert.StartsWith("The layout at 300×240 has 1 problem (\"layout\" shows the tree):\n", audit.GetProperty("error").GetString(), StringComparison.Ordinal);
        _count.Width = float.NaN;

        var layout = Send(client, """{"command": "layout"}""");
        Assert.Equal(0, layout.GetProperty("problems").GetInt32());
        Assert.Contains("StackPanel", Text(layout), StringComparison.Ordinal);

        var image = Path.Combine(_folder, "window.png");
        var shot = Send(client, $$"""{"command": "screenshot", "path": "{{image}}"}""");
        Assert.Equal((300, 240), (shot.GetProperty("width").GetInt32(), shot.GetProperty("height").GetInt32()));
        var (width, height, _) = Cis.Testing.Png.Decode(File.ReadAllBytes(image));
        Assert.Equal((300, 240), (width, height));

        Assert.Equal("The window is 400×300.", Text(Send(client, """{"command": "resize", "width": 400, "height": 300}""")));
        Assert.Equal(new Size(400, 300), _window.Metrics.Size);

        var unknown = Send(client, """{"command": "dance"}""");
        Assert.StartsWith("There is no command \"dance\".", unknown.GetProperty("error").GetString(), StringComparison.Ordinal);
        Assert.StartsWith("The request isn't JSON", Send(client, "{nope").GetProperty("error").GetString(), StringComparison.Ordinal);

        // The window closes once the reply is sent: closing the last one may end the app, and the connection with it.
        Assert.Equal("Closing \"Main\": it closes once this reply is sent.", Text(Send(client, """{"command": "close"}""")));
        _platform.RunUntil(() => !_window.IsOpen);
        Assert.Equal("No windows are open.", Text(Send(client, """{"command": "windows"}""")));
    }

    [Fact]
    public void A_window_that_doesnt_settle_says_why()
    {
        using var server = AutomationServer.Start(_app, SocketPath);
        using var client = Connect();
        Assert.Equal("The window asks for no frame.\n", Text(Send(client, """{"command": "frames"}""")));

        var restless = new TestBox(10, 10) { AccessibilityLabel = "Restless" };
        restless.MeasureWith = () =>
        {
            restless.InvalidateMeasure();
            return new Size(10, 10);
        };
        ((StackPanel)_window.Content!).Add(restless);

        var settle = Send(client, """{"command": "settle", "timeout": 0.3}""");
        Assert.False(settle.GetProperty("settled").GetBoolean());
        const string Why = "The last frame's layout kept invalidating itself for 8 passes; still to lay out: StackPanel > TestBox \"Restless\"[5].";
        Assert.StartsWith("The window still asks for frames after the time given.\nThe window asks for a frame.\n", Text(settle), StringComparison.Ordinal);
        Assert.Contains(Why, Text(settle), StringComparison.Ordinal);
        Assert.Contains(Why, settle.GetProperty("frames").GetString(), StringComparison.Ordinal);
        Assert.Contains(Why, Text(Send(client, """{"command": "frames"}""")), StringComparison.Ordinal);
        // And a command that settles first says so too.
        var click = Send(client, """{"command": "click", "label": "Add", "settle": 0.2}""");
        Assert.False(click.GetProperty("settled").GetBoolean());
        Assert.Contains(Why, click.GetProperty("frames").GetString(), StringComparison.Ordinal);

        _window.Content = new Label("Calm");
        Assert.True(Send(client, """{"command": "settle", "timeout": 2}""").GetProperty("settled").GetBoolean());
    }

    [Fact]
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    public void The_socket_is_the_users_alone_and_goes_away_with_the_server()
    {
        var open = Directory.CreateTempSubdirectory("cis-automation-open-").FullName;
        try
        {
            File.SetUnixFileMode(open, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute);
            var refused = Assert.Throws<InvalidOperationException>(() => AutomationServer.Start(_app, Path.Combine(open, "s")));
            Assert.Contains("is open to other users", refused.Message, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(open, recursive: true);
        }
        Assert.Throws<ArgumentException>(() => AutomationServer.Start(_app, "relative/s"));

        var server = AutomationServer.Start(_app, SocketPath);
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(SocketPath));
        Assert.Throws<InvalidOperationException>(() => AutomationServer.Start(_app, SocketPath));
        server.Dispose();
        Assert.False(File.Exists(SocketPath));

        // What an earlier run left behind, that nothing serves on, is taken over.
        File.WriteAllText(SocketPath, "");
        AutomationServer.Start(_app, SocketPath).Dispose();
    }

    private Socket Connect()
    {
        var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        socket.Connect(new UnixDomainSocketEndPoint(SocketPath));
        return socket;
    }

    /// <summary>
    /// Sends a request and pumps the app's UI thread until the reply comes: the client posts it to the UI thread, as
    /// the headless platform waits for work other threads post.
    /// </summary>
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
