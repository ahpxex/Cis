using Cis.Interop.Linux;
using Microsoft.Win32.SafeHandles;

namespace Cis.Platform.Linux;

/// <summary>
/// The devices GStreamer's device providers list, and being told as they come and go. Every use of a device monitor in
/// the process is here, for the providers are the process's and each tells one monitor only: the last made with it, and
/// none once that one is freed. So while anyone watches, one monitor of every class that Cis reads serves the watching
/// and all the listing, and others are made only while nobody does.
/// </summary>
/// <remarks>
/// PipeWire's provider gets a connection of its own each time it lists or starts. On its own it uses the one that
/// GStreamer's PipeWire plugin shares among all that name none, a camera's source or a player's sink, and leaves what
/// it had there as it stops, which later uses freed memory: the process ended as such an element closed or a device
/// went, and listing again hung for good (its listener, added a second time, makes PipeWire's list of them a circle).
/// Seen with 1.0.5; 1.4 still leaves its nodes and listeners. A connection of its own takes all that with it.
/// </remarks>
internal static unsafe class GstDevices
{
    private static readonly string[] s_classes = ["Audio/Sink", "Audio/Source", "Video/Source"];
    private static readonly Lock s_gate = new();
    private static readonly List<Watching> s_watching = [];
    private static nint s_monitor;
    private static GstBusWatch? s_watch;
    // What PipeWire's provider is connected by while the monitor runs. Open for as long: the plugin knows its
    // connections by the descriptor's number, which another would be given.
    private static SafeFileHandle? s_connection;
    // The rank of PipeWire's provider, once read.
    private static uint? s_rank;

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
                    if (s_monitor != 0)
                    {
                        devices = GStreamer.gst_device_monitor_get_devices(s_monitor);
                    }
                    else
                    {
                        using var connection = ConnectProvider();
                        var monitor = NewMonitor(classes);
                        devices = GStreamer.gst_device_monitor_get_devices(monitor);
                        GStreamer.gst_object_unref(monitor);
                    }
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
                var connection = ConnectProvider();
                var monitor = NewMonitor(s_classes);
                if (GStreamer.gst_device_monitor_start(monitor) == 0)
                {
                    GStreamer.gst_object_unref(monitor);
                    connection?.Dispose();
                    return null;
                }
                WaitUntilStarted(monitor);
                s_monitor = monitor;
                s_connection = connection;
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
            s_connection?.Dispose();
            s_connection = null;
        }
    }

    /// <summary>An element (a reference of the caller's) that reads, or plays on, <paramref name="device"/>; 0 where it can't be made.</summary>
    public static nint CreateElement(nint device)
    {
        var element = GStreamer.gst_device_create_element(device, null);
        if (element == 0) return 0;
        // One of PipeWire's has the provider's connection, which it isn't to share: it uses the plugin's own.
        if (GLib.HasProperty(element, "fd"u8)) GLib.SetInt(element, "fd"u8, -1);
        return GStreamer.gst_object_ref_sink(element);
    }

    // Gives PipeWire's provider, where there is one, the connection it uses from now, which must stay open until it
    // stopped or listed; null where PipeWire can't be connected to, and the monitors made next leave the provider out:
    // they take those of a rank. Left in, it would connect on its own, or not at all, which ends the process with 1.6
    // where the descriptor it has is a bad one. Under the gate.
    private static SafeFileHandle? ConnectProvider()
    {
        nint factory;
        fixed (byte* name = "pipewiredeviceprovider"u8) factory = GStreamer.gst_device_provider_factory_find(name);
        if (factory == 0) return null;
        try
        {
            s_rank ??= GStreamer.gst_plugin_feature_get_rank(factory);
            var provider = GStreamer.gst_device_provider_factory_get(factory);
            var connection = provider == 0 ? null : PipeWire.Connect();
            if (connection is not null) GLib.SetInt(provider, "fd"u8, (int)connection.DangerousGetHandle());
            GStreamer.gst_plugin_feature_set_rank(factory, connection is null ? 0 : s_rank.Value);
            if (provider != 0) GStreamer.gst_object_unref(provider);
            return connection;
        }
        finally
        {
            GStreamer.gst_object_unref(factory);
        }
    }

    // From 1.28 a monitor starts on a thread of its own, and one stopped before that is done ends the process where a
    // provider didn't start (V4L2's, without a camera): the thread then frees the list that stopping it goes through
    // (gstdevicemonitor.c, still so in 1.28.5). What it tells meanwhile is put back, to be told.
    private static void WaitUntilStarted(nint monitor)
    {
        uint major, minor, micro, nano;
        GStreamer.gst_version(&major, &minor, &micro, &nano);
        if ((major, minor).CompareTo((1u, 28u)) < 0) return;
        var told = new List<nint>();
        var bus = GStreamer.gst_device_monitor_get_bus(monitor);
        while (GStreamer.gst_bus_timed_pop_filtered(bus, GStreamer.ClockTimeNone, GStreamer.MessageDeviceMonitorStarted) is not 0 and var message)
        {
            // Any extended message matches.
            if (GStreamer.MessageType(message) != GStreamer.MessageDeviceMonitorStarted)
            {
                told.Add(message);
                continue;
            }
            GStreamer.gst_mini_object_unref(message);
            break;
        }
        foreach (var message in told) _ = GStreamer.gst_bus_post(bus, message);
        GStreamer.gst_object_unref(bus);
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
