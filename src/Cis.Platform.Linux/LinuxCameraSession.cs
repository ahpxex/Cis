using System.Runtime.InteropServices;
using Cis.Graphics;
using Cis.Interop.Linux;
using Cis.Threading;

namespace Cis.Platform.Linux;

/// <summary>
/// A camera showing in a <see cref="VideoSurface"/> (<see cref="ICameraSession"/>): a GStreamer pipeline from the
/// camera's source (the element its device provider makes: <c>pipewiresrc</c> for PipeWire's camera, <c>v4l2src</c>
/// for a Video4Linux device) through <c>decodebin</c> (a camera giving JPEG pictures) and a conversion to BGRA, into an
/// <c>appsink</c> that hands each picture over on the pipeline's streaming thread, where it is copied into the surface.
/// </summary>
/// <remarks>
/// <para>
/// The pipeline is started on the UI thread, where a camera that can't be opened throws with GStreamer's reason. An
/// error, or the stream's end (the camera unplugged, or taken by another app), stops the session: the pipeline is let
/// go of and the app told, in posted work.
/// </para>
/// <para>
/// Disposing it stops the writes at once (each picture is written under a lock, checking first whether the session
/// still writes) and stops the pipeline, which joins its streaming threads: no picture is written into the surface once
/// <see cref="Dispose"/> returns.
/// </para>
/// </remarks>
internal sealed unsafe class LinuxCameraSession : ICameraSession
{
    /// <summary>
    /// After the camera's source: decoded where it gives encoded pictures (<c>decode</c>), converted to BGRA with square
    /// pixels, into the sink.
    /// </summary>
    internal const string ConvertDescription =
        "decodebin name=decode ! videoconvert ! videoscale ! " +
        "appsink name=sink caps=\"video/x-raw,format=BGRA,pixel-aspect-ratio=1/1\" sync=false max-buffers=1 drop=true enable-last-sample=false";

    private readonly Dispatcher _dispatcher;
    private readonly Lock _gate = new();
    private nint _pipeline;
    private nint _sink;
    private GstBusWatch? _watch;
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
    /// Opens <paramref name="camera"/> and starts it showing in <paramref name="target"/>; its source is the camera's
    /// unless <paramref name="source"/> gives another (a test's description of a file's, as a machine without a camera
    /// can't check the session otherwise). The app's permission is checked before (<see cref="LinuxMedia.StartCamera"/>).
    /// </summary>
    /// <exception cref="InvalidOperationException">The camera isn't connected, or can't be opened (another app holds it).</exception>
    internal static LinuxCameraSession Start(Dispatcher dispatcher, VideoSurface target, CameraDevice camera, Func<CameraDevice, string>? source)
    {
        var session = new LinuxCameraSession(dispatcher, target, camera);
        try
        {
            session.Open(source);
        }
        catch
        {
            session.Release();
            throw;
        }
        return session;
    }

    private void Open(Func<CameraDevice, string>? describeSource)
    {
        // One description, so that the parser links decodebin's output as it comes.
        if (describeSource is not null)
        {
            _pipeline = Gst.ParsePipeline($"{describeSource(Camera)} ! {ConvertDescription}");
        }
        else
        {
            var source = LinuxCameras.CreateSource(Camera);
            if (source == 0) throw new InvalidOperationException($"The camera \"{Camera.Name}\" isn't connected.");
            try
            {
                _pipeline = Gst.ParsePipeline(ConvertDescription);
                _ = GStreamer.gst_bin_add(_pipeline, source);
                var decode = Gst.ByName(_pipeline, "decode"u8);
                try
                {
                    if (GStreamer.gst_element_link(source, decode) == 0) throw new InvalidOperationException($"The camera \"{Camera.Name}\" gives nothing that can be shown.");
                }
                finally
                {
                    GStreamer.gst_object_unref(decode);
                }
            }
            finally
            {
                GStreamer.gst_object_unref(source);
            }
        }
        _sink = Gst.ByName(_pipeline, "sink"u8);
        var callbacks = new GStreamerApp.AppSinkCallbacks { NewSample = &NewSample };
        GStreamerApp.gst_app_sink_set_callbacks(_sink, &callbacks, GCHandle.ToIntPtr(GCHandle.Alloc(this)), &FreeHandle);
        if (GStreamer.gst_element_set_state(_pipeline, GStreamer.StatePlaying) == GStreamer.StateChangeFailure)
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
        Release();
    }

    // Stops the writes and the pipeline, which closes the camera.
    private void Release()
    {
        lock (_gate) _stopped = true;
        var watch = _watch;
        _watch = null;
        watch?.Stop();
        if (_pipeline != 0) _ = GStreamer.gst_element_set_state(_pipeline, GStreamer.StateNull);
        if (_sink != 0) GStreamer.gst_object_unref(_sink);
        if (_pipeline != 0) GStreamer.gst_object_unref(_pipeline);
        _sink = _pipeline = 0;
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
            : "The camera stopped: it was unplugged, or another app took it.";
        _dispatcher.Post(() => StoppedOnItsOwn(failure));
    }

    private void StoppedOnItsOwn(string failure)
    {
        if (_disposed) return;
        lock (_gate)
        {
            if (_stopped) return;
            _stopped = true;
        }
        Error = failure;
        Release();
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
}
