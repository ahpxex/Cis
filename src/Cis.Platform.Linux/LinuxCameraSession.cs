using System.Runtime.InteropServices;
using Cis.Graphics;
using Cis.Interop.Linux;
using Cis.Threading;
using Microsoft.Win32.SafeHandles;

namespace Cis.Platform.Linux;

/// <summary>
/// A camera showing in a <see cref="VideoSurface"/> (<see cref="ICameraSession"/>): a GStreamer pipeline from the
/// camera's source (the element its device provider makes: <c>pipewiresrc</c> for PipeWire's camera, <c>v4l2src</c>
/// for a Video4Linux device), asked for pictures (<see cref="PictureCaps"/>), through <c>decodebin</c> (a camera giving
/// JPEG pictures) and a conversion to BGRA, into an <c>appsink</c> that hands each picture over on the pipeline's streaming thread, where it is copied into the surface.
/// </summary>
/// <remarks>
/// <para>
/// The pipeline is opened and closed on a thread the sessions share (<see cref="s_pipelines"/>), never on the UI thread:
/// a camera's source goes to a daemon or the kernel, which may keep it waiting for as long as it likes (PipeWire's
/// source waits 30 seconds for a format it isn't given), and stopping one joins its streaming threads. One at a time in
/// the order asked for, a camera is closed before the session started after it opens it again.
/// </para>
/// <para>
/// So a session runs from the moment it is started, and its pictures come once the camera gives them. A camera that
/// can't be opened (another app holds it, it isn't connected), an error, or the stream's end (the camera unplugged)
/// stops the session: the app is told, with GStreamer's reason, in posted work. That a camera of PipeWire's went, or
/// PipeWire itself, its nodes tell (<see cref="LinuxCameras.CreateSource"/>), as <c>pipewiresrc</c> may say nothing of it.
/// </para>
/// <para>
/// Disposing it stops the writes at once: each picture is written under a lock, checking first whether the session
/// still writes, so none is written into the surface once <see cref="Dispose"/> returns. The camera closes right after.
/// </para>
/// </remarks>
internal sealed unsafe class LinuxCameraSession : ICameraSession
{
    /// <summary>
    /// What a camera is asked for: its pictures as they are, else encoded. A source is negotiated with before
    /// <c>decodebin</c> says what it takes, which is anything: PipeWire's then offers a camera none of its formats, and
    /// waits in vain for one to be chosen.
    /// </summary>
    internal const string PictureCaps = "video/x-raw; image/jpeg; video/x-h264; video/x-h265";

    /// <summary>
    /// After the camera's source: decoded where it gives encoded pictures, converted to BGRA with square
    /// pixels, into the sink.
    /// </summary>
    internal const string ConvertDescription =
        "decodebin ! videoconvert ! videoscale ! " +
        "appsink name=sink caps=\"video/x-raw,format=BGRA,pixel-aspect-ratio=1/1\" sync=false max-buffers=1 drop=true enable-last-sample=false";

    private const string WentAway = "The camera stopped: it was unplugged, or another app took it.";

    // Where pipelines are opened and closed, for as long as the app runs: made with the first camera.
    private static readonly Lazy<ExclusiveWorker<CameraPipelines>> s_pipelines = new(() => new ExclusiveWorker<CameraPipelines>(new CameraPipelines()));

    private readonly Dispatcher _dispatcher;
    private readonly Lock _gate = new();
    // The pipeline's, used only on the pipelines' thread.
    private nint _pipeline;
    private nint _source;
    private nint _sink;
    private GstBusWatch? _watch;
    // Where a sandboxed app's camera is read (null for one the device monitor lists). Open for as long as the pipeline
    // is: GStreamer's PipeWire plugin knows its connection by the descriptor's number, which another would be given.
    private SafeFileHandle? _connection;
    // What tells that the camera went.
    private IDisposable? _following;
    // Under the gate.
    private bool _stopped;
    private bool _disposed;

    private LinuxCameraSession(Dispatcher dispatcher, VideoSurface target, CameraDevice camera)
    {
        _dispatcher = dispatcher;
        Camera = camera;
        Target = target;
    }

    /// <inheritdoc/>
    public CameraDevice Camera { get; }

    /// <inheritdoc/>
    public VideoSurface Target { get; }

    /// <inheritdoc/>
    public bool IsRunning
    {
        get
        {
            lock (_gate) return !_stopped;
        }
    }

    /// <inheritdoc/>
    public string? Error { get; private set; }

    /// <inheritdoc/>
    public event Action? Stopped;

    /// <summary>
    /// Starts showing <paramref name="camera"/> in <paramref name="target"/>; its source is the camera's unless
    /// <paramref name="source"/> gives another (a test's description of a file's, as a machine without a camera can't
    /// check the session otherwise); a sandboxed app's camera is read on a connection of <paramref name="portal"/>'s. The app's permission is checked before (<see cref="LinuxMedia.StartCamera"/>).
    /// </summary>
    internal static LinuxCameraSession Start(Dispatcher dispatcher, VideoSurface target, CameraDevice camera, PortalCameras? portal, Func<CameraDevice, string>? source)
    {
        var session = new LinuxCameraSession(dispatcher, target, camera);
        dispatcher.Observe(s_pipelines.Value.Run(_ => session.OpenOrTell(portal, source)));
        return session;
    }

    // On the pipelines' thread: opens the camera, or tells the app why it can't be.
    private void OpenOrTell(PortalCameras? portal, Func<CameraDevice, string>? source)
    {
        // Stopped before its turn came: the camera never turns on.
        if (!IsRunning) return;
        try
        {
            Open(portal, source);
        }
        catch (InvalidOperationException e)
        {
            Close();
            _dispatcher.Post(() => StoppedOnItsOwn(e.Message));
        }
    }

    private void Open(PortalCameras? portal, Func<CameraDevice, string>? describeSource)
    {
        // One description, so that the parser links decodebin's output as it comes.
        if (describeSource is not null)
        {
            _pipeline = Gst.ParsePipeline($"{describeSource(Camera)} ! {ConvertDescription}");
        }
        else
        {
            _source = LinuxCameras.CreateSource(Camera, portal, Gone, out _connection, out _following, out var why);
            if (_source == 0) throw new InvalidOperationException($"The camera \"{Camera.Name}\" isn't connected{(why is null ? "" : $" ({why})")}.");
            _pipeline = Gst.ParsePipeline($"capsfilter name=pictures caps=\"{PictureCaps}\" ! {ConvertDescription}");
            _ = GStreamer.gst_bin_add(_pipeline, _source);
            var pictures = Gst.ByName(_pipeline, "pictures"u8);
            try
            {
                if (GStreamer.gst_element_link(_source, pictures) == 0) throw new InvalidOperationException($"The camera \"{Camera.Name}\" gives nothing that can be shown.");
            }
            finally
            {
                GStreamer.gst_object_unref(pictures);
            }
        }
        _sink = Gst.ByName(_pipeline, "sink"u8);
        var callbacks = new GStreamerApp.AppSinkCallbacks { NewSample = &NewSample };
        GStreamerApp.gst_app_sink_set_callbacks(_sink, &callbacks, GCHandle.ToIntPtr(GCHandle.Alloc(this)), &FreeHandle);
        var started = _source == 0 ? GStreamer.gst_element_set_state(_pipeline, GStreamer.StatePlaying) : PipeWireStart.Play(_pipeline, _source);
        if (started == GStreamer.StateChangeFailure)
        {
            var why = Gst.TakeError(_pipeline) ?? "GStreamer said nothing more";
            throw new InvalidOperationException($"The camera \"{Camera.Name}\" can't be opened: it isn't connected, or another app holds it ({why}).");
        }
        _watch = GstBusWatch.Start(_pipeline, GStreamer.MessageError | GStreamer.MessageEos, Told, "Cis camera");
    }

    public void Dispose()
    {
        if (_disposed) return;
        _dispatcher.VerifyAccess();
        _disposed = true;
        Stop();
    }

    // Stops the writes now, and closes the camera on the pipelines' thread.
    private void Stop()
    {
        lock (_gate) _stopped = true;
        _dispatcher.Observe(s_pipelines.Value.Run(_ => Close()));
    }

    // On the pipelines' thread; again does nothing.
    private void Close()
    {
        var watch = _watch;
        _watch = null;
        watch?.Stop();
        if (_pipeline != 0) _ = GStreamer.gst_element_set_state(_pipeline, GStreamer.StateNull);
        if (_source != 0) GStreamer.gst_object_unref(_source);
        if (_sink != 0) GStreamer.gst_object_unref(_sink);
        if (_pipeline != 0) GStreamer.gst_object_unref(_pipeline);
        _source = _sink = _pipeline = 0;
        _following?.Dispose();
        _following = null;
        _connection?.Dispose();
        _connection = null;
    }

    // A picture came (on the streaming thread): copied into the surface, unless the session stopped.
    private void Write(nint sample)
    {
        lock (_gate)
        {
            if (!_stopped) _ = LinuxVideo.Write(Target, sample);
        }
    }

    // The pipeline's bus told an error or the stream's end (on the watch's thread): the session stops, told in posted work.
    private void Told(nint message)
    {
        var failure = GStreamer.MessageType(message) == GStreamer.MessageError
            ? $"The camera stopped: {Gst.ErrorText(message)}"
            : WentAway;
        _dispatcher.Post(() => StoppedOnItsOwn(failure));
    }

    // On any thread.
    private void Gone() => _dispatcher.Post(() => StoppedOnItsOwn(WentAway));

    private void StoppedOnItsOwn(string failure)
    {
        if (_disposed) return;
        if (!IsRunning) return;
        Error = failure;
        Stop();
        Stopped?.Invoke();
    }

    [UnmanagedCallersOnly]
    private static int NewSample(nint sink, nint self)
    {
        try
        {
            var sample = GStreamerApp.gst_app_sink_pull_sample(sink);
            if (sample == 0) return GStreamer.FlowFlushing;
            try
            {
                ((LinuxCameraSession)GCHandle.FromIntPtr(self).Target!).Write(sample);
            }
            finally
            {
                GStreamer.gst_mini_object_unref(sample);
            }
            return GStreamer.FlowOk;
        }
        catch (Exception e)
        {
            LinuxPlatform.ReportFailure(e);
            return GStreamer.FlowError;
        }
    }

    // The sink lets go of the callbacks' data as it is finalized.
    [UnmanagedCallersOnly]
    private static void FreeHandle(nint self)
    {
        try
        {
            GCHandle.FromIntPtr(self).Free();
        }
        catch (Exception e)
        {
            LinuxPlatform.ReportFailure(e);
        }
    }

    /// <summary>What the sessions' shared thread owns: nothing of its own, as each session's pipeline is the session's.</summary>
    private sealed class CameraPipelines : IDisposable
    {
        public void Dispose()
        {
        }
    }
}
