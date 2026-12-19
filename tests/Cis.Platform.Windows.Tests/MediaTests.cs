using Cis.Graphics;
using Cis.Interop.Windows;

namespace Cis.Platform.Windows.Tests;

/// <summary>
/// What the media make of Media Foundation's answers, without a camera or microphone: pictures copied opaque from
/// either row order, the level of samples, the errors told, which cameras are built in, the
/// permissions, and an AAC file written and read back. Playing, a camera session and a recording run in the window
/// tests.
/// </summary>
public class MediaTests
{
    [Fact]
    public unsafe void A_picture_is_copied_opaque_whichever_way_its_rows_run()
    {
        // 2×2 BGRX, the fourth byte unset, in rows of 12 bytes (4 of padding).
        byte[] bgrx =
        [
            1, 2, 3, 0, 4, 5, 6, 7, 9, 9, 9, 9,
            10, 11, 12, 0, 13, 14, 15, 99, 9, 9, 9, 9,
        ];
        var topDown = new byte[16];
        var bottomUp = new byte[16];
        fixed (byte* pixels = bgrx)
        {
            WinVideo.CopyOpaque(pixels, 12, topDown, 2, 2);
            // Stored bottom-up: the first row shown is the last in memory, and the pitch is negative.
            WinVideo.CopyOpaque(pixels + 12, -12, bottomUp, 2, 2);
        }
        Assert.Equal([1, 2, 3, 255, 4, 5, 6, 255, 10, 11, 12, 255, 13, 14, 15, 255], topDown);
        Assert.Equal([10, 11, 12, 255, 13, 14, 15, 255, 1, 2, 3, 255, 4, 5, 6, 255], bottomUp);
    }

    [Fact]
    public void Making_a_long_row_opaque_sets_every_alpha_and_nothing_else()
    {
        var row = new byte[4 * 37];
        for (var i = 0; i < row.Length; i++) row[i] = (byte)i;
        WinVideo.MakeOpaque(row);
        for (var i = 0; i < row.Length; i++) Assert.Equal(i % 4 == 3 ? 255 : (byte)i, row[i]);
    }

    [Fact]
    public unsafe void A_picture_is_written_into_the_surface_with_its_time()
    {
        var surface = new VideoSurface();
        byte[] bgrx = [1, 2, 3, 0, 4, 5, 6, 0];
        fixed (byte* pixels = bgrx)
        {
            WinVideo.Write(surface, pixels, 8, 2, 1, TimeSpan.FromSeconds(1.5));
        }
        var frame = surface.Acquire();
        Assert.NotNull(frame);
        Assert.Equal((2, 1), (frame.Width, frame.Height));
        Assert.Equal(TimeSpan.FromSeconds(1.5), frame.Timestamp);
        Assert.Equal([1, 2, 3, 255, 4, 5, 6, 255], frame.Pixels.ToArray());
    }

    [Fact]
    public void Silence_reads_as_silence_and_full_scale_as_zero()
    {
        Assert.Equal(AudioLevel.Silence.Average, LevelMeter.Decibels(0));
        Assert.Equal(0, LevelMeter.Decibels(32768));
        Assert.Equal(-6.02, LevelMeter.Decibels(16384), 2);
        // Quieter than the scale reaches: kept at silence.
        Assert.Equal(AudioLevel.Silence.Average, LevelMeter.Decibels(1e-9));
    }

    [Fact]
    public void A_level_is_told_for_each_whole_tenth_of_a_second()
    {
        var meter = new LevelMeter(1000);
        Assert.Equal(AudioLevel.Silence, meter.Level);
        // 99 of the 100 samples a tenth holds at 1000 Hz: no window is whole yet.
        var square = new short[99];
        for (var i = 0; i < square.Length; i++) square[i] = (short)(i % 2 == 0 ? 16384 : -16384);
        meter.Add(square);
        Assert.Equal(AudioLevel.Silence, meter.Level);
        meter.Add([16384]);
        // A square wave at half of full scale: its average power and its peak are both -6 dB.
        Assert.Equal(-6.02, meter.Level.Average, 2);
        Assert.Equal(-6.02, meter.Level.Peak, 2);

        // A quieter tenth with one loud sample: the average falls, the peak doesn't.
        var quiet = new short[100];
        quiet[50] = short.MinValue;
        meter.Add(quiet);
        Assert.Equal(0, meter.Level.Peak, 2);
        Assert.Equal(-20, meter.Level.Average, 2);
    }

    [Fact]
    public void An_engine_error_says_what_went_wrong_and_the_code_underneath()
    {
        Assert.Equal("The media couldn't be decoded (0xC00D36B4).", WinMediaPlayer.Describe(IMFMediaEngine.ErrorDecode, unchecked((int)0xC00D36B4)));
        Assert.Equal("The media couldn't be downloaded.", WinMediaPlayer.Describe(IMFMediaEngine.ErrorNetwork, 0));
        Assert.StartsWith("Windows can't play this media", WinMediaPlayer.Describe(IMFMediaEngine.ErrorSourceNotSupported, 0), StringComparison.Ordinal);
        // MF_E_NO_AUDIO_PLAYBACK_DEVICE: told as what it is, not as a format the system can't play.
        Assert.StartsWith("There's nothing to play the sound through", WinMediaPlayer.Describe(IMFMediaEngine.ErrorSourceNotSupported, unchecked((int)0xC00D36FA)), StringComparison.Ordinal);
    }

    [Fact]
    public void Only_the_events_the_player_acts_on_are_posted()
    {
        Assert.True(WinMediaPlayer.Follows(IMFMediaEngine.EventLoadedMetadata));
        Assert.True(WinMediaPlayer.Follows(IMFMediaEngine.EventSeeked));
        Assert.True(WinMediaPlayer.Follows(IMFMediaEngine.EventError));
        // Progress and time updates come several times a second while playing, and change nothing the player keeps.
        Assert.False(WinMediaPlayer.Follows(2));
        Assert.False(WinMediaPlayer.Follows(18));
    }

    [Theory]
    // _PLD revision 2: the panel is bits 3 to 5 of the third 32-bit word (bits 67 to 69 of the buffer).
    [InlineData(4, true)]
    [InlineData(5, true)]
    [InlineData(0, true)]
    [InlineData(6, false)]
    public void A_camera_is_built_in_where_the_firmware_gives_its_panel(int panel, bool builtIn)
    {
        var location = new byte[20];
        location[0] = 2;
        BitConverter.GetBytes((uint)(panel << 3) | 0x1).CopyTo(location, 8);
        Assert.Equal(builtIn, WinCameras.IsBuiltIn(location));
    }

    [Fact]
    public void A_camera_without_a_location_is_plugged_in() => Assert.False(WinCameras.IsBuiltIn([]));

    [Fact]
    public void Built_in_cameras_come_first_in_the_order_given()
    {
        CameraDevice usb = new("a", "USB", true), front = new("b", "Front", false), phone = new("c", "Phone", true), rear = new("d", "Rear", false);
        Assert.Equal([front, rear, usb, phone], WinCameras.BuiltInFirst([usb, front, phone, rear]));
    }

    [Theory]
    [InlineData(PermissionStatus.NotDetermined, "ask first")]
    [InlineData(PermissionStatus.Denied, "Settings")]
    [InlineData(PermissionStatus.Restricted, "policy")]
    public void A_device_not_allowed_is_refused_saying_why(PermissionStatus status, string says)
    {
        var refused = Assert.Throws<UnauthorizedAccessException>(() => WinMedia.Authorize(status, PermissionKind.Camera));
        Assert.Contains(says, refused.Message, StringComparison.Ordinal);
        WinMedia.Authorize(PermissionStatus.Granted, PermissionKind.Microphone);
    }

    /// <summary>
    /// A second of a 440 Hz tone at half of full scale, written as a recording is, then read back decoded: the file is
    /// MPEG-4 AAC that lasts the second written, and sounds as loud.
    /// </summary>
    [Fact]
    public unsafe void Pcm_written_as_a_recording_reads_back_as_the_same_second_of_sound()
    {
        var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"cis-media-tests-{Environment.ProcessId}-{Guid.NewGuid():N}.m4a");
        using var foundation = new MediaFoundationUse();
        try
        {
            var tone = new short[M4aWriter.SampleRate];
            for (var i = 0; i < tone.Length; i++) tone[i] = (short)Math.Round(16384 * Math.Sin(2 * Math.PI * 440 * i / M4aWriter.SampleRate));
            using (var writer = M4aWriter.Create(path))
            {
                // In the pieces a microphone gives, about ten milliseconds each.
                for (var start = 0; start < tone.Length; start += 441) writer.Write(tone.AsSpan(start, Math.Min(441, tone.Length - start)));
                Assert.Equal(TimeSpan.FromSeconds(1), writer.Duration);
                writer.Finish();
            }
            var header = File.ReadAllBytes(path).AsSpan(4, 4).ToArray();
            Assert.Equal("ftyp"u8.ToArray(), header);

            var (frames, rms) = ReadBack(path);
            // AAC's frames are 1024 samples: the decoded length is the second, give or take its priming and last frame.
            Assert.InRange(frames, M4aWriter.SampleRate - 2048, M4aWriter.SampleRate + 2048);
            // A sine's RMS is its peak over √2: 16384 / √2 ≈ 11585, -9 dBFS.
            Assert.InRange(LevelMeter.Decibels(rms), -10, -8);
        }
        finally
        {
            File.Delete(path);
        }
    }

    // Decodes the file to 16-bit mono PCM: how many samples, and their root mean square.
    private static unsafe (long Frames, double Rms) ReadBack(string path)
    {
        IMFSourceReader* reader = null;
        IMFMediaType* type = null;
        Com.ThrowIfFailed(MediaFoundation.MFCreateSourceReaderFromURL(path, null, &reader), "MFCreateSourceReaderFromURL");
        try
        {
            type = M4aWriter.CreatePcmType();
            Com.ThrowIfFailed(reader->SetCurrentMediaType(MediaFoundation.FirstAudioStream, null, type), "IMFSourceReader::SetCurrentMediaType");
            long frames = 0;
            double sumOfSquares = 0;
            while (true)
            {
                uint stream, flags;
                long time;
                IMFSample* sample = null;
                Com.ThrowIfFailed(reader->ReadSample(MediaFoundation.FirstAudioStream, 0, &stream, &flags, &time, &sample), "IMFSourceReader::ReadSample");
                if (sample is not null)
                {
                    IMFMediaBuffer* buffer = null;
                    Com.ThrowIfFailed(sample->ConvertToContiguousBuffer(&buffer), "IMFSample::ConvertToContiguousBuffer");
                    byte* data;
                    uint length;
                    Com.ThrowIfFailed(buffer->Lock(&data, null, &length), "IMFMediaBuffer::Lock");
                    foreach (var value in new ReadOnlySpan<short>(data, (int)(length / 2))) sumOfSquares += (double)value * value;
                    frames += length / 2;
                    _ = buffer->Unlock();
                    Com.Release(ref buffer);
                    Com.Release(ref sample);
                }
                if ((flags & MediaFoundation.ReaderFlagEndOfStream) != 0) break;
            }
            return (frames, Math.Sqrt(sumOfSquares / Math.Max(1, frames)));
        }
        finally
        {
            Com.Release(ref type);
            Com.Release(ref reader);
        }
    }
}
