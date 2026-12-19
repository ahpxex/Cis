using Cis.Graphics;
using Cis.Interop.ObjC;

namespace Cis.Platform.MacOS.Tests;

/// <summary>
/// The parts of capturing the screens that capture nothing: an image CoreGraphics hands over made into a bitmap's, the
/// sizes asked for, and what the system's errors mean (the frames' BGRA is Cis.Graphics's <see cref="BgraPixels"/>,
/// tested there). Nothing here calls ScreenCaptureKit, so the system asks the user nothing and nothing of the screens
/// is read.
/// </summary>
public sealed class ScreenCaptureTests
{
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
