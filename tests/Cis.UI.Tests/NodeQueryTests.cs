using Cis.Platform;

namespace Cis.UI.Tests;

/// <summary>What a node query accepts, how it says what it seeks, and what it finds close when nothing is it.</summary>
public class NodeQueryTests
{
    private static List<IAccessibilityNode> Nodes(UIHarness ui)
    {
        ui.Frames();
        return ui.Driver.Nodes();
    }

    [Fact]
    public void A_query_accepts_by_label_as_it_matches_role_value_and_state()
    {
        var stack = new StackPanel
        {
            new Button("Save changes"),
            new CheckBox("Done") { IsChecked = true },
            new Slider { Minimum = 0, Maximum = 10, Value = 2.5, AccessibilityLabel = "Volume" },
        };
        using var ui = new UIHarness(stack, new Size(240, 150));
        var nodes = Nodes(ui);
        int Count(NodeQuery query) => nodes.Count(query.Accepts);

        Assert.Equal(1, Count(NodeQuery.For("Save changes")));
        Assert.Equal(0, Count(NodeQuery.For("Save")));
        Assert.Equal(1, Count(new NodeQuery { Label = "Save", Match = LabelMatch.Prefix, Role = AccessibilityRole.Button }));
        Assert.Equal(1, Count(new NodeQuery { Label = "changes", Match = LabelMatch.Contains }));
        Assert.Equal(1, Count(new NodeQuery { Label = "Done", Checked = true }));
        Assert.Equal(0, Count(new NodeQuery { Label = "Done", Checked = false }));
        Assert.Equal(1, Count(new NodeQuery { Role = AccessibilityRole.Slider, Value = "2.5" }));
        Assert.Equal(1, Count(new NodeQuery { Role = AccessibilityRole.Button }));
        Assert.Equal(nodes.Count, Count(new NodeQuery()));
    }

    [Fact]
    public void A_query_says_what_it_seeks_and_what_is_close_to_it()
    {
        Assert.Equal("read as starting with \"Sa\" with role Button valued \"x\", not checked, expanded, at level 2",
            new NodeQuery { Label = "Sa", Match = LabelMatch.Prefix, Role = AccessibilityRole.Button, Value = "x", Checked = false, Expanded = true, Level = 2 }.ToString());
        Assert.Equal("with role Slider", new NodeQuery { Role = AccessibilityRole.Slider }.ToString());
        Assert.Equal("any node", new NodeQuery().ToString());

        using var ui = new UIHarness(new StackPanel { new Button("Save"), new CheckBox("Done") }, new Size(200, 120));
        var nodes = Nodes(ui);
        Assert.Equal(["Button \"Save\""], new NodeQuery { Label = "save" }.Near(nodes).Select(Head));
        Assert.Equal(["CheckBox \"Done\": not checked"], new NodeQuery { Label = "Done", Checked = true }.Near(nodes).Select(Line));
        Assert.Equal(["Button \"Save\": role Button, not CheckBox"], NodeQuery.For("Save", AccessibilityRole.CheckBox).Near(nodes).Select(Line));
        Assert.Empty(NodeQuery.For("Elsewhere").Near(nodes));

        // The node described without its bounds, then why it is close.
        static string Line(string near) => $"{Head(near)}: {near[(near.LastIndexOf(": ", StringComparison.Ordinal) + 2)..]}";
        static string Head(string near) => near[..near.IndexOf(" (", StringComparison.Ordinal)];
    }
}
