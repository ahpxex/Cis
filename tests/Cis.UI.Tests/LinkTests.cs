using Cis.Platform;
using Cis.Reactive;
using Cis.Testing;
using static Cis.UI.Markup;

namespace Cis.UI.Tests;

/// <summary>Words that take the user somewhere: the app's handler, then the URL in the system's app for it.</summary>
public class LinkTests
{
    private static readonly Uri s_site = new("https://example.com/books");

    private static (UIHarness Ui, Link Link) Make(Uri? url, Action? onClick = null, Theme? theme = null, bool enabled = true)
    {
        var ui = new UIHarness(Window("Links", size: new Size(320, 140), theme: theme is { } given ? (Prop<Theme>?)given : null, content: () =>
            StackPanel(padding: 16, spacing: 12, content: () =>
            {
                Button("Before");
                Link("Read the guide", url: url, onClick: onClick, enabled: enabled, horizontalAlignment: Alignment.Start);
            })));
        ui.Frames();
        return (ui, (Link)((Panel)ui.Window.Content!).GetChild(1));
    }

    [Fact]
    public void A_press_runs_the_app_s_handler_and_then_opens_the_url()
    {
        var heard = new List<string>();
        var (ui, link) = Make(s_site, onClick: () => heard.Add($"click, {heard.Count} opened before"));
        using var _ = ui;
        var center = link.BoundsInWindow.Center;
        ui.Click(center.X, center.Y);
        Assert.Equal(["click, 0 opened before"], heard);
        Assert.Equal([s_site], ui.Platform.OpenedUrls);

        ui.Press(Key.Tab, KeyModifiers.Shift);
        ui.Press(Key.Tab);
        Assert.Equal("Read the guide", ui.Driver.Focused()?.Label);
        ui.Press(Key.Enter);
        ui.Press(Key.Space);
        Assert.Equal(3, heard.Count);
        Assert.Equal([s_site, s_site, s_site], ui.Platform.OpenedUrls);
    }

    [Fact]
    public void A_link_without_a_url_only_runs_the_handler()
    {
        var clicks = 0;
        var (ui, link) = Make(null, onClick: () => clicks++);
        using var _ = ui;
        var center = link.BoundsInWindow.Center;
        ui.Click(center.X, center.Y);
        Assert.Equal(1, clicks);
        Assert.Empty(ui.Platform.OpenedUrls);
    }

    [Fact]
    public void A_press_that_takes_the_link_away_still_opens_its_url()
    {
        var shown = new Signal<bool>(true);
        using var ui = new UIHarness(Window("Links", size: new Size(320, 140), content: () =>
            StackPanel(padding: 16, content: () =>
                Show(() => shown.Value, () => Link("Once", url: s_site, onClick: () => shown.Value = false)))));
        ui.Frames();
        ui.Driver.Click("Once", AccessibilityRole.Link);
        ui.Frames();
        Assert.False(ui.Driver.Has("Once"));
        Assert.Equal([s_site], ui.Platform.OpenedUrls);
    }

    [Fact]
    public void It_reads_as_a_link_named_by_its_words_that_assistive_technology_presses()
    {
        var (ui, _) = Make(s_site);
        using var __ = ui;
        var node = ui.Driver.Find("Read the guide", AccessibilityRole.Link);
        Assert.True(node.Actions.HasFlag(AccessibilityActions.Press));
        Assert.True(node.Perform(AccessibilityActions.Press));
        Assert.Equal([s_site], ui.Platform.OpenedUrls);
    }

    [Fact]
    public void The_pointer_is_a_pointing_hand_over_an_enabled_link_only()
    {
        var (ui, link) = Make(s_site);
        using (ui)
        {
            var center = link.BoundsInWindow.Center;
            ui.Move(center.X, center.Y);
            ui.Frames();
            Assert.Equal(PointerCursor.PointingHand, ui.View.Cursor);
        }

        var (disabled, off) = Make(s_site, enabled: false);
        using (disabled)
        {
            var center = off.BoundsInWindow.Center;
            disabled.Move(center.X, center.Y);
            disabled.Frames();
            Assert.NotEqual(PointerCursor.PointingHand, disabled.View.Cursor);
            disabled.Click(center.X, center.Y);
            Assert.Empty(disabled.Platform.OpenedUrls);
        }
    }

    [Fact]
    public void A_relative_url_is_refused()
    {
        var link = new Link("Here");
        Assert.Throws<ArgumentException>(() => link.Url = new Uri("guide/1", UriKind.Relative));
        Assert.Null(link.Url);
    }

    /// <summary>A link alone with focus, one underlined in a line of text, and a disabled one.</summary>
    [Theory]
    [InlineData("light")]
    [InlineData("dark")]
    public void Links_draw_in_both_themes(string scheme)
    {
        using var ui = new UIHarness(Window("Links", size: new Size(360, 140), theme: scheme == "dark" ? Theme.Dark : Theme.Light, content: () =>
            StackPanel(padding: 16, spacing: 12, content: () =>
            {
                Link("Read the guide", url: s_site, horizontalAlignment: Alignment.Start);
                StackPanel(orientation: Orientation.Horizontal, spacing: 4, content: () =>
                {
                    Label("Books come from");
                    Link("Standard Ebooks", url: s_site, underlined: true);
                    Label("and others.");
                });
                Link("Not yet", url: s_site, enabled: false, horizontalAlignment: Alignment.Start);
            })));
        ui.Frames();
        ui.Press(Key.Tab);
        ui.Frames();
        Assert.Equal("Read the guide", ui.Driver.Focused()?.Label);
        Snapshot.Match(ui.View.Pixels, ui.View.PixelWidth, ui.View.PixelHeight, $"link-{scheme}");
    }
}
