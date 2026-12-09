using Cis.Platform;
using Cis.Platform.Headless;

namespace Cis.UI.Tests;

/// <summary>How a theme set on an element themes its subtree, alongside the window's.</summary>
public class ThemeTests
{
    private static readonly Theme s_large = Theme.Light with { FontSize = 28, ControlPadding = new Thickness(30, 10) };

    [Fact]
    public void An_elements_theme_reaches_its_subtree_and_nothing_else_and_clearing_it_inherits_again()
    {
        var themedLabel = new Label("Text");
        var button = new Button("Go");
        var themed = new StackPanel { themedLabel, button };
        var plainLabel = new Label("Text");
        var plain = new TestBox(10, 10, Colors.Red);
        using var ui = new UIHarness(new StackPanel { themed, plainLabel, plain }, new Size(300, 300));
        ui.Frames();
        var small = plainLabel.DesiredSize;
        var buttonSize = button.DesiredSize;
        Assert.Equal(small, themedLabel.DesiredSize);
        var renders = plain.Renders;

        themed.Theme = s_large;
        ui.Frames();
        Assert.Same(s_large, button.Theme);
        Assert.Same(Theme.Light, plainLabel.Theme);
        Assert.InRange(themedLabel.DesiredSize.Width, small.Width * 1.9f, small.Width * 2.1f);
        Assert.Equal(small, plainLabel.DesiredSize);
        Assert.Equal(new Thickness(30, 10), button.Padding);
        Assert.True(button.DesiredSize.Width > buttonSize.Width + 30);
        // What is outside the themed subtree isn't drawn again.
        Assert.Equal(renders, plain.Renders);

        // The window's theme doesn't reach past an element's own.
        ui.Window.Theme = Theme.Dark;
        ui.Frames();
        Assert.Same(s_large, themedLabel.Theme);
        Assert.Same(Theme.Dark, plainLabel.Theme);

        themed.ClearTheme();
        ui.Frames();
        Assert.Same(Theme.Dark, button.Theme);
        Assert.Equal(small, themedLabel.DesiredSize);
        Assert.Equal(buttonSize, button.DesiredSize);
    }

    [Fact]
    public void An_element_moved_under_a_themed_one_takes_its_theme_and_moved_out_leaves_it()
    {
        var label = new Label("Text");
        var themed = new Box { Theme = s_large };
        var plain = new Box { label };
        using var ui = new UIHarness(new StackPanel { themed, plain }, new Size(300, 300));
        ui.Frames();
        var small = label.DesiredSize;

        plain.Remove(label);
        themed.Add(label);
        ui.Frames();
        Assert.Same(s_large, label.Theme);
        Assert.InRange(label.DesiredSize.Width, small.Width * 1.9f, small.Width * 2.1f);

        themed.Remove(label);
        plain.Add(label);
        ui.Frames();
        Assert.Same(Theme.Light, label.Theme);
        Assert.Equal(small, label.DesiredSize);

        // Moved while out of any window, it takes the theme where it lands.
        plain.Remove(label);
        var detached = new Box { label };
        detached.Theme = s_large;
        themed.Add(detached);
        ui.Frames();
        Assert.InRange(label.DesiredSize.Width, small.Width * 1.9f, small.Width * 2.1f);
    }

    [Fact]
    public void A_theme_set_before_the_element_joins_a_window_is_used_from_its_first_frame()
    {
        var label = new Label("Text") { Theme = s_large };
        var reference = new Label("Text");
        using var ui = new UIHarness(new StackPanel { label, reference }, new Size(300, 300));
        ui.Frames();
        Assert.InRange(label.DesiredSize.Width, reference.DesiredSize.Width * 1.9f, reference.DesiredSize.Width * 2.1f);
        Assert.Throws<ArgumentNullException>(() => label.Theme = null!);
    }

    [Fact]
    public void A_window_follows_the_systems_appearance_until_given_a_theme()
    {
        var label = new Label("Text");
        using var ui = new UIHarness(label, new Size(100, 40), new HeadlessOptions { ColorScheme = ColorScheme.Dark });
        // It opens in the system's appearance.
        Assert.Equal(ColorScheme.Dark, ui.Window.ColorScheme);
        Assert.Same(Theme.Dark, label.Theme);
        Assert.True(ui.Window.ThemeFollowsSystem);
        var heard = new List<ColorScheme>();
        using var watch = new Reactive.Effect(() => heard.Add(ui.Window.ColorScheme));

        ui.View.SetColorScheme(ColorScheme.Light);
        Assert.True(ui.View.IsFrameRequested);
        ui.Frames();
        Assert.Same(Theme.Light, label.Theme);
        Assert.Equal([ColorScheme.Dark, ColorScheme.Light], heard);

        // A theme of the app's own stays, whatever the system does.
        var own = Theme.Light with { FontSize = 20 };
        ui.Window.Theme = own;
        Assert.False(ui.Window.ThemeFollowsSystem);
        ui.View.SetColorScheme(ColorScheme.Dark);
        ui.Frames();
        Assert.Same(own, label.Theme);
        Assert.Equal(ColorScheme.Dark, ui.Window.ColorScheme);

        // Following again takes the system's at once.
        ui.Window.ThemeFollowsSystem = true;
        ui.Frames();
        Assert.Same(Theme.Dark, label.Theme);
    }
}
