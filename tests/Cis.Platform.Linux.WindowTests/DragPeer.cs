using System.Text;
using Cis.Interop.Linux;
using static Cis.Interop.Linux.WlDataDeviceManager;

namespace Cis.Platform.Linux.WindowTests;

/// <summary>
/// Another client, on a Wayland connection of its own, with a small window of its own (titled <see cref="Title"/>):
/// what drags go to and come from, as a file manager or a browser would. It starts a drag of its own when the pointer
/// presses its window (<see cref="DragOnPress"/>), serving what the drop reads, and takes drops on its window
/// (<see cref="TakeDrops"/>), reading what it accepted. Its events arrive only as the script reads them
/// (<see cref="Dispatch"/>); every request is made on the thread that reads them.
/// </summary>
internal sealed unsafe class DragPeer : IDisposable, WlRegistry.IEvents, WlPointer.IEvents, WlDataDevice.IEvents, WlDataSource.IEvents,
    WlDataOffer.IEvents, XdgWmBase.IEvents, XdgSurface.IEvents
{
    /// <summary>The window's title, which the compositor's rules float and place by.</summary>
    public const string Title = "Cis drag helper";

    /// <summary>The window's size.</summary>
    public const int Width = 200, Height = 150;

    private const uint BTN_LEFT = 0x110;

    private nint _display;
    private nint _registry;
    private nint _compositor;
    private nint _shm;
    private nint _wmBase;
    private nint _seat;
    private nint _manager;
    private nint _pointer;
    private nint _dataDevice;
    private nint _surface;
    private nint _xdgSurface;
    private nint _toplevel;
    private nint _buffer;
    private bool _configured;
    // The types of the offers the data device introduced, by offer.
    private readonly Dictionary<nint, List<string>> _offerTypes = [];
    private readonly Dictionary<nint, DndAction> _offerActions = [];
    private nint _selectionOffer;
    // The drag to start on the next press, and the one started.
    private (string Type, byte[] Bytes)[]? _toDrag;
    private (string Type, byte[] Bytes)[] _served = [];
    private DndAction _dragActions;
    private nint _source;
    // How drops are taken: the type accepted, the actions and the one preferred.
    private (string Type, DndAction Actions, DndAction Preferred)? _drops;
    private nint _dropOffer;

    private DragPeer()
    {
    }

    /// <summary>Whether the window was configured and shown.</summary>
    public bool IsMapped { get; private set; }

    /// <summary>Whether the pointer is on the window.</summary>
    public bool PointerInside { get; private set; }

    // ---- as a drag's source ----

    /// <summary>Whether the drag asked for (<see cref="DragOnPress"/>) was started, from a press on the window.</summary>
    public bool Dragging { get; private set; }

    /// <summary>The type the target last accepted (<c>wl_data_source.target</c>); null for none.</summary>
    public string? Target { get; private set; }

    /// <summary>The action the compositor last chose for the drag.</summary>
    public DndAction Action { get; private set; }

    /// <summary>The types the target read, in order.</summary>
    public List<string> Sent { get; } = [];

    /// <summary>Whether the drag was dropped on a target that took it, and the drop then finished (<c>dnd_finished</c>).</summary>
    public bool DropPerformed { get; private set; }

    /// <inheritdoc cref="DropPerformed"/>
    public bool Finished { get; private set; }

    /// <summary>Whether the drag was given up: dropped nowhere, or refused.</summary>
    public bool Cancelled { get; private set; }

    // ---- as a drop's target ----

    /// <summary>The types the drag over the window offers; empty while none is.</summary>
    public IReadOnlyList<string> Offered { get; private set; } = [];

    /// <summary>The actions the drag over the window's source allows.</summary>
    public DndAction SourceActions { get; private set; }

    /// <summary>The action the compositor chose for the drag over the window.</summary>
    public DndAction OfferAction { get; private set; }

    /// <summary>How many times a drag came over the window, and left it.</summary>
    public int Enters { get; private set; }

    /// <inheritdoc cref="Enters"/>
    public int Leaves { get; private set; }

    /// <summary>What the drop on the window read, once it is read (null when it couldn't be); null before a drop.</summary>
    public Task<byte[]?>? Received { get; private set; }

    /// <summary>Connects and shows the window; null, saying why, where the compositor lacks what it needs.</summary>
    public static DragPeer? Create(out string? missing)
    {
        var peer = new DragPeer();
        peer._display = WaylandClient.wl_display_connect(null);
        if (peer._display == 0)
        {
            missing = "no Wayland compositor to connect to";
            return null;
        }
        peer._registry = WlDisplay.GetRegistry(peer._display);
        WlRegistry.Listen(peer._registry, peer);
        _ = WaylandClient.wl_display_roundtrip(peer._display);
        WaylandProxies.ThrowIfDispatchFailed();
        missing = peer._compositor == 0 || peer._shm == 0 || peer._wmBase == 0 ? "no compositor, shared memory or xdg shell"
            : peer._seat == 0 ? "no seat"
            : peer._manager == 0 ? "no data device manager of version 3 (drag-and-drop actions)" : null;
        if (missing is not null)
        {
            peer.Dispose();
            return null;
        }
        peer._pointer = WlSeat.GetPointer(peer._seat);
        WlPointer.Listen(peer._pointer, peer);
        peer._dataDevice = WlDataDeviceManager.GetDataDevice(peer._manager, peer._seat);
        WlDataDevice.Listen(peer._dataDevice, peer);
        peer._surface = WlCompositor.CreateSurface(peer._compositor);
        peer._xdgSurface = XdgWmBase.GetXdgSurface(peer._wmBase, peer._surface);
        XdgSurface.Listen(peer._xdgSurface, peer);
        peer._toplevel = XdgSurface.GetToplevel(peer._xdgSurface);
        XdgToplevel.SetTitle(peer._toplevel, Title);
        XdgToplevel.SetMinSize(peer._toplevel, Width, Height);
        XdgToplevel.SetMaxSize(peer._toplevel, Width, Height);
        WlSurface.Commit(peer._surface);
        peer._buffer = peer.MakeBuffer();
        peer.Dispatch();
        return peer;
    }

    void WlRegistry.IEvents.Global(nint proxy, uint name, string? @interface, uint version)
    {
        switch (@interface)
        {
            case "wl_compositor":
                _compositor = WlRegistry.Bind(proxy, name, WlCompositor.Interface, Math.Min(version, 4));
                break;
            case "wl_shm":
                _shm = WlRegistry.Bind(proxy, name, WlShm.Interface, 1);
                break;
            case "xdg_wm_base":
                _wmBase = WlRegistry.Bind(proxy, name, XdgWmBase.Interface, 1);
                XdgWmBase.Listen(_wmBase, this);
                break;
            case "wl_seat" when _seat == 0:
                _seat = WlRegistry.Bind(proxy, name, WlSeat.Interface, Math.Min(version, 5));
                break;
            case "wl_data_device_manager" when version >= 3:
                _manager = WlRegistry.Bind(proxy, name, WlDataDeviceManager.Interface, 3);
                break;
        }
    }

    /// <summary>A buffer of the window's size, in one grey.</summary>
    private nint MakeBuffer()
    {
        const int Stride = Width * 4, Size = Stride * Height;
        var name = "cis-drag-peer\0"u8;
        int fd;
        fixed (byte* n = name) fd = Libc.memfd_create(n, Libc.MFD_CLOEXEC);
        if (fd < 0 || Libc.ftruncate(fd, Size) != 0) throw new InvalidOperationException("No memory file for the helper's window.");
        var map = Libc.mmap(0, (nuint)Size, Libc.PROT_READ | Libc.PROT_WRITE, Libc.MAP_SHARED, fd, 0);
        new Span<uint>((void*)map, Width * Height).Fill(0xFF707070);
        _ = Libc.munmap(map, (nuint)Size);
        var pool = WlShm.CreatePool(_shm, fd, Size);
        var buffer = WlShmPool.CreateBuffer(pool, 0, Width, Height, Stride, WlShm.Format.Xrgb8888);
        WlShmPool.Destroy(pool);
        _ = Libc.close(fd);
        return buffer;
    }

    void XdgWmBase.IEvents.Ping(nint proxy, uint serial) => XdgWmBase.Pong(proxy, serial);

    void XdgSurface.IEvents.Configure(nint proxy, uint serial)
    {
        XdgSurface.AckConfigure(proxy, serial);
        if (_configured) return;
        _configured = true;
        WlSurface.Attach(_surface, _buffer, 0, 0);
        WlSurface.Damage(_surface, 0, 0, Width, Height);
        WlSurface.Commit(_surface);
        IsMapped = true;
    }

    // ---- the pointer ----

    void WlPointer.IEvents.Enter(nint proxy, uint serial, nint surface, double surfaceX, double surfaceY) => PointerInside = surface == _surface;

    void WlPointer.IEvents.Leave(nint proxy, uint serial, nint surface) => PointerInside = false;

    void WlPointer.IEvents.Button(nint proxy, uint serial, uint time, uint button, WlPointer.ButtonState state)
    {
        if (button != BTN_LEFT || state != WlPointer.ButtonState.Pressed || _toDrag is not { } types) return;
        _toDrag = null;
        _source = WlDataDeviceManager.CreateDataSource(_manager);
        WlDataSource.Listen(_source, this);
        foreach (var (type, _) in types) WlDataSource.Offer(_source, type);
        WlDataSource.SetActions(_source, _dragActions);
        WlDataDevice.StartDrag(_dataDevice, _source, _surface, 0, serial);
        _served = types;
        Dragging = true;
    }

    // ---- as a drag's source ----

    /// <summary>
    /// Starts a drag of <paramref name="types"/> (each type's bytes) allowing <paramref name="actions"/> on the next
    /// press of the primary button on the window.
    /// </summary>
    public void DragOnPress((string Type, string Text)[] types, DndAction actions)
    {
        _toDrag = [.. types.Select(t => (t.Type, Encoding.UTF8.GetBytes(t.Text)))];
        _dragActions = actions;
        _drops = null;
        Dragging = DropPerformed = Finished = Cancelled = false;
        Target = null;
        Action = DndAction.None;
        Sent.Clear();
    }

    void WlDataSource.IEvents.Target(nint proxy, string? mimeType) => Target = mimeType;

    void WlDataSource.IEvents.Send(nint proxy, string? mimeType, int fd)
    {
        try
        {
            Sent.Add(mimeType ?? "");
            foreach (var (type, bytes) in _served)
            {
                if (type != mimeType) continue;
                // Small enough for the pipe to take at once.
                fixed (byte* data = bytes) _ = Libc.write(fd, data, (nuint)bytes.Length);
                break;
            }
        }
        finally
        {
            _ = Libc.close(fd);
        }
    }

    void WlDataSource.IEvents.Action(nint proxy, DndAction dndAction) => Action = dndAction;

    void WlDataSource.IEvents.DndDropPerformed(nint proxy) => DropPerformed = true;

    void WlDataSource.IEvents.DndFinished(nint proxy)
    {
        Finished = true;
        DestroySource();
    }

    void WlDataSource.IEvents.Cancelled(nint proxy)
    {
        Cancelled = true;
        DestroySource();
    }

    private void DestroySource()
    {
        if (_source != 0) WlDataSource.Destroy(_source);
        _source = 0;
    }

    // ---- as a drop's target ----

    /// <summary>Takes drops on the window from now: accepting <paramref name="type"/>, with <paramref name="actions"/> and <paramref name="preferred"/>.</summary>
    public void TakeDrops(string type, DndAction actions, DndAction preferred)
    {
        _drops = (type, actions, preferred);
        _toDrag = null;
        Received = null;
        Enters = Leaves = 0;
    }

    void WlDataDevice.IEvents.DataOffer(nint proxy, nint id)
    {
        _offerTypes[id] = [];
        WlDataOffer.Listen(id, this);
    }

    void WlDataOffer.IEvents.Offer(nint proxy, string? mimeType)
    {
        if (mimeType is not null && _offerTypes.TryGetValue(proxy, out var types)) types.Add(mimeType);
    }

    void WlDataOffer.IEvents.SourceActions(nint proxy, DndAction sourceActions) => _offerActions[proxy] = sourceActions;

    void WlDataOffer.IEvents.Action(nint proxy, DndAction dndAction)
    {
        if (proxy == _dropOffer) OfferAction = dndAction;
    }

    void WlDataDevice.IEvents.Selection(nint proxy, nint id)
    {
        // The clipboard's: not this client's business.
        if (_selectionOffer != 0) DestroyOffer(_selectionOffer);
        _selectionOffer = id;
    }

    void WlDataDevice.IEvents.Enter(nint proxy, uint serial, nint surface, double x, double y, nint id)
    {
        if (id == 0) return;
        // Kept until the drag leaves, whether taken or not: wlroots cancels a drag whose target destroys its offer
        // while the drag is still over it.
        _dropOffer = id;
        Offered = _offerTypes.TryGetValue(id, out var types) ? types : [];
        SourceActions = _offerActions.GetValueOrDefault(id);
        OfferAction = DndAction.None;
        // Its own drag comes over its window first, which it doesn't take.
        if (_drops is not { } drops) return;
        Enters++;
        WlDataOffer.Accept(id, serial, Offered.Contains(drops.Type) ? drops.Type : null);
        WlDataOffer.SetActions(id, drops.Actions, drops.Preferred);
    }

    void WlDataDevice.IEvents.Leave(nint proxy)
    {
        if (_dropOffer == 0) return;
        if (_drops is not null) Leaves++;
        Offered = [];
        // A drop's offer is kept until it is read and finished (the compositor leaves once it is dropped).
        if (Received is not null) return;
        DestroyOffer(_dropOffer);
        _dropOffer = 0;
    }

    void WlDataDevice.IEvents.Drop(nint proxy)
    {
        if (_dropOffer == 0 || _drops is not { } drops) return;
        if (!WaylandTransfer.Pipe(out var readEnd, out var writeEnd)) throw new InvalidOperationException("No pipe for the drop.");
        WlDataOffer.Receive(_dropOffer, drops.Type, writeEnd);
        _ = Libc.close(writeEnd);
        _ = WaylandClient.wl_display_flush(_display);
        Received = WaylandTransfer.ReadAsync(readEnd, 1 << 20);
    }

    /// <summary>Finishes the drop read (<see cref="Received"/>): the source hears it done.</summary>
    public void FinishDrop()
    {
        if (_dropOffer == 0) return;
        WlDataOffer.Finish(_dropOffer);
        DestroyOffer(_dropOffer);
        _dropOffer = 0;
        Flush();
    }

    private void DestroyOffer(nint offer)
    {
        _offerTypes.Remove(offer);
        _offerActions.Remove(offer);
        WlDataOffer.Destroy(offer);
    }

    /// <summary>Reads what the compositor sent meanwhile, sending what was asked.</summary>
    public void Dispatch()
    {
        if (WaylandClient.wl_display_roundtrip(_display) < 0) throw new InvalidOperationException("The helper's connection broke.");
        WaylandProxies.ThrowIfDispatchFailed();
    }

    private void Flush()
    {
        if (WaylandClient.wl_display_flush(_display) < 0) throw new InvalidOperationException("The helper's connection broke.");
    }

    public void Dispose()
    {
        if (_display == 0) return;
        // Disconnecting destroys every object of the connection on the compositor's side, the window among them.
        WaylandClient.wl_display_disconnect(_display);
        _display = 0;
    }
}
