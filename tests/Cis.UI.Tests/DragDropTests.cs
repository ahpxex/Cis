using Cis.Platform;
using Cis.Platform.Headless;
using Cis.Reactive;
using Cis.Testing;
using Cis.UI.Testing;
using static Cis.UI.Markup;

namespace Cis.UI.Tests;

/// <summary>
/// Drags in from another app (files, text, the app's own kinds): which element a drag goes to, what a drop does, and
/// who is told it went; and drags of the window's elements (<see cref="Element.DragSource"/>).
/// </summary>
public class DragDropTests
{
    private static readonly string[] s_files = [TestPaths.Rooted("/tmp/Emma.epub"), TestPaths.Rooted("/tmp/Walden.epub")];

    /// <summary>
    /// A shelf that takes copies, with a slot in it that takes links, then a place that takes nothing; each reports into
    /// <paramref name="log"/>. <paramref name="shown"/> and <paramref name="enabled"/> say whether the shelf is there and takes input.
    /// </summary>
    private static UIHarness Shelf(List<string> log, Signal<bool>? shown = null, Signal<bool>? enabled = null, Signal<bool>? modal = null)
    {
        shown ??= new(true);
        enabled ??= new(true);
        modal ??= new(false);
        var ui = new UIHarness(Window("Drops", size: new Size(400, 300), content: () => StackPanel(padding: 20, spacing: 10, content: () =>
        {
            Show(() => shown.Value, () =>
                Box(height: 100, background: Colors.White, accessibilityRole: AccessibilityRole.Group, accessibilityLabel: "Shelf", enabled: Bind(() => enabled.Value),
                    onDragOver: e =>
                    {
                        log.Add($"shelf over {e.AllowedEffects} files {e.Files.Count}");
                        e.Effect = DropEffects.Copy;
                    },
                    onDragLeave: () => log.Add("shelf leave"),
                    onDrop: e =>
                    {
                        log.Add($"shelf drop {string.Join(" ", e.Files.Select(file => file.Name))}");
                        e.Effect = DropEffects.Copy;
                    },
                    content: () => Box(width: 100, height: 40, horizontalAlignment: Alignment.Start, verticalAlignment: Alignment.Start,
                        accessibilityRole: AccessibilityRole.Group, accessibilityLabel: "Slot",
                        onDragOver: e =>
                        {
                            log.Add("slot over");
                            // Only a link; otherwise the shelf around it is asked.
                            if ((e.AllowedEffects & DropEffects.Link) != 0) e.Effect = DropEffects.Link;
                        },
                        onDragLeave: () => log.Add("slot leave"),
                        onDrop: e =>
                        {
                            log.Add("slot drop");
                            e.Effect = DropEffects.Link;
                        })));
            Box(height: 60, background: Colors.Gray, accessibilityRole: AccessibilityRole.Group, accessibilityLabel: "Elsewhere");
            Show(() => modal.Value, () => Box(height: 30, background: Colors.Black, modal: true, focusable: true, autoFocus: true, accessibilityLabel: "Modal"));
        })));
        ui.Frames();
        return ui;
    }

    private static Point Middle(UIHarness ui, string label)
    {
        var bounds = ui.Driver.Find(label).Bounds;
        return new Point(bounds.X + (bounds.Width / 2), bounds.Y + (bounds.Height / 2));
    }

    /// <summary>A point on the shelf clear of its slot.</summary>
    private static Point OnShelf(UIHarness ui)
    {
        var bounds = ui.Driver.Find("Shelf").Bounds;
        return new Point(bounds.Right - 20, bounds.Bottom - 20);
    }

    [Fact]
    public void A_drag_goes_to_the_nearest_element_that_takes_it_and_those_asked_are_told_when_it_goes()
    {
        var log = new List<string>();
        using var ui = Shelf(log);
        var drag = ui.View.DragFiles(s_files);

        // The slot takes a link, so the shelf isn't asked.
        Assert.Equal(DropEffects.Link, drag.MoveTo(Middle(ui, "Slot")));
        Assert.Equal(["slot over"], log);
        log.Clear();

        // Clear of the slot: it is told the drag went; the shelf, asked now, takes a copy.
        Assert.Equal(DropEffects.Copy, drag.MoveTo(OnShelf(ui)));
        Assert.Equal(["shelf over Copy, Link, Move files 0", "slot leave"], log);
        log.Clear();
        // Resting there, it is asked again and told nothing.
        Assert.Equal(DropEffects.Copy, drag.MoveTo(OnShelf(ui)));
        Assert.Equal(["shelf over Copy, Link, Move files 0"], log);
        log.Clear();

        // Where nothing takes it, nothing would be done.
        Assert.Equal(DropEffects.None, drag.MoveTo(Middle(ui, "Elsewhere")));
        Assert.Equal(["shelf leave"], log);
        log.Clear();

        // Dropped on the shelf: the files, then the drag is over.
        drag.MoveTo(OnShelf(ui));
        log.Clear();
        Assert.Equal(DropEffects.Copy, drag.Drop());
        Assert.Equal(["shelf drop Emma.epub Walden.epub", "shelf leave"], log);
    }

    [Fact]
    public void A_drag_that_doesnt_allow_what_an_element_does_goes_on_up_and_is_refused_if_none_does()
    {
        var log = new List<string>();
        using var ui = Shelf(log);
        // A copy only: the slot (links) leaves it to the shelf.
        var copy = ui.View.DragFiles(s_files, DropEffects.Copy);
        Assert.Equal(DropEffects.Copy, copy.MoveTo(Middle(ui, "Slot")));
        Assert.Equal(["slot over", "shelf over Copy files 0"], log);
        copy.Leave();
        Assert.Equal(["slot over", "shelf over Copy files 0", "slot leave", "shelf leave"], log);
        log.Clear();

        // A move only: neither does that.
        var move = ui.View.DragFiles(s_files, DropEffects.Move);
        Assert.Equal(DropEffects.None, move.MoveTo(OnShelf(ui)));
        Assert.Equal(DropEffects.None, move.Drop());
        Assert.Equal(["shelf over Move files 0", "shelf drop Emma.epub Walden.epub", "shelf leave"], log);
    }

    [Fact]
    public void A_drag_reaches_nothing_disabled_nor_outside_the_modal_shown()
    {
        var log = new List<string>();
        var enabled = new Signal<bool>(true);
        var modal = new Signal<bool>(false);
        using var ui = Shelf(log, enabled: enabled, modal: modal);
        var at = OnShelf(ui);
        enabled.Value = false;
        ui.Frames();
        var drag = ui.View.DragFiles(s_files);
        Assert.Equal(DropEffects.None, drag.MoveTo(at));
        Assert.Empty(log);

        enabled.Value = true;
        modal.Value = true;
        ui.Frames();
        Assert.Equal(DropEffects.None, drag.MoveTo(at));
        Assert.Empty(log);

        modal.Value = false;
        ui.Frames();
        Assert.Equal(DropEffects.Copy, drag.MoveTo(at));
        Assert.Equal(["shelf over Copy, Link, Move files 0"], log);
    }

    [Fact]
    public void An_element_that_leaves_the_tree_during_a_drag_is_told_nothing_more()
    {
        var log = new List<string>();
        var shown = new Signal<bool>(true);
        using var ui = Shelf(log, shown: shown);
        var drag = ui.View.DragFiles(s_files);
        var at = OnShelf(ui);
        drag.MoveTo(at);
        log.Clear();

        shown.Value = false;
        ui.Frames();
        Assert.Equal(DropEffects.None, drag.MoveTo(at));
        drag.Leave();
        Assert.Empty(log);
    }

    private sealed record Reminder(string Title);

    /// <summary>
    /// A row that drags its reminder (with a button in it that takes the pointer itself), and a list it can be dropped
    /// on, which takes a move of a reminder; each reports into <paramref name="log"/>.
    /// </summary>
    private static UIHarness Rows(List<string> log, Reminder reminder, Func<DragData?>? source = null, Signal<bool>? enabled = null, HeadlessOptions? options = null)
    {
        enabled ??= new(true);
        source ??= () => new DragData
        {
            Content = new ClipboardContent { Text = reminder.Title },
            LocalData = reminder,
            Completed = effect => log.Add($"completed {effect}"),
        };
        var ui = new UIHarness(Window("Rows", size: new Size(400, 300), content: () => StackPanel(padding: 20, spacing: 10, content: () =>
        {
            StackPanel(orientation: Orientation.Horizontal, height: 40, background: Colors.White, accessibilityRole: AccessibilityRole.Group,
                accessibilityLabel: "Row", enabled: Bind(() => enabled.Value), dragSource: source,
                onPointerUp: _ => log.Add("row up"),
                content: () =>
                {
                    Label(reminder.Title, width: 200);
                    Button("Flag", onClick: () => log.Add("flag"));
                });
            Box(height: 100, background: Colors.Gray, accessibilityRole: AccessibilityRole.Group, accessibilityLabel: "List",
                onDragOver: e =>
                {
                    log.Add($"list over {e.AllowedEffects} {(e.LocalData as Reminder)?.Title} {e.Formats}");
                    if (e.LocalData is Reminder) e.Effect = DropEffects.Move;
                },
                onDragLeave: () => log.Add("list leave"),
                onDrop: e =>
                {
                    log.Add($"list drop {(e.LocalData as Reminder)?.Title} {e.Content?.Text}");
                    e.Effect = DropEffects.Move;
                });
        })), options);
        ui.Frames();
        return ui;
    }

    [Fact]
    public void A_row_drags_once_the_press_moves_far_enough_and_its_drop_on_the_window_moves_its_object()
    {
        var log = new List<string>();
        using var ui = Rows(log, new Reminder("Milk"));
        var row = ui.Driver.Find("Row").Bounds;
        var at = new Point(row.X + 20, row.Y + 20);
        ui.Down(at.X, at.Y);
        ui.Move(at.X + 2, at.Y + 1);
        Assert.Null(ui.Platform.DragSession);

        ui.Move(at.X + 8, at.Y + 1);
        var session = Assert.IsType<HeadlessDragSession>(ui.Platform.DragSession);
        Assert.Equal(row, session.Start.ImageBounds);
        Assert.Equal("Milk", session.Start.Content!.Text);
        Assert.Equal((DropEffects.Copy, DropEffects.Copy | DropEffects.Move), (session.Start.Allowed, session.Start.AllowedWithin));
        // The picture is the row as the window shows it, at the window's scale.
        ui.Frames();
        ui.Ui.WaitUntil(() => session.Image is not null);
        Assert.Equal(((int)row.Width, (int)row.Height), (session.Image!.Width, session.Image.Height));

        // Over the list and released there: dropped, as a move; the row's press did nothing.
        var list = Middle(ui, "List");
        ui.Move(list.X, list.Y);
        ui.Up(list.X, list.Y);
        Assert.Equal(["list over Copy, Move Milk Text", "list drop Milk Milk", "list leave"], log);
        log.Clear();
        ui.Frames();
        ui.Ui.WaitUntil(() => log.Count > 0);
        Assert.Equal(["completed Move"], log);
    }

    [Fact]
    public void A_row_drags_once_the_press_moves_past_the_users_drag_threshold_either_way()
    {
        var log = new List<string>();
        using var ui = Rows(log, new Reminder("Milk"),
            options: new HeadlessOptions { InputSettings = InputSettings.Default with { DragThreshold = new Size(12, 3) } });
        var row = ui.Driver.Find("Row").Bounds;
        var at = new Point(row.X + 20, row.Y + 20);
        ui.Down(at.X, at.Y);
        ui.Move(at.X + 12, at.Y + 3);
        Assert.Null(ui.Platform.DragSession);
        ui.Move(at.X + 2, at.Y + 4);
        Assert.NotNull(ui.Platform.DragSession);
    }

    [Fact]
    public void A_press_on_what_takes_the_pointer_itself_or_one_on_what_drags_nothing_drags_nothing()
    {
        var log = new List<string>();
        using var ui = Rows(log, new Reminder("Milk"));
        var flag = Middle(ui, "Flag");
        ui.Down(flag.X, flag.Y);
        ui.Move(flag.X + 30, flag.Y);
        Assert.Null(ui.Platform.DragSession);
        ui.Up(flag.X + 30, flag.Y);

        var asked = 0;
        using var none = Rows(log, new Reminder("Milk"), source: () =>
        {
            asked++;
            return null;
        });
        var row = none.Driver.Find("Row").Bounds;
        none.Down(row.X + 20, row.Y + 20);
        none.Move(row.X + 40, row.Y + 20);
        Assert.Null(none.Platform.DragSession);
        Assert.Equal(1, asked);
        // The press goes on as one: its release reaches the row.
        none.Up(row.X + 40, row.Y + 20);
        Assert.Contains("row up", log);
    }

    [Fact]
    public void Nothing_drags_while_disabled_or_where_the_platform_cant_drag_out_of_windows()
    {
        var log = new List<string>();
        var enabled = new Signal<bool>(false);
        using var ui = Rows(log, new Reminder("Milk"), enabled: enabled);
        var row = ui.Driver.Find("Row").Bounds;
        ui.Down(row.X + 20, row.Y + 20);
        ui.Move(row.X + 40, row.Y + 20);
        Assert.Null(ui.Platform.DragSession);
        ui.Up(row.X + 40, row.Y + 20);

        using var without = Rows(log, new Reminder("Milk"), options: new HeadlessOptions { SupportsDragOut = false });
        without.Down(row.X + 20, row.Y + 20);
        without.Move(row.X + 40, row.Y + 20);
        Assert.Null(without.Platform.DragSession);
    }

    [Fact]
    public void Text_from_another_app_shows_its_kinds_and_the_apps_own_registered_ones_and_reads_at_the_drop()
    {
        var log = new List<string>();
        // Registered before the app launches, as an app does: its windows see the kind from then on.
        var app = new Application(() => Window("Drops", size: new Size(300, 200), content: () =>
            Box(background: Colors.White, accessibilityLabel: "Notes", accessibilityRole: AccessibilityRole.Group,
                onDragOver: e =>
                {
                    log.Add($"over {e.Formats} {string.Join(",", e.DataTypes)} {e.HasData("com.example.notes.note")} {e.Content is null}");
                    if ((e.Formats & ClipboardFormats.Text) != 0) e.Effect = DropEffects.Copy;
                },
                onDrop: e =>
                {
                    log.Add($"drop {e.Content!.Text} {e.Content.Html} {e.Content.Data.Count}");
                    e.Effect = DropEffects.Copy;
                })));
        app.RegisterDataTypes("com.example.notes.note");
        Assert.Throws<ArgumentException>(() => app.RegisterDataTypes("public.text"));
        using var ui = AppSession.Launch(app, new AppSessionOptions { Platform = TestSystemFonts.With(new HeadlessOptions()) });
        Assert.Equal(["com.example.notes.note"], ui.Platform.RegisteredDataTypes);
        var notes = ui.Driver.Find("Notes").Bounds;
        var drag = ui.View.DragContent(new ClipboardContent
        {
            Text = "Milk",
            Html = "<b>Milk</b>",
            Data = new Dictionary<string, byte[]> { ["com.example.notes.note"] = [1], ["com.example.notes.secret"] = [2] },
        });
        Assert.Equal(DropEffects.Copy, drag.MoveTo(new Point(notes.X + 10, notes.Y + 10)));
        Assert.Equal(DropEffects.Copy, drag.Drop());
        Assert.Equal(["over Text, Html com.example.notes.note True True", "drop Milk <b>Milk</b> 1"], log);
    }
}
