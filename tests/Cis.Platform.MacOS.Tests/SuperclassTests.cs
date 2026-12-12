using Cis.Interop.ObjC;

namespace Cis.Platform.MacOS.Tests;

/// <summary>
/// Every method of the backend's classes that calls up to its superclass calls one the superclass has: a message it
/// doesn't understand raises an Objective-C exception, which no try/catch in a callback stops and which ends the
/// process. Many of these calls only happen in a real window, with a person typing or assistive technology reading.
/// </summary>
public class SuperclassTests
{
    static SuperclassTests() => Frameworks.EnsureAppKitLoaded();

    public static TheoryData<string, string> Calls => new()
    {
        { "view", "keyDown:" },
        { "view", "keyUp:" },
        { "view", "flagsChanged:" },
        { "view", "performKeyEquivalent:" },
        { "view", "inputContext" },
        { "view", "updateTrackingAreas" },
        { "view", "setFrameSize:" },
        { "view", "viewDidChangeBackingProperties" },
        { "view", "viewWillStartLiveResize" },
        { "view", "viewDidEndLiveResize" },
        { "view", "accessibilityChildren" },
        { "view", "accessibilityHitTest:" },
        { "view", "accessibilityFocusedUIElement" },
        { "element", "isAccessibilitySelectorAllowed:" },
        { "element", "accessibilityAttributeNames" },
        { "element", "accessibilityAttributeValue:" },
    };

    [Theory]
    [MemberData(nameof(Calls))]
    public void A_method_calling_up_calls_one_the_superclass_has(string owner, string selector)
    {
        var superclass = owner == "view" ? CocoaClasses.View.SuperClass : AccessibilityElements.Class.SuperClass;
        Assert.True(Msg.SendBool(superclass, Sel.Get("instancesRespondToSelector:"), Sel.Get(selector)), selector);
    }

    [Fact]
    public void The_superclass_lacks_the_action_methods_the_element_answers_itself()
    {
        foreach (var selector in new[] { "accessibilityActionNames", "accessibilityActionDescription:", "accessibilityPerformAction:" })
        {
            Assert.False(Msg.SendBool(AccessibilityElements.Class.SuperClass, Sel.Get("instancesRespondToSelector:"), Sel.Get(selector)), selector);
            Assert.True(Msg.SendBool(AccessibilityElements.Class.Handle, Sel.Get("instancesRespondToSelector:"), Sel.Get(selector)), selector);
        }
    }
}
