using System.Runtime.InteropServices;
using Cis.Graphics;
using Cis.Interop.ObjC;

namespace Cis.Platform.MacOS;

/// <summary>
/// Capturing the screens (<see cref="IScreenCapture"/>) with ScreenCaptureKit (macOS 14 and later): the sources from
/// <c>SCShareableContent</c>, an image from <c>SCScreenshotManager</c>, a recording from an <c>SCStream</c> whose
/// frames come to an output object on a serial dispatch queue of its own.
/// </summary>
/// <remarks>
/// <para>
/// Every call first reads the permission with <c>CGPreflightScreenCaptureAccess</c>, which shows nothing, and without
/// it fails before ScreenCaptureKit is called (or loaded): its calls are what would make the system ask the user.
/// </para>
/// <para>
/// A source is found again by its id in the shareable content fetched for each capture, so a source listed earlier
/// captures what it is now (moved, resized), and one gone fails. Images are drawn into premultiplied RGBA in sRGB by
/// CoreGraphics; recorded frames come as BGRA in sRGB (the configuration asks for both) and are swizzled into a frame
/// of the recording's pool on the queue, without a copy in between.
/// </para>
/// </remarks>
/// <param name="platform">The platform whose UI thread the results come on.</param>
/// <param name="readsAllowed">
/// Reads whether the user allows screen recording, in place of <c>CGPreflightScreenCaptureAccess</c>: for the window
/// tests, to check the refusal on a Mac where the permission is granted. Null: the system's answer.
/// </param>
internal sealed unsafe partial class MacScreenCapture(MacPlatform platform, Func<bool>? readsAllowed = null) : IScreenCapture
{
    // SCStream.h: SCStreamOutputType, SCFrameStatus; CoreVideo's kCVPixelFormatType_32BGRA ('BGRA').
    internal const nint OutputTypeScreen = 0;
    internal const nint FrameStatusComplete = 0;
    internal const uint PixelFormatBgra = 0x42475241;

    // SCError.h: SCStreamErrorCode.
    internal const long ErrorUserDeclined = -3801;
    internal const long ErrorNoWindowList = -3813;
    internal const long ErrorNoDisplayList = -3814;
    internal const long ErrorNoCaptureSource = -3815;
    internal const long ErrorUserStopped = -3817;
    internal const long ErrorSystemStoppedStream = -3821;

    // CVPixelBuffer.h: kCVPixelBufferLock_ReadOnly.
    internal const ulong LockReadOnly = 1;

    private static readonly Lazy<ObjCClass> s_output = new(RegisterOutput);

    // The recordings starting (their content being fetched, their stream starting) and going on, which the run's end
    // stops: they are seen on ScreenCaptureKit's queues too.
    private readonly Lock _lock = new();
    private readonly HashSet<RecordingRequest> _starting = new();
    private readonly HashSet<MacScreenRecording> _live = new();

    /// <summary>Whether this macOS has what the capture uses: <c>SCScreenshotManager</c> came in macOS 14.</summary>
    public static bool IsSupported => OperatingSystem.IsMacOSVersionAtLeast(14);

    /// <inheritdoc/>
    public bool IsAllowed => readsAllowed?.Invoke() ?? MacPermissions.Read(PermissionKind.ScreenRecording) == PermissionStatus.Granted;

    /// <inheritdoc/>
    public Task<CaptureSources> GetSourcesAsync(bool includeOwnWindows = false)
    {
        platform.Dispatcher.VerifyAccess();
        if (Refusal() is { } refusal) return Task.FromException<CaptureSources>(refusal);
        var request = new ListRequest(platform, includeOwnWindows);
        Fetch(request, everything: false);
        return request.Pending.Task;
    }

    /// <inheritdoc/>
    public Task<CapturedImage> CaptureAsync(CaptureSource source, CaptureOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        platform.Dispatcher.VerifyAccess();
        if (Refusal() is { } refusal) return Task.FromException<CapturedImage>(refusal);
        var request = new ImageRequest(platform, source, options ?? new CaptureOptions());
        Fetch(request, everything: true);
        return request.Pending.Task;
    }

    /// <inheritdoc/>
    public Task<ScreenRecording> StartRecordingAsync(CaptureSource source, RecordingOptions? options, Action<ScreenFrame> frameReady, Action<ScreenRecording>? ended = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(frameReady);
        platform.Dispatcher.VerifyAccess();
        if (Refusal() is { } refusal) return Task.FromException<ScreenRecording>(refusal);
        var request = new RecordingRequest(this, platform, source, options ?? new RecordingOptions(), frameReady, ended);
        lock (_lock) _starting.Add(request);
        Fetch(request, everything: true);
        return request.Pending.Task;
    }

    /// <summary>
    /// The platform's run ended, the app told it is exiting: recordings going on stop without telling the app, and one
    /// starting stops as its stream starts (its task never completes, as nothing runs on the UI thread now). On the UI
    /// thread.
    /// </summary>
    internal void EndWithRun()
    {
        MacScreenRecording[] live;
        lock (_lock)
        {
            foreach (var request in _starting) request.Abandoned = true;
            _starting.Clear();
            live = [.. _live];
        }
        using var pool = AutoreleasePool.Push();
        foreach (var recording in live) recording.EndRun();
    }

    /// <summary>Whether a recording is starting or going on: for the window tests.</summary>
    internal int RecordingsInFlight
    {
        get
        {
            lock (_lock) return _starting.Count + _live.Count;
        }
    }

    /// <summary>The request's stream started (on ScreenCaptureKit's queue): whether it is the app's, not abandoned as the run ended.</summary>
    private bool Opened(RecordingRequest request, MacScreenRecording recording)
    {
        lock (_lock)
        {
            if (request.Abandoned) return false;
            _starting.Remove(request);
            _live.Add(recording);
            return true;
        }
    }

    /// <summary>The request didn't start (on any thread): whether it was abandoned as the run ended.</summary>
    private bool Forget(RecordingRequest request)
    {
        lock (_lock)
        {
            _starting.Remove(request);
            return request.Abandoned;
        }
    }

    /// <summary>The recording ended (on the UI thread).</summary>
    internal void Closed(MacScreenRecording recording)
    {
        lock (_lock) _live.Remove(recording);
    }

    /// <summary>The refusal of a call without the permission; null with it. Asks nothing.</summary>
    internal PermissionRequiredException? Refusal() => IsAllowed ? null : NotAllowed();

    internal static PermissionRequiredException NotAllowed() => new(PermissionKind.ScreenRecording,
        "The user hasn't allowed the app to record the screen (System Settings > Privacy & Security > Screen & System Audio Recording): ask with Permissions.RequestAsync(PermissionKind.ScreenRecording).");

    /// <summary>What a failure ScreenCaptureKit reported (<paramref name="code"/>) means for a capture of <paramref name="source"/>.</summary>
    internal static Exception FailureOf(long code, string description, CaptureSource? source, bool allowed) => code switch
    {
        _ when !allowed || code == ErrorUserDeclined => NotAllowed(),
        ErrorNoCaptureSource or ErrorNoWindowList or ErrorNoDisplayList when source is not null => new CaptureSourceGoneException(source),
        _ => new InvalidOperationException($"ScreenCaptureKit couldn't capture: {description} ({code})."),
    };

    /// <summary>Why a recording ended, by the error its stream stopped with.</summary>
    internal static RecordingEndReason EndReasonOf(long code, bool allowed) => code switch
    {
        _ when !allowed || code == ErrorUserDeclined => RecordingEndReason.PermissionRevoked,
        ErrorUserStopped => RecordingEndReason.StoppedByUser,
        ErrorNoCaptureSource or ErrorNoWindowList or ErrorNoDisplayList => RecordingEndReason.SourceClosed,
        _ => RecordingEndReason.Failed,
    };

    /// <summary>The size in pixels to capture content of <paramref name="points"/> at <paramref name="scale"/>, within the options' largest.</summary>
    internal static (int Width, int Height) PixelSizeOf(Size points, float scale, CaptureOptions options)
    {
        var width = Math.Max(1, (int)MathF.Round(points.Width * scale));
        var height = Math.Max(1, (int)MathF.Round(points.Height * scale));
        return BitmapScaler.Fit(width, height, options.MaxWidth ?? width, options.MaxHeight ?? height);
    }

    // Fetches the shareable content (everything: off-screen windows too, to find one by id), for the request to answer
    // with on ScreenCaptureKit's queue.
    private static void Fetch(ContentRequest request, bool everything)
    {
        _ = Frameworks.ScreenCaptureKitHandle;
        using var pool = AutoreleasePool.Push();
        var block = EscapingBlock.Create((nint)(delegate* unmanaged<nint, nint, nint, void>)&ContentReady, request);
        try
        {
            ((delegate* unmanaged<nint, nint, byte, byte, nint, void>)Msg.Handle)(ObjCRuntime.GetClass("SCShareableContent"),
                Sel.Get("getShareableContentExcludingDesktopWindows:onScreenWindowsOnly:completionHandler:"), 1, everything ? (byte)0 : (byte)1, block);
        }
        finally
        {
            EscapingBlock.Release(block);
        }
    }

    [UnmanagedCallersOnly]
    private static void ContentReady(nint block, nint content, nint error)
    {
        ContentRequest? request = null;
        try
        {
            request = (ContentRequest)EscapingBlock.GetTarget(block);
            using var pool = AutoreleasePool.Push();
            if (error != 0 || content == 0) request.Fail(FailureOf(Code(error), Describe(error), request.Source, IsAllowedNow()));
            else request.Answer(content);
        }
        catch (Exception e)
        {
            if (request is null) MacPlatform.ReportFailure(e);
            else request.Fail(e);
        }
    }

    private static bool IsAllowedNow() => MacPermissions.Read(PermissionKind.ScreenRecording) == PermissionStatus.Granted;

    internal static long Code(nint error) => error == 0 ? 0 : (long)Msg.Send(error, Sel.Get("code"));

    internal static string Describe(nint error) =>
        error == 0 ? "no answer" : NSString.ToManaged(Msg.Send(error, Sel.Get("localizedDescription")));

    /// <summary>A content filter (+1) of the display or window of <paramref name="source"/>'s id in <paramref name="content"/>; 0 when it is gone.</summary>
    private static nint FilterFor(nint content, CaptureSource source)
    {
        if (!uint.TryParse(source.Id, System.Globalization.CultureInfo.InvariantCulture, out var id)) return 0;
        var filterClass = ObjCRuntime.GetClass("SCContentFilter");
        if (source.Kind == CaptureSourceKind.Display)
        {
            foreach (var display in Items(Msg.Send(content, Sel.Get("displays"))))
            {
                if ((uint)Msg.Send(display, Sel.Get("displayID")) != id) continue;
                var none = Msg.Send(ObjCRuntime.GetClass("NSArray"), Sel.Get("array"));
                return Msg.Send(Msg.Send(filterClass, Sel.Get("alloc")), Sel.Get("initWithDisplay:excludingWindows:"), display, none);
            }
            return 0;
        }
        foreach (var window in Items(Msg.Send(content, Sel.Get("windows"))))
        {
            if ((uint)Msg.Send(window, Sel.Get("windowID")) != id) continue;
            return Msg.Send(Msg.Send(filterClass, Sel.Get("alloc")), Sel.Get("initWithDesktopIndependentWindow:"), window);
        }
        return 0;
    }

    /// <summary>The content a filter captures, in points, and its pixels per point.</summary>
    private static (Size Points, float Scale) InfoOf(nint filter)
    {
        var info = Msg.Send(ObjCRuntime.GetClass("SCShareableContent"), Sel.Get("infoForFilter:"), filter);
        var rect = Msg.SendRect(info, Sel.Get("contentRect"));
        var scale = Msg.SendFloat(info, Sel.Get("pointPixelScale"));
        return (new Size((float)rect.Width, (float)rect.Height), scale > 0 ? scale : 1);
    }

    /// <summary>A stream configuration (+1) for frames of <paramref name="width"/> × <paramref name="height"/> BGRA pixels in sRGB.</summary>
    private static nint Configuration(int width, int height, CaptureOptions options)
    {
        var config = Msg.Send(Msg.Send(ObjCRuntime.GetClass("SCStreamConfiguration"), Sel.Get("alloc")), Sel.Get("init"));
        Msg.SendVoid(config, Sel.Get("setWidth:"), width);
        Msg.SendVoid(config, Sel.Get("setHeight:"), height);
        ((delegate* unmanaged<nint, nint, uint, void>)Msg.Handle)(config, Sel.Get("setPixelFormat:"), PixelFormatBgra);
        Msg.SendVoid(config, Sel.Get("setColorSpaceName:"), Frameworks.ReadPointerConstant(Frameworks.CoreGraphicsHandle, "kCGColorSpaceSRGB"));
        Msg.SendVoid(config, Sel.Get("setShowsCursor:"), options.ShowsCursor);
        // A window resized while recorded is scaled into the frames, its proportions kept; and taken without its shadow.
        Msg.SendVoid(config, Sel.Get("setScalesToFit:"), true);
        Msg.SendVoid(config, Sel.Get("setPreservesAspectRatio:"), true);
        Msg.SendVoid(config, Sel.Get("setIgnoreShadowsSingleWindow:"), true);
        if (options is RecordingOptions recording)
        {
            // At most this many frames a second: one frame every 1/rate seconds.
            var interval = new CMTime(1000, (int)Math.Round(recording.FramesPerSecond * 1000));
            ((delegate* unmanaged<nint, nint, CMTime, void>)Msg.Handle)(config, Sel.Get("setMinimumFrameInterval:"), interval);
            Msg.SendVoid(config, Sel.Get("setQueueDepth:"), 4);
        }
        return config;
    }

    private static IEnumerable<nint> Items(nint array)
    {
        var count = array == 0 ? 0 : Msg.Send(array, Sel.Get("count"));
        for (nint i = 0; i < count; i++) yield return Msg.Send(array, Sel.Get("objectAtIndex:"), i);
    }

    /// <summary>A request answered once the shareable content is fetched, on ScreenCaptureKit's queue.</summary>
    private abstract class ContentRequest(CaptureSource? source)
    {
        public CaptureSource? Source { get; } = source;

        public abstract void Answer(nint content);

        public abstract void Fail(Exception exception);
    }

    private sealed class ListRequest(MacPlatform platform, bool includeOwnWindows) : ContentRequest(null)
    {
        public Pending<CaptureSources> Pending { get; } = new(platform.Dispatcher);

        public override void Fail(Exception exception) => Pending.Fail(exception);

        public override void Answer(nint content)
        {
            var main = Native.CGMainDisplayID();
            var displays = new List<CaptureDisplay>();
            foreach (var display in Items(Msg.Send(content, Sel.Get("displays"))))
            {
                var id = (uint)Msg.Send(display, Sel.Get("displayID"));
                var frame = Msg.SendRect(display, Sel.Get("frame"));
                var none = Msg.Send(ObjCRuntime.GetClass("NSArray"), Sel.Get("array"));
                var filter = Msg.Send(Msg.Send(ObjCRuntime.GetClass("SCContentFilter"), Sel.Get("alloc")), Sel.Get("initWithDisplay:excludingWindows:"), display, none);
                var (_, scale) = InfoOf(filter);
                ObjCRuntime.objc_release(filter);
                var key = id.ToString(System.Globalization.CultureInfo.InvariantCulture);
                var entry = new CaptureDisplay(key, ToRect(frame), scale, key, id == main);
                if (entry.IsMain) displays.Insert(0, entry);
                else displays.Add(entry);
            }
            var own = Environment.ProcessId;
            var windows = new List<CaptureWindow>();
            foreach (var window in Items(Msg.Send(content, Sel.Get("windows"))))
            {
                // Windows of the desktop's normal level, on screen, of an app: not the menu bar's, the Dock's or the desktop's.
                if (Msg.Send(window, Sel.Get("windowLayer")) != 0 || !Msg.SendBool(window, Sel.Get("isOnScreen"))) continue;
                var app = Msg.Send(window, Sel.Get("owningApplication"));
                if (app == 0) continue;
                var bounds = ToRect(Msg.SendRect(window, Sel.Get("frame")));
                if (bounds.Width < 1 || bounds.Height < 1) continue;
                var pid = (int)Msg.Send(app, Sel.Get("processID"));
                if (pid == own && !includeOwnWindows) continue;
                windows.Add(new CaptureWindow(
                    ((uint)Msg.Send(window, Sel.Get("windowID"))).ToString(System.Globalization.CultureInfo.InvariantCulture),
                    bounds, ScaleAt(displays, bounds), Text(Msg.Send(window, Sel.Get("title"))),
                    Text(Msg.Send(app, Sel.Get("applicationName"))), Text(Msg.Send(app, Sel.Get("bundleIdentifier"))), pid, pid == own));
            }
            Pending.Complete(new CaptureSources(displays, windows));
        }

        private static string Text(nint value) => value == 0 ? "" : NSString.ToManaged(value);

        // The scale of the display the middle of a window is on; the main display's if none.
        private static float ScaleAt(List<CaptureDisplay> displays, Rect bounds)
        {
            var middle = new Point(bounds.X + (bounds.Width / 2), bounds.Y + (bounds.Height / 2));
            foreach (var display in displays)
            {
                if (display.Bounds.Contains(middle)) return display.Scale;
            }
            return displays.Count > 0 ? displays[0].Scale : 1;
        }
    }

    private sealed class ImageRequest(MacPlatform platform, CaptureSource source, CaptureOptions options) : ContentRequest(source)
    {
        private Size _points;

        public Pending<CapturedImage> Pending { get; } = new(platform.Dispatcher);

        public override void Fail(Exception exception) => Pending.Fail(exception);

        public override void Answer(nint content)
        {
            var filter = FilterFor(content, Source!);
            if (filter == 0)
            {
                Fail(new CaptureSourceGoneException(Source!));
                return;
            }
            try
            {
                var (points, scale) = InfoOf(filter);
                _points = points;
                var (width, height) = PixelSizeOf(points, scale, options);
                var config = Configuration(width, height, options);
                var block = EscapingBlock.Create((nint)(delegate* unmanaged<nint, nint, nint, void>)&ImageReady, this);
                try
                {
                    Msg.SendVoid(ObjCRuntime.GetClass("SCScreenshotManager"), Sel.Get("captureImageWithFilter:configuration:completionHandler:"), filter, config, block);
                }
                finally
                {
                    EscapingBlock.Release(block);
                    ObjCRuntime.objc_release(config);
                }
            }
            finally
            {
                ObjCRuntime.objc_release(filter);
            }
        }

        [UnmanagedCallersOnly]
        private static void ImageReady(nint block, nint image, nint error)
        {
            ImageRequest? request = null;
            try
            {
                request = (ImageRequest)EscapingBlock.GetTarget(block);
                using var pool = AutoreleasePool.Push();
                if (error != 0 || image == 0)
                {
                    request.Fail(FailureOf(Code(error), Describe(error), request.Source, IsAllowedNow()));
                    return;
                }
                request.Pending.Complete(new CapturedImage(BitmapOf(image), request._points));
            }
            catch (Exception e)
            {
                if (request is null) MacPlatform.ReportFailure(e);
                else request.Fail(e);
            }
        }
    }

    private sealed class RecordingRequest(MacScreenCapture capture, MacPlatform platform, CaptureSource source, RecordingOptions options,
        Action<ScreenFrame> frameReady, Action<ScreenRecording>? ended)
        : ContentRequest(source)
    {
        private MacScreenRecording? _recording;

        public Pending<ScreenRecording> Pending { get; } = new(platform.Dispatcher);

        /// <summary>The run ended while it started: its stream doesn't start, or stops as it does. Under the capture's lock.</summary>
        public bool Abandoned { get; set; }

        public MacScreenCapture Owner { get; } = capture;

        public override void Fail(Exception exception)
        {
            Owner.Forget(this);
            Pending.Fail(exception);
        }

        public override void Answer(nint content)
        {
            // The run ended while the content was fetched: nothing starts.
            lock (Owner._lock)
            {
                if (Abandoned) return;
            }
            var filter = FilterFor(content, Source!);
            if (filter == 0)
            {
                Fail(new CaptureSourceGoneException(Source!));
                return;
            }
            nint config = 0;
            try
            {
                var (points, scale) = InfoOf(filter);
                var (width, height) = PixelSizeOf(points, scale, options);
                config = Configuration(width, height, options);
                _recording = MacScreenRecording.Open(Owner, platform, Source!, width, height, points, frameReady, ended, filter, config);
                var block = EscapingBlock.Create((nint)(delegate* unmanaged<nint, nint, void>)&Started, this);
                try
                {
                    Msg.SendVoid(_recording.Stream, Sel.Get("startCaptureWithCompletionHandler:"), block);
                }
                finally
                {
                    EscapingBlock.Release(block);
                }
            }
            catch
            {
                _recording?.Close();
                _recording = null;
                throw;
            }
            finally
            {
                if (config != 0) ObjCRuntime.objc_release(config);
                ObjCRuntime.objc_release(filter);
            }
        }

        [UnmanagedCallersOnly]
        private static void Started(nint block, nint error)
        {
            RecordingRequest? request = null;
            try
            {
                request = (RecordingRequest)EscapingBlock.GetTarget(block);
                using var pool = AutoreleasePool.Push();
                var recording = request._recording!;
                if (error != 0)
                {
                    // Never handed to the app: its stream goes without telling it of an end.
                    recording.Close();
                    request.Fail(FailureOf(Code(error), Describe(error), request.Source, IsAllowedNow()));
                    return;
                }
                if (!request.Owner.Opened(request, recording))
                {
                    // The run ended as it started: it stops, never handed to the app.
                    recording.Close();
                    return;
                }
                request.Pending.Complete(recording);
            }
            catch (Exception e)
            {
                if (request is null) MacPlatform.ReportFailure(e);
                else request.Fail(e);
            }
        }
    }

    /// <summary>A bitmap of <paramref name="image"/>'s pixels (a <c>CGImage</c>), drawn by CoreGraphics into premultiplied RGBA in sRGB.</summary>
    internal static Bitmap BitmapOf(nint image)
    {
        var width = (int)CGImageGetWidth(image);
        var height = (int)CGImageGetHeight(image);
        return Bitmap.Create(width, height, (image, width, height), static (pixels, state) =>
        {
            var space = Native.CreateSrgbColorSpace();
            fixed (byte* p = pixels)
            {
                var context = CGBitmapContextCreate(p, state.width, state.height, 8, state.width * 4, space, Native.BitmapPremultipliedRgba);
                Native.CGColorSpaceRelease(space);
                if (context == 0) throw new InvalidOperationException($"CoreGraphics made no {state.width}×{state.height} context to draw the capture into.");
                ((delegate* unmanaged<nint, CGRect, nint, void>)s_drawImage)(context, new CGRect(0, 0, state.width, state.height), state.image);
                CGContextRelease(context);
            }
        });
    }

    private static Rect ToRect(CGRect rect) => new((float)rect.X, (float)rect.Y, (float)rect.Width, (float)rect.Height);

    // The output and delegate of a recording's stream: frames come to it on the recording's queue. Its peer is the
    // recording, let go when the object is deallocated (once the stream let go of it), so no callback finds it freed.
    private static ObjCClass RegisterOutput()
    {
        _ = Frameworks.ScreenCaptureKitHandle;
        var builder = new ObjCClassBuilder("CisScreenStreamOutput", "NSObject");
        // The protocols are declared where the runtime has them: ScreenCaptureKit's are registered only once something
        // refers to them, and the stream messages its output and delegate by their methods.
        _ = builder.TryAddProtocol("SCStreamOutput");
        _ = builder.TryAddProtocol("SCStreamDelegate");
        return builder
            .AddMethod("stream:didOutputSampleBuffer:ofType:", (nint)(delegate* unmanaged<nint, nint, nint, nint, nint, void>)&DidOutput, "v@:@^vq")
            .AddMethod("stream:didStopWithError:", (nint)(delegate* unmanaged<nint, nint, nint, nint, void>)&DidStop, "v@:@@")
            .AddMethod("dealloc", (nint)(delegate* unmanaged<nint, nint, void>)&Dealloc, "v@:")
            .Register();
    }

    /// <summary>The class of the recordings' stream outputs, registered on first use.</summary>
    internal static ObjCClass OutputClass => s_output.Value;

    [UnmanagedCallersOnly]
    private static void DidOutput(nint self, nint sel, nint stream, nint sampleBuffer, nint type)
    {
        try
        {
            if (type != OutputTypeScreen) return;
            s_output.Value.GetPeer<MacScreenRecording>(self)?.OnSample(sampleBuffer);
        }
        catch (Exception e)
        {
            MacPlatform.ReportFailure(e);
        }
    }

    [UnmanagedCallersOnly]
    private static void DidStop(nint self, nint sel, nint stream, nint error)
    {
        try
        {
            using var pool = AutoreleasePool.Push();
            s_output.Value.GetPeer<MacScreenRecording>(self)?.OnStopped(error);
        }
        catch (Exception e)
        {
            MacPlatform.ReportFailure(e);
        }
    }

    [UnmanagedCallersOnly]
    private static void Dealloc(nint self, nint sel)
    {
        try
        {
            s_output.Value.ClearPeer(self);
            _ = Msg.SendSuper(self, s_output.Value.SuperClass, sel);
        }
        catch (Exception e)
        {
            MacPlatform.ReportFailure(e);
        }
    }

    [LibraryImport(Frameworks.CoreGraphics)]
    private static partial nint CGBitmapContextCreate(void* data, nint width, nint height, nint bitsPerComponent, nint bytesPerRow, nint space, uint bitmapInfo);

    // CGContextDrawImage takes a CGRect by value, which generated marshalling doesn't pass: called by its address.
    private static readonly nint s_drawImage = NativeLibrary.GetExport(Frameworks.CoreGraphicsHandle, "CGContextDrawImage");

    [LibraryImport(Frameworks.CoreGraphics)]
    private static partial void CGContextRelease(nint context);

    [LibraryImport(Frameworks.CoreGraphics)]
    private static partial nint CGImageGetWidth(nint image);

    [LibraryImport(Frameworks.CoreGraphics)]
    private static partial nint CGImageGetHeight(nint image);
}

/// <summary>CoreMedia's <c>CMTime</c>: <see cref="Value"/> / <see cref="Timescale"/> seconds.</summary>
[StructLayout(LayoutKind.Sequential)]
internal readonly struct CMTime(long value, int timescale)
{
    // CMTime.h: kCMTimeFlags_Valid.
    private const uint FlagValid = 1;

    public readonly long Value = value;
    public readonly int Timescale = timescale;
    public readonly uint Flags = FlagValid;
    public readonly long Epoch;

    public bool IsValid => (Flags & FlagValid) != 0 && Timescale > 0;

    public TimeSpan ToTimeSpan() => IsValid ? TimeSpan.FromTicks((long)((double)Value / Timescale * TimeSpan.TicksPerSecond)) : TimeSpan.Zero;
}

/// <summary>
/// A recording with an <c>SCStream</c>: the stream calls its output (<see cref="MacScreenCapture.OutputClass"/>) with
/// each frame on a serial queue of its own, where the frame's pixel buffer is swizzled into a frame of the pool.
/// </summary>
internal sealed unsafe partial class MacScreenRecording : ScreenRecording
{
    private readonly Size _points;
    private nint _output;
    private nint _queue;
    private long _start = long.MinValue;

    private readonly MacScreenCapture _owner;

    private MacScreenRecording(MacScreenCapture owner, MacPlatform platform, CaptureSource source, int width, int height, Size points,
        Action<ScreenFrame> frameReady, Action<ScreenRecording>? ended)
        : base(source, width, height, platform.Dispatcher, frameReady, ended)
    {
        _owner = owner;
        _points = points;
    }

    /// <summary>
    /// A recording whose stream (not started) is of <paramref name="filter"/> and <paramref name="config"/>, its frames
    /// going to its output on a queue of its own.
    /// </summary>
    public static MacScreenRecording Open(MacScreenCapture owner, MacPlatform platform, CaptureSource source, int width, int height, Size points,
        Action<ScreenFrame> frameReady, Action<ScreenRecording>? ended, nint filter, nint config)
    {
        var recording = new MacScreenRecording(owner, platform, source, width, height, points, frameReady, ended);
        try
        {
            recording.Open(filter, config);
        }
        catch
        {
            recording.Close();
            throw;
        }
        return recording;
    }

    /// <summary>The <c>SCStream</c>; 0 once closed.</summary>
    public nint Stream { get; private set; }

    private void Open(nint filter, nint config)
    {
        var output = MacScreenCapture.OutputClass.CreateInstance(this);
        _output = output;
        fixed (byte* label = "org.cis.screen-recording\0"u8) _queue = dispatch_queue_create(label, 0);
        Stream = Msg.Send(Msg.Send(ObjCRuntime.GetClass("SCStream"), Sel.Get("alloc")), Sel.Get("initWithFilter:configuration:delegate:"), filter, config, output);
        if (Stream == 0) throw new InvalidOperationException("ScreenCaptureKit made no stream of the source.");
        nint error = 0;
        var added = ((delegate* unmanaged<nint, nint, nint, nint, nint, nint*, byte>)Msg.Handle)(
            Stream, Sel.Get("addStreamOutput:type:sampleHandlerQueue:error:"), output, MacScreenCapture.OutputTypeScreen, _queue, &error);
        if (added == 0) throw new InvalidOperationException($"ScreenCaptureKit took no output for the stream: {MacScreenCapture.Describe(error)}.");
    }

    /// <summary>Stops the stream (if it runs) and lets go of it, its output and its queue; callbacks still coming find the recording ended.</summary>
    public void Close()
    {
        if (Stream != 0)
        {
            Msg.SendVoid(Stream, Sel.Get("stopCaptureWithCompletionHandler:"), 0);
            ObjCRuntime.objc_release(Stream);
            Stream = 0;
        }
        if (_output != 0)
        {
            ObjCRuntime.objc_release(_output);
            _output = 0;
        }
        if (_queue != 0)
        {
            dispatch_release(_queue);
            _queue = 0;
        }
    }

    /// <inheritdoc/>
    protected override void StopCapture()
    {
        using var pool = AutoreleasePool.Push();
        Close();
        _owner.Closed(this);
    }

    /// <summary>The platform's run ended: the recording stops without telling the app.</summary>
    public void EndRun() => EndWithRun();

    /// <summary>A frame from the stream, on its queue: a complete one is written into a frame of the pool.</summary>
    public void OnSample(nint sampleBuffer)
    {
        if (sampleBuffer == 0 || CMSampleBufferIsValid(sampleBuffer) == 0) return;
        // Frames the system sends without an image (nothing changed, the display went blank) carry another status.
        var attachments = CMSampleBufferGetSampleAttachmentsArray(sampleBuffer, 0);
        if (attachments == 0 || CFArrayGetCount(attachments) == 0) return;
        var info = CFArrayGetValueAtIndex(attachments, 0);
        var status = Native.CFDictionaryGetValue(info, Frameworks.ReadPointerConstant(Frameworks.ScreenCaptureKitHandle, "SCStreamFrameInfoStatus"));
        if (status == 0 || Msg.Send(status, Sel.Get("integerValue")) != MacScreenCapture.FrameStatusComplete) return;
        var image = CMSampleBufferGetImageBuffer(sampleBuffer);
        if (image == 0 || CVPixelBufferGetPixelFormatType(image) != MacScreenCapture.PixelFormatBgra) return;
        var time = CMSampleBufferGetPresentationTimeStamp(sampleBuffer).ToTimeSpan().Ticks;
        if (_start == long.MinValue) _start = time;
        if (CVPixelBufferLockBaseAddress(image, MacScreenCapture.LockReadOnly) != 0) return;
        try
        {
            var pixels = new Pixels(CVPixelBufferGetBaseAddress(image), (int)CVPixelBufferGetWidth(image), (int)CVPixelBufferGetHeight(image),
                (int)CVPixelBufferGetBytesPerRow(image));
            if (pixels.Base == 0) return;
            WriteFrame(_points, TimeSpan.FromTicks(time - _start), (pixels, FrameWidth, FrameHeight), static (frame, state) =>
            {
                var source = new ReadOnlySpan<byte>((void*)state.pixels.Base, ((state.pixels.Height - 1) * state.pixels.Stride) + (state.pixels.Width * 4));
                ScreenPixels.BgraToRgba(source, state.pixels.Width, state.pixels.Height, state.pixels.Stride, frame, state.FrameWidth, state.FrameHeight);
            });
        }
        finally
        {
            _ = CVPixelBufferUnlockBaseAddress(image, MacScreenCapture.LockReadOnly);
        }
    }

    /// <summary>The stream stopped on its own, on its queue: the recording ends, saying why.</summary>
    public void OnStopped(nint error)
    {
        var allowed = MacPermissions.Read(PermissionKind.ScreenRecording) == PermissionStatus.Granted;
        var code = MacScreenCapture.Code(error);
        var reason = MacScreenCapture.EndReasonOf(code, allowed);
        End(reason, reason == RecordingEndReason.Failed ? $"{MacScreenCapture.Describe(error)} ({code})" : null);
    }

    private readonly record struct Pixels(nint Base, int Width, int Height, int Stride);

    [LibraryImport("/usr/lib/libSystem.B.dylib")]
    private static partial nint dispatch_queue_create(byte* label, nint attributes);

    [LibraryImport("/usr/lib/libSystem.B.dylib")]
    private static partial void dispatch_release(nint queue);

    [LibraryImport(Frameworks.CoreMedia)]
    private static partial byte CMSampleBufferIsValid(nint buffer);

    [LibraryImport(Frameworks.CoreMedia)]
    private static partial nint CMSampleBufferGetSampleAttachmentsArray(nint buffer, byte createIfNecessary);

    [LibraryImport(Frameworks.CoreMedia)]
    private static partial nint CMSampleBufferGetImageBuffer(nint buffer);

    [LibraryImport(Frameworks.CoreMedia)]
    private static partial CMTime CMSampleBufferGetPresentationTimeStamp(nint buffer);

    [LibraryImport(Frameworks.CoreFoundation)]
    private static partial nint CFArrayGetCount(nint array);

    [LibraryImport(Frameworks.CoreFoundation)]
    private static partial nint CFArrayGetValueAtIndex(nint array, nint index);

    [LibraryImport(Frameworks.CoreVideo)]
    private static partial int CVPixelBufferLockBaseAddress(nint buffer, ulong flags);

    [LibraryImport(Frameworks.CoreVideo)]
    private static partial int CVPixelBufferUnlockBaseAddress(nint buffer, ulong flags);

    [LibraryImport(Frameworks.CoreVideo)]
    private static partial nint CVPixelBufferGetBaseAddress(nint buffer);

    [LibraryImport(Frameworks.CoreVideo)]
    private static partial nint CVPixelBufferGetBytesPerRow(nint buffer);

    [LibraryImport(Frameworks.CoreVideo)]
    private static partial nint CVPixelBufferGetWidth(nint buffer);

    [LibraryImport(Frameworks.CoreVideo)]
    private static partial nint CVPixelBufferGetHeight(nint buffer);

    [LibraryImport(Frameworks.CoreVideo)]
    private static partial uint CVPixelBufferGetPixelFormatType(nint buffer);
}
