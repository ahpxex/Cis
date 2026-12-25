using System.Globalization;
using System.Runtime.InteropServices;
using Cis.Interop.Linux;

namespace Cis.Platform.Linux;

/// <summary>
/// Writes a video (<see cref="IVideoWriter"/>) with a GStreamer pipeline: pictures through an <c>appsrc</c> into the
/// H.264 encoder installed (<see cref="Encoders"/>), sound through another into the AAC encoder recordings use, and both
/// into <c>mp4mux</c>.
/// </summary>
/// <remarks>
/// A picture is given on as the next comes, which says how long it shows: the file keeps that, the last one's too. One
/// that comes while the encoder still has <see cref="MostWaiting"/> waiting is left out. The encoded streams wait for each
/// other without a limit before the file, so a sound that lags holds no picture back.
/// </remarks>
internal sealed class LinuxVideoWriter : IVideoWriter
{
    /// <summary>GStreamer's H.264 encoders that need no particular hardware, best first, with their settings for a bit rate ({0} bits, {1} kilobits a second).</summary>
    internal static readonly (string Element, string Settings)[] Encoders =
    [
        ("x264enc", "speed-preset=veryfast tune=zerolatency bitrate={1}"),
        ("openh264enc", "complexity=low bitrate={0}"),
        ("vah264enc", "bitrate={1}"),
        ("vah264lpenc", "bitrate={1}"),
    ];

    private const int MostWaiting = 8;

    /// <summary>How long finishing may take the encoders and the file.</summary>
    private static readonly TimeSpan s_finishing = TimeSpan.FromSeconds(60);

    private readonly VideoWriterOptions _options;
    private readonly Lock _lock = new();
    private readonly TaskCompletionSource<string?> _ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private nint _pipeline;
    private nint _video;
    private nint _audio;
    private GstBusWatch? _watch;
    // The picture taken last, not given on yet, and its time in nanoseconds; -1 for none.
    private readonly byte[] _held;
    private long _heldTime = -1;
    private long _soundFrames;
    private bool _finishing;
    private bool _finished;

    /// <exception cref="InvalidOperationException">There is no encoder, or the file can't be written.</exception>
    public LinuxVideoWriter(string path, VideoWriterOptions options)
    {
        Path = path;
        _options = options;
        Width = options.Width & ~1;
        Height = options.Height & ~1;
        _held = new byte[Width * 4 * Height];
        var description = Describe(options, Width, Height);
        try
        {
            File.Delete(path);
            _pipeline = Gst.ParsePipeline(description);
            var file = Gst.ByName(_pipeline, "file"u8);
            GLib.SetString(file, "location"u8, path);
            GStreamer.gst_object_unref(file);
            _video = Gst.ByName(_pipeline, "video"u8);
            if (options.Audio is not null) _audio = Gst.ByName(_pipeline, "audio"u8);
            if (GStreamer.gst_element_set_state(_pipeline, GStreamer.StatePlaying) == GStreamer.StateChangeFailure)
                throw new InvalidOperationException($"The video can't be written: {Gst.TakeError(_pipeline) ?? "GStreamer said nothing more"}");
            _watch = GstBusWatch.Start(_pipeline, GStreamer.MessageError | GStreamer.MessageEos, Told, "Cis video writer");
        }
        catch (Exception e)
        {
            Release();
            TryDelete();
            if (e is IOException or UnauthorizedAccessException) throw new InvalidOperationException($"The video can't be written: {e.Message}", e);
            throw;
        }
    }

    /// <inheritdoc/>
    public string Path { get; }

    /// <inheritdoc/>
    public int Width { get; }

    /// <inheritdoc/>
    public int Height { get; }

    /// <inheritdoc/>
    public long FramesWritten { get; private set; }

    /// <inheritdoc/>
    public long FramesDropped { get; private set; }

    /// <summary>The pipeline for <paramref name="options"/>: elements <c>video</c>, <c>audio</c> where there is sound, and <c>file</c>.</summary>
    /// <exception cref="InvalidOperationException">An encoder, or the muxer, isn't installed.</exception>
    internal static string Describe(VideoWriterOptions options, int width, int height)
    {
        var (encoder, settings) = Array.Find(Encoders, encoder => Gst.HasElement(encoder.Element));
        if (encoder is null) throw new InvalidOperationException("The system can't write a video: GStreamer has no H.264 encoder (gst-plugins-ugly's x264enc, or openh264enc) installed.");
        foreach (var needed in (ReadOnlySpan<string>)["mp4mux", "h264parse"])
        {
            if (!Gst.HasElement(needed)) throw new InvalidOperationException($"The system can't write a video: GStreamer's {needed} isn't installed.");
        }
        var bits = options.EffectiveBitRate;
        var rate = string.Create(CultureInfo.InvariantCulture, $"{(int)Math.Round(options.FramesPerSecond * 1000)}/1000");
        const string Unlimited = "queue max-size-buffers=0 max-size-bytes=0 max-size-time=0";
        // Its colors as BT.709's, as the players take a video of a size this may be.
        var described = string.Create(CultureInfo.InvariantCulture,
            $"appsrc name=video format=time max-bytes=0 caps=\"video/x-raw,format=BGRx,width={width},height={height},framerate={rate},pixel-aspect-ratio=1/1\" ! " +
            $"videoconvert ! video/x-raw,format=I420,colorimetry=bt709 ! {encoder} {string.Format(CultureInfo.InvariantCulture, settings, bits, bits / 1000)} ! h264parse ! {Unlimited} ! mp4mux name=mux ! filesink name=file");
        if (options.Audio is not { } audio) return described;
        var aac = Gst.FirstInstalled(LinuxAudioRecorder.Encoders)
            ?? throw new InvalidOperationException("The system can't write a video's sound: GStreamer has no AAC encoder (gst-libav's avenc_aac, or fdkaacenc, voaacenc or faac) installed.");
        return $"{described} appsrc name=audio format=time max-bytes=0 caps=\"{LinuxAudioOutput.Caps(audio)}\" ! audioconvert ! audioresample ! {aac} ! {Unlimited} ! mux.";
    }

    /// <inheritdoc/>
    public bool WritePicture(ReadOnlySpan<byte> bgra, int stride, TimeSpan time)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(stride, _options.Width * 4);
        if (bgra.Length < ((long)stride * (_options.Height - 1)) + (_options.Width * 4)) throw new ArgumentException("The pixels are fewer than the size and stride say.", nameof(bgra));
        lock (_lock)
        {
            if (_finishing || _ended.Task.IsCompleted) return false;
            var at = Gst.ToNanoseconds(time);
            if (at <= _heldTime || GStreamerApp.gst_app_src_get_current_level_bytes(_video) >= (ulong)_held.Length * MostWaiting)
            {
                FramesDropped++;
                return false;
            }
            GiveHeld(at);
            for (var y = 0; y < Height; y++) bgra.Slice(y * stride, Width * 4).CopyTo(_held.AsSpan(y * Width * 4));
            _heldTime = at;
            FramesWritten++;
            return true;
        }
    }

    /// <inheritdoc/>
    public void WriteSound(ReadOnlySpan<float> samples)
    {
        if (_options.Audio is not { } format) throw new InvalidOperationException("The video has no sound.");
        if (samples.Length % format.Channels != 0) throw new ArgumentException("The samples aren't whole frames.", nameof(samples));
        if (samples.IsEmpty) return;
        lock (_lock)
        {
            if (_finishing || _ended.Task.IsCompleted) return;
            var start = Time(_soundFrames);
            _soundFrames += samples.Length / format.Channels;
            _ = GStreamerApp.gst_app_src_push_buffer(_audio, Gst.Buffer(MemoryMarshal.AsBytes(samples), start, Time(_soundFrames) - start));
        }

        long Time(long frames) => (long)((decimal)frames * GStreamer.Second / format.SampleRate);
    }

    /// <inheritdoc/>
    public Task FinishAsync(TimeSpan end)
    {
        lock (_lock)
        {
            if (_finishing) throw new InvalidOperationException("The video is finished already.");
            _finishing = true;
            if (_heldTime < 0) return Task.Run(() => Failed("No picture was written."));
            var last = Gst.ToNanoseconds(end);
            GiveHeld(last > _heldTime ? last : _heldTime + (long)(GStreamer.Second / _options.FramesPerSecond));
            _ = GStreamerApp.gst_app_src_end_of_stream(_video);
            if (_audio != 0) _ = GStreamerApp.gst_app_src_end_of_stream(_audio);
        }
        return EndAsync();
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _finishing = true;
            if (_pipeline == 0) return;
        }
        Release();
        if (!_finished) TryDelete();
    }

    private async Task EndAsync()
    {
        string? failure;
        try
        {
            failure = await _ended.Task.WaitAsync(s_finishing).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            failure = $"its end didn't reach the file within {s_finishing.TotalSeconds:0} seconds";
        }
        if (failure is not null) Failed(failure);
        _finished = true;
        Release();
    }

    private void Failed(string why)
    {
        Release();
        TryDelete();
        throw new IOException($"The video couldn't be written: {why}");
    }

    // The picture held, shown until the time given; under the lock.
    private void GiveHeld(long until)
    {
        if (_heldTime >= 0) _ = GStreamerApp.gst_app_src_push_buffer(_video, Gst.Buffer(_held, _heldTime, until - _heldTime));
    }

    private void Told(nint message) => _ended.TrySetResult(GStreamer.MessageType(message) == GStreamer.MessageError ? Gst.ErrorText(message) : null);

    private void Release()
    {
        lock (_lock)
        {
            if (_pipeline == 0) return;
            _watch?.Stop();
            _watch = null;
            _ = GStreamer.gst_element_set_state(_pipeline, GStreamer.StateNull);
            if (_video != 0) GStreamer.gst_object_unref(_video);
            if (_audio != 0) GStreamer.gst_object_unref(_audio);
            GStreamer.gst_object_unref(_pipeline);
            _pipeline = _video = _audio = 0;
        }
    }

    private void TryDelete()
    {
        try
        {
            File.Delete(Path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Nothing more can be done.
        }
    }
}
