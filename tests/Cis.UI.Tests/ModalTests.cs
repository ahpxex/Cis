using System.Runtime.CompilerServices;
using Cis.Platform;
using Cis.Reactive;
using static Cis.UI.Markup;

namespace Cis.UI.Tests;

/// <summary>
/// Modal elements: while one is shown it is all of the window that takes part. Tab and focus stay in it, a press
/// outside leaves focus be, assistive technology reads only it, and focus goes back where it was when it goes.
/// </summary>
public class ModalTests
{
    private static UIHarness Open(Content content) => new(Window("Test", size: new Size(400, 300), content: content));

    private static List<IAccessibilityNode> Children(IAccessibilityTree tree)
    {
        var children = new List<IAccessibilityNode>();
        tree.GetChildren(children);
        return children;
    }

    private static List<IAccessibilityNode> Children(IAccessibilityNode node)
    {
        var children = new List<IAccessibilityNode>();
        node.GetChildren(children);
        return children;
    }

    private static string? Focused(UIHarness ui) => ui.Window.FocusedElement?.AccessibilityLabel;

    /// <summary>
    /// Above the active modal nothing is read (the modal is the window's own child), so an element around it that comes
    /// to read differently (a group gaining or losing its heading, a role given) changes nothing assistive technology
    /// has: the modal's nodes stay as they are, and the harness's mirror, kept only by notices, still matches.
    /// </summary>
    [Fact]
    public void An_element_around_the_active_modal_reading_differently_leaves_the_modals_nodes_as_they_are()
    {
        var header = new Signal<string>("Alerts");
        Element? around = null;
        using var ui = Open(() => StackPanel(content: () =>
        {
            Button("Outside");
            Group(header: header, content: () => around = StackPanel(content: () => Button("Inside", modal: true)));
        }));
        ui.Frames();
        var tree = ui.View.Accessibility!;
        var modal = Assert.Single(Children(tree));
        Assert.Equal("Inside", modal.Label);

        header.Value = "";
        ui.Frames();
        around!.AccessibilityRole = AccessibilityRole.Group;
        ui.Frames();
        header.Value = "Quiet hours";
        ui.Frames();
        Assert.Same(modal, Assert.Single(Children(tree)));
        Assert.True(modal.IsAlive);
    }

    [Fact]
    public void While_a_modal_shows_tab_and_focus_stay_in_it_and_focus_goes_back_when_it_goes()
    {
        var open = new Signal<bool>(false);
        Button? outside = null;
        using var ui = Open(() => Grid(content: () =>
        {
            StackPanel(content: () =>
            {
                outside = Button("Behind", accessibilityLabel: "Behind");
                Button("Also behind", accessibilityLabel: "Also behind", onClick: () => open.Value = true);
            });
            Show(() => open.Value, () => StackPanel(modal: true, width: 200, height: 120, accessibilityLabel: "Sheet", background: Colors.White, content: () =>
            {
                Button("First", accessibilityLabel: "First");
                Button("Second", accessibilityLabel: "Second");
            }));
        }));
        ui.Frames();
        ui.Press(Key.Tab);
        ui.Press(Key.Tab);
        Assert.Equal("Also behind", Focused(ui));
        Assert.Null(ui.Window.ActiveModal);

        open.Value = true;
        ui.Frames();
        Assert.NotNull(ui.Window.ActiveModal);
        // Focus moved in, to the first thing in it that takes focus.
        Assert.Equal("First", Focused(ui));
        // Tab goes round what is in it, and only that.
        ui.Press(Key.Tab);
        Assert.Equal("Second", Focused(ui));
        ui.Press(Key.Tab);
        Assert.Equal("First", Focused(ui));
        ui.Press(Key.Tab, KeyModifiers.Shift);
        Assert.Equal("Second", Focused(ui));
        // Nothing outside takes focus: asked to, or pressed.
        Assert.False(outside!.Focus());
        ui.Click(outside.BoundsInWindow.X + 4, outside.BoundsInWindow.Y + 4);
        Assert.Equal("Second", Focused(ui));

        open.Value = false;
        ui.Frames();
        Assert.Null(ui.Window.ActiveModal);
        Assert.Equal("Also behind", Focused(ui));
        Assert.True(outside.Focus());
    }

    [Fact]
    public void A_modal_shown_and_hidden_takes_focus_and_gives_it_back()
    {
        var shown = new Signal<bool>(false);
        using var ui = Open(() => Grid(content: () =>
        {
            Button("Behind", accessibilityLabel: "Behind", autoFocus: true);
            StackPanel(modal: true, visible: shown, content: () =>
            {
                Button("Cancel", accessibilityLabel: "Cancel");
                Button("Done", accessibilityLabel: "Done");
            });
        }));
        ui.Frames();
        Assert.Equal("Behind", Focused(ui));
        // Hidden, it is in the tree but not in charge.
        Assert.Null(ui.Window.ActiveModal);

        shown.Value = true;
        ui.Frames();
        Assert.Equal("Cancel", Focused(ui));
        ui.Press(Key.Tab);
        Assert.Equal("Done", Focused(ui));

        shown.Value = false;
        ui.Frames();
        Assert.Equal("Behind", Focused(ui));
    }

    [Fact]
    public void A_modal_built_with_the_element_it_focuses_keeps_that_focus()
    {
        var open = new Signal<bool>(false);
        using var ui = Open(() => Grid(content: () =>
        {
            Button("Behind", accessibilityLabel: "Behind", autoFocus: true);
            Show(() => open.Value, () => StackPanel(modal: true, content: () =>
            {
                Button("Cancel", accessibilityLabel: "Cancel");
                Button("Done", accessibilityLabel: "Done", autoFocus: true);
            }));
        }));
        ui.Frames();
        open.Value = true;
        ui.Frames();
        Assert.Equal("Done", Focused(ui));
        open.Value = false;
        ui.Frames();
        Assert.Equal("Behind", Focused(ui));
    }

    [Fact]
    public void A_modal_opened_over_another_hands_focus_back_to_it_and_it_back_to_the_window()
    {
        var outer = new Signal<bool>(false);
        var inner = new Signal<bool>(false);
        using var ui = Open(() => Grid(content: () =>
        {
            Button("Behind", accessibilityLabel: "Behind", autoFocus: true);
            Show(() => outer.Value, () => StackPanel(modal: true, accessibilityLabel: "Outer", content: () =>
            {
                Button("Outer button", accessibilityLabel: "Outer button");
                Show(() => inner.Value, () => StackPanel(modal: true, accessibilityLabel: "Inner", content: () => Button("Inner button", accessibilityLabel: "Inner button")));
            }));
        }));
        ui.Frames();
        outer.Value = true;
        ui.Frames();
        Assert.Equal("Outer button", Focused(ui));
        inner.Value = true;
        ui.Frames();
        Assert.Equal("Inner", ui.Window.ActiveModal!.AccessibilityLabel);
        Assert.Equal("Inner button", Focused(ui));
        ui.Press(Key.Tab);
        Assert.Equal("Inner button", Focused(ui));

        inner.Value = false;
        ui.Frames();
        Assert.Equal("Outer button", Focused(ui));
        outer.Value = false;
        ui.Frames();
        Assert.Equal("Behind", Focused(ui));
    }

    [Fact]
    public void Modals_that_go_together_give_focus_back_to_where_it_was_before_the_first_of_them()
    {
        // Removed: the outer modal goes, and the one opened inside it with it.
        var outer = new Signal<bool>(false);
        var inner = new Signal<bool>(false);
        using var ui = Open(() => Grid(content: () =>
        {
            Button("Behind", accessibilityLabel: "Behind", autoFocus: true);
            Show(() => outer.Value, () => StackPanel(modal: true, accessibilityLabel: "Outer", content: () =>
            {
                Button("Outer button", accessibilityLabel: "Outer button");
                Show(() => inner.Value, () => StackPanel(modal: true, accessibilityLabel: "Inner", content: () => Button("Inner button", accessibilityLabel: "Inner button")));
            }));
        }));
        ui.Frames();
        outer.Value = true;
        ui.Frames();
        inner.Value = true;
        ui.Frames();
        Assert.Equal("Inner button", Focused(ui));
        outer.Value = false;
        ui.Frames();
        Assert.Null(ui.Window.ActiveModal);
        Assert.Equal("Behind", Focused(ui));

        // Hidden: one modal over another, side by side, both hidden before focus settles.
        var first = new Signal<bool>(false);
        var second = new Signal<bool>(false);
        using var hidden = Open(() => Grid(content: () =>
        {
            Button("Behind", accessibilityLabel: "Behind", autoFocus: true);
            StackPanel(modal: true, visible: first, accessibilityLabel: "First", content: () => Button("First button", accessibilityLabel: "First button"));
            StackPanel(modal: true, visible: second, accessibilityLabel: "Second", content: () => Button("Second button", accessibilityLabel: "Second button"));
        }));
        hidden.Frames();
        first.Value = true;
        hidden.Frames();
        Assert.Equal("First button", Focused(hidden));
        second.Value = true;
        hidden.Frames();
        Assert.Equal("Second button", Focused(hidden));
        second.Value = false;
        first.Value = false;
        hidden.Frames();
        Assert.Null(hidden.Window.ActiveModal);
        Assert.Equal("Behind", Focused(hidden));
    }

    [Fact]
    public void A_modal_in_the_window_when_it_opens_has_focus_from_the_start()
    {
        using var ui = Open(() => Grid(content: () =>
        {
            Button("Behind", accessibilityLabel: "Behind");
            StackPanel(modal: true, content: () => Button("Inside", accessibilityLabel: "Inside"));
        }));
        ui.Frames();
        Assert.Equal("Inside", Focused(ui));
        ui.Press(Key.Tab);
        Assert.Equal("Inside", Focused(ui));
    }

    [Fact]
    public void Assistive_technology_reads_only_the_modal_as_a_dialog_and_all_of_the_window_again_once_it_goes()
    {
        var open = new Signal<bool>(false);
        using var ui = Open(() => Grid(content: () =>
        {
            StackPanel(content: () =>
            {
                Label("Shelf");
                Button("Behind", accessibilityLabel: "Behind");
            });
            Show(() => open.Value, () => StackPanel(modal: true, width: 200, height: 100, accessibilityLabel: "About Emma", content: () =>
            {
                Label("Emma");
                Button("Done", accessibilityLabel: "Done");
            }));
        }));
        ui.Frames();
        var tree = ui.View.Accessibility!;
        Assert.Equal(["Shelf", "Behind"], Children(tree).Select(n => n.Label));

        open.Value = true;
        ui.Frames();
        var dialog = Assert.Single(Children(tree));
        Assert.Equal(AccessibilityRole.Dialog, dialog.Role);
        Assert.Equal("About Emma", dialog.Label);
        Assert.Null(dialog.Parent);
        Assert.Equal(["Emma", "Done"], Children(dialog).Select(n => n.Label));
        Assert.Equal("Done", tree.Focused?.Label);
        // Outside it, nothing is found.
        Assert.Null(tree.NodeAt(new Point(2, 2)));

        open.Value = false;
        ui.Frames();
        Assert.Equal(["Shelf", "Behind"], Children(tree).Select(n => n.Label));
    }

    [Fact]
    public void Assistive_technology_hears_at_once_that_another_part_is_read_and_a_modal_that_leaves_is_let_go()
    {
        var open = new Signal<bool>(true);
        var sheets = new List<WeakReference<Element>>();
        using var ui = Open(() => StackPanel(content: () =>
        {
            Button("Behind", accessibilityLabel: "Behind");
            Show(() => open.Value, () => sheets.Add(new(StackPanel(accessibilityLabel: "Sheet", content: () =>
                Button("Done", accessibilityLabel: "Done")))));
        }));
        ui.Frames();
        ui.Press(Key.Tab);
        var tree = ui.View.Accessibility!;
        Assert.Equal(["Behind", "Done"], Children(tree).Select(n => n.Label));

        // Told as it becomes modal, before anything posted runs: the platform reads whenever it likes.
        SetModal(sheets[0]);
        ui.View.CheckAccessibility();
        Assert.Equal("Sheet", Assert.Single(Children(tree)).Label);
        ui.Frames();
        Assert.Equal("Done", Focused(ui));

        // Gone from the tree, it is told at once and nothing holds it, though focus is given back only later. (Hidden,
        // the window doesn't keep what its last frame drew either.)
        ui.View.SetVisible(false);
        open.Value = false;
        ui.View.CheckAccessibility();
        Assert.Equal(["Behind"], Children(tree).Select(n => n.Label));
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Assert.False(sheets[0].TryGetTarget(out _));
        ui.View.SetVisible(true);
        ui.Frames();
        Assert.Equal("Behind", Focused(ui));
    }

    [Fact]
    public void Focus_taken_from_what_had_it_in_a_modal_goes_back_into_the_modal()
    {
        var step = new Signal<int>(0);
        using var ui = Open(() => Grid(content: () =>
        {
            Button("Behind", accessibilityLabel: "Behind");
            StackPanel(modal: true, accessibilityLabel: "Sheet", content: () =>
            {
                Button("Done", accessibilityLabel: "Done");
                // What has focus goes in turn: removed, then hidden, then disabled.
                Show(() => step.Value < 1, () => Button("Get", accessibilityLabel: "Get", autoFocus: true));
                Button("Hidden", accessibilityLabel: "Hidden", visible: Bind(() => step.Value < 2));
                Button("Disabled", accessibilityLabel: "Disabled", enabled: Bind(() => step.Value < 3));
            });
        }));
        ui.Frames();
        Assert.Equal("Get", Focused(ui));

        step.Value = 1;
        ui.Frames();
        Assert.Equal("Done", Focused(ui));

        ui.Press(Key.Tab);
        Assert.Equal("Hidden", Focused(ui));
        step.Value = 2;
        ui.Frames();
        Assert.Equal("Done", Focused(ui));

        ui.Press(Key.Tab);
        Assert.Equal("Disabled", Focused(ui));
        step.Value = 3;
        ui.Frames();
        Assert.Equal("Done", Focused(ui));
    }

    // Apart, so no local of the test keeps the element alive.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void SetModal(WeakReference<Element> element)
    {
        Assert.True(element.TryGetTarget(out var target));
        target.IsModal = true;
    }
}
