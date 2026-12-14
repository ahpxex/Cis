using Cis.Graphics;
using Cis.Platform;
using Cis.Reactive;
using static Cis.UI.Markup;

namespace Cis.UI.Tests;

/// <summary>How the control functions build trees, and keep the parts that come and go (Show, For) in place.</summary>
public class MarkupTests
{
    /// <summary>Builds <paramref name="content"/> into a window and opens it with every frame checked.</summary>
    private static UIHarness Open(Content content, Size? size = null) =>
        new(Window("Test", size: size ?? new Size(300, 200), content: content));

    private static Element[] Children(Element element) => [.. Enumerable.Range(0, element.ChildCount).Select(element.GetChild)];

    private static string[] Texts(Element element) => [.. Children(element).Select(c => ((Label)c).Text)];

    [Fact]
    public void Control_functions_add_their_elements_in_order_and_build_their_blocks_into_them()
    {
        StackPanel? outer = null;
        Label? first = null;
        Box? box = null;
        using var ui = Open(() =>
        {
            outer = StackPanel(spacing: 4, content: () =>
            {
                first = Label("one");
                box = Box(padding: 2, content: () => Label("inside"));
                Label("three");
            });
        });
        ui.Frames();

        Assert.Same(outer, ui.Window.Content);
        Assert.Equal(4, outer!.Spacing);
        Assert.Equal([first!, box!, outer.GetChild(2)], Children(outer));
        Assert.Equal("inside", ((Label)box!.GetChild(0)).Text);
        Assert.Equal(new Thickness(2), box.Padding);
    }

    [Fact]
    public void A_label_written_into_a_builder_follows_what_it_reads_and_one_returning_a_string_still_binds_to_the_string_overload()
    {
        var page = new Signal<int>(1);
        var match = new Signal<string>("whale");
        Label? written = null, returned = null;
        using var ui = Open(() => StackPanel(content: () =>
        {
            written = Label(text =>
            {
                text.Append($"Page {page.Value} of {97} · ");
                text.Append(match.Value, 700);
            });
            returned = Label(() => $"Page {page.Value}");
        }));
        ui.Frames();
        Assert.Equal("Page 1 of 97 · whale", written!.Text);
        Assert.Equal(700, written.Layout!.Styles[^1].Style.Font.Weight);
        Assert.Equal("Page 1", returned!.Text);

        page.Value = 2;
        ui.Frames();
        Assert.Equal("Page 2 of 97 · whale", written.Text);
        Assert.Equal("Page 2", returned.Text);
        match.Value = "sea";
        ui.Frames();
        Assert.Equal("Page 2 of 97 · sea", written.Text);
        // A value that writes the same text changes nothing.
        page.Value = 2;
        Assert.Equal(0, ui.Frames());
    }

    [Fact]
    public void A_control_function_outside_a_block_says_where_it_has_to_be_called()
    {
        var error = Assert.Throws<InvalidOperationException>(() => Label("nowhere"));
        Assert.Contains("outside a content block", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_slot_for_one_element_refuses_a_second()
    {
        var error = Assert.Throws<InvalidOperationException>(() => Window("Test", content: () =>
        {
            Label("one");
            Label("two");
        }));
        Assert.Contains("one element", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_block_that_throws_leaves_the_next_block_building_where_it_should()
    {
        _ = Assert.Throws<FormatException>(() => Window("Test", content: () => StackPanel(content: () => throw new FormatException())));
        Assert.Throws<InvalidOperationException>(() => Label("nowhere"));
    }

    [Fact]
    public void Fixed_values_are_set_once_and_signals_bind()
    {
        var fade = new Signal<float>(0.5f);
        var tint = new Signal<Color>(Colors.Red);
        var name = new Signal<string>("Ada");
        var lines = new Signal<int>(2);
        var chosen = new Signal<bool>(false);
        Label? fixedLabel = null;
        Label? bound = null;
        Label? worked = null;
        using var ui = Open(() => StackPanel(content: () =>
        {
            fixedLabel = Label("fixed", opacity: 0.25f, background: Colors.Blue, accessibilitySelected: true);
            bound = Label(name, opacity: fade, background: tint, maxLines: lines, accessibilitySelected: chosen);
            worked = Label(() => $"Hello, {name.Value}!", maxLines: 1);
        }));
        ui.Frames();
        Assert.Equal((2, 1, 0), (bound!.MaxLines, worked!.MaxLines, fixedLabel!.MaxLines));
        lines.Value = 3;
        Assert.Equal(3, bound.MaxLines);
        Assert.Equal(0.25f, fixedLabel!.Opacity);
        Assert.Equal(Colors.Blue, fixedLabel.Background);
        Assert.Equal(("Ada", 0.5f, (Brush?)Colors.Red), (bound!.Text, bound.Opacity, bound.Background));
        Assert.Equal("Hello, Ada!", worked!.Text);
        Assert.Equal((true, false), (fixedLabel.IsAccessibilitySelected, bound.IsAccessibilitySelected));
        chosen.Value = true;
        Assert.True(bound.IsAccessibilitySelected);

        name.Value = "Grace";
        fade.Value = 1;
        tint.Value = Colors.Green;
        ui.Frames();
        Assert.Equal(("Grace", 1f, (Brush?)Colors.Green), (bound.Text, bound.Opacity, bound.Background));
        Assert.Equal("Hello, Grace!", worked.Text);
    }

    [Fact]
    public void The_shadow_parameter_takes_a_shadow_or_a_signal_of_one_and_default_casts_none()
    {
        var lifted = new Signal<bool>(true);
        var lift = new BoxShadow(Color.FromRgba(0, 0, 0, 60), 0, 6, 14);
        Element fixedBox = null!, boundBox = null!, noneBox = null!;
        using var ui = Open(() => StackPanel(spacing: 20, margin: 20, content: () =>
        {
            fixedBox = Box(width: 30, height: 20, shadow: lift);
            boundBox = Box(width: 30, height: 20, shadow: Bind(() => lifted.Value ? lift : default));
            noneBox = Box(width: 30, height: 20, shadow: default(BoxShadow));
        }));
        ui.Frames();
        Assert.Equal(lift, fixedBox.Shadow);
        Assert.Equal(lift, boundBox.Shadow);
        Assert.Null(noneBox.Shadow);
        lifted.Value = false;
        ui.Frames();
        Assert.Null(boundBox.Shadow);
    }

    [Fact]
    public void Layout_parameters_take_numbers_and_follow_signals_too()
    {
        var inset = new Signal<float>(4);
        var wide = new Signal<bool>(false);
        Box? box = null;
        Box? fixedBox = null;
        using var ui = Open(() => StackPanel(content: () =>
        {
            fixedBox = Box(width: 30, height: 10, margin: 2, padding: new Thickness(1, 2), cornerRadius: 3, borderWidth: 1,
                horizontalAlignment: Alignment.Start, clipToBounds: true);
            box = Box(
                width: Bind(() => wide.Value ? 120f : 60f), height: 20,
                padding: Bind(() => new Thickness(inset.Value, 0)),
                margin: Bind(() => new Thickness(0, inset.Value, 0, 0)),
                cornerRadius: Bind(() => new CornerRadius(inset.Value)),
                horizontalAlignment: Bind(() => wide.Value ? Alignment.Stretch : Alignment.End));
        }));
        ui.Frames();
        Assert.Equal((30f, new Thickness(2), new Thickness(1, 2), new CornerRadius(3), 1f, Alignment.Start, true),
            (fixedBox!.Width, fixedBox.Margin, fixedBox.Padding, fixedBox.CornerRadius, fixedBox.BorderWidth, fixedBox.HorizontalAlignment, fixedBox.ClipToBounds));
        Assert.Equal((60f, new Thickness(4, 0), new Thickness(0, 4, 0, 0), Alignment.End), (box!.Width, box.Padding, box.Margin, box.HorizontalAlignment));
        var top = box.Bounds.Y;

        inset.Value = 10;
        wide.Value = true;
        Assert.Equal(1, ui.Frames());
        Assert.Equal((120f, new Thickness(10, 0), new CornerRadius(10), Alignment.Stretch), (box.Width, box.Padding, box.CornerRadius, box.HorizontalAlignment));
        Assert.Equal(top + 6, box.Bounds.Y);
    }

    [Fact]
    public void A_bound_change_is_laid_out_in_one_frame_and_the_bindings_go_with_their_element()
    {
        var count = new Signal<int>(1);
        StackPanel? stack = null;
        Label? counter = null;
        Label? extra = null;
        using var ui = Open(() => stack = StackPanel(content: () =>
        {
            counter = Label(() => $"{count.Value} clicks", foreground: Bind(() => count.Value > 2 ? Colors.Red : Colors.Black));
            extra = Label("Shown above two", visible: Bind(() => count.Value > 2));
        }));
        ui.Frames();
        Assert.Equal("1 clicks", counter!.Text);
        Assert.Equal((Brush?)Colors.Black, counter.Foreground);
        Assert.False(extra!.IsVisible);
        var width = counter.DesiredSize.Width;

        count.Value = 30;
        Assert.Equal(1, ui.Frames());
        Assert.Equal("30 clicks", counter.Text);
        Assert.True(counter.DesiredSize.Width > width);
        Assert.Equal((Brush?)Colors.Red, counter.Foreground);
        Assert.True(extra.IsVisible);

        stack!.Remove(counter);
        counter.Dispose();
        count.Value = 1;
        Assert.Equal("30 clicks", counter.Text);
    }

    [Fact]
    public void A_foreground_reaches_the_text_in_the_subtree_that_has_none_of_its_own()
    {
        Label? inherits = null;
        Label? own = null;
        Label? inAccent = null;
        Label? inDimmed = null;
        using var ui = Open(() => StackPanel(foreground: Colors.Red, content: () =>
        {
            inherits = Label("inherits");
            own = Label("own", foreground: Colors.Blue);
            Button(style: ButtonStyle.Accent, content: () => inAccent = Label("accent"));
            Box(enabled: false, content: () => inDimmed = Label("dimmed"));
        }));
        ui.Frames();
        Assert.Equal(Colors.Red, inherits!.InheritedForeground);
        Assert.Equal(Colors.Blue, own!.InheritedForeground);
        // A control's pick for its content is nearer than the panel's foreground.
        Assert.Equal(ui.Window.Theme.AccentForeground, inAccent!.InheritedForeground);
        Assert.Equal(Colors.Red, inDimmed!.InheritedForeground);
    }

    [Fact]
    public void A_secondary_label_draws_in_the_themes_secondary_color_and_dims_with_what_holds_it()
    {
        var enabled = new Signal<bool>(true);
        var style = new Signal<LabelStyle>(LabelStyle.Secondary);
        Label? secondary = null;
        Label? own = null;
        Label? inAccent = null;
        Label? standard = null;
        using var ui = Open(() => StackPanel(foreground: Colors.Red, enabled: enabled, content: () =>
        {
            secondary = Label("secondary", style: style);
            own = Label("own", style: LabelStyle.Secondary, foreground: Colors.Blue);
            Button(style: ButtonStyle.Accent, content: () => inAccent = Label("accent", style: LabelStyle.Secondary));
            standard = Label("standard");
        }));
        ui.Frames();
        var theme = ui.Window.Theme;
        // Its own suggestion is nearer than the panel's foreground or an accent button's.
        Assert.Equal(theme.SecondaryForeground, secondary!.TextBrush);
        Assert.Equal(theme.SecondaryForeground, inAccent!.TextBrush);
        Assert.Equal(Colors.Blue, own!.TextBrush);
        Assert.Equal(Colors.Red, standard!.TextBrush);

        // Disabled, it gives way to the disabled color as inherited text does; a foreground of its own doesn't.
        enabled.Value = false;
        ui.Frames();
        Assert.Equal(theme.DisabledForeground, secondary.TextBrush);
        Assert.Equal(theme.DisabledForeground, standard.TextBrush);
        Assert.Equal(Colors.Blue, own.TextBrush);

        // The style follows its signal, and the theme.
        enabled.Value = true;
        style.Value = LabelStyle.Standard;
        ui.Frames();
        Assert.Equal(Colors.Red, secondary.TextBrush);
        style.Value = LabelStyle.Secondary;
        ui.Window.Theme = Theme.Dark;
        ui.Frames();
        Assert.Equal(Theme.Dark.SecondaryForeground, secondary.TextBrush);
    }

    [Fact]
    public void A_text_box_bound_to_a_signal_shows_it_and_sets_it()
    {
        var name = new Signal<string>("Ada");
        TextBox? bound = null;
        TextBox? own = null;
        using var ui = Open(() => StackPanel(content: () =>
        {
            bound = TextBox(name);
            own = TextBox("start");
        }));
        ui.Frames();
        Assert.Equal("Ada", bound!.Text);
        Assert.Equal("start", own!.Text);

        name.Value = "Grace";
        Assert.Equal("Grace", bound.Text);
        bound.Text = "Hopper";
        Assert.Equal("Hopper", name.Value);
        own.Text = "edited";
        Assert.Equal("Hopper", name.Value);
    }

    [Fact]
    public void A_text_box_setting_back_what_the_user_typed_keeps_the_caret_and_the_history()
    {
        var name = new Signal<string>("Ada");
        var submitted = new List<string>();
        TextBox? box = null;
        Label? shown = null;
        using var ui = Open(() => StackPanel(content: () =>
        {
            box = TextBox(name, placeholder: "Name", onSubmit: () => submitted.Add(name.Value));
            shown = Label(() => $"Hello, {name.Value}");
        }));
        ui.Frames();
        Assert.Equal(("Ada", "Name"), (box!.Text, box.Placeholder));

        box.Focus();
        ui.Press(Key.ArrowLeft);
        ui.View.SendText("n");
        Assert.Equal("Adna", name.Value);
        Assert.Equal(TextRange.Caret(3), box.Selection);
        ui.View.SendText("!");
        ui.Press(Key.Z, KeyModifiers.Control);
        Assert.Equal("Ada", name.Value);
        ui.Press(Key.Enter);
        Assert.Equal(["Ada"], submitted);
        ui.Frames();
        Assert.Equal("Hello, Ada", shown!.Text);

        // The app setting the signal sets the box, as a new text with no history.
        name.Value = "Grace";
        Assert.Equal("Grace", box.Text);
        Assert.False(box.CanUndo);
    }

    [Fact]
    public void A_grid_places_children_in_the_cells_they_name()
    {
        Label? a = null;
        Label? b = null;
        Grid? grid = null;
        using var ui = Open(() => grid = Grid(columns: [Auto, Fill(), Fill(2)], rows: [Auto, Auto], content: () =>
        {
            a = Label("a", row: 1, column: 2);
            b = Label("b", row: 0, column: 0, columnSpan: 3);
        }));
        ui.Frames();
        Assert.Equal(new GridCell(1, 2), grid!.GetCell(a!));
        Assert.Equal(new GridCell(0, 0, ColumnSpan: 3), grid.GetCell(b!));
        Assert.Equal([GridLength.Auto, GridLength.Fill(1), GridLength.Fill(2)], grid.Columns);
    }

    [Fact]
    public void A_cell_outside_a_grid_is_an_error()
    {
        var error = Assert.Throws<InvalidOperationException>(() => Window("Test", content: () => StackPanel(content: () => Label("a", row: 1))));
        Assert.Contains("Grid", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Show_puts_its_branch_between_the_same_siblings_however_often_it_empties()
    {
        var shown = new Signal<bool>(false);
        StackPanel? panel = null;
        using var ui = Open(() => panel = StackPanel(content: () =>
        {
            Label("before");
            Show(() => shown.Value, () =>
            {
                Label("a");
                Label("b");
            });
            Label("after");
        }));
        ui.Frames();
        Assert.Equal(["before", "after"], Texts(panel!));

        shown.Value = true;
        ui.Frames();
        Assert.Equal(["before", "a", "b", "after"], Texts(panel!));

        shown.Value = false;
        ui.Frames();
        Assert.Equal(["before", "after"], Texts(panel!));

        shown.Value = true;
        ui.Frames();
        Assert.Equal(["before", "a", "b", "after"], Texts(panel!));
    }

    [Fact]
    public void OnCleanup_runs_when_what_the_block_built_goes_wherever_it_was_built()
    {
        var items = new Signal<int[]>([1, 2, 3]);
        var page = new Signal<string>("a");
        var log = new List<string>();
        var ui = Open(() => StackPanel(content: () =>
        {
            OnCleanup(() => log.Add("window"));
            For(() => items.Value, item =>
            {
                OnCleanup(() => log.Add($"item {item}"));
                Label($"{item}");
            });
            Switch(() => page.Value, p =>
            {
                OnCleanup(() => log.Add($"page {p}"));
                Label(p);
            });
            Box(content: () => OnCleanup(() => log.Add("box")));
        }));
        ui.Frames();
        Assert.Empty(log);

        items.Value = [1, 3];
        Assert.Equal(["item 2"], log);
        page.Value = "b";
        Assert.Equal(["item 2", "page a"], log);
        ui.Frames();

        // Closing the window disposes everything built in it.
        ui.Dispose();
        Assert.Equal(7, log.Count);
        Assert.Equal(["box", "item 1", "item 3", "page b", "window"], log[2..].Order());
    }

    [Fact]
    public void OnCleanup_outside_a_block_throws_rather_than_tie_the_cleanup_to_another_scope()
    {
        Assert.Throws<InvalidOperationException>(() => OnCleanup(() => { }));
        Action? handler = null;
        using var ui = Open(() => handler = () => OnCleanup(() => { }));
        ui.Frames();
        Assert.Throws<InvalidOperationException>(handler!);
    }

    [Fact]
    public void Show_disposes_the_branch_it_leaves_with_the_state_and_bindings_made_in_it()
    {
        var loggedIn = new Signal<bool>(true);
        var name = new Signal<string>("Ada");
        var cleanups = 0;
        var reads = 0;
        Label? greeting = null;
        using var ui = Open(() => Show(() => loggedIn.Value,
            then: () =>
            {
                Reactive.Reactive.OnCleanup(() => cleanups++);
                greeting = Label(() =>
                {
                    reads++;
                    return $"Hello, {name.Value}";
                });
            },
            otherwise: () => Label("Signed out")));
        ui.Frames();
        Assert.Same(greeting, ui.Window.Content);

        loggedIn.Value = false;
        ui.Frames();
        Assert.Equal(1, cleanups);
        Assert.True(greeting!.IsDisposed);
        Assert.Equal("Signed out", ((Label)ui.Window.Content!).Text);

        // The disposed branch's binding is gone: changing what it read reads nothing.
        var before = reads;
        name.Value = "Grace";
        Assert.Equal(before, reads);
    }

    [Fact]
    public void A_branch_reading_a_signal_while_it_is_built_is_not_rebuilt_when_that_signal_changes()
    {
        var shown = new Signal<bool>(true);
        var start = new Signal<string>("draft");
        var builds = 0;
        using var ui = Open(() => Show(() => shown.Value, () =>
        {
            builds++;
            TextBox(start.Value);
        }));
        ui.Frames();
        start.Value = "changed";
        ui.Frames();
        Assert.Equal(1, builds);
    }

    [Fact]
    public void A_button_can_remove_the_branch_it_is_in()
    {
        var open = new Signal<bool>(true);
        using var ui = Open(() => StackPanel(content: () =>
        {
            Show(() => open.Value, () => Button("Close", onClick: () => open.Value = false));
            Label("rest");
        }));
        ui.Frames();
        ui.Click(10, 10);
        ui.Frames();
        var panel = ui.Window.Content!;
        Assert.Equal(["rest"], Texts(panel));
    }

    [Fact]
    public void Pointer_and_focus_parameters_reach_the_element_and_a_label_with_a_handler_takes_the_pointer()
    {
        var log = new List<string>();
        Label? label = null;
        TextBox? box = null;
        using var ui = Open(() => StackPanel(content: () =>
        {
            label = Label("Item", height: 20,
                onPointerDown: e => log.Add($"down {e.ClickCount}"),
                onPointerMove: e => log.Add("move"),
                onPointerUp: e => log.Add("up"));
            box = TextBox("", onGotFocus: () => log.Add("got"), onLostFocus: () => log.Add("lost"));
        }));
        ui.Frames();
        // A label hits nothing of itself, but one with a handler takes the pointer.
        Assert.Same(label, ui.Window.HitTest(new Point(5, 5)));
        ui.Click(5, 5);
        ui.Click(5, 5, clicks: 2);
        ui.Move(6, 6);
        Assert.Equal(["down 1", "up", "down 2", "up", "move"], log);

        log.Clear();
        ui.Press(Key.Tab);
        Assert.Same(box, ui.Window.FocusedElement);
        // A press moves focus before it goes to what it hit.
        ui.Click(5, 5);
        Assert.Null(ui.Window.FocusedElement);
        Assert.Equal(["got", "lost", "down 1", "up"], log.Where(e => e != "move"));
    }

    [Fact]
    public void Auto_focus_focuses_once_the_outermost_block_is_built_and_the_last_asking_wins()
    {
        var editing = new Signal<bool>(false);
        TextBox? first = null;
        TextBox? second = null;
        TextBox? editor = null;
        using var ui = Open(() => StackPanel(content: () =>
        {
            first = TextBox("one", autoFocus: true);
            second = TextBox("two", autoFocus: true);
            Show(() => editing.Value, () => editor = TextBox("edit", autoFocus: true));
        }));
        // Asked while the window was being built, before it showed: the window holds it for when it does.
        Assert.Same(second, ui.Window.FocusedElement);
        ui.Frames();
        Assert.True(second!.IsFocused);

        // A branch built later focuses when it is built.
        editing.Value = true;
        Assert.Same(editor, ui.Window.FocusedElement);
        Assert.True(editor!.IsFocused);
        Assert.False(first!.IsFocused);
        // Gone, it leaves focus with nobody.
        editing.Value = false;
        Assert.Null(ui.Window.FocusedElement);

        // What can't take focus when the block ends doesn't get it, and a block that throws asks for nothing.
        var hidden = new Signal<bool>(false);
        TextBox? unseen = null;
        using var other = Open(() => StackPanel(content: () => unseen = TextBox("x", autoFocus: true, visible: hidden)));
        Assert.Null(other.Window.FocusedElement);
        Assert.Throws<InvalidOperationException>(() => Open(() =>
        {
            TextBox("y", autoFocus: true);
            throw new InvalidOperationException("broken block");
        }));
        using var third = Open(() => Label("no focus here"));
        Assert.Null(third.Window.FocusedElement);
        GC.KeepAlive(unseen);
    }

    /// <summary>
    /// Double-click a label to edit it in place: the press that asks for the editor removes the label it went down on,
    /// Enter and leaving commit, Escape cancels, and none of it runs twice.
    /// </summary>
    [Fact]
    public void A_label_double_clicked_turns_into_an_editor_that_commits_on_Enter_or_leaving_and_cancels_on_Escape()
    {
        var title = new Signal<string>("Milk");
        var editing = new Signal<bool>(false);
        var commits = 0;
        using var ui = Open(() => StackPanel(content: () =>
        {
            Show(() => editing.Value,
                () =>
                {
                    var draft = new Signal<string>(title.Peek());
                    void Commit()
                    {
                        // Leaving after Enter or Escape finds the editor already closed.
                        if (!editing.Peek()) return;
                        commits++;
                        title.Value = draft.Peek();
                        editing.Value = false;
                    }
                    TextBox(draft, autoFocus: true, height: 30, onSubmit: Commit, onCancel: () => editing.Value = false, onLostFocus: Commit);
                },
                () => Label(() => title.Value, height: 30, onPointerDown: e =>
                {
                    if (e.ClickCount != 2) return;
                    editing.Value = true;
                    e.Handled = true;
                }));
            Button("Elsewhere");
        }));
        ui.Frames();

        ui.Click(5, 5);
        Assert.False(editing.Value);
        ui.Click(5, 5, clicks: 2);
        Assert.True(editing.Value);
        var editor = Assert.IsType<TextBox>(ui.Window.FocusedElement);
        ui.Frames();
        ui.View.SendText(" and eggs");
        Assert.True(ui.Press(Key.Enter));
        Assert.Equal(("Milk and eggs", 1), (title.Value, commits));
        Assert.False(editor.IsFocused);
        ui.Frames();

        // Escape leaves the title as it was.
        ui.Click(5, 5, clicks: 2);
        ui.View.SendText("!");
        Assert.True(ui.Press(Key.Escape));
        Assert.Equal(("Milk and eggs", 1), (title.Value, commits));
        ui.Frames();

        // Pressing elsewhere commits: focus leaves the editor before the press reaches the button.
        ui.Click(5, 5, clicks: 2);
        ui.View.SendText("?");
        ui.Click(5, 45);
        Assert.Equal(("Milk and eggs?", 2), (title.Value, commits));
        Assert.False(editing.Value);
        ui.Frames();
        // So does the window losing the platform's focus.
        ui.Click(5, 5, clicks: 2);
        ui.View.SendText("!");
        ui.View.SetFocus(false);
        Assert.Equal(("Milk and eggs?!", 3), (title.Value, commits));
        ui.View.SetFocus(true);
        ui.Frames();
    }

    /// <summary>A row that shows its button while the pointer is over it, the way a list shows a row's actions.</summary>
    [Fact]
    public void A_row_shows_a_button_while_the_pointer_is_over_it()
    {
        var hovered = new Signal<bool>(false);
        Button? delete = null;
        using var ui = Open(() => StackPanel(content: () =>
        {
            Grid(height: 40, columns: [Fill(), Auto], onPointerEnter: () => hovered.Value = true, onPointerLeave: () => hovered.Value = false,
                content: () =>
                {
                    Label("Milk", verticalAlignment: Alignment.Center);
                    delete = Button("Delete", column: 1, visible: hovered);
                });
            Label("Below", height: 40);
        }));
        ui.Frames();
        Assert.False(delete!.IsVisible);

        // Anywhere in the row, even where nothing is drawn.
        ui.Move(100, 20);
        Assert.True(hovered.Value);
        ui.Frames();
        Assert.True(delete.IsVisible);
        var center = delete.BoundsInWindow.Center;
        ui.Move(center.X, center.Y);
        Assert.True(delete.IsPointerOver);
        Assert.True(hovered.Value);
        ui.Move(10, 60);
        Assert.False(hovered.Value);
        ui.Frames();
        Assert.False(delete.IsVisible);
    }

    /// <summary>
    /// A list that moves its selection with the arrow keys: keys bubble up from what has focus (or the window's content
    /// with nothing focused), and reach a handler around a text box before the box makes them edits.
    /// </summary>
    [Fact]
    public void Key_handlers_see_keys_bubbling_from_focus_before_a_text_box_uses_them()
    {
        var selected = new Signal<int>(0);
        var typed = new Signal<string>("");
        var ups = 0;
        using var ui = Open(() => StackPanel(
            onKeyDown: e =>
            {
                if (e.Key == Key.ArrowDown) selected.Value++;
                else if (e.Key == Key.ArrowUp) selected.Value--;
                else return;
                e.Handled = true;
            },
            onKeyUp: e => ups++,
            content: () =>
            {
                Label(() => $"Item {selected.Value}");
                TextBox(typed, height: 30);
            }));
        ui.Frames();

        // Nothing focused: keys go to the content.
        Assert.True(ui.Press(Key.ArrowDown));
        Assert.True(ui.Press(Key.ArrowDown));
        Assert.Equal((2, 2), (selected.Value, ups));
        Assert.False(ui.Press(Key.Space));

        // Inside a text box, the handler sees Up first and takes it; keys it leaves are the box's.
        ui.Click(10, 35);
        ui.View.SendText("ab");
        Assert.True(ui.Press(Key.ArrowUp));
        Assert.Equal(1, selected.Value);
        Assert.True(ui.Press(Key.Backspace));
        Assert.Equal("a", typed.Value);
    }

    /// <summary>
    /// A window-wide handler takes shortcuts by the platform's modifier, and leaves keys to a text box that has focus.
    /// </summary>
    [Theory]
    [InlineData(KeyBindingStyle.Pc, KeyModifiers.Control, KeyModifiers.Meta)]
    [InlineData(KeyBindingStyle.Apple, KeyModifiers.Meta, KeyModifiers.Control)]
    public void Key_handlers_know_the_platforms_shortcut_modifier_and_whether_text_input_is_active(
        KeyBindingStyle keyBindings, KeyModifiers shortcut, KeyModifiers other)
    {
        var made = 0;
        var redone = 0;
        var seen = new List<(Key Key, bool TextInput)>();
        var typed = new Signal<string>("");
        using var ui = new UIHarness(Window("Test", size: new Size(300, 200), content: () => StackPanel(
            onKeyDown: e =>
            {
                seen.Add((e.Key, e.IsTextInputActive));
                if (e.IsShortcut(Key.N)) made++;
                else if (e.IsShortcut(Key.Z, KeyModifiers.Shift)) redone++;
                else return;
                e.Handled = true;
            },
            content: () =>
            {
                Button("Go");
                TextBox(typed, height: 30);
            })), new Platform.Headless.HeadlessOptions { KeyBindings = keyBindings });
        ui.Frames();
        Assert.Equal(keyBindings, ui.Window.KeyBindings);

        Assert.True(ui.Press(Key.N, shortcut));
        Assert.False(ui.Press(Key.N, other));
        Assert.False(ui.Press(Key.N, shortcut | KeyModifiers.Shift));
        Assert.True(ui.Press(Key.Z, shortcut | KeyModifiers.Shift));
        Assert.Equal((1, 1), (made, redone));
        Assert.All(seen, key => Assert.False(key.TextInput));

        // On a button the keys are the window's still; in the text box, the box takes text.
        ui.Click(10, 15);
        _ = ui.Press(Key.ArrowDown);
        Assert.False(seen[^1].TextInput);
        ui.Click(10, 45);
        _ = ui.Press(Key.ArrowDown);
        Assert.True(seen[^1].TextInput);
        Assert.True(ui.Press(Key.N, shortcut));
        Assert.Equal(2, made);
    }

    [Fact]
    public void A_buttons_style_can_follow_state()
    {
        var chosen = new Signal<int>(0);
        Button? all = null;
        Button? done = null;
        using var ui = Open(() => StackPanel(orientation: Orientation.Horizontal, content: () =>
        {
            all = Button("All", style: Bind(() => chosen.Value == 0 ? ButtonStyle.Accent : ButtonStyle.Standard), onClick: () => chosen.Value = 0);
            done = Button("Done", style: Bind(() => chosen.Value == 1 ? ButtonStyle.Accent : ButtonStyle.Standard), onClick: () => chosen.Value = 1);
        }));
        ui.Frames();
        Assert.Equal(ButtonStyle.Accent, all!.Style);
        Assert.Equal(ButtonStyle.Standard, done!.Style);
        var at = done.BoundsInWindow;
        ui.Click(at.X + 5, at.Y + 5);
        Assert.Equal(ButtonStyle.Standard, all.Style);
        Assert.Equal(ButtonStyle.Accent, done.Style);
        ui.Frames();
    }

    [Fact]
    public void Switch_builds_for_the_value_between_its_siblings_and_again_only_when_it_changes()
    {
        var page = new Signal<int>(0);
        var shade = new Signal<float>(1);
        var builds = new List<int>();
        using var ui = Open(() => StackPanel(content: () =>
        {
            Label("before");
            Switch(() => page.Value % 3, p =>
            {
                builds.Add(p);
                switch (p)
                {
                    case 0:
                        Label("zero", opacity: shade);
                        break;
                    case 1:
                        Label("one");
                        Label("one more");
                        break;
                }
            });
            Label("after");
        }));
        ui.Frames();
        var panel = ui.Window.Content!;
        Assert.Equal(["before", "zero", "after"], Texts(panel));
        var zero = (Label)panel.GetChild(1);
        Assert.Equal(1, shade.ObserverCount);

        page.Value = 1;
        Assert.Equal(["before", "one", "one more", "after"], Texts(panel));
        // What was built for the old value is disposed, with its bindings.
        Assert.True(zero.IsDisposed);
        Assert.Equal(0, shade.ObserverCount);
        // A value the function gives as before builds nothing.
        page.Value = 4;
        Assert.Equal([0, 1], builds);
        // Nothing built is nothing in place, and it comes back between the same siblings.
        page.Value = 2;
        Assert.Equal(["before", "after"], Texts(panel));
        page.Value = 0;
        Assert.Equal(["before", "zero", "after"], Texts(panel));
        Assert.Equal([0, 1, 2, 0], builds);
        ui.Frames();
    }

    [Fact]
    public void Show_in_a_grid_puts_its_branch_in_the_cell_it_names()
    {
        var shown = new Signal<bool>(false);
        Grid? grid = null;
        using var ui = Open(() => grid = Grid(columns: [Fill(), Fill()], content: () =>
        {
            Label("left", column: 0);
            Show(() => shown.Value, () => Label("right", column: 1));
        }));
        shown.Value = true;
        ui.Frames();
        Assert.Equal(new GridCell(0, 1), grid!.GetCell(grid.GetChild(1)));
    }

    private sealed record Item(int Id, string Name);

    [Fact]
    public void For_keeps_what_it_built_for_items_that_stay_and_moves_it_with_them()
    {
        var items = new Signal<IReadOnlyList<Item>>([new(1, "a"), new(2, "b"), new(3, "c")]);
        var builds = new List<string>();
        StackPanel? panel = null;
        using var ui = Open(() => panel = StackPanel(content: () =>
        {
            Label("header");
            For(() => items.Value, item =>
            {
                builds.Add(item.Name);
                Label(item.Name);
            }, key: item => item.Id);
            Label("footer");
        }));
        ui.Frames();
        Assert.Equal(["header", "a", "b", "c", "footer"], Texts(panel!));
        var b = panel!.GetChild(2);

        // Reordered, one gone, one new in the middle.
        items.Value = [new(3, "c"), new(4, "d"), new(2, "b")];
        ui.Frames();
        Assert.Equal(["header", "c", "d", "b", "footer"], Texts(panel));
        Assert.Same(b, panel.GetChild(3));
        Assert.Equal(["a", "b", "c", "d"], builds);

        items.Value = [];
        ui.Frames();
        Assert.Equal(["header", "footer"], Texts(panel));
        Assert.True(b.IsDisposed);

        items.Value = [new(5, "e")];
        ui.Frames();
        Assert.Equal(["header", "e", "footer"], Texts(panel));
    }

    /// <summary>
    /// A lazy sequence reads its items' signals only as it is enumerated: what it reads then updates the list as much
    /// as what the function itself reads.
    /// </summary>
    [Fact]
    public void For_follows_what_a_lazy_sequence_reads_as_it_is_enumerated()
    {
        var done = new[] { new Signal<bool>(false), new Signal<bool>(true), new Signal<bool>(false) };
        StackPanel? panel = null;
        using var ui = Open(() => panel = StackPanel(content: () =>
            For(() => Enumerable.Range(0, done.Length).Where(i => !done[i].Value), i => Label($"{i}"))));
        ui.Frames();
        Assert.Equal(["0", "2"], Texts(panel!));

        done[0].Value = true;
        ui.Frames();
        Assert.Equal(["2"], Texts(panel!));
        done[1].Value = false;
        ui.Frames();
        Assert.Equal(["1", "2"], Texts(panel!));
    }

    [Fact]
    public void For_refuses_two_items_with_one_key()
    {
        var error = Assert.Throws<InvalidOperationException>(() => Window("Test", content: () => StackPanel(content: () =>
            For(Enumerable.Range(1, 3), i => Label($"{i}"), key: i => i % 2))));
        Assert.Contains("key", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_virtual_list_builds_each_row_it_needs_from_its_template()
    {
        VirtualList? list = null;
        using var ui = Open(() => list = VirtualList(1000, rowHeight: 20, template: index => Label(() => $"Item {index.Value}")), new Size(200, 100));
        ui.Frames();
        Assert.Equal(1000, list!.Count);
        Assert.Contains("Item 0", Labels(list));
        list.ScrollBy(0, 200);
        ui.Frames();
        Assert.Contains("Item 10", Labels(list));
        Assert.DoesNotContain("Item 0", Labels(list));

        static IEnumerable<string> Labels(Element element) =>
            Children(element).SelectMany(c => c is Label { IsVisible: true } label ? [label.Text] : Labels(c));
    }

    [Fact]
    public void A_window_follows_its_theme_and_drops_its_bindings_when_it_closes()
    {
        var dark = new Signal<bool>(false);
        var name = new Signal<string>("Ada");
        var reads = 0;
        var contentReads = 0;
        var window = Window("Test", theme: Bind(() =>
        {
            reads++;
            return dark.Value ? Theme.Dark : Theme.Light;
        }), content: () => Label(() =>
        {
            contentReads++;
            return name.Value;
        }));
        using var ui = new UIHarness(window);
        ui.Frames();
        Assert.Same(Theme.Light, window.Theme);
        dark.Value = true;
        Assert.Same(Theme.Dark, window.Theme);

        var openReads = contentReads;
        name.Value = "Bea";
        Assert.Equal(openReads + 1, contentReads);

        window.Close();
        var before = reads;
        dark.Value = false;
        Assert.Equal(before, reads);
        // What the content block bound goes too, though the state it read outlives the window.
        var contentBefore = contentReads;
        name.Value = "Grace";
        Assert.Equal(contentBefore, contentReads);
    }

    [Fact]
    public void Use_theme_is_the_theme_of_the_block_and_follows_the_window_and_the_nearest_theme_parameter()
    {
        IReadOnlySignal<Theme>? top = null;
        IReadOnlySignal<Theme>? inDark = null;
        IReadOnlySignal<Theme>? afterDark = null;
        var nested = new Signal<Theme>(Theme.Dark);
        using var ui = Open(() => StackPanel(content: () =>
        {
            top = UseTheme();
            Box(theme: nested, content: () => inDark = UseTheme());
            afterDark = UseTheme();
        }));
        ui.Frames();
        Assert.Same(Theme.Light, top!.Value);
        Assert.Same(Theme.Dark, inDark!.Value);
        Assert.Same(Theme.Light, afterDark!.Value);

        // The window's theme set by assignment reaches the blocks that inherit it, as a signal they can bind to.
        var surfaces = new List<Color>();
        using var effect = new Effect(() => surfaces.Add(top.Value.Surface));
        ui.Window.Theme = Theme.Dark;
        Assert.Same(Theme.Dark, top.Value);
        Assert.Equal([Theme.Light.Surface, Theme.Dark.Surface], surfaces);
        nested.Value = Theme.Light;
        Assert.Same(Theme.Light, inDark.Value);
    }

    [Fact]
    public void Themed_values_follow_the_theme_of_the_block_and_what_else_they_read()
    {
        var chosen = new Signal<bool>(false);
        Label? plain = null;
        Box? box = null;
        Label? inDark = null;
        using var ui = Open(() => StackPanel(content: () =>
        {
            plain = Label("Due", foreground: Themed(t => t.SecondaryForeground));
            box = Box(background: Themed(t => chosen.Value ? t.Accent : t.Surface),
                // Its own theme is its content's: the box's colors come from the block it is in.
                theme: Theme.Dark, content: () => inDark = Label("In dark", foreground: Themed(Secondary)));
        }));
        ui.Frames();
        Assert.Equal(Brush.Solid(Theme.Light.SecondaryForeground), plain!.Foreground);
        Assert.Equal(Brush.Solid(Theme.Light.Surface), box!.Background);
        Assert.Equal(Brush.Solid(Theme.Dark.SecondaryForeground), inDark!.Foreground);

        chosen.Value = true;
        Assert.Equal(Brush.Solid(Theme.Light.Accent), box.Background);
        ui.Window.Theme = Theme.Dark;
        Assert.Equal(Brush.Solid(Theme.Dark.SecondaryForeground), plain.Foreground);
        Assert.Equal(Brush.Solid(Theme.Dark.Accent), box.Background);
        ui.Frames();

        static Color Secondary(Theme theme) => theme.SecondaryForeground;
    }

    [Fact]
    public void Parts_built_later_are_built_in_the_theme_of_the_block_they_were_declared_in()
    {
        var shown = new Signal<bool>(false);
        IReadOnlySignal<Theme>? inBranch = null;
        var rowThemes = new List<Theme>();
        using var ui = Open(() => StackPanel(theme: Theme.Dark, content: () =>
        {
            Show(() => shown.Value, () => inBranch = UseTheme());
            VirtualList(3, rowHeight: 20, template: index =>
            {
                rowThemes.Add(UseTheme().Value);
                Label("row");
            });
        }), new Size(200, 100));
        ui.Frames();
        Assert.NotEmpty(rowThemes);
        Assert.All(rowThemes, theme => Assert.Same(Theme.Dark, theme));
        shown.Value = true;
        Assert.Same(Theme.Dark, inBranch!.Value);
    }

    [Fact]
    public void Use_window_is_the_window_a_block_is_built_for_also_in_parts_built_later()
    {
        var shown = new Signal<bool>(false);
        Window? top = null;
        Window? inBox = null;
        Window? inBranch = null;
        var rowWindows = new List<Window>();
        var items = new Signal<int[]>([1]);
        var itemWindows = new List<Window>();
        using var ui = Open(() => StackPanel(content: () =>
        {
            top = UseWindow();
            Box(content: () => inBox = UseWindow());
            Show(() => shown.Value, () => inBranch = UseWindow());
            For(() => items.Value, item =>
            {
                itemWindows.Add(UseWindow());
                Label($"item {item}");
            });
            VirtualList(3, rowHeight: 20, template: index =>
            {
                rowWindows.Add(UseWindow());
                Label("row");
            });
        }), new Size(200, 100));
        ui.Frames();
        Assert.Same(ui.Window, top);
        Assert.Same(ui.Window, inBox);
        Assert.NotEmpty(rowWindows);
        Assert.All(rowWindows, window => Assert.Same(ui.Window, window));
        shown.Value = true;
        Assert.Same(ui.Window, inBranch);
        items.Value = [1, 2];
        Assert.Equal(2, itemWindows.Count);
        Assert.All(itemWindows, window => Assert.Same(ui.Window, window));

        // Content built straight into an element made apart isn't built for a window.
        var apart = new StackPanel();
        var error = Assert.Throws<InvalidOperationException>(() => Builder.FillPanel(apart, () => UseWindow(), new Signal<Theme>(Theme.Light)));
        Assert.Contains("isn't built for a window", error.Message);
        Assert.Throws<InvalidOperationException>(() => UseWindow());
    }

    [Fact]
    public void Use_theme_outside_a_block_says_where_it_has_to_be_called()
    {
        var error = Assert.Throws<InvalidOperationException>(() => UseTheme());
        Assert.Contains("content block", error.Message);
    }

    [Fact]
    public void A_clock_counts_frame_time_while_it_runs_and_a_paint_reading_it_draws_again()
    {
        var running = new Signal<bool>(true);
        var drawn = new List<(float Time, Size Size)>();
        Clock? clock = null;
        using var ui = Open(() => clock = Clock(running: running, content: time =>
            Paint(width: 20, height: 10, draw: (context, size) =>
            {
                drawn.Add((time.Value, size));
                context.FillRectangle(new Rect(0, 0, size.Width, size.Height), Colors.Red);
            })));
        // The first frame starts the clock; the next ones move it by the time between them.
        ui.Platform.RenderFrames();
        ui.Platform.AdvanceTime(TimeSpan.FromMilliseconds(500));
        ui.Platform.RenderFrames();
        Assert.Equal(0.5f, clock!.Time.Value, 3);
        Assert.Equal([(0f, new Size(20, 10)), (0.5f, new Size(20, 10))], drawn);
        Assert.True(ui.View.IsFrameRequested);

        // Stopped, it stands still and lets the window go idle.
        running.Value = false;
        ui.Platform.AdvanceTime(TimeSpan.FromSeconds(1));
        ui.Frames();
        Assert.Equal(0.5f, clock.Time.Value, 3);
        Assert.False(ui.View.IsFrameRequested);
        // Nor is it among what runs every frame: the window has nothing to say asks for frames.
        Assert.DoesNotContain("Clock", ui.Window.DescribeFrameRequests(), StringComparison.Ordinal);

        // Started again, it resumes from where it stood, not from the time that passed meanwhile.
        running.Value = true;
        Assert.True(ui.View.IsFrameRequested);
        ui.Platform.AdvanceTime(TimeSpan.FromSeconds(2));
        ui.Platform.RenderFrames();
        ui.Platform.AdvanceTime(TimeSpan.FromMilliseconds(250));
        ui.Platform.RenderFrames();
        Assert.Equal(0.75f, clock.Time.Value, 3);
        Assert.Equal(0.75f, drawn[^1].Time, 3);
        Assert.Contains("Clock", ui.Window.DescribeFrameRequests(), StringComparison.Ordinal);
    }

    [Fact]
    public void A_clock_asks_for_no_frames_once_it_leaves_the_window()
    {
        var shown = new Signal<bool>(true);
        using var ui = Open(() => StackPanel(content: () => Show(() => shown.Value, () => Clock(content: time => Label(() => $"{time.Value}")))));
        ui.Platform.RenderFrames();
        Assert.True(ui.View.IsFrameRequested);
        shown.Value = false;
        ui.Frames();
        Assert.False(ui.View.IsFrameRequested);
    }

    /// <summary>
    /// A clock driving a drawing that changes every frame (a gradient that sweeps, a shadow, a faded rounded clip):
    /// once warm, a frame of it (counting time, redrawing the paint, composing, rendering) allocates nothing.
    /// </summary>
    /// <remarks>
    /// A path under a transform that changes every frame (a turning shape) is left out: it misses the mask cache each
    /// frame and allocates (see the roadmap, 1.9), and its test is the gallery's drawing page.
    /// </remarks>
    [Fact]
    public void A_clock_driving_a_paint_allocates_nothing_once_warm()
    {
        using var ui = new UIHarness(Window("Test", size: new Size(400, 200), content: () =>
            Clock(content: time => Paint(height: 150, draw: (context, size) =>
            {
                var t = time.Value;
                var card = new Rect(10, 10, 200, 120);
                var radius = new CornerRadius(14);
                context.DrawBoxShadow(card, radius, new BoxShadow(Color.FromRgba(0, 0, 0, 60), 0, 6, 14));
                context.FillRectangle(card, Brush.LinearGradient(new Point(10, 10), new Point(210, 130 * (0.5f + (0.5f * MathF.Sin(t)))),
                    Colors.Red, Colors.Blue), radius);
                using (context.PushClip(new Rect(230, 10, 150, 120), radius))
                using (context.PushOpacity(0.5f + (0.4f * MathF.Sin(t))))
                {
                    context.FillCircle(new Point(305, 70), 50, Brush.RadialGradient(new Point(290, 55), 60, Colors.White, Colors.Green));
                }
            }))), checkFrames: false);
        void Frames(int count)
        {
            for (var i = 0; i < count; i++)
            {
                ui.Platform.AdvanceTime(ui.Platform.Options.RefreshInterval);
                if (ui.Platform.RenderFrames() != 1) throw new InvalidOperationException("The clock didn't produce a frame.");
            }
        }
        Frames(200);
        Assert.Equal(0, Cis.Testing.Allocations.Measure(() => Frames(120)));
    }

    /// <summary>
    /// A two-way binding that sets a control raises the app's handler (a slider the app's signal moves reports the
    /// change): the handler runs as an event handler does, not as part of the binding. What it reads doesn't run the
    /// binding again, and what it builds is the app's: not disposed when the binding runs again, and not kept alive by
    /// the binding once the app disposes it.
    /// </summary>
    [Fact]
    public void Handlers_a_binding_raises_run_as_the_apps_and_not_as_part_of_the_binding()
    {
        var level = new Signal<double>(1);
        var other = new Signal<int>(0);
        var evaluations = 0;
        var built = new List<Label>();
        var weak = new List<WeakReference<Element>>();
        using var ui = Open(() => Slider(
            new Binding<double>(() => { evaluations++; return level.Value; }, v => level.Value = v),
            maximum: 10,
            onValueChanged: _ =>
            {
                _ = other.Value;
                Build(built, weak);
            }));
        ui.Frames();
        // (Built, the slider also reads the value once more, to send back one it holds in its place.)
        var start = evaluations;

        level.Value = 2;
        Assert.Equal(start + 1, evaluations);
        // (Counted, not taken with Assert.Single: a debug build would keep what that returns alive to the end.)
        Assert.True(built.Count == 1);
        // What the handler read is not the binding's.
        other.Value = 1;
        Assert.Equal(start + 1, evaluations);
        // What it built outlives the binding's next run.
        level.Value = 3;
        Assert.Equal(2, built.Count);
        Assert.False(AnyDisposed(built));
        // Disposed by the app, it goes, though the slider and its binding live on.
        DisposeAll(built);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Assert.All(weak, w => Assert.False(w.TryGetTarget(out _)));
        ui.Frames();

        // A check box's binding the same.
        var done = new Signal<bool>(false);
        var made = new List<Label>();
        using var other2 = Open(() => CheckBox(done, onCheckedChanged: _ => made.Add(new Label("made"))));
        other2.Frames();
        done.Value = true;
        done.Value = false;
        Assert.Equal(2, made.Count);
        Assert.False(AnyDisposed(made));
    }

    /// <summary>
    /// A read and a write: the write runs for the user's changes only, not when the value read is shown, so one that
    /// does more than store it (toggles something, starts a request) isn't run again by its own effect; the app's
    /// handler still hears every change.
    /// </summary>
    [Fact]
    public void A_bindings_write_runs_for_the_users_changes_and_not_for_the_value_it_read()
    {
        var picking = new Signal<bool>(false);
        var toggles = 0;
        var heard = new List<bool>();
        ToggleButton? button = null;
        using var ui = Open(() => button = ToggleButton(new Binding<bool>(() => picking.Value, _ =>
        {
            toggles++;
            picking.Value = !picking.Peek();
        }), text: "Pick", onCheckedChanged: heard.Add));
        ui.Frames();

        // The app turns it on: shown, and heard, but not toggled back off.
        picking.Value = true;
        ui.Frames();
        Assert.True(button!.IsChecked);
        Assert.Equal(0, toggles);
        Assert.Equal([true], heard);

        // The user presses it: the write runs once, and the value it sets shows.
        var at = button.BoundsInWindow.Center;
        ui.Click(at.X, at.Y);
        ui.Frames();
        Assert.Equal(1, toggles);
        Assert.False(picking.Value);
        Assert.False(button.IsChecked);
        Assert.Equal([true, false], heard);
    }

    /// <summary>
    /// A write that refuses the user's change (the system wouldn't open the app at login) or keeps another value leaves
    /// the control showing what the binding reads, though that didn't change; one that keeps the change, the change.
    /// </summary>
    [Fact]
    public void A_control_shows_what_its_bindings_write_left_when_that_isnt_the_users_change()
    {
        var on = new Signal<bool>(false);
        var refuse = true;
        var writes = 0;
        CheckBox? box = null;
        using var ui = Open(() => box = CheckBox(new Binding<bool>(() => on.Value, v =>
        {
            writes++;
            if (!refuse) on.Value = v;
        }), text: "Open at login"));
        ui.Frames();

        var at = box!.BoundsInWindow.Center;
        ui.Click(at.X, at.Y);
        ui.Frames();
        Assert.Equal(1, writes);
        Assert.False(box.IsChecked);

        refuse = false;
        ui.Click(at.X, at.Y);
        ui.Frames();
        Assert.Equal(2, writes);
        Assert.True(on.Value);
        Assert.True(box.IsChecked);

        // A slider's binding (its bounds and step bound with it) the same: the write kept another value.
        var level = new Signal<double>(2);
        Slider? slider = null;
        using var other = Open(() => slider = Slider(new Binding<double>(() => level.Value, v => level.Value = Math.Min(v, 5)), maximum: 10));
        other.Frames();
        slider!.Value = 8;
        other.Frames();
        Assert.Equal(5, level.Value);
        Assert.Equal(5, slider.Value);
        slider.Value = 9;
        other.Frames();
        Assert.Equal(5, slider.Value);
    }

    /// <summary>
    /// A text box whose write keeps another text (in capitals) or refuses one (past a limit) shows what it kept, once
    /// text input's commit is done (it holds the text it gave till then): a new text, the caret at its end.
    /// </summary>
    [Fact]
    public void A_text_box_shows_the_text_its_bindings_write_kept()
    {
        var code = new Signal<string>("AB");
        TextBox? box = null;
        using var ui = Open(() => box = TextBox(new Binding<string>(() => code.Value, v =>
        {
            if (v.Length <= 4) code.Value = v.ToUpperInvariant();
        })));
        ui.Frames();
        box!.Focus();
        ui.Press(Key.End);
        ui.View.SendText("c");
        Assert.Equal("ABC", code.Value);
        Assert.Equal("ABc", box.Text);
        ui.Frames();
        Assert.Equal("ABC", box.Text);
        Assert.Equal(TextRange.Caret(3), box.Selection);

        ui.View.SendText("d");
        ui.Frames();
        ui.View.SendText("e");
        Assert.Equal("ABCDe", box.Text);
        ui.Frames();
        Assert.Equal("ABCD", code.Value);
        Assert.Equal("ABCD", box.Text);
        Assert.Equal(TextRange.Caret(4), box.Selection);

        // Composing: the composed text stands through the input method's call; the text kept then replaces it, which
        // ends the composition.
        code.Value = "";
        ui.Frames();
        ui.View.SendComposition("x", TextRange.Caret(1));
        Assert.Equal("x", box.Text);
        ui.Frames();
        Assert.Equal("X", box.Text);
    }

    /// <summary>
    /// A value the control can't hold (a number past a number box's bound) becomes the one it holds, which goes back
    /// through the binding once, so the app's value and the control's agree.
    /// </summary>
    [Fact]
    public void A_value_the_control_cant_hold_comes_back_as_the_one_it_holds()
    {
        var amount = new Signal<double>(5);
        var writes = new List<double>();
        NumberBox? box = null;
        using var ui = Open(() => box = NumberBox(new Binding<double>(() => amount.Value, v =>
        {
            writes.Add(v);
            amount.Value = v;
        }), maximum: 100));
        ui.Frames();
        Assert.Empty(writes);

        amount.Value = 200;
        ui.Frames();
        Assert.Equal(100, box!.Value);
        Assert.Equal(100, amount.Value);
        Assert.Equal([100.0], writes);

        // A signal the same.
        var level = new Signal<double>(5);
        using var other = Open(() => NumberBox(level, maximum: 10));
        other.Frames();
        level.Value = 50;
        other.Frames();
        Assert.Equal(10, level.Value);
    }

    // Apart, so that no local of the test (kept alive to its end in a debug build) holds a label.
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static bool AnyDisposed(List<Label> labels) => labels.Any(l => l.IsDisposed);

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static void DisposeAll(List<Label> labels)
    {
        foreach (var label in labels) label.Dispose();
        labels.Clear();
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static void Build(List<Label> built, List<WeakReference<Element>> weak)
    {
        var label = new Label("made");
        built.Add(label);
        weak.Add(new WeakReference<Element>(label));
    }

    /// <summary>
    /// An element a block built, disposed by the app while the element it was built into lives, is let go of: the
    /// parent owned it only to dispose it along with itself.
    /// </summary>
    [Fact]
    public void An_element_a_block_built_and_the_app_disposed_is_collected_while_its_parent_lives()
    {
        StackPanel? panel = null;
        using var ui = Open(() => panel = StackPanel(content: () =>
        {
            Label("a");
            Label("b");
        }));
        ui.Frames();
        var weak = DisposeFirstChild(panel!);
        ui.Frames();
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Assert.False(weak.TryGetTarget(out _));
        Assert.Equal(1, panel!.ChildCount);
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static WeakReference<Element> DisposeFirstChild(Element panel)
    {
        var first = panel.GetChild(0);
        first.Dispose();
        return new WeakReference<Element>(first);
    }
}
