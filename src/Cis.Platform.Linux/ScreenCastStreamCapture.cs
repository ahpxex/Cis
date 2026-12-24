using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Cis.Graphics;
using Cis.Interop.Linux;
using Microsoft.Win32.SafeHandles;

namespace Cis.Platform.Linux;

/// <summary>
/// The pictures of a screen cast's stream (<see cref="ScreenCastStream"/>) through GStreamer: <c>pipewiresrc</c> on the
/// session's own PipeWire connection (the descriptor <c>OpenPipeWireRemote</c> gave) at the stream's node, converted to
/// RGBA into an <c>appsink</c>, each picture handed to its consumer on the pipeline's streaming thread.
/// </summary>
/// <remarks>
/// <para>
/// Starting waits (from 1.4, the plugin's source for the node to agree on a format and stream, up to 30 seconds), so
/// never on the UI thread; a pipeline that can't be started (GStreamer's PipeWire plugin missing, the node refused)
/// throws with GStreamer's reason. The stream's end is told once, on a thread of the bus watch's: the source
/// ending it (its end of stream, or an error of the source's: the node went away) as the stream's end, any other error
/// as a failure, with GStreamer's message.
/// </para>
/// <para>
/// Disposing of it stops the pictures at once (each is handed over under a lock, checking first whether the capture
/// still hands them) and stops the pipeline, which joins its streaming threads and closes the PipeWire connection
/// (<c>pipewiresrc</c> connects with a copy of the descriptor, which is let go of after). Disposed of on any thread
/// but the streaming thread.
/// </para>
/// </remarks>
internal sealed unsafe class ScreenCastStreamCapture : IDisposable
{
    /// <summary>After the stream's source (named <c>source</c>): converted to RGBA, into the sink, which keeps the latest only.</summary>
    internal const string ConvertDescription =
        "videoconvert ! appsink name=sink caps=\"video/x-raw,format=RGBA\" sync=false max-buffers=1 drop=true enable-last-sample=false";

    private readonly IScreenCastConsumer _consumer;
    private readonly Lock _gate = new();
    private SafeFileHandle? _remote;
    private nint _pipeline;
    private nint _sink;
    private nint _source;
    private GstBusWatch? _watch;
    private bool _stopped;
    private int _ended;
    // Where a picture with transparency that is shrunk is premultiplied first (on the streaming thread).
    private readonly PictureScratch _scratch = new();

    private ScreenCastStreamCapture(IScreenCastConsumer consumer, SafeFileHandle? remote)
    {
        _consumer = consumer;
        _remote = remote;
    }

    /// <summary>The source of a portal stream: <c>pipewiresrc</c> on <paramref name="remote"/> at node <paramref name="node"/>.</summary>
    /// <remarks>
    /// The node is named by its id (<c>path</c>, which GStreamer's plugin keeps for the portals' node ids; its newer
    /// <c>target-object</c> takes a node's name or serial, which the portal doesn't give).
    /// </remarks>
    public static string PipeWireSource(SafeFileHandle remote, uint node) =>
        string.Create(CultureInfo.InvariantCulture, $"{Gst.PipeWireSource} name=source fd={remote.DangerousGetHandle()} path={node} client-name=Cis");

    /// <summary>
    /// Starts the pictures of <paramref name="sourceDescription"/> (a <c>gst-launch</c> description whose first
    /// element is named <c>source</c>: <see cref="PipeWireSource"/>, or a test's) going to <paramref name="consumer"/>;
    /// <paramref name="remote"/>, the PipeWire connection it reads, is the capture's from now, let go of with it.
    /// </summary>
    /// <remarks>Not on the UI thread; pictures, and the end, may be told before it returns.</remarks>
    /// <exception cref="InvalidOperationException">GStreamer can't start it, saying why.</exception>
    public static ScreenCastStreamCapture Start(string sourceDescription, SafeFileHandle? remote, IScreenCastConsumer consumer)
    {
        var capture = new ScreenCastStreamCapture(consumer, remote);
        try
        {
            capture.Open(sourceDescription);
        }
        catch
        {
            capture.Release();
            throw;
        }
        return capture;
    }

    private void Open(string sourceDescription)
    {
        _pipeline = Gst.ParsePipeline($"{sourceDescription} ! {ConvertDescription}");
        _sink = Gst.ByName(_pipeline, "sink"u8);
        _source = Gst.ByName(_pipeline, "source"u8);
        var callbacks = new GStreamerApp.AppSinkCallbacks { NewSample = &NewSample };
        GStreamerApp.gst_app_sink_set_callbacks(_sink, &callbacks, GCHandle.ToIntPtr(GCHandle.Alloc(this)), &FreeHandle);
        if (PipeWireStart.Play(_pipeline, _source) == GStreamer.StateChangeFailure)
        {
            var why = Gst.TakeError(_pipeline) ?? "GStreamer said nothing more";
            throw new InvalidOperationException($"The screen cast's stream can't be read: {why}");
        }
        _watch = GstBusWatch.Start(_pipeline, GStreamer.MessageError | GStreamer.MessageEos, Told, "Cis screen cast");
    }

    /// <summary>Stops the pictures and the pipeline (see the remarks). Again does nothing.</summary>
    public void Dispose()
    {
        lock (_gate)
        {
            if (_stopped && _pipeline == 0) return;
        }
        Release();
    }

    private void Release()
    {
        lock (_gate) _stopped = true;
        var watch = _watch;
        _watch = null;
        watch?.Stop();
        if (_pipeline != 0) _ = GStreamer.gst_element_set_state(_pipeline, GStreamer.StateNull);
        if (_source != 0) GStreamer.gst_object_unref(_source);
        if (_sink != 0) GStreamer.gst_object_unref(_sink);
        if (_pipeline != 0) GStreamer.gst_object_unref(_pipeline);
        _source = _sink = _pipeline = 0;
        _remote?.Dispose();
        _remote = null;
    }

    // A picture came (on the streaming thread): handed to the consumer, unless the capture stopped.
    private void Hand(nint sample)
    {
        var buffer = GStreamer.gst_sample_get_buffer(sample);
        if (buffer == 0 || LinuxVideo.SizeOf(sample) is not var (width, height)) return;
        GStreamer.MapInfo map;
        if (GStreamer.gst_buffer_map(buffer, &map, GStreamer.MapRead) == 0) return;
        try
        {
            if (map.Data is null || (long)map.Size < (long)width * height * 4) return;
            var pts = GStreamer.BufferHeader(buffer)->Pts;
            // Without the stream's time (a source that gives none), when it came.
            var time = pts != GStreamer.ClockTimeNone ? (long)(pts / 100) : Stopwatch.GetElapsedTime(0).Ticks;
            var picture = new ScreenCastPicture(_scratch, (nint)map.Data, width, height, time);
            lock (_gate)
            {
                if (!_stopped) _consumer.OnPicture(picture);
            }
        }
        finally
        {
            GStreamer.gst_buffer_unmap(buffer, &map);
        }
    }

    // The bus told the stream's end or an error (on the watch's thread): told to the consumer once.
    private void Told(nint message)
    {
        if (Interlocked.Exchange(ref _ended, 1) != 0) return;
        if (GStreamer.MessageType(message) == GStreamer.MessageEos)
        {
            _consumer.OnEnded(null);
            return;
        }
        var text = Gst.ErrorText(message);
        // The source fails as its node goes away (PipeWire's "target not found"): the stream ended, as the source did.
        _consumer.OnEnded(GStreamer.MessageSource(message) == _source ? null : text);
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
                ((ScreenCastStreamCapture)GCHandle.FromIntPtr(self).Target!).Hand(sample);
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

/// <summary>What takes a screen cast stream's pictures (<see cref="ScreenCastStreamCapture"/>): an image, a recording.</summary>
internal interface IScreenCastConsumer
{
    /// <summary>A picture, on the streaming thread: valid only during the call.</summary>
    void OnPicture(in ScreenCastPicture picture);

    /// <summary>
    /// The stream ended (once, on the bus watch's thread): null when the source ended it (its node went away), else
    /// GStreamer's message of what failed.
    /// </summary>
    void OnEnded(string? failure);
}

/// <summary>
/// A picture of a screen cast's stream as the sink gave it: straight-alpha RGBA in rows of <c>width × 4</c> bytes (the
/// sink offers no video metadata, so its buffers have GStreamer's default layout), valid during the call it is handed in.
/// </summary>
/// <param name="scratch">Where it is premultiplied before it is shrunk, if it has transparency: the capture's, one picture at a time.</param>
/// <param name="pixels">The first of its bytes.</param>
/// <param name="time">When it was taken, in 100-nanosecond units: the stream's time where it gives one.</param>
internal readonly unsafe struct ScreenCastPicture(PictureScratch scratch, nint pixels, int width, int height, long time)
{
    public int Width { get; } = width;

    public int Height { get; } = height;

    public long Time { get; } = time;

    private ReadOnlySpan<byte> Pixels => new((void*)pixels, Width * Height * 4);

    /// <summary>
    /// Writes it as premultiplied RGBA into <paramref name="destination"/>, an image of <paramref name="width"/> ×
    /// <paramref name="height"/>: shrunk to fit where larger (by area averaging), its proportions kept, and centered;
    /// what it doesn't cover is cleared. Steady use allocates nothing.
    /// </summary>
    public void WriteFitted(Span<byte> destination, int width, int height)
    {
        if (destination.Length != width * height * 4) throw new ArgumentException("The destination's size does not match the dimensions.", nameof(destination));
        var (fitWidth, fitHeight) = Width <= width && Height <= height ? (Width, Height) : BitmapScaler.Fit(Width, Height, width, height);
        if (fitWidth < width || fitHeight < height) destination.Clear();
        var stride = width * 4;
        var placed = destination[(((((height - fitHeight) / 2) * width) + ((width - fitWidth) / 2)) * 4)..];
        var source = Pixels;
        var rowBytes = Width * 4;
        if (fitWidth == Width && fitHeight == Height)
        {
            for (var y = 0; y < Height; y++)
            {
                var row = placed.Slice(y * stride, rowBytes);
                source.Slice(y * rowBytes, rowBytes).CopyTo(row);
                if (!LinuxVideo.IsOpaque(row)) LinuxVideo.Premultiply(row);
            }
            return;
        }
        // Averaged premultiplied, as transparent pixels' colors count for nothing: a picture with transparency is
        // premultiplied into a copy first. Screens are nearly always opaque, and averaged as they are.
        if (!LinuxVideo.IsOpaque(source))
        {
            var copy = scratch.Get(source.Length);
            LinuxVideo.Copy(source, rowBytes, copy, Width, Height);
            source = copy;
        }
        BitmapScaler.Downscale(source, Width, Height, rowBytes, placed, fitWidth, fitHeight, stride);
    }
}

/// <summary>A buffer pictures are premultiplied into before they are shrunk, kept for the next: one picture at a time.</summary>
internal sealed class PictureScratch
{
    private byte[]? _buffer;

    /// <summary>Its first <paramref name="length"/> bytes, grown to hold them where it is smaller.</summary>
    public Span<byte> Get(int length)
    {
        if (_buffer is null || _buffer.Length < length) _buffer = new byte[length];
        return _buffer.AsSpan(0, length);
    }
}
