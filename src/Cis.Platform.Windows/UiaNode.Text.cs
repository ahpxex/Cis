using Cis.Interop.Windows;
using static Cis.Interop.Windows.UIAutomation;

namespace Cis.Platform.Windows;

// The text pattern of an editable or a text to read (ITextProvider): its ranges are UiaTextRanges.
internal sealed unsafe partial class UiaNode
{
    int ITextProvider.GetSelection(void** ranges)
    {
        *ranges = null;
        UiaTextRange? selection = null;
        var hr = Read(node =>
        {
            if (node.Text is not { } text) return UIA_E_ELEMENTNOTAVAILABLE;
            var selected = text.Selection;
            selection = new UiaTextRange(this, selected.Start, selected.End);
            return Ole32.NOERROR;
        });
        if (hr >= 0) *ranges = RangeArray(selection!);
        return hr;
    }

    int ITextProvider.GetVisibleRanges(void** ranges)
    {
        *ranges = null;
        UiaTextRange? visible = null;
        var hr = Read(node =>
        {
            if (node.Text is not { } text) return UIA_E_ELEMENTNOTAVAILABLE;
            // From the line at the top left of what shows of the node to the one at its bottom right.
            var shown = node.Bounds.Intersect(_bridge.View.ContentRect);
            var length = text.Length;
            var start = 0;
            var end = length;
            if (shown.Width > 0 && shown.Height > 0)
            {
                if (text.GetOffsetAt(new Point(shown.X, shown.Y)) is { } first) start = text.GetLine(text.GetLineAt(first)).Start;
                if (text.GetOffsetAt(new Point(shown.Right - 1, shown.Bottom - 1)) is { } last) end = text.GetLine(text.GetLineAt(last)).End;
            }
            visible = new UiaTextRange(this, Math.Clamp(start, 0, length), Math.Clamp(end, Math.Clamp(start, 0, length), length));
            return Ole32.NOERROR;
        });
        if (hr >= 0) *ranges = RangeArray(visible!);
        return hr;
    }

    int ITextProvider.RangeFromChild(IRawElementProviderSimple? child, void** range)
    {
        *range = null;
        if (child is not UiaNode linked) return Ole32.E_INVALIDARG;
        UiaTextRange? found = null;
        var hr = Read(node =>
        {
            if (node.Text is not { } text) return UIA_E_ELEMENTNOTAVAILABLE;
            if (linked.Node is not { IsAlive: true } link || link.Parent != node) return Ole32.E_INVALIDARG;
            // A link's words, from the character at its first line's start to the one at its last line's end.
            var bounds = link.Bounds;
            var middle = bounds.Y + (bounds.Height / 2);
            if (text.GetOffsetAt(new Point(bounds.X + 1, middle)) is not { } start) return Ole32.E_INVALIDARG;
            var end = text.GetOffsetAt(new Point(bounds.Right - 1, middle)) is { } last ? Math.Min(text.Length, last + 1) : start;
            found = new UiaTextRange(this, start, Math.Max(start, end));
            return Ole32.NOERROR;
        });
        if (hr >= 0) *range = ComObjects.InterfaceOf<ITextRangeProvider>(found!);
        return hr;
    }

    int ITextProvider.RangeFromPoint(UiaPoint point, void** range)
    {
        *range = null;
        UiaTextRange? found = null;
        var hr = Read(node =>
        {
            if (node.Text is not { } text) return UIA_E_ELEMENTNOTAVAILABLE;
            var at = _bridge.View.FromScreen(point.X, point.Y);
            // Off the text, the nearest of its ends.
            var bounds = node.Bounds;
            var offset = text.GetOffsetAt(at) ?? (at.Y < bounds.Y || (at.Y < bounds.Bottom && at.X < bounds.X) ? 0 : text.Length);
            found = new UiaTextRange(this, offset, offset);
            return Ole32.NOERROR;
        });
        if (hr >= 0) *range = ComObjects.InterfaceOf<ITextRangeProvider>(found!);
        return hr;
    }

    int ITextProvider.GetDocumentRange(void** range)
    {
        *range = null;
        UiaTextRange? document = null;
        var hr = Read(node =>
        {
            if (node.Text is not { } text) return UIA_E_ELEMENTNOTAVAILABLE;
            document = new UiaTextRange(this, 0, text.Length);
            return Ole32.NOERROR;
        });
        if (hr >= 0) *range = ComObjects.InterfaceOf<ITextRangeProvider>(document!);
        return hr;
    }

    int ITextProvider.GetSupportedTextSelection(int* selection)
    {
        *selection = SupportedTextSelection_Single;
        return _node is null ? UIA_E_ELEMENTNOTAVAILABLE : Ole32.NOERROR;
    }

    /// <summary>A <c>SAFEARRAY</c> holding the one range's <c>ITextRangeProvider</c> pointer.</summary>
    private static void* RangeArray(UiaTextRange range)
    {
        var pointer = (nint)ComObjects.InterfaceOf<ITextRangeProvider>(range);
        try
        {
            return OleAut32.UnknownArray([pointer]);
        }
        finally
        {
            _ = ((IUnknown*)pointer)->Release();
        }
    }
}
