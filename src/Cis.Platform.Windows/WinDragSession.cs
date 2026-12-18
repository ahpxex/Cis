using Cis.Graphics;
using Cis.Interop.Windows;
using Cis.Threading;
using static Cis.Interop.Windows.Ole32;

namespace Cis.Platform.Windows;

/// <summary>
/// A drag the app started from a view (<see cref="WinView.StartDrag"/>): an OLE drag of a shell data object, run by
/// <c>DoDragDrop</c> with the session as its source (<c>IDropSource</c>), until it is dropped or given up.
/// </summary>
/// <remarks>
/// <para>
/// What it carries is the formats <see cref="DataFormats.Offer"/> renders, and <see cref="LocalFormat"/>, marked with
/// the process and the drag's number: the app's views know the drag for this one by it, and see its local object and
/// all its kinds (read from the start itself, not the data object). A drag allowing nothing outside the app carries
/// only the mark, so no other app takes it.
/// </para>
/// <para>
/// Windows tells every target one set of effects, unlike a Mac's outside and within: the source offers what either
/// allows, a drop in the app is narrowed to <see cref="DragStart.AllowedWithin"/>, and what another app did is reported
/// narrowed to <see cref="DragStart.Allowed"/> (a move it was not allowed reads as a copy, so the app keeps what it
/// has). Its image is the shell's drag image (<c>IDragSourceHelper</c>), which Explorer and the app's own windows show.
/// </para>
/// </remarks>
internal sealed unsafe partial class WinDragSession : IDragSession
{
    /// <summary>The format marking a drag this app started; its name is no app's type (it has spaces), so it reads as no kind of data.</summary>
    public const string LocalFormat = "Cis drag in this app";

    private static long s_count;

    private readonly Dispatcher _dispatcher;
    private readonly TaskCompletionSource<DropEffects> _completion = new();
    private readonly float _scale;
    private readonly Point _pointer;
    private IDataObject* _data;
    // The effect a drop on one of the app's views did, which then is the drag's.
    private DropEffects? _droppedWithin;

    /// <param name="dispatcher">The UI thread's, which the app hears the drag ended on.</param>
    /// <param name="start">What the app started.</param>
    /// <param name="scale">The view's scale, device pixels to a unit, which the image is shown at.</param>
    /// <param name="pointer">Where the pointer is in the view as the drag starts, which keeps its place in the image.</param>
    public WinDragSession(Dispatcher dispatcher, DragStart start, float scale, Point pointer)
    {
        _dispatcher = dispatcher;
        Start = start;
        _scale = scale;
        _pointer = pointer;
        Mark = new byte[16];
        BitConverter.TryWriteBytes(Mark.AsSpan(0, 8), (long)Environment.ProcessId);
        BitConverter.TryWriteBytes(Mark.AsSpan(8, 8), Interlocked.Increment(ref s_count));
        Image = start.Image;
    }

    /// <summary>The drag under way that this app started, if one is.</summary>
    public static WinDragSession? Current { get; private set; }

    public DragStart Start { get; }

    /// <summary>The bytes marking this drag on its data object (<see cref="LocalFormat"/>).</summary>
    public byte[] Mark { get; }

    public Task<DropEffects> Completion => _completion.Task;

    /// <summary>The image shown, the start's until <see cref="SetImage"/> gives another.</summary>
    private Bitmap? Image { get; set; }

    /// <summary>
    /// Runs the drag until it ends (<c>DoDragDrop</c>, whose loop runs the thread's messages meanwhile, posted work and
    /// frames included), then completes <see cref="Completion"/> in posted work.
    /// </summary>
    public void Run(WinPlatform platform)
    {
        var effect = DROPEFFECT_NONE;
        var result = DRAGDROP_S_CANCEL;
        void* source = null;
        try
        {
            _data = CreateData();
            ShowImage(update: false);
            source = ComObjects.InterfaceOf<IDropSource>(new DropSource(platform));
            Current = this;
            var allowed = Mask(Start.Allowed | Start.AllowedWithin);
            result = DoDragDrop(_data, source, allowed, &effect);
        }
        finally
        {
            Current = null;
            var held = (IUnknown*)source;
            Com.Release(ref held);
            Com.Release(ref _data);
            var done = result == DRAGDROP_S_DROP ? _droppedWithin ?? Outside(Effects(effect)) : DropEffects.None;
            _dispatcher.Post(() => _completion.TrySetResult(Narrowest(done)));
        }
    }

    /// <summary>The drag never began (the view closed, or the app failed, as the event it started from was handled).</summary>
    public void Abandon() => _dispatcher.Post(() => _completion.TrySetResult(DropEffects.None));

    /// <summary>A drop on one of the app's views did <paramref name="effect"/>.</summary>
    public void DroppedWithin(DropEffects effect) => _droppedWithin = effect;

    /// <summary>The data object: the content's formats where another app may take it, and the mark.</summary>
    private IDataObject* CreateData()
    {
        var formats = Start.Content is { } content && Start.Allowed != DropEffects.None
            ? DataFormats.Offer(content, Mask(Start.Allowed) & (DROPEFFECT_COPY | DROPEFFECT_MOVE))
            : [];
        formats.Add((DataFormats.Register(LocalFormat), Mark));
        return DataObjectWriter.Create(formats);
    }

    public void SetImage(Bitmap image)
    {
        ArgumentNullException.ThrowIfNull(image);
        Image = image;
        // Before the drag began (from the handler that started it) it is the image it begins with.
        if (_data is not null) ShowImage(update: true);
    }

    /// <summary>
    /// Puts the image on the data object for the shell's helper to show, at the view's scale, the pointer where it was
    /// in it; with <paramref name="update"/>, mid-drag, has the helper's drag window show it anew.
    /// </summary>
    private void ShowImage(bool update)
    {
        if (Image is not { } image || _data is null) return;
        var bounds = Start.ImageBounds;
        var width = Math.Max(1, (int)MathF.Round(bounds.Width * _scale));
        var height = Math.Max(1, (int)MathF.Round(bounds.Height * _scale));
        // Drawn into the bounds as on a Mac: a larger image is scaled down to them; a smaller one shows as it is.
        if (image.Width > width || image.Height > height) image = BitmapScaler.Downscale(image, Math.Min(width, image.Width), Math.Min(height, image.Height));
        var bitmap = CreateBitmap(image);
        if (bitmap == 0) return;
        var drag = new Shell32.SHDRAGIMAGE
        {
            cx = image.Width,
            cy = image.Height,
            offsetX = (int)Math.Clamp((_pointer.X - bounds.X) * image.Width / bounds.Width, 0, image.Width - 1),
            offsetY = (int)Math.Clamp((_pointer.Y - bounds.Y) * image.Height / bounds.Height, 0, image.Height - 1),
            hbmpDragImage = bitmap,
            crColorKey = Shell32.CLR_NONE,
        };
        IDragSourceHelper* helper = null;
        try
        {
            var clsid = Shell32.CLSID_DragDropHelper;
            var iid = IDragSourceHelper.IID;
            if (CoCreateInstance(&clsid, null, CLSCTX_INPROC_SERVER, &iid, (void**)&helper) < 0 || helper->InitializeFromBitmap(&drag, _data) < 0)
            {
                // The helper owns the bitmap only once it took it.
                _ = Gdi32.DeleteObject(bitmap);
                return;
            }
        }
        finally
        {
            Com.Release(ref helper);
        }
        if (update && DragWindow() is var window and not 0) _ = User32.PostMessageW(window, Shell32.DDWM_UPDATEWINDOW, 0, 0);
    }

    /// <summary>The helper's drag window, which it names on the data object (the <c>DragWindow</c> format) as the drag begins; 0 if it hasn't.</summary>
    private nint DragWindow() =>
        DataObjectReader.Bytes(_data, DataFormats.Register("DragWindow")) is { Length: >= 4 } bytes ? (nint)BitConverter.ToInt32(bytes) : 0;

    /// <summary>A 32-bit premultiplied, top-down bitmap of <paramref name="image"/>, as the helper takes it; 0 if none could be made.</summary>
    private static nint CreateBitmap(Bitmap image)
    {
        var header = new Gdi32.BITMAPINFOHEADER
        {
            biSize = (uint)sizeof(Gdi32.BITMAPINFOHEADER),
            biWidth = image.Width,
            biHeight = -image.Height,
            biPlanes = 1,
            biBitCount = 32,
            biCompression = Gdi32.BI_RGB,
        };
        void* bits;
        var bitmap = Gdi32.CreateDIBSection(0, &header, Gdi32.DIB_RGB_COLORS, &bits, 0, 0);
        if (bitmap == 0 || bits is null) return 0;
        var source = image.Pixels;
        var target = new Span<byte>(bits, source.Length);
        for (var i = 0; i < source.Length; i += 4)
        {
            target[i] = source[i + 2];
            target[i + 1] = source[i + 1];
            target[i + 2] = source[i];
            target[i + 3] = source[i + 3];
        }
        return bitmap;
    }

    /// <summary>
    /// What a drop in another app did, as the app hears it: within what it allowed there; something else (a move where
    /// only a copy was allowed, as Windows offered the target both) reads as a copy, so the app keeps what it has.
    /// </summary>
    private DropEffects Outside(DropEffects did)
    {
        if ((did & Start.Allowed) != 0) return did & Start.Allowed;
        return did != DropEffects.None && (Start.Allowed & DropEffects.Copy) != 0 ? DropEffects.Copy : DropEffects.None;
    }

    /// <summary>OLE's effects for <paramref name="effects"/>.</summary>
    public static uint Mask(DropEffects effects) =>
        ((effects & DropEffects.Copy) != 0 ? DROPEFFECT_COPY : 0) | ((effects & DropEffects.Move) != 0 ? DROPEFFECT_MOVE : 0) | ((effects & DropEffects.Link) != 0 ? DROPEFFECT_LINK : 0);

    private static DropEffects Effects(uint effect) =>
        ((effect & DROPEFFECT_COPY) != 0 ? DropEffects.Copy : 0) | ((effect & DROPEFFECT_MOVE) != 0 ? DropEffects.Move : 0) | ((effect & DROPEFFECT_LINK) != 0 ? DropEffects.Link : 0);

    /// <summary>One effect of several (a target answering more than one): a copy before a link before a move, which takes nothing from the app it wasn't sure of.</summary>
    private static DropEffects Narrowest(DropEffects effects) =>
        (effects & DropEffects.Copy) != 0 ? DropEffects.Copy : (effects & DropEffects.Link) != 0 ? DropEffects.Link : effects & DropEffects.Move;

    /// <summary>
    /// The drag's source as OLE asks it: drop when the primary button is let go, give up on Escape (or once the app
    /// failed), and the system's cursors meanwhile.
    /// </summary>
    [System.Runtime.InteropServices.Marshalling.GeneratedComClass]
    private sealed partial class DropSource(WinPlatform platform) : IDropSource
    {
        public int QueryContinueDrag(int escapePressed, uint keyState) =>
            escapePressed != 0 || platform.Failed ? DRAGDROP_S_CANCEL
            : (keyState & User32.MK_LBUTTON) == 0 ? DRAGDROP_S_DROP
            : NOERROR;

        public int GiveFeedback(uint effect) => DRAGDROP_S_USEDEFAULTCURSORS;
    }
}
