using System.Runtime.InteropServices.Marshalling;
using Cis.Interop.Windows;
using static Cis.Interop.Windows.Ole32;

namespace Cis.Platform.Windows;

/// <summary>Drags onto the window: OLE drag and drop, through the window's drop target.</summary>
/// <remarks>
/// <para>
/// Each window registers a drop target (<c>RegisterDragDrop</c>) as it is made and revokes it as it goes. What a drag
/// carries is worked out once as it comes over the window (<see cref="DataObjectReader.Kinds"/>): its standard kinds,
/// and the app's own the app registered (<see cref="IPlatform.RegisterDataTypes"/>); what it carries is read only once
/// it is dropped. A drop that turns out to carry nothing readable (data larger than is read, a URL that is a file's)
/// is a leave. A drag of only kinds the app didn't register doesn't come to it at all.
/// </para>
/// <para>
/// What the source allows is narrowed by the keys held, as Windows' convention has it: Control asks for a copy, Shift
/// for a move, Control and Shift (or Alt) for a link. The handler chooses among what is left.
/// </para>
/// </remarks>
internal sealed unsafe partial class WinView
{
    private void* _dropTarget;
    // The drag over the window: its data object, held while it is over it, and what it carries.
    private IDataObject* _dragData;
    private DataKinds _dragKinds;
    private Point _dragAt;

    /// <summary>Makes the window a target for drags; a failure (OLE not initialized on the thread) leaves it one for none.</summary>
    private void RegisterDropTarget()
    {
        _dropTarget = ComObjects.InterfaceOf<IDropTarget>(new DropTarget(this));
        if (RegisterDragDrop(Handle, _dropTarget) < 0) ReleaseDropTarget();
    }

    private void RevokeDropTarget()
    {
        if (_dropTarget is null) return;
        _ = RevokeDragDrop(Handle);
        ReleaseDropTarget();
        EndDrag();
    }

    private void ReleaseDropTarget()
    {
        var target = (IUnknown*)_dropTarget;
        _dropTarget = null;
        Com.Release(ref target);
    }

    private void EndDrag()
    {
        Com.Release(ref _dragData);
        _dragKinds = default;
    }

    /// <summary>The window's drop target, as OLE holds it (an <c>IDropTarget</c>); null when it isn't one. For the window tests, which drag onto it as OLE would.</summary>
    internal void* DropTargetInterface => _dropTarget;

    private bool TakesDrags => !_closed && _ready && !_platform.Failed;

    private int OnDragEnter(IDataObject* data, uint keyState, POINTL point, uint* effect)
    {
        EndDrag();
        if (!TakesDrags || data is null)
        {
            *effect = DROPEFFECT_NONE;
            return NOERROR;
        }
        var kinds = DataObjectReader.Kinds(data, _platform.DataTypes.Contains);
        // A drag of nothing the app can take (only kinds it didn't register) doesn't come to it.
        if (kinds.Formats == ClipboardFormats.None && kinds.DataTypes.Length == 0)
        {
            *effect = DROPEFFECT_NONE;
            return NOERROR;
        }
        _ = ((IUnknown*)data)->AddRef();
        _dragData = data;
        _dragKinds = kinds;
        return OnDragOver(keyState, point, effect);
    }

    private int OnDragOver(uint keyState, POINTL point, uint* effect)
    {
        if (!TakesDrags || _dragData is null)
        {
            *effect = DROPEFFECT_NONE;
            return NOERROR;
        }
        var e = DragEventOf(DragEventKind.Over, keyState, point, *effect);
        *effect = Native(_handler.OnDrag(e), e.Allowed);
        return NOERROR;
    }

    private int OnDragLeave()
    {
        if (TakesDrags && _dragData is not null)
        {
            _ = _handler.OnDrag(new DragEvent(DragEventKind.Leave, _dragAt, DropEffects.None, KeyModifiers.None, _dragKinds.Formats, _dragKinds.DataTypes));
        }
        EndDrag();
        return NOERROR;
    }

    private int OnDrop(IDataObject* data, uint keyState, POINTL point, uint* effect)
    {
        try
        {
            if (!TakesDrags || _dragData is null || data is null)
            {
                *effect = DROPEFFECT_NONE;
                return NOERROR;
            }
            var content = DataObjectReader.Read(data, _dragKinds);
            if (content.IsEmpty)
            {
                _ = _handler.OnDrag(new DragEvent(DragEventKind.Leave, _dragAt, DropEffects.None, KeyModifiers.None, _dragKinds.Formats, _dragKinds.DataTypes));
                *effect = DROPEFFECT_NONE;
                return NOERROR;
            }
            var e = DragEventOf(DragEventKind.Drop, keyState, point, *effect, content);
            *effect = Native(_handler.OnDrag(e), e.Allowed);
            return NOERROR;
        }
        finally
        {
            EndDrag();
        }
    }

    private DragEvent DragEventOf(DragEventKind kind, uint keyState, POINTL point, uint sourceEffects, ClipboardContent? content = null)
    {
        var at = new User32.POINT { X = point.x, Y = point.y };
        _ = User32.ScreenToClient(Handle, &at);
        var scale = Scale;
        _dragAt = new Point(at.X / scale, at.Y / scale);
        return new DragEvent(kind, _dragAt, Allowed(sourceEffects, keyState), ModifiersOf(keyState), _dragKinds.Formats, _dragKinds.DataTypes, content);
    }

    /// <summary>What a drop may do: what the source allows (<paramref name="sourceEffects"/>), narrowed by the keys held.</summary>
    internal static DropEffects Allowed(uint sourceEffects, uint keyState)
    {
        var allowed = (sourceEffects & DROPEFFECT_COPY) != 0 ? DropEffects.Copy : DropEffects.None;
        if ((sourceEffects & DROPEFFECT_MOVE) != 0) allowed |= DropEffects.Move;
        if ((sourceEffects & DROPEFFECT_LINK) != 0) allowed |= DropEffects.Link;
        var control = (keyState & User32.MK_CONTROL) != 0;
        var shift = (keyState & User32.MK_SHIFT) != 0;
        var asked = (control && shift) || (keyState & MK_ALT) != 0 ? DropEffects.Link
            : control ? DropEffects.Copy
            : shift ? DropEffects.Move
            : allowed;
        return allowed & asked;
    }

    /// <summary>The handler's answer as OLE's effect: one of what is allowed (a copy before a move before a link, if it gave several), or none.</summary>
    internal static uint Native(DropEffects effect, DropEffects allowed)
    {
        effect &= allowed;
        return (effect & DropEffects.Copy) != 0 ? DROPEFFECT_COPY
            : (effect & DropEffects.Move) != 0 ? DROPEFFECT_MOVE
            : (effect & DropEffects.Link) != 0 ? DROPEFFECT_LINK
            : DROPEFFECT_NONE;
    }

    private static KeyModifiers ModifiersOf(uint keyState)
    {
        var modifiers = KeyModifiers.None;
        if ((keyState & User32.MK_SHIFT) != 0) modifiers |= KeyModifiers.Shift;
        if ((keyState & User32.MK_CONTROL) != 0) modifiers |= KeyModifiers.Control;
        if ((keyState & MK_ALT) != 0) modifiers |= KeyModifiers.Alt;
        // The Windows key isn't in a drag's key state.
        return modifiers | (KeyCodes.Modifiers() & KeyModifiers.Meta);
    }

    /// <summary>The window's drop target, as OLE calls it: each call goes to the view, on the UI thread (OLE calls it on the thread that registered it).</summary>
    [GeneratedComClass]
    private sealed partial class DropTarget(WinView view) : IDropTarget
    {
        public int DragEnter(IDataObject* dataObject, uint keyState, POINTL point, uint* effect) => view.OnDragEnter(dataObject, keyState, point, effect);

        public int DragOver(uint keyState, POINTL point, uint* effect) => view.OnDragOver(keyState, point, effect);

        public int DragLeave() => view.OnDragLeave();

        public int Drop(IDataObject* dataObject, uint keyState, POINTL point, uint* effect) => view.OnDrop(dataObject, keyState, point, effect);
    }
}
