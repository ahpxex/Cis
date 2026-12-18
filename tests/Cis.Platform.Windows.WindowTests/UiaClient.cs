using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using Cis.Interop.Windows;

namespace Cis.Platform.Windows.WindowTests;

/// <summary>
/// A UI Automation client, as Narrator and NVDA are one (<c>CUIAutomation8</c>, <c>UIAutomationClient.idl</c>), for
/// the window tests to read and drive the view's providers with from another thread, as a client in another process
/// would: its objects are called by their vtables' slots (as <see cref="Com"/> calls the system's), and its event
/// handlers are COM objects of the test's own that record what they hear.
/// </summary>
/// <remarks>Called only off the UI thread: a client calling its own UI thread's providers waits for that thread.</remarks>
internal static unsafe class UiaClient
{
    public const int TreeScope_Element = 1;
    public const int TreeScope_Subtree = 7;

    private static readonly Guid s_clsid = new("E22AD333-B25F-460C-83D0-0581107395C9");
    private static readonly Guid s_iidAutomation = new("30CBE57D-D9D0-452A-AB13-7AC5AC4825EE");
    private static readonly Guid s_iidAutomation5 = new("25F700C8-D816-4057-A9DC-3CBDEE77E256");

    public static readonly Guid IidInvoke = new("FB377FBE-8EA6-46D5-9C73-6499642D3059");
    public static readonly Guid IidToggle = new("94CF8058-9B8D-4AB9-8BFD-4CD0A33C8C70");
    public static readonly Guid IidValue = new("A94CD8B1-0844-4CD6-9D2D-640537AB39E9");
    public static readonly Guid IidRangeValue = new("59213F4F-7346-49E5-B120-80555987A148");
    public static readonly Guid IidText = new("32EBA289-3583-42C9-9C59-3B6D9A1E9B6A");
    public static readonly Guid IidSelection = new("5ED5202E-B2AC-47A6-B638-4B0BF140D78E");
    public static readonly Guid IidExpandCollapse = new("619BE086-1F4E-4EE4-BAFA-210128738730");

    private static void* Slot(void* obj, int slot) => (*(void***)obj)[slot];

    public static void Release(void* obj)
    {
        if (obj is not null) _ = ((IUnknown*)obj)->Release();
    }

    /// <summary>A new client (<c>IUIAutomation</c>).</summary>
    public static void* Create()
    {
        var clsid = s_clsid;
        var iid = s_iidAutomation;
        void* automation;
        Com.ThrowIfFailed(Ole32.CoCreateInstance(&clsid, null, Ole32.CLSCTX_INPROC_SERVER, &iid, &automation), "CoCreateInstance(CUIAutomation8)");
        return automation;
    }

    public static void* ElementFromHandle(void* automation, nint hwnd)
    {
        void* element = null;
        Com.ThrowIfFailed(((delegate* unmanaged[Stdcall]<void*, nint, void**, int>)Slot(automation, 6))(automation, hwnd, &element), "ElementFromHandle");
        return element;
    }

    public static void* ElementFromPoint(void* automation, User32.POINT point)
    {
        void* element = null;
        Com.ThrowIfFailed(((delegate* unmanaged[Stdcall]<void*, User32.POINT, void**, int>)Slot(automation, 7))(automation, point, &element), "ElementFromPoint");
        return element;
    }

    public static void* FocusedElement(void* automation)
    {
        void* element = null;
        Com.ThrowIfFailed(((delegate* unmanaged[Stdcall]<void*, void**, int>)Slot(automation, 8))(automation, &element), "GetFocusedElement");
        return element;
    }

    public static void* RawViewWalker(void* automation)
    {
        void* walker = null;
        Com.ThrowIfFailed(((delegate* unmanaged[Stdcall]<void*, void**, int>)Slot(automation, 16))(automation, &walker), "get_RawViewWalker");
        return walker;
    }

    public static void* FirstChild(void* walker, void* element) => Walk(walker, 4, element);

    public static void* NextSibling(void* walker, void* element) => Walk(walker, 6, element);

    public static void* Parent(void* walker, void* element) => Walk(walker, 3, element);

    private static void* Walk(void* walker, int slot, void* element)
    {
        void* found = null;
        _ = ((delegate* unmanaged[Stdcall]<void*, void*, void**, int>)Slot(walker, slot))(walker, element, &found);
        return found;
    }

    /// <summary>The children of <paramref name="element"/> in the raw view, each a reference the caller releases.</summary>
    public static List<nint> Children(void* walker, void* element)
    {
        var children = new List<nint>();
        var child = FirstChild(walker, element);
        while (child is not null)
        {
            children.Add((nint)child);
            child = NextSibling(walker, child);
        }
        return children;
    }

    public static string Name(void* element)
    {
        char* name = null;
        var hr = ((delegate* unmanaged[Stdcall]<void*, char**, int>)Slot(element, 23))(element, &name);
        var text = OleAut32.ReadString(name);
        OleAut32.SysFreeString(name);
        return hr < 0 ? $"(0x{hr:X8})" : text;
    }

    public static int ControlType(void* element)
    {
        var type = 0;
        _ = ((delegate* unmanaged[Stdcall]<void*, int*, int>)Slot(element, 21))(element, &type);
        return type;
    }

    public static User32.RECT Bounds(void* element)
    {
        var bounds = default(User32.RECT);
        _ = ((delegate* unmanaged[Stdcall]<void*, User32.RECT*, int>)Slot(element, 43))(element, &bounds);
        return bounds;
    }

    /// <summary>A property's current value, which the caller disposes, and the HRESULT reading it.</summary>
    public static int Property(void* element, int propertyId, out ComVariant value)
    {
        ComVariant read;
        var hr = ((delegate* unmanaged[Stdcall]<void*, int, ComVariant*, int>)Slot(element, 10))(element, propertyId, &read);
        value = hr >= 0 ? read : default;
        return hr;
    }

    public static int SetFocus(void* element) => ((delegate* unmanaged[Stdcall]<void*, int>)Slot(element, 3))(element);

    /// <summary>The element's pattern as its client interface <paramref name="iid"/>, or null when it doesn't support it.</summary>
    public static void* Pattern(void* element, int patternId, Guid iid)
    {
        void* pattern = null;
        _ = ((delegate* unmanaged[Stdcall]<void*, int, Guid*, void**, int>)Slot(element, 14))(element, patternId, &iid, &pattern);
        return pattern;
    }

    /// <summary>Calls a pattern's method that takes nothing (Invoke, Toggle, Expand, Collapse, Select).</summary>
    public static int Call(void* obj, int slot) => ((delegate* unmanaged[Stdcall]<void*, int>)Slot(obj, slot))(obj);

    public static int ReadInt(void* obj, int slot)
    {
        var value = 0;
        _ = ((delegate* unmanaged[Stdcall]<void*, int*, int>)Slot(obj, slot))(obj, &value);
        return value;
    }

    public static double ReadDouble(void* obj, int slot)
    {
        var value = double.NaN;
        _ = ((delegate* unmanaged[Stdcall]<void*, double*, int>)Slot(obj, slot))(obj, &value);
        return value;
    }

    public static string ReadString(void* obj, int slot)
    {
        char* value = null;
        var hr = ((delegate* unmanaged[Stdcall]<void*, char**, int>)Slot(obj, slot))(obj, &value);
        var text = OleAut32.ReadString(value);
        OleAut32.SysFreeString(value);
        return hr < 0 ? $"(0x{hr:X8})" : text;
    }

    public static void* ReadObject(void* obj, int slot)
    {
        void* value = null;
        _ = ((delegate* unmanaged[Stdcall]<void*, void**, int>)Slot(obj, slot))(obj, &value);
        return value;
    }

    /// <summary><c>IUIAutomationValuePattern::SetValue</c>.</summary>
    public static int SetValue(void* pattern, string value)
    {
        var text = OleAut32.AllocString(value);
        try
        {
            return ((delegate* unmanaged[Stdcall]<void*, char*, int>)Slot(pattern, 3))(pattern, text);
        }
        finally
        {
            OleAut32.SysFreeString(text);
        }
    }

    /// <summary><c>IUIAutomationRangeValuePattern::SetValue</c>.</summary>
    public static int SetValue(void* pattern, double value) => ((delegate* unmanaged[Stdcall]<void*, double, int>)Slot(pattern, 3))(pattern, value);

    // ---- text ranges (IUIAutomationTextRange) -------------------------------------------------------------------

    public static void* Clone(void* range) => ReadObject(range, 3);

    public static int ExpandToEnclosingUnit(void* range, int unit) => ((delegate* unmanaged[Stdcall]<void*, int, int>)Slot(range, 6))(range, unit);

    public static string Text(void* range)
    {
        char* text = null;
        var hr = ((delegate* unmanaged[Stdcall]<void*, int, char**, int>)Slot(range, 12))(range, -1, &text);
        var read = OleAut32.ReadString(text);
        OleAut32.SysFreeString(text);
        return hr < 0 ? $"(0x{hr:X8})" : read;
    }

    public static int Move(void* range, int unit, int count)
    {
        var moved = 0;
        _ = ((delegate* unmanaged[Stdcall]<void*, int, int, int*, int>)Slot(range, 13))(range, unit, count, &moved);
        return moved;
    }

    /// <summary>Whether two ranges span the same text: the HRESULT, and the answer in <paramref name="same"/>.</summary>
    public static int Compare(void* range, void* other, out bool same)
    {
        var answer = 0;
        var hr = ((delegate* unmanaged[Stdcall]<void*, void*, int*, int>)Slot(range, 4))(range, other, &answer);
        same = answer != 0;
        return hr;
    }

    /// <summary>How far one range's endpoint is from another's (negative before it): the HRESULT, the distance in <paramref name="distance"/>.</summary>
    public static int CompareEndpoints(void* range, int endpoint, void* other, int otherEndpoint, out int distance)
    {
        var answer = 0;
        var hr = ((delegate* unmanaged[Stdcall]<void*, int, void*, int, int*, int>)Slot(range, 5))(range, endpoint, other, otherEndpoint, &answer);
        distance = answer;
        return hr;
    }

    /// <summary>Moves one endpoint by <paramref name="count"/> units: the HRESULT, how many it moved in <paramref name="moved"/>.</summary>
    public static int MoveEndpointByUnit(void* range, int endpoint, int unit, int count, out int moved)
    {
        var answer = 0;
        var hr = ((delegate* unmanaged[Stdcall]<void*, int, int, int, int*, int>)Slot(range, 14))(range, endpoint, unit, count, &answer);
        moved = answer;
        return hr;
    }

    public static int MoveEndpointByRange(void* range, int endpoint, void* target, int targetEndpoint) =>
        ((delegate* unmanaged[Stdcall]<void*, int, void*, int, int>)Slot(range, 15))(range, endpoint, target, targetEndpoint);

    public static int Select(void* range) => Call(range, 16);

    /// <summary>The rectangles a range's lines take on the screen, four numbers each.</summary>
    public static double[] BoundingRectangles(void* range)
    {
        void* array = null;
        _ = ((delegate* unmanaged[Stdcall]<void*, void**, int>)Slot(range, 10))(range, &array);
        try
        {
            return OleAut32.ReadDoubleArray(array);
        }
        finally
        {
            if (array is not null) _ = OleAut32.SafeArrayDestroy(array);
        }
    }

    // ---- arrays (IUIAutomationElementArray, IUIAutomationTextRangeArray) -----------------------------------------

    public static int Length(void* array) => ReadInt(array, 3);

    public static void* Element(void* array, int index)
    {
        void* element = null;
        _ = ((delegate* unmanaged[Stdcall]<void*, int, void**, int>)Slot(array, 4))(array, index, &element);
        return element;
    }

    // ---- events ----------------------------------------------------------------------------------------------

    public static int AddFocusChangedHandler(void* automation, UiaEvents events)
    {
        var handler = ComObjects.InterfaceOf<IUIAutomationFocusChangedEventHandler>(events);
        try
        {
            return ((delegate* unmanaged[Stdcall]<void*, void*, void*, int>)Slot(automation, 39))(automation, null, handler);
        }
        finally
        {
            Release(handler);
        }
    }

    public static int AddPropertyChangedHandler(void* automation, void* element, int scope, UiaEvents events, ReadOnlySpan<int> properties)
    {
        var handler = ComObjects.InterfaceOf<IUIAutomationPropertyChangedEventHandler>(events);
        try
        {
            fixed (int* ids = properties)
            {
                return ((delegate* unmanaged[Stdcall]<void*, void*, int, void*, void*, int*, int, int>)Slot(automation, 34))(automation, element, scope, null, handler, ids, properties.Length);
            }
        }
        finally
        {
            Release(handler);
        }
    }

    public static int AddAutomationEventHandler(void* automation, int eventId, void* element, int scope, UiaEvents events)
    {
        var handler = ComObjects.InterfaceOf<IUIAutomationEventHandler>(events);
        try
        {
            return ((delegate* unmanaged[Stdcall]<void*, int, void*, int, void*, void*, int>)Slot(automation, 32))(automation, eventId, element, scope, null, handler);
        }
        finally
        {
            Release(handler);
        }
    }

    /// <summary>Listens for notifications (<c>IUIAutomation5</c>, Windows 10 1709 on); E_NOINTERFACE before.</summary>
    public static int AddNotificationHandler(void* automation, void* element, int scope, UiaEvents events)
    {
        var iid = s_iidAutomation5;
        void* automation5 = null;
        var hr = ((IUnknown*)automation)->QueryInterface(&iid, &automation5);
        if (hr < 0) return hr;
        var handler = ComObjects.InterfaceOf<IUIAutomationNotificationEventHandler>(events);
        try
        {
            return ((delegate* unmanaged[Stdcall]<void*, void*, int, void*, void*, int>)Slot(automation5, 68))(automation5, element, scope, null, handler);
        }
        finally
        {
            Release(handler);
            Release(automation5);
        }
    }

    public static int RemoveAllEventHandlers(void* automation) => Call(automation, 41);

}

/// <summary>What the test's client hears: each event as a line, in the order heard, on UI Automation's threads.</summary>
[GeneratedComClass]
internal sealed unsafe partial class UiaEvents : IUIAutomationFocusChangedEventHandler, IUIAutomationPropertyChangedEventHandler,
    IUIAutomationEventHandler, IUIAutomationNotificationEventHandler
{
    public ConcurrentQueue<string> Heard { get; } = new();

    public int HandleFocusChangedEvent(void* sender)
    {
        Heard.Enqueue($"focus {UiaClient.Name(sender)}");
        return 0;
    }

    public int HandlePropertyChangedEvent(void* sender, int propertyId, ComVariant newValue)
    {
        var value = newValue.VarType switch
        {
            VarEnum.VT_BSTR => newValue.As<string>(),
            VarEnum.VT_BOOL => newValue.As<bool>().ToString(),
            VarEnum.VT_I4 => newValue.As<int>().ToString(System.Globalization.CultureInfo.InvariantCulture),
            VarEnum.VT_R8 => newValue.As<double>().ToString(System.Globalization.CultureInfo.InvariantCulture),
            var type => type.ToString(),
        };
        Heard.Enqueue($"property {propertyId} of {UiaClient.Name(sender)}: {value}");
        return 0;
    }

    public int HandleAutomationEvent(void* sender, int eventId)
    {
        Heard.Enqueue($"event {eventId} of {UiaClient.Name(sender)}");
        return 0;
    }

    public int HandleNotificationEvent(void* sender, int kind, int processing, char* displayString, char* activityId)
    {
        Heard.Enqueue($"notification {kind} {processing} {OleAut32.ReadString(displayString)} ({OleAut32.ReadString(activityId)})");
        return 0;
    }
}

[GeneratedComInterface]
[Guid("C270F6B5-5C69-4290-9745-7A7F97169468")]
internal unsafe partial interface IUIAutomationFocusChangedEventHandler
{
    [PreserveSig]
    int HandleFocusChangedEvent(void* sender);
}

[GeneratedComInterface]
[Guid("40CD37D4-C756-4B0C-8C6F-BDDFEEB13B50")]
internal unsafe partial interface IUIAutomationPropertyChangedEventHandler
{
    [PreserveSig]
    int HandlePropertyChangedEvent(void* sender, int propertyId, ComVariant newValue);
}

[GeneratedComInterface]
[Guid("146C3C17-F12E-4E22-8C27-F894B9B79C69")]
internal unsafe partial interface IUIAutomationEventHandler
{
    [PreserveSig]
    int HandleAutomationEvent(void* sender, int eventId);
}

[GeneratedComInterface]
[Guid("C7CB2637-E6C2-4D0C-85DE-4948C02175C7")]
internal unsafe partial interface IUIAutomationNotificationEventHandler
{
    [PreserveSig]
    int HandleNotificationEvent(void* sender, int kind, int processing, char* displayString, char* activityId);
}
