using System.Runtime.InteropServices;
using Cis.Interop.ObjC;

namespace Cis.Platform.MacOS.Tests;

/// <summary>
/// The accessibility bridge: an element per node AppKit has met, released when the node dies; the handler's notices as
/// AppKit's notifications; and how roles, subroles and allowed selectors read. AppKit is played by a fake host, except
/// where the element class itself is checked.
/// </summary>
public class AccessibilityBridgeTests
{
    static AccessibilityBridgeTests() => Frameworks.EnsureAppKitLoaded();

    private sealed class Node(AccessibilityRole role = AccessibilityRole.Button) : IAccessibilityNode
    {
        public bool IsAlive { get; set; } = true;
        public AccessibilityRole Role { get; set; } = role;
        public string? Label { get; set; }
        public string? Value { get; set; }
        public AccessibilityStates States { get; set; }
        public AccessibilityActions Actions { get; set; }
        public Rect Bounds => default;
        public IAccessibilityNode? Parent => null;
        public int ItemIndex => -1;
        public int ItemCount => -1;
        public IAccessibilityText? Text => null;

        public void GetChildren(List<IAccessibilityNode> children)
        {
        }

        public bool Perform(AccessibilityActions action) => false;
    }

    private sealed class Host : IAccessibilityHost
    {
        private nint _next = 100;

        public List<AccessibilityPeer> Made { get; } = [];
        public List<nint> Released { get; } = [];
        public List<(nint Element, AccessibilityNotification Notification)> Posted { get; } = [];

        public nint CreateElement(AccessibilityPeer peer)
        {
            Made.Add(peer);
            return _next++;
        }

        public void ReleaseElement(nint element) => Released.Add(element);

        public void Post(nint element, AccessibilityNotification notification) => Posted.Add((element, notification));
    }

    [Fact]
    public void An_element_is_made_once_per_live_node_and_released_when_a_removal_finds_it_dead()
    {
        var host = new Host();
        var bridge = new AccessibilityBridge(host);
        var group = new Node(AccessibilityRole.Group);
        var button = new Node();
        var other = new Node();
        var element = bridge.ElementOf(group);
        Assert.Equal(element, bridge.ElementOf(group));
        var buttonElement = bridge.ElementOf(button);
        bridge.ElementOf(other);
        Assert.Equal(3, host.Made.Count);
        Assert.Equal(0, bridge.ElementOf(null));

        // The group and the button inside it die; one removal notice covers both.
        group.IsAlive = button.IsAlive = false;
        // Dead, a node has no element even before the sweep releases it.
        Assert.Equal(0, bridge.ElementOf(button));
        bridge.Notify(group, AccessibilityChanges.Removed);
        Assert.Equal([element, buttonElement], host.Released.Order());
        Assert.Equal(2, host.Posted.Count(p => p.Notification == AccessibilityNotification.Destroyed));
        Assert.All(host.Made.Take(2), peer => Assert.Null(peer.Node));
        Assert.Equal(1, bridge.Count);
        // A dead node never gets an element again.
        Assert.Equal(0, bridge.ElementOf(group));

        bridge.Clear();
        Assert.Equal(3, host.Released.Count);
        Assert.Null(host.Made[2].Node);
    }

    [Fact]
    public void Notices_become_notifications_only_for_nodes_appkit_has_met_and_focus_meets_the_node()
    {
        var host = new Host();
        var bridge = new AccessibilityBridge(host);
        var met = new Node();
        var unmet = new Node();
        var element = bridge.ElementOf(met);
        bridge.Notify(met, AccessibilityChanges.Label | AccessibilityChanges.Value | AccessibilityChanges.Selection | AccessibilityChanges.Children);
        Assert.Equal([
            (element, AccessibilityNotification.TitleChanged),
            (element, AccessibilityNotification.ValueChanged),
            (element, AccessibilityNotification.SelectedTextChanged),
            (element, AccessibilityNotification.LayoutChanged),
        ], host.Posted);
        host.Posted.Clear();

        bridge.Notify(unmet, AccessibilityChanges.Label);
        Assert.Empty(host.Posted);
        // Focus is told even for a node AppKit hasn't met: it meets it now.
        bridge.Notify(unmet, AccessibilityChanges.Focus);
        Assert.Equal([(bridge.ElementOf(unmet), AccessibilityNotification.FocusChanged)], host.Posted);
        host.Posted.Clear();
        // Tree-wide changes go to the view (0).
        bridge.Notify(null, AccessibilityChanges.Layout);
        bridge.Notify(null, AccessibilityChanges.Focus);
        Assert.Equal([(0, AccessibilityNotification.LayoutChanged), (0, AccessibilityNotification.FocusChanged)], host.Posted);
        host.Posted.Clear();

        // Static text reads its words as its value, so a new label is a new value; a list's children are its rows.
        var text = new Node(AccessibilityRole.Text);
        var textElement = bridge.ElementOf(text);
        bridge.Notify(text, AccessibilityChanges.Label | AccessibilityChanges.Value);
        var list = new Node(AccessibilityRole.List);
        var listElement = bridge.ElementOf(list);
        bridge.Notify(list, AccessibilityChanges.Children);
        Assert.Equal([
            (textElement, AccessibilityNotification.ValueChanged),
            (listElement, AccessibilityNotification.LayoutChanged),
            (listElement, AccessibilityNotification.RowCountChanged),
        ], host.Posted);
    }

    [Fact]
    public void Roles_subroles_and_notifications_name_constants_appkit_exports()
    {
        foreach (var role in Enum.GetValues<AccessibilityRole>())
        {
            Assert.True(NativeLibrary.TryGetExport(Frameworks.AppKitHandle, AccessibilityBridge.RoleConstant(role), out _), $"{role}");
        }
        foreach (var notification in Enum.GetValues<AccessibilityNotification>())
        {
            Assert.True(NativeLibrary.TryGetExport(Frameworks.AppKitHandle, AccessibilityBridge.NotificationConstant(notification), out _), $"{notification}");
        }
        var password = new Node(AccessibilityRole.TextField) { States = AccessibilityStates.Protected };
        Assert.True(NativeLibrary.TryGetExport(Frameworks.AppKitHandle, AccessibilityBridge.SubroleConstant(password)!, out _));
        Assert.Null(AccessibilityBridge.SubroleConstant(new Node(AccessibilityRole.TextField)));
        Assert.Equal("AXButton", NSString.ToManaged(Frameworks.ReadPointerConstant(Frameworks.AppKitHandle, AccessibilityBridge.RoleConstant(AccessibilityRole.Button))));
    }

    [Fact]
    public void Selectors_are_allowed_by_what_the_node_is_and_does()
    {
        var button = new Node { Actions = AccessibilityActions.Press };
        var text = new Node(AccessibilityRole.Text) { Label = "Hello" };
        var field = new Node(AccessibilityRole.TextField) { Value = "", Actions = AccessibilityActions.Focus };
        Assert.True(AccessibilityBridge.Allows(button, "accessibilityPerformPress"));
        Assert.False(AccessibilityBridge.Allows(text, "accessibilityPerformPress"));
        Assert.False(AccessibilityBridge.Allows(button, "accessibilityValue"));
        Assert.True(AccessibilityBridge.Allows(field, "accessibilityValue"));
        Assert.True(AccessibilityBridge.Allows(field, "accessibilityStringForRange:"));
        Assert.False(AccessibilityBridge.Allows(text, "accessibilitySelectedTextRange"));
        Assert.True(AccessibilityBridge.Allows(field, "setAccessibilityFocused:"));
        Assert.False(AccessibilityBridge.Allows(text, "setAccessibilityFocused:"));
        Assert.False(AccessibilityBridge.Allows(new Node(AccessibilityRole.Group), "accessibilityRows"));
        Assert.True(AccessibilityBridge.Allows(new Node(AccessibilityRole.List), "accessibilityRows"));
        Assert.True(AccessibilityBridge.Allows(text, "accessibilityLabel"));
        // Static text's words are its value.
        Assert.True(AccessibilityBridge.Allows(text, "accessibilityValue"));
        Assert.False(AccessibilityBridge.Allows(new Node(AccessibilityRole.Text), "accessibilityValue"));
        Assert.True(AccessibilityBridge.Allows(new Node(AccessibilityRole.List), "accessibilityRowCount"));
        Assert.False(AccessibilityBridge.Allows(new Node(AccessibilityRole.ListItem), "accessibilityRowCount"));
        Assert.True(AccessibilityBridge.Allows(new Node(AccessibilityRole.ListItem), "accessibilityIndex"));
        Assert.False(AccessibilityBridge.Allows(button, "isAccessibilityProtectedContent"));
        Assert.True(AccessibilityBridge.Allows(new Node(AccessibilityRole.TextField) { States = AccessibilityStates.Protected }, "isAccessibilityProtectedContent"));
    }

    [Fact]
    public void Static_text_reads_its_words_as_its_value_and_has_no_label_to_read_twice()
    {
        var text = new Node(AccessibilityRole.Text) { Label = "Hello" };
        Assert.Null(AccessibilityBridge.LabelOf(text));
        Assert.Equal("Hello", AccessibilityBridge.ValueOf(text));
        var field = new Node(AccessibilityRole.TextField) { Label = "Name", Value = "Ada" };
        Assert.Equal("Name", AccessibilityBridge.LabelOf(field));
        Assert.Equal("Ada", AccessibilityBridge.ValueOf(field));
    }

    [Fact]
    public unsafe void An_element_without_a_live_node_in_an_open_view_answers_with_nothing()
    {
        using var pool = AutoreleasePool.Push();
        var peer = new AccessibilityPeer(new AccessibilityBridge(new Host()), new Node { Label = "Gone" });
        var element = AccessibilityElements.Class.CreateInstance(peer);
        try
        {
            // Its bridge's host is no view: as after the view closed.
            Assert.Equal(0, Msg.Send(element, Sel.Get("accessibilityLabel")));
            Assert.Equal(0, Msg.Send(element, Sel.Get("accessibilityRole")));
            Assert.False(Msg.SendBool(element, Sel.Get("isAccessibilityElement")));
            Assert.False(Msg.SendBool(element, Sel.Get("accessibilityPerformPress")));
            Assert.Equal(0, Msg.Send(element, Sel.Get("accessibilityChildren")));
            Assert.True(Msg.SendRange(element, Sel.Get("accessibilitySelectedTextRange")).IsNotFound);
            // NSAccessibilityElement has no action methods: the element answers them alone, never calling up into an
            // Objective-C exception that would end the process.
            Assert.Equal(0, Msg.Send(Msg.Send(element, Sel.Get("accessibilityActionNames")), Sel.Get("count")));
            Msg.SendVoid(element, Sel.Get("accessibilityPerformAction:"), NSString.Create("AXPress"));
            Assert.False(string.IsNullOrEmpty(NSString.ToManaged(Msg.Send(element, Sel.Get("accessibilityActionDescription:"), NSString.Create("AXPress")))));
            var frame = ((delegate* unmanaged<nint, nint, CGRect>)Msg.Handle)(element, Sel.Get("accessibilityFrame"));
            Assert.Equal(0, frame.Width);
            AccessibilityElements.Class.ClearPeer(element);
            Assert.False(Msg.SendBool(element, Sel.Get("isAccessibilityElement")));
        }
        finally
        {
            AccessibilityElements.Class.ClearPeer(element);
            ObjCRuntime.objc_release(element);
        }
    }
}
