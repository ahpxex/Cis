using System.Runtime.InteropServices.Marshalling;
using Cis.Interop.Windows;
using static Cis.Interop.Windows.UIAutomation;

namespace Cis.Platform.Windows;

/// <summary>
/// A span of a node's text as UI Automation reads it (<c>ITextRangeProvider</c>): two offsets, moved and expanded by
/// the units of <see cref="UiaTextUnits"/>, and kept within the text as it changes (offsets past its end read as its end).
/// </summary>
/// <remarks>
/// A range reads its node on the UI thread, as the node's provider does (<see cref="UiaNode.Read"/>), and answers
/// <c>UIA_E_ELEMENTNOTAVAILABLE</c> once the node died. The text has no attributes of its own but whether it is read-only
/// (and never hidden): every other attribute reads as UI Automation's value for not supported.
/// </remarks>
[GeneratedComClass]
internal sealed unsafe partial class UiaTextRange(UiaNode owner, int start, int end) : ITextRangeProvider
{
    private int _start = start;
    private int _end = end;

    public UiaNode Owner => owner;

    /// <summary>Runs <paramref name="read"/> with the node's text on the UI thread, the range first kept within it.</summary>
    private int Read(Func<IAccessibilityNode, IAccessibilityText, int> read) => owner.Read(node =>
    {
        if (node.Text is not { } text) return UIA_E_ELEMENTNOTAVAILABLE;
        var length = text.Length;
        _start = Math.Clamp(_start, 0, length);
        _end = Math.Clamp(_end, _start, length);
        return read(node, text);
    });

    public int Clone(void** clone)
    {
        *clone = null;
        UiaTextRange? copy = null;
        var hr = Read((_, _) =>
        {
            copy = new UiaTextRange(owner, _start, _end);
            return Ole32.NOERROR;
        });
        if (hr >= 0) *clone = ComObjects.InterfaceOf<ITextRangeProvider>(copy!);
        return hr;
    }

    public int Compare(ITextRangeProvider? range, int* same)
    {
        *same = 0;
        if (range is not UiaTextRange other || other.Owner != owner) return Ole32.E_INVALIDARG;
        var read = false;
        var hr = Read((_, text) =>
        {
            var length = text.Length;
            read = _start == Math.Clamp(other._start, 0, length) && _end == Math.Clamp(other._end, Math.Clamp(other._start, 0, length), length);
            return Ole32.NOERROR;
        });
        if (hr >= 0) *same = read ? 1 : 0;
        return hr;
    }

    public int CompareEndpoints(int endpoint, ITextRangeProvider? target, int targetEndpoint, int* comparison)
    {
        *comparison = 0;
        if (target is not UiaTextRange other || other.Owner != owner) return Ole32.E_INVALIDARG;
        var read = 0;
        var hr = Read((_, text) =>
        {
            var length = text.Length;
            var mine = endpoint == TextPatternRangeEndpoint_Start ? _start : _end;
            var theirs = Math.Clamp(targetEndpoint == TextPatternRangeEndpoint_Start ? other._start : other._end, 0, length);
            read = Math.Sign(mine - theirs);
            return Ole32.NOERROR;
        });
        if (hr >= 0) *comparison = read;
        return hr;
    }

    public int ExpandToEnclosingUnit(int unit) => Read((_, text) =>
    {
        var units = UiaTextUnits.Of(text);
        var enclosing = units.Enclosing(unit, _start);
        (_start, _end) = (enclosing.Start, enclosing.End);
        return Ole32.NOERROR;
    });

    public int FindAttribute(int attributeId, ComVariant value, int backward, void** found)
    {
        *found = null;
        UiaTextRange? match = null;
        // The read-only attribute is the whole text's: the range matches as a whole, or nowhere.
        var wanted = attributeId == UIA_IsReadOnlyAttributeId && value.VarType == System.Runtime.InteropServices.VarEnum.VT_BOOL ? value.As<bool>() : (bool?)null;
        var hr = Read((node, _) =>
        {
            if (wanted is { } readOnly && readOnly == IsReadOnly(node)) match = new UiaTextRange(owner, _start, _end);
            return Ole32.NOERROR;
        });
        if (hr >= 0 && match is not null) *found = ComObjects.InterfaceOf<ITextRangeProvider>(match);
        return hr;
    }

    public int FindText(char* text, int backward, int ignoreCase, void** found)
    {
        *found = null;
        var sought = new string(text);
        UiaTextRange? match = null;
        var hr = Read((_, all) =>
        {
            if (sought.Length == 0) return Ole32.E_INVALIDARG;
            var span = all.GetText(new TextRange(_start, _end));
            var comparison = ignoreCase != 0 ? StringComparison.CurrentCultureIgnoreCase : StringComparison.CurrentCulture;
            var at = backward != 0 ? span.LastIndexOf(sought, comparison) : span.IndexOf(sought, comparison);
            if (at >= 0) match = new UiaTextRange(owner, _start + at, _start + at + sought.Length);
            return Ole32.NOERROR;
        });
        if (hr >= 0 && match is not null) *found = ComObjects.InterfaceOf<ITextRangeProvider>(match);
        return hr;
    }

    public int GetAttributeValue(int attributeId, ComVariant* value)
    {
        *value = default;
        var read = default(ComVariant);
        var supported = false;
        var hr = Read((node, _) =>
        {
            switch (attributeId)
            {
                case UIA_IsReadOnlyAttributeId:
                    read = ComVariant.Create(IsReadOnly(node));
                    supported = true;
                    break;
                case UIA_IsHiddenAttributeId:
                    read = ComVariant.Create(false);
                    supported = true;
                    break;
            }
            return Ole32.NOERROR;
        });
        if (hr < 0) return hr;
        if (supported)
        {
            *value = read;
            return hr;
        }
        void* notSupported;
        hr = UiaGetReservedNotSupportedValue(&notSupported);
        if (hr >= 0) *value = ComVariant.CreateRaw(System.Runtime.InteropServices.VarEnum.VT_UNKNOWN, (nint)notSupported);
        return hr;
    }

    private static bool IsReadOnly(IAccessibilityNode node) =>
        (node.States & AccessibilityStates.ReadOnly) != 0 || (node.Actions & AccessibilityActions.SetValue) == 0;

    public int GetBoundingRectangles(void** rectangles)
    {
        *rectangles = null;
        List<double>? read = null;
        var hr = Read((_, text) =>
        {
            read = new List<double>();
            var view = owner.Bridge.View;
            // One rectangle for each line the range is on, as the text gives the bounds of a range's first line.
            var at = _start;
            while (true)
            {
                var line = text.GetLine(text.GetLineAt(at));
                var part = new TextRange(at, Math.Max(at, Math.Min(line.End, _end)));
                var bounds = text.GetBounds(part);
                if (bounds.Height > 0)
                {
                    var screen = view.ToScreen(bounds);
                    read.AddRange([screen.Left, screen.Top, screen.Width, screen.Height]);
                }
                if (line.End >= _end || line.End <= at) break;
                at = line.End;
            }
            return Ole32.NOERROR;
        });
        if (hr >= 0) *rectangles = OleAut32.DoubleArray(read!.ToArray());
        return hr;
    }

    public int GetEnclosingElement(void** element)
    {
        *element = null;
        var hr = Read(static (_, _) => Ole32.NOERROR);
        if (hr >= 0) *element = ComObjects.InterfaceOf<IRawElementProviderSimple>(owner);
        return hr;
    }

    public int GetText(int maxLength, char** text)
    {
        *text = null;
        if (maxLength < -1) return Ole32.E_INVALIDARG;
        string? read = null;
        var hr = Read((_, all) =>
        {
            var end = maxLength < 0 ? _end : Math.Min(_end, _start + maxLength);
            read = all.GetText(new TextRange(_start, end));
            return Ole32.NOERROR;
        });
        if (hr >= 0) *text = OleAut32.AllocString(read);
        return hr;
    }

    public int Move(int unit, int count, int* moved)
    {
        *moved = 0;
        var read = 0;
        var hr = Read((_, text) =>
        {
            var units = UiaTextUnits.Of(text);
            var degenerate = _start == _end;
            var length = units.Length;
            if (unit is TextUnit_Page or TextUnit_Document)
            {
                // One unit: there is nowhere to move to but the document's ends, for a degenerate range.
                if (degenerate && count != 0)
                {
                    var to = count > 0 ? length : 0;
                    read = to == _start ? 0 : Math.Sign(count);
                    _start = _end = to;
                }
                else if (!degenerate)
                {
                    (_start, _end) = (0, length);
                }
                return Ole32.NOERROR;
            }
            var at = units.StartOf(unit, _start);
            var done = 0;
            if (count > 0)
            {
                while (done < count)
                {
                    var next = units.Next(unit, at);
                    // A range of text can't start at the text's end; a degenerate one can.
                    if (next == at || (next >= length && !degenerate)) break;
                    at = next;
                    done++;
                }
            }
            else if (count < 0)
            {
                // Within a unit, the first step back is to its start.
                if (at < _start)
                {
                    done--;
                }
                while (done > count && at > 0)
                {
                    at = units.Previous(unit, at);
                    done--;
                }
            }
            _start = at;
            _end = degenerate ? at : units.Next(unit, at);
            read = done;
            return Ole32.NOERROR;
        });
        if (hr >= 0) *moved = read;
        return hr;
    }

    public int MoveEndpointByUnit(int endpoint, int unit, int count, int* moved)
    {
        *moved = 0;
        var read = 0;
        var hr = Read((_, text) =>
        {
            var units = UiaTextUnits.Of(text);
            var at = endpoint == TextPatternRangeEndpoint_Start ? _start : _end;
            var done = 0;
            if (unit is TextUnit_Page or TextUnit_Document)
            {
                var to = count > 0 ? units.Length : count < 0 ? 0 : at;
                if (to != at) done = Math.Sign(count);
                at = to;
            }
            else
            {
                while (done < count && at < units.Length)
                {
                    at = units.Next(unit, at);
                    done++;
                }
                while (done > count && at > 0)
                {
                    at = units.Previous(unit, at);
                    done--;
                }
            }
            SetEndpoint(endpoint, at);
            read = done;
            return Ole32.NOERROR;
        });
        if (hr >= 0) *moved = read;
        return hr;
    }

    public int MoveEndpointByRange(int endpoint, ITextRangeProvider? target, int targetEndpoint)
    {
        if (target is not UiaTextRange other || other.Owner != owner) return Ole32.E_INVALIDARG;
        return Read((_, text) =>
        {
            var to = Math.Clamp(targetEndpoint == TextPatternRangeEndpoint_Start ? other._start : other._end, 0, text.Length);
            SetEndpoint(endpoint, to);
            return Ole32.NOERROR;
        });
    }

    /// <summary>Moves one end to <paramref name="offset"/>, the other with it if it would be passed.</summary>
    private void SetEndpoint(int endpoint, int offset)
    {
        if (endpoint == TextPatternRangeEndpoint_Start)
        {
            _start = offset;
            if (_end < offset) _end = offset;
        }
        else
        {
            _end = offset;
            if (_start > offset) _start = offset;
        }
    }

    public int Select() => Read((node, text) =>
    {
        if ((node.States & AccessibilityStates.Disabled) != 0) return UIA_E_ELEMENTNOTENABLED;
        text.SetSelection(new TextRange(_start, _end));
        return Ole32.NOERROR;
    });

    // The text has one selection: a range is selected only by Select.
    public int AddToSelection() => Read(static (_, _) => UIA_E_INVALIDOPERATION);

    public int RemoveFromSelection() => Read(static (_, _) => UIA_E_INVALIDOPERATION);

    public int ScrollIntoView(int alignToTop) => Read(static (node, _) =>
    {
        // The handler scrolls nodes into view, not offsets within them: the node is brought into view.
        if ((node.Actions & AccessibilityActions.ScrollIntoView) != 0) node.Perform(AccessibilityActions.ScrollIntoView);
        return Ole32.NOERROR;
    });

    public int GetChildren(void** children)
    {
        *children = null;
        List<UiaNode>? read = null;
        var hr = Read((node, text) =>
        {
            // The links in the range: those whose first character lies within it.
            read = new List<UiaNode>();
            foreach (var child in owner.Bridge.ChildrenOf(node))
            {
                var bounds = child.Bounds;
                var offset = text.GetOffsetAt(new Point(bounds.X + 1, bounds.Y + (bounds.Height / 2)));
                if (offset is { } at && at >= _start && at < _end && owner.Bridge.NodeOf(child) is { } provider) read.Add(provider);
            }
            return Ole32.NOERROR;
        });
        if (hr >= 0) *children = UiaNode.ProviderArray(read!);
        return hr;
    }
}
