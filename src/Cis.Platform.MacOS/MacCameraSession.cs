using System.Runtime.InteropServices;
using Cis.Graphics;
using Cis.Interop.ObjC;

namespace Cis.Platform.MacOS;

/// <summary>
/// A camera showing in a <see cref="VideoSurface"/> (<see cref="ICameraSession"/>): an <c>AVCaptureSession</c> with the
/// camera's <c>AVCaptureDeviceInput</c> and an <c>AVCaptureVideoDataOutput</c> giving 32BGRA pixel buffers to a delegate
/// on a serial queue of its own, which copies each into the surface.
/// </summary>
/// <remarks>
/// <para>
/// The session is configured on the UI thread, where a camera that can't be opened throws; it starts and stops on its
/// queue (<c>startRunning</c> and <c>stopRunning</c> block until the camera has), so the UI thread never waits for the
/// camera. Its runtime errors and the camera's disconnection come through the notification center on the main queue.
/// </para>
/// <para>
/// Disposing it stops the writes at once (the delegate checks under a lock whether the session still writes), clears
/// the output's delegate, and then, on the queue after whatever the output queued before, stops the session and lets
/// the delegate go: no picture is written into the surface once <see cref="Dispose"/> returns, and no callback finds
/// the delegate's peer freed under it.
/// </para>
/// </remarks>
internal sealed unsafe partial class MacCameraSession : ICameraSession
{
    private const string LibSystem = "/usr/lib/libSystem.B.dylib";

    private static readonly Lazy<ObjCClass> s_delegateClass = new(RegisterDelegate);

    private readonly MacPlatform _platform;
    private readonly Sink _sink;
    private nint _device;
    private nint _session;
    private nint _output;
    private nint _queue;
    private nint _delegate;
    private nint _errorObserver;
    private nint _disconnectObserver;
    private bool _stopped;

    private MacCameraSession(MacPlatform platform, VideoSurface target, CameraDevice camera)
    {
        _platform = platform;
        Camera = camera;
        Target = target;
        _sink = new Sink(target);
    }

    /// <inheritdoc/>
    public CameraDevice Camera { get; }

    /// <inheritdoc/>
    public VideoSurface Target { get; }

    /// <inheritdoc/>
    public bool IsRunning => !_stopped;

    /// <inheritdoc/>
    public string? Error { get; private set; }

    /// <inheritdoc/>
    public event Action? Stopped;

    /// <summary>
    /// The cameras connected now, built in first: an <c>AVCaptureDeviceDiscoverySession</c> for the built-in wide-angle
    /// cameras and the external ones (<c>AVCaptureDeviceTypeExternal</c> from macOS 14, before it
    /// <c>AVCaptureDeviceTypeExternalUnknown</c>). An iPhone used as a camera reads as built in, as the system reports it
    /// to an app that doesn't opt into Continuity Camera's own type. Asks nothing; on any thread.
    /// </summary>
    internal static IReadOnlyList<CameraDevice> Discover()
    {
        using var pool = AutoreleasePool.Push();
        var avFoundation = Frameworks.AVFoundationHandle;
        var builtIn = Frameworks.ReadPointerConstant(avFoundation, "AVCaptureDeviceTypeBuiltInWideAngleCamera");
        var external = NativeLibrary.TryGetExport(avFoundation, "AVCaptureDeviceTypeExternal", out var address)
            ? *(nint*)address
            : Frameworks.ReadPointerConstant(avFoundation, "AVCaptureDeviceTypeExternalUnknown");
        var types = stackalloc nint[] { builtIn, external };
        var typeArray = Msg.Send(ObjCRuntime.GetClass("NSArray"), Sel.Get("arrayWithObjects:count:"), types, 2);
        var discovery = Msg.Send(ObjCRuntime.GetClass("AVCaptureDeviceDiscoverySession"),
            Sel.Get("discoverySessionWithDeviceTypes:mediaType:position:"), typeArray,
            Frameworks.ReadPointerConstant(avFoundation, "AVMediaTypeVideo"), 0);
        if (discovery == 0) return [];
        var devices = Msg.Send(discovery, Sel.Get("devices"));
        var count = (int)Msg.Send(devices, Sel.Get("count"));
        var cameras = new List<CameraDevice>(count);
        for (var i = 0; i < count; i++)
        {
            var device = Msg.Send(devices, Sel.Get("objectAtIndex:"), i);
            var id = NSString.ToManaged(Msg.Send(device, Sel.Get("uniqueID")));
            var name = NSString.ToManaged(Msg.Send(device, Sel.Get("localizedName")));
            var type = Msg.Send(device, Sel.Get("deviceType"));
            cameras.Add(new CameraDevice(id, name, IsExternal: type == 0 || CoreFoundation.CFEqual(type, builtIn) == 0));
        }
        return BuiltInFirst(cameras);
    }

    /// <summary>The cameras in the order the system gave them, but the built-in ones first.</summary>
    internal static IReadOnlyList<CameraDevice> BuiltInFirst(IEnumerable<CameraDevice> cameras) =>
        [.. cameras.Where(camera => !camera.IsExternal), .. cameras.Where(camera => camera.IsExternal)];

    /// <summary>
    /// Opens <paramref name="camera"/> and starts it showing in <paramref name="target"/>. The app's permission is
    /// checked before (<see cref="MacMedia.StartCamera"/>): nothing here asks the user.
    /// </summary>
    /// <exception cref="InvalidOperationException">The camera isn't connected, or can't be opened (another app holds it).</exception>
    internal static MacCameraSession Start(MacPlatform platform, VideoSurface target, CameraDevice camera)
    {
        var session = new MacCameraSession(platform, target, camera);
        try
        {
            session.Open();
        }
        catch
        {
            session.Release();
            throw;
        }
        return session;
    }

    private void Open()
    {
        using var pool = AutoreleasePool.Push();
        var avFoundation = Frameworks.AVFoundationHandle;
        var device = Msg.Send(ObjCRuntime.GetClass("AVCaptureDevice"), Sel.Get("deviceWithUniqueID:"), NSString.Create(Camera.Id));
        if (device == 0) throw new InvalidOperationException($"The camera “{Camera.Name}” isn't connected.");
        _device = ObjCRuntime.objc_retain(device);
        nint error = 0;
        var input = Msg.Send(ObjCRuntime.GetClass("AVCaptureDeviceInput"), Sel.Get("deviceInputWithDevice:error:"), device, &error);
        if (input == 0) throw new InvalidOperationException(MacMedia.Describe(error, $"The camera “{Camera.Name}” can't be opened."));

        _session = Msg.Send(Msg.Send(ObjCRuntime.GetClass("AVCaptureSession"), Sel.Get("alloc")), Sel.Get("init"));
        if (_session == 0) throw new InvalidOperationException("AVFoundation couldn't make a capture session.");
        Msg.SendVoid(_session, Sel.Get("beginConfiguration"));
        if (!Msg.SendBool(_session, Sel.Get("canAddInput:"), input))
            throw new InvalidOperationException($"The camera “{Camera.Name}” can't be added to a capture session.");
        Msg.SendVoid(_session, Sel.Get("addInput:"), input);

        _output = Msg.Send(Msg.Send(ObjCRuntime.GetClass("AVCaptureVideoDataOutput"), Sel.Get("alloc")), Sel.Get("init"));
        var key = CoreMedia.CoreVideoConstant("kCVPixelBufferPixelFormatTypeKey");
        var format = Msg.Send(ObjCRuntime.GetClass("NSNumber"), Sel.Get("numberWithUnsignedInt:"), (nint)CoreMedia.PixelFormat32Bgra);
        Msg.SendVoid(_output, Sel.Get("setVideoSettings:"),
            Msg.Send(ObjCRuntime.GetClass("NSDictionary"), Sel.Get("dictionaryWithObject:forKey:"), format, key));
        // A picture the surface can't take in time is dropped rather than queued: the newest wins anyway.
        Msg.SendVoid(_output, Sel.Get("setAlwaysDiscardsLateVideoFrames:"), true);
        _queue = dispatch_queue_create("io.github.ahpxex.cis.camera", 0);
        _delegate = s_delegateClass.Value.CreateInstance(_sink);
        Msg.SendVoid(_output, Sel.Get("setSampleBufferDelegate:queue:"), _delegate, _queue);
        if (!Msg.SendBool(_session, Sel.Get("canAddOutput:"), _output))
            throw new InvalidOperationException($"The camera “{Camera.Name}” can't give pictures in the format Cis draws.");
        Msg.SendVoid(_session, Sel.Get("addOutput:"), _output);
        Msg.SendVoid(_session, Sel.Get("commitConfiguration"));

        _errorObserver = Observe(avFoundation, "AVCaptureSessionRuntimeErrorNotification", _session);
        _disconnectObserver = Observe(avFoundation, "AVCaptureDeviceWasDisconnectedNotification", _device);
        // Started on its queue: startRunning blocks until the camera runs. The queue's block holds the session.
        dispatch_async_f(_queue, ObjCRuntime.objc_retain(_session), &StartRunning);
    }

    /// <summary>Stops the camera; the surface keeps the last picture it wrote.</summary>
    public void Dispose()
    {
        if (_stopped) return;
        _platform.Dispatcher.VerifyAccess();
        Release();
    }

    // Stops the writes, then the session and lets everything go; what the queue holds goes on it, in order.
    private void Release()
    {
        _stopped = true;
        lock (_sink.Gate) _sink.Stopped = true;
        using var pool = AutoreleasePool.Push();
        StopObserving(ref _errorObserver);
        StopObserving(ref _disconnectObserver);
        if (_output != 0)
        {
            Msg.SendVoid(_output, Sel.Get("setSampleBufferDelegate:queue:"), 0, 0);
            ObjCRuntime.objc_release(_output);
            _output = 0;
        }
        if (_queue != 0)
        {
            // After the pictures the output queued before (they find the sink stopped), and after starting.
            if (_session != 0) dispatch_async_f(_queue, _session, &StopRunning);
            if (_delegate != 0) dispatch_async_f(_queue, _delegate, &ReleaseDelegateOnQueue);
            dispatch_release(_queue);
        }
        else
        {
            if (_session != 0) ObjCRuntime.objc_release(_session);
            if (_delegate != 0) ReleaseDelegate(_delegate);
        }
        _session = _delegate = _queue = 0;
        if (_device != 0) ObjCRuntime.objc_release(_device);
        _device = 0;
    }

    // Observes the notification named by the AVFoundation constant for the object, on the main queue.
    private nint Observe(nint avFoundation, string name, nint obj)
    {
        var center = Msg.Send(ObjCRuntime.GetClass("NSNotificationCenter"), Sel.Get("defaultCenter"));
        var queue = Msg.Send(ObjCRuntime.GetClass("NSOperationQueue"), Sel.Get("mainQueue"));
        var block = EscapingBlock.Create((nint)(delegate* unmanaged<nint, nint, void>)&Notified, new SessionNotification(this, name));
        try
        {
            var token = Msg.Send(center, Sel.Get("addObserverForName:object:queue:usingBlock:"),
                Frameworks.ReadPointerConstant(avFoundation, name), obj, queue, block);
            return ObjCRuntime.objc_retain(token);
        }
        finally
        {
            EscapingBlock.Release(block);
        }
    }

    private static void StopObserving(ref nint observer)
    {
        if (observer == 0) return;
        var center = Msg.Send(ObjCRuntime.GetClass("NSNotificationCenter"), Sel.Get("defaultCenter"));
        Msg.SendVoid(center, Sel.Get("removeObserver:"), observer);
        ObjCRuntime.objc_release(observer);
        observer = 0;
    }

    // The session failed or the camera went away, on the main queue: it stops, and the app is told in posted work.
    private void StoppedBySystem(string name, nint notification)
    {
        if (_stopped) return;
        if (name == "AVCaptureSessionRuntimeErrorNotification")
        {
            var info = Msg.Send(notification, Sel.Get("userInfo"));
            var error = info == 0 ? 0 : Msg.Send(info, Sel.Get("objectForKey:"),
                Frameworks.ReadPointerConstant(Frameworks.AVFoundationHandle, "AVCaptureSessionErrorKey"));
            Error = MacMedia.Describe(error, $"The camera “{Camera.Name}” stopped.");
        }
        else
        {
            Error = $"The camera “{Camera.Name}” was disconnected.";
        }
        Release();
        _platform.Dispatcher.Post(() => Stopped?.Invoke());
    }

    private sealed record SessionNotification(MacCameraSession Session, string Name);

    /// <summary>What the capture queue writes into, and whether the session still writes; read under <see cref="Gate"/>.</summary>
    private sealed class Sink(VideoSurface target)
    {
        public Lock Gate { get; } = new();

        public VideoSurface Target { get; } = target;

        public bool Stopped { get; set; }
    }

    // ---- native entry points ------------------------------------------------------------------------------------

    /// <summary>The delegate's class, registered the first time it is needed; for tests, which register it without a device.</summary>
    internal static ObjCClass DelegateClass => s_delegateClass.Value;

    private static ObjCClass RegisterDelegate()
    {
        _ = Frameworks.AVFoundationHandle;
        return new ObjCClassBuilder("CisCameraOutputDelegate", "NSObject")
            .AddProtocol("AVCaptureVideoDataOutputSampleBufferDelegate")
            .AddMethod("captureOutput:didOutputSampleBuffer:fromConnection:",
                (nint)(delegate* unmanaged<nint, nint, nint, nint, nint, void>)&DidOutputSampleBuffer, "v@:@@@")
            .Register();
    }

    // A picture from the camera, on the session's queue.
    [UnmanagedCallersOnly]
    private static void DidOutputSampleBuffer(nint self, nint cmd, nint output, nint sampleBuffer, nint connection)
    {
        try
        {
            if (s_delegateClass.Value.GetPeer<Sink>(self) is not { } sink) return;
            var pixels = CoreMedia.CMSampleBufferGetImageBuffer(sampleBuffer);
            if (pixels == 0) return;
            var time = CoreMedia.CMSampleBufferGetPresentationTimeStamp(sampleBuffer).ToTimeSpan() ?? TimeSpan.Zero;
            lock (sink.Gate)
            {
                if (!sink.Stopped) MacVideo.Write(sink.Target, pixels, time);
            }
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
    }

    [UnmanagedCallersOnly]
    private static void Notified(nint block, nint notification)
    {
        try
        {
            var told = (SessionNotification)EscapingBlock.GetTarget(block);
            if (told.Session._platform.Failed) return;
            told.Session.StoppedBySystem(told.Name, notification);
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
    }

    // On the session's queue: starts the session the context holds a reference to, and gives that reference up.
    [UnmanagedCallersOnly]
    private static void StartRunning(nint session)
    {
        try
        {
            using var pool = AutoreleasePool.Push();
            Msg.SendVoid(session, Sel.Get("startRunning"));
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
        finally
        {
            ObjCRuntime.objc_release(session);
        }
    }

    // On the session's queue: stops the session, whose last reference the context is, and lets it go.
    [UnmanagedCallersOnly]
    private static void StopRunning(nint session)
    {
        try
        {
            using var pool = AutoreleasePool.Push();
            Msg.SendVoid(session, Sel.Get("stopRunning"));
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
        finally
        {
            ObjCRuntime.objc_release(session);
        }
    }

    // On the session's queue, after every picture the output queued for the delegate: frees its peer and lets it go.
    [UnmanagedCallersOnly]
    private static void ReleaseDelegateOnQueue(nint @delegate)
    {
        try
        {
            ReleaseDelegate(@delegate);
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
    }

    private static void ReleaseDelegate(nint @delegate)
    {
        s_delegateClass.Value.ClearPeer(@delegate);
        ObjCRuntime.objc_release(@delegate);
    }

    [LibraryImport(LibSystem, StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint dispatch_queue_create(string label, nint attributes);

    [LibraryImport(LibSystem)]
    private static partial void dispatch_async_f(nint queue, nint context, delegate* unmanaged<nint, void> work);

    [LibraryImport(LibSystem)]
    private static partial void dispatch_release(nint obj);
}
