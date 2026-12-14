using System.Runtime.CompilerServices;
using Cis.Graphics;
using Cis.Interop.ObjC;

namespace Cis.Platform.MacOS.Tests;

/// <summary>
/// The parts of the AVFoundation backend that need no media playing: CoreMedia's times, the state a player goes to as
/// its item's status changes, how the system's errors read, and pictures copied out of CoreVideo pixel buffers made
/// here. Playing a real clip is the window tests' (it needs the main thread's run loop).
/// </summary>
public sealed unsafe class MediaTests
{
    [Fact]
    public void A_CMTime_is_laid_out_as_CoreMedia_has_it()
    {
        // CMTime.h packs it to 4 bytes: value, timescale, flags, epoch.
        Assert.Equal(24, Unsafe.SizeOf<CMTime>());
        var time = new CMTime(1, 2, 3, 4);
        var bytes = new ReadOnlySpan<byte>(&time, 24);
        Assert.Equal(1, BitConverter.ToInt64(bytes[..8]));
        Assert.Equal(2, BitConverter.ToInt32(bytes[8..12]));
        Assert.Equal(3u, BitConverter.ToUInt32(bytes[12..16]));
        Assert.Equal(4, BitConverter.ToInt64(bytes[16..]));
    }

    [Fact]
    public void Only_a_numeric_CMTime_is_a_time()
    {
        Assert.Equal(TimeSpan.FromSeconds(2.5), new CMTime(5, 2).ToTimeSpan());
        // 29.97 frames a second: 33.3666… ms, to whole ticks.
        Assert.Equal(TimeSpan.FromTicks(333_666), new CMTime(1001, 30000).ToTimeSpan());
        Assert.Equal(TimeSpan.Zero, CMTime.Zero.ToTimeSpan());
        Assert.Null(CMTime.Invalid.ToTimeSpan());
        // A live stream's duration.
        var indefinite = new CMTime(0, 0, CMTime.FlagValid | CMTime.FlagIndefinite);
        Assert.True(indefinite.IsIndefinite);
        Assert.Null(indefinite.ToTimeSpan());
        Assert.Null(new CMTime(0, 0, CMTime.FlagValid | CMTime.FlagPositiveInfinity).ToTimeSpan());
        // Hours at a nanosecond timescale don't overflow.
        Assert.Equal(TimeSpan.FromHours(30), new CMTime(30L * 3600 * 1_000_000_000, CMTime.NanosecondTimescale).ToTimeSpan());
    }

    [Fact]
    public void A_time_goes_to_CoreMedia_and_back_unchanged()
    {
        foreach (var time in (ReadOnlySpan<TimeSpan>)[TimeSpan.Zero, TimeSpan.FromSeconds(2.5), TimeSpan.FromTicks(1), TimeSpan.FromHours(100) + TimeSpan.FromTicks(7)])
            Assert.Equal(time, CMTime.From(time).ToTimeSpan());
    }

    [Theory]
    [InlineData(0, MediaState.Loading, false, MediaState.Loading)]
    [InlineData(1, MediaState.Loading, false, MediaState.Ready)]
    [InlineData(1, MediaState.Loading, true, MediaState.Playing)]
    [InlineData(1, MediaState.Paused, true, MediaState.Paused)]
    [InlineData(1, MediaState.Playing, false, MediaState.Playing)]
    [InlineData(2, MediaState.Loading, false, MediaState.Failed)]
    [InlineData(2, MediaState.Playing, false, MediaState.Failed)]
    [InlineData(2, MediaState.Idle, false, MediaState.Idle)]
    // AVPlayerItemStatus: unknown 0, ready to play 1, failed 2.
    public void The_items_status_moves_the_player(int status, MediaState state, bool playWhenReady, MediaState expected)
    {
        Assert.Equal((MacMediaPlayer.ItemStatusUnknown, MacMediaPlayer.ItemStatusReadyToPlay, MacMediaPlayer.ItemStatusFailed), (0, 1, 2));
        Assert.Equal(expected, MacMediaPlayer.StateAfter(status, state, playWhenReady));
    }

    [Theory]
    [InlineData("Cannot Open", "This media format is not supported.", "Cannot Open: This media format is not supported.")]
    [InlineData("The operation couldn't be completed.", null, "The operation couldn't be completed.")]
    [InlineData(null, "No camera.", "No camera.")]
    [InlineData("No camera is connected.", "No camera is connected.", "No camera is connected.")]
    [InlineData(" ", "", null)]
    public void An_errors_description_and_reason_read_as_one(string? description, string? reason, string? expected) =>
        Assert.Equal(expected, MacMedia.Join(description, reason));

    [Fact]
    public void Opaque_rows_are_copied_as_they_are_whatever_the_rows_padding()
    {
        const int Width = 37;
        const int Height = 3;
        const int Stride = (Width * 4) + 64;
        var source = new byte[Stride * Height];
        for (var y = 0; y < Height; y++)
        {
            for (var x = 0; x < Width; x++)
            {
                var i = (y * Stride) + (x * 4);
                (source[i], source[i + 1], source[i + 2], source[i + 3]) = ((byte)x, (byte)y, (byte)(x + y), 255);
            }
            // The padding at the end of each row is never read into the picture.
            source.AsSpan((y * Stride) + (Width * 4), Stride - (Width * 4)).Fill(0xAB);
        }
        var destination = new byte[Width * 4 * Height];
        MacVideo.Copy(source, Stride, destination, Width, Height, premultiplied: false);
        for (var y = 0; y < Height; y++)
            Assert.Equal(source.AsSpan(y * Stride, Width * 4), destination.AsSpan(y * Width * 4, Width * 4));
    }

    [Fact]
    public void Straight_alpha_is_premultiplied_rounding_to_the_nearest_unless_the_buffer_says_it_is_already()
    {
        byte[] row = [200, 100, 50, 128, 10, 20, 30, 255, 255, 255, 255, 0, 255, 128, 1, 1];
        var straight = new byte[row.Length];
        MacVideo.Copy(row, row.Length, straight, 4, 1, premultiplied: false);
        // 200 * 128 / 255 = 100.4, 100 * 128 / 255 = 50.2, 50 * 128 / 255 = 25.1; 255 * 1 / 255 = 1, 128 / 255 = 0.5.
        Assert.Equal([100, 50, 25, 128, 10, 20, 30, 255, 0, 0, 0, 0, 1, 1, 0, 1], straight);
        var premultiplied = new byte[row.Length];
        MacVideo.Copy(row, row.Length, premultiplied, 4, 1, premultiplied: true);
        Assert.Equal(row, premultiplied);
    }

    [Fact]
    public void Premultiplying_matches_the_exact_rounded_product_for_every_value_and_alpha()
    {
        var pixel = new byte[4];
        for (var alpha = 0; alpha < 256; alpha++)
        {
            for (var value = 0; value < 256; value++)
            {
                (pixel[0], pixel[1], pixel[2], pixel[3]) = ((byte)value, (byte)value, (byte)value, (byte)alpha);
                MacVideo.Premultiply(pixel);
                Assert.Equal((byte)Math.Round(value * alpha / 255.0, MidpointRounding.AwayFromZero), pixel[0]);
            }
        }
    }

    [Fact]
    public void A_row_is_opaque_only_if_every_pixel_is_wherever_the_transparent_one_is()
    {
        for (var width = 1; width < 70; width++)
        {
            var row = new byte[width * 4];
            for (var i = 3; i < row.Length; i += 4) row[i] = 255;
            Assert.True(MacVideo.IsOpaque(row));
            for (var x = 0; x < width; x++)
            {
                row[(x * 4) + 3] = 254;
                Assert.False(MacVideo.IsOpaque(row), $"pixel {x} of {width}");
                row[(x * 4) + 3] = 255;
            }
        }
    }

    [Fact]
    public void A_CoreVideo_pixel_buffer_is_written_into_a_surface_premultiplied_and_with_its_time()
    {
        var buffer = CreateBuffer(5, 2, (x, y) => ((byte)(x * 40), (byte)(y * 100), 60, x == 4 ? (byte)51 : (byte)255));
        try
        {
            var surface = new VideoSurface();
            Assert.True(MacVideo.Write(surface, buffer, TimeSpan.FromSeconds(1.5)));
            var frame = surface.Acquire();
            Assert.NotNull(frame);
            Assert.Equal((5, 2, 20), (frame.Width, frame.Height, frame.Stride));
            Assert.Equal(TimeSpan.FromSeconds(1.5), frame.Timestamp);
            // B, G, R, A: the opaque pixels as they were, the last of each row (alpha 51) premultiplied.
            Assert.Equal([120, 100, 60, 255], frame.Pixels.Slice(20 + 12, 4).ToArray());
            Assert.Equal([32, 20, 12, 51], frame.Pixels.Slice(20 + 16, 4).ToArray());

            // Said to be premultiplied already, it is copied as it is.
            var key = CoreMedia.CoreVideoConstant("kCVImageBufferAlphaChannelModeKey");
            CoreMedia.CVBufferSetAttachment(buffer, key, CoreMedia.CoreVideoConstant("kCVImageBufferAlphaChannelMode_PremultipliedAlpha"), 1);
            Assert.True(MacVideo.Write(surface, buffer, TimeSpan.FromSeconds(2)));
            Assert.True(surface.Version > 1);
        }
        finally
        {
            CoreMedia.CVBufferRelease(buffer);
        }
    }

    [Fact]
    public void A_pixel_buffer_of_another_format_is_left_alone()
    {
        nint buffer = 0;
        // kCVPixelFormatType_32ARGB.
        Assert.Equal(0, CoreMedia.CVPixelBufferCreate(0, 4, 4, 0x20, 0, &buffer));
        try
        {
            var surface = new VideoSurface();
            Assert.False(MacVideo.Write(surface, buffer, TimeSpan.Zero));
            Assert.False(surface.HasFrame);
        }
        finally
        {
            CoreMedia.CVBufferRelease(buffer);
        }
    }

    [Fact]
    public void Only_a_granted_camera_or_microphone_may_be_used_and_the_rest_says_what_to_do()
    {
        foreach (var permission in new[] { PermissionKind.Camera, PermissionKind.Microphone })
        {
            MacMedia.Authorize(PermissionStatus.Granted, permission);
            var what = permission == PermissionKind.Camera ? "camera" : "microphone";
            Assert.Contains("ask first", Assert.Throws<UnauthorizedAccessException>(() => MacMedia.Authorize(PermissionStatus.NotDetermined, permission)).Message,
                StringComparison.Ordinal);
            Assert.Contains($"refused the app the {what}", Assert.Throws<UnauthorizedAccessException>(() => MacMedia.Authorize(PermissionStatus.Denied, permission)).Message,
                StringComparison.Ordinal);
            Assert.Contains("policy", Assert.Throws<UnauthorizedAccessException>(() => MacMedia.Authorize(PermissionStatus.Restricted, permission)).Message,
                StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Cameras_are_listed_built_in_first_without_asking_anything()
    {
        var before = MacPermissions.Read(PermissionKind.Camera);
        // Listing the devices opens none: the system asks only when a device input is made.
        var cameras = MacCameraSession.Discover();
        Assert.Equal(cameras.Count, cameras.Select(camera => camera.Id).Distinct().Count());
        Assert.All(cameras, camera => Assert.False(string.IsNullOrWhiteSpace(camera.Name)));
        Assert.Equal(cameras.OrderBy(camera => camera.IsExternal), cameras);
        Assert.Equal(before, MacPermissions.Read(PermissionKind.Camera));

        CameraDevice[] given = [new("usb", "USB Camera", true), new("built-in", "FaceTime HD Camera", false), new("phone", "iPhone Camera", true)];
        Assert.Equal(["built-in", "usb", "phone"], MacCameraSession.BuiltInFirst(given).Select(camera => camera.Id));
    }

    [Fact]
    public void The_recorders_settings_are_the_sdks_values()
    {
        // CoreAudioBaseTypes.h: kAudioFormatMPEG4AAC = 'aac ', a four-character code read big-endian.
        Assert.Equal(MacAudioRecorder.FormatMpeg4Aac, System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian("aac "u8));
        // AVAudioSettings.h: AVAudioQualityHigh = 0x60.
        Assert.Equal(0x60, MacAudioRecorder.QualityHigh);
        Assert.Equal(44_100, MacAudioRecorder.SampleRate);
    }

    [Theory]
    [InlineData(-20f, -12f, -20f, -12f)]
    [InlineData(0f, 3f, 0f, 0f)]
    [InlineData(-200f, -170f, -160f, -160f)]
    [InlineData(float.NaN, float.NegativeInfinity, -160f, -160f)]
    public void A_meters_powers_read_as_a_level_within_silence_and_full_scale(float average, float peak, float expectedAverage, float expectedPeak) =>
        Assert.Equal(new AudioLevel(expectedAverage, expectedPeak), MacAudioRecorder.Meter(average, peak));

    [Fact]
    public void The_camera_and_recorder_delegates_register_and_the_constants_they_read_are_there()
    {
        // What opening a camera or starting a recording reads besides the device, which no test opens: the delegates'
        // classes (each adopting its AVFoundation protocol) and the exported names of notifications, keys and settings.
        Assert.NotEqual(0, MacCameraSession.DelegateClass.Handle);
        Assert.NotEqual(0, MacAudioRecorder.DelegateClass.Handle);
        Assert.NotEqual(0, ObjCRuntime.objc_getProtocol("AVCaptureVideoDataOutputSampleBufferDelegate"));
        foreach (var name in new[]
        {
            "AVCaptureSessionRuntimeErrorNotification", "AVCaptureSessionErrorKey", "AVCaptureDeviceWasDisconnectedNotification",
            "AVCaptureDeviceTypeBuiltInWideAngleCamera", "AVMediaTypeVideo",
        })
        {
            Assert.True(Frameworks.ReadPointerConstant(Frameworks.AVFoundationHandle, name) != 0, name);
        }
        foreach (var name in new[] { "AVFormatIDKey", "AVSampleRateKey", "AVNumberOfChannelsKey", "AVEncoderAudioQualityKey" })
        {
            Assert.True(Frameworks.ReadPointerConstant(Frameworks.AVFAudioHandle, name) != 0, name);
        }
        Assert.NotEqual(0, CoreMedia.CoreVideoConstant("kCVPixelBufferPixelFormatTypeKey"));
        foreach (var name in new[] { "AVCaptureDevice", "AVCaptureDeviceInput", "AVCaptureSession", "AVCaptureVideoDataOutput", "AVCaptureDeviceDiscoverySession", "AVAudioRecorder" })
        {
            Assert.True(ObjCRuntime.GetClass(name) != 0, name);
        }
    }

    private static nint CreateBuffer(int width, int height, Func<int, int, (byte B, byte G, byte R, byte A)> pixel)
    {
        nint buffer = 0;
        Assert.Equal(0, CoreMedia.CVPixelBufferCreate(0, (nuint)width, (nuint)height, CoreMedia.PixelFormat32Bgra, 0, &buffer));
        Assert.Equal(0, CoreMedia.CVPixelBufferLockBaseAddress(buffer, 0));
        var stride = (int)CoreMedia.CVPixelBufferGetBytesPerRow(buffer);
        var pixels = (byte*)CoreMedia.CVPixelBufferGetBaseAddress(buffer);
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var (b, g, r, a) = pixel(x, y);
                var p = pixels + (y * stride) + (x * 4);
                (p[0], p[1], p[2], p[3]) = (b, g, r, a);
            }
        }
        Assert.Equal(0, CoreMedia.CVPixelBufferUnlockBaseAddress(buffer, 0));
        return buffer;
    }
}
