using Cis.Graphics;
using Cis.Interop.ObjC;

namespace Cis.Platform.MacOS.Tests;

/// <summary>
/// The parts of capturing the screens that capture nothing: the pixels the system hands over made into a bitmap's,
/// the sizes asked for, and what the system's errors mean. Nothing here calls ScreenCaptureKit, so the system asks the
/// user nothing and nothing of the screens is read.
/// </summary>
public sealed class ScreenCaptureTests
{
    // A BGRA pixel buffer of width × height pixels in rows of stride bytes: pixel (x, y) is B = x, G = y, R = x + y,
    // A = 255 - x, and the padding past each row's pixels is 0xEE.
    private static byte[] Bgra(int width, int height, int stride)
    {
        var buffer = new byte[stride * height];
        buffer.AsSpan().Fill(0xEE);
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var i = (y * stride) + (x * 4);
                buffer[i] = (byte)x;
                buffer[i + 1] = (byte)y;
                buffer[i + 2] = (byte)(x + y);
                buffer[i + 3] = (byte)(255 - x);
            }
        }
        return buffer;
    }

    [Theory]
    [InlineData(1, 1, 4)]
    [InlineData(3, 2, 12)]
    [InlineData(37, 5, 160)]
    [InlineData(64, 3, 256)]
    public void Bgra_rows_with_padding_become_rgba_rows_of_the_frames_width(int width, int height, int stride)
    {
        var source = Bgra(width, height, stride);
        var frame = new byte[width * height * 4];
        ScreenPixels.BgraToRgba(source, width, height, stride, frame, width, height);
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var i = ((y * width) + x) * 4;
                Assert.Equal(((byte)(x + y), (byte)y, (byte)x, (byte)(255 - x)), (frame[i], frame[i + 1], frame[i + 2], frame[i + 3]));
            }
        }
    }

    [Fact]
    public void A_buffer_smaller_than_the_frame_leaves_the_rest_clear_and_a_larger_one_is_cut()
    {
        var small = Bgra(2, 2, 8);
        var frame = new byte[3 * 3 * 4];
        frame.AsSpan().Fill(0x55);
        ScreenPixels.BgraToRgba(small, 2, 2, 8, frame, 3, 3);
        Assert.Equal((byte)1, frame[(((1 * 3) + 1) * 4) + 1]);
        Assert.All(frame.AsSpan((2 * 3 * 4)..).ToArray(), b => Assert.Equal(0, b));
        Assert.All(frame.AsSpan(8, 4).ToArray(), b => Assert.Equal(0, b));

        var large = Bgra(5, 4, 20);
        var cut = new byte[2 * 2 * 4];
        ScreenPixels.BgraToRgba(large, 5, 4, 20, cut, 2, 2);
        Assert.Equal(((byte)2, (byte)1, (byte)1, (byte)254), (cut[12], cut[13], cut[14], cut[15]));

        Assert.Throws<ArgumentException>(() => ScreenPixels.BgraToRgba(large, 5, 4, 20, new byte[3], 2, 2));
        Assert.Throws<ArgumentException>(() => ScreenPixels.BgraToRgba(large.AsSpan(0, 40), 5, 4, 20, cut, 2, 2));
        Assert.Throws<ArgumentOutOfRangeException>(() => ScreenPixels.BgraToRgba(large, 5, 4, 16, cut, 2, 2));
    }

    [Fact]
    public void An_image_coregraphics_hands_over_becomes_the_same_premultiplied_rgba()
    {
        var rgba = new byte[] { 255, 0, 0, 255, 0, 128, 0, 128, 10, 20, 30, 255, 0, 0, 0, 0, 1, 2, 3, 4, 40, 50, 60, 70 };
        var original = new Bitmap(3, 2, rgba);
        var image = Images.CreateCGImage(original);
        try
        {
            var back = MacScreenCapture.BitmapOf(image);
            Assert.Equal((3, 2), (back.Width, back.Height));
            Assert.Equal(rgba, back.Pixels.ToArray());
        }
        finally
        {
            Native.CGImageRelease(image);
        }
    }

    [Theory]
    [InlineData(1440, 900, 2, null, null, 2880, 1800)]
    [InlineData(1440, 900, 2, 1280, null, 1280, 800)]
    [InlineData(800, 600, 1, 4000, 300, 400, 300)]
    [InlineData(0.4f, 0.4f, 1, null, null, 1, 1)]
    public void The_pixels_captured_are_the_points_at_the_scale_within_the_largest_size(float width, float height, float scale, int? maxWidth, int? maxHeight,
        int expectedWidth, int expectedHeight) =>
        Assert.Equal((expectedWidth, expectedHeight),
            MacScreenCapture.PixelSizeOf(new Size(width, height), scale, new CaptureOptions { MaxWidth = maxWidth, MaxHeight = maxHeight }));

    [Theory]
    [InlineData(-3801, true, RecordingEndReason.PermissionRevoked)]
    [InlineData(-3815, true, RecordingEndReason.SourceClosed)]
    [InlineData(-3813, true, RecordingEndReason.SourceClosed)]
    [InlineData(-3814, true, RecordingEndReason.SourceClosed)]
    [InlineData(-3817, true, RecordingEndReason.StoppedByUser)]
    [InlineData(-3821, true, RecordingEndReason.Failed)]
    [InlineData(-3811, true, RecordingEndReason.Failed)]
    [InlineData(-3817, false, RecordingEndReason.PermissionRevoked)]
    public void A_stream_stopping_with_an_error_ends_the_recording_for_what_it_means(long code, bool allowed, RecordingEndReason expected) =>
        Assert.Equal(expected, MacScreenCapture.EndReasonOf(code, allowed));

    [Fact]
    public void A_capture_failing_says_whether_the_permission_is_missing_or_the_source_is_gone()
    {
        var window = new CaptureWindow("42", new Rect(0, 0, 10, 10), 2, "", "App", "", 1, IsOwn: false);
        Assert.Equal(PermissionKind.ScreenRecording,
            Assert.IsType<PermissionRequiredException>(MacScreenCapture.FailureOf(-3801, "declined", window, allowed: true)).Permission);
        Assert.IsType<PermissionRequiredException>(MacScreenCapture.FailureOf(-3811, "internal", window, allowed: false));
        Assert.Same(window, Assert.IsType<CaptureSourceGoneException>(MacScreenCapture.FailureOf(-3815, "no source", window, allowed: true)).CaptureSource);
        var other = Assert.IsType<InvalidOperationException>(MacScreenCapture.FailureOf(-3802, "Failed to start", window, allowed: true));
        Assert.Contains("Failed to start (-3802)", other.Message, StringComparison.Ordinal);
        // Listing has no source to be gone.
        Assert.IsType<InvalidOperationException>(MacScreenCapture.FailureOf(-3815, "no source", null, allowed: true));
    }

    [Fact]
    public void A_cmtime_reads_as_its_seconds()
    {
        Assert.Equal(TimeSpan.FromMilliseconds(1500), new CMTime(3, 2).ToTimeSpan());
        Assert.InRange(new CMTime(1000, 30000).ToTimeSpan().Ticks, (TimeSpan.TicksPerSecond / 30) - 1, (TimeSpan.TicksPerSecond / 30) + 1);
        Assert.Equal(TimeSpan.Zero, default(CMTime).ToTimeSpan());
    }

    [Fact]
    public void The_streams_output_class_answers_the_streams_output_and_delegate_methods()
    {
        // Loading ScreenCaptureKit and registering the class call nothing of it: the system asks nothing.
        var output = MacScreenCapture.OutputClass;
        var conforms = Sel.Get("conformsToProtocol:");
        foreach (var name in new[] { "SCStreamOutput", "SCStreamDelegate" })
        {
            // Where the runtime has the protocol (something referred to it), the class declares it.
            var protocol = ObjCRuntime.objc_getProtocol(name);
            if (protocol != 0) Assert.True(Msg.SendBool(output.Handle, conforms, protocol), name);
        }
        Assert.True(Msg.SendBool(output.Handle, Sel.Get("instancesRespondToSelector:"), Sel.Get("stream:didOutputSampleBuffer:ofType:")));
        Assert.True(Msg.SendBool(output.Handle, Sel.Get("instancesRespondToSelector:"), Sel.Get("stream:didStopWithError:")));
    }

    [Fact]
    public void Screen_capture_is_had_from_macos_14()
    {
        Assert.Equal(OperatingSystem.IsMacOSVersionAtLeast(14), MacScreenCapture.IsSupported);
        Assert.True(Enum.IsDefined(MacPermissions.Read(PermissionKind.ScreenRecording)));
    }
}
