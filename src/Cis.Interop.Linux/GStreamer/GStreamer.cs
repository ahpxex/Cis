using System.Runtime.InteropServices;

namespace Cis.Interop.Linux;

/// <summary>
/// GStreamer 1.x's core (<c>libgstreamer-1.0.so.0</c>), the freedesktop desktop's media framework: pipelines of
/// elements, their states, buses, seeks and queries, samples and buffers, and the devices its providers list. Called
/// through the plain C ABI, never GObject introspection.
/// </summary>
/// <remarks>
/// <para>
/// The libraries are resolved on the first call (NativeAOT binds these imports lazily, so a published app links only
/// the C library); <see cref="TryInitialize"/> loads them and calls <c>gst_init_check</c> once, and answers false where
/// GStreamer isn't installed, before anything else here is called.
/// </para>
/// <para>
/// Objects are pointers, counted: what a function returns as a new reference is the caller's to let go of
/// (<see cref="gst_object_unref"/> for objects, <see cref="gst_mini_object_unref"/> for messages, samples, events,
/// buffers and caps), and an element made by a factory is floating until a bin takes it or <see cref="gst_object_ref_sink"/>
/// does. Strings are UTF-8 ending in a zero byte; <c>gboolean</c> is an <c>int</c>. Times are nanoseconds
/// (<c>GstClockTime</c>), <see cref="ClockTimeNone"/> for none.
/// </para>
/// <para>
/// A few public structure fields that GStreamer's own macros read (a message's type, a buffer's times, a pad probe's
/// data) are read the same way here, at the offsets of the 1.x ABI, which GStreamer keeps stable within the series.
/// </para>
/// </remarks>
internal static unsafe partial class GStreamer
{
    internal const string Library = "libgstreamer-1.0.so.0";

    /// <summary><c>GST_CLOCK_TIME_NONE</c>: no time (an unknown duration; a wait without a limit).</summary>
    public const ulong ClockTimeNone = ulong.MaxValue;

    /// <summary><c>GST_SECOND</c>: nanoseconds in a second.</summary>
    public const long Second = 1_000_000_000;

    // ---- GstState and GstStateChangeReturn ----
    public const int StateVoidPending = 0;
    public const int StateNull = 1;
    public const int StateReady = 2;
    public const int StatePaused = 3;
    public const int StatePlaying = 4;

    public const int StateChangeFailure = 0;
    public const int StateChangeSuccess = 1;
    public const int StateChangeAsync = 2;
    public const int StateChangeNoPreroll = 3;

    /// <summary><c>GST_FORMAT_TIME</c>: positions and durations in nanoseconds.</summary>
    public const int FormatTime = 3;

    // ---- GstSeekFlags and GstSeekType ----
    public const int SeekFlagFlush = 1 << 0;
    public const int SeekFlagAccurate = 1 << 1;
    public const int SeekTypeNone = 0;
    public const int SeekTypeSet = 1;

    /// <summary><c>GST_CORE_ERROR_MISSING_PLUGIN</c>, a core error's code: an element that is needed isn't installed.</summary>
    public const int CoreErrorMissingPlugin = 12;

    // ---- GstMessageType ----
    public const uint MessageEos = 1u << 0;
    public const uint MessageError = 1u << 1;
    public const uint MessageWarning = 1u << 2;
    public const uint MessageBuffering = 1u << 5;
    public const uint MessageStateChanged = 1u << 6;
    public const uint MessageApplication = 1u << 14;
    public const uint MessageElement = 1u << 15;
    public const uint MessageDurationChanged = 1u << 18;
    public const uint MessageAsyncDone = 1u << 21;

    /// <summary>The types above the bits, each a number of its own with this one's bit: a device came, or went.</summary>
    public const uint MessageExtended = 1u << 31;
    public const uint MessageDeviceAdded = MessageExtended + 1;
    public const uint MessageDeviceRemoved = MessageExtended + 2;
    public const uint MessageDeviceChanged = MessageExtended + 7;
    public const uint MessageDeviceMonitorStarted = MessageExtended + 9;

    // ---- GstMapFlags, GstFlowReturn, GstPadProbeType and GstPadProbeReturn ----
    public const int MapRead = 1 << 0;
    public const int FlowOk = 0;
    public const int FlowFlushing = -2;
    public const int FlowEos = -3;
    public const int FlowError = -5;
    public const int PadProbeTypeBuffer = 1 << 4;
    public const int PadProbeTypeEventDownstream = 1 << 6;
    public const int PadProbeDrop = 0;
    public const int PadProbeOk = 1;
    public const int PadProbeRemove = 2;

    private static readonly Lock s_lock = new();
    private static bool? s_available;
    private static string? s_unavailable;

    /// <summary>
    /// Loads GStreamer (the core, the app library and GLib's) and initializes it, once for the process; false, saying
    /// why in <paramref name="why"/>, where it isn't installed or doesn't initialize. Any thread.
    /// </summary>
    public static bool TryInitialize(out string? why)
    {
        lock (s_lock)
        {
            if (s_available is null)
            {
                s_unavailable = Initialize();
                s_available = s_unavailable is null;
            }
            why = s_unavailable;
            return s_available.Value;
        }

        static string? Initialize()
        {
            foreach (var library in (ReadOnlySpan<string>)[GLib.Library, GLib.GObjectLibrary, Library, GStreamerApp.Library])
            {
                if (!NativeLibrary.TryLoad(library, out _)) return $"GStreamer isn't installed: {library} can't be loaded.";
            }
            nint error = 0;
            if (gst_init_check(null, null, &error) != 0) return null;
            var reason = GLib.TakeErrorMessage(error) ?? "it said nothing more";
            return $"GStreamer couldn't be initialized: {reason}";
        }
    }

    [LibraryImport(Library)]
    public static partial int gst_init_check(int* argc, byte*** argv, nint* error);

    // ---- objects ----

    /// <summary>Takes the floating reference of <paramref name="instance"/> (an element just made), or adds one.</summary>
    [LibraryImport(Library)]
    public static partial nint gst_object_ref_sink(nint instance);

    [LibraryImport(Library)]
    public static partial nint gst_object_ref(nint instance);

    [LibraryImport(Library)]
    public static partial void gst_object_unref(nint instance);

    /// <summary>The object's name, the caller's (<see cref="GLib.g_free"/>).</summary>
    [LibraryImport(Library)]
    public static partial byte* gst_object_get_name(nint instance);

    /// <summary>Lets go of a message, event, sample, buffer, caps or query.</summary>
    [LibraryImport(Library)]
    public static partial void gst_mini_object_unref(nint instance);

    /// <summary>A mini object only the caller holds, the same or a copy, its reference taken over.</summary>
    [LibraryImport(Library)]
    public static partial nint gst_mini_object_make_writable(nint instance);

    /// <summary>
    /// Sets a property of <paramref name="instance"/> from its text as <c>gst-launch</c> writes it (an enum's or
    /// flags' nicks, <c>video+audio</c>), whatever the property's type; nothing happens for a property it hasn't.
    /// </summary>
    [LibraryImport(Library)]
    public static partial void gst_util_set_object_arg(nint instance, byte* name, byte* value);

    // ---- elements and bins ----

    /// <summary>A new element (floating) of the factory named, or null where no plugin has it.</summary>
    [LibraryImport(Library)]
    public static partial nint gst_element_factory_make(byte* factory, byte* name);

    /// <summary>The factory named (a reference), or null where no plugin installed has it.</summary>
    [LibraryImport(Library)]
    public static partial nint gst_element_factory_find(byte* name);

    [LibraryImport(Library)]
    public static partial nint gst_pipeline_new(byte* name);

    /// <summary>
    /// A bin (floating) of the elements a <c>gst-launch</c> description gives, its unlinked pads ghosted when asked; null
    /// with an error (a <c>GError</c>, the caller's) when it can't be made.
    /// </summary>
    [LibraryImport(Library)]
    public static partial nint gst_parse_bin_from_description(byte* description, int ghostUnlinkedPads, nint* error);

    /// <summary>A pipeline (floating) of a <c>gst-launch</c> description; null with an error when it can't be made.</summary>
    [LibraryImport(Library)]
    public static partial nint gst_parse_launch(byte* description, nint* error);

    [LibraryImport(Library)]
    public static partial int gst_bin_add(nint bin, nint element);

    /// <summary>The element of the bin (or a bin within) with that name, a reference; null if none.</summary>
    [LibraryImport(Library)]
    public static partial nint gst_bin_get_by_name(nint bin, byte* name);

    [LibraryImport(Library)]
    public static partial int gst_element_link(nint source, nint destination);

    [LibraryImport(Library)]
    public static partial int gst_element_set_state(nint element, int state);

    /// <summary>Waits up to <paramref name="timeout"/> for a state change under way, giving the state and what is pending.</summary>
    [LibraryImport(Library)]
    public static partial int gst_element_get_state(nint element, int* state, int* pending, ulong timeout);

    /// <summary>Starts a source's state with the pipeline's; for an element changed by itself first.</summary>
    [LibraryImport(Library)]
    public static partial int gst_element_sync_state_with_parent(nint element);

    [LibraryImport(Library)]
    public static partial nint gst_element_get_bus(nint element);

    /// <summary>The element's pad named (a reference), one that always exists; null if it hasn't one.</summary>
    [LibraryImport(Library)]
    public static partial nint gst_element_get_static_pad(nint element, byte* name);

    [LibraryImport(Library)]
    public static partial int gst_element_query_position(nint element, int format, long* position);

    [LibraryImport(Library)]
    public static partial int gst_element_query_duration(nint element, int format, long* duration);

    /// <summary>Sends <paramref name="event"/> (taking it) to the element, a pipeline sending it to its sources or sinks.</summary>
    [LibraryImport(Library)]
    public static partial int gst_element_send_event(nint element, nint @event);

    // ---- events ----

    [LibraryImport(Library)]
    public static partial nint gst_event_new_seek(double rate, int format, int flags, int startType, long start, int stopType, long stop);

    [LibraryImport(Library)]
    public static partial nint gst_event_new_eos();

    // ---- buses and messages ----

    /// <summary>
    /// The next message of the types given, waiting up to <paramref name="timeout"/> (<see cref="ClockTimeNone"/>
    /// without a limit); the caller's; null when none came. Messages of other types are dropped.
    /// </summary>
    [LibraryImport(Library)]
    public static partial nint gst_bus_timed_pop_filtered(nint bus, ulong timeout, uint types);

    /// <summary>Posts <paramref name="message"/> (taking it); false once the bus flushes.</summary>
    [LibraryImport(Library)]
    public static partial int gst_bus_post(nint bus, nint message);

    /// <summary>An application's message (taking <paramref name="structure"/>), from <paramref name="source"/> or none.</summary>
    [LibraryImport(Library)]
    public static partial nint gst_message_new_application(nint source, nint structure);

    [LibraryImport(Library)]
    public static partial nint gst_message_get_structure(nint message);

    [LibraryImport(Library)]
    public static partial uint gst_message_get_seqnum(nint message);

    /// <summary>An error message's <c>GError</c> and debugging text, both the caller's.</summary>
    [LibraryImport(Library)]
    public static partial void gst_message_parse_error(nint message, nint* error, byte** debug);

    /// <summary>The domain of GStreamer's core errors, <see cref="CoreErrorMissingPlugin"/> among them.</summary>
    [LibraryImport(Library)]
    public static partial uint gst_core_error_quark();

    [LibraryImport(Library)]
    public static partial void gst_message_parse_buffering(nint message, int* percent);

    [LibraryImport(Library)]
    public static partial void gst_message_parse_state_changed(nint message, int* oldState, int* newState, int* pending);

    /// <summary>The type of <paramref name="message"/> (<c>GST_MESSAGE_TYPE</c>).</summary>
    public static uint MessageType(nint message) => ((Message*)message)->Type;

    /// <summary>The object that posted <paramref name="message"/> (<c>GST_MESSAGE_SRC</c>), not a reference; null for none.</summary>
    public static nint MessageSource(nint message) => ((Message*)message)->Source;

    // ---- structures and caps ----

    [LibraryImport(Library)]
    public static partial nint gst_structure_new_empty(byte* name);

    [LibraryImport(Library)]
    public static partial void gst_structure_free(nint structure);

    [LibraryImport(Library)]
    public static partial int gst_structure_has_name(nint structure, byte* name);

    [LibraryImport(Library)]
    public static partial int gst_structure_get_int(nint structure, byte* field, int* value);

    /// <summary>A <c>gboolean</c> field; false when there is none.</summary>
    [LibraryImport(Library)]
    public static partial int gst_structure_get_boolean(nint structure, byte* field, int* value);

    [LibraryImport(Library)]
    public static partial int gst_structure_get_clock_time(nint structure, byte* field, ulong* value);

    /// <summary>The string field (owned by the structure), or null when there is none or it isn't a string.</summary>
    [LibraryImport(Library)]
    public static partial byte* gst_structure_get_string(nint structure, byte* field);

    /// <summary>The field's <c>GValue</c> (owned by the structure), or null.</summary>
    [LibraryImport(Library)]
    public static partial GValue* gst_structure_get_value(nint structure, byte* field);

    [LibraryImport(Library)]
    public static partial nint gst_caps_get_structure(nint caps, uint index);

    /// <summary>The <c>GstValueArray</c> GType (a list, as caps write <c>&lt; a, b &gt;</c>).</summary>
    [LibraryImport(Library)]
    public static partial nuint gst_value_array_get_type();

    [LibraryImport(Library)]
    public static partial uint gst_value_array_get_size(GValue* value);

    [LibraryImport(Library)]
    public static partial GValue* gst_value_array_get_value(GValue* value, uint index);

    // ---- samples, buffers and segments ----

    [LibraryImport(Library)]
    public static partial nint gst_sample_get_buffer(nint sample);

    [LibraryImport(Library)]
    public static partial nint gst_sample_get_caps(nint sample);

    [LibraryImport(Library)]
    public static partial nint gst_sample_get_segment(nint sample);

    [LibraryImport(Library)]
    public static partial int gst_buffer_map(nint buffer, MapInfo* info, int flags);

    [LibraryImport(Library)]
    public static partial void gst_buffer_unmap(nint buffer, MapInfo* info);

    [LibraryImport(Library)]
    public static partial nuint gst_buffer_get_size(nint buffer);

    /// <summary>A buffer of <paramref name="size"/> bytes, allocated by <paramref name="allocator"/> (null: the default) as its parameters say.</summary>
    [LibraryImport(Library)]
    public static partial nint gst_buffer_new_allocate(nint allocator, nuint size, nint parameters);

    /// <summary>Copies <paramref name="size"/> bytes into the buffer at <paramref name="offset"/>; how many went in.</summary>
    [LibraryImport(Library)]
    public static partial nuint gst_buffer_fill(nint buffer, nuint offset, void* source, nuint size);

    /// <summary>A position in a segment as its stream's time, <see cref="ClockTimeNone"/> outside it.</summary>
    [LibraryImport(Library)]
    public static partial ulong gst_segment_to_stream_time(nint segment, int format, ulong position);

    /// <summary>The fields of a buffer's header (<c>GstBuffer</c>): its times, which <c>GST_BUFFER_PTS</c> and the others read and write.</summary>
    public static Buffer* BufferHeader(nint buffer) => (Buffer*)buffer;

    // ---- pads ----

    /// <summary>Calls <paramref name="callback"/> for what passes the pad as <paramref name="mask"/> says; an id to remove it by.</summary>
    [LibraryImport(Library)]
    public static partial nuint gst_pad_add_probe(nint pad, int mask, delegate* unmanaged<nint, PadProbeInfo*, nint, int> callback, nint userData, delegate* unmanaged<nint, void> destroy);

    [LibraryImport(Library)]
    public static partial void gst_pad_remove_probe(nint pad, nuint id);

    // ---- devices ----

    [LibraryImport(Library)]
    public static partial nint gst_device_monitor_new();

    /// <summary>Adds a filter by the devices' classes (<c>Video/Source</c>) and caps (null for any); its id, 0 if refused.</summary>
    [LibraryImport(Library)]
    public static partial uint gst_device_monitor_add_filter(nint monitor, byte* classes, nint caps);

    /// <summary>The devices the providers have now (probing them if the monitor isn't started): a <c>GList</c> of references, the caller's.</summary>
    [LibraryImport(Library)]
    public static partial GLib.List* gst_device_monitor_get_devices(nint monitor);

    /// <summary>Starts telling on the monitor's bus of devices that come and go; false when no provider can.</summary>
    [LibraryImport(Library)]
    public static partial int gst_device_monitor_start(nint monitor);

    [LibraryImport(Library)]
    public static partial void gst_device_monitor_stop(nint monitor);

    /// <summary>The bus the monitor tells on, a reference.</summary>
    [LibraryImport(Library)]
    public static partial nint gst_device_monitor_get_bus(nint monitor);

    /// <summary>Whether the device is of every class named (<c>Video/Source</c>).</summary>
    [LibraryImport(Library)]
    public static partial int gst_device_has_classes(nint device, byte* classes);

    /// <summary>The device's name as the system shows it, the caller's (<see cref="GLib.g_free"/>).</summary>
    [LibraryImport(Library)]
    public static partial byte* gst_device_get_display_name(nint device);

    /// <summary>The device's properties as its provider has them (a copy, the caller's), or null.</summary>
    [LibraryImport(Library)]
    public static partial nint gst_device_get_properties(nint device);

    /// <summary>A device provider's factory (a reference), or null where it isn't installed.</summary>
    [LibraryImport(Library)]
    public static partial nint gst_device_provider_factory_find(byte* name);

    /// <summary>The version of the library that runs.</summary>
    [LibraryImport(Library)]
    public static partial void gst_version(uint* major, uint* minor, uint* micro, uint* nano);

    /// <summary>How much a feature (an element's or a device provider's factory) is preferred; 0 is one never chosen on its own.</summary>
    [LibraryImport(Library)]
    public static partial uint gst_plugin_feature_get_rank(nint feature);

    /// <summary>Sets a feature's rank, for the process.</summary>
    [LibraryImport(Library)]
    public static partial void gst_plugin_feature_set_rank(nint feature, uint rank);

    /// <summary>The factory's provider, one for the process (a reference); null where it can't be made.</summary>
    [LibraryImport(Library)]
    public static partial nint gst_device_provider_factory_get(nint factory);

    /// <summary>An element (floating) that reads the device, or null when it can't be made.</summary>
    [LibraryImport(Library)]
    public static partial nint gst_device_create_element(nint device, byte* name);

    // ---- structure layouts ----

    /// <summary>The start of a <c>GstMessage</c>: the mini object, then the message's own fields.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct Message
    {
        public MiniObject Header;
        public uint Type;
        public ulong Timestamp;
        public nint Source;
        public uint Seqnum;
    }

    /// <summary>A <c>GstBuffer</c>'s public fields.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct Buffer
    {
        public MiniObject Header;
        public nint Pool;
        public ulong Pts;
        public ulong Dts;
        public ulong Duration;
        public ulong Offset;
        public ulong OffsetEnd;
    }

    /// <summary><c>GstMiniObject</c>, the head of messages, events, buffers, samples and caps.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct MiniObject
    {
        public nuint Type;
        public int RefCount;
        public int LockState;
        public uint Flags;
        public nint Copy;
        public nint Dispose;
        public nint Free;
        public uint PrivateUInt;
        public nint PrivatePointer;
    }

    /// <summary><c>GstMapInfo</c>: a buffer's memory mapped for reading.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct MapInfo
    {
        public nint Memory;
        public int Flags;
        public byte* Data;
        public nuint Size;
        public nuint MaxSize;
        // user_data[4] and _gst_reserved[4]: pointers.
        public nint UserData0, UserData1, UserData2, UserData3;
        public nint Reserved0, Reserved1, Reserved2, Reserved3;
    }

    /// <summary>The start of <c>GstPadProbeInfo</c>: what passes (<see cref="Data"/>, a buffer for a buffer probe), which a probe may replace.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct PadProbeInfo
    {
        public int Type;
        public nuint Id;
        public nint Data;
    }
}
