using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using Cis.Graphics;
using Cis.Interop.Linux;
using Path = System.IO.Path;

namespace Cis.Platform.Linux.Tests;

/// <summary>
/// The media through GStreamer (<see cref="LinuxMedia"/>), on a UI thread of the tests' own: the gallery's clip
/// (<c>sample.mp4</c>: 3 s of 320×180 H.264, no audio track) plays into a video surface as a view drawing it would, a
/// file that isn't media fails with GStreamer's reason, a sound plays muted to its end without a picture; a camera
/// session and recordings run on sources standing for the devices (the clip, a test tone), so nothing turns a camera or
/// microphone on, and are refused while the permission read is forced to anything but granted. Besides, what needs no
/// media playing: pictures copied premultiplied, which cameras are built in (on a kernel tree made here), and the
/// structure fields read at the 1.x ABI's offsets, checked against GStreamer's own accessors.
/// </summary>
/// <remarks>
/// Where GStreamer or a plugin a test needs isn't installed, the test is skipped, unless <c>CIS_REQUIRE_GSTREAMER=1</c>
/// (CI's Linux job, which installs them) makes it fail.
/// </remarks>
public sealed class MediaTests
{
    private static readonly TimeSpan s_patience = TimeSpan.FromSeconds(10 * WaitScale);

    // The decoders of H.264 GStreamer may have, any of which plays the clip.
    private static readonly string[] s_h264Decoders = ["avdec_h264", "openh264dec", "v4l2slh264dec", "vah264dec"];

    private static string SampleClip => Path.Combine(AppContext.BaseDirectory, "sample.mp4");

    // ---- pictures --------------------------------------------------------------------------------------------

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
            source.AsSpan((y * Stride) + (Width * 4), Stride - (Width * 4)).Fill(0xAB);
        }
        var destination = new byte[Width * 4 * Height];
        LinuxVideo.Copy(source, Stride, destination, Width, Height);
        for (var y = 0; y < Height; y++)
            Assert.Equal(source.AsSpan(y * Stride, Width * 4), destination.AsSpan(y * Width * 4, Width * 4));
    }

    [Fact]
    public void Straight_alpha_is_premultiplied_rounding_to_the_nearest()
    {
        // GStreamer's BGRA is straight alpha: a clip with an alpha channel (VP8's, ProRes 4444) arrives so.
        byte[] row = [200, 100, 50, 128, 10, 20, 30, 255, 255, 255, 255, 0, 255, 128, 1, 1];
        var copied = new byte[row.Length];
        LinuxVideo.Copy(row, row.Length, copied, 4, 1);
        Assert.Equal([100, 50, 25, 128, 10, 20, 30, 255, 0, 0, 0, 0, 1, 1, 0, 1], copied);

        var pixel = new byte[4];
        for (var alpha = 0; alpha < 256; alpha++)
        {
            for (var value = 0; value < 256; value++)
            {
                (pixel[0], pixel[1], pixel[2], pixel[3]) = ((byte)value, (byte)value, (byte)value, (byte)alpha);
                LinuxVideo.Premultiply(pixel);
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
            Assert.True(LinuxVideo.IsOpaque(row));
            for (var x = 0; x < width; x++)
            {
                row[(x * 4) + 3] = 254;
                Assert.False(LinuxVideo.IsOpaque(row), $"pixel {x} of {width}");
                row[(x * 4) + 3] = 255;
            }
        }
    }

    [Fact]
    public unsafe void A_sample_is_written_into_a_surface_with_its_stream_time_and_size()
    {
        RequireGStreamer("videotestsrc", "appsink");
        // Ten pictures a second: the second's buffer starts at a tenth of a second and lasts one.
        var pipeline = Gst.ParsePipeline(
            "videotestsrc num-buffers=2 pattern=red ! video/x-raw,format=BGRA,width=8,height=4,framerate=10/1 ! appsink name=sink sync=false");
        var sink = Gst.ByName(pipeline, "sink"u8);
        try
        {
            Assert.NotEqual(GStreamer.StateChangeFailure, GStreamer.gst_element_set_state(pipeline, GStreamer.StatePlaying));
            var first = GStreamerApp.gst_app_sink_pull_sample(sink);
            var second = GStreamerApp.gst_app_sink_pull_sample(sink);
            Assert.NotEqual(0, first);
            Assert.NotEqual(0, second);
            try
            {
                var buffer = GStreamer.gst_sample_get_buffer(second);
                var header = GStreamer.BufferHeader(buffer);
                Assert.Equal((ulong)(GStreamer.Second / 10), header->Pts);
                Assert.Equal((ulong)(GStreamer.Second / 10), header->Duration);

                GStreamer.MapInfo map;
                Assert.NotEqual(0, GStreamer.gst_buffer_map(buffer, &map, GStreamer.MapRead));
                try
                {
                    Assert.Equal((nuint)(8 * 4 * 4), map.Size);
                    Assert.Equal(GStreamer.gst_buffer_get_size(buffer), map.Size);
                    // Red, opaque: B, G, R, A.
                    Assert.Equal([0, 0, 255, 255], new ReadOnlySpan<byte>(map.Data, 4).ToArray());
                }
                finally
                {
                    GStreamer.gst_buffer_unmap(buffer, &map);
                }

                var surface = new VideoSurface();
                Assert.Equal((8, 4), LinuxVideo.SizeOf(second));
                Assert.Equal((8, 4), LinuxVideo.Write(surface, second));
                var frame = surface.Acquire();
                Assert.NotNull(frame);
                Assert.Equal((8, 4, 32), (frame.Width, frame.Height, frame.Stride));
                Assert.Equal(TimeSpan.FromSeconds(0.1), frame.Timestamp);
                Assert.Equal(Color.FromRgba(255, 0, 0, 255), frame.GetPixel(7, 3));
                ReleaseFrame(frame);
            }
            finally
            {
                GStreamer.gst_mini_object_unref(first);
                GStreamer.gst_mini_object_unref(second);
            }
        }
        finally
        {
            _ = GStreamer.gst_element_set_state(pipeline, GStreamer.StateNull);
            GStreamer.gst_object_unref(sink);
            GStreamer.gst_object_unref(pipeline);
        }
    }

    [Fact]
    public unsafe void A_messages_fields_read_at_the_abis_offsets_are_what_gstreamers_accessors_say()
    {
        RequireGStreamer();
        var pipeline = Gst.ParsePipeline("fakesrc ! fakesink");
        try
        {
            nint message;
            fixed (byte* name = "cis-test"u8)
            {
                message = GStreamer.gst_message_new_application(pipeline, GStreamer.gst_structure_new_empty(name));
            }
            try
            {
                Assert.Equal(GStreamer.MessageApplication, GStreamer.MessageType(message));
                Assert.Equal(pipeline, GStreamer.MessageSource(message));
                var fields = (GStreamer.Message*)message;
                Assert.Equal(GStreamer.gst_message_get_seqnum(message), fields->Seqnum);
                Assert.Equal(GStreamer.ClockTimeNone, fields->Timestamp);
                Assert.True(Gst.HasName(GStreamer.gst_message_get_structure(message), "cis-test"u8));
            }
            finally
            {
                GStreamer.gst_mini_object_unref(message);
            }
        }
        finally
        {
            GStreamer.gst_object_unref(pipeline);
        }
    }

    [Fact]
    public void Times_go_to_nanoseconds_and_back_unchanged()
    {
        foreach (var time in (ReadOnlySpan<TimeSpan>)[TimeSpan.Zero, TimeSpan.FromSeconds(2.5), TimeSpan.FromTicks(1), TimeSpan.FromHours(100) + TimeSpan.FromTicks(7)])
            Assert.Equal(time, Gst.FromNanoseconds(Gst.ToNanoseconds(time)));
    }

    // ---- cameras ---------------------------------------------------------------------------------------------

    [Fact]
    public void Built_in_cameras_come_first_in_the_order_given()
    {
        CameraDevice usb = new("a", "USB", true), front = new("b", "Front", false), phone = new("c", "Phone", true), rear = new("d", "Rear", false);
        Assert.Equal([front, rear, usb, phone], LinuxCameras.BuiltInFirst([usb, front, phone, rear]));
    }

    [Fact]
    public void A_camera_is_known_by_its_pipewire_node_else_its_device()
    {
        Dictionary<string, string> pipewire = new() { ["node.name"] = "v4l2_input.platform-xhci", ["api.v4l2.path"] = "/dev/video0", ["object.path"] = "v4l2:/dev/video0" };
        Assert.Equal("v4l2_input.platform-xhci", LinuxCameras.Id(pipewire.GetValueOrDefault));
        Dictionary<string, string> v4l2 = new() { ["device.path"] = "/dev/video2" };
        Assert.Equal("/dev/video2", LinuxCameras.Id(v4l2.GetValueOrDefault));
        Assert.Null(LinuxCameras.Id(new Dictionary<string, string>().GetValueOrDefault));
    }

    [Fact]
    public void Libcameras_location_says_whether_a_camera_is_built_in()
    {
        var sysfs = Path.Combine(Path.GetTempPath(), $"cis-no-sysfs-{Guid.NewGuid():N}");
        Assert.False(LinuxCameras.IsExternal(new Dictionary<string, string> { ["api.libcamera.location"] = "front" }.GetValueOrDefault, sysfs));
        Assert.False(LinuxCameras.IsExternal(new Dictionary<string, string> { ["api.libcamera.location"] = "back" }.GetValueOrDefault, sysfs));
        Assert.True(LinuxCameras.IsExternal(new Dictionary<string, string> { ["api.libcamera.location"] = "external" }.GetValueOrDefault, sysfs));
        // Nothing to go by: plugged in, as on Windows.
        Assert.True(LinuxCameras.IsExternal(new Dictionary<string, string>().GetValueOrDefault, sysfs));
        Assert.True(LinuxCameras.IsExternal(new Dictionary<string, string> { ["device.path"] = "/dev/video0" }.GetValueOrDefault, sysfs));
    }

    [Fact]
    public void The_kernel_says_whether_a_video_device_is_on_a_port_built_in()
    {
        // A kernel tree as sysfs lays it out: class/video4linux/videoN/device links to the device, under /sys/devices.
        var sysfs = Directory.CreateTempSubdirectory("cis-sysfs-").FullName;
        try
        {
            Device("video0", "pci0000:00/usb1/1-1", "removable");
            Device("video1", "pci0000:00/usb1/1-2", "fixed");
            Device("video2", "pci0000:00/usb1/1-3", "unknown");
            // A MIPI camera on the platform bus: nothing on its way is removable.
            Device("video3", "platform/soc/camera", null);
            Assert.True(LinuxCameras.IsExternalDevice(sysfs, "video0"));
            Assert.False(LinuxCameras.IsExternalDevice(sysfs, "video1"));
            Assert.True(LinuxCameras.IsExternalDevice(sysfs, "video2"));
            Assert.False(LinuxCameras.IsExternalDevice(sysfs, "video3"));
            Assert.Null(LinuxCameras.IsExternalDevice(sysfs, "video9"));
            Assert.Null(LinuxCameras.IsExternalDevice(sysfs, "../video0"));

            Assert.False(LinuxCameras.IsExternal(new Dictionary<string, string> { ["api.v4l2.path"] = "/dev/video1" }.GetValueOrDefault, sysfs));
            Assert.True(LinuxCameras.IsExternal(new Dictionary<string, string> { ["device.path"] = "/dev/video0" }.GetValueOrDefault, sysfs));
        }
        finally
        {
            Directory.Delete(sysfs, recursive: true);
        }

        // The USB device has the removable attribute; its interface, which the video device hangs off, doesn't.
        void Device(string name, string port, string? removable)
        {
            var portPath = Path.Join(sysfs, "devices", port);
            var device = Path.Join(portPath, $"{Path.GetFileName(port)}:1.0", "video4linux", name);
            Directory.CreateDirectory(device);
            if (removable is not null) File.WriteAllText(Path.Join(portPath, "removable"), removable + "\n");
            var link = Path.Join(sysfs, "class", "video4linux", name);
            Directory.CreateDirectory(link);
            Directory.CreateSymbolicLink(Path.Join(link, "device"), Path.GetDirectoryName(Path.GetDirectoryName(device))!);
        }
    }

    [Fact]
    public void Cameras_are_listed_once_each_built_in_first()
    {
        RequireGStreamer();
        var cameras = LinuxCameras.Discover(portal: null, out _);
        Assert.Equal(cameras.Count, cameras.Select(camera => camera.Id).Distinct().Count());
        Assert.All(cameras, camera => Assert.False(string.IsNullOrWhiteSpace(camera.Name)));
        Assert.Equal(cameras.OrderBy(camera => camera.IsExternal), cameras);
    }

    [Theory]
    [InlineData(PermissionStatus.NotDetermined, "ask first")]
    [InlineData(PermissionStatus.Denied, "didn't allow the app")]
    [InlineData(PermissionStatus.Restricted, "policy")]
    public void A_device_not_allowed_is_refused_saying_why(PermissionStatus status, string says)
    {
        foreach (var permission in new[] { PermissionKind.Camera, PermissionKind.Microphone })
        {
            var refused = Assert.Throws<UnauthorizedAccessException>(() => LinuxMedia.Authorize(status, permission));
            Assert.Contains(says, refused.Message, StringComparison.Ordinal);
            Assert.Contains(permission == PermissionKind.Camera ? "camera" : "microphone", refused.Message, StringComparison.Ordinal);
            LinuxMedia.Authorize(PermissionStatus.Granted, permission);
        }
    }

    // ---- playing ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task The_clip_plays_pauses_seeks_and_ends_with_its_pictures()
    {
        RequireClip();
        using var ui = new UiThread();
        var media = CreateMedia(ui);
        var player = await ui.Run(media.CreatePlayer);
        try
        {
            var changes = 0;
            await ui.Run(() =>
            {
                player.IsMuted = true;
                player.Volume = 0;
                player.Changed += () => changes++;
                player.Open(new Uri(SampleClip));
                Assert.Equal(MediaState.Loading, player.State);
                Assert.NotNull(player.Source);
            });
            await Until(ui, () => player.State is not MediaState.Loading);
            await ui.Run(() =>
            {
                Assert.Equal(MediaState.Ready, player.State);
                Assert.True(player.Duration is { } duration && Math.Abs(duration.TotalSeconds - 3) < 0.05, $"it lasts three seconds: {player.Duration}");
                Assert.Equal((320, 180), player.VideoSize);
                Assert.True(changes > 0, "the app was told the player became ready");
            });

            // Before it plays, the first picture is brought in by the player itself.
            await Until(ui, () => player.Video.HasFrame);
            await ui.Run(() =>
            {
                var first = player.Video.Acquire();
                Assert.NotNull(first);
                Assert.Equal((320, 180), (first.Width, first.Height));
                Assert.Equal(TimeSpan.Zero, first.Timestamp);
                // The clip's first frame: a dark background, the blue circle at the right (as SampleVideo draws it).
                var background = first.GetPixel(4, 4);
                var circle = first.GetPixel(230, 80);
                Assert.True(background is { IsOpaque: true, R: < 0.3f, G: < 0.3f, B: < 0.35f }, $"the background is dark: {background}");
                Assert.True(circle.IsOpaque && circle.B > 0.7f && circle.B > circle.R + 0.25f, $"the circle is blue: {circle}");
                ReleaseFrame(first);
            });

            // A quarter of the speed: the three seconds last twelve, so that pauses come before the end.
            var version = await ui.Run(() =>
            {
                player.Rate = 0.25f;
                player.Play();
                Assert.Equal(MediaState.Playing, player.State);
                return player.Video.Version;
            });
            // As a view drawing the video does: each frame brings the surface up to the picture due.
            await Until(ui, () =>
            {
                player.UpdateVideo();
                return player.Video.Version >= version + 3;
            });
            await ui.Run(() =>
            {
                Assert.Equal(MediaState.Playing, player.State);
                Assert.True(player.Position > TimeSpan.Zero, $"the position advances: {player.Position}");
                // At a quarter of the speed it is far from the end after the few pictures waited for.
                Assert.True(player.Position < TimeSpan.FromSeconds(2.5), $"it plays at a quarter of the speed: {player.Position}");
            });

            var paused = await ui.Run(() =>
            {
                player.Pause();
                return player.Position;
            });
            await Task.Delay(200, TestContext.Current.CancellationToken);
            await ui.Run(() => Assert.True(player.State == MediaState.Paused && player.Position == paused, $"paused, it stays where it was: {player.Position}, paused at {paused}"));

            await ui.Run(() =>
            {
                changes = 0;
                player.Seek(TimeSpan.FromSeconds(2.5));
            });
            await Until(ui, () => changes > 0 && Math.Abs(player.Position.TotalSeconds - 2.5) < 0.05);
            await ui.Run(() => Assert.True(changes > 0 && Math.Abs(player.Position.TotalSeconds - 2.5) < 0.05, $"a seek lands where it was asked: {Describe(player)}"));
            // Paused, the picture there is brought in.
            await Until(ui, () => player.Video.Acquire() is { } frame && Release(frame, frame.Timestamp.TotalSeconds > 2.4));
            await ui.Run(() => Assert.Equal(MediaState.Paused, player.State));

            await ui.Run(player.Play);
            await Until(ui, () =>
            {
                player.UpdateVideo();
                return player.State != MediaState.Playing;
            });
            await ui.Run(() =>
            {
                Assert.True(player.State == MediaState.Ended && player.Duration is { } end && Math.Abs((player.Position - end).TotalSeconds) < 0.05,
                    $"it plays to the end, and ends there: {Describe(player)}");
                // Played again from the end, it starts over.
                player.Rate = 1;
                player.Play();
                Assert.Equal(MediaState.Playing, player.State);
            });
            await Until(ui, () =>
            {
                player.UpdateVideo();
                return player.State != MediaState.Playing;
            });
            await ui.Run(() =>
            {
                Assert.Equal(MediaState.Ended, player.State);
                player.Close();
                Assert.True(player.State == MediaState.Idle && player.Source is null && !player.Video.HasFrame, $"closed, it is idle, without a picture: {player.State}");
            });
        }
        finally
        {
            await ui.Run(player.Dispose);
        }
        ui.ThrowIfFailed();
    }

    /// <summary>
    /// A view asks for the picture with every frame, and one may come between the sink having the picture sought and the
    /// player hearing so, which nothing told on the UI thread does here: it is shown, not lost.
    /// </summary>
    [Fact]
    public async Task A_frame_drawn_before_a_paused_seek_is_heard_done_shows_its_picture()
    {
        RequireClip();
        using var ui = new UiThread();
        var media = CreateMedia(ui);
        var player = await ui.Run(media.CreatePlayer);
        try
        {
            await ui.Run(() =>
            {
                player.IsMuted = true;
                player.Open(new Uri(SampleClip));
            });
            await Until(ui, () => player.State == MediaState.Ready && player.Video.HasFrame);
            await ui.Run(() =>
            {
                player.Seek(TimeSpan.FromSeconds(2.5));
                var waited = Stopwatch.StartNew();
                while (player.Video.Acquire() is not { } frame || !Release(frame, frame.Timestamp.TotalSeconds > 2.4))
                {
                    Assert.True(waited.Elapsed < s_patience / 2, $"The picture sought never came: {Describe(player)}.");
                    player.UpdateVideo();
                    Thread.Sleep(1);
                }
            });
            await Until(ui, () => Math.Abs(player.Position.TotalSeconds - 2.5) < 0.05);
        }
        finally
        {
            await ui.Run(player.Dispose);
        }
        ui.ThrowIfFailed();
    }

    /// <summary>Another output has the source opened anew, and a seek meanwhile waits for that: paused, its picture shows all the same.</summary>
    [Fact]
    public async Task A_seek_right_after_the_output_changed_shows_its_picture_while_paused()
    {
        RequireClip();
        using var ui = new UiThread();
        var media = CreateMedia(ui);
        var player = await ui.Run(media.CreatePlayer);
        try
        {
            await ui.Run(() =>
            {
                player.IsMuted = true;
                player.Open(new Uri(SampleClip));
            });
            await Until(ui, () => player.State == MediaState.Ready && player.Video.HasFrame);
            await ui.Run(() =>
            {
                // One that isn't connected is the default.
                player.AudioOutput = new AudioOutputDevice("not connected", "Gone", false);
                player.Seek(TimeSpan.FromSeconds(2.5));
            });
            await Until(ui, () => player.Video.Acquire() is { } frame && Release(frame, frame.Timestamp.TotalSeconds > 2.4));
            await ui.Run(() => Assert.True(player.State == MediaState.Ready && Math.Abs(player.Position.TotalSeconds - 2.5) < 0.05, $"it stands where it was sent: {Describe(player)}"));
        }
        finally
        {
            await ui.Run(player.Dispose);
        }
        ui.ThrowIfFailed();
    }

    [Fact]
    public async Task A_looping_clip_starts_over_at_its_end()
    {
        RequireClip();
        using var ui = new UiThread();
        var media = CreateMedia(ui);
        var player = await ui.Run(media.CreatePlayer);
        try
        {
            await ui.Run(() =>
            {
                player.IsMuted = true;
                player.IsLooping = true;
                player.Rate = 2;
                player.Open(new Uri(SampleClip));
                player.Play();
            });
            // Twice the speed: the end comes after a second and a half, and it goes on from the start.
            var sawEnd = false;
            var stopwatch = Stopwatch.StartNew();
            TimeSpan last = default;
            await Until(ui, () =>
            {
                player.UpdateVideo();
                if (player.Position < last - TimeSpan.FromSeconds(1)) sawEnd = true;
                last = player.Position;
                return sawEnd || player.State is MediaState.Ended or MediaState.Failed;
            });
            await ui.Run(() => Assert.True(sawEnd && player.State == MediaState.Playing, $"it started over and plays on: {Describe(player)}, after {stopwatch.Elapsed}"));
        }
        finally
        {
            await ui.Run(player.Dispose);
        }
        ui.ThrowIfFailed();
    }

    [Fact]
    public async Task A_file_with_no_decoder_for_it_fails_naming_the_decoder()
    {
        RequireGStreamer("playbin", "wavparse");
        using var ui = new UiThread();
        var media = CreateMedia(ui);
        var player = await ui.Run(media.CreatePlayer);
        var file = Path.Combine(Path.GetTempPath(), $"cis-media-tests-{Environment.ProcessId}-{Guid.NewGuid():N}.wav");
        try
        {
            await File.WriteAllBytesAsync(file, VoxwareWave(), TestContext.Current.CancellationToken);
            await ui.Run(() => player.Open(new Uri(file)));
            await Until(ui, () => player.State is not MediaState.Loading);
            await ui.Run(() =>
            {
                Assert.True(player.State == MediaState.Failed, Describe(player));
                Assert.Contains("Voxware", player.Error, StringComparison.Ordinal);
            });
        }
        finally
        {
            File.Delete(file);
            await ui.Run(player.Dispose);
        }
        ui.ThrowIfFailed();
    }

    // Half a second said to be Voxware AC8, which GStreamer knows by name and has no decoder for, in any of its plug-ins.
    private static byte[] VoxwareWave()
    {
        const int Samples = 500;
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write("RIFF"u8);
        writer.Write(4 + 8 + 16 + 8 + Samples);
        writer.Write("WAVEfmt "u8);
        writer.Write(16);
        writer.Write((ushort)0x70);
        writer.Write((ushort)1);
        writer.Write(8000);
        writer.Write(1000);
        writer.Write((ushort)20);
        writer.Write((ushort)1);
        writer.Write("data"u8);
        writer.Write(Samples);
        writer.Write(new byte[Samples]);
        writer.Flush();
        return stream.ToArray();
    }

    [Fact]
    public async Task A_file_that_isnt_media_fails_with_gstreamers_reason_and_one_not_there_says_so()
    {
        RequireGStreamer("playbin");
        using var ui = new UiThread();
        var media = CreateMedia(ui);
        var player = await ui.Run(media.CreatePlayer);
        var notMedia = Path.Combine(Path.GetTempPath(), $"cis-media-tests-{Environment.ProcessId}-{Guid.NewGuid():N}.mp4");
        try
        {
            await File.WriteAllTextAsync(notMedia, "not a movie", TestContext.Current.CancellationToken);
            var changes = 0;
            await ui.Run(() =>
            {
                player.Changed += () => changes++;
                player.Open(new Uri(notMedia));
            });
            await Until(ui, () => player.State is not MediaState.Loading);
            await ui.Run(() => Assert.True(player.State == MediaState.Failed && !string.IsNullOrEmpty(player.Error) && changes > 0,
                $"a file that isn't media fails, with GStreamer's reason: {Describe(player)}"));
            File.Delete(notMedia);

            await ui.Run(() => player.Open(new Uri(notMedia)));
            await Until(ui, () => player.State is not MediaState.Loading);
            await ui.Run(() => Assert.Equal($"There's no file at {notMedia}.", player.Error));
            await ui.Run(() => Assert.Throws<ArgumentException>(() => player.Open(new Uri("ftp://example.com/clip.mp4"))));
        }
        finally
        {
            File.Delete(notMedia);
            await ui.Run(player.Dispose);
        }
        ui.ThrowIfFailed();
    }

    // ---- the camera ------------------------------------------------------------------------------------------

    /// <summary>
    /// A camera session, its device replaced by the clip (read as fast as it decodes, as a camera gives its pictures as
    /// it takes them): the pictures come into the surface, converted to BGRA, and the stream's end stops the session as
    /// a camera unplugged would, telling the app why; disposing one stops its writes at once.
    /// </summary>
    [Fact]
    public async Task A_camera_session_shows_its_pictures_and_tells_when_it_stops()
    {
        RequireClip();
        using var ui = new UiThread();
        var media = CreateMedia(ui);
        var camera = new CameraDevice("cis-media-tests", "The gallery's clip", IsExternal: true);
        media.CameraSource = _ => $"filesrc location=\"{SampleClip}\"";
        var surface = new VideoSurface();
        var session = await ui.Run(() => media.StartCamera(surface, camera));
        try
        {
            var stopped = 0;
            await ui.Run(() =>
            {
                session.Stopped += () => stopped++;
                Assert.True(session.Camera == camera && session.Target == surface, "the session shows the camera asked in the surface given");
            });
            await Until(ui, () => stopped > 0);
            await ui.Run(() =>
            {
                Assert.True(surface.Acquire() is { } frame && Release(frame, frame.Width == 320 && frame.Height == 180 && frame.GetPixel(4, 4).IsOpaque),
                    "its pictures came, the clip's size and opaque");
                Assert.True(stopped == 1 && !session.IsRunning && !string.IsNullOrEmpty(session.Error), $"the stream's end stops it, telling why: {stopped}, {session.Error}");
            });
        }
        finally
        {
            await ui.Run(session.Dispose);
        }

        var second = new VideoSurface();
        var disposed = await ui.Run(() => media.StartCamera(second, camera));
        await Until(ui, () => second.HasFrame);
        var version = await ui.Run(() =>
        {
            disposed.Dispose();
            return second.Version;
        });
        await Task.Delay(200, TestContext.Current.CancellationToken);
        Assert.True(second.HasFrame && second.Version == version && !disposed.IsRunning, $"disposed, it writes no more: {version} then {second.Version}");
        ui.ThrowIfFailed();
    }

    /// <summary>
    /// A camera that can't be opened stops its session with GStreamer's reason, the UI thread never waiting on it; and
    /// one disposed before its turn to open tells nothing.
    /// </summary>
    [Fact]
    public async Task A_camera_that_cant_be_opened_stops_its_session_with_gstreamers_reason()
    {
        RequireGStreamer("filesrc", "decodebin");
        using var ui = new UiThread();
        var media = CreateMedia(ui);
        using var asked = new ManualResetEventSlim();
        media.CameraSource = _ =>
        {
            // As long as the system takes to open it: the UI thread goes on.
            asked.Wait(TestContext.Current.CancellationToken);
            return $"filesrc location=\"/nonexistent/cis-media-tests-{Guid.NewGuid():N}\"";
        };
        var surface = new VideoSurface();
        var camera = new CameraDevice("gone", "Gone", true);
        var stopped = 0;
        var session = await ui.Run(() =>
        {
            var started = media.StartCamera(surface, camera);
            started.Stopped += () => stopped++;
            return started;
        });
        await ui.Run(() =>
        {
            Assert.True(session.IsRunning && session.Error is null, "it is on its way");
            var dropped = media.StartCamera(surface, camera);
            dropped.Stopped += () => stopped += 100;
            dropped.Dispose();
            Assert.False(dropped.IsRunning);
        });
        asked.Set();
        await Until(ui, () => stopped > 0);
        await ui.Run(() =>
        {
            Assert.False(session.IsRunning);
            Assert.Contains("\"Gone\" can't be opened", session.Error, StringComparison.Ordinal);
            session.Dispose();
        });
        Assert.Equal(1, await ui.Run(() => stopped));
        Assert.False(surface.HasFrame);
        ui.ThrowIfFailed();
    }

    /// <summary>
    /// A camera the user hasn't allowed doesn't start: the status read is forced, so that no camera turns on; and where
    /// the system has none, starting the first says so.
    /// </summary>
    [Fact]
    public async Task A_camera_not_allowed_doesnt_start_and_none_at_all_says_so()
    {
        RequireGStreamer();
        using var ui = new UiThread();
        var media = CreateMedia(ui);
        var surface = new VideoSurface();
        foreach (var status in new[] { PermissionStatus.NotDetermined, PermissionStatus.Denied, PermissionStatus.Restricted })
        {
            media.ReadPermission = _ => status;
            await ui.Run(() => Assert.Throws<UnauthorizedAccessException>(() => media.StartCamera(surface)));
        }
        media.ReadPermission = _ => PermissionStatus.Granted;
        if (media.Cameras.Count == 0)
        {
            var none = await ui.Run(() => Assert.Throws<InvalidOperationException>(() => media.StartCamera(surface)));
            Assert.Equal("There is no camera.", none.Message);
        }
        Assert.False(surface.HasFrame, "no picture came");
        ui.ThrowIfFailed();
    }

    // ---- recording -------------------------------------------------------------------------------------------

    /// <summary>
    /// A second and a half of a 440 Hz tone at half of full scale recorded, with a pause in the middle, read back
    /// decoded: the file is MPEG-4 AAC that lasts what was recorded, the pause left out, and sounds as loud, and the
    /// level read while recording says so too.
    /// </summary>
    [Fact]
    public async Task A_recording_is_written_as_aac_in_mpeg4_and_reads_back_as_recorded()
    {
        RequireRecording();
        using var ui = new UiThread();
        var media = CreateMedia(ui);
        media.MicrophoneSource = "audiotestsrc is-live=true wave=sine freq=440 volume=0.5";
        var path = Path.Combine(Path.GetTempPath(), $"cis-media-tests-{Environment.ProcessId}-{Guid.NewGuid():N}.m4a");
        var recorder = await ui.Run(media.CreateAudioRecorder);
        try
        {
            var changes = 0;
            await ui.Run(() =>
            {
                recorder.Changed += () => changes++;
                Assert.Equal(AudioLevel.Silence, recorder.Level);
                recorder.Start(path);
                Assert.True(recorder.State == RecorderState.Recording && recorder.Path == path, $"recording into the file: {recorder.State}, {recorder.Path}");
                Assert.Throws<InvalidOperationException>(() => recorder.Start(path));
            });
            await Until(ui, () => recorder.Duration >= TimeSpan.FromSeconds(0.75) && recorder.Level != AudioLevel.Silence);
            await ui.Run(() =>
            {
                // A sine's RMS is its peak over √2: -6 dB peak, -9 dB average.
                Assert.InRange(recorder.Level.Average, -10, -8);
                Assert.InRange(recorder.Level.Peak, -7, -5);
                recorder.Pause();
                Assert.Equal(RecorderState.Paused, recorder.State);
                Assert.Equal(AudioLevel.Silence, recorder.Level);
            });
            await Task.Delay(300, TestContext.Current.CancellationToken);
            var paused = await ui.Run(() => recorder.Duration);
            await Task.Delay(500, TestContext.Current.CancellationToken);
            await ui.Run(() =>
            {
                Assert.Equal(paused, recorder.Duration);
                recorder.Resume();
                Assert.Equal(RecorderState.Recording, recorder.State);
            });
            await Until(ui, () => recorder.Duration >= paused + TimeSpan.FromSeconds(0.75));
            var recorded = await ui.Run(() =>
            {
                recorder.Stop();
                Assert.True(recorder.State == RecorderState.Stopped && recorder.Error is null && recorder.Level == AudioLevel.Silence,
                    $"stopped, without an error: {recorder.State}, {recorder.Error}");
                return recorder.Duration;
            });
            Assert.InRange(recorded, TimeSpan.FromSeconds(1.5), TimeSpan.FromSeconds(1.5) + s_patience);
            Assert.Equal("ftyp"u8.ToArray(), File.ReadAllBytes(path).AsSpan(4, 4).ToArray());

            var (frames, rms) = ReadBack(path);
            var expected = (long)(recorded.TotalSeconds * LinuxAudioRecorder.SampleRate);
            // AAC's frames are 1024 samples: the decoded length is what was recorded, give or take its priming and last frame.
            Assert.InRange(frames, expected - 2048, expected + 2048);
            Assert.InRange(20 * Math.Log10(rms / 32768), -10, -8);
            // Nothing told: it stopped as the app asked.
            await ui.Run(() => Assert.Equal(0, changes));
        }
        finally
        {
            await ui.Run(recorder.Dispose);
            File.Delete(path);
        }
        ui.ThrowIfFailed();
    }

    /// <summary>
    /// A recording whose source ends (a tone of a second's buffers, as a microphone unplugged ends): the recorder stops,
    /// removes the file, and tells the app why.
    /// </summary>
    [Fact]
    public async Task A_recording_whose_source_ends_stops_removing_its_file_and_saying_why()
    {
        RequireRecording();
        using var ui = new UiThread();
        var media = CreateMedia(ui);
        media.MicrophoneSource = "audiotestsrc is-live=true num-buffers=50 samplesperbuffer=882 wave=sine freq=440 volume=0.5";
        var path = Path.Combine(Path.GetTempPath(), $"cis-media-tests-{Environment.ProcessId}-{Guid.NewGuid():N}.m4a");
        var recorder = await ui.Run(media.CreateAudioRecorder);
        try
        {
            var changes = 0;
            await ui.Run(() =>
            {
                recorder.Changed += () => changes++;
                recorder.Start(path);
            });
            await Until(ui, () => changes > 0);
            await ui.Run(() =>
            {
                Assert.True(changes == 1 && recorder.State == RecorderState.Stopped && recorder.Error == "The recording stopped: the microphone went away.",
                    $"the stream's end stops it, telling why: {changes}, {recorder.State}, {recorder.Error}");
                Assert.True(recorder.Duration > TimeSpan.FromSeconds(0.5), $"what it read was written: {recorder.Duration}");
                Assert.Equal(AudioLevel.Silence, recorder.Level);
                // Stopping it then does nothing more.
                recorder.Stop();
            });
            Assert.False(File.Exists(path), "the recording that failed was removed");
        }
        finally
        {
            await ui.Run(recorder.Dispose);
            File.Delete(path);
        }
        ui.ThrowIfFailed();
    }

    [Fact]
    public async Task A_microphone_that_cant_be_opened_throws_before_the_file_is_touched()
    {
        RequireRecording();
        using var ui = new UiThread();
        var media = CreateMedia(ui);
        // A source that fails as it opens, as a device another app holds or one that went away does.
        media.MicrophoneSource = $"filesrc location=\"/nonexistent/cis-media-tests-{Guid.NewGuid():N}\"";
        var path = Path.Combine(Path.GetTempPath(), $"cis-media-tests-{Environment.ProcessId}-{Guid.NewGuid():N}.m4a");
        var recorder = await ui.Run(media.CreateAudioRecorder);
        try
        {
            var refused = await ui.Run(() => Assert.Throws<InvalidOperationException>(() => recorder.Start(path)));
            Assert.Contains("microphone", refused.Message, StringComparison.Ordinal);
            Assert.False(File.Exists(path), "no file was made");
            await ui.Run(() => Assert.True(recorder.State == RecorderState.Stopped && recorder.Path is null, $"{recorder.State}, {recorder.Path}"));

            // A file that was there before stays where the recording couldn't start.
            await File.WriteAllTextAsync(path, "kept", TestContext.Current.CancellationToken);
            await ui.Run(() => Assert.Throws<InvalidOperationException>(() => recorder.Start(path)));
            Assert.Equal("kept", await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken));
        }
        finally
        {
            await ui.Run(recorder.Dispose);
            File.Delete(path);
        }
        ui.ThrowIfFailed();
    }

    /// <summary>A recorder doesn't record a microphone the user hasn't allowed: the status read is forced, so nothing records, and no file is made.</summary>
    [Fact]
    public async Task A_recorder_not_allowed_the_microphone_records_nothing()
    {
        RequireGStreamer();
        using var ui = new UiThread();
        var media = CreateMedia(ui);
        var path = Path.Combine(Path.GetTempPath(), $"cis-media-tests-{Environment.ProcessId}-{Guid.NewGuid():N}.m4a");
        var recorder = await ui.Run(media.CreateAudioRecorder);
        try
        {
            foreach (var status in new[] { PermissionStatus.NotDetermined, PermissionStatus.Denied, PermissionStatus.Restricted })
            {
                media.ReadPermission = _ => status;
                await ui.Run(() => Assert.Throws<UnauthorizedAccessException>(() => recorder.Start(path)));
            }
            Assert.False(File.Exists(path), "no file was made");
            await ui.Run(() => Assert.True(recorder.State == RecorderState.Stopped && recorder.Path is null && recorder.Level == AudioLevel.Silence,
                $"it stays stopped, silent and without a file: {recorder.State}, {recorder.Path}"));
            await ui.Run(() => Assert.Throws<ArgumentException>(() => recorder.Start("relative.m4a")));
        }
        finally
        {
            await ui.Run(recorder.Dispose);
        }
        ui.ThrowIfFailed();
    }

    [Fact]
    public void The_recording_pipeline_is_one_gstreamer_makes()
    {
        RequireRecording();
        var encoder = Gst.FirstInstalled(LinuxAudioRecorder.Encoders)!;
        var pipeline = Gst.ParsePipeline(LinuxAudioRecorder.Describe("audiotestsrc", encoder));
        try
        {
            foreach (var name in new[] { "microphone"u8.ToArray(), "level"u8.ToArray(), "file"u8.ToArray() })
                GStreamer.gst_object_unref(Gst.ByName(pipeline, name));
        }
        finally
        {
            GStreamer.gst_object_unref(pipeline);
        }
    }

    // ---- the tests' own --------------------------------------------------------------------------------------

    private static LinuxMedia CreateMedia(UiThread ui) =>
        LinuxMedia.TryCreate(() => ui.Dispatcher, static _ => PermissionStatus.Granted, static () => false,
            new PortalCameras(static () => throw new InvalidOperationException("Nothing here asks the portal.")), out var why) ?? throw new InvalidOperationException(why);

    private static void RequireClip()
    {
        RequireGStreamer("playbin", "appsink", "videoconvert", "videoscale", "videoflip", "qtdemux", "decodebin", "filesrc");
        if (Gst.FirstInstalled(s_h264Decoders) is null) Missing("GStreamer has no H.264 decoder (gst-libav's avdec_h264, or openh264dec) installed");
    }

    private static void RequireRecording()
    {
        RequireGStreamer("audiotestsrc", "audioconvert", "audioresample", "level", "mp4mux", "filesink", "qtdemux", "decodebin");
        if (Gst.FirstInstalled(LinuxAudioRecorder.Encoders) is null) Missing("GStreamer has no AAC encoder (gst-libav's avenc_aac) installed");
    }

    /// <summary>Skips the test where GStreamer, or one of <paramref name="elements"/>, isn't installed (unless it is required).</summary>
    private static void RequireGStreamer(params string[] elements)
    {
        if (!GStreamer.TryInitialize(out var why)) Missing(why!);
        foreach (var element in elements)
        {
            if (!Gst.HasElement(element)) Missing($"GStreamer's {element} isn't installed");
        }
    }

    private static void Missing(string what)
    {
        if (Environment.GetEnvironmentVariable("CIS_REQUIRE_GSTREAMER") == "1") Assert.Fail($"{what}, and CIS_REQUIRE_GSTREAMER is set.");
        Assert.Skip($"{what}.");
    }

    /// <summary>Waits until <paramref name="condition"/>, checked on the UI thread, holds, failing after the tests' patience.</summary>
    internal static async Task Until(UiThread ui, Func<bool> condition, [CallerArgumentExpression(nameof(condition))] string? what = null)
    {
        var waited = Stopwatch.StartNew();
        while (!await ui.Run(condition))
        {
            ui.ThrowIfFailed();
            if (waited.Elapsed > s_patience) Assert.Fail($"Waited {s_patience.TotalSeconds:0} s for {what}.");
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
    }

    // Decodes the file to 16-bit mono PCM at the recorder's rate: how many samples, and their root mean square.
    private static unsafe (long Frames, double Rms) ReadBack(string path)
    {
        var pipeline = Gst.ParsePipeline(
            $"filesrc name=file ! decodebin ! audioconvert ! audioresample ! audio/x-raw,format=S16LE,channels=1,rate={LinuxAudioRecorder.SampleRate} ! appsink name=sink sync=false");
        var file = Gst.ByName(pipeline, "file"u8);
        var sink = Gst.ByName(pipeline, "sink"u8);
        try
        {
            GLib.SetString(file, "location"u8, path);
            Assert.NotEqual(GStreamer.StateChangeFailure, GStreamer.gst_element_set_state(pipeline, GStreamer.StatePlaying));
            long frames = 0;
            double sumOfSquares = 0;
            nint sample;
            while ((sample = GStreamerApp.gst_app_sink_pull_sample(sink)) != 0)
            {
                try
                {
                    var buffer = GStreamer.gst_sample_get_buffer(sample);
                    GStreamer.MapInfo map;
                    Assert.NotEqual(0, GStreamer.gst_buffer_map(buffer, &map, GStreamer.MapRead));
                    try
                    {
                        var samples = new ReadOnlySpan<short>(map.Data, (int)map.Size / sizeof(short));
                        frames += samples.Length;
                        foreach (var value in samples) sumOfSquares += (double)value * value;
                    }
                    finally
                    {
                        GStreamer.gst_buffer_unmap(buffer, &map);
                    }
                }
                finally
                {
                    GStreamer.gst_mini_object_unref(sample);
                }
            }
            Assert.Null(Gst.TakeError(pipeline));
            return (frames, frames == 0 ? 0 : Math.Sqrt(sumOfSquares / frames));
        }
        finally
        {
            _ = GStreamer.gst_element_set_state(pipeline, GStreamer.StateNull);
            GStreamer.gst_object_unref(file);
            GStreamer.gst_object_unref(sink);
            GStreamer.gst_object_unref(pipeline);
        }
    }

    // A 16-bit mono WAV file of a 440 Hz tone at a quarter of full scale.
    internal static byte[] Wave(TimeSpan length)
    {
        const int Rate = 22_050;
        var samples = (int)(length.TotalSeconds * Rate);
        var bytes = new byte[44 + (samples * 2)];
        var span = bytes.AsSpan();
        "RIFF"u8.CopyTo(span);
        BinaryPrimitives.WriteInt32LittleEndian(span[4..], bytes.Length - 8);
        "WAVEfmt "u8.CopyTo(span[8..]);
        BinaryPrimitives.WriteInt32LittleEndian(span[16..], 16);
        BinaryPrimitives.WriteInt16LittleEndian(span[20..], 1);
        BinaryPrimitives.WriteInt16LittleEndian(span[22..], 1);
        BinaryPrimitives.WriteInt32LittleEndian(span[24..], Rate);
        BinaryPrimitives.WriteInt32LittleEndian(span[28..], Rate * 2);
        BinaryPrimitives.WriteInt16LittleEndian(span[32..], 2);
        BinaryPrimitives.WriteInt16LittleEndian(span[34..], 16);
        "data"u8.CopyTo(span[36..]);
        BinaryPrimitives.WriteInt32LittleEndian(span[40..], samples * 2);
        for (var i = 0; i < samples; i++)
            BinaryPrimitives.WriteInt16LittleEndian(span[(44 + (i * 2))..], (short)Math.Round(8192 * Math.Sin(2 * Math.PI * 440 * i / Rate)));
        return bytes;
    }

    private static double WaitScale =>
        double.TryParse(Environment.GetEnvironmentVariable("CIS_WAIT_SCALE"), NumberStyles.Float, CultureInfo.InvariantCulture, out var scale) && scale >= 1 ? scale : 1;

    internal static string Describe(IMediaPlayer player) =>
        $"{player.State} at {player.Position} of {player.Duration}{(player.Error is { } error ? $" ({error})" : "")}";

    // A picture taken to look at, let go without a scene: no renderer holds it.
    internal static void ReleaseFrame(VideoFrame frame)
    {
        var recycler = new Recycler();
        new DrawingContext(recycler).Release(frame);
        recycler.NextFrame();
    }

    private static bool Release(VideoFrame frame, bool result)
    {
        ReleaseFrame(frame);
        return result;
    }
}
