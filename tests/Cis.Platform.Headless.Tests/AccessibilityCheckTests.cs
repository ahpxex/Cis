using Cis.Graphics;

namespace Cis.Platform.Headless.Tests;

/// <summary>
/// The accessibility check: after the first frame the view reads the handler's tree and keeps it from notices alone,
/// and a change the handler didn't tell fails the next frame.
/// </summary>
public class AccessibilityCheckTests
{
    private sealed class Node(string label) : IAccessibilityNode
    {
        public bool IsAlive { get; set; } = true;
        public AccessibilityRole Role { get; set; } = AccessibilityRole.Button;
        public string? Label { get; set; } = label;
        public string? Help { get; set; }
        public string? Value { get; set; }
        public AccessibilityStates States { get; set; }
        public AccessibilityActions Actions { get; set; }
        public Rect Bounds { get; set; }
        public IAccessibilityNode? Parent { get; set; }
        public List<Node> Children { get; } = [];
        public int ItemIndex => -1;
        public int ItemCount => -1;

        public int Level => -1;
        public int ColumnIndex => -1;
        public int ColumnCount => -1;
        public AccessibilitySortDirection SortDirection => AccessibilitySortDirection.None;
        public AccessibilityRange? Range { get; set; }
        public IAccessibilityText? Text => null;

        public void GetChildren(List<IAccessibilityNode> children) => children.AddRange(Children);

        public bool Perform(AccessibilityActions action) => false;

        public bool SetValue(string value) => false;

        public bool SetValue(double value) => false;
    }

    private sealed class Handler : IViewHandler, IAccessibilityTree
    {
        private readonly DrawingContext _context = new();

        public List<Node> Top { get; } = [];
        public Node? FocusedNode { get; set; }
        public Node? FocusedItemNode { get; set; }

        public IAccessibilityTree? Accessibility => this;

        public void GetChildren(List<IAccessibilityNode> children) => children.AddRange(Top);

        public IAccessibilityNode? NodeAt(Point point) => null;

        public IAccessibilityNode? Focused => FocusedNode;

        public IAccessibilityNode? FocusedItem => FocusedItemNode;

        public Rect? OnFrame(Scene target, in FrameTiming timing)
        {
            _context.FinishScene(target, Colors.White);
            return null;
        }

        public void OnMetricsChanged(in ViewMetrics metrics)
        {
        }

        public void OnColorSchemeChanged(ColorScheme scheme)
        {
        }

        public void OnScrollBarStyleChanged(ScrollBarStyle style)
        {
        }

        public void OnReducesMotionChanged(bool reduces)
        {
        }

        public void OnContrastChanged(in ContrastPreference contrast)
        {
        }

        public void OnTextScaleChanged(float scale)
        {
        }

        public void OnPopupPlaced(Rect? bounds)
        {
        }

        public void OnPlacementChanged(in WindowPlacement placement)
        {
        }

        public WindowRegion HitTestWindow(Point position) => WindowRegion.Content;

        public void OnPointer(in PointerEvent e)
        {
        }

        public void OnScroll(in ScrollEvent e)
        {
        }

        public void OnGesture(in GestureEvent e)
        {
        }

        public DropEffects OnDrag(in DragEvent e) => DropEffects.None;

        public bool OnEditCommand(EditCommand command, bool perform) => false;

        public bool OnKey(in KeyEvent e) => false;

        public void OnFocusChanged(bool focused)
        {
        }

        public void OnVisibilityChanged(bool visible)
        {
        }

        public bool OnCloseRequested() => true;

        public void OnClosed()
        {
        }
    }

    /// <summary>A view whose handler's tree is a group holding two buttons, read after a first frame.</summary>
    private static (HeadlessView View, Handler Handler, Node Group) Open()
    {
        var platform = new HeadlessPlatform(new HeadlessOptions { CheckAccessibility = true });
        var handler = new Handler();
        var group = new Node("Group") { Role = AccessibilityRole.Group };
        group.Children.Add(new Node("A") { Parent = group });
        group.Children.Add(new Node("B") { Parent = group });
        handler.Top.Add(group);
        var view = (HeadlessView)platform.CreateView(new ViewOptions(), handler);
        Frame(view);
        return (view, handler, group);
    }

    private static void Frame(HeadlessView view)
    {
        view.RequestFrame();
        Assert.True(view.RenderFrame());
    }

    [Fact]
    public void Told_changes_pass_and_an_untold_one_fails_the_next_frame()
    {
        var (view, handler, group) = Open();
        group.Children[0].Label = "Apply";
        view.NotifyAccessibilityChanged(group.Children[0], AccessibilityChanges.Label);
        group.Children[1].Bounds = new Rect(1, 2, 3, 4);
        view.NotifyAccessibilityChanged(null, AccessibilityChanges.Layout);
        handler.FocusedNode = group.Children[1];
        group.Children[1].States = AccessibilityStates.Focused;
        view.NotifyAccessibilityChanged(group.Children[1], AccessibilityChanges.Focus);
        var added = new Node("C") { Parent = group };
        group.Children.Add(added);
        view.NotifyAccessibilityChanged(group, AccessibilityChanges.Children);
        Frame(view);

        added.Value = "untold";
        var failure = Assert.Throws<InvalidOperationException>(() => Frame(view));
        Assert.Contains("value of Button 'C'", failure.Message);
    }

    /// <summary>Help is told with the label: an untold change to it fails.</summary>
    [Fact]
    public void Help_is_told_as_a_label_and_an_untold_change_fails()
    {
        var (view, _, group) = Open();
        var node = group.Children[0];
        node.Help = "Applies the changes";
        view.NotifyAccessibilityChanged(node, AccessibilityChanges.Label);
        Frame(view);

        node.Help = "Applies them now";
        var failure = Assert.Throws<InvalidOperationException>(() => Frame(view));
        Assert.Contains("help of Button 'A'", failure.Message);
    }

    /// <summary>A slider's number and bounds are told with its value: a number that moves untold fails like any value.</summary>
    [Fact]
    public void A_range_is_told_as_a_value_and_an_untold_one_fails()
    {
        var (view, _, group) = Open();
        var slider = new Node("Size") { Parent = group, Role = AccessibilityRole.Slider, Range = new AccessibilityRange(16, 10, 30), Value = "16" };
        group.Children.Add(slider);
        view.NotifyAccessibilityChanged(group, AccessibilityChanges.Children);
        Frame(view);

        slider.Range = new AccessibilityRange(17, 10, 30);
        slider.Value = "17";
        view.NotifyAccessibilityChanged(slider, AccessibilityChanges.Value);
        Frame(view);

        // The bounds move, the number doesn't.
        slider.Range = new AccessibilityRange(17, 10, 40);
        var failure = Assert.Throws<InvalidOperationException>(() => Frame(view));
        Assert.Contains("range of Slider", failure.Message);
    }

    [Fact]
    public void A_removal_covers_its_subtree_and_a_node_that_dies_untold_fails()
    {
        var (view, handler, group) = Open();
        handler.Top.Clear();
        group.IsAlive = false;
        group.Children.ForEach(child => child.IsAlive = false);
        view.NotifyAccessibilityChanged(group, AccessibilityChanges.Removed);
        view.NotifyAccessibilityChanged(null, AccessibilityChanges.Children);
        Frame(view);

        // Removed while alive can't be: the platform would drop a node that still answers.
        var (other, _, otherGroup) = Open();
        Assert.Throws<InvalidOperationException>(() => other.NotifyAccessibilityChanged(otherGroup.Children[0], AccessibilityChanges.Removed));
        // A label notice needs a node.
        Assert.Throws<InvalidOperationException>(() => other.NotifyAccessibilityChanged(null, AccessibilityChanges.Label));

        // Children dropped without their removal: they died untold.
        otherGroup.Children[1].IsAlive = false;
        otherGroup.Children.RemoveAt(1);
        other.NotifyAccessibilityChanged(otherGroup, AccessibilityChanges.Children);
        var failure = Assert.Throws<InvalidOperationException>(() => Frame(other));
        Assert.Contains("died without being told removed", failure.Message);
    }

    /// <summary>
    /// Notices are acted on after the fact, as a platform does: one about a node that died since it was given reads
    /// nothing from the node (a dead node answers nothing, not that it lost its children), and the node's removal still
    /// covers the subtree the platform knew.
    /// </summary>
    [Fact]
    public void A_notice_about_a_node_that_died_since_reads_nothing_from_it()
    {
        var (view, handler, group) = Open();
        var added = new Node("C") { Parent = group };
        group.Children.Add(added);
        view.NotifyAccessibilityChanged(group, AccessibilityChanges.Children | AccessibilityChanges.Label);
        handler.Top.Clear();
        group.IsAlive = false;
        group.Children.ForEach(child => child.IsAlive = false);
        group.Children.Clear();
        group.Label = null;
        view.NotifyAccessibilityChanged(group, AccessibilityChanges.Removed);
        view.NotifyAccessibilityChanged(null, AccessibilityChanges.Children);
        Frame(view);
    }

    [Fact]
    public void A_check_between_frames_finds_an_untold_change_that_asked_for_no_frame()
    {
        var (view, _, group) = Open();
        view.CheckAccessibility();
        group.Children[0].States = AccessibilityStates.Disabled;
        Assert.False(view.IsFrameRequested);
        Assert.Contains("states of Button 'A'", Assert.Throws<InvalidOperationException>(view.CheckAccessibility).Message);

        // Before the first frame there is nothing to compare with: the tree isn't even read.
        var platform = new HeadlessPlatform(new HeadlessOptions { CheckAccessibility = true });
        var unread = (HeadlessView)platform.CreateView(new ViewOptions(), new Handler());
        unread.CheckAccessibility();
    }

    [Fact]
    public void Children_changed_untold_and_focus_moved_untold_fail()
    {
        var (view, _, group) = Open();
        group.Children.Reverse();
        Assert.Contains("children of Group 'Group'", Assert.Throws<InvalidOperationException>(() => Frame(view)).Message);

        var (other, handler, otherGroup) = Open();
        handler.FocusedNode = otherGroup.Children[0];
        Assert.Contains("focus", Assert.Throws<InvalidOperationException>(() => Frame(other)).Message);
    }

    /// <summary>The item the keys act on in the focused node is told as focus, on the focused node.</summary>
    [Fact]
    public void A_focused_item_is_told_as_focus_and_an_untold_one_fails()
    {
        var (view, handler, group) = Open();
        handler.FocusedNode = group;
        handler.FocusedItemNode = group.Children[0];
        view.NotifyAccessibilityChanged(group, AccessibilityChanges.Focus);
        Frame(view);
        handler.FocusedItemNode = group.Children[1];
        view.NotifyAccessibilityChanged(group, AccessibilityChanges.Focus);
        Frame(view);

        handler.FocusedItemNode = group.Children[0];
        Assert.Contains("focused item", Assert.Throws<InvalidOperationException>(() => Frame(view)).Message);
    }
}
