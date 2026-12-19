using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using Cis.Interop.Windows;

namespace Cis.Platform.Windows;

// UI Automation's provider interfaces (UIAutomationCore.idl), which the view's accessibility objects implement
// (UiaBridge): slots in the IDL's order (a property's getter, get_X there, is GetX here), every method [PreserveSig]
// with its HRESULT. Our own objects coming back in (a text range compared with another) are taken as the managed
// objects; system objects and what goes out are raw pointers, references the caller holds.

/// <summary>An element as UI Automation reads it (<c>IRawElementProviderSimple</c>): its properties and the patterns it supports.</summary>
[GeneratedComInterface(ExceptionToUnmanagedMarshaller = typeof(ComCallFailure))]
[Guid("D6DD68D1-86FD-4332-8666-9ABEDEA2D24C")]
internal unsafe partial interface IRawElementProviderSimple
{
    [PreserveSig]
    int GetProviderOptions(int* options);

    [PreserveSig]
    int GetPatternProvider(int patternId, void** pattern);

    [PreserveSig]
    int GetPropertyValue(int propertyId, ComVariant* value);

    [PreserveSig]
    int GetHostRawElementProvider(void** host);
}

/// <summary>An element that also shows its context menu on request (<c>IRawElementProviderSimple2</c>).</summary>
[GeneratedComInterface(ExceptionToUnmanagedMarshaller = typeof(ComCallFailure))]
[Guid("A0A839A9-8DA1-4A82-806A-8E0D44E79F56")]
internal unsafe partial interface IRawElementProviderSimple2 : IRawElementProviderSimple
{
    [PreserveSig]
    int ShowContextMenu();
}

/// <summary>An element of a tree of them inside one window (<c>IRawElementProviderFragment</c>): how to get around it, where it is, its focus.</summary>
[GeneratedComInterface(ExceptionToUnmanagedMarshaller = typeof(ComCallFailure))]
[Guid("F7063DA8-8359-439C-9297-BBC5299A7D87")]
internal unsafe partial interface IRawElementProviderFragment
{
    [PreserveSig]
    int Navigate(int direction, void** element);

    [PreserveSig]
    int GetRuntimeId(void** runtimeId);

    [PreserveSig]
    int GetBoundingRectangle(UIAutomation.UiaRect* bounds);

    [PreserveSig]
    int GetEmbeddedFragmentRoots(void** roots);

    [PreserveSig]
    int SetFocus();

    [PreserveSig]
    int GetFragmentRoot(void** root);
}

/// <summary>The root of a window's tree of elements (<c>IRawElementProviderFragmentRoot</c>): which element is at a point, which has the focus.</summary>
[GeneratedComInterface(ExceptionToUnmanagedMarshaller = typeof(ComCallFailure))]
[Guid("620CE2A5-AB8F-40A9-86CB-DE3C75599B58")]
internal unsafe partial interface IRawElementProviderFragmentRoot
{
    [PreserveSig]
    int ElementProviderFromPoint(double x, double y, void** element);

    [PreserveSig]
    int GetFocus(void** element);
}

[GeneratedComInterface(ExceptionToUnmanagedMarshaller = typeof(ComCallFailure))]
[Guid("54FCB24B-E18E-47A2-B4D3-ECCBE77599A2")]
internal partial interface IInvokeProvider
{
    [PreserveSig]
    int Invoke();
}

[GeneratedComInterface(ExceptionToUnmanagedMarshaller = typeof(ComCallFailure))]
[Guid("56D00BD0-C4F4-433C-A836-1A52A57E0892")]
internal unsafe partial interface IToggleProvider
{
    [PreserveSig]
    int Toggle();

    [PreserveSig]
    int GetToggleState(int* state);
}

[GeneratedComInterface(ExceptionToUnmanagedMarshaller = typeof(ComCallFailure))]
[Guid("C7935180-6FB3-4201-B174-7DF73ADBF64A")]
internal unsafe partial interface IValueProvider
{
    [PreserveSig]
    int SetValue(char* value);

    [PreserveSig]
    int GetValue(char** value);

    [PreserveSig]
    int GetIsReadOnly(int* readOnly);
}

[GeneratedComInterface(ExceptionToUnmanagedMarshaller = typeof(ComCallFailure))]
[Guid("36DC7AEF-33E6-4691-AFE1-2BE7274B3D33")]
internal unsafe partial interface IRangeValueProvider
{
    [PreserveSig]
    int SetValue(double value);

    [PreserveSig]
    int GetValue(double* value);

    [PreserveSig]
    int GetIsReadOnly(int* readOnly);

    [PreserveSig]
    int GetMaximum(double* maximum);

    [PreserveSig]
    int GetMinimum(double* minimum);

    [PreserveSig]
    int GetLargeChange(double* change);

    [PreserveSig]
    int GetSmallChange(double* change);
}

[GeneratedComInterface(ExceptionToUnmanagedMarshaller = typeof(ComCallFailure))]
[Guid("D847D3A5-CAB0-4A98-8C32-ECB45C59AD24")]
internal unsafe partial interface IExpandCollapseProvider
{
    [PreserveSig]
    int Expand();

    [PreserveSig]
    int Collapse();

    [PreserveSig]
    int GetExpandCollapseState(int* state);
}

[GeneratedComInterface(ExceptionToUnmanagedMarshaller = typeof(ComCallFailure))]
[Guid("FB8B03AF-3BDF-48D4-BD36-1A65793BE168")]
internal unsafe partial interface ISelectionProvider
{
    [PreserveSig]
    int GetSelection(void** selection);

    [PreserveSig]
    int GetCanSelectMultiple(int* multiple);

    [PreserveSig]
    int GetIsSelectionRequired(int* required);
}

[GeneratedComInterface(ExceptionToUnmanagedMarshaller = typeof(ComCallFailure))]
[Guid("2ACAD808-B2D4-452D-A407-91FF1AD167B2")]
internal unsafe partial interface ISelectionItemProvider
{
    [PreserveSig]
    int Select();

    [PreserveSig]
    int AddToSelection();

    [PreserveSig]
    int RemoveFromSelection();

    [PreserveSig]
    int GetIsSelected(int* selected);

    [PreserveSig]
    int GetSelectionContainer(void** container);
}

[GeneratedComInterface(ExceptionToUnmanagedMarshaller = typeof(ComCallFailure))]
[Guid("2360C714-4BF1-4B26-BA65-9B21316127EB")]
internal partial interface IScrollItemProvider
{
    [PreserveSig]
    int ScrollIntoView();
}

[GeneratedComInterface(ExceptionToUnmanagedMarshaller = typeof(ComCallFailure))]
[Guid("B17D6187-0907-464B-A168-0EF17A1572B1")]
internal unsafe partial interface IGridProvider
{
    [PreserveSig]
    int GetItem(int row, int column, void** item);

    [PreserveSig]
    int GetRowCount(int* count);

    [PreserveSig]
    int GetColumnCount(int* count);
}

[GeneratedComInterface(ExceptionToUnmanagedMarshaller = typeof(ComCallFailure))]
[Guid("D02541F1-FB81-4D64-AE32-F520F8A6DBD1")]
internal unsafe partial interface IGridItemProvider
{
    [PreserveSig]
    int GetRow(int* row);

    [PreserveSig]
    int GetColumn(int* column);

    [PreserveSig]
    int GetRowSpan(int* span);

    [PreserveSig]
    int GetColumnSpan(int* span);

    [PreserveSig]
    int GetContainingGrid(void** grid);
}

[GeneratedComInterface(ExceptionToUnmanagedMarshaller = typeof(ComCallFailure))]
[Guid("9C860395-97B3-490A-B52A-858CC22AF166")]
internal unsafe partial interface ITableProvider
{
    [PreserveSig]
    int GetRowHeaders(void** headers);

    [PreserveSig]
    int GetColumnHeaders(void** headers);

    [PreserveSig]
    int GetRowOrColumnMajor(int* major);
}

[GeneratedComInterface(ExceptionToUnmanagedMarshaller = typeof(ComCallFailure))]
[Guid("B9734FA6-771F-4D78-9C90-2517999349CD")]
internal unsafe partial interface ITableItemProvider
{
    [PreserveSig]
    int GetRowHeaderItems(void** headers);

    [PreserveSig]
    int GetColumnHeaderItems(void** headers);
}

/// <summary>An element's text (<c>ITextProvider</c>): its whole text, the selection and the visible part, each as a range.</summary>
[GeneratedComInterface(ExceptionToUnmanagedMarshaller = typeof(ComCallFailure))]
[Guid("3589C92C-63F3-4367-99BB-ADA653B77CF2")]
internal unsafe partial interface ITextProvider
{
    [PreserveSig]
    int GetSelection(void** ranges);

    [PreserveSig]
    int GetVisibleRanges(void** ranges);

    [PreserveSig]
    int RangeFromChild(IRawElementProviderSimple? child, void** range);

    [PreserveSig]
    int RangeFromPoint(UIAutomation.UiaPoint point, void** range);

    [PreserveSig]
    int GetDocumentRange(void** range);

    [PreserveSig]
    int GetSupportedTextSelection(int* selection);
}

/// <summary>A span of an element's text (<c>ITextRangeProvider</c>), moved by characters, words, lines and the rest.</summary>
[GeneratedComInterface(ExceptionToUnmanagedMarshaller = typeof(ComCallFailure))]
[Guid("5347AD7B-C355-46F8-AFF5-909033582F63")]
internal unsafe partial interface ITextRangeProvider
{
    [PreserveSig]
    int Clone(void** clone);

    [PreserveSig]
    int Compare(ITextRangeProvider? range, int* same);

    [PreserveSig]
    int CompareEndpoints(int endpoint, ITextRangeProvider? target, int targetEndpoint, int* comparison);

    [PreserveSig]
    int ExpandToEnclosingUnit(int unit);

    [PreserveSig]
    int FindAttribute(int attributeId, ComVariant value, int backward, void** found);

    [PreserveSig]
    int FindText(char* text, int backward, int ignoreCase, void** found);

    [PreserveSig]
    int GetAttributeValue(int attributeId, ComVariant* value);

    [PreserveSig]
    int GetBoundingRectangles(void** rectangles);

    [PreserveSig]
    int GetEnclosingElement(void** element);

    [PreserveSig]
    int GetText(int maxLength, char** text);

    [PreserveSig]
    int Move(int unit, int count, int* moved);

    [PreserveSig]
    int MoveEndpointByUnit(int endpoint, int unit, int count, int* moved);

    [PreserveSig]
    int MoveEndpointByRange(int endpoint, ITextRangeProvider? target, int targetEndpoint);

    [PreserveSig]
    int Select();

    [PreserveSig]
    int AddToSelection();

    [PreserveSig]
    int RemoveFromSelection();

    [PreserveSig]
    int ScrollIntoView(int alignToTop);

    [PreserveSig]
    int GetChildren(void** children);
}
