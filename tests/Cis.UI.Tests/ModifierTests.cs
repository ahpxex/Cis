using Cis.Graphics;
using Cis.Platform;
using Cis.Reactive;

namespace Cis.UI.Tests;

/// <summary>Building trees with modifiers, and binding properties with them.</summary>
public class ModifierTests
{
    [Fact]
    public void Modifiers_build_a_tree_in_one_expression_and_bind_properties_to_reactive_values()
    {
        var count = new Signal<int>(1);
        var title = new Label("Title").FontSize(20).FontWeight(700).Margin(0, 4);
        var counter = new Label().Text(() => $"{count.Value} clicks").Foreground(() => count.Value > 2 ? Colors.Red : null);
        var extra = new Label("Shown above two").Visible(() => count.Value > 2);
        var stack = new StackPanel { title, counter, extra }.Spacing(6).Padding(8).Align(Alignment.Start, Alignment.Start).Background(Colors.White);
        using var ui = new UIHarness(stack);
        ui.Frames();

        Assert.Equal(new Thickness(0, 4), title.Margin);
        Assert.Equal(20, title.FontSize);
        Assert.Equal(6, stack.Spacing);
        Assert.Equal("1 clicks", counter.Text);
        Assert.Null(counter.Foreground);
        Assert.False(extra.IsVisible);
        var width = counter.DesiredSize.Width;

        count.Value = 30;
        Assert.Equal(1, ui.Frames());
        Assert.Equal("30 clicks", counter.Text);
        Assert.True(counter.DesiredSize.Width > width);
        Assert.Equal((Brush)Colors.Red, counter.Foreground);
        Assert.True(extra.IsVisible);

        // The bindings go with their element.
        stack.Remove(counter);
        counter.Dispose();
        count.Value = 1;
        Assert.Equal("30 clicks", counter.Text);
    }

    [Fact]
    public void A_text_box_binds_its_text_both_ways_and_the_echo_keeps_the_caret_and_the_history()
    {
        var name = new Signal<string>("Ada");
        var submitted = new List<string>();
        var shown = new Label().Text(() => $"Hello, {name.Value}");
        var box = new TextBox().Text(name).Placeholder("Name").ReadOnly(false).OnSubmitted(() => submitted.Add(name.Value));
        using var ui = new UIHarness(new StackPanel { box, shown });
        ui.Frames();
        Assert.Equal(("Ada", "Name"), (box.Text, box.Placeholder));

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
        Assert.Equal("Hello, Ada", shown.Text);

        // The app setting the signal sets the box.
        name.Value = "Grace";
        Assert.Equal("Grace", box.Text);
        Assert.False(box.CanUndo);
    }
}
