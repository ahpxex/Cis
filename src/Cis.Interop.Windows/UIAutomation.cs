using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace Cis.Interop.Windows;

/// <summary>
/// UI Automation's provider side (<c>UIAutomationCore.idl</c>, <c>UIAutomationClient.idl</c> and
/// <c>UIAutomationCoreApi.h</c>): the ids of properties, patterns, control types and events, and the functions a window
/// answers <c>WM_GETOBJECT</c> and raises events with. Values are those of the Windows SDK (10.0.26100).
/// </summary>
internal static unsafe partial class UIAutomation
{
    /// <summary>The object id of <c>WM_GETOBJECT</c> UI Automation asks a window's root provider with.</summary>
    public const int UiaRootObjectId = -25;

    /// <summary>The first element of a runtime id that UI Automation completes with the window's own (<c>UiaAppendRuntimeId</c>).</summary>
    public const int UiaAppendRuntimeId = 3;

    // Errors a provider answers.
    public const int UIA_E_ELEMENTNOTENABLED = unchecked((int)0x80040200);
    public const int UIA_E_ELEMENTNOTAVAILABLE = unchecked((int)0x80040201);
    public const int UIA_E_NOTSUPPORTED = unchecked((int)0x80040204);
    public const int UIA_E_INVALIDOPERATION = unchecked((int)0x80131509);
    public const int UIA_E_TIMEOUT = unchecked((int)0x80131505);

    // ProviderOptions.
    public const int ProviderOptions_ServerSideProvider = 0x0002;
    public const int ProviderOptions_UseComThreading = 0x0020;

    // NavigateDirection.
    public const int NavigateDirection_Parent = 0;
    public const int NavigateDirection_NextSibling = 1;
    public const int NavigateDirection_PreviousSibling = 2;
    public const int NavigateDirection_FirstChild = 3;
    public const int NavigateDirection_LastChild = 4;

    // StructureChangeType.
    public const int StructureChangeType_ChildAdded = 0;
    public const int StructureChangeType_ChildRemoved = 1;
    public const int StructureChangeType_ChildrenInvalidated = 2;

    // ToggleState, ExpandCollapseState, RowOrColumnMajor, SupportedTextSelection.
    public const int ToggleState_Off = 0;
    public const int ToggleState_On = 1;
    public const int ExpandCollapseState_Collapsed = 0;
    public const int ExpandCollapseState_Expanded = 1;
    public const int ExpandCollapseState_LeafNode = 3;
    public const int RowOrColumnMajor_RowMajor = 0;
    public const int SupportedTextSelection_Single = 1;

    // TextUnit and TextPatternRangeEndpoint.
    public const int TextUnit_Character = 0;
    public const int TextUnit_Format = 1;
    public const int TextUnit_Word = 2;
    public const int TextUnit_Line = 3;
    public const int TextUnit_Paragraph = 4;
    public const int TextUnit_Page = 5;
    public const int TextUnit_Document = 6;
    public const int TextPatternRangeEndpoint_Start = 0;
    public const int TextPatternRangeEndpoint_End = 1;

    // NotificationKind and NotificationProcessing.
    public const int NotificationKind_Other = 4;
    public const int NotificationProcessing_ImportantAll = 0;
    public const int NotificationProcessing_All = 2;

    // Patterns.
    public const int UIA_InvokePatternId = 10000;
    public const int UIA_SelectionPatternId = 10001;
    public const int UIA_ValuePatternId = 10002;
    public const int UIA_RangeValuePatternId = 10003;
    public const int UIA_ExpandCollapsePatternId = 10005;
    public const int UIA_GridPatternId = 10006;
    public const int UIA_GridItemPatternId = 10007;
    public const int UIA_SelectionItemPatternId = 10010;
    public const int UIA_TablePatternId = 10012;
    public const int UIA_TableItemPatternId = 10013;
    public const int UIA_TextPatternId = 10014;
    public const int UIA_TogglePatternId = 10015;
    public const int UIA_ScrollItemPatternId = 10017;

    // Events.
    public const int UIA_StructureChangedEventId = 20002;
    public const int UIA_AutomationPropertyChangedEventId = 20004;
    public const int UIA_AutomationFocusChangedEventId = 20005;
    public const int UIA_LayoutInvalidatedEventId = 20008;
    public const int UIA_SelectionItem_ElementSelectedEventId = 20012;
    public const int UIA_Selection_InvalidatedEventId = 20013;
    public const int UIA_Text_TextSelectionChangedEventId = 20014;
    public const int UIA_Text_TextChangedEventId = 20015;
    public const int UIA_NotificationEventId = 20035;

    // Properties.
    public const int UIA_RuntimeIdPropertyId = 30000;
    public const int UIA_BoundingRectanglePropertyId = 30001;
    public const int UIA_ControlTypePropertyId = 30003;
    public const int UIA_LocalizedControlTypePropertyId = 30004;
    public const int UIA_NamePropertyId = 30005;
    public const int UIA_HasKeyboardFocusPropertyId = 30008;
    public const int UIA_IsKeyboardFocusablePropertyId = 30009;
    public const int UIA_IsEnabledPropertyId = 30010;
    public const int UIA_HelpTextPropertyId = 30013;
    public const int UIA_IsControlElementPropertyId = 30016;
    public const int UIA_IsContentElementPropertyId = 30017;
    public const int UIA_IsPasswordPropertyId = 30019;
    public const int UIA_IsOffscreenPropertyId = 30022;
    public const int UIA_FrameworkIdPropertyId = 30024;
    public const int UIA_ProviderDescriptionPropertyId = 30107;
    public const int UIA_ValueValuePropertyId = 30045;
    public const int UIA_ValueIsReadOnlyPropertyId = 30046;
    public const int UIA_RangeValueValuePropertyId = 30047;
    public const int UIA_RangeValueIsReadOnlyPropertyId = 30048;
    public const int UIA_RangeValueMinimumPropertyId = 30049;
    public const int UIA_RangeValueMaximumPropertyId = 30050;
    public const int UIA_ExpandCollapseExpandCollapseStatePropertyId = 30070;
    public const int UIA_SelectionItemIsSelectedPropertyId = 30079;
    public const int UIA_ToggleToggleStatePropertyId = 30086;
    public const int UIA_PositionInSetPropertyId = 30152;
    public const int UIA_SizeOfSetPropertyId = 30153;
    public const int UIA_LevelPropertyId = 30154;
    public const int UIA_IsDialogPropertyId = 30174;

    // Text attributes.
    public const int UIA_IsHiddenAttributeId = 40013;
    public const int UIA_IsReadOnlyAttributeId = 40015;

    // Control types.
    public const int UIA_ButtonControlTypeId = 50000;
    public const int UIA_CheckBoxControlTypeId = 50002;
    public const int UIA_ComboBoxControlTypeId = 50003;
    public const int UIA_EditControlTypeId = 50004;
    public const int UIA_HyperlinkControlTypeId = 50005;
    public const int UIA_ImageControlTypeId = 50006;
    public const int UIA_ListItemControlTypeId = 50007;
    public const int UIA_ListControlTypeId = 50008;
    public const int UIA_MenuControlTypeId = 50009;
    public const int UIA_MenuBarControlTypeId = 50010;
    public const int UIA_MenuItemControlTypeId = 50011;
    public const int UIA_ProgressBarControlTypeId = 50012;
    public const int UIA_RadioButtonControlTypeId = 50013;
    public const int UIA_SliderControlTypeId = 50015;
    public const int UIA_SpinnerControlTypeId = 50016;
    public const int UIA_TabControlTypeId = 50018;
    public const int UIA_TabItemControlTypeId = 50019;
    public const int UIA_TextControlTypeId = 50020;
    public const int UIA_ToolBarControlTypeId = 50021;
    public const int UIA_TreeControlTypeId = 50023;
    public const int UIA_TreeItemControlTypeId = 50024;
    public const int UIA_GroupControlTypeId = 50026;
    public const int UIA_ThumbControlTypeId = 50027;
    public const int UIA_DataItemControlTypeId = 50029;
    public const int UIA_DocumentControlTypeId = 50030;
    public const int UIA_PaneControlTypeId = 50033;
    public const int UIA_HeaderItemControlTypeId = 50035;
    public const int UIA_TitleBarControlTypeId = 50037;
    public const int UIA_TableControlTypeId = 50036;
    public const int UIA_SeparatorControlTypeId = 50038;

    /// <summary>A rectangle on the screen, in physical pixels.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct UiaRect
    {
        public double Left;
        public double Top;
        public double Width;
        public double Height;
    }

    /// <summary>A point on the screen, in physical pixels.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct UiaPoint
    {
        public double X;
        public double Y;
    }

    /// <summary>Answers <c>WM_GETOBJECT</c> with the window's root provider.</summary>
    [LibraryImport("uiautomationcore.dll")]
    public static partial nint UiaReturnRawElementProvider(nint hwnd, nuint wParam, nint lParam, void* provider);

    /// <summary>The provider UI Automation keeps for the window itself (its name, its frame), which a root provider names as its host.</summary>
    [LibraryImport("uiautomationcore.dll")]
    public static partial int UiaHostProviderFromHwnd(nint hwnd, void** provider);

    /// <summary>Whether any client listens for events now: raising them is skipped otherwise.</summary>
    [LibraryImport("uiautomationcore.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool UiaClientsAreListening();

    [LibraryImport("uiautomationcore.dll")]
    public static partial int UiaRaiseAutomationEvent(void* provider, int eventId);

    [LibraryImport("uiautomationcore.dll")]
    public static partial int UiaRaiseAutomationPropertyChangedEvent(void* provider, int propertyId, ComVariant oldValue, ComVariant newValue);

    [LibraryImport("uiautomationcore.dll")]
    public static partial int UiaRaiseStructureChangedEvent(void* provider, int structureChangeType, int* runtimeId, int runtimeIdLength);

    /// <summary>Lets go of a provider whose element is gone: clients holding it are told it is no longer available.</summary>
    [LibraryImport("uiautomationcore.dll")]
    public static partial int UiaDisconnectProvider(void* provider);

    /// <summary>The value an attribute a text range doesn't support reads as (an <c>IUnknown</c> the caller releases).</summary>
    [LibraryImport("uiautomationcore.dll")]
    public static partial int UiaGetReservedNotSupportedValue(void** value);

    private static readonly delegate* unmanaged[Stdcall]<void*, int, int, char*, char*, int> s_raiseNotification = FindRaiseNotification();

    /// <summary>Whether this Windows raises notifications (<c>UiaRaiseNotificationEvent</c>, from Windows 10 1709).</summary>
    public static bool CanRaiseNotifications => s_raiseNotification is not null;

    /// <summary>
    /// Raises a notification for assistive technology to read <paramref name="displayString"/> (BSTRs, the caller's to
    /// free); E_NOTIMPL where this Windows has no such event.
    /// </summary>
    public static int UiaRaiseNotificationEvent(void* provider, int kind, int processing, char* displayString, char* activityId) =>
        s_raiseNotification is null ? Ole32.E_NOTIMPL : s_raiseNotification(provider, kind, processing, displayString, activityId);

    private static delegate* unmanaged[Stdcall]<void*, int, int, char*, char*, int> FindRaiseNotification() =>
        NativeLibrary.TryLoad("uiautomationcore.dll", typeof(UIAutomation).Assembly, DllImportSearchPath.System32, out var library) && NativeLibrary.TryGetExport(library, "UiaRaiseNotificationEvent", out var export)
            ? (delegate* unmanaged[Stdcall]<void*, int, int, char*, char*, int>)export
            : null;
}
