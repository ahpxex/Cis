using System.Diagnostics;

namespace Cis.DevTools.Tests;

[Collection(ProcessConsole.Name)]
public sealed class InspectorTests : IDisposable
{
    private readonly TargetApp _target = new();
    private readonly DevToolsHarness _devTools;

    public InspectorTests() => _devTools = new DevToolsHarness(_target.SocketPath);

    public void Dispose()
    {
        _devTools.Dispose();
        _target.Dispose();
    }

    private Inspector Inspector => _devTools.Inspector;

    private ElementNode? Find(string type, string? name = null) =>
        Inspector.Tree.Peek() is { } tree ? tree.Roots.SelectMany(Walk).FirstOrDefault(n => n.Type == type && (name is null || n.Name == name)) : null;

    private static IEnumerable<ElementNode> Walk(ElementNode node) => node.Children.SelectMany(Walk).Prepend(node);

    [Fact]
    public void It_connects_lists_the_apps_windows_and_fetches_the_tree_of_the_one_with_the_keyboard()
    {
        _devTools.Await(() => Find("Button", "Add") is not null);

        Assert.Equal(ConnectionState.Connected, Inspector.Connection.Peek());
        var window = Assert.Single(Inspector.Windows.Peek());
        Assert.Equal("Target", window.Title);
        Assert.Equal(window.Id, Inspector.WindowId.Peek());
        Assert.Equal("StackPanel", Inspector.Tree.Peek()!.Root!.Type);
        Assert.NotNull(Find("Label", "0 added"));
        Assert.NotNull(Find("ProgressBar"));
        // The list made only the rows in view.
        var list = Find("VirtualList")!;
        Assert.InRange(Walk(list).Count(n => n.Type == "Label"), 8, 12);
        // The first levels are open, so the rows show the window's parts.
        Assert.Contains(Inspector.Rows.Peek(), row => row.Node.Type == "Button" && row.Node.Name == "Add");
        Assert.Contains(Inspector.Log.Peek(), entry => entry.Kind == LogKind.Connection);
    }

    [Fact]
    public void The_apps_process_is_sampled_and_what_it_writes_to_its_console_comes_with_what_it_wrote_before()
    {
        // The target serves in this process, so the test's own writes are the app's.
        var marker = Guid.NewGuid().ToString("N");
        _devTools.Await(() => Inspector.Connection.Peek() == ConnectionState.Connected && Inspector.Console.Count > 0);
        Assert.Equal(ConsoleKind.Note, Inspector.Console[0].Kind);
        Assert.StartsWith("Connected", Inspector.Console[0].Text, StringComparison.Ordinal);

        Console.WriteLine($"out {marker}");
        Console.Error.WriteLine($"error {marker}");
        _devTools.Await(() => Lines().Any(l => l.Text == $"error {marker}"));
        Assert.Equal(ConsoleKind.Out, Lines().Single(l => l.Text == $"out {marker}").Kind);
        Assert.Equal(ConsoleKind.Error, Lines().Single(l => l.Text == $"error {marker}").Kind);
        Assert.True(Inspector.Console.Errors >= 1);

        _devTools.Await(() => Inspector.Process.Count >= 1);
        var sample = Inspector.Process.Latest!;
        Assert.True(Inspector.AppReportsProcess.Peek());
        Assert.True(sample.Resident > 0 && sample.Heap > 0 && sample.Threads > 0);
        Assert.Contains(sample.Windows, w => w.WindowId == Inspector.WindowId.Peek());
        Assert.False(sample.AfterGap);
    }

    private List<ConsoleEntry> Lines()
    {
        var lines = new List<ConsoleEntry>();
        for (var i = 0; i < Inspector.Console.Count; i++) lines.Add(Inspector.Console[i]);
        return lines;
    }

    [Fact]
    public void The_tree_follows_what_the_user_does_in_the_app_including_a_list_row_showing_another_item()
    {
        _devTools.Await(() => Find("Label", "0 added") is not null);

        _target.Send("""{"command": "click", "label": "Add", "settle": 0}""");
        _devTools.Await(() => Find("Label", "1 added") is not null);

        // Scrolled, the list's rows show other items: the same elements, with other names.
        var row = Find("Label", "Item 0")!.Id;
        var list = Find("VirtualList")!.Bounds;
        _target.Send($$"""{"command": "scroll", "x": {{list.X + 20}}, "y": {{list.Y + 20}}, "dy": 400, "settle": 0}""");
        _devTools.Await(() => Find("Label", "Item 0") is null && Find("Label", "Item 25") is not null);
        Assert.NotNull(Inspector.Tree.Peek()!.Find(row));
    }

    [Fact]
    public void A_popup_open_in_the_app_is_a_root_of_the_tree_after_the_content_and_beside_its_anchor()
    {
        _devTools.Await(() => Find("ComboBox") is not null);
        var combo = Find("ComboBox")!.Id;

        _target.Send("""{"command": "click", "label": "Size", "role": "PopUpButton", "settle": 0}""");
        _devTools.Await(() => Find("MenuItem") is not null);
        var tree = Inspector.Tree.Peek()!;
        Assert.Equal(2, tree.Roots.Count);
        var popup = tree.Roots[1];
        Assert.Equal("Menu", popup.Type);
        Assert.Equal(combo, popup.Anchor);
        Assert.True(popup.Has("popup"));
        Assert.Equal(0, popup.Depth);
        // Its first levels open, as the content's did: its items have rows, after the content's.
        var rows = Inspector.Rows.Peek().ToList();
        var first = rows.FindIndex(r => r.Node.Type == "MenuItem");
        Assert.True(first > rows.FindIndex(r => r.Node.Id == combo));
        Assert.Contains(rows, r => r.Node.Type == "Label" && r.Node.Name == "Large");

        // Selected, an item in it is found again by its place; picked in the app, it is selected.
        var large = Find("Label", "Large")!;
        Assert.Same(large, tree.FindByPath(large.Path()));
        Assert.Equal(1, large.Path()[0]);
        _devTools.OnUi(Inspector.Pick);
        _devTools.Await(() => Inspector.Picking.Peek());
        _target.Send("""{"command": "click", "label": "Large", "role": "MenuItem", "settle": 0}""");
        _devTools.Await(() => !Inspector.Picking.Peek() && Inspector.Selected.Peek() is not null);
        var picked = Inspector.Tree.Peek()!.Find(Inspector.Selected.Peek()!.Value)!;
        Assert.Contains(picked.Type, (string[])["MenuItem", "Label"]);

        // Chosen, the list closes, and its root goes from the tree.
        _target.Send("""{"command": "click", "label": "Large", "role": "MenuItem", "settle": 0}""");
        _devTools.Await(() => Inspector.Tree.Peek()!.Roots.Count == 1 && Find("ComboBox") is not null);
        Assert.Null(Find("MenuItem"));
    }

    [Fact]
    public void An_element_selected_has_its_details_and_box_and_a_password_is_never_in_them()
    {
        _devTools.Await(() => Find("Button", "Add") is not null);
        var add = Find("Button", "Add")!;

        _devTools.OnUi(() => Inspector.Select(add.Id));
        _devTools.Await(() => Inspector.Details.Peek()?.Id == add.Id);
        var details = Inspector.Details.Peek()!;
        Assert.Equal("Button", details.Type);
        Assert.Equal(new Thickness(4, 6, 8, 10), details.Box.Margin);
        Assert.Contains(details.Properties, p => p.Group == "Layout" && p.Name == "Margin");
        Assert.Contains(details.Bindings, b => b.Sets == "Drawing");

        var password = Find("TextBox", "Password")!;
        _devTools.OnUi(() => Inspector.Select(password.Id));
        _devTools.Await(() => Inspector.Details.Peek()?.Id == password.Id);
        Assert.DoesNotContain("hunter2", Inspector.Details.Peek()!.Text, StringComparison.Ordinal);
        Assert.DoesNotContain(Inspector.Details.Peek()!.Properties, p => p.Value.Contains("hunter2", StringComparison.Ordinal));
    }

    [Fact]
    [Trait("Category", "Timed")] // It times the highlighting, which a machine busy with other tests holds up.
    public void Hovering_highlights_in_the_app_at_once_though_its_window_never_settles()
    {
        _devTools.Await(() => Find("Button", "Add") is not null);
        var add = Find("Button", "Add")!.Id;
        var label = Find("Label", "0 added")!.Id;

        // The pointer passing over rows: only where it ends up is highlighted, without waiting for the app to settle.
        var time = Stopwatch.StartNew();
        _devTools.OnUi(() =>
        {
            Inspector.Hover(add);
            Inspector.Hover(label);
        });
        _devTools.Await(() => Inspector.Highlighted.Peek() == label);
        Assert.True(time.Elapsed < TimeSpan.FromSeconds(2), $"Highlighting took {time.Elapsed}.");

        _devTools.OnUi(() => Inspector.Hover(null));
        _devTools.Await(() => Inspector.Highlighted.Peek() is null);
    }

    [Fact]
    public void Picking_selects_the_element_clicked_in_the_app_which_the_app_never_gets()
    {
        _devTools.Await(() => Find("Button", "Add") is not null);
        var add = Find("Button", "Add")!.Id;

        _devTools.OnUi(Inspector.Pick);
        _devTools.Await(() => Inspector.Picking.Peek());
        _target.Send("""{"command": "click", "label": "Add", "settle": 0}""");
        _devTools.Await(() => !Inspector.Picking.Peek() && Inspector.Selected.Peek() is not null);

        // The innermost element drawn there: the button's label, in the button.
        var picked = Inspector.Tree.Peek()!.Find(Inspector.Selected.Peek()!.Value)!;
        Assert.True(picked.Id == add || picked.Parent?.Id == add, $"Picked {picked}.");
        Assert.NotNull(Find("Label", "0 added"));
        Assert.Contains(Inspector.Log.Peek(), entry => entry.Kind == LogKind.Pick);

        // Started and ended again: not picking, and nothing else changes.
        _devTools.OnUi(Inspector.Pick);
        _devTools.Await(() => Inspector.Picking.Peek());
        _devTools.OnUi(Inspector.Pick);
        _devTools.Await(() => !Inspector.Picking.Peek());
    }

    [Fact]
    public void A_window_opening_is_logged_and_listed()
    {
        _devTools.Await(() => Find("Button", "Open another window") is not null);

        _target.Send("""{"command": "click", "label": "Open another window", "settle": 0}""");
        _devTools.Await(() => Inspector.Windows.Peek().Count == 2);
        Assert.Contains(Inspector.Log.Peek(), entry => entry.Kind == LogKind.Windows);
        // Still inspecting the first.
        Assert.Equal("Target", Inspector.Windows.Peek().Single(w => w.Id == Inspector.WindowId.Peek()).Title);

        var another = Inspector.Windows.Peek().Single(w => w.Title == "Another").Id;
        _devTools.OnUi(() => Inspector.InspectWindow(another));
        _devTools.Await(() => Inspector.Tree.Peek() is { Root.Type: "Label" } tree && tree.WindowId == another);
    }

    [Fact]
    public void A_window_chosen_while_the_last_ones_tree_is_on_its_way_has_its_own_fetched()
    {
        _devTools.Await(() => Find("Button", "Open another window") is not null);
        var first = Inspector.WindowId.Peek()!.Value;
        _target.Send("""{"command": "click", "label": "Open another window", "settle": 0}""");
        _devTools.Await(() => Inspector.Windows.Peek().Count == 2);
        var another = Inspector.Windows.Peek().Single(w => w.Title == "Another").Id;

        // The other window's tree asked for, then the first chosen again before it comes: the reply is for a window no
        // longer inspected, and the first's tree is fetched after it.
        _devTools.OnUi(() =>
        {
            Inspector.InspectWindow(another);
            Inspector.InspectWindow(first);
        });
        _devTools.Await(() => Inspector.Tree.Peek() is { } tree && tree.WindowId == first);
    }

    [Fact]
    public void After_a_hot_reload_the_selection_and_rows_open_follow_the_elements_in_the_same_places()
    {
        _devTools.Await(() => Find("Button", "Add") is not null);
        var add = Find("Button", "Add")!.Id;
        _devTools.OnUi(() => Inspector.Select(add));
        _devTools.Await(() => Inspector.Details.Peek()?.Id == add);

        _target.Reload();
        _devTools.Await(() => Inspector.Reloads.Peek() == 1 && Find("Button", "Add") is { } now && now.Id != add);

        var selected = Find("Button", "Add")!.Id;
        Assert.Equal(selected, Inspector.Selected.Peek());
        _devTools.Await(() => Inspector.Details.Peek()?.Id == selected);
        Assert.Contains(Inspector.Rows.Peek(), row => row.Node.Id == selected);
        Assert.Contains(Inspector.Log.Peek(), entry => entry.Kind == LogKind.Reload && entry.Text.StartsWith("Hot reload 1", StringComparison.Ordinal));
    }

    [Fact]
    public void When_the_app_serves_again_it_connects_again_and_turns_flashing_back_on()
    {
        _devTools.Await(() => Find("Button", "Add") is not null);
        _devTools.OnUi(() => Inspector.Flash(true));

        _target.RestartServer();
        _devTools.Await(() => Inspector.Log.Peek().Count(entry => entry.Kind == LogKind.Connection && entry.Text.StartsWith("Connected", StringComparison.Ordinal)) == 2);
        _devTools.Await(() => Find("Button", "Add") is not null);
        Assert.True(Inspector.Flashing.Peek());
        Assert.Contains(Inspector.Log.Peek(), entry => entry.Text.StartsWith("The connection ended", StringComparison.Ordinal));
    }

    [Fact]
    public void Frames_come_only_while_watched_and_the_app_says_what_asks_for_them()
    {
        _devTools.Await(() => Find("ProgressBar") is not null);
        Assert.Equal(0, Inspector.Frames.Count);

        // The progress bar never stops moving: the app keeps producing frames, each told with its timings.
        _devTools.OnUi(() => Inspector.WatchFrames(true));
        _devTools.Await(() => Inspector.Frames.Count >= 10);
        var frame = Inspector.Frames[Inspector.Frames.Count - 1];
        Assert.Equal(Inspector.WindowId.Peek(), frame.WindowId);
        Assert.True(frame.Total >= frame.Layout && frame.Damage is not null, frame.ToString());

        _devTools.OnUi(Inspector.AskFrameReasons);
        _devTools.Await(() => Inspector.FrameReasons.Peek() is not null);
        Assert.Contains("ProgressBar", Inspector.FrameReasons.Peek(), StringComparison.Ordinal);

        // Unwatched, no more come once the app says so (those on their way come before its answer).
        _devTools.Await(() => Inspector.AppTellsFrames.Peek());
        _devTools.OnUi(() => Inspector.WatchFrames(false));
        _devTools.Await(() => !Inspector.AppTellsFrames.Peek());
        var count = Inspector.Frames.Count;
        _devTools.RunFor(TimeSpan.FromMilliseconds(300));
        Assert.Equal(count, Inspector.Frames.Count);
    }

    [Fact]
    public void A_hot_reload_is_told_by_the_types_as_written_without_those_the_compiler_made()
    {
        Assert.Equal(["Cis.Books.ReaderView", "Cis.Books.Palette"], Inspector.SourceTypes([
            "<>z__ReadOnlyArray#1`1", "Cis.Books.ReaderView", "Cis.Books.ReaderView+<>c", "Cis.Books.ReaderView+<>c__DisplayClass9_0",
            "Cis.Books.Palette+<>c__DisplayClass2_0",
        ]));
        Assert.Equal(["App.Outer+Inner"], Inspector.SourceTypes(["App.Outer+Inner", "App.Outer+Inner+<>c"]));
    }
}
