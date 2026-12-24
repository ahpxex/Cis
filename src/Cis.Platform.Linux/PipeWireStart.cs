using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Cis.Interop.Linux;

namespace Cis.Platform.Linux;

/// <summary>
/// Plays a pipeline whose source is PipeWire's, holding the source's streaming thread back until the thread that changes
/// its state waits for it.
/// </summary>
/// <remarks>
/// A workaround for GStreamer's plugin, from 1.4 on (<c>gstpipewiresrc.c</c>, still so in PipeWire's development branch
/// in December 2026): as the source is paused, its streaming thread connects and says that it started, for which the
/// thread that pauses it then waits. Where the first was done before the second came to wait (4 times in 100 on a busy
/// computer), that start is taken for an earlier one: it waits 30 seconds for another, and fails. The streaming thread
/// begins with an event, before it connects: there it waits until the other sleeps, which it does nowhere before.
/// </remarks>
internal sealed unsafe class PipeWireStart
{
    // Should the other thread never be seen asleep, the source starts as it would have.
    private static readonly TimeSpan s_longest = TimeSpan.FromSeconds(1);

    private readonly int _thread = Libc.gettid();
    private volatile bool _returned;

    /// <summary>Has <paramref name="pipeline"/> play, with <paramref name="source"/> in it, of whatever kind; what <c>gst_element_set_state</c> answers.</summary>
    public static int Play(nint pipeline, nint source)
    {
        var start = new PipeWireStart();
        if (Gst.IsPipeWireSource(source))
        {
            nint pad;
            fixed (byte* name = "src"u8) pad = GStreamer.gst_element_get_static_pad(source, name);
            if (pad != 0)
            {
                // It goes with its first event, or with the pad.
                _ = GStreamer.gst_pad_add_probe(pad, GStreamer.PadProbeTypeEventDownstream, &Pass, GCHandle.ToIntPtr(GCHandle.Alloc(start)), &FreeHandle);
                GStreamer.gst_object_unref(pad);
            }
        }
        try
        {
            return GStreamer.gst_element_set_state(pipeline, GStreamer.StatePlaying);
        }
        finally
        {
            start._returned = true;
        }
    }

    // On the streaming thread.
    private void WaitForTheOther()
    {
        if (Libc.gettid() == _thread) return;
        var waited = Stopwatch.StartNew();
        // Twice in a row: a lock may keep it for a moment on its way.
        for (var seen = 0; seen < 2 && !_returned && waited.Elapsed < s_longest; Thread.Sleep(1)) seen = IsAsleep(_thread) ? seen + 1 : 0;
    }

    private static bool IsAsleep(int thread)
    {
        try
        {
            // The state comes after the name, which is in parentheses and may hold any.
            var stat = File.ReadAllText(string.Create(CultureInfo.InvariantCulture, $"/proc/self/task/{thread}/stat"));
            var name = stat.LastIndexOf(')');
            return name + 2 < stat.Length && stat[name + 2] == 'S';
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // The thread ended: nobody waits.
            return true;
        }
    }

    [UnmanagedCallersOnly]
    private static int Pass(nint pad, GStreamer.PadProbeInfo* info, nint self)
    {
        try
        {
            ((PipeWireStart)GCHandle.FromIntPtr(self).Target!).WaitForTheOther();
        }
        catch (Exception e)
        {
            LinuxPlatform.ReportFailure(e);
        }
        return GStreamer.PadProbeRemove;
    }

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
