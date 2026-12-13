using Cis.Platform;
using Cis.Reactive;
using static Cis.UI.Markup;

namespace Cis.UI.Tests;

/// <summary>Files dragged in from another app: which element a drag goes to, what a drop does, and who is told it went.</summary>
public class DragDropTests
{
    private static readonly string[] s_files = ["/tmp/Emma.epub", "/tmp/Walden.epub"];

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
}
