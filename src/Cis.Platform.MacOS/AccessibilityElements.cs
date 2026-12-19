using System.Runtime.InteropServices;
using Cis.Interop.ObjC;

namespace Cis.Platform.MacOS;

/// <summary>
/// <c>CisAccessibilityElement</c>: the <c>NSAccessibilityElement</c> subclass standing for an accessibility node, whose
/// peer is an <see cref="AccessibilityPeer"/>. Its methods read the node on AppKit's request; an element whose node
/// died (its peer unlinked) answers with nothing, however long assistive technology keeps it. Exceptions never cross
/// into AppKit: they go to <see cref="MacPlatform.ReportFailure"/>.
/// </summary>
/// <remarks>
/// Everything the node offers goes through the <c>NSAccessibility</c> protocol's methods, except scrolling into view
/// and by pages, which only the older action names (<c>AXScrollToVisible</c>, <c>AXScrollDownByPage</c>) express. The
/// element answers those methods without its superclass, which has none of them (see
/// <see cref="AccessibilityBridge.ActionNames"/>): calling up would raise an Objective-C exception, which ends the
/// process.
/// </remarks>
internal static unsafe class AccessibilityElements
{
    private static readonly Lazy<ObjCClass> s_class = new(Register);

    public static ObjCClass Class => s_class.Value;

    private const string Object = "@@:";
    private const string Bool = "c@:";
    private const string Integer = "q@:";

    private static ObjCClass Register()
    {
        Frameworks.EnsureAppKitLoaded();
        var range = TypeEncodings.NSRange;
        return new ObjCClassBuilder("CisAccessibilityElement", "NSAccessibilityElement")
            .AddMethod("accessibilityRole", (nint)(delegate* unmanaged<nint, nint, nint>)&Role, Object)
            .AddMethod("accessibilitySubrole", (nint)(delegate* unmanaged<nint, nint, nint>)&Subrole, Object)
            .AddMethod("accessibilityLabel", (nint)(delegate* unmanaged<nint, nint, nint>)&Label, Object)
            .AddMethod("accessibilityHelp", (nint)(delegate* unmanaged<nint, nint, nint>)&Help, Object)
            .AddMethod("accessibilityValue", (nint)(delegate* unmanaged<nint, nint, nint>)&Value, Object)
            .AddMethod("accessibilityValueDescription", (nint)(delegate* unmanaged<nint, nint, nint>)&ValueDescription, Object)
            .AddMethod("accessibilityMinValue", (nint)(delegate* unmanaged<nint, nint, nint>)&MinValue, Object)
            .AddMethod("accessibilityMaxValue", (nint)(delegate* unmanaged<nint, nint, nint>)&MaxValue, Object)
            .AddMethod("accessibilityFrame", (nint)(delegate* unmanaged<nint, nint, CGRect>)&Frame, TypeEncodings.CGRect + "@:")
            .AddMethod("accessibilityParent", (nint)(delegate* unmanaged<nint, nint, nint>)&Parent, Object)
            .AddMethod("accessibilityChildren", (nint)(delegate* unmanaged<nint, nint, nint>)&Children, Object)
            .AddMethod("accessibilityWindow", (nint)(delegate* unmanaged<nint, nint, nint>)&Window, Object)
            .AddMethod("accessibilityTopLevelUIElement", (nint)(delegate* unmanaged<nint, nint, nint>)&Window, Object)
            .AddMethod("isAccessibilityElement", (nint)(delegate* unmanaged<nint, nint, byte>)&IsElement, Bool)
            .AddMethod("isAccessibilityEnabled", (nint)(delegate* unmanaged<nint, nint, byte>)&IsEnabled, Bool)
            .AddMethod("isAccessibilityFocused", (nint)(delegate* unmanaged<nint, nint, byte>)&IsFocused, Bool)
            .AddMethod("isAccessibilitySelected", (nint)(delegate* unmanaged<nint, nint, byte>)&IsSelected, Bool)
            .AddMethod("accessibilitySelectedChildren", (nint)(delegate* unmanaged<nint, nint, nint>)&SelectedChildren, Object)
            .AddMethod("accessibilitySelectedRows", (nint)(delegate* unmanaged<nint, nint, nint>)&SelectedRows, Object)
            .AddMethod("setAccessibilityFocused:", (nint)(delegate* unmanaged<nint, nint, byte, void>)&SetFocused, "v@:c")
            .AddMethod("accessibilityPerformPress", (nint)(delegate* unmanaged<nint, nint, byte>)&PerformPress, Bool)
            .AddMethod("accessibilityPerformIncrement", (nint)(delegate* unmanaged<nint, nint, byte>)&PerformIncrement, Bool)
            .AddMethod("accessibilityPerformDecrement", (nint)(delegate* unmanaged<nint, nint, byte>)&PerformDecrement, Bool)
            .AddMethod("accessibilityPerformShowMenu", (nint)(delegate* unmanaged<nint, nint, byte>)&PerformShowMenu, Bool)
            .AddMethod("accessibilityAttributeNames", (nint)(delegate* unmanaged<nint, nint, nint>)&AttributeNames, Object)
            .AddMethod("accessibilityAttributeValue:", (nint)(delegate* unmanaged<nint, nint, nint, nint>)&AttributeValue, "@@:@")
            .AddMethod("accessibilityHitTest:", (nint)(delegate* unmanaged<nint, nint, CGPoint, nint>)&HitTest, "@@:" + TypeEncodings.CGPoint)
            .AddMethod("accessibilityRows", (nint)(delegate* unmanaged<nint, nint, nint>)&Rows, Object)
            .AddMethod("accessibilityVisibleRows", (nint)(delegate* unmanaged<nint, nint, nint>)&Rows, Object)
            .AddMethod("accessibilityColumnCount", (nint)(delegate* unmanaged<nint, nint, nint>)&ColumnCount, Integer)
            .AddMethod("accessibilityColumnHeaderUIElements", (nint)(delegate* unmanaged<nint, nint, nint>)&ColumnHeaders, Object)
            .AddMethod("accessibilityCellForColumn:row:", (nint)(delegate* unmanaged<nint, nint, nint, nint, nint>)&CellForColumnRow, "@@:qq")
            .AddMethod("accessibilityRowIndexRange", (nint)(delegate* unmanaged<nint, nint, NSRange>)&RowIndexRange, range + "@:")
            .AddMethod("accessibilityColumnIndexRange", (nint)(delegate* unmanaged<nint, nint, NSRange>)&ColumnIndexRange, range + "@:")
            .AddMethod("accessibilitySortDirection", (nint)(delegate* unmanaged<nint, nint, nint>)&SortDirection, Integer)
            .AddMethod("accessibilityIndex", (nint)(delegate* unmanaged<nint, nint, nint>)&Index, Integer)
            .AddMethod("accessibilityRowCount", (nint)(delegate* unmanaged<nint, nint, nint>)&RowCount, Integer)
            .AddMethod("accessibilityDisclosureLevel", (nint)(delegate* unmanaged<nint, nint, nint>)&DisclosureLevel, Integer)
            .AddMethod("isAccessibilityDisclosed", (nint)(delegate* unmanaged<nint, nint, byte>)&IsDisclosed, Bool)
            .AddMethod("setAccessibilityDisclosed:", (nint)(delegate* unmanaged<nint, nint, byte, void>)&SetDisclosed, "v@:c")
            .AddMethod("setAccessibilityValue:", (nint)(delegate* unmanaged<nint, nint, nint, void>)&SetValue, "v@:@")
            .AddMethod("accessibilityDisclosedRows", (nint)(delegate* unmanaged<nint, nint, nint>)&DisclosedRows, Object)
            .AddMethod("accessibilityDisclosedByRow", (nint)(delegate* unmanaged<nint, nint, nint>)&DisclosedByRow, Object)
            .AddMethod("isAccessibilityProtectedContent", (nint)(delegate* unmanaged<nint, nint, byte>)&IsProtected, Bool)
            .AddMethod("accessibilityNumberOfCharacters", (nint)(delegate* unmanaged<nint, nint, nint>)&CharacterCount, Integer)
            .AddMethod("accessibilitySelectedText", (nint)(delegate* unmanaged<nint, nint, nint>)&SelectedText, Object)
            .AddMethod("accessibilitySelectedTextRange", (nint)(delegate* unmanaged<nint, nint, NSRange>)&SelectedRange, range + "@:")
            .AddMethod("setAccessibilitySelectedTextRange:", (nint)(delegate* unmanaged<nint, nint, NSRange, void>)&SetSelectedRange, "v@:" + range)
            .AddMethod("accessibilityVisibleCharacterRange", (nint)(delegate* unmanaged<nint, nint, NSRange>)&WholeRange, range + "@:")
            .AddMethod("accessibilityInsertionPointLineNumber", (nint)(delegate* unmanaged<nint, nint, nint>)&InsertionLine, Integer)
            .AddMethod("accessibilityStringForRange:", (nint)(delegate* unmanaged<nint, nint, NSRange, nint>)&StringForRange, "@@:" + range)
            .AddMethod("accessibilityLineForIndex:", (nint)(delegate* unmanaged<nint, nint, nint, nint>)&LineForIndex, "q@:q")
            .AddMethod("accessibilityRangeForLine:", (nint)(delegate* unmanaged<nint, nint, nint, NSRange>)&RangeForLine, range + "@:q")
            .AddMethod("accessibilityFrameForRange:", (nint)(delegate* unmanaged<nint, nint, NSRange, CGRect>)&FrameForRange, TypeEncodings.CGRect + "@:" + range)
            .AddMethod("accessibilityRangeForPosition:", (nint)(delegate* unmanaged<nint, nint, CGPoint, NSRange>)&RangeForPosition, range + "@:" + TypeEncodings.CGPoint)
            .AddMethod("accessibilityActionNames", (nint)(delegate* unmanaged<nint, nint, nint>)&ActionNames, Object)
            .AddMethod("accessibilityActionDescription:", (nint)(delegate* unmanaged<nint, nint, nint, nint>)&ActionDescription, "@@:@")
            .AddMethod("accessibilityPerformAction:", (nint)(delegate* unmanaged<nint, nint, nint, void>)&PerformAction, "v@:@")
            .AddMethod("isAccessibilitySelectorAllowed:", (nint)(delegate* unmanaged<nint, nint, nint, byte>)&SelectorAllowed, "c@::")
            .Register();
    }

    /// <summary>The live node of an element and its bridge; false once the node died or its view closed.</summary>
    private static bool Resolve(nint self, out IAccessibilityNode node, out AccessibilityBridge bridge)
    {
        if (Class.GetPeer<AccessibilityPeer>(self) is { Node: { IsAlive: true } alive } peer && peer.Bridge.Host.IsOpen)
        {
            node = alive;
            bridge = peer.Bridge;
            return true;
        }
        node = null!;
        bridge = null!;
        return false;
    }

    private static byte ToBool(bool value) => value ? (byte)1 : (byte)0;

    private static nint String(string? value) => value is null ? 0 : NSString.Create(value);

    private static nint Number(double value) => Msg.Send(ObjCRuntime.GetClass("NSNumber"), Sel.Get("numberWithDouble:"), value);

    private static nint Constant(string name) => Frameworks.ReadPointerConstant(Frameworks.AppKitHandle, name);

    [UnmanagedCallersOnly]
    private static nint Role(nint self, nint cmd)
    {
        try
        {
            return Resolve(self, out var node, out _) ? Constant(AccessibilityBridge.RoleConstant(node.Role)) : 0;
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
            return 0;
        }
    }

    [UnmanagedCallersOnly]
    private static nint Subrole(nint self, nint cmd)
    {
        try
        {
            return Resolve(self, out var node, out _) && AccessibilityBridge.SubroleConstant(node) is { } subrole ? Constant(subrole) : 0;
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
            return 0;
        }
    }

    [UnmanagedCallersOnly]
    private static nint Label(nint self, nint cmd)
    {
        try
        {
            return Resolve(self, out var node, out _) ? String(AccessibilityBridge.LabelOf(node)) : 0;
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
            return 0;
        }
    }

    [UnmanagedCallersOnly]
    private static nint Help(nint self, nint cmd)
    {
        try
        {
            return Resolve(self, out var node, out _) ? String(node.Help) : 0;
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
            return 0;
        }
    }

    [UnmanagedCallersOnly]
    private static nint Value(nint self, nint cmd)
    {
        try
        {
            if (!Resolve(self, out var node, out _)) return 0;
            if (AccessibilityBridge.BooleanOf(node) is { } flag) return Msg.Send(ObjCRuntime.GetClass("NSNumber"), Sel.Get("numberWithBool:"), flag);
            if (AccessibilityBridge.NumberOf(node) is { } number) return Number(number);
            return String(AccessibilityBridge.ValueOf(node));
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
            return 0;
        }
    }

    [UnmanagedCallersOnly]
    private static nint ValueDescription(nint self, nint cmd)
    {
        try
        {
            return Resolve(self, out var node, out _) ? String(AccessibilityBridge.ValueDescriptionOf(node)) : 0;
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
            return 0;
        }
    }

    [UnmanagedCallersOnly]
    private static nint MinValue(nint self, nint cmd)
    {
        try
        {
            return Resolve(self, out var node, out _) && AccessibilityBridge.RangeOf(node) is { } range ? Number(range.Minimum) : 0;
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
            return 0;
        }
    }

    [UnmanagedCallersOnly]
    private static nint MaxValue(nint self, nint cmd)
    {
        try
        {
            return Resolve(self, out var node, out _) && AccessibilityBridge.RangeOf(node) is { } range ? Number(range.Maximum) : 0;
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
            return 0;
        }
    }

    [UnmanagedCallersOnly]
    private static CGRect Frame(nint self, nint cmd)
    {
        try
        {
            return Resolve(self, out var node, out var bridge) ? bridge.Host.ToScreen(node.Bounds) : default;
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
            return default;
        }
    }

    [UnmanagedCallersOnly]
    private static nint Parent(nint self, nint cmd)
    {
        try
        {
            return Resolve(self, out var node, out var bridge) ? bridge.ParentOf(node) : 0;
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
            return 0;
        }
    }

    [UnmanagedCallersOnly]
    private static nint Children(nint self, nint cmd)
    {
        try
        {
            return Resolve(self, out var node, out var bridge) ? bridge.ChildrenOf(node) : 0;
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
            return 0;
        }
    }

    [UnmanagedCallersOnly]
    private static nint Window(nint self, nint cmd)
    {
        try
        {
            return Resolve(self, out _, out var bridge) ? bridge.Host.WindowElement : 0;
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
            return 0;
        }
    }

    [UnmanagedCallersOnly]
    private static byte IsElement(nint self, nint cmd)
    {
        try
        {
            return ToBool(Resolve(self, out _, out _));
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
            return 0;
        }
    }

    [UnmanagedCallersOnly]
    private static byte IsEnabled(nint self, nint cmd)
    {
        try
        {
            return ToBool(Resolve(self, out var node, out _) && (node.States & AccessibilityStates.Disabled) == 0);
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
            return 0;
        }
    }

    [UnmanagedCallersOnly]
    private static byte IsFocused(nint self, nint cmd)
    {
        try
        {
            return ToBool(Resolve(self, out var node, out _) && (node.States & AccessibilityStates.Focused) != 0);
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
            return 0;
        }
    }

    [UnmanagedCallersOnly]
    private static byte IsSelected(nint self, nint cmd)
    {
        try
        {
            return ToBool(Resolve(self, out var node, out _) && (node.States & AccessibilityStates.Selected) != 0);
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
            return 0;
        }
    }

    [UnmanagedCallersOnly]
    private static nint SelectedChildren(nint self, nint cmd)
    {
        try
        {
            return Resolve(self, out var node, out var bridge) ? bridge.ChildrenOf(node, selectedOnly: true) : 0;
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
            return 0;
        }
    }

    [UnmanagedCallersOnly]
    private static void SetFocused(nint self, nint cmd, byte focused)
    {
        try
        {
            if (focused != 0 && Resolve(self, out var node, out _)) node.Perform(AccessibilityActions.Focus);
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
    }

    [UnmanagedCallersOnly]
    private static byte PerformPress(nint self, nint cmd)
    {
        try
        {
            return ToBool(Resolve(self, out var node, out _) && node.Perform(AccessibilityActions.Press));
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
            return 0;
        }
    }

    [UnmanagedCallersOnly]
    private static byte PerformIncrement(nint self, nint cmd)
    {
        try
        {
            return ToBool(Resolve(self, out var node, out _) && node.Perform(AccessibilityActions.Increment));
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
            return 0;
        }
    }

    [UnmanagedCallersOnly]
    private static byte PerformDecrement(nint self, nint cmd)
    {
        try
        {
            return ToBool(Resolve(self, out var node, out _) && node.Perform(AccessibilityActions.Decrement));
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
            return 0;
        }
    }

    [UnmanagedCallersOnly]
    private static byte PerformShowMenu(nint self, nint cmd)
    {
        try
        {
            return ToBool(Resolve(self, out var node, out _) && node.Perform(AccessibilityActions.ShowMenu));
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
            return 0;
        }
    }

    // ---- attributes the protocol has no method for ------------------------------------------------------------

    /// <summary>
    /// The attributes AppKit lists from the protocol's methods, and a menu item's mark (<c>AXMenuItemMarkChar</c>),
    /// which no method of the protocol gives: assistive technology reads a checked item by it, as it does AppKit's own.
    /// </summary>
    [UnmanagedCallersOnly]
    private static nint AttributeNames(nint self, nint cmd)
    {
        try
        {
            var names = Msg.SendSuper(self, Class.SuperClass, cmd);
            if (!Resolve(self, out var node, out _) || AccessibilityBridge.MarkCharOf(node) is null) return names;
            var all = names == 0 ? Msg.Send(ObjCRuntime.GetClass("NSMutableArray"), Sel.Get("array"))
                : Msg.Send(Msg.Send(names, Sel.Get("mutableCopy")), Sel.Get("autorelease"));
            Msg.SendVoid(all, Sel.Get("addObject:"), NSString.Create(AccessibilityBridge.MenuItemMarkChar));
            return all;
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
            return 0;
        }
    }

    /// <summary>A menu item's mark; every other attribute as AppKit answers it from the protocol's methods.</summary>
    [UnmanagedCallersOnly]
    private static nint AttributeValue(nint self, nint cmd, nint name)
    {
        try
        {
            if (name != 0 && NSString.ToManaged(name) == AccessibilityBridge.MenuItemMarkChar)
            {
                return Resolve(self, out var node, out _) && AccessibilityBridge.MarkCharOf(node) is { Length: > 0 } mark ? NSString.Create(mark) : 0;
            }
            return Msg.SendSuper(self, Class.SuperClass, cmd, name);
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
            return 0;
        }
    }

    [UnmanagedCallersOnly]
    private static nint HitTest(nint self, nint cmd, CGPoint point)
    {
        try
        {
            if (!Resolve(self, out _, out var bridge)) return 0;
            return bridge.HitTest(point) is var hit && hit != 0 ? hit : self;
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
            return 0;
        }
    }

    [UnmanagedCallersOnly]
    private static nint Index(nint self, nint cmd)
    {
        try
        {
            return Resolve(self, out var node, out _) ? node.ItemIndex : -1;
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
            return -1;
        }
    }

    [UnmanagedCallersOnly]
    private static nint DisclosureLevel(nint self, nint cmd)
    {
        try
        {
            return Resolve(self, out var node, out _) ? Math.Max(0, node.Level) : 0;
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
            return 0;
        }
    }

    [UnmanagedCallersOnly]
    private static byte IsDisclosed(nint self, nint cmd)
    {
        try
        {
            return ToBool(Resolve(self, out var node, out _) && (node.States & AccessibilityStates.Expanded) != 0);
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
            return 0;
        }
    }

    [UnmanagedCallersOnly]
    private static void SetDisclosed(nint self, nint cmd, byte disclosed)
    {
        try
        {
            if (Resolve(self, out var node, out _)) AccessibilityBridge.SetDisclosed(node, disclosed != 0);
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
    }

    [UnmanagedCallersOnly]
    private static void SetValue(nint self, nint cmd, nint value)
    {
        try
        {
            if (!Resolve(self, out var node, out _) || value == 0) return;
            if (Msg.SendBool(value, Sel.Get("isKindOfClass:"), ObjCRuntime.GetClass("NSString"))) AccessibilityBridge.SetText(node, NSString.ToManaged(value));
            else if (Msg.SendBool(value, Sel.Get("isKindOfClass:"), ObjCRuntime.GetClass("NSNumber"))) AccessibilityBridge.SetNumber(node, Msg.SendDouble(value, Sel.Get("doubleValue")));
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
    }

    [UnmanagedCallersOnly]
    private static nint DisclosedRows(nint self, nint cmd)
    {
        try
        {
            return Resolve(self, out var node, out var bridge) ? bridge.DisclosedRowsOf(node) : 0;
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
            return 0;
        }
    }

    [UnmanagedCallersOnly]
    private static nint DisclosedByRow(nint self, nint cmd)
    {
        try
        {
            return Resolve(self, out var node, out var bridge) ? bridge.DisclosedByRowOf(node) : 0;
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
            return 0;
        }
    }

    [UnmanagedCallersOnly]
    private static nint Rows(nint self, nint cmd)
    {
        try
        {
            return Resolve(self, out var node, out var bridge) ? bridge.RowsOf(node) : 0;
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
            return 0;
        }
    }

    [UnmanagedCallersOnly]
    private static nint SelectedRows(nint self, nint cmd)
    {
        try
        {
            return Resolve(self, out var node, out var bridge) ? bridge.RowsOf(node, selectedOnly: true) : 0;
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
            return 0;
        }
    }

    [UnmanagedCallersOnly]
    private static nint ColumnCount(nint self, nint cmd)
    {
        try
        {
            return Resolve(self, out var node, out _) ? Math.Max(0, node.ColumnCount) : 0;
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
            return 0;
        }
    }

    [UnmanagedCallersOnly]
    private static nint ColumnHeaders(nint self, nint cmd)
    {
        try
        {
            return Resolve(self, out var node, out var bridge) ? bridge.ColumnHeadersOf(node) : 0;
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
            return 0;
        }
    }

    [UnmanagedCallersOnly]
    private static nint CellForColumnRow(nint self, nint cmd, nint column, nint row)
    {
        try
        {
            return Resolve(self, out var node, out var bridge) ? bridge.CellOf(node, column, row) : 0;
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
            return 0;
        }
    }

    [UnmanagedCallersOnly]
    private static NSRange RowIndexRange(nint self, nint cmd)
    {
        try
        {
            return Resolve(self, out var node, out _) ? AccessibilityBridge.CellRanges(node).Row : NSRange.Empty;
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
            return NSRange.Empty;
        }
    }

    [UnmanagedCallersOnly]
    private static NSRange ColumnIndexRange(nint self, nint cmd)
    {
        try
        {
            return Resolve(self, out var node, out _) ? AccessibilityBridge.CellRanges(node).Column : NSRange.Empty;
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
            return NSRange.Empty;
        }
    }

    [UnmanagedCallersOnly]
    private static nint SortDirection(nint self, nint cmd)
    {
        try
        {
            return Resolve(self, out var node, out _) ? AccessibilityBridge.SortDirectionOf(node) : 0;
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
            return 0;
        }
    }

    [UnmanagedCallersOnly]
    private static nint RowCount(nint self, nint cmd)
    {
        try
        {
            return Resolve(self, out var node, out _) ? Math.Max(0, node.ItemCount) : 0;
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
            return 0;
        }
    }

    [UnmanagedCallersOnly]
    private static byte IsProtected(nint self, nint cmd)
    {
        try
        {
            return ToBool(Resolve(self, out var node, out _) && (node.States & AccessibilityStates.Protected) != 0);
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
            return 0;
        }
    }

    // ---- text ------------------------------------------------------------------------------------------------

    private static bool ResolveText(nint self, out IAccessibilityText text, out AccessibilityBridge bridge)
    {
        if (Resolve(self, out var node, out bridge) && node.Text is { } found)
        {
            text = found;
            return true;
        }
        text = null!;
        return false;
    }

    [UnmanagedCallersOnly]
    private static nint CharacterCount(nint self, nint cmd)
    {
        try
        {
            return ResolveText(self, out var text, out _) ? text.Length : 0;
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
            return 0;
        }
    }

    [UnmanagedCallersOnly]
    private static nint SelectedText(nint self, nint cmd)
    {
        try
        {
            return ResolveText(self, out var text, out _) ? String(text.GetText(text.Selection)) : 0;
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
            return 0;
        }
    }

    [UnmanagedCallersOnly]
    private static NSRange SelectedRange(nint self, nint cmd)
    {
        try
        {
            return ResolveText(self, out var text, out _) ? TextInputRouter.ToNSRange(text.Selection) : NSRange.Empty;
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
            return NSRange.Empty;
        }
    }

    [UnmanagedCallersOnly]
    private static void SetSelectedRange(nint self, nint cmd, NSRange range)
    {
        try
        {
            if (ResolveText(self, out var text, out _) && TextInputRouter.ToTextRange(range, text.Length) is { } selection) text.SetSelection(selection);
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
    }

    [UnmanagedCallersOnly]
    private static NSRange WholeRange(nint self, nint cmd)
    {
        try
        {
            return ResolveText(self, out var text, out _) ? new NSRange(0, (nuint)text.Length) : NSRange.Empty;
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
            return NSRange.Empty;
        }
    }

    [UnmanagedCallersOnly]
    private static nint InsertionLine(nint self, nint cmd)
    {
        try
        {
            return ResolveText(self, out var text, out _) ? text.GetLineAt(text.Selection.End) : 0;
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
            return 0;
        }
    }

    [UnmanagedCallersOnly]
    private static nint StringForRange(nint self, nint cmd, NSRange range)
    {
        try
        {
            return ResolveText(self, out var text, out _) && TextInputRouter.ToTextRange(range, text.Length) is { } within ? String(text.GetText(within)) : 0;
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
            return 0;
        }
    }

    [UnmanagedCallersOnly]
    private static nint LineForIndex(nint self, nint cmd, nint index)
    {
        try
        {
            return ResolveText(self, out var text, out _) ? text.GetLineAt((int)Math.Clamp(index, 0, text.Length)) : 0;
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
            return 0;
        }
    }

    [UnmanagedCallersOnly]
    private static NSRange RangeForLine(nint self, nint cmd, nint line)
    {
        try
        {
            if (!ResolveText(self, out var text, out _) || line < 0 || line > text.GetLineAt(text.Length)) return NSRange.Empty;
            return TextInputRouter.ToNSRange(text.GetLine((int)line));
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
            return NSRange.Empty;
        }
    }

    [UnmanagedCallersOnly]
    private static CGRect FrameForRange(nint self, nint cmd, NSRange range)
    {
        try
        {
            if (!ResolveText(self, out var text, out var bridge) || TextInputRouter.ToTextRange(range, text.Length) is not { } within) return default;
            return bridge.Host.ToScreen(text.GetBounds(within));
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
            return default;
        }
    }

    [UnmanagedCallersOnly]
    private static NSRange RangeForPosition(nint self, nint cmd, CGPoint point)
    {
        try
        {
            if (!ResolveText(self, out var text, out var bridge) || text.GetOffsetAt(bridge.Host.FromScreen(point)) is not { } offset) return NSRange.Empty;
            return new NSRange((nuint)offset, offset < text.Length ? 1u : 0u);
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
            return NSRange.Empty;
        }
    }

    // ---- actions and what is allowed ---------------------------------------------------------------------------

    [UnmanagedCallersOnly]
    private static nint ActionNames(nint self, nint cmd)
    {
        try
        {
            var names = Msg.Send(ObjCRuntime.GetClass("NSMutableArray"), Sel.Get("array"));
            if (Resolve(self, out var node, out _))
            {
                foreach (var (name, action) in AccessibilityBridge.ActionNames)
                {
                    if ((node.Actions & action) != 0) Msg.SendVoid(names, Sel.Get("addObject:"), NSString.Create(name));
                }
            }
            return names;
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
            return 0;
        }
    }

    [UnmanagedCallersOnly]
    private static nint ActionDescription(nint self, nint cmd, nint name)
    {
        try
        {
            return name == 0 ? 0 : Native.NSAccessibilityActionDescription(name);
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
            return 0;
        }
    }

    [UnmanagedCallersOnly]
    private static void PerformAction(nint self, nint cmd, nint name)
    {
        try
        {
            var requested = NSString.ToManaged(name);
            foreach (var (each, action) in AccessibilityBridge.ActionNames)
            {
                if (each == requested && Resolve(self, out var node, out _)) node.Perform(action);
            }
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
    }

    [UnmanagedCallersOnly]
    private static byte SelectorAllowed(nint self, nint cmd, nint selector)
    {
        try
        {
            if (!Resolve(self, out var node, out _)) return 0;
            return ToBool(AccessibilityBridge.Allows(node, Sel.GetName(selector)) ?? Msg.SendSuperBool(self, Class.SuperClass, cmd, selector));
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
            return 0;
        }
    }
}
