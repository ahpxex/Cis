using System.IO.Compression;
using System.Runtime.InteropServices;
using Cis.Graphics;
using Cis.Interop.ObjC;

namespace Cis.Platform.MacOS;

/// <summary>
/// An image on a pasteboard item as a promise of its PNG and TIFF (<c>NSPasteboardItemDataProvider</c>): both are encoded
/// on other threads from the moment the item is made, and handed to the pasteboard when a reader asks for them.
/// </summary>
/// <remarks>
/// <para>
/// Encoded on the UI thread, a copy of a window's worth at twice the density held it for 60 ms and more (most of it the
/// PNG), and over 230 ms on a busy CI machine; promised, the copy returns once the item is made, and a paste right
/// after waits only for what is left of the encoding.
/// </para>
/// <para>
/// A reader in another app asks this one's main thread, which waits for that type's encoding. A reader in this app is
/// answered on its own thread, at once (AppKit calls the provider directly, and logs a warning when that isn't the main
/// thread, as in tests).
/// </para>
/// <para>
/// A promise ends when the pasteboard is done with it: both types handed over, or the item cleared away
/// (<c>pasteboardFinishedWithDataProvider:</c>), or the item never written (<see cref="Abandon"/>). An app that ends
/// would take what it still promised with it, so <see cref="ProvideAll"/>, which the platform calls as its run ends and
/// before macOS ends the process, hands it over: the copy outlives the app, as an eager one did.
/// </para>
/// </remarks>
internal sealed unsafe class MacPromisedImage
{
    internal const string PngType = "public.png";
    internal const string TiffType = "public.tiff";

    private static readonly Lazy<ObjCClass> s_class = new(Register);
    private static readonly Lock s_gate = new();
    private static readonly List<MacPromisedImage> s_open = [];

    private readonly Lock _gate = new();
    private readonly Task<byte[]> _png;
    private readonly Task<byte[]> _tiff;
    private nint _provider;
    private nint _item;
    private bool _pngGiven;
    private bool _tiffGiven;

    private MacPromisedImage(nint item, Bitmap image)
    {
        _png = Task.Run(() => PngEncoder.Encode(image, CompressionLevel.Fastest));
        _tiff = Task.Run(() =>
        {
            using var pool = AutoreleasePool.Push();
            return NSData.ToArray(Images.CreateTiff(image));
        });
        // Kept for ProvideAll, which hands the data to the item written (in this process the pasteboard keeps that
        // same object); released with the provider once the pasteboard is done.
        _item = ObjCRuntime.objc_retain(item);
        _provider = s_class.Value.CreateInstance(this);
    }

    /// <summary>The promises the pasteboard hasn't finished with, for tests.</summary>
    internal static int OpenCount
    {
        get
        {
            lock (s_gate) return s_open.Count;
        }
    }

    /// <summary>
    /// Promises <paramref name="image"/> on <paramref name="item"/>, an <c>NSPasteboardItem</c> not yet written, as PNG
    /// and TIFF. Once the item is written the pasteboard ends the promise; if it never is, <see cref="Abandon"/> does.
    /// </summary>
    public static MacPromisedImage Promise(nint item, Bitmap image)
    {
        ArgumentNullException.ThrowIfNull(image);
        var promised = new MacPromisedImage(item, image);
        using (AutoreleasePool.Push())
        {
            if (!Msg.SendBool(item, Sel.Get("setDataProvider:forTypes:"), promised._provider, MacClipboard.Types(PngType, TiffType)))
            {
                promised.Finish();
                throw new InvalidOperationException("The pasteboard item refused the image's provider.");
            }
        }
        lock (s_gate) s_open.Add(promised);
        return promised;
    }

    /// <summary>Ends the promise of an item that wasn't written after all (the pasteboard refused it, or a drag didn't start).</summary>
    public void Abandon() => Finish();

    /// <summary>
    /// Hands each open promise's data to its item: what an app ending does, so what it put on the pasteboard stays
    /// there once it is gone. On the main thread; waits for the encodings still running; never throws.
    /// </summary>
    public static void ProvideAll()
    {
        MacPromisedImage[] open;
        lock (s_gate) open = [.. s_open];
        foreach (var promised in open)
        {
            try
            {
                promised.Provide(PngType);
                promised.Provide(TiffType);
            }
            catch (Exception ex)
            {
                // Called as the run ends: what went wrong is logged, and the other promises are still kept.
                MacPlatform.ReportFailure(ex);
            }
        }
    }

    /// <summary>Gives the item <paramref name="type"/>'s data, unless it has it or the promise has ended.</summary>
    private void Provide(string type)
    {
        lock (_gate)
        {
            if (_item == 0 || type is not (PngType or TiffType)) return;
            var png = type == PngType;
            if (png ? _pngGiven : _tiffGiven) return;
            // The encoding is the platform's own: a failure is a bug, reported as the native entry point's caller does.
            var bytes = (png ? _png : _tiff).GetAwaiter().GetResult();
            if (png) _pngGiven = true;
            else _tiffGiven = true;
            using var pool = AutoreleasePool.Push();
            MacClipboard.SetData(_item, NSData.Create(bytes), type);
        }
    }

    private void Finish()
    {
        lock (s_gate) s_open.Remove(this);
        lock (_gate)
        {
            if (_provider == 0) return;
            s_class.Value.ClearPeer(_provider);
            ObjCRuntime.objc_release(_provider);
            ObjCRuntime.objc_release(_item);
            _provider = 0;
            _item = 0;
        }
    }

    // ---- native entry points ------------------------------------------------------------------------------------

    private static ObjCClass Register()
    {
        Frameworks.EnsureAppKitLoaded();
        return new ObjCClassBuilder("CisPromisedImage", "NSObject")
            .AddProtocol("NSPasteboardItemDataProvider")
            .AddMethod("pasteboard:item:provideDataForType:", (nint)(delegate* unmanaged<nint, nint, nint, nint, nint, void>)&ProvideDataForType, "v@:@@@")
            .AddMethod("pasteboardFinishedWithDataProvider:", (nint)(delegate* unmanaged<nint, nint, nint, void>)&FinishedWithDataProvider, "v@:@")
            .Register();
    }

    // A reader asks for one of the types: on the main thread for another app, on the reader's for this one.
    [UnmanagedCallersOnly]
    private static void ProvideDataForType(nint self, nint cmd, nint pasteboard, nint item, nint type)
    {
        try
        {
            s_class.Value.GetPeer<MacPromisedImage>(self)?.Provide(NSString.ToManaged(type) ?? "");
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
    }

    [UnmanagedCallersOnly]
    private static void FinishedWithDataProvider(nint self, nint cmd, nint pasteboard)
    {
        try
        {
            s_class.Value.GetPeer<MacPromisedImage>(self)?.Finish();
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
    }
}
