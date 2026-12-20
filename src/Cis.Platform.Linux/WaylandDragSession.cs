using Cis.Graphics;
using Cis.Interop.Linux;
using Cis.Threading;
using static Cis.Interop.Linux.WlDataDeviceManager;

namespace Cis.Platform.Linux;

/// <summary>
/// A drag the app started from a view (<see cref="LinuxView.StartDrag"/>), which the compositor runs
/// (<c>wl_data_device.start_drag</c>) with a data source of the app's, until it is dropped or given up.
/// </summary>
/// <remarks>
/// <para>
/// The source offers the MIME types the content travels as (<see cref="ClipboardTypes.Offers"/>, the same as a copy's),
/// written when a target asks for one, and <see cref="MarkerType"/>, which names the process and the drag: the app's
/// views know the drag for this one by it, and see its local object and all its kinds, read from the start itself, not
/// through a pipe to the app. A drag allowing nothing outside the app offers only the marker, so no other client takes
/// it.
/// </para>
/// <para>
/// Wayland tells every target one set of actions, unlike a Mac's outside and within: the source offers what another
/// client may do (<see cref="DragStart.Allowed"/>, a copy and a move; Wayland has no link), or, for a drag staying in
/// the app, what it may do there. A drop in the app is told what the drag allows within it instead, and its answer is
/// the drag's outcome; where the source doesn't offer that answer (a move within an app whose drags copy outside it, a
/// link), the view tells the compositor a stand-in it offers (<see cref="DragActions.Told"/>), as the compositor drops
/// only with an action both sides have.
/// </para>
/// <para>
/// The drag ends when the target finished with what was dropped (<c>dnd_finished</c>, with the action the compositor
/// chose last), or when it is given up: released where nothing took it, refused once dropped, or replaced
/// (<c>cancelled</c>). Its <see cref="Completion"/> completes in posted work, as the contract has it.
/// </para>
/// </remarks>
internal sealed class WaylandDragSession : IDragSession, WlDataSource.IEvents
{
    private static long s_count;

    private readonly LinuxPlatform _platform;
    private readonly Dispatcher _dispatcher;
    private readonly TaskCompletionSource<DropEffects> _completion = new();
    private readonly List<(string Type, Lazy<byte[]?> Bytes)> _offers;
    private readonly WaylandDragIcon _icon;
    private nint _source;
    private DndAction _action;
    // The effect a drop on one of the app's views did, which then is the drag's.
    private DropEffects? _droppedWithin;
    private bool _ended;

    /// <param name="platform">The platform, which knows the drag as the one under way while it runs.</param>
    /// <param name="start">What the app started.</param>
    /// <param name="scale">The view's scale, device pixels to a unit, which the image is shown at.</param>
    /// <param name="pointer">Where the pointer is in the view as the drag starts, which keeps its place in the image.</param>
    public WaylandDragSession(LinuxPlatform platform, DragStart start, float scale, Point pointer)
    {
        _platform = platform;
        _dispatcher = platform.Dispatcher;
        Start = start;
        MarkerType = $"application/x-cis-drag;process={Environment.ProcessId};drag={Interlocked.Increment(ref s_count)}";
        var outside = start.Content is not null ? DragActions.ActionsOf(start.Allowed) : DndAction.None;
        _offers = outside != DndAction.None ? ClipboardTypes.Offers(start.Content!) : [];
        _offers.Add((MarkerType, new Lazy<byte[]?>(() => [])));
        // A drag no other client takes offers what it may do in the app; one doing only a link there, a stand-in copy.
        Offered = outside != DndAction.None ? outside
            : DragActions.ActionsOf(start.AllowedWithin) is var within and not DndAction.None ? within
            : DndAction.Copy;
        _icon = new WaylandDragIcon(platform.Wayland, start.ImageBounds, pointer, scale);
    }

    public DragStart Start { get; }

    /// <summary>The MIME type marking this drag (a type no app reads: it has parameters, and names no kind of data).</summary>
    public string MarkerType { get; }

    /// <summary>The actions the source offers, which every target is told.</summary>
    public DndAction Offered { get; }

    public Task<DropEffects> Completion => _completion.Task;

    public void SetImage(Bitmap image)
    {
        ArgumentNullException.ThrowIfNull(image);
        if (!_ended) _icon.Show(image);
    }

    /// <summary>
    /// Starts the drag, from the press of <paramref name="seat"/>'s pointer that <paramref name="serial"/> is (the implicit
    /// grab the drag takes over) on <paramref name="origin"/>'s surface.
    /// </summary>
    public void Run(WaylandSeat seat, uint serial, LinuxView origin)
    {
        var wayland = _platform.Wayland;
        _source = WlDataDeviceManager.CreateDataSource(wayland.DataDeviceManager);
        WlDataSource.Listen(_source, this);
        foreach (var (type, _) in _offers) WlDataSource.Offer(_source, type);
        WlDataSource.SetActions(_source, Offered);
        _platform.DragOut = this;
        WlDataDevice.StartDrag(seat.DataDevice, _source, origin.Surface, _icon.Surface, serial);
        if (Start.Image is { } image) _icon.Show(image);
        _ = WaylandClient.wl_display_flush(wayland.Display);
    }

    /// <summary>The drag never began (the view closed, or the app failed, as the event it started from was handled).</summary>
    public void Abandon()
    {
        _ended = true;
        _icon.Dispose();
        _dispatcher.Post(() => _completion.TrySetResult(DropEffects.None));
    }

    /// <summary>A drop on one of the app's views did <paramref name="effect"/>: the drag's outcome, once the compositor says it is over.</summary>
    public void DroppedWithin(DropEffects effect) => _droppedWithin = effect;

    /// <summary>The app stops: the drag is given up.</summary>
    public void Cancel() => End(DropEffects.None);

    void WlDataSource.IEvents.Send(nint proxy, string? mimeType, int fd)
    {
        if (proxy == _source)
        {
            foreach (var (type, bytes) in _offers)
            {
                if (type != mimeType) continue;
                WaylandTransfer.WriteAndClose(fd, bytes);
                return;
            }
        }
        _ = Libc.close(fd);
    }

    void WlDataSource.IEvents.Action(nint proxy, DndAction dndAction) => _action = dndAction;

    void WlDataSource.IEvents.DndFinished(nint proxy) =>
        End(_droppedWithin ?? DragActions.OneOf(DragActions.EffectsOf(_action), Start.Allowed));

    void WlDataSource.IEvents.Cancelled(nint proxy) => End(DropEffects.None);

    private void End(DropEffects effect)
    {
        if (_ended) return;
        _ended = true;
        if (_platform.DragOut == this) _platform.DragOut = null;
        if (_source != 0) WlDataSource.Destroy(_source);
        _source = 0;
        _icon.Dispose();
        _dispatcher.Post(() => _completion.TrySetResult(effect));
    }
}
