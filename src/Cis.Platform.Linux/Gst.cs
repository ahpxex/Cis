using System.Runtime.InteropServices;
using Cis.Interop.Linux;

namespace Cis.Platform.Linux;

/// <summary>The GStreamer calls the media make more than once, in the terms they use: text, times and exceptions.</summary>
internal static unsafe class Gst
{
    /// <summary>Whether an element of the factory named is installed (its plugin is there).</summary>
    public static bool HasElement(string factory)
    {
        var name = GLib.Utf8Z(factory);
        fixed (byte* text = name)
        {
            var found = GStreamer.gst_element_factory_find(text);
            if (found == 0) return false;
            GStreamer.gst_object_unref(found);
            return true;
        }
    }

    /// <summary>The first of <paramref name="factories"/> installed, or null.</summary>
    public static string? FirstInstalled(ReadOnlySpan<string> factories)
    {
        foreach (var factory in factories)
        {
            if (HasElement(factory)) return factory;
        }
        return null;
    }

    /// <summary>An element of <paramref name="factory"/> (a reference of the caller's, not floating), or 0 where it isn't installed.</summary>
    public static nint Make(string factory)
    {
        var name = GLib.Utf8Z(factory);
        fixed (byte* text = name)
        {
            var element = GStreamer.gst_element_factory_make(text, null);
            return element == 0 ? 0 : GStreamer.gst_object_ref_sink(element);
        }
    }

    /// <summary>
    /// A bin of <paramref name="description"/> (as <c>gst-launch</c> writes it) with its unlinked pads ghosted, a
    /// reference of the caller's.
    /// </summary>
    /// <exception cref="InvalidOperationException">It can't be made (an element isn't installed), saying why.</exception>
    public static nint ParseBin(string description)
    {
        var text = GLib.Utf8Z(description);
        nint error = 0;
        nint bin;
        fixed (byte* bytes = text)
        {
            bin = GStreamer.gst_parse_bin_from_description(bytes, 1, &error);
        }
        return Parsed(bin, error, description);
    }

    /// <summary>
    /// A pipeline of <paramref name="description"/>, a reference of the caller's. A source of PipeWire's that joins it
    /// later, added to it or chosen by an element of it (<c>autoaudiosrc</c>), copies what it gives
    /// (<see cref="CopyWhatItGives"/>); one the description names says so itself (<see cref="PipeWireSource"/>).
    /// </summary>
    /// <exception cref="InvalidOperationException">It can't be made, saying why.</exception>
    public static nint ParsePipeline(string description)
    {
        var text = GLib.Utf8Z(description);
        nint error = 0;
        nint pipeline;
        fixed (byte* bytes = text)
        {
            pipeline = GStreamer.gst_parse_launch(bytes, &error);
        }
        _ = Parsed(pipeline, error, description);
        fixed (byte* signal = "deep-element-added"u8)
        {
            // Of a lone element, which is no bin, there is none.
            if (GLib.g_signal_lookup(signal, GLib.TypeOf(pipeline)) != 0)
                _ = GLib.g_signal_connect_data(pipeline, signal, (delegate* unmanaged<nint, nint, nint, nint, void>)&ElementAdded, 0, 0, 0);
        }
        return pipeline;
    }

    /// <summary>PipeWire's source as a description names it, copying what it gives (<see cref="CopyWhatItGives"/>).</summary>
    public const string PipeWireSource = "pipewiresrc always-copy=true";

    /// <summary>
    /// Has <paramref name="source"/>, if it is PipeWire's, copy what it gives; any other is left as it is. On its own it
    /// lends the pipeline PipeWire's memory as it is, and PipeWire takes that away as the other end goes (a shared
    /// window closes, a camera is unplugged, PipeWire is restarted) whether or not the pipeline still reads it, which
    /// crashed the app (a segmentation fault in <c>videoconvert</c>, seen with 1.0.5). The copy is made while PipeWire
    /// can't take it away.
    /// </summary>
    public static void CopyWhatItGives(nint source)
    {
        if (IsPipeWireSource(source)) GLib.SetBoolean(source, "always-copy"u8, true);
    }

    /// <summary>Whether an element is PipeWire's source, which alone has this property.</summary>
    public static bool IsPipeWireSource(nint element) => GLib.HasProperty(element, "always-copy"u8);

    [UnmanagedCallersOnly]
    private static void ElementAdded(nint pipeline, nint bin, nint element, nint data)
    {
        try
        {
            CopyWhatItGives(element);
        }
        catch (Exception e)
        {
            LinuxPlatform.ReportFailure(e);
        }
    }

    // gst_parse_* may give an element and an error both (an element it skipped): the element is let go of then.
    private static nint Parsed(nint element, nint error, string description)
    {
        if (element != 0) element = GStreamer.gst_object_ref_sink(element);
        if (error == 0 && element != 0) return element;
        if (element != 0) GStreamer.gst_object_unref(element);
        var why = GLib.TakeErrorMessage(error) ?? "it said nothing more";
        throw new InvalidOperationException($"GStreamer can't make \"{description}\": {why}");
    }

    /// <summary>The element of <paramref name="bin"/> named <paramref name="name"/>, a reference of the caller's.</summary>
    public static nint ByName(nint bin, ReadOnlySpan<byte> name)
    {
        fixed (byte* text = name)
        {
            var element = GStreamer.gst_bin_get_by_name(bin, text);
            return element != 0 ? element : throw new InvalidOperationException($"The pipeline has no element named {System.Text.Encoding.UTF8.GetString(name)}.");
        }
    }

    /// <summary>
    /// Sets a property from its text as <c>gst-launch</c> writes it, whatever its type; one the element hasn't is left out.
    /// </summary>
    public static void Set(nint element, ReadOnlySpan<byte> property, string value)
    {
        fixed (byte* name = property)
        fixed (byte* text = GLib.Utf8Z(value))
        {
            GStreamer.gst_util_set_object_arg(element, name, text);
        }
    }

    /// <summary>A buffer holding a copy of <paramref name="bytes"/>, shown or heard at <paramref name="time"/> for <paramref name="duration"/> (nanoseconds).</summary>
    public static nint Buffer(ReadOnlySpan<byte> bytes, long time, long duration)
    {
        var buffer = GStreamer.gst_buffer_new_allocate(0, (nuint)bytes.Length, 0);
        if (buffer == 0) throw new InvalidOperationException("GStreamer has no memory for a buffer.");
        fixed (byte* source = bytes) _ = GStreamer.gst_buffer_fill(buffer, 0, source, (nuint)bytes.Length);
        var header = GStreamer.BufferHeader(buffer);
        header->Pts = (ulong)time;
        header->Duration = (ulong)duration;
        return buffer;
    }

    /// <summary>What an error message says went wrong: its <c>GError</c>'s message, as the element that failed wrote it.</summary>
    public static string ErrorText(nint message)
    {
        nint error = 0;
        byte* debug = null;
        GStreamer.gst_message_parse_error(message, &error, &debug);
        GLib.g_free(debug);
        var text = GLib.TakeErrorMessage(error);
        return string.IsNullOrWhiteSpace(text) ? "GStreamer failed, saying nothing more." : text;
    }

    /// <summary>
    /// Whether an error message says that a plug-in is missing. What is missing, a <c>missing-plugin</c> message before
    /// it told (<see cref="MissingPlugin"/>): the error itself only says that something is.
    /// </summary>
    public static bool IsMissingPlugin(nint message)
    {
        nint error = 0;
        GStreamer.gst_message_parse_error(message, &error, null);
        return GLib.TakeErrorCode(error) is var (domain, code) && domain == GStreamer.gst_core_error_quark() && code == GStreamer.CoreErrorMissingPlugin;
    }

    /// <summary>What an element's message says is missing to play a stream, in GStreamer's words ("H.264 decoder"), or null when it says something else.</summary>
    public static string? MissingPlugin(nint message)
    {
        var structure = GStreamer.gst_message_get_structure(message);
        return HasName(structure, "missing-plugin"u8) ? String(structure, "name"u8) : null;
    }

    /// <summary>
    /// The error a pipeline's bus has queued (after a state change that failed at once), or null; the error is taken
    /// off the bus, other messages before it dropped. Only while nothing else watches the bus.
    /// </summary>
    public static string? TakeError(nint pipeline)
    {
        var bus = GStreamer.gst_element_get_bus(pipeline);
        try
        {
            var message = GStreamer.gst_bus_timed_pop_filtered(bus, 0, GStreamer.MessageError);
            if (message == 0) return null;
            try
            {
                return ErrorText(message);
            }
            finally
            {
                GStreamer.gst_mini_object_unref(message);
            }
        }
        finally
        {
            GStreamer.gst_object_unref(bus);
        }
    }

    /// <summary>Where <paramref name="element"/> is in its stream now, or null when it can't say.</summary>
    public static TimeSpan? Position(nint element)
    {
        long position;
        return GStreamer.gst_element_query_position(element, GStreamer.FormatTime, &position) != 0 && position >= 0 ? FromNanoseconds(position) : null;
    }

    /// <summary>How long <paramref name="element"/>'s stream is, or null when unknown (or endless).</summary>
    public static TimeSpan? Duration(nint element)
    {
        long duration;
        return GStreamer.gst_element_query_duration(element, GStreamer.FormatTime, &duration) != 0 && duration >= 0 ? FromNanoseconds(duration) : null;
    }

    /// <summary>A time in nanoseconds as a <see cref="TimeSpan"/>, to the tick below.</summary>
    public static TimeSpan FromNanoseconds(long nanoseconds) => TimeSpan.FromTicks(nanoseconds / 100);

    /// <summary>A <see cref="TimeSpan"/> in nanoseconds.</summary>
    public static long ToNanoseconds(TimeSpan time) => time.Ticks * 100;

    /// <summary>A string field of a structure, or null.</summary>
    public static string? String(nint structure, ReadOnlySpan<byte> field)
    {
        fixed (byte* name = field)
        {
            return GLib.Utf8(GStreamer.gst_structure_get_string(structure, name));
        }
    }

    /// <summary>Whether a structure (a message's) has the name given.</summary>
    public static bool HasName(nint structure, ReadOnlySpan<byte> name)
    {
        fixed (byte* text = name)
        {
            return structure != 0 && GStreamer.gst_structure_has_name(structure, text) != 0;
        }
    }

    /// <summary>
    /// The first value of a list field of a structure (a <c>GValueArray</c>, or GStreamer's own array) as a
    /// <c>double</c>, or null: the first channel's of a <c>level</c> message.
    /// </summary>
    public static double? FirstDouble(nint structure, ReadOnlySpan<byte> field)
    {
        GValue* value;
        fixed (byte* name = field)
        {
            value = GStreamer.gst_structure_get_value(structure, name);
        }
        if (value is null) return null;
        GValue* first = null;
        if (value->Type == GStreamer.gst_value_array_get_type())
        {
            if (GStreamer.gst_value_array_get_size(value) > 0) first = GStreamer.gst_value_array_get_value(value, 0);
        }
        else if (value->Type == GLib.g_value_array_get_type())
        {
            var array = GLib.g_value_get_boxed(value);
            // GValueArray: its count is its first field.
            if (array != 0 && *(uint*)array > 0) first = GLib.g_value_array_get_nth(array, 0);
        }
        return first is not null && first->Type == GLib.TypeDouble ? GLib.g_value_get_double(first) : null;
    }
}
