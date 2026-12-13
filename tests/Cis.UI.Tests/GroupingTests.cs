using Cis.Graphics;
using Cis.Platform;
using Cis.Platform.Headless;
using Cis.Reactive;
using Cis.Testing;
using Cis.UI.Testing;
using static Cis.UI.Markup;

namespace Cis.UI.Tests;

/// <summary>The controls that group and set things apart: separators, cards, grouped rows of settings, badges.</summary>
public class GroupingTests
{
    private static List<IAccessibilityNode> Nodes(IAccessibilityTree tree)
    {
        var found = new List<IAccessibilityNode>();
        var children = new List<IAccessibilityNode>();
        tree.GetChildren(children);
        var pending = new Stack<IAccessibilityNode>(children);
        while (pending.TryPop(out var node))
        {
            found.Add(node);
            children.Clear();
            node.GetChildren(children);
            foreach (var child in children) pending.Push(child);
        }
        return found;
    }

    /// <summary>A settings group with a heading, rows of every kind, a hidden row and a note; badges; separators; a card; a disabled group: in both themes at 2×.</summary>
    [Fact]
    public void Groups_cards_badges_and_separators_draw_in_both_themes()
    {
        void Sheet(Theme theme) => StackPanel(spacing: 14, padding: 16, background: theme.Background, theme: theme, content: () =>
        {
            Group(header: "Updates", footer: "Beta versions come sooner, and may have problems.", content: () =>
            {
                FormRow("Automatic updates", description: "Download and install new versions as they come out.", content: () =>
                    CheckBox(true, style: CheckBoxStyle.Switch, accessibilityLabel: "Automatic updates"));
                FormRow("Hidden", visible: false);
                FormRow("Update channel", content: () => ComboBox(new Signal<string?>("Stable"), ["Stable", "Beta"], accessibilityLabel: "Update channel"));
                FormRow("Text size", content: () =>
                {
                    Label("A", fontSize: 11);
                    Slider(14, minimum: 10, maximum: 20, width: 100, accessibilityLabel: "Text size");
                    Label("A", fontSize: 18);
                });
            });
            StackPanel(orientation: Orientation.Horizontal, spacing: 8, content: () =>
            {
                Badge("3");
                Badge("New", style: BadgeStyle.Accent);
                Badge("Failed", style: BadgeStyle.Error);
                Badge("Off", enabled: false);
                Separator(orientation: Orientation.Vertical, margin: new Thickness(4, 0));
                Badge("Own", background: Color.FromRgb(52, 199, 89), foreground: Colors.White);
            });
            Separator();
            Card(content: () => StackPanel(spacing: 4, content: () =>
            {
                Label("A card", fontWeight: 600);
                Label("Things that belong together.", style: LabelStyle.Secondary);
            }));
            Group(enabled: false, content: () => FormRow("Disabled", description: "Dims with its group.", content: () => Button("Open")));
        });
        using var ui = new UIHarness(Window("Groups", size: new Size(420, 924), content: () => StackPanel(content: () =>
        {
            Sheet(Theme.Light);
            Sheet(Theme.Dark);
            // With every weight, so the heading and the badges are as bold as they really are.
        })), TestSystemFonts.With(new HeadlessOptions { Scale = 2 }, TestSystemFonts.SansWeights));
        ui.Frames();
        Snapshot.Match(ui.View.Pixels, ui.View.PixelWidth, ui.View.PixelHeight, "groups");
    }

    [Fact]
    public void A_separator_is_its_thickness_across_and_as_long_as_it_is_given_along()
    {
        Separator? across = null;
        Separator? down = null;
        using var ui = new UIHarness(Window("Separators", size: new Size(200, 100), content: () => StackPanel(content: () =>
        {
            across = Separator(thickness: 2);
            StackPanel(orientation: Orientation.Horizontal, height: 40, content: () =>
            {
                Label("Left");
                down = Separator(orientation: Orientation.Vertical);
                Label("Right");
            });
        })));
        ui.Frames();
        Assert.Equal(new Size(200, 2), across!.Bounds.Size);
        Assert.Equal(new Size(1, 40), down!.Bounds.Size);
        Assert.DoesNotContain(Nodes(ui.View.Accessibility!), node => node.Role == AccessibilityRole.Splitter);
    }

    [Fact]
    public void A_card_takes_the_themes_padding_and_corners_unless_it_has_its_own()
    {
        Card? plain = null;
        Card? own = null;
        Label? inPlain = null;
        using var ui = new UIHarness(Window("Cards", size: new Size(300, 200), content: () => StackPanel(spacing: 8, content: () =>
        {
            plain = Card(content: () => inPlain = Label("Plain"));
            own = Card(padding: 4, cornerRadius: 2, content: () => Label("Own"));
        })));
        ui.Frames();
        Assert.Equal(new Thickness(16), plain!.Padding);
        Assert.Equal(new CornerRadius(plain.Theme.CardCornerRadius), plain.CornerRadius);
        // Inside the padding and the point-wide edge, laid out as a border is.
        Assert.Equal(17, inPlain!.Bounds.X);
        Assert.Equal(new Thickness(4), own!.Padding);
        Assert.Equal(new CornerRadius(2), own.CornerRadius);
    }

    [Fact]
    public void A_groups_rows_are_a_point_apart_for_the_line_between_them_and_a_hidden_row_takes_its_gap_with_it()
    {
        var middleShown = new Signal<bool>(true);
        FormRow? first = null;
        FormRow? middle = null;
        FormRow? last = null;
        using var ui = new UIHarness(Window("Groups", size: new Size(320, 300), content: () => Group(content: () =>
        {
            first = FormRow("First");
            middle = FormRow("Middle", visible: middleShown);
            last = FormRow("Last");
        })));
        ui.Frames();
        Assert.Equal(first!.Bounds.Bottom + 1, middle!.Bounds.Y);
        Assert.Equal(middle.Bounds.Bottom + 1, last!.Bounds.Y);
        middleShown.Value = false;
        ui.Frames();
        Assert.Equal(first.Bounds.Bottom + 1, last.Bounds.Y);
    }

    [Fact]
    public void A_group_with_a_heading_reads_as_a_group_named_by_it_and_one_without_only_as_its_rows()
    {
        var header = new Signal<string>("");
        using var ui = new UIHarness(Window("Groups", size: new Size(320, 300), content: () => Group(header: header, footer: "A note.", content: () =>
            FormRow("Sounds", content: () => CheckBox(false, accessibilityLabel: "Sounds")))));
        ui.Frames();
        var nodes = Nodes(ui.View.Accessibility!);
        Assert.DoesNotContain(nodes, node => node.Role == AccessibilityRole.Group);
        Assert.Contains(nodes, node => node.Role == AccessibilityRole.Text && node.Label == "A note.");
        Assert.Contains(nodes, node => node.Role == AccessibilityRole.Text && node.Label == "Sounds");

        header.Value = "Alerts";
        ui.Frames();
        nodes = Nodes(ui.View.Accessibility!);
        var group = Assert.Single(nodes, node => node.Role == AccessibilityRole.Group);
        Assert.Equal("Alerts", group.Label);
        // The heading is the group's name, not read again as text of its own.
        Assert.DoesNotContain(nodes, node => node.Label == "Alerts" && node.Role == AccessibilityRole.Text);

        header.Value = "Quiet hours";
        ui.Frames();
        Assert.Equal("Quiet hours", Assert.Single(Nodes(ui.View.Accessibility!), node => node.Role == AccessibilityRole.Group).Label);

        header.Value = "";
        ui.Frames();
        Assert.DoesNotContain(Nodes(ui.View.Accessibility!), node => node.Role == AccessibilityRole.Group);
    }

    [Fact]
    public void A_groups_heading_and_note_show_only_when_it_has_them()
    {
        Group? group = null;
        using var ui = new UIHarness(Window("Groups", size: new Size(320, 300), content: () => StackPanel(content: () =>
            group = Group(content: () => FormRow("Row")))));
        ui.Frames();
        var bare = group!.Bounds.Height;
        group.Header = "Heading";
        group.Footer = "A note under the rows.";
        ui.Frames();
        Assert.True(group.Bounds.Height > bare + 20, $"Heading and note add to the group's height ({bare} → {group.Bounds.Height}).");
        group.Header = "";
        group.Footer = "";
        ui.Frames();
        Assert.Equal(bare, group.Bounds.Height);
    }

    [Fact]
    public void A_form_rows_description_wraps_beside_its_controls_which_keep_their_size()
    {
        FormRow? row = null;
        Button? button = null;
        using var ui = new UIHarness(Window("Rows", size: new Size(260, 300), content: () => StackPanel(content: () =>
            row = FormRow("Share usage data", description: "Help make the app better by sending anonymous statistics about how it is used.", content: () =>
                button = Button("Change")))));
        ui.Frames();
        // The button keeps its own width at the trailing end, inside the row's padding.
        Assert.Equal(row!.Bounds.Width - 16, button!.BoundsInWindow.Right);
        Assert.True(row.Bounds.Height > 60, $"The description wraps onto more lines ({row.Bounds.Height}).");
        Assert.Contains(Nodes(ui.View.Accessibility!), node => node.Role == AccessibilityRole.Button && node.Label == "Change");
    }

    [Fact]
    public void A_form_rows_title_and_description_follow_their_signals_and_an_empty_description_hides()
    {
        var description = new Signal<string>("");
        FormRow? row = null;
        using var ui = new UIHarness(Window("Rows", size: new Size(320, 200), content: () => StackPanel(content: () =>
            row = FormRow(Bind(() => description.Value.Length > 0 ? "Described" : "Plain"), description: description))));
        ui.Frames();
        var plain = row!.Bounds.Height;
        Assert.Equal("Plain", row.Title);
        description.Value = "What it does.";
        ui.Frames();
        Assert.Equal("Described", row.Title);
        Assert.True(row.Bounds.Height > plain);
        Assert.Contains(Nodes(ui.View.Accessibility!), node => node.Role == AccessibilityRole.Text && node.Label == "What it does.");
        description.Value = "";
        ui.Frames();
        Assert.Equal(plain, row.Bounds.Height);
    }

    [Fact]
    public void A_badge_reads_as_its_text_and_leaves_the_tree_while_it_has_none()
    {
        var text = new Signal<string>("3");
        using var ui = new UIHarness(Window("Badges", size: new Size(200, 100), content: () => StackPanel(content: () => Badge(text))));
        ui.Frames();
        Assert.Equal("3", Assert.Single(Nodes(ui.View.Accessibility!), node => node.Role == AccessibilityRole.Text).Label);
        text.Value = "12";
        ui.Frames();
        Assert.Equal("12", Assert.Single(Nodes(ui.View.Accessibility!), node => node.Role == AccessibilityRole.Text).Label);
        text.Value = "";
        ui.Frames();
        Assert.DoesNotContain(Nodes(ui.View.Accessibility!), node => node.Role == AccessibilityRole.Text);
        text.Value = "New";
        ui.Frames();
        Assert.Equal("New", Assert.Single(Nodes(ui.View.Accessibility!), node => node.Role == AccessibilityRole.Text).Label);
    }

    [Fact]
    public void A_badge_is_a_pill_around_its_smaller_bolder_text_colored_by_its_style()
    {
        Badge? neutral = null;
        Badge? accent = null;
        using var ui = new UIHarness(Window("Badges", size: new Size(200, 100), content: () => StackPanel(orientation: Orientation.Horizontal, verticalAlignment: Alignment.Start, content: () =>
        {
            neutral = Badge("3");
            accent = Badge("3", style: BadgeStyle.Accent);
        })));
        ui.Frames();
        Assert.Equal(neutral!.Bounds.Size, accent!.Bounds.Size);
        Assert.Equal(new CornerRadius(1000), neutral.CornerRadius);
        Assert.Equal((Brush?)neutral.Theme.SecondaryForeground, neutral.ContentForeground);
        Assert.Equal((Brush?)accent.Theme.AccentForeground, accent.ContentForeground);
        Assert.True(neutral.Bounds.Height < neutral.Theme.FontSize * 1.6f, $"A badge sits in a line of text ({neutral.Bounds.Height}).");
        // A foreground of its own takes the place of the style's.
        neutral.Foreground = Colors.White;
        Assert.Equal((Brush?)Colors.White, neutral.ContentForeground);
        Assert.Throws<ArgumentOutOfRangeException>(() => neutral.Style = (BadgeStyle)7);
    }

    /// <summary>Given less room than its text needs, a badge stays a line high and cuts its text with an ellipsis.</summary>
    [Fact]
    public void A_badge_given_too_little_room_stays_one_line_and_ends_its_text_in_an_ellipsis()
    {
        Badge? roomy = null;
        Badge? narrow = null;
        using var ui = new UIHarness(Window("Badges", size: new Size(200, 100), content: () => StackPanel(horizontalAlignment: Alignment.Start, content: () =>
        {
            roomy = Badge("Failed", style: BadgeStyle.Error, horizontalAlignment: Alignment.Start);
            narrow = Badge("Failed", style: BadgeStyle.Error, width: 30, horizontalAlignment: Alignment.Start);
        })));
        ui.Frames();
        Assert.Equal(roomy!.Bounds.Height, narrow!.Bounds.Height);
        var text = Assert.IsAssignableFrom<Label>(narrow.GetChild(0));
        Assert.True(text.IsTruncated);
        Assert.False(Assert.IsAssignableFrom<Label>(roomy.GetChild(0)).IsTruncated);
    }

    /// <summary>A page header with an action, facts in two columns, and an empty state with an icon and a button: in both themes at 2×.</summary>
    [Fact]
    public void Page_headers_key_value_lists_and_empty_states_draw_in_both_themes()
    {
        void Sheet(Theme theme) => StackPanel(spacing: 18, padding: 16, background: theme.Background, theme: theme, content: () =>
        {
            PageHeader("Library", subtitle: "Every book you have added, newest first.", content: () => Button("Add Books…", style: ButtonStyle.Accent));
            Card(content: () => KeyValueList(content: () =>
            {
                KeyValue("Author", value: "Edwin A. Abbott");
                KeyValue("Published", value: "1884");
                KeyValue("Subjects", value: "Mathematics, fiction, satire, geometry, Victorian society and its classes");
                KeyValue("Status", content: () => Badge("Finished", style: BadgeStyle.Accent, horizontalAlignment: Alignment.Start));
            }));
            Card(padding: 0, content: () => EmptyState(title: "No books yet", message: "Add EPUB books with “Add Books…”, or open one with Books.",
                icon: Icons.Document, content: () => Button("Add Books…")));
        });
        using var ui = new UIHarness(Window("Pages", size: new Size(420, 1012), content: () => StackPanel(content: () =>
        {
            Sheet(Theme.Light);
            Sheet(Theme.Dark);
        })), TestSystemFonts.With(new HeadlessOptions { Scale = 2 }, TestSystemFonts.SansWeights));
        ui.Frames();
        Snapshot.Match(ui.View.Pixels, ui.View.PixelWidth, ui.View.PixelHeight, "page-parts");
    }

    [Fact]
    public void A_key_value_lists_values_line_up_past_the_widest_key_which_wraps_past_two_fifths_of_the_width()
    {
        var longest = new Signal<string>("Published");
        var shown = new Signal<bool>(true);
        KeyValue? author = null;
        KeyValue? published = null;
        KeyValue? hidden = null;
        using var ui = new UIHarness(Window("Facts", size: new Size(300, 300), content: () => StackPanel(content: () =>
            KeyValueList(content: () =>
            {
                author = KeyValue("By", value: "Edwin A. Abbott");
                published = KeyValue(longest, value: "1884");
                hidden = KeyValue("A key wider than all the others", value: "Hidden", visible: Bind(() => !shown.Value));
            }))));
        ui.Frames();
        var authorValue = author!.Values.BoundsInWindow.X;
        Assert.Equal(authorValue, published!.Values.BoundsInWindow.X);
        Assert.Equal(published.KeyLabel.DesiredSize.Width + 12, authorValue, 0.5f);

        // The widest key grows: every row's value moves past it, though no row was given another size.
        longest.Value = "First published";
        ui.Frames();
        Assert.Equal(author.Values.BoundsInWindow.X, published.Values.BoundsInWindow.X);
        Assert.True(author.Values.BoundsInWindow.X > authorValue);

        // A key too wide is held to two fifths of the width and wraps; a hidden row doesn't count.
        shown.Value = false;
        ui.Frames();
        Assert.Equal((300 - 12) * 0.4f + 12, author.Values.BoundsInWindow.X, 0.5f);
        Assert.True(hidden!.KeyLabel.Bounds.Height > author.KeyLabel.Bounds.Height, "The long key wraps onto a second line.");
    }

    [Fact]
    public void An_empty_state_is_centered_in_its_room_and_its_actions_take_space_only_with_something_in_them()
    {
        var withAction = new Signal<bool>(false);
        EmptyState? empty = null;
        using var ui = new UIHarness(Window("Empty", size: new Size(400, 400), content: () =>
            empty = EmptyState(title: "No results", message: "Try other words.", content: () => Show(() => withAction.Value, () => Button("Clear Search")))));
        ui.Frames();
        var nodes = Nodes(ui.View.Accessibility!);
        Assert.Contains(nodes, node => node.Role == AccessibilityRole.Text && node.Label == "No results");
        Assert.Contains(nodes, node => node.Role == AccessibilityRole.Text && node.Label == "Try other words.");
        var stack = empty!.Children[0];
        var bare = stack.Bounds;
        Assert.Equal(200, bare.Y + (bare.Height / 2), 0.5f);
        Assert.Equal(200, bare.X + (bare.Width / 2), 0.5f);

        withAction.Value = true;
        ui.Frames();
        Assert.True(stack.Bounds.Height > bare.Height + 20);
        Assert.Contains(Nodes(ui.View.Accessibility!), node => node.Role == AccessibilityRole.Button && node.Label == "Clear Search");
        withAction.Value = false;
        ui.Frames();
        Assert.Equal(bare, stack.Bounds);
    }

    [Fact]
    public void A_page_headers_actions_sit_at_its_trailing_end_and_its_subtitle_shows_only_when_it_has_one()
    {
        var subtitle = new Signal<string>("");
        PageHeader? header = null;
        Button? add = null;
        using var ui = new UIHarness(Window("Header", size: new Size(400, 200), content: () => StackPanel(content: () =>
            header = PageHeader("Library", subtitle: subtitle, content: () => add = Button("Add")))));
        ui.Frames();
        Assert.Equal(400, add!.BoundsInWindow.Right, 0.01f);
        var bare = header!.Bounds.Height;
        subtitle.Value = "Every book you have added.";
        ui.Frames();
        Assert.True(header.Bounds.Height > bare);
        Assert.Contains(Nodes(ui.View.Accessibility!), node => node.Role == AccessibilityRole.Text && node.Label == "Every book you have added.");
        subtitle.Value = "";
        ui.Frames();
        Assert.Equal(bare, header.Bounds.Height);
    }
}
