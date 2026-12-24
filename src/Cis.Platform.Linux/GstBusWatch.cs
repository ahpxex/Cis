using Cis.Interop.Linux;

namespace Cis.Platform.Linux;

/// <summary>
/// Watches a GStreamer pipeline's bus on a thread of its own: pops the messages of the types asked for, waiting without
/// a limit, and hands each to a handler on that thread, until stopped.
/// </summary>
/// <remarks>
/// <para>
/// The handler runs on the watch's thread with the message valid only during the call: it reads what it needs and
/// posts the rest to the UI thread, never waiting on it. An exception thrown in it is the platform's failure (it never
/// crosses into GStreamer).
/// </para>
/// <para>
/// Stopping posts a message of the watch's own after what is queued, so the messages before it are still handed over,
/// and waits for the thread to end, which lets go of the bus. Stop it before the pipeline goes to its null state: the
/// pipeline then sets its bus flushing, which drops what is posted to it, the stop message too, and a wait on it would
/// never end.
/// </para>
/// </remarks>
internal sealed unsafe class GstBusWatch
{
    private readonly nint _bus;
    private readonly uint _types;
    private readonly uint _requested;
    private readonly Action<nint> _handle;
    private readonly Lock _gate = new();
    private Thread? _thread;
    private bool _stopped;
    // The thread ended and let go of the bus: nothing is posted to it any more.
    private bool _ended;

    private GstBusWatch(nint bus, uint types, Action<nint> handle)
    {
        _bus = bus;
        _requested = types;
        _types = types | GStreamer.MessageApplication;
        _handle = handle;
    }

    private static ReadOnlySpan<byte> StopName => "cis-bus-watch-stop"u8;

    /// <summary>Starts watching <paramref name="pipeline"/>'s bus for messages of <paramref name="types"/> (<c>GstMessageType</c> bits).</summary>
    public static GstBusWatch Start(nint pipeline, uint types, Action<nint> handle, string name) =>
        StartOn(GStreamer.gst_element_get_bus(pipeline), types, handle, name);

    /// <summary>Starts watching <paramref name="bus"/>, taking over the caller's reference to it.</summary>
    public static GstBusWatch StartOn(nint bus, uint types, Action<nint> handle, string name)
    {
        var watch = new GstBusWatch(bus, types, handle);
        watch._thread = new Thread(watch.Run) { IsBackground = true, Name = name };
        watch._thread.Start();
        return watch;
    }

    /// <summary>
    /// Ends the watch once the messages queued before now are handled, waiting for that. Any thread but the watch's;
    /// again does nothing.
    /// </summary>
    public void Stop()
    {
        lock (_gate)
        {
            if (_stopped) return;
            _stopped = true;
            if (!_ended) Post();
        }
        _thread!.Join();
    }

    // Under the gate, while the thread holds the bus.
    private void Post()
    {
        nint structure;
        fixed (byte* name = StopName)
        {
            structure = GStreamer.gst_structure_new_empty(name);
        }
        _ = GStreamer.gst_bus_post(_bus, GStreamer.gst_message_new_application(0, structure));
    }

    private void Run()
    {
        try
        {
            while (true)
            {
                var message = GStreamer.gst_bus_timed_pop_filtered(_bus, GStreamer.ClockTimeNone, _types);
                // Without a limit, nothing comes only where the bus can't be waited on.
                if (message == 0) return;
                try
                {
                    if (IsStop(message)) return;
                    // Another application message, where the caller didn't ask for them.
                    if ((GStreamer.MessageType(message) & _requested) != 0) _handle(message);
                }
                finally
                {
                    GStreamer.gst_mini_object_unref(message);
                }
            }
        }
        catch (Exception e)
        {
            LinuxPlatform.ReportFailure(e);
        }
        finally
        {
            lock (_gate)
            {
                _ended = true;
                GStreamer.gst_object_unref(_bus);
            }
        }
    }

    private static bool IsStop(nint message)
    {
        if (GStreamer.MessageType(message) != GStreamer.MessageApplication || GStreamer.MessageSource(message) != 0) return false;
        var structure = GStreamer.gst_message_get_structure(message);
        fixed (byte* name = StopName)
        {
            return structure != 0 && GStreamer.gst_structure_has_name(structure, name) != 0;
        }
    }
}
