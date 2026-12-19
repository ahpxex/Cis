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
/// A drag this app started (<see cref="WinDragSession"/>, known by the mark on its data object) comes with its local
/// object and all its kinds, read from the start itself, allowing what it allows within the app (not what OLE was
/// offered, which is what other apps may do); what the handler did is the drag's outcome, and OLE is given the
/// session's stand-in for it where it wasn't offered that (<see cref="WinDragSession.Answered"/>). Every drag's image (the shell's, which Explorer and Cis put on their data objects) is
/// shown over the window by the shell's drop target helper.
/// </para>
/// <para>
/// What the source allows is narrowed by the keys held, as Windows' convention has it: Control asks for a copy, Shift
/// for a move, Control and Shift (or Alt) for a link. The handler chooses among what is left.
/// </para>
/// </remarks>
internal sealed unsafe partial class WinView
{
    private void* _dropTarget;
    // The drag over the window: its data object, held while it is over it, what it carries, and the drag this app
    // started that it is, if it is one.
    private IDataObject* _dragData;
    private DataKinds _dragKinds;
    private WinDragSession? _dragLocal;
    private Point _dragAt;
    // Whether the shell's helper was told the drag came over the window (it shows the drag's image over it).
    private bool _dragImageShown;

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
        HideDragImage();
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
        _dragLocal?.Left();
        Com.Release(ref _dragData);
        _dragKinds = default;
        _dragLocal = null;
    }

    /// <summary>The window's drop target, as OLE holds it (an <c>IDropTarget</c>); null when it isn't one. For the window tests, which drag onto it as OLE would.</summary>
    internal void* DropTargetInterface => _dropTarget;

    private bool TakesDrags => !_closed && _ready && !_platform.Failed;

    private int OnDragEnter(IDataObject* data, uint keyState, POINTL point, uint* effect)
    {
        EndDrag();
        var sourceEffects = *effect;
        var answer = DROPEFFECT_NONE;
        if (TakesDrags && data is not null)
        {
            var local = LocalDrag(data);
            var kinds = local is not null
                ? new DataKinds(local.Start.Content?.Formats ?? ClipboardFormats.None, [.. local.Start.Content?.Data.Keys ?? []])
                : DataObjectReader.Kinds(data, _platform.DataTypes.Contains);
            // A drag of nothing the app can take (only kinds it didn't register) doesn't come to it; one it started always does.
            if (local is not null || kinds.Formats != ClipboardFormats.None || kinds.DataTypes.Length != 0)
            {
                _ = ((IUnknown*)data)->AddRef();
                _dragData = data;
                _dragKinds = kinds;
                _dragLocal = local;
                answer = Answer(DragEventKind.Over, keyState, point, sourceEffects);
            }
        }
        *effect = ForOle(answer);
        var helper = _platform.DropHelper;
        if (data is not null && helper is not null)
        {
            var at = ScreenPoint(point);
            _dragImageShown = helper->DragEnter(Handle, data, &at, answer) >= 0;
        }
        return NOERROR;
    }

    private int OnDragOver(uint keyState, POINTL point, uint* effect)
    {
        var answer = TakesDrags && _dragData is not null ? Answer(DragEventKind.Over, keyState, point, *effect) : DROPEFFECT_NONE;
        *effect = ForOle(answer);
        var helper = _platform.DropHelper;
        if (_dragImageShown && helper is not null)
        {
            var at = ScreenPoint(point);
            _ = helper->DragOver(&at, answer);
        }
        return NOERROR;
    }

    private int OnDragLeave()
    {
        HideDragImage();
        if (TakesDrags && _dragData is not null) _ = _handler.OnDrag(Left());
        EndDrag();
        return NOERROR;
    }

    private int OnDrop(IDataObject* data, uint keyState, POINTL point, uint* effect)
    {
        var sourceEffects = *effect;
        *effect = DROPEFFECT_NONE;
        var answer = DROPEFFECT_NONE;
        try
        {
            if (!TakesDrags || _dragData is null || data is null) return NOERROR;
            var content = _dragLocal is { } local ? local.Start.Content ?? new ClipboardContent() : DataObjectReader.Read(data, _dragKinds);
            if (_dragLocal is null && content.IsEmpty)
            {
                _ = _handler.OnDrag(Left());
                return NOERROR;
            }
            answer = Answer(DragEventKind.Drop, keyState, point, sourceEffects, content);
            _dragLocal?.DroppedWithin(Effects(answer));
            *effect = ForOle(answer);
            return NOERROR;
        }
        finally
        {
            var helper = _platform.DropHelper;
            if (_dragImageShown && helper is not null && data is not null)
            {
                var at = ScreenPoint(point);
                _ = helper->Drop(data, &at, answer);
            }
            _dragImageShown = false;
            EndDrag();
        }
    }

    private void HideDragImage()
    {
        var helper = _platform.DropHelper;
        if (_dragImageShown && helper is not null) _ = helper->DragLeave();
        _dragImageShown = false;
    }

    /// <summary>The drag this app started that <paramref name="data"/> is (marked as the one under way), or null.</summary>
    private static WinDragSession? LocalDrag(IDataObject* data) =>
        WinDragSession.Current is { } current && DataObjectReader.Bytes(data, DataFormats.Register(WinDragSession.LocalFormat)) is { } mark
            && mark.AsSpan().SequenceEqual(current.Mark)
            ? current
            : null;

    /// <summary>Tells the handler where the drag is (or that it was dropped, with <paramref name="content"/>); its answer as OLE's effect.</summary>
    private uint Answer(DragEventKind kind, uint keyState, POINTL point, uint sourceEffects, ClipboardContent? content = null)
    {
        var at = new User32.POINT { X = point.x, Y = point.y };
        _ = User32.ScreenToClient(Handle, &at);
        var scale = Scale;
        _dragAt = new Point(at.X / scale, at.Y / scale);
        // A drag this app started allows what it allows within the app, which OLE wasn't necessarily offered.
        var allowed = Allowed(_dragLocal is { } local ? WinDragSession.Mask(local.Start.AllowedWithin) : sourceEffects, keyState);
        var e = new DragEvent(kind, _dragAt, allowed, ModifiersOf(keyState), _dragKinds.Formats, _dragKinds.DataTypes, content, _dragLocal?.Start.LocalData);
        return Native(_handler.OnDrag(e), allowed);
    }

    /// <summary>What OLE is given for the handler's <paramref name="answer"/>: it, or for a drag this app started, the session's stand-in where OLE wasn't offered it.</summary>
    private uint ForOle(uint answer) => _dragLocal is { } local ? local.Answered(answer) : answer;

    /// <summary>The drag left, or was dropped carrying nothing readable: where it was last.</summary>
    private DragEvent Left() =>
        new(DragEventKind.Leave, _dragAt, DropEffects.None, KeyModifiers.None, _dragKinds.Formats, _dragKinds.DataTypes, null, _dragLocal?.Start.LocalData);

    private static User32.POINT ScreenPoint(POINTL point) => new() { X = point.x, Y = point.y };

    private static DropEffects Effects(uint effect) =>
        effect == DROPEFFECT_COPY ? DropEffects.Copy : effect == DROPEFFECT_MOVE ? DropEffects.Move : effect == DROPEFFECT_LINK ? DropEffects.Link : DropEffects.None;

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
