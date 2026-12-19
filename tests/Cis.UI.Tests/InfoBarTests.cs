using Cis.Platform;
using Cis.Reactive;
using Cis.Testing;
using static Cis.UI.Markup;

namespace Cis.UI.Tests;

/// <summary>Bars in the page that say how things stand: tinted by their style, closed by the app or the user, read out as they open.</summary>
public class InfoBarTests
{
    [Fact]
    public void A_bar_reads_as_a_group_named_by_its_title_holding_its_message_and_buttons_or_by_its_message_alone()
    {
        using var ui = new UIHarness(Window("Bars", size: new Size(420, 260), content: () => StackPanel(padding: 16, spacing: 12, content: () =>
        {
            InfoBar(title: "You're offline", message: "Changes are kept here until you're back.", closable: true,
                content: () => Button("Retry"));
            InfoBar(message: "A new version is ready.");
        })));
        ui.Frames();
        var titled = ui.Driver.Find("You're offline", AccessibilityRole.Group);
        var children = new List<IAccessibilityNode>();
        titled.GetChildren(children);
        Assert.Equal(["Changes are kept here until you're back.", "Retry", "Close"], children.Select(node => node.Label));

        // Untitled, its message is its name, and isn't read again.
        var plain = ui.Driver.Find("A new version is ready.", AccessibilityRole.Group);
        var inside = new List<IAccessibilityNode>();
        plain.GetChildren(inside);
        Assert.Empty(inside);
    }

    [Fact]
    public void Its_close_button_closes_it_sets_the_signal_back_and_focus_goes_on_to_what_comes_after()
    {
        var open = new Signal<bool>(true);
        var closed = 0;
        using var ui = new UIHarness(Window("Bars", size: new Size(420, 260), content: () => StackPanel(padding: 16, spacing: 12, content: () =>
        {
            InfoBar(title: "You're offline", isOpen: open, closable: true, onClosed: () => closed++);
            Button("After");
        })));
        ui.Frames();
        var after = ui.Driver.Find("After").Bounds;
        ui.Press(Key.Tab);
        Assert.Equal("Close", ui.Driver.Focused()?.Label);
        ui.Press(Key.Space);
        ui.Frames();
        Assert.False(open.Peek());
        Assert.Equal(1, closed);
        Assert.Equal("After", ui.Driver.Focused()?.Label);
        // Closed, it takes no room: what came after moves up into its place.
        Assert.True(ui.Driver.Find("After").Bounds.Y < after.Y);
        Assert.False(ui.Driver.Has("You're offline"));

        // The app opens it again; closing it from the app doesn't call what the button calls.
        open.Value = true;
        ui.Frames();
        Assert.True(ui.Driver.Has("You're offline"));
        open.Value = false;
        ui.Frames();
        Assert.Equal(1, closed);
    }

    [Fact]
    public void Opened_in_a_window_it_is_read_out_and_built_open_it_isnt()
    {
        var open = new Signal<bool>(false);
        var error = new Signal<bool>(true);
        using var ui = new UIHarness(Window("Bars", size: new Size(420, 260), content: () => StackPanel(padding: 16, spacing: 12, content: () =>
        {
            InfoBar(title: "Already here", message: "Built open.");
            InfoBar(title: "Couldn't sync", message: "Check your connection.", style: NoticeStyle.Error, isOpen: open);
            InfoBar(message: "Up to date.", style: NoticeStyle.Success, isOpen: error);
        })));
        ui.Frames();
        Assert.Empty(ui.View.Announcements);
        open.Value = true;
        ui.Frames();
        Assert.Equal([("Couldn't sync: Check your connection.", AnnouncementPriority.Assertive)], ui.View.Announcements);
        error.Value = false;
        ui.Frames();
        error.Value = true;
        ui.Frames();
        Assert.Equal(("Up to date.", AnnouncementPriority.Polite), ui.View.Announcements[^1]);
    }

    [Fact]
    public void Opened_where_it_doesnt_show_it_isnt_read_out()
    {
        var open = new Signal<bool>(false);
        var shown = new Signal<bool>(false);
        using var ui = new UIHarness(Window("Bars", size: new Size(420, 200), content: () => StackPanel(padding: 16, visible: shown, content: () =>
            InfoBar(title: "Couldn't sync", isOpen: open))));
        ui.Frames();
        open.Value = true;
        ui.Frames();
        Assert.Empty(ui.View.Announcements);
    }

    [Fact]
    public void Being_open_and_being_visible_are_apart_closed_it_is_hidden_whatever_the_app_set()
    {
        var open = new Signal<bool>(true);
        var visible = new Signal<bool>(true);
        using var ui = new UIHarness(Window("Bars", size: new Size(420, 200), content: () => StackPanel(padding: 16, content: () =>
            InfoBar(title: "You're offline", isOpen: open, closable: true, visible: visible))));
        ui.Frames();
        ui.Driver.Click("Close");
        ui.Frames();
        Assert.False(open.Peek());
        Assert.True(visible.Peek());
        var bar = (InfoBar)((StackPanel)ui.Window.Content!).GetChild(0);
        Assert.False(bar.IsVisible);
        Assert.Equal(0, bar.DesiredSize.Height);

        // Hidden by the app, opening it doesn't show it; shown by the app again, it is.
        visible.Value = false;
        open.Value = true;
        ui.Frames();
        Assert.False(bar.IsVisible);
        visible.Value = true;
        ui.Frames();
        Assert.True(bar.IsVisible);
        Assert.True(ui.Driver.Has("You're offline"));
    }

    [Fact]
    public void A_narrow_bar_folds_its_message_and_keeps_its_buttons_inside()
    {
        using var ui = new UIHarness(Window("Bars", size: new Size(240, 260), content: () => StackPanel(padding: 8, content: () =>
            InfoBar(title: "Storage almost full", message: "Free some space so new books can be downloaded.", style: NoticeStyle.Warning, closable: true,
                content: () => Button("Manage")))));
        ui.Frames();
        Assert.Empty(ui.Window.AuditLayout());
    }

    /// <summary>
    /// One of each style: with a title and an action, closable, folding a long message; in a high contrast theme of the
    /// system's (High Contrast Black), in its colors alone, untinted and edged in its text color.
    /// </summary>
    [Theory]
    [InlineData("light")]
    [InlineData("dark")]
    [InlineData("high-contrast")]
    public void Bars_draw_in_both_themes(string scheme)
    {
        var theme = scheme switch
        {
            "dark" => Theme.Dark,
            "high-contrast" => Theme.HighContrast(ContrastThemes.Black),
            _ => Theme.Light,
        };
        using var ui = new UIHarness(Window("Bars", size: new Size(480, 360), theme: theme, content: () =>
            StackPanel(padding: 16, spacing: 10, content: () =>
            {
                InfoBar(title: "A new version is ready", message: "Restart to use it.", content: () => Button("Restart"));
                InfoBar(message: "Your library is backed up.", style: NoticeStyle.Success);
                InfoBar(title: "Storage almost full", message: "Free some space so new books can be downloaded.", style: NoticeStyle.Warning, closable: true);
                InfoBar(title: "Couldn't sync", message: "The server didn't answer. Your changes are kept on this Mac and sent once it's back.",
                    style: NoticeStyle.Error, closable: true);
            })));
        ui.Frames();
        Snapshot.Match(ui.View.Pixels, ui.View.PixelWidth, ui.View.PixelHeight, $"info-bars-{scheme}");
    }
}
