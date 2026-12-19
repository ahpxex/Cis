using System.Runtime.InteropServices.Marshalling;
using Cis.Interop.Windows;
using static Cis.Interop.Windows.UIAutomation;

namespace Cis.Platform.Windows;

/// <summary>
/// The provider of a view's window as the root of its elements: the handler's top-level nodes are its children, and
/// which node is at a point or has the focus is asked of it. Its own properties (name, control type, bounds) are the
/// window's, which UI Automation reads from the window itself (<c>UiaHostProviderFromHwnd</c>), so it answers none.
/// </summary>
[GeneratedComClass]
internal sealed unsafe partial class UiaRoot(UiaBridge bridge) : IRawElementProviderSimple, IRawElementProviderFragment, IRawElementProviderFragmentRoot
{
    // ---- IRawElementProviderSimple -----------------------------------------------------------------------------

    public int GetProviderOptions(int* options)
    {
        *options = ProviderOptions_ServerSideProvider | ProviderOptions_UseComThreading;
        return Ole32.NOERROR;
    }

    public int GetPatternProvider(int patternId, void** pattern)
    {
        *pattern = null;
        return Ole32.NOERROR;
    }

    public int GetPropertyValue(int propertyId, ComVariant* value)
    {
        *value = default;
        return Ole32.NOERROR;
    }

    public int GetHostRawElementProvider(void** host)
    {
        *host = null;
        if (!bridge.IsOpen) return UIA_E_ELEMENTNOTAVAILABLE;
        void* provider;
        var hr = UiaHostProviderFromHwnd(bridge.View.Handle, &provider);
        if (hr >= 0) *host = provider;
        return hr;
    }

    // ---- IRawElementProviderFragment ---------------------------------------------------------------------------

    public int Navigate(int direction, void** element)
    {
        *element = null;
        if (direction is not (NavigateDirection_FirstChild or NavigateDirection_LastChild)) return Ole32.NOERROR;
        UiaNode? found = null;
        var hr = bridge.OnUiThread(() =>
        {
            found = bridge.ChildOf(null, direction == NavigateDirection_LastChild);
            return Ole32.NOERROR;
        });
        if (hr >= 0 && found is not null) *element = ComObjects.InterfaceOf<IRawElementProviderFragment>(found);
        return hr;
    }

    public int GetRuntimeId(void** runtimeId)
    {
        // The window's own, which UI Automation gives the root.
        *runtimeId = null;
        return Ole32.NOERROR;
    }

    public int GetBoundingRectangle(UiaRect* bounds)
    {
        // The window's own.
        *bounds = default;
        return Ole32.NOERROR;
    }

    public int GetEmbeddedFragmentRoots(void** roots)
    {
        *roots = null;
        return Ole32.NOERROR;
    }

    public int SetFocus() => Ole32.NOERROR;

    public int GetFragmentRoot(void** root)
    {
        *root = ComObjects.InterfaceOf<IRawElementProviderFragmentRoot>(this);
        return Ole32.NOERROR;
    }

    // ---- IRawElementProviderFragmentRoot -----------------------------------------------------------------------

    public int ElementProviderFromPoint(double x, double y, void** element)
    {
        *element = null;
        UiaNode? found = null;
        var hr = bridge.OnUiThread(() =>
        {
            found = bridge.NodeAt(x, y);
            return Ole32.NOERROR;
        });
        if (hr >= 0 && found is not null) *element = ComObjects.InterfaceOf<IRawElementProviderFragment>(found);
        return hr;
    }

    public int GetFocus(void** element)
    {
        *element = null;
        UiaNode? found = null;
        var hr = bridge.OnUiThread(() =>
        {
            found = bridge.Focused();
            return Ole32.NOERROR;
        });
        if (hr >= 0 && found is not null) *element = ComObjects.InterfaceOf<IRawElementProviderFragment>(found);
        return hr;
    }
}
