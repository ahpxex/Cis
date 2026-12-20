using Cis.Interop.Linux;
using static Cis.Interop.Linux.WlDataDeviceManager;

namespace Cis.Platform.Linux;

/// <summary>
/// Drags over the app's windows, as a seat's data device tells them (<c>enter</c>, <c>motion</c>, <c>leave</c>,
/// <c>drop</c>), to the view's handler as <see cref="DragEvent"/>s, and the handler's answers back to the compositor.
/// </summary>
/// <remarks>
/// <para>
/// What a drag carries is worked out once as it comes over a window, from the MIME types offered: its standard kinds
/// (<see cref="ClipboardTypes.FormatsOf"/>), and the app's own the app registered (<see cref="IPlatform.RegisterDataTypes"/>).
/// A drag of nothing the app can take doesn't come to the view at all, and is never accepted. What a drag carries is
/// read only once it is dropped, every kind it has, as the clipboard reads each (<see cref="WaylandOffer.ReadContentAsync"/>),
/// off the UI thread; the drop comes to the view in posted work once read, and the offer stays until then. A drop that
/// turns out to carry nothing readable is a leave. An offer is destroyed only once the drag has left (or its drop is
/// done): wlroots cancels a drag whose target destroys the offer while the drag is still over it, so the offer of a
/// drag the app doesn't take is kept, unanswered, until it leaves.
/// </para>
/// <para>
/// What the source allows (<c>source_actions</c>) is narrowed by the keys held (<see cref="DragActions.Narrow"/>) and
/// handed to the view; its answer is told back as the type it would read (<c>accept</c>: the source's first, or none) and
/// the action (<c>set_actions</c>), each only when it changes. The compositor drops only on a target that accepted with
/// an action both sides have, and tells the view <c>drop</c>; once the view took it, the offer is finished
/// (<c>finish</c>, with the action of the view's answer), and its source hears the drag ended; one the view refused is
/// destroyed without, and its source hears it was cancelled. The keys are known only while the seat's keyboard is on
/// one of the app's windows (Wayland tells the modifiers to the client with the keyboard), which a drag from another app
/// usually isn't: then no keys narrow it.
/// </para>
/// <para>
/// A drag this app started (<see cref="WaylandDragSession"/>, known by its marker type) comes with its local object and
/// all its kinds, read from the start itself, allowing what it allows within the app; the view's answer is the drag's
/// outcome, and the compositor is told a stand-in where the source doesn't offer it (<see cref="DragActions.Told"/>).
/// </para>
/// </remarks>
internal sealed class WaylandDropTarget(WaylandConnection wayland, WaylandSeat seat)
{
    // The drag over one of the app's views: its offer, the view, where, what it carries, the drag this app started
    // that it is, and what the view and the compositor were last told.
    private WaylandDataOffer? _offer;
    private LinuxView? _view;
    private uint _serial;
    private Point _at;
    private bool _comes;
    private ClipboardFormats _formats;
    private string[] _dataTypes = [];
    private WaylandDragSession? _local;
    private DropEffects _allowed;
    private DropEffects _answer;
    private string? _accepted;
    private DndAction _told;

    /// <summary>A drag came over <paramref name="surface"/> at (<paramref name="x"/>, <paramref name="y"/>); <paramref name="offer"/> is null for a drag of a client's own, without a source.</summary>
    public void Enter(uint serial, nint surface, double x, double y, WaylandDataOffer? offer)
    {
        Forget(destroy: true);
        _offer = offer;
        if (offer is null || seat.ViewOf(surface) is not { } view || !Takes(view)) return;
        _view = view;
        _serial = serial;
        _at = new Point((float)x, (float)y);
        _local = wayland.Platform.DragOut is { } session && offer.Has(session.MarkerType) ? session : null;
        if (_local is { } local)
        {
            _formats = local.Start.Content?.Formats ?? ClipboardFormats.None;
            _dataTypes = [.. local.Start.Content?.Data.Keys ?? []];
        }
        else
        {
            _formats = offer.Formats;
            _dataTypes = [.. offer.Types.Select(ClipboardTypes.DataTypeOf).OfType<string>().Where(wayland.Platform.DataTypes.Contains)];
        }
        // A drag of nothing the app can take (only kinds it didn't register) doesn't come to it; one it started always does.
        _comes = _local is not null || _formats != ClipboardFormats.None || _dataTypes.Length != 0;
        if (_comes) Over();
    }

    public void Motion(double x, double y)
    {
        _at = new Point((float)x, (float)y);
        if (_comes && _view is { } view && Takes(view)) Over();
    }

    /// <summary>The drag left the view, or ended without being dropped there. After a drop, the drop goes on: its offer is the drop's now.</summary>
    public void Leave()
    {
        if (_comes && _view is { } view && Takes(view)) _ = view.Handler.OnDrag(Left());
        Forget(destroy: true);
    }

    /// <summary>The drag was dropped where it is: the view is told once what it carries is read.</summary>
    public void Drop()
    {
        if (!_comes || _offer is not { } offer || _view is not { } view || !Takes(view) || _answer == DropEffects.None)
        {
            Leave();
            return;
        }
        var drop = new Dropped(wayland.Platform, offer, view, _at, _allowed, Modifiers, _formats, _dataTypes, _local, _told);
        // The offer is the drop's: the leave that follows the drop doesn't destroy it, nor tell the view.
        Forget(destroy: false);
        if (drop.Local is { } local)
        {
            drop.Deliver(local.Start.Content ?? new ClipboardContent());
            return;
        }
        var dispatcher = wayland.Platform.Dispatcher;
        _ = offer.ReadContentAsync(drop.DataTypes).ContinueWith(read => dispatcher.Post(() => drop.Deliver(read.IsCompletedSuccessfully ? read.Result : new ClipboardContent())),
            CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    /// <summary><paramref name="view"/> is closing: it hears nothing more of the drag, which is declined.</summary>
    public void OnViewClosing(LinuxView view)
    {
        if (_view != view) return;
        _view = null;
        _comes = false;
        Tell(DropEffects.None);
    }

    /// <summary>Tells the view where the drag is, and the compositor its answer.</summary>
    private void Over()
    {
        _allowed = Allowed(Modifiers);
        var e = new DragEvent(DragEventKind.Over, _at, _allowed, Modifiers, _formats, _dataTypes, null, _local?.Start.LocalData);
        var answer = DragActions.OneOf(_view!.Handler.OnDrag(e), _allowed);
        if (_view is null || _offer is null) return;
        Tell(answer);
    }

    /// <summary>What a drop may do with <paramref name="modifiers"/> held: what the drag allows within the app for one it started, else what its source allows.</summary>
    private DropEffects Allowed(KeyModifiers modifiers) =>
        DragActions.Narrow(_local is { } local ? local.Start.AllowedWithin : DragActions.EffectsOf(_offer!.SourceActions), modifiers);

    /// <summary>Tells the compositor the view's <paramref name="answer"/>: the type it would read and the action, each when it changed.</summary>
    private void Tell(DropEffects answer)
    {
        _answer = answer;
        if (_offer is not { Proxy: not 0 } offer) return;
        var type = answer == DropEffects.None || offer.Types.Count == 0 ? null : offer.Types[0];
        if (type != _accepted)
        {
            _accepted = type;
            WlDataOffer.Accept(offer.Proxy, _serial, type);
        }
        if (!offer.HasActions) return;
        var told = DragActions.Told(answer, _local?.Offered ?? offer.SourceActions, _local is not null);
        if (told == _told) return;
        _told = told;
        WlDataOffer.SetActions(offer.Proxy, told, told);
    }

    /// <summary>The drag left, or was dropped carrying nothing readable: where it was last.</summary>
    private DragEvent Left() => new(DragEventKind.Leave, _at, DropEffects.None, KeyModifiers.None, _formats, _dataTypes, null, _local?.Start.LocalData);

    /// <summary>The keys held, as far as the app knows them: the seat's while its keyboard is on one of the app's windows, else none.</summary>
    private KeyModifiers Modifiers => seat.HasKeyboard ? seat.Modifiers : KeyModifiers.None;

    private bool Takes(LinuxView view) => !view.IsClosed && !wayland.Platform.Failed;

    /// <summary>Forgets the drag over the view; its offer destroyed with <paramref name="destroy"/>, else left to the drop.</summary>
    private void Forget(bool destroy)
    {
        if (destroy) _offer?.Destroy();
        _offer = null;
        _view = null;
        _local = null;
        _comes = false;
        _formats = ClipboardFormats.None;
        _dataTypes = [];
        _allowed = _answer = DropEffects.None;
        _accepted = null;
        _told = DndAction.None;
    }

    /// <summary>The seat goes: a drag over a view is forgotten.</summary>
    public void Dispose() => Forget(destroy: true);

    /// <summary>A drop being read, until the view is told and its offer finished.</summary>
    private sealed class Dropped(LinuxPlatform platform, WaylandDataOffer offer, LinuxView view, Point at, DropEffects allowed, KeyModifiers modifiers, ClipboardFormats formats,
        string[] dataTypes, WaylandDragSession? local, DndAction told)
    {
        public string[] DataTypes => dataTypes;

        public WaylandDragSession? Local => local;

        /// <summary>
        /// Tells the view it was dropped on, with <paramref name="content"/>, and finishes the offer if it took it; one
        /// it refused, or that came to nothing, is destroyed unfinished.
        /// </summary>
        public void Deliver(ClipboardContent content)
        {
            try
            {
                if (view.IsClosed || platform.Failed || offer.Proxy == 0) return;
                if (local is null && content.IsEmpty)
                {
                    _ = view.Handler.OnDrag(new DragEvent(DragEventKind.Leave, at, DropEffects.None, KeyModifiers.None, formats, dataTypes));
                    return;
                }
                var e = new DragEvent(DragEventKind.Drop, at, allowed, modifiers, formats, dataTypes, content, local?.Start.LocalData);
                var effect = DragActions.OneOf(view.Handler.OnDrag(e), allowed);
                local?.DroppedWithin(effect);
                if (effect == DropEffects.None || offer.Proxy == 0) return;
                if (offer.HasActions)
                {
                    // The view may do other than it said it would over the drop: the compositor's action follows it.
                    var now = DragActions.Told(effect, local?.Offered ?? offer.SourceActions, local is not null);
                    if (now != told && now != DndAction.None) WlDataOffer.SetActions(offer.Proxy, now, now);
                    WlDataOffer.Finish(offer.Proxy);
                }
            }
            finally
            {
                offer.Destroy();
            }
        }
    }
}
