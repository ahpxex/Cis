using Cis.Interop.Linux;

namespace Cis.Platform.Linux.Tests;

/// <summary>
/// That every source of PipeWire's a pipeline of Cis's reads copies what it gives (<see cref="Gst.CopyWhatItGives"/>):
/// one that lends PipeWire's memory ends the app when the other end goes while a picture is being read.
/// </summary>
public sealed class PipeWireSourceTests
{
    [Fact]
    public void A_source_a_description_names_copies()
    {
        RequirePlugin();
        var pipeline = Gst.ParsePipeline($"{Gst.PipeWireSource} name=source ! fakesink");
        var source = Gst.ByName(pipeline, "source"u8);
        Assert.Equal(1, GLib.GetInt(source, "always-copy"u8));
        GStreamer.gst_object_unref(source);
        GStreamer.gst_object_unref(pipeline);
    }

    /// <summary>A camera's source, which the device monitor makes, is added; the microphone's is chosen within <c>autoaudiosrc</c>, a bin.</summary>
    [Fact]
    public void A_source_that_joins_a_pipeline_later_copies_also_in_a_bin_of_it()
    {
        RequirePlugin();
        var pipeline = Gst.ParsePipeline("videotestsrc ! fakesink");
        var added = Gst.Make("pipewiresrc");
        Assert.Equal(0, GLib.GetInt(added, "always-copy"u8));
        Assert.NotEqual(0, GStreamer.gst_bin_add(pipeline, added));
        Assert.Equal(1, GLib.GetInt(added, "always-copy"u8));

        var bin = Gst.Make("bin");
        Assert.NotEqual(0, GStreamer.gst_bin_add(pipeline, bin));
        var nested = Gst.Make("pipewiresrc");
        Assert.NotEqual(0, GStreamer.gst_bin_add(bin, nested));
        Assert.Equal(1, GLib.GetInt(nested, "always-copy"u8));

        GStreamer.gst_object_unref(nested);
        GStreamer.gst_object_unref(bin);
        GStreamer.gst_object_unref(added);
        GStreamer.gst_object_unref(pipeline);
    }

    private static void RequirePlugin()
    {
        if (!GStreamer.TryInitialize(out var why)) Assert.Skip(why!);
        if (!Gst.HasElement("pipewiresrc")) Assert.Skip("GStreamer's PipeWire plugin isn't installed");
    }
}
