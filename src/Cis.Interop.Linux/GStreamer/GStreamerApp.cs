using System.Runtime.InteropServices;

namespace Cis.Interop.Linux;

/// <summary>
/// GStreamer's app library (<c>libgstapp-1.0.so.0</c>, in gst-plugins-base): <c>appsink</c>, the element through which
/// an application takes the samples a pipeline makes, and <c>appsrc</c>, through which it gives a pipeline its own. A sample is the caller's (<see cref="GStreamer.gst_mini_object_unref"/>).
/// </summary>
internal static unsafe partial class GStreamerApp
{
    internal const string Library = "libgstapp-1.0.so.0";

    /// <summary>The newest sample queued (rendered at its time, for a sink that syncs), waiting up to <paramref name="timeout"/>; null if none came.</summary>
    [LibraryImport(Library)]
    public static partial nint gst_app_sink_try_pull_sample(nint sink, ulong timeout);

    /// <summary>
    /// The sample the sink prerolled on (the picture where a paused pipeline stands), waiting up to
    /// <paramref name="timeout"/>; each preroll is given once. Null if there is none.
    /// </summary>
    [LibraryImport(Library)]
    public static partial nint gst_app_sink_try_pull_preroll(nint sink, ulong timeout);

    /// <summary>The next sample, waiting for it; null at the end of the stream or once the sink stops.</summary>
    [LibraryImport(Library)]
    public static partial nint gst_app_sink_pull_sample(nint sink);

    /// <summary>
    /// Has the sink call <paramref name="callbacks"/> (copied) on its streaming thread, with <paramref name="userData"/>,
    /// which <paramref name="destroy"/> lets go of once the callbacks are replaced or the sink is finalized.
    /// </summary>
    [LibraryImport(Library)]
    public static partial void gst_app_sink_set_callbacks(nint sink, AppSinkCallbacks* callbacks, nint userData, delegate* unmanaged<nint, void> destroy);

    /// <summary>
    /// Gives an <c>appsrc</c> its next buffer (taking it): <see cref="GStreamer.FlowOk"/>, or why it is no longer taken
    /// (<see cref="GStreamer.FlowFlushing"/> once the pipeline stops). One that blocks waits while its queue is full.
    /// </summary>
    [LibraryImport(Library)]
    public static partial int gst_app_src_push_buffer(nint source, nint buffer);

    /// <summary>Ends an <c>appsrc</c>'s stream, after what it was given.</summary>
    [LibraryImport(Library)]
    public static partial int gst_app_src_end_of_stream(nint source);

    /// <summary>How many bytes an <c>appsrc</c> holds that the pipeline hasn't taken.</summary>
    [LibraryImport(Library)]
    public static partial ulong gst_app_src_get_current_level_bytes(nint source);

    /// <summary>
    /// <c>GstAppSinkCallbacks</c>: <c>eos</c>, <c>new_preroll</c>, <c>new_sample</c>, then what later versions added
    /// (<c>new_event</c>, <c>propose_allocation</c>) in the padding, seven pointers in all; null ones aren't called.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct AppSinkCallbacks
    {
        public delegate* unmanaged<nint, nint, void> Eos;
        public delegate* unmanaged<nint, nint, int> NewPreroll;
        public delegate* unmanaged<nint, nint, int> NewSample;
        public nint NewEvent;
        public nint ProposeAllocation;
        public nint Reserved0;
        public nint Reserved1;
    }
}
