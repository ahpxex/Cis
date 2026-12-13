using Cis.Platform;
using Cis.Platform.Headless;
using Cis.Reactive;
using Cis.Testing;
using Cis.UI.Testing;
using static Cis.UI.Markup;

namespace Cis.UI.Tests;

/// <summary>Navigation lists: a sidebar's places under headings, one stop for Tab, read as a list with the place shown selected.</summary>
public class NavigationListTests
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

    private static List<IAccessibilityNode> ChildrenOf(IAccessibilityNode node)
    {
        var children = new List<IAccessibilityNode>();
        node.GetChildren(children);
        return children;
    }

    private enum Place
    {
        Inbox,
        Drafts,
        Sent,
        Archive,
        Work,
        Travel,
    }

    private static NavigationList Places(Signal<Place> place, Signal<bool>? showTravel = null, Signal<bool>? archiveEnabled = null, Action? onChosen = null) =>
        NavigationList(accessibilityLabel: "Mailboxes", content: () =>
        {
            NavigationHeader("Mail");
            NavigationItem(place, Place.Inbox, "Inbox", icon: Icons.Download, count: 3, onChosen: onChosen);
            NavigationItem(place, Place.Drafts, "Drafts", icon: Icons.Document, onChosen: onChosen);
            NavigationItem(place, Place.Sent, "Sent", icon: Icons.Share, onChosen: onChosen);
            NavigationItem(place, Place.Archive, "Archive", icon: Icons.Folder, enabled: archiveEnabled ?? new Signal<bool>(true), onChosen: onChosen);
            NavigationHeader("Folders");
            NavigationItem(place, Place.Work, "Work", count: 12, onChosen: onChosen, content: () =>
                Icon(Icons.Folder, size: 12, padding: 3, cornerRadius: 5, background: Color.FromRgb(255, 149, 0), foreground: Colors.White));
            Show(() => showTravel?.Value ?? true, () =>
                NavigationItem(place, Place.Travel, "Travel", icon: Icons.Star, onChosen: onChosen));
        });

    /// <summary>A sidebar with headings, icons, a tile and counts: focused from the keyboard in light, unfocused in dark, at 2×.</summary>
    [Fact]
    public void Navigation_lists_draw_in_both_themes()
    {
        Element? light = null;
        void Sheet(Theme theme, Place shown) => StackPanel(padding: 12, width: 220, background: theme.Surface, theme: theme, content: () =>
            Places(new Signal<Place>(shown)));
        using var ui = new UIHarness(Window("Places", size: new Size(440, 300), content: () => StackPanel(orientation: Orientation.Horizontal, content: () =>
        {
            Sheet(Theme.Light, Place.Drafts);
            Sheet(Theme.Dark, Place.Work);
        })), TestSystemFonts.With(new HeadlessOptions { Scale = 2 }, TestSystemFonts.SansWeights));
        ui.Frames();
        light = ui.Window.Content!.GetChild(0).GetChild(0);
        Assert.True(ui.Press(Key.Tab));
        ui.Settle();
        Assert.Same(light, ui.Window.FocusedElement);
        Snapshot.Match(ui.View.Pixels, ui.View.PixelWidth, ui.View.PixelHeight, "navigation-lists");
    }

    [Fact]
    public void It_is_one_stop_for_Tab_and_the_arrows_choose_the_items_past_headings_and_disabled_or_hidden_ones()
    {
        var place = new Signal<Place>(Place.Inbox);
        var travel = new Signal<bool>(false);
        var archive = new Signal<bool>(false);
        var chosen = 0;
        using var ui = new UIHarness(Window("Places", size: new Size(300, 400), content: () => StackPanel(padding: 10, spacing: 10, content: () =>
        {
            Button("Before");
            Places(place, travel, archive, () => chosen++);
            Button("After");
        })));
        ui.Frames();
        Assert.True(ui.Press(Key.Tab));
        Assert.True(ui.Press(Key.Tab));
        var list = Assert.IsType<NavigationList>(ui.Window.FocusedElement);
        Assert.True(list.IsFocusVisible);

        ui.Press(Key.ArrowDown);
        Assert.Equal(Place.Drafts, place.Value);
        ui.Press(Key.ArrowDown);
        Assert.Equal(Place.Sent, place.Value);
        // Past the disabled archive and the heading.
        ui.Press(Key.ArrowDown);
        Assert.Equal(Place.Work, place.Value);
        // Travel is hidden: Work is the last.
        ui.Press(Key.ArrowDown);
        Assert.Equal(Place.Work, place.Value);
        ui.Press(Key.ArrowUp);
        Assert.Equal(Place.Sent, place.Value);
        ui.Press(Key.Home);
        Assert.Equal(Place.Inbox, place.Value);
        travel.Value = true;
        ui.Frames();
        ui.Press(Key.End);
        Assert.Equal(Place.Travel, place.Value);
        // Each move chose, but the one at the end that went nowhere.
        Assert.Equal(6, chosen);

        Assert.True(ui.Press(Key.Tab));
        Assert.IsType<Button>(ui.Window.FocusedElement);
    }

    /// <summary>
    /// Given a read and a write, the items show the place the read gives (none while it gives none of theirs, as an app
    /// searching shows no place) and choosing one goes through the write, the app's own step; a plain value, which the
    /// items couldn't share, is refused.
    /// </summary>
    [Fact]
    public void Given_a_read_and_a_write_choosing_goes_through_the_app_and_a_plain_value_is_refused()
    {
        var place = new Signal<Place>(Place.Inbox);
        var searching = new Signal<bool>(false);
        var written = new List<Place>();
        var shown = new Binding<Place?>(() => searching.Value ? null : place.Value, chosen =>
        {
            written.Add(chosen!.Value);
            searching.Value = false;
            place.Value = chosen.Value;
        });
        using var ui = new UIHarness(Window("Places", size: new Size(300, 300), content: () => StackPanel(padding: 10, content: () =>
            NavigationList(accessibilityLabel: "Mailboxes", content: () =>
            {
                NavigationItem(shown, Place.Inbox, "Inbox");
                NavigationItem(shown, Place.Sent, "Sent");
            }))));
        ui.Frames();
        Assert.True(ui.Driver.Find("Inbox", AccessibilityRole.ListItem).States.HasFlag(AccessibilityStates.Selected));
        searching.Value = true;
        ui.Frames();
        Assert.False(ui.Driver.Find("Inbox", AccessibilityRole.ListItem).States.HasFlag(AccessibilityStates.Selected));
        ui.Driver.Click("Sent", AccessibilityRole.ListItem);
        ui.Frames();
        Assert.Equal([Place.Sent], written);
        Assert.False(searching.Value);
        Assert.True(ui.Driver.Find("Sent", AccessibilityRole.ListItem).States.HasFlag(AccessibilityStates.Selected));

        var error = Assert.Throws<ArgumentException>(() => new UIHarness(Window("Places", content: () =>
            NavigationList(content: () => NavigationItem<Place>(Place.Inbox, Place.Inbox, "Inbox")))));
        Assert.Contains("share their selection", error.Message);
    }

    [Fact]
    public void A_press_chooses_at_once_and_focuses_the_list_without_a_ring()
    {
        var place = new Signal<Place>(Place.Inbox);
        using var ui = new UIHarness(Window("Places", size: new Size(300, 300), content: () => StackPanel(padding: 10, content: () => Places(place))));
        ui.Frames();
        var at = ui.Driver.PointOn(ui.Driver.Find("Sent", AccessibilityRole.ListItem));
        ui.Down(at.X, at.Y);
        Assert.Equal(Place.Sent, place.Value);
        ui.Up(at.X, at.Y);
        ui.Frames();
        var list = Assert.IsType<NavigationList>(ui.Window.FocusedElement);
        Assert.False(list.IsFocusVisible);
    }

    [Fact]
    public void It_reads_as_a_list_of_items_numbered_in_order_with_the_place_shown_selected()
    {
        var place = new Signal<Place>(Place.Drafts);
        var travel = new Signal<bool>(false);
        using var ui = new UIHarness(Window("Places", size: new Size(300, 300), content: () => StackPanel(padding: 10, content: () => Places(place, travel))));
        ui.Frames();
        var list = Assert.Single(Nodes(ui.View.Accessibility!), n => n.Role == AccessibilityRole.List);
        Assert.Equal("Mailboxes", list.Label);
        Assert.Equal(5, list.ItemCount);
        var children = ChildrenOf(list);
        Assert.Equal([AccessibilityRole.Text, AccessibilityRole.ListItem, AccessibilityRole.ListItem, AccessibilityRole.ListItem, AccessibilityRole.ListItem,
            AccessibilityRole.Text, AccessibilityRole.ListItem], children.Select(c => c.Role));
        var items = children.Where(c => c.Role == AccessibilityRole.ListItem).ToList();
        Assert.Equal(["Inbox, 3", "Drafts", "Sent", "Archive", "Work, 12"], items.Select(i => i.Label));
        Assert.Equal([0, 1, 2, 3, 4], items.Select(i => i.ItemIndex));
        Assert.Equal([false, true, false, false, false], items.Select(i => (i.States & AccessibilityStates.Selected) != 0));

        Assert.True(items[2].Perform(AccessibilityActions.Press));
        ui.Frames();
        Assert.Equal(Place.Sent, place.Value);
        Assert.Equal([false, false, true, false, false], items.Select(i => (i.States & AccessibilityStates.Selected) != 0));

        // An item shown later is numbered in its place: the ones after it move on.
        travel.Value = true;
        ui.Frames();
        list = Assert.Single(Nodes(ui.View.Accessibility!), n => n.Role == AccessibilityRole.List);
        Assert.Equal(6, list.ItemCount);
        Assert.Equal(5, ChildrenOf(list).Single(c => c.Label == "Travel").ItemIndex);
    }

    [Fact]
    public void Going_to_an_item_out_of_view_brings_it_into_view()
    {
        var place = new Signal<Place>(Place.Inbox);
        NavigationList? list = null;
        using var ui = new UIHarness(Window("Places", size: new Size(260, 120), content: () => ScrollView(content: () =>
            StackPanel(padding: 10, content: () => list = Places(place)))));
        ui.Frames();
        list!.Focus();
        ui.Press(Key.End);
        ui.Settle();
        Assert.Equal(Place.Travel, place.Value);
        var travel = ui.Driver.Find("Travel", AccessibilityRole.ListItem);
        Assert.True(travel.Bounds.Bottom <= 120 + 0.5f, $"Travel is at {travel.Bounds}");
    }
}
