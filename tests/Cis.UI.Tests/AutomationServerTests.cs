using System.Diagnostics;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using Cis.Platform;
using Cis.Platform.Headless;
using Cis.Reactive;
using Cis.Testing;
using Cis.UI.Automation;

namespace Cis.UI.Tests;

/// <summary>
/// The automation server, driven by a client over its socket as an agent drives it: the app runs on the headless
/// platform, whose UI thread is the test's, pumped while the client waits for each reply on another thread.
/// </summary>
[Collection(nameof(ConsoleTests))]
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
        // None found says what came close and how it differs, then the whole tree.
        var nine = Send(client, """{"command": "find", "label": "Vol", "match": "prefix", "value": "9"}""").GetProperty("error").GetString()!;
        Assert.StartsWith("Nothing in the window is read as starting with \"Vol\" valued \"9\".\nClose to it:\n  Slider \"Volume\"", nine, StringComparison.Ordinal);
        Assert.Contains(": valued \"3\", not \"9\"\nThe window has:\n", nine, StringComparison.Ordinal);
        Assert.Equal("A label matches \"exact\", \"prefix\" or \"contains\", not \"regex\".",
            Send(client, """{"command": "find", "label": "V", "match": "regex"}""").GetProperty("error").GetString());

        var missing = Send(client, """{"command": "click", "label": "Remove"}""");
        Assert.False(missing.GetProperty("ok").GetBoolean());
        Assert.StartsWith("Nothing in the window is read as \"Remove\".\nThe window has:\n", missing.GetProperty("error").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public void A_node_is_sought_inside_another_when_its_label_alone_names_several()
    {
        var closed = new List<string>();
        var inTip = new Button("Close");
        inTip.Click += () => closed.Add("tip");
        var outside = new Button("Close");
        outside.Click += () => closed.Add("window");
        var tip = new StackPanel { new Label("A tip"), inTip };
        tip.AccessibilityRole = AccessibilityRole.Group;
        tip.AccessibilityLabel = "Tip";
        var page = new StackPanel { tip, outside };
        page.AccessibilityRole = AccessibilityRole.Group;
        page.AccessibilityLabel = "Page";
        _window.Content = page;
        _platform.RenderFrames();
        using var server = AutomationServer.Start(_app, SocketPath);
        using var client = Connect();

        // Read as "Close" alone, there are two, and the refusal says how to tell them apart.
        var both = Send(client, """{"command": "click", "label": "Close", "role": "Button"}""").GetProperty("error").GetString()!;
        Assert.StartsWith("2 nodes in the window are read as \"Close\" with role Button:", both, StringComparison.Ordinal);
        Assert.Contains("inside.label=", both, StringComparison.Ordinal);
        Assert.Empty(closed);

        // Inside the tip, there is one: the tip's.
        var click = Send(client, """{"command": "click", "label": "Close", "role": "Button", "inside": {"label": "Tip", "role": "Group"}}""");
        Assert.StartsWith("Clicked Button \"Close\"", Text(click), StringComparison.Ordinal);
        Assert.Equal(["tip"], closed);
        Assert.Equal(1, Send(client, """{"command": "find", "label": "Close", "inside": {"label": "Tip"}}""").GetProperty("count").GetInt32());
        // What it is inside may itself be inside something.
        Assert.Equal(2, Send(client, """{"command": "find", "label": "Close", "inside": {"label": "Page"}}""").GetProperty("count").GetInt32());
        Assert.Equal(1, Send(client, """{"command": "find", "label": "Close", "inside": {"role": "Group", "inside": {"label": "Page"}}}""").GetProperty("count").GetInt32());

        // Nothing there is said as for any search: the scope missing first, else what is in it that is close.
        var noScope = Send(client, """{"command": "find", "label": "Close", "inside": {"label": "Hint"}}""").GetProperty("error").GetString()!;
        Assert.StartsWith("What it is inside isn't there. Nothing in the window is read as \"Hint\".", noScope, StringComparison.Ordinal);
        var nothingIn = Send(client, """{"command": "find", "label": "close", "inside": {"label": "Tip"}}""").GetProperty("error").GetString()!;
        Assert.StartsWith("Nothing in the window is read as \"close\", inside read as \"Tip\".\nClose to it:\n  Button \"Close\"", nothingIn, StringComparison.Ordinal);
        Assert.Contains(": the label but for case\n", nothingIn, StringComparison.Ordinal);

        // Waiting for it to go waits for none inside the tip, the window's own staying.
        tip.IsVisible = false;
        _platform.RenderFrames();
        Assert.Equal("Nothing is read as \"Close\" with role Button, inside read as \"Tip\".",
            Text(Send(client, """{"command": "wait", "label": "Close", "role": "Button", "gone": true, "inside": {"label": "Tip"}}""")));
        Assert.StartsWith("Button \"Close\"", Text(Send(client, """{"command": "find", "label": "Close"}""")), StringComparison.Ordinal);

        // It narrows a search, so beside an element id or a point it is refused, as is anything else in it.
        Assert.Equal("\"inside\" narrows a search by \"label\" or \"role\": give one of them, not an element id or a point.",
            Send(client, """{"command": "click", "x": 10, "y": 10, "inside": {"label": "Tip"}}""").GetProperty("error").GetString());
        Assert.StartsWith("\"inside\" doesn't take \"x\". It takes ",
            Send(client, """{"command": "find", "label": "Close", "inside": {"x": 3}}""").GetProperty("error").GetString(), StringComparison.Ordinal);
        Assert.StartsWith("\"inside\" is an object",
            Send(client, """{"command": "find", "label": "Close", "inside": "Tip"}""").GetProperty("error").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public void The_elements_of_a_window_list_its_open_popups_each_with_its_anchor()
    {
        using var server = AutomationServer.Start(_app, SocketPath);
        using var client = Connect();
        var tip = new Label("A tip");
        var popup = _window.ShowPopup(new Box(tip), _count, takesFocus: false);
        _platform.RenderFrames();

        var reply = Send(client, """{"command": "elements"}""");
        // The content's seven, and the popup's box and label.
        Assert.Equal(9, reply.GetProperty("count").GetInt32());
        var count = FindId(reply.GetProperty("elements"), "0 added");
        var listed = Assert.Single(reply.GetProperty("popups").EnumerateArray().ToList());
        Assert.Equal(count, listed.GetProperty("anchor").GetInt64());
        Assert.False(listed.GetProperty("takesFocus").GetBoolean());
        var root = listed.GetProperty("element");
        Assert.Equal("Box", root.GetProperty("type").GetString());
        Assert.Equal("A tip", Assert.Single(root.GetProperty("children").EnumerateArray().ToList()).GetProperty("name").GetString());

        // The popup's root has no parent: its details name its anchor instead.
        var details = Send(client, $$"""{"command": "element", "element": {{root.GetProperty("id").GetInt64()}}}""").GetProperty("element");
        Assert.False(details.TryGetProperty("parent", out _));
        Assert.Equal(count, details.GetProperty("anchor").GetInt64());

        // An element's own tree, or a window without popups, has none.
        Assert.False(Send(client, $$"""{"command": "elements", "element": {{count}}}""").TryGetProperty("popups", out _));
        popup.Close();
        Assert.False(Send(client, """{"command": "elements"}""").TryGetProperty("popups", out _));

        // One on the window itself is beside nothing: its anchor is null.
        var notice = _window.ShowPopup(new Box(new Label("Saved")), null, takesFocus: false, lightDismiss: false);
        _platform.RenderFrames();
        var onWindow = Assert.Single(Send(client, """{"command": "elements"}""").GetProperty("popups").EnumerateArray().ToList());
        Assert.Equal(JsonValueKind.Null, onWindow.GetProperty("anchor").ValueKind);
        var noticeDetails = Send(client, $$"""{"command": "element", "element": {{onWindow.GetProperty("element").GetProperty("id").GetInt64()}}}""").GetProperty("element");
        Assert.Equal(JsonValueKind.Null, noticeDetails.GetProperty("anchor").ValueKind);
        notice.Close();

        static long FindId(JsonElement element, string name)
        {
            if (element.TryGetProperty("name", out var n) && n.GetString() == name) return element.GetProperty("id").GetInt64();
            foreach (var child in element.GetProperty("children").EnumerateArray())
            {
                if (FindId(child, name) is var id and > 0) return id;
            }
            return 0;
        }
    }

    private static double[] Numbers(JsonElement array) => array.EnumerateArray().Select(v => v.GetDouble()).ToArray();

    [Fact]
    public void Elements_get_ids_that_later_requests_name_and_one_elements_details_say_how_it_is_laid_out_and_bound()
    {
        using var server = AutomationServer.Start(_app, SocketPath);
        using var client = Connect();
        var level = new Signal<double>(3);
        _volume.Bind(() => level.Value, v => _volume.Value = v);
        level.Value = 4;
        level.Value = 5;

        var windows = Send(client, """{"command": "windows"}""");
        var listed = Assert.Single(windows.GetProperty("windows").EnumerateArray().ToList());
        Assert.Equal("Main", listed.GetProperty("title").GetString());
        var windowId = listed.GetProperty("id").GetInt64();

        var reply = Send(client, $$"""{"command": "elements", "windowId": {{windowId}}}""");
        Assert.True(reply.GetProperty("ok").GetBoolean());
        // The panel, the button and the label in it, the label, two text boxes and the slider.
        Assert.Equal(7, reply.GetProperty("count").GetInt32());
        var root = reply.GetProperty("elements");
        Assert.Equal("StackPanel", root.GetProperty("type").GetString());
        var children = root.GetProperty("children").EnumerateArray().ToList();
        Assert.Equal(["Button", "Label", "TextBox", "TextBox", "Slider"], children.Select(c => c.GetProperty("type").GetString()));
        Assert.Equal("Add", children[0].GetProperty("name").GetString());
        // A password field is named for what it is, never for what it holds.
        Assert.Equal("Password", children[3].GetProperty("name").GetString());
        var ids = children.Select(c => c.GetProperty("id").GetInt64()).ToList();
        Assert.Equal(ids.Count, ids.Distinct().Count());
        Assert.Equal(4, children[0].GetProperty("bounds").GetArrayLength());

        // Read again, the same elements have the same ids; below the depth asked, children are only counted.
        var shallow = Send(client, """{"command": "elements", "depth": 0}""").GetProperty("elements");
        Assert.Equal(root.GetProperty("id").GetInt64(), shallow.GetProperty("id").GetInt64());
        Assert.Equal(5, shallow.GetProperty("childCount").GetInt32());

        // An element named by its id takes a click, as one named by its label does.
        Send(client, $$"""{"command": "click", "element": {{ids[0]}}}""");
        Assert.Equal(1, _added);

        _count.Margin = new Thickness(1, 2, 3, 4);
        _count.Padding = new Thickness(5, 6, 7, 8);
        var details = Send(client, $$"""{"command": "element", "element": {{ids[1]}}}""");
        var text = Text(details);
        // Its box as numbers, and the rectangles the highlight draws.
        var box = details.GetProperty("element").GetProperty("box");
        Assert.Equal([1, 2, 3, 4], Numbers(box.GetProperty("margin")));
        Assert.Equal([5, 6, 7, 8], Numbers(box.GetProperty("padding")));
        Assert.Equal(0, box.GetProperty("border").GetDouble());
        var (x, y, w, h) = (_count.BoundsInWindow.X, _count.BoundsInWindow.Y, _count.BoundsInWindow.Width, _count.BoundsInWindow.Height);
        Assert.Equal([x - 1, y - 2, w + 4, h + 6], Numbers(box.GetProperty("outer")));
        Assert.Equal([x + 5, y + 6, w - 12, h - 14], Numbers(box.GetProperty("content")));
        Assert.StartsWith($"Label \"1 added\" #{ids[1]}\n", text, StringComparison.Ordinal);
        Assert.Contains("Label\n  Text: \"1 added\"\n", text, StringComparison.Ordinal);
        Assert.Contains("Layout\n  Bounds: (", text, StringComparison.Ordinal);
        Assert.Contains("  Width: auto\n", text, StringComparison.Ordinal);
        var properties = details.GetProperty("element").GetProperty("properties").EnumerateArray()
            .ToDictionary(p => p.GetProperty("group").GetString() + "." + p.GetProperty("name").GetString(), p => p.GetProperty("value").GetString());
        Assert.Equal("\"1 added\"", properties["Label.Text"]);
        Assert.Equal("yes", properties["State.Visible"]);
        Assert.Equal(root.GetProperty("id").GetInt64(), details.GetProperty("element").GetProperty("parent").GetInt64());

        // A binding is named for what it sets and says how often it ran and how much it reads.
        var slider = Send(client, $$"""{"command": "element", "element": {{ids[4]}}}""");
        // So are the reactions to what measuring and drawing it read.
        Assert.Contains("  Value: ran 3 times, reads 1 value\n", Text(slider), StringComparison.Ordinal);
        Assert.Contains("  Measuring: ran ", Text(slider), StringComparison.Ordinal);
        Assert.Contains("  Drawing: ran ", Text(slider), StringComparison.Ordinal);
        var binding = Assert.Single(slider.GetProperty("element").GetProperty("bindings").EnumerateArray(), b => b.GetProperty("sets").GetString() == "Value");
        Assert.Equal("Value", binding.GetProperty("sets").GetString());
        Assert.Equal(3, binding.GetProperty("runs").GetInt32());

        // The element at a point, as the pointer finds it.
        var bounds = children[1].GetProperty("bounds").EnumerateArray().Select(v => v.GetDouble()).ToList();
        var at = Send(client, $$"""{"command": "element", "x": {{bounds[0] + 2}}, "y": {{bounds[1] + 2}}}""");
        Assert.Equal(ids[1], at.GetProperty("element").GetProperty("id").GetInt64());

        // A password field's text, and where its caret is, are never read out.
        _password.Text = "secret";
        var password = Send(client, $$"""{"command": "element", "element": {{ids[3]}}}""");
        Assert.DoesNotContain("secret", password.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("Selection", Text(password), StringComparison.Ordinal);
        Assert.Contains("  Text: (a password, not shown)\n", Text(password), StringComparison.Ordinal);

        // What isn't shown takes no click; what is gone is named by nothing.
        _name.IsVisible = false;
        Assert.StartsWith("TextBox \"Name\" is not shown",
            Send(client, $$"""{"command": "click", "element": {{ids[2]}}}""").GetProperty("error").GetString(), StringComparison.Ordinal);
        ((StackPanel)_window.Content!).Remove(_count);
        _count.Dispose();
        Assert.StartsWith($"No element in an open window has id {ids[1]}: it is gone",
            Send(client, $$"""{"command": "element", "element": {{ids[1]}}}""").GetProperty("error").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public void A_subscribed_connection_gets_the_events_it_asked_for_between_its_replies_and_others_get_none()
    {
        using var server = AutomationServer.Start(_app, SocketPath);
        using var watching = Pump(AutomationClient.ConnectAsync(SocketPath, TimeSpan.FromSeconds(5), Cancel))!;
        using var other = Pump(AutomationClient.ConnectAsync(SocketPath, TimeSpan.FromSeconds(5), Cancel))!;
        Assert.Null(_app.Watcher);

        Assert.True(Pump(watching.SendAsync("""{"command": "subscribe", "events": "frames,tree,focus,windows"}""", Cancel)).Ok);
        Assert.NotNull(_app.Watcher);
        var windowId = JsonDocument.Parse(Pump(watching.SendAsync("""{"command": "windows"}""", Cancel)).Json)
            .RootElement.GetProperty("windows")[0].GetProperty("id").GetInt64();

        // Elements joining the window: a tree event, with the frame that shows them.
        ((StackPanel)_window.Content!).Add(new Label("New"));
        _platform.RenderFrames();
        var tree = NextEvent(watching, "tree");
        Assert.Equal(windowId, tree.GetProperty("windowId").GetInt64());
        // A label's text changing (a list's recycled row showing another item) changes what elements lists too.
        _count.Text = "Renamed";
        _platform.RenderFrames();
        Assert.Equal(windowId, NextEvent(watching, "tree").GetProperty("windowId").GetInt64());

        // The keyboard moving: a focus event naming the element.
        _name.Focus();
        _platform.RenderFrames();
        var focus = NextEvent(watching, "focus");
        Assert.Equal("Name", focus.GetProperty("name").GetString());
        Assert.Equal("TextBox", focus.GetProperty("type").GetString());

        // Frames come in batches, each frame with how long its parts took.
        var frames = NextEvent(watching, "frames").GetProperty("frames");
        var frame = frames[frames.GetArrayLength() - 1];
        Assert.Equal(windowId, frame.GetProperty("windowId").GetInt64());
        Assert.True(frame.GetProperty("total").GetDouble() >= frame.GetProperty("layout").GetDouble());
        Assert.Equal(4, frame.GetProperty("damage").GetArrayLength());

        // A window opening.
        var second = new Window { Title = "Second", Content = new Label("Two") };
        second.Open(_app);
        Assert.Equal("windows", NextEvent(watching, "windows").GetProperty("event").GetString());
        second.Close();

        // Replies still come in order between events, and a connection that didn't subscribe gets none.
        Assert.StartsWith("0: \"Main\"", Pump(watching.SendAsync("""{"command": "windows"}""", Cancel)).Text, StringComparison.Ordinal);
        Assert.StartsWith("0: \"Main\"", Pump(other.SendAsync("""{"command": "windows"}""", Cancel)).Text, StringComparison.Ordinal);
        using (var quiet = CancellationTokenSource.CreateLinkedTokenSource(Cancel))
        {
            quiet.CancelAfter(TimeSpan.FromMilliseconds(300));
            var none = other.ReadEventAsync(quiet.Token);
            Assert.ThrowsAny<OperationCanceledException>(() => Pump(none));
        }

        Assert.Equal("There is no event \"clicks\": frames, tree, focus, windows, reload, process, console, stopping, or all.",
            Pump(watching.SendAsync("""{"command": "subscribe", "events": ["clicks"]}""", Cancel)).Error);

        // Unsubscribed, or gone, the app isn't watched any more.
        Assert.True(Pump(watching.SendAsync("""{"command": "unsubscribe"}""", Cancel)).Ok);
        Assert.Null(_app.Watcher);
        Assert.True(Pump(watching.SendAsync("""{"command": "subscribe", "events": "all"}""", Cancel)).Ok);
        Assert.NotNull(_app.Watcher);
        watching.Dispose();
        _platform.RunUntil(() => _app.Watcher is null, TimeSpan.FromSeconds(10));
    }

    /// <summary>
    /// A reply goes out after the events queued before its command finished: a client hears what a command caused
    /// before the command's reply, and no event of a kind it unsubscribed from after the reply saying so. Read off the
    /// wire itself, lines in the order they came, by a client that stops reading while the app writes megabytes to its
    /// console: the server's sender is stuck mid-queue when the request to unsubscribe comes, as with a slow client.
    /// </summary>
    [Fact]
    public void A_reply_comes_after_the_events_queued_before_it_so_none_unsubscribed_from_follows_it()
    {
        using var server = AutomationServer.Start(_app, SocketPath);
        using var stream = PrivateChannel.TryConnect(SocketPath) ?? throw new InvalidOperationException("Nothing serves.");
        var lines = new System.Collections.Concurrent.BlockingCollection<(string Line, bool IsEvent)>();
        using var reading = new ManualResetEventSlim(true);
        var dispatcher = _platform.Dispatcher;
        _ = Task.Run(() =>
        {
            try
            {
                using var reader = new StreamReader(stream, new UTF8Encoding(false), leaveOpen: true);
                while (reading.Wait(Timeout.Infinite, Cancel) && reader.ReadLine() is { } line)
                {
                    lines.Add((line, JsonDocument.Parse(line).RootElement.TryGetProperty("event", out _)));
                    dispatcher.Post(static () => { });
                }
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException)
            {
                // The test closed the connection, or ended.
            }
        }, Cancel);
        void Send(string json)
        {
            stream.Write(Encoding.UTF8.GetBytes(json + "\n"));
            stream.Flush();
        }
        // Pumps the UI thread until a reply comes; the events that came first.
        List<string> Reply()
        {
            var before = new List<string>();
            var replied = false;
            _platform.RunUntil(() =>
            {
                while (!replied && lines.TryTake(out var next))
                {
                    if (next.IsEvent) before.Add(next.Line);
                    else replied = true;
                }
                return replied;
            }, TimeSpan.FromSeconds(20));
            return before;
        }

        Send("""{"command": "subscribe", "events": "console"}""");
        _ = Reply();
        reading.Reset();
        // More than any socket or pipe holds, while the client reads nothing: the sender blocks with events queued.
        var marker = Guid.NewGuid().ToString("N");
        var line = new string('x', ConsoleCapture.MaxLine - 40);
        // Told in batches a tenth of a second apart, so several are queued behind the one being written.
        for (var batch = 0; batch < 8; batch++)
        {
            for (var i = 0; i < 400; i++) Console.WriteLine($"{marker} {batch} {i} {line}");
            RunFor(TimeSpan.FromMilliseconds(150));
        }
        Send("""{"command": "unsubscribe"}""");
        // The request is read and runs on the UI thread meanwhile; its reply can't go out until the client reads.
        RunFor(TimeSpan.FromMilliseconds(300));
        reading.Set();
        var heard = Reply();
        Assert.Contains(heard, told => told.Contains(marker, StringComparison.Ordinal));
        Console.WriteLine($"{marker} after");
        var came = lines.TryTake(out var late, 300, Cancel);
        Assert.False(came, $"An event came after the reply unsubscribing: {late.Line?[..Math.Min(200, late.Line.Length)]}");
        stream.Dispose();
    }

    [Fact]
    public void A_hot_reload_is_an_event_saying_what_each_window_did_and_windows_counts_them()
    {
        using var server = AutomationServer.Start(_app, SocketPath);
        using var client = Pump(AutomationClient.ConnectAsync(SocketPath, TimeSpan.FromSeconds(5), Cancel))!;
        var windows = JsonDocument.Parse(Pump(client.SendAsync("""{"command": "windows"}""", Cancel)).Json).RootElement;
        Assert.Equal(0, windows.GetProperty("reloads").GetInt32());
        Assert.True(Pump(client.SendAsync("""{"command": "subscribe", "events": "reload"}""", Cancel)).Ok);

        _app.Reload([typeof(AutomationServerTests)]);

        var reload = NextEvent(client, "reload");
        Assert.Equal(1, reload.GetProperty("reloads").GetInt32());
        Assert.Equal(typeof(AutomationServerTests).FullName, reload.GetProperty("types")[0].GetString());
        // This window's content was set by hand, not built by a block: it stays as it is.
        var window = reload.GetProperty("windows")[0];
        Assert.False(window.GetProperty("rebuilt").GetBoolean());
        var after = Pump(client.SendAsync("""{"command": "windows"}""", Cancel));
        Assert.Equal(1, JsonDocument.Parse(after.Json).RootElement.GetProperty("reloads").GetInt32());
        Assert.Contains("Hot reloads so far: 1.", after.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_highlight_shows_over_the_window_but_not_in_screenshots_unless_asked_and_goes_with_its_connection()
    {
        using var server = AutomationServer.Start(_app, SocketPath);
        var client = Pump(AutomationClient.ConnectAsync(SocketPath, TimeSpan.FromSeconds(5), Cancel))!;
        var plain = Path.Combine(_folder, "plain.png");
        var bare = Path.Combine(_folder, "bare.png");
        var drawn = Path.Combine(_folder, "drawn.png");
        Assert.True(Pump(client.SendAsync($$"""{"command": "screenshot", "path": "{{Escaped(plain)}}"}""", Cancel)).Ok);

        var highlighted = Pump(client.SendAsync("""{"command": "highlight", "label": "Name"}""", Cancel));
        Assert.True(highlighted.Ok, highlighted.Error);
        Assert.StartsWith("Highlighted TextBox \"Name\"", highlighted.Text, StringComparison.Ordinal);
        Assert.Same(_name, _window.Overlay?.Highlighted);
        Assert.True(Pump(client.SendAsync($$"""{"command": "screenshot", "path": "{{Escaped(bare)}}"}""", Cancel)).Ok);
        Assert.True(Pump(client.SendAsync($$"""{"command": "screenshot", "path": "{{Escaped(drawn)}}", "overlay": true}""", Cancel)).Ok);
        Assert.Equal(File.ReadAllBytes(plain), File.ReadAllBytes(bare));
        Assert.NotEqual(File.ReadAllBytes(plain), File.ReadAllBytes(drawn));
        Assert.Equal("Say whether to flash what each frame redraws: \"on\", true or false.",
            Pump(client.SendAsync("""{"command": "flash"}""", Cancel)).Error);
        Assert.True(Pump(client.SendAsync("""{"command": "flash", "on": true}""", Cancel)).Ok);
        Assert.True(_window.Overlay?.FlashesDamage);

        // The connection ends: what it drew goes.
        client.Dispose();
        _platform.RunUntil(() => _window.Overlay is null);
    }

    [Fact]
    public void A_pick_sends_the_element_clicked_as_an_event_while_the_connection_keeps_serving_and_the_app_never_sees_the_click()
    {
        using var server = AutomationServer.Start(_app, SocketPath);
        using var client = Pump(AutomationClient.ConnectAsync(SocketPath, TimeSpan.FromSeconds(5), Cancel))!;
        var view = _platform.Views[^1];
        var add = _window.Content!.GetChild(0);
        var point = add.BoundsInWindow.Center;
        Assert.True(Pump(client.SendAsync("""{"command": "flash", "on": true}""", Cancel)).Ok);

        var started = Pump(client.SendAsync("""{"command": "pick"}""", Cancel));
        Assert.True(started.Ok, started.Error);
        var first = JsonDocument.Parse(started.Json).RootElement.GetProperty("pick").GetInt32();
        Assert.True(_window.Overlay?.IsPicking);
        // The connection still answers while the user picks.
        Assert.StartsWith("0: \"Main\"", Pump(client.SendAsync("""{"command": "windows"}""", Cancel)).Text, StringComparison.Ordinal);
        Click(view, point);
        var picked = NextEvent(client, "pick");

        Assert.Equal(first, picked.GetProperty("pick").GetInt32());
        var id = picked.GetProperty("element").GetInt64();
        Assert.True(picked.GetProperty("type").GetString() is "Button" or "Label", picked.ToString());
        Assert.True(Pump(client.SendAsync($$"""{"command": "element", "element": {{id}}}""", Cancel)).Ok);
        Assert.Equal("0 added", _count.Text);
        // Picking ended; what else this connection drew stays.
        Assert.Equal((false, true), (_window.Overlay!.IsPicking, _window.Overlay.FlashesDamage));

        // Cancelled: an event with no element, and flashing still on. Started again at once, the cancel's event (which
        // may come after the next pick's reply) has the number of the pick it ended.
        Assert.True(Pump(client.SendAsync("""{"command": "pick"}""", Cancel)).Ok);
        Assert.Equal("Picking ended.", Pump(client.SendAsync("""{"command": "pick", "cancel": true}""", Cancel)).Text);
        var again = Pump(client.SendAsync("""{"command": "pick"}""", Cancel));
        var ended = NextEvent(client, "pick");
        Assert.Equal(JsonValueKind.Null, ended.GetProperty("element").ValueKind);
        Assert.Equal(first + 1, ended.GetProperty("pick").GetInt32());
        Assert.Equal(first + 2, JsonDocument.Parse(again.Json).RootElement.GetProperty("pick").GetInt32());
        Assert.Equal("Picking ended.", Pump(client.SendAsync("""{"command": "pick", "cancel": true}""", Cancel)).Text);
        Assert.Equal(first + 2, NextEvent(client, "pick").GetProperty("pick").GetInt32());
        Assert.True(_window.Overlay?.FlashesDamage);

        // A client gone mid-pick takes its overlay with it.
        var other = Pump(AutomationClient.ConnectAsync(SocketPath, TimeSpan.FromSeconds(5), Cancel))!;
        Assert.True(Pump(other.SendAsync("""{"command": "pick"}""", Cancel)).Ok);
        Assert.True(_window.Overlay?.IsPicking);
        other.Dispose();
        _platform.RunUntil(() => _window.Overlay is null, TimeSpan.FromSeconds(10));

        void Click(HeadlessView on, Point at)
        {
            on.SendPointer(new PointerEvent(PointerEventKind.Move, PointerType.Mouse, 1, at, PointerButtons.None, PointerButtons.None, KeyModifiers.None, 0, _platform.Time, 0));
            on.SendPointer(new PointerEvent(PointerEventKind.Down, PointerType.Mouse, 1, at, PointerButtons.Primary, PointerButtons.Primary, KeyModifiers.None, 0.5f, _platform.Time, 1));
            on.SendPointer(new PointerEvent(PointerEventKind.Up, PointerType.Mouse, 1, at, PointerButtons.None, PointerButtons.Primary, KeyModifiers.None, 0.5f, _platform.Time, 1));
        }
    }

    [Fact]
    public void Overlapping_requests_each_get_their_own_reply_and_one_whose_caller_stopped_waiting_answers_no_one()
    {
        using var server = AutomationServer.Start(_app, SocketPath);
        using var client = Pump(AutomationClient.ConnectAsync(SocketPath, TimeSpan.FromSeconds(5), Cancel))!;

        // Sent together from different callers: each reply goes to its own request.
        var tree = client.SendAsync("""{"command": "find", "label": "Name"}""", Cancel);
        var windows = client.SendAsync("""{"command": "windows"}""", Cancel);
        var volume = client.SendAsync("""{"command": "find", "label": "Volume"}""", Cancel);
        Assert.Contains("\"Name\"", Pump(tree).Text, StringComparison.Ordinal);
        Assert.StartsWith("0: \"Main\"", Pump(windows).Text, StringComparison.Ordinal);
        Assert.Contains("\"Volume\"", Pump(volume).Text, StringComparison.Ordinal);

        // One given up on before its reply came: the next request doesn't take that reply for its own.
        using (var impatient = CancellationTokenSource.CreateLinkedTokenSource(Cancel))
        {
            var waiting = client.SendAsync("""{"command": "wait", "label": "Nowhere", "timeout": 0.3}""", impatient.Token);
            impatient.Cancel();
            Assert.ThrowsAny<OperationCanceledException>(() => Pump(waiting));
        }
        Assert.StartsWith("0: \"Main\"", Pump(client.SendAsync("""{"command": "windows"}""", Cancel)).Text, StringComparison.Ordinal);
        // A request with its own id keeps it.
        Assert.Contains("\"id\":\"mine\"", Pump(client.SendAsync("""{"id": "mine", "command": "windows"}""", Cancel)).Json, StringComparison.Ordinal);
    }

    [Fact]
    public void The_process_is_sampled_once_a_second_off_the_UI_thread_with_each_windows_frames()
    {
        using var server = AutomationServer.Start(_app, SocketPath);
        using var client = Pump(AutomationClient.ConnectAsync(SocketPath, TimeSpan.FromSeconds(5), Cancel))!;
        Assert.True(Pump(client.SendAsync("""{"command": "subscribe", "events": "process"}""", Cancel)).Ok);

        var first = NextEvent(client, "process");
        Assert.InRange(first.GetProperty("interval").GetDouble(), 500, 5000);
        Assert.True(first.GetProperty("cpu").GetDouble() >= 0);
        Assert.Equal(Environment.ProcessorCount, first.GetProperty("cores").GetInt32());
        Assert.True(first.GetProperty("resident").GetInt64() > 0);
        Assert.True(first.GetProperty("heap").GetInt64() > 0);
        Assert.True(first.GetProperty("committed").GetInt64() > 0);
        Assert.True(first.GetProperty("allocated").GetInt64() >= 0);
        Assert.Equal(3, first.GetProperty("collections").GetArrayLength());
        Assert.True(first.GetProperty("threads").GetInt32() > 0);
        Assert.True(first.GetProperty("uiWait").GetDouble() >= 0);
        var window = Assert.Single(first.GetProperty("windows").EnumerateArray());
        Assert.Equal("Software", window.GetProperty("renderer").GetString());

        // Frames the window draws between two samples are counted in the second.
        var before = _window.View!.Statistics.Produced;
        _count.Text = "changed";
        _platform.RenderFrames();
        Assert.True(_window.View.Statistics.Produced > before);
        // A sample taken before them may be on its way already (the sampler runs on its own thread, once a second): the
        // next ones count them, so one of the next two does.
        var counted = false;
        for (var i = 0; i < 2 && !counted; i++)
        {
            var next = NextEvent(client, "process");
            counted = Assert.Single(next.GetProperty("windows").EnumerateArray()).GetProperty("frames").GetInt64() >= 1;
        }
        Assert.True(counted, "the frames drawn were counted in a sample after them");

        // Allocating shows in the next sample.
        var kept = new byte[4 << 20];
        GC.KeepAlive(kept);
        Assert.True(NextEvent(client, "process").GetProperty("allocated").GetInt64() >= 4 << 20);
    }

    [Fact]
    public void What_sampling_allocates_is_left_out_of_what_the_app_allocated()
    {
        // The process's total moves with every test running beside this one: this thread's count stands for it, and
        // the samples are taken on this thread.
        // Between samples the test allocates nothing but the array on purpose: its lines are read afterwards. The
        // thread's count now and then grows by a few kilobytes while nothing is allocated (see Allocations.Measure),
        // so each sample is the fewest of a few runs, as Allocations.Measure takes.
        (long, IPlatformView)[] views = [(1, _window.View!)];
        var samples = new long[] { long.MaxValue, long.MaxValue, long.MaxValue, long.MaxValue };
        for (var attempt = 0; attempt < 4; attempt++)
        {
            var lines = new byte[samples.Length][];
            using (var sampler = new ProcessSampler(_platform.Dispatcher, GC.GetAllocatedBytesForCurrentThread))
            {
                for (var i = 0; i < lines.Length; i++)
                {
                    if (i == 2) GC.KeepAlive(new byte[100_000]);
                    lines[i] = sampler.Sample(views)!;
                }
            }
            for (var i = 0; i < lines.Length; i++)
            {
                samples[i] = Math.Min(samples[i], JsonDocument.Parse(lines[i]).RootElement.GetProperty("allocated").GetInt64());
            }
        }
        // Each sample's own allocation (its JSON, its reading of the threads) isn't counted; what the app did is.
        Assert.Equal(0, samples[0]);
        Assert.Equal(0, samples[1]);
        Assert.InRange(samples[2], 100_000, 100_200);
        Assert.Equal(0, samples[3]);
    }

    [Fact]
    public void A_stuck_UI_thread_shows_as_a_growing_wait_while_the_samples_keep_coming()
    {
        using var server = AutomationServer.Start(_app, SocketPath);
        using var client = Pump(AutomationClient.ConnectAsync(SocketPath, TimeSpan.FromSeconds(5), Cancel))!;
        Assert.True(Pump(client.SendAsync("""{"command": "subscribe", "events": "process"}""", Cancel)).Ok);
        _ = NextEvent(client, "process");

        // The test's thread is the app's UI thread: not pumping it is the UI thread being stuck. Samples keep coming,
        // each saying the probe has waited longer (however the timer's ticks fall on a busy machine).
        var samples = new List<double>();
        var reading = Task.Run(async () =>
        {
            while (samples.Count < 2 || samples[^1] < 1000)
            {
                var received = await client.ReadEventAsync(Cancel) ?? throw new InvalidOperationException("The connection closed.");
                if (received.Name == "process") samples.Add(JsonDocument.Parse(received.Json).RootElement.GetProperty("uiWait").GetDouble());
            }
        }, Cancel);
        // Waited for on this thread, which stays the UI thread and stays stuck meanwhile.
        Assert.True(SpinWait.SpinUntil(() => reading.IsCompleted, TimeSpan.FromSeconds(30)), "The samples stopped while the UI thread was stuck.");
        if (reading.Exception is { } failed) throw failed;
        Assert.True(samples[^1] > samples[0], $"The waits told didn't grow while the UI thread was stuck: {string.Join(", ", samples)}.");

        // Pumped again, the probes run, and a short stall between two samples still shows in the next.
        _ = NextEvent(client, "process");
        Assert.InRange(NextEvent(client, "process").GetProperty("uiWait").GetDouble(), 0, 500);
        // The stall starts as a probe is posted (the UI thread's queue has work), so the probe waits all of it, however
        // late the timer's ticks fall on a busy machine (from a stall of a set length starting anywhere, a tick 250 ms
        // late posted the probe near its end, which waited 50 ms).
        Assert.True(SpinWait.SpinUntil(() => _app.Dispatcher.HasPending, TimeSpan.FromSeconds(10)), "No probe was posted to the UI thread.");
        var stall = Stopwatch.StartNew();
        while (stall.ElapsedMilliseconds < 300) Thread.SpinWait(1000);
        // The probe ran at the stall's end, having waited all of it, and its wait is in the first sample taken after
        // that. A sample taken during the stall (one may also have been on its way already) tells only the part waited
        // so far; so one of the next three tells it whole.
        var after = new[] { NextEvent(client, "process"), NextEvent(client, "process"), NextEvent(client, "process") }
            .Select(sample => sample.GetProperty("uiWait").GetDouble()).ToList();
        Assert.InRange(after.Max(), 290, 2000);
    }

    [Fact]
    public void What_the_app_writes_to_its_console_comes_as_lines_after_the_ones_written_before_subscribing()
    {
        using var server = AutomationServer.Start(_app, SocketPath);
        using var client = Pump(AutomationClient.ConnectAsync(SocketPath, TimeSpan.FromSeconds(5), Cancel))!;
        var marker = Guid.NewGuid().ToString("N");
        Console.WriteLine($"before {marker}");
        Assert.True(Pump(client.SendAsync("""{"command": "subscribe", "events": "console"}""", Cancel)).Ok);

        var backlog = NextEvent(client, "console");
        Assert.True(backlog.GetProperty("backlog").GetBoolean());
        var before = Assert.Single(backlog.GetProperty("lines").EnumerateArray(), l => l.GetProperty("text").GetString() == $"before {marker}");
        Assert.Equal("out", before.GetProperty("stream").GetString());
        Assert.InRange(DateTimeOffset.FromUnixTimeMilliseconds(before.GetProperty("time").GetInt64()), DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow);

        // Lines as they are written, split at their breaks; the error stream says so; a long one is cut.
        Console.Error.Write($"error {marker}\r\nsecond ");
        Console.Error.WriteLine("half");
        Console.WriteLine(new string('x', ConsoleCapture.MaxLine + 10) + marker);
        var lines = new List<JsonElement>();
        while (!lines.Any(l => l.GetProperty("text").GetString()!.StartsWith("xxx", StringComparison.Ordinal)))
        {
            var batch = NextEvent(client, "console");
            Assert.False(batch.TryGetProperty("backlog", out _));
            lines.AddRange(batch.GetProperty("lines").EnumerateArray());
        }
        var error = Assert.Single(lines, l => l.GetProperty("text").GetString() == $"error {marker}");
        Assert.Equal("error", error.GetProperty("stream").GetString());
        Assert.Contains(lines, l => l.GetProperty("text").GetString() == "second half");
        var cut = lines.Single(l => l.GetProperty("text").GetString()!.StartsWith("xxx", StringComparison.Ordinal)).GetProperty("text").GetString()!;
        Assert.Equal(new string('x', ConsoleCapture.MaxLine) + " […]", cut);

        // Text with no line break is told as it is once it has waited a while for one.
        Console.Write($"waiting {marker}");
        JsonElement partial;
        do partial = NextEvent(client, "console").GetProperty("lines").EnumerateArray().FirstOrDefault(l => l.GetProperty("text").GetString() == $"waiting {marker}");
        while (partial.ValueKind == JsonValueKind.Undefined);
        Assert.True(partial.GetProperty("partial").GetBoolean());
    }

    [Fact]
    public void A_failure_goes_to_the_console_at_once_and_what_was_written_last_reaches_the_client_before_the_server_stops()
    {
        var server = AutomationServer.Start(_app, SocketPath);
        using var client = Pump(AutomationClient.ConnectAsync(SocketPath, TimeSpan.FromSeconds(5), Cancel))!;
        // Another connection, subscribed to nothing: the server doesn't wait on it to stop.
        using var idle = Pump(AutomationClient.ConnectAsync(SocketPath, TimeSpan.FromSeconds(5), Cancel))!;
        Assert.True(Pump(client.SendAsync("""{"command": "subscribe", "events": "console"}""", Cancel)).Ok);
        _ = NextEvent(client, "console");
        var marker = Guid.NewGuid().ToString("N");

        // As the platform tells the app it failed, after its loop stopped.
        ((IApplication)_app).OnUnhandledException(new InvalidOperationException($"boom {marker}"));
        var failed = NextEvent(client, "console").GetProperty("lines");
        Assert.Equal($"The app failed: System.InvalidOperationException: boom {marker}", failed[0].GetProperty("text").GetString());
        Assert.Equal("error", failed[0].GetProperty("stream").GetString());

        // Written just before the server stops: sent before the connection closes, not lost with the batch.
        Console.WriteLine($"last {marker}");
        var stopping = Stopwatch.StartNew();
        server.Dispose();
        Assert.True(stopping.Elapsed < TimeSpan.FromSeconds(1), $"Stopping took {stopping.Elapsed}.");
        var texts = new List<string>();
        while (Pump(client.ReadEventAsync(Cancel)) is { } received)
        {
            if (received.Name != "console") continue;
            foreach (var line in JsonDocument.Parse(received.Json).RootElement.GetProperty("lines").EnumerateArray()) texts.Add(line.GetProperty("text").GetString()!);
        }
        Assert.Contains($"last {marker}", texts);
    }

    /// <summary>
    /// The last event a subscribed connection gets says the server stops and whether the app failed: after the
    /// failure's console lines, so a client staying to show them has them. Connections that didn't ask aren't told.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Stopping_is_the_last_event_and_says_whether_the_app_failed(bool fail)
    {
        var server = AutomationServer.Start(_app, SocketPath);
        using var client = Pump(AutomationClient.ConnectAsync(SocketPath, TimeSpan.FromSeconds(5), Cancel))!;
        using var other = Pump(AutomationClient.ConnectAsync(SocketPath, TimeSpan.FromSeconds(5), Cancel))!;
        Assert.True(Pump(client.SendAsync("""{"command": "subscribe", "events": "console,stopping"}""", Cancel)).Ok);
        Assert.True(Pump(other.SendAsync("""{"command": "subscribe", "events": "windows"}""", Cancel)).Ok);
        _ = NextEvent(client, "console");

        if (fail) ((IApplication)_app).OnUnhandledException(new InvalidOperationException("boom"));
        server.Dispose();

        var events = new List<(string Name, JsonElement Json)>();
        while (Pump(client.ReadEventAsync(Cancel)) is { } received) events.Add((received.Name, JsonDocument.Parse(received.Json).RootElement.Clone()));
        var (name, json) = events[^1];
        Assert.Equal("stopping", name);
        Assert.Equal(fail, json.GetProperty("failed").GetBoolean());
        Assert.Single(events, e => e.Name == "stopping");
        if (fail)
        {
            // The console is the process's: lines other tests write as this one runs may come in the same batch, before the failure's.
            var failure = events.FindIndex(e => e.Name == "console" && e.Json.GetProperty("lines").EnumerateArray()
                .Any(line => line.GetProperty("text").GetString()!.StartsWith("The app failed", StringComparison.Ordinal)));
            Assert.InRange(failure, 0, events.Count - 2);
        }
        while (Pump(other.ReadEventAsync(Cancel)) is { } received) Assert.NotEqual("stopping", received.Name);
    }

    [Fact]
    public void The_console_still_writes_where_it_did_and_a_listener_gone_hears_nothing_more()
    {
        var heard = new List<string>();
        var original = new StringWriter();
        var was = Console.Out;
        Console.SetOut(original);
        try
        {
            var listening = ConsoleCapture.Listen(line =>
            {
                lock (heard) heard.Add(line.Text);
            });
            var marker = Guid.NewGuid().ToString("N");
            Console.WriteLine($"one {marker}");
            listening.Dispose();
            Console.WriteLine($"two {marker}");
            Assert.Contains($"one {marker}", original.ToString(), StringComparison.Ordinal);
            Assert.Contains($"two {marker}", original.ToString(), StringComparison.Ordinal);
            lock (heard)
            {
                Assert.Contains($"one {marker}", heard);
                Assert.DoesNotContain($"two {marker}", heard);
            }
        }
        finally
        {
            Console.SetOut(was);
        }
    }

    [Fact]
    public async Task A_connection_that_doesnt_keep_up_loses_its_oldest_events_and_is_told_how_many()
    {
        var connection = new AutomationConnection();
        for (var i = 0; i < 300; i++) connection.Post(AutomationEvents.Line("tree", json => json.WriteNumber("n", i)));
        // A reply waits for the events queued before it: the lost ones count as gone.
        var caughtUp = connection.CaughtUpAsync();
        var (first, firstIsEvent) = await connection.NextAsync(Cancel);
        Assert.Equal("{\"event\":\"dropped\",\"count\":44}\n", Encoding.UTF8.GetString(first));
        Assert.False(firstIsEvent);
        var (next, nextIsEvent) = await connection.NextAsync(Cancel);
        Assert.Equal("{\"event\":\"tree\",\"n\":44}\n", Encoding.UTF8.GetString(next));
        Assert.True(nextIsEvent);
        connection.Written();
        for (var i = 45; i < 300; i++)
        {
            Assert.False(caughtUp.IsCompleted);
            _ = await connection.NextAsync(Cancel);
            connection.Written();
        }
        Assert.True(caughtUp.IsCompleted);
        Assert.True(connection.CaughtUpAsync().IsCompleted);
    }

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    /// <summary>Runs the app's UI thread as a real event loop does for <paramref name="time"/> (with the clock moving).</summary>
    private void RunFor(TimeSpan time)
    {
        var running = Stopwatch.StartNew();
        _platform.RunInRealTime(() => running.Elapsed >= time, time + TimeSpan.FromMilliseconds(100));
    }

    /// <summary>
    /// Waits for <paramref name="task"/>, running the app's UI thread meanwhile (where the server's commands run). The
    /// task finishes on another thread, so finishing posts an empty callback: that is what wakes the waiting loop.
    /// </summary>
    private T Pump<T>(Task<T> task)
    {
        var dispatcher = _platform.Dispatcher;
        _ = task.ContinueWith(_ => dispatcher.Post(static () => { }), CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        _platform.RunUntil(task, TimeSpan.FromSeconds(20));
        return task.GetAwaiter().GetResult();
    }

    /// <summary>The next event named <paramref name="name"/> on <paramref name="client"/>, skipping others.</summary>
    private JsonElement NextEvent(AutomationClient client, string name)
    {
        while (true)
        {
            var received = Pump(client.ReadEventAsync(Cancel))
                ?? throw new InvalidOperationException("The connection closed.");
            if (received.Name == name) return JsonDocument.Parse(received.Json).RootElement.Clone();
        }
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

        // Setting a value: a slider's number (as a number, or a string), a field's text (a number as written).
        Assert.StartsWith("Did SetValue on Slider \"Volume\"", Text(Send(client, """{"command": "perform", "label": "Volume", "action": "SetValue", "to": 7.4}""")), StringComparison.Ordinal);
        Assert.Equal(7, _volume.Value);
        Send(client, """{"command": "perform", "label": "Volume", "action": "SetValue", "to": "4"}""");
        Assert.Equal(4, _volume.Value);
        Send(client, """{"command": "perform", "label": "Name", "action": "SetValue", "to": 1815}""");
        Assert.Equal("1815", _name.Text);
        Send(client, """{"command": "perform", "label": "Name", "action": "SetValue", "to": "Ada"}""");
        Assert.Equal("Ada", _name.Text);
        Assert.StartsWith("Say what to set it to", Send(client, """{"command": "perform", "label": "Name", "action": "SetValue"}""").GetProperty("error").GetString(), StringComparison.Ordinal);
        Assert.StartsWith("\"to\" goes with SetValue only", Send(client, """{"command": "perform", "label": "Volume", "action": "Increment", "to": 2}""").GetProperty("error").GetString(), StringComparison.Ordinal);
        Assert.EndsWith("is set to a number: \"to\" is \"loud\".", Send(client, """{"command": "perform", "label": "Volume", "action": "SetValue", "to": "loud"}""").GetProperty("error").GetString(), StringComparison.Ordinal);
        Assert.Equal(4, _volume.Value);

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
        var shot = Send(client, $$"""{"command": "screenshot", "path": "{{Escaped(image)}}"}""");
        Assert.Equal((300, 240), (shot.GetProperty("width").GetInt32(), shot.GetProperty("height").GetInt32()));
        var (width, height, _) = Cis.Testing.Png.Decode(File.ReadAllBytes(image));
        Assert.Equal((300, 240), (width, height));

        Assert.Equal("The window's content is 400×300.", Text(Send(client, """{"command": "resize", "width": 400, "height": 300}""")));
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

    /// <summary>
    /// An animation moving to a target ends by itself, so settling waits for it to arrive rather than calling the
    /// window settled with something animating (as it does for a clock, which runs for good), also beside a clock.
    /// </summary>
    [Fact]
    public void Settling_waits_for_an_animation_to_arrive()
    {
        using var server = AutomationServer.Start(_app, SocketPath);
        using var client = Connect();
        using var animation = new Animation<float>(_window, 1, TimeSpan.FromSeconds(0.25), Easing.Linear, static (a, b, t) => Interpolate.Number(a, b, t), "a fade");
        var box = new TestBox(10, 10).With(() => animation.Value.Value, static (b, v) => b.Opacity = v);
        ((StackPanel)_window.Content!).Add(box);
        animation.Target = 0;

        var settle = Send(client, """{"command": "settle", "timeout": 5}""", realTime: true);
        Assert.True(settle.GetProperty("settled").GetBoolean());
        Assert.Equal("Settled.", Text(settle));
        Assert.False(animation.IsMoving);
        Assert.Equal(0, box.Opacity);

        var clock = new Clock();
        ((StackPanel)_window.Content!).Add(clock);
        animation.Target = 1;
        settle = Send(client, """{"command": "settle", "timeout": 5}""", realTime: true);
        Assert.True(settle.GetProperty("settled").GetBoolean());
        Assert.Equal("Settled; something animates.", Text(settle));
        Assert.False(animation.IsMoving);
        Assert.Equal(1, box.Opacity);
    }

    [Fact]
    public void The_channel_is_the_users_alone_and_goes_away_with_the_server()
    {
        var open = Directory.CreateTempSubdirectory("cis-automation-open-").FullName;
        try
        {
            OpenToOthers(open);
            var refused = Assert.Throws<InvalidOperationException>(() => AutomationServer.Start(_app, Path.Combine(open, "s")));
            Assert.Contains("is open to", refused.Message, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(open, recursive: true);
        }
        Assert.Throws<ArgumentException>(() => AutomationServer.Start(_app, "relative/s"));

        var server = AutomationServer.Start(_app, SocketPath);
        if (OperatingSystem.IsWindows()) AssertPipeIsTheUsersAlone(SocketPath);
        else Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(SocketPath));
        Assert.True(File.Exists(SocketPath));
        Assert.Throws<InvalidOperationException>(() => AutomationServer.Start(_app, SocketPath));
        server.Dispose();
        Assert.False(File.Exists(SocketPath));
        Assert.False(PrivateChannel.IsServed(SocketPath));

        // What an earlier run left behind, that nothing serves on, is taken over.
        File.WriteAllText(SocketPath, "");
        AutomationServer.Start(_app, SocketPath).Dispose();

        // On Windows, where pipes share one namespace with every user, the pipe's name can't be worked out from the
        // path, so no other user can make it first: each run serves on a new random one.
        if (OperatingSystem.IsWindows())
        {
            string? Served()
            {
                using var run = AutomationServer.Start(_app, SocketPath);
                return PrivateChannel.ReadPipeName(SocketPath);
            }
            var (one, two) = (Served(), Served());
            Assert.NotNull(one);
            Assert.NotNull(two);
            Assert.NotEqual(one, two);
        }
    }

    /// <summary>
    /// A client run as an administrator reaches an app of the same user that isn't: its pipe is owned by the user, not
    /// by the Administrators group that owns what this process makes. (Not run as one, the two owners are the same.)
    /// </summary>
    [Fact(Skip = "Only Windows serves through a pipe, whose owner a client checks.", SkipUnless = nameof(IsWindows))]
    public void A_client_run_as_an_administrator_reaches_the_users_app_that_isnt()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
        var security = new PipeSecurity();
        security.SetOwner(identity.User!);
        security.AddAccessRule(new PipeAccessRule(identity.User!, PipeAccessRights.FullControl, System.Security.AccessControl.AccessControlType.Allow));
        var name = PrivateChannel.NewPipeName();
        using var app = NamedPipeServerStreamAcl.Create(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 0, security);
        File.WriteAllText(SocketPath, name);
        using var channel = PrivateChannel.TryConnect(SocketPath);
        Assert.NotNull(channel);
    }

    public static bool IsWindows => OperatingSystem.IsWindows();

    /// <summary>Lets other users into <paramref name="folder"/>: group read and enter on Unix, everyone on Windows.</summary>
    internal static void OpenToOthers(string folder)
    {
        if (OperatingSystem.IsWindows())
        {
            var info = new DirectoryInfo(folder);
            var security = info.GetAccessControl();
            security.AddAccessRule(new System.Security.AccessControl.FileSystemAccessRule(
                new System.Security.Principal.SecurityIdentifier(System.Security.Principal.WellKnownSidType.WorldSid, null),
                System.Security.AccessControl.FileSystemRights.ReadAndExecute, System.Security.AccessControl.AccessControlType.Allow));
            info.SetAccessControl(security);
        }
        else
        {
            File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute);
        }
    }

    /// <summary>
    /// The pipe served for <paramref name="path"/> lets in the user alone: its access list holds only the user (or, run
    /// as an administrator, the token's default owner, the Administrators group, which Windows makes the owner).
    /// </summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static void AssertPipeIsTheUsersAlone(string path)
    {
        using var pipe = new NamedPipeClientStream(".", PrivateChannel.ReadPipeName(path)!, PipeDirection.InOut,
            PipeOptions.CurrentUserOnly);
        pipe.Connect(1000);
        var security = pipe.GetAccessControl();
        using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
        var rules = security.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(System.Security.Principal.SecurityIdentifier))
            .Cast<PipeAccessRule>()
            .Where(rule => rule.AccessControlType == System.Security.AccessControl.AccessControlType.Allow)
            .ToList();
        Assert.NotEmpty(rules);
        Assert.All(rules, rule => Assert.True(rule.IdentityReference == identity.User || rule.IdentityReference == identity.Owner,
            $"The pipe lets in {rule.IdentityReference} (the user is {identity.User}, the token's owner {identity.Owner})."));
    }

    [Fact]
    public void An_argument_a_command_doesnt_take_is_refused_with_what_it_takes()
    {
        using var server = AutomationServer.Start(_app, SocketPath);
        using var client = Connect();

        // A misspelled or misplaced argument used to be dropped without a word, and the command did something else.
        var focus = Send(client, """{"command": "focus", "label": "Name", "lable": "Name"}""");
        Assert.StartsWith("\"focus\" doesn't take \"lable\". It takes ", focus.GetProperty("error").GetString(), StringComparison.Ordinal);
        Assert.Contains("label", focus.GetProperty("error").GetString(), StringComparison.Ordinal);
        Assert.Null(_window.FocusedElement);

        var windows = Send(client, """{"command": "windows", "label": "Add"}""");
        Assert.StartsWith("\"windows\" doesn't take \"label\".", windows.GetProperty("error").GetString(), StringComparison.Ordinal);

        // What every command takes is never refused.
        Assert.StartsWith("0: \"Main\"", Text(Send(client, """{"command": "windows", "id": 7, "window": "Main", "settle": 0}""")), StringComparison.Ordinal);
    }

    [Fact]
    public void Focus_with_a_target_focuses_it_as_the_keyboard_does()
    {
        using var server = AutomationServer.Start(_app, SocketPath);
        using var client = Connect();

        var focused = Text(Send(client, """{"command": "focus", "label": "Name"}"""));
        Assert.StartsWith("Focused TextBox", focused, StringComparison.Ordinal);
        Assert.Same(_name, _window.FocusedElement);
        Assert.True(_name.IsFocusVisible, "Focus given by automation shows, as focus moved with the keyboard does.");

        // A label read on something that can't take focus focuses what around it can; nothing able to is refused.
        var label = Send(client, """{"command": "focus", "label": "0 added"}""");
        Assert.StartsWith("Neither Label", label.GetProperty("error").GetString(), StringComparison.Ordinal);
        Assert.Same(_name, _window.FocusedElement);

        // Without a target it only takes the keyboard, as before.
        Assert.StartsWith("The window has the keyboard", Text(Send(client, """{"command": "focus"}""")), StringComparison.Ordinal);
    }

    [Fact]
    public void Find_by_role_lists_every_match_and_a_miss_says_what_is_close()
    {
        using var server = AutomationServer.Start(_app, SocketPath);
        using var client = Connect();

        var fields = Send(client, """{"command": "find", "role": "TextField"}""");
        Assert.Equal(2, fields.GetProperty("count").GetInt32());
        var lines = Text(fields).Split('\n');
        Assert.Equal(2, lines.Length);
        Assert.StartsWith("TextField \"Name\" (", lines[0], StringComparison.Ordinal);
        Assert.StartsWith("TextField \"Password\" [protected] (", lines[1], StringComparison.Ordinal);

        var wrongCase = Send(client, """{"command": "find", "label": "name"}""").GetProperty("error").GetString()!;
        Assert.StartsWith("Nothing in the window is read as \"name\".\nClose to it:\n  TextField \"Name\"", wrongCase, StringComparison.Ordinal);
        Assert.Contains(": the label but for case\n", wrongCase, StringComparison.Ordinal);

        var wrongRole = Send(client, """{"command": "click", "label": "Add", "role": "CheckBox"}""").GetProperty("error").GetString()!;
        Assert.Contains("Button \"Add\"", wrongRole, StringComparison.Ordinal);
        Assert.Contains(": role Button, not CheckBox\n", wrongRole, StringComparison.Ordinal);

        var part = Send(client, """{"command": "find", "label": "Volume level"}""").GetProperty("error").GetString()!;
        Assert.Contains(": its label is part of it\n", part, StringComparison.Ordinal);

        Assert.StartsWith("Say what to find: a \"label\", a \"role\", or both.", Send(client, """{"command": "find"}""").GetProperty("error").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Reveal_scrolls_what_is_out_of_sight_into_view_before_acting_on_it()
    {
        var far = new Button("Far");
        var pressed = 0;
        far.Click += () => pressed++;
        var rows = new StackPanel();
        for (var i = 0; i < 30; i++) rows.Add(new Label($"Row {i}"));
        rows.Add(far);
        var scroller = new ScrollView { Content = rows };
        _window.Content = scroller;
        _platform.RenderFrames();
        using var server = AutomationServer.Start(_app, SocketPath);
        using var client = Connect();

        var refused = Send(client, """{"command": "click", "label": "Far"}""").GetProperty("error").GetString()!;
        Assert.Contains("(Add reveal=true to scroll it into view first.)", refused, StringComparison.Ordinal);
        Assert.Equal(0, pressed);

        Text(Send(client, """{"command": "click", "label": "Far", "reveal": true}"""));
        Assert.Equal(1, pressed);
        Assert.True(scroller.Offset.Y > 0);
    }

    [Fact]
    public void A_screenshot_of_an_element_is_cropped_to_it_and_can_be_zoomed()
    {
        using var server = AutomationServer.Start(_app, SocketPath);
        using var client = Connect();
        var box = _name.BoundsInWindow;

        var path = Path.Combine(_folder, "made", "for", "it", "name.png");
        var shot = Send(client, $$"""{"command": "screenshot", "path": "{{Escaped(path)}}", "label": "Name", "pad": 4, "zoom": 2}""");
        Assert.Contains("of TextBox", Text(shot), StringComparison.Ordinal);
        var (width, height, _) = Cis.Testing.Png.Decode(File.ReadAllBytes(path));
        // The headless window draws at scale 1: the box and 4 points around it, every pixel drawn as 2 by 2.
        var area = box.Inflate(4).Intersect(new Rect(0, 0, 300, 240));
        var pixels = ((int)MathF.Ceiling(area.Right) - (int)MathF.Floor(area.X), (int)MathF.Ceiling(area.Bottom) - (int)MathF.Floor(area.Y));
        Assert.Equal((pixels.Item1 * 2, pixels.Item2 * 2), (width, height));

        var noElement = Send(client, $$"""{"command": "screenshot", "path": "{{Escaped(path)}}", "zoom": 2}""");
        Assert.False(noElement.GetProperty("ok").GetBoolean());
        var tooFar = Send(client, $$"""{"command": "screenshot", "path": "{{Escaped(path)}}", "label": "Name", "zoom": 20}""");
        Assert.False(tooFar.GetProperty("ok").GetBoolean());
    }

    /// <summary>A connection to the server, as any client's: a socket, a named pipe on Windows.</summary>
    private Stream Connect() => PrivateChannel.TryConnect(SocketPath) ?? throw new InvalidOperationException($"Nothing serves at {SocketPath}.");

    /// <summary>Sends <paramref name="request"/> and waits for the reply, the clock standing still, or following real time if <paramref name="realTime"/>.</summary>
    private JsonElement Send(Stream client, string request, bool realTime = false)
    {
        string? reply = null;
        _ = Task.Run(() =>
        {
            client.Write(Encoding.UTF8.GetBytes(request + "\n"));
            client.Flush();
            var bytes = new List<byte>();
            var one = new byte[1];
            while (client.Read(one, 0, 1) == 1 && one[0] != (byte)'\n') bytes.Add(one[0]);
            var text = Encoding.UTF8.GetString(bytes.ToArray());
            _platform.Dispatcher.Post(() => reply = text);
        }, TestContext.Current.CancellationToken);
        if (realTime) _platform.RunInRealTime(() => reply is not null, TimeSpan.FromSeconds(20));
        else _platform.RunUntil(() => reply is not null, TimeSpan.FromSeconds(20));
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
