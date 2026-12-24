using Cis.Interop.Linux;

namespace Cis.Platform.Linux;

/// <summary>
/// The devices GStreamer's device providers list, and being told as they come and go. Every use of a device monitor in
/// the process is here, for the providers are the process's and each tells one monitor only: the last made with it, and
/// none once that one is freed. So while anyone watches, one monitor of every class that Cis reads serves the watching
/// and all the listing, and others are made only while nobody does.
/// </summary>
internal static unsafe class GstDevices
{
    private static readonly string[] s_classes = ["Audio/Sink", "Audio/Source", "Video/Source"];
    private static readonly Lock s_gate = new();
    private static readonly List<Watching> s_watching = [];
    private static nint s_monitor;
    private static GstBusWatch? s_watch;

    /// <summary>
    /// Calls <paramref name="visit"/> with each device (a <c>GstDevice</c> that is the caller's only during the call) of
    /// <paramref name="classes"/>, one of <see cref="s_classes"/>, until it says it is done. Asks the user nothing; any thread.
    /// </summary>
    public static void Visit(string classes, Func<nint, bool> visit)
    {
        GLib.List* devices = null;
        try
        {
            fixed (byte* wanted = GLib.Utf8Z(classes))
            {
                lock (s_gate)
                {
                    var monitor = s_monitor != 0 ? s_monitor : NewMonitor(classes);
                    devices = GStreamer.gst_device_monitor_get_devices(monitor);
                    if (monitor != s_monitor) GStreamer.gst_object_unref(monitor);
                }
                for (var node = devices; node is not null; node = node->Next)
                {
                    if (GStreamer.gst_device_has_classes(node->Data, wanted) != 0 && visit(node->Data)) return;
                }
            }
        }
        finally
        {
            for (var node = devices; node is not null; node = node->Next) GStreamer.gst_object_unref(node->Data);
            if (devices is not null) GLib.g_list_free(devices);
        }
    }

    /// <summary>
    /// Calls <paramref name="changed"/> on a thread of its own as a device comes, goes or changes, until what this returns
    /// is disposed; those there already may be told as they are found. It must not wait for a thread that lists or watches.
    /// Null where GStreamer can't watch.
    /// </summary>
    public static IDisposable? Watch(Action changed)
    {
        lock (s_gate)
        {
            if (s_monitor == 0)
            {
                var monitor = NewMonitor(s_classes);
                if (GStreamer.gst_device_monitor_start(monitor) == 0)
                {
                    GStreamer.gst_object_unref(monitor);
                    return null;
                }
                s_monitor = monitor;
                s_watch = GstBusWatch.StartOn(GStreamer.gst_device_monitor_get_bus(monitor),
                    GStreamer.MessageDeviceAdded | GStreamer.MessageDeviceRemoved | GStreamer.MessageDeviceChanged, static _ => Tell(), "Cis devices");
            }
            var watching = new Watching(changed);
            lock (s_watching) s_watching.Add(watching);
            return watching;
        }
    }

    // Not under the gate, which is held while the thread that calls this is waited for.
    private static void Tell()
    {
        lock (s_watching)
        {
            foreach (var watching in s_watching) watching.Changed();
        }
    }

    private static void End(Watching watching)
    {
        lock (s_gate)
        {
            bool last;
            lock (s_watching) last = s_watching.Remove(watching) && s_watching.Count == 0;
            if (!last) return;
            s_watch!.Stop();
            s_watch = null;
            GStreamer.gst_device_monitor_stop(s_monitor);
            GStreamer.gst_object_unref(s_monitor);
            s_monitor = 0;
        }
    }

    private static nint NewMonitor(params ReadOnlySpan<string> classes)
    {
        var monitor = GStreamer.gst_device_monitor_new();
        foreach (var one in classes)
        {
            fixed (byte* text = GLib.Utf8Z(one)) _ = GStreamer.gst_device_monitor_add_filter(monitor, text, 0);
        }
        return monitor;
    }

    private sealed class Watching(Action changed) : IDisposable
    {
        public Action Changed => changed;

        public void Dispose() => End(this);
    }
}
