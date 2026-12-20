using Cis.Reactive;
using Cis.UI;
using static Cis.UI.Markup;

namespace Cis.DevTools.Tests;

/// <summary>
/// The element tree's rows deep in an app's tree, where little room is left beside the indent (how little depends on
/// the fonts): their words end in ellipses, the name first, rather than spilling past the row, each frame's layout
/// audited. (Rows deeper than even ellipses fit are the tree's to clip: <c>TreeViewTests</c>.)
/// </summary>
[Collection(ProcessConsole.Name)]
public sealed class DeepRowTests : IDisposable
{
    /// <summary>How deep the segmented control lies: deep enough that its row's type no longer fits whole.</summary>
    private const int Depth = 7;

    private static readonly string[] s_items = ["One", "Two"];

    private readonly TargetApp _target = new(app => Window("Deep", size: new Size(480, 420), content: () => Nest(Depth,
        () => SegmentedControl(new Signal<string>("One"), s_items, autoFocus: true, accessibilityLabel: "A name long enough to be cut short"))));

    private readonly DevToolsHarness _devTools;

    // Narrow, so the tree has its least width, and tall enough that every row is made (the tree is a virtual list).
    public DeepRowTests() => _devTools = new DevToolsHarness(_target.SocketPath, size: new Size(560, 1400));

    /// <summary>Boxes in boxes, <paramref name="bottom"/> in the innermost.</summary>
    private static void Nest(int levels, Action bottom)
    {
        if (levels == 0)
        {
            bottom();
            return;
        }
        Box(content: () => Nest(levels - 1, bottom));
    }

    public void Dispose()
    {
        _devTools.Dispose();
        _target.Dispose();
    }

    [Fact]
    public void A_deep_rows_words_end_in_ellipses_the_name_first_rather_than_spill_past_the_tree()
    {
        var inspector = _devTools.Inspector;
        _devTools.Await(() => inspector.Tree.Peek()?.Root is not null);
        // Every row opened, level by level, as a user opens them: each frame's layout is audited as it goes.
        for (var level = 0; level <= Depth + 2; level++)
        {
            _devTools.OnUi(() =>
            {
                foreach (var row in inspector.Rows.Peek()) inspector.Expand(row.Node.Id, true);
            });
        }
        _devTools.Await(() => inspector.Rows.Peek().Any(row => row.Node.Type == "Segment"));

        var labels = Elements(_devTools.App.MainWindow!.Content!).OfType<Label>().ToList();
        // The deep row's name is cut to its ellipsis, then its type, before anything would spill.
        Assert.Contains(labels, label => label.Text == "SegmentedControl" && label.IsTruncated);
        Assert.Contains(labels, label => label.Text == "\"A name long enough to be cut short\"" && label.IsTruncated);
        Assert.Empty(_devTools.App.MainWindow!.AuditLayout());
    }

    private static IEnumerable<Element> Elements(Element element)
    {
        yield return element;
        for (var i = 0; i < element.ChildCount; i++)
        {
            foreach (var descendant in Elements(element.GetChild(i))) yield return descendant;
        }
    }
}
