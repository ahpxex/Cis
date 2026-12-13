using Cis.Graphics;
using Cis.Platform;
using Cis.Platform.Headless;
using Cis.Reactive;
using Cis.Testing;
using Cis.UI.Testing;
using static Cis.UI.Markup;

namespace Cis.UI.Tests;

/// <summary>Toggle buttons: buttons that stay in or out, drawn held down while in, read as toggle buttons.</summary>
public class ToggleButtonTests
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

    /// <summary>Each style out and in, an icon-only one on a toolbar, and a disabled one in: in both themes at 2×.</summary>
    [Fact]
    public void Toggle_buttons_draw_out_and_in_in_both_themes()
    {
        void Sheet(Theme theme) => StackPanel(spacing: 10, padding: 16, background: theme.Background, theme: theme, content: () =>
        {
            foreach (var style in new[] { ButtonStyle.Standard, ButtonStyle.Borderless, ButtonStyle.Accent })
            {
                StackPanel(orientation: Orientation.Horizontal, spacing: 8, content: () =>
                {
                    ToggleButton(false, text: "Out", style: style);
                    ToggleButton(true, text: "In", style: style);
                });
            }
            StackPanel(orientation: Orientation.Horizontal, spacing: 4, content: () =>
            {
                ToggleButton(true, style: ButtonStyle.Borderless, padding: 6, accessibilityLabel: "Bookmark", content: () => Icon(Icons.Bookmark));
                ToggleButton(false, style: ButtonStyle.Borderless, padding: 6, accessibilityLabel: "Flag", content: () => Icon(Icons.Flag));
                ToggleButton(true, text: "Disabled", enabled: false);
            });
        });
        using var ui = new UIHarness(Window("Toggles", sizeToContent: SizeToContent.WidthAndHeight, content: () => StackPanel(width: 260, content: () =>
        {
            Sheet(Theme.Light);
            Sheet(Theme.Dark);
        })), TestSystemFonts.With(new HeadlessOptions { Scale = 2 }, TestSystemFonts.SansWeights));
        ui.Frames();
        Snapshot.Match(ui.View.Pixels, ui.View.PixelWidth, ui.View.PixelHeight, "toggle-buttons");
    }

    [Fact]
    public void Pressing_switches_it_with_the_pointer_and_the_keyboard_and_it_reads_as_a_toggle_button_in_or_out()
    {
        var bold = new Signal<bool>(false);
        var clicks = 0;
        ToggleButton? button = null;
        using var ui = new UIHarness(Window("Toggles", size: new Size(200, 100), content: () => StackPanel(padding: 10, content: () =>
            button = ToggleButton(bold, text: "Bold", autoFocus: true, onCheckedChanged: _ => clicks++))));
        ui.Frames();
        var node = Assert.Single(Nodes(ui.View.Accessibility!), n => n.Role == AccessibilityRole.ToggleButton);
        Assert.Equal("Bold", node.Label);
        Assert.Equal(AccessibilityStates.None, node.States & AccessibilityStates.Checked);

        var at = button!.BoundsInWindow.Center;
        ui.Click(at.X, at.Y);
        ui.Frames();
        Assert.True(bold.Value);
        Assert.Equal(1, clicks);
        Assert.Equal(AccessibilityStates.Checked, node.States & AccessibilityStates.Checked);
        Assert.Equal((Brush?)button.Theme.Accent, button.ContentForeground);

        Assert.True(ui.Press(Key.Space));
        ui.Frames();
        Assert.False(bold.Value);
        Assert.Null(button.ContentForeground);

        // The app's value shows, and assistive technology can press it.
        bold.Value = true;
        ui.Frames();
        Assert.True(button.IsChecked);
        Assert.True(node.Perform(AccessibilityActions.Press));
        ui.Frames();
        Assert.False(bold.Value);
    }
}
