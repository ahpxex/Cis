using System.Text.Json;

namespace Cis.DevTools.Tests;

/// <summary>The element tree read from an <c>elements</c> reply: the content, then each open popup as a root.</summary>
public class ElementTreeTests
{
    [Fact]
    public void A_popup_beside_an_element_and_one_on_the_window_are_both_popup_roots_and_only_the_first_has_an_anchor()
    {
        using var reply = JsonDocument.Parse("""
            {
              "elements": {"id": 1, "type": "StackPanel", "bounds": [0, 0, 300, 200], "children": [
                {"id": 2, "type": "Button", "name": "Size", "bounds": [10, 10, 80, 24]}]},
              "popups": [
                {"anchor": 2, "takesFocus": true, "element": {"id": 3, "type": "Menu", "bounds": [10, 34, 80, 60]}},
                {"anchor": null, "takesFocus": false, "element": {"id": 4, "type": "Box", "bounds": [100, 150, 100, 30]}}
              ]
            }
            """);
        var tree = ElementTree.Read(1, reply.RootElement);
        Assert.Equal(3, tree.Roots.Count);
        Assert.False(tree.Roots[0].IsPopup);
        Assert.False(tree.Roots[0].Has("popup"));
        Assert.True(tree.Roots[1].IsPopup);
        Assert.True(tree.Roots[1].Has("popup"));
        Assert.Equal(2, tree.Roots[1].Anchor);
        Assert.True(tree.Roots[2].IsPopup);
        Assert.True(tree.Roots[2].Has("popup"));
        Assert.Null(tree.Roots[2].Anchor);
    }
}
