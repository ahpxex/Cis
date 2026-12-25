using Cis.Graphics;
using Cis.Interop.Linux;
using Cis.Threading;

namespace Cis.Platform.Linux;

/// <summary>
/// A media player (<see cref="IMediaPlayer"/>) on GStreamer: each source a <c>playbin</c> of its own, its video into an
/// <c>appsink</c> of BGRA pictures with square pixels, turned as the stream's orientation says
/// (<see cref="VideoSinkDescription"/>), its sound through the output chosen, else the system's default (<c>autoaudiosink</c>), kept at
/// its pitch at other rates by <c>scaletempo</c> where installed. The sink keeps the newest picture due (it renders
/// each at its time on the pipeline's clock), copied into <see cref="Video"/> as the frame drawing it asks
/// (<see cref="UpdateVideo"/>) or, while it doesn't play, the picture where it stands as soon as the sink has it.
/// </summary>
/// <remarks>
/// <para>
/// The pipeline's bus is watched on a thread of its own (<see cref="GstBusWatch"/>): what the player follows (prerolled,
/// the end, an error with GStreamer's reason, the duration changed, buffering) is posted to the UI thread, checked
/// against the source open now, since a message may come for a pipeline just closed. What changed is told in posted
/// work, as the app's own calls tell theirs.
/// </para>
/// <para>
/// Opening prerolls the pipeline (paused): once every sink has its first buffer, the duration, whether there is video
/// and the first picture are read, and the player is ready. A seek is a flushing, accurate seek, done when the
/// pipeline has prerolled again after its flush (an async-done that finds no state change still pending); it carries
/// the rate, which GStreamer changes only by seeking, so a rate set while paused is sent as it plays again. Network sources pause the pipeline while they
/// buffer, as GStreamer's players do, without the player's state changing.
/// </para>
/// <para>
/// <see cref="UpdateVideo"/> allocates nothing: it takes the sample the sink has, if any, and copies its picture.
/// </para>
/// </remarks>
internal sealed unsafe class LinuxMediaPlayer : IMediaPlayer
{
    /// <summary>
    /// The video sink: turned as the stream's image orientation tag says, converted to BGRA and scaled to square pixels
    /// (so the size is the shown one), into an <c>appsink</c> that keeps only the newest picture due.
    /// </summary>
    internal const string VideoSinkDescription =
        "videoflip video-direction=auto ! videoconvert ! videoscale ! " +
        "appsink name=video caps=\"video/x-raw,format=BGRA,pixel-aspect-ratio=1/1\" max-buffers=1 drop=true enable-last-sample=false";

    /// <summary>playbin's flags: video and audio with its own volume, deinterlaced and color-balanced, no subtitles or visualization.</summary>
    internal const string PlaybinFlags = "video+audio+soft-volume+deinterlace+soft-colorbalance";

    /// <summary>The messages of the pipeline's bus the player follows.</summary>
    internal const uint FollowedMessages = GStreamer.MessageError | GStreamer.MessageEos | GStreamer.MessageAsyncDone
        | GStreamer.MessageDurationChanged | GStreamer.MessageBuffering | GStreamer.MessageElement;

    private readonly Dispatcher _dispatcher;
    private nint _pipeline;
    private nint _sink;
    private GstBusWatch? _watch;
    private int _pipelineState;
    private int _generation;
    private MediaState _state;
    private bool _playWhenReady;
    private bool _buffering;
    private bool _hasVideo;
    private float _rate = 1;
    private double _appliedRate = 1;
    private float _volume = 1;
    private bool _muted;
    private bool _looping;
    private bool _seeking;
    private bool _disposed;
    private AudioOutputDevice? _output;
    // Where to go on once a pipeline made anew for the same source (another output) has prerolled.
    private TimeSpan? _resumingAt;
    // Where the player stopped as it was paused, until it plays or seeks again: the pipeline's clock may have gone on a
    // little past the pause by the time it is paused, and paused, it stays where it was.
    private TimeSpan? _pausedAt;

    public LinuxMediaPlayer(Dispatcher dispatcher) => _dispatcher = dispatcher;

    /// <inheritdoc/>
    public VideoSurface Video { get; } = new();

    /// <inheritdoc/>
    public Uri? Source { get; private set; }

    /// <inheritdoc/>
    public MediaState State => _state;

    /// <inheritdoc/>
    public string? Error { get; private set; }

    /// <inheritdoc/>
    public TimeSpan? Duration { get; private set; }

    /// <inheritdoc/>
    public (int Width, int Height)? VideoSize { get; private set; }

    /// <inheritdoc/>
    public TimeSpan Position
    {
        get
        {
            if (_disposed || _pipeline == 0 || _state is MediaState.Failed) return TimeSpan.Zero;
            if (_resumingAt is { } resumingAt) return resumingAt;
            if (_pausedAt is { } pausedAt) return pausedAt;
            if (_state == MediaState.Ended && Duration is { } end) return end;
            var position = Gst.Position(_pipeline) ?? TimeSpan.Zero;
            return Duration is { } duration && position > duration ? duration : position;
        }
    }

    /// <inheritdoc/>
    /// <remarks>Sent to the pipeline with a seek where it is, while playing; set while paused, as it plays again.</remarks>
    public float Rate
    {
        get => _rate;
        set
        {
            if (!(value is >= 0.25f and <= 4)) throw new ArgumentOutOfRangeException(nameof(value), value, "A rate is from 0.25 to 4.");
            CheckUsable();
            _rate = value;
            if (_pipeline != 0 && _state == MediaState.Playing) ApplyRate();
        }
    }

    /// <inheritdoc/>
    public float Volume
    {
        get => _volume;
        set
        {
            if (!(value is >= 0 and <= 1)) throw new ArgumentOutOfRangeException(nameof(value), value, "A volume is from 0 to 1.");
            CheckUsable();
            _volume = value;
            if (_pipeline != 0) GLib.SetDouble(_pipeline, "volume"u8, value);
        }
    }

    /// <inheritdoc/>
    public bool IsMuted
    {
        get => _muted;
        set
        {
            CheckUsable();
            _muted = value;
            if (_pipeline != 0) GLib.SetBoolean(_pipeline, "mute"u8, value);
        }
    }

    /// <inheritdoc/>
    /// <remarks>
    /// A pipeline doesn't change its sink while it runs: one open is made anew with the other, and goes on where it was. A
    /// device that isn't connected is the default.
    /// </remarks>
    public AudioOutputDevice? AudioOutput
    {
        get => _output;
        set
        {
            CheckUsable();
            if (_output == value) return;
            _output = value;
            if (_pipeline == 0 || Source is not { } source || _state is MediaState.Idle or MediaState.Failed) return;
            var position = Position;
            LetPipelineGo();
            _generation++;
            if (_state != MediaState.Loading) _resumingAt = position;
            _buffering = false;
            _seeking = false;
            try
            {
                CreatePipeline(source);
            }
            catch (InvalidOperationException e)
            {
                Fail(e.Message);
            }
        }
    }

    /// <inheritdoc/>
    /// <remarks>At the end, the player seeks back to the start and plays on, telling no end.</remarks>
    public bool IsLooping
    {
        get => _looping;
        set
        {
            CheckUsable();
            _looping = value;
        }
    }

    /// <inheritdoc/>
    public event Action? Changed;

    /// <inheritdoc/>
    public void Open(Uri source)
    {
        ArgumentNullException.ThrowIfNull(source);
        CheckUsable();
        if (!source.IsAbsoluteUri || (!source.IsFile && source.Scheme != Uri.UriSchemeHttps))
            throw new ArgumentException($"A player opens files and HTTPS URLs, not '{source}'.", nameof(source));
        Release();
        Source = source;
        _state = MediaState.Loading;
        try
        {
            CreatePipeline(source);
        }
        catch (InvalidOperationException e)
        {
            // An element the player needs isn't installed.
            Fail(e.Message);
            return;
        }
        Raise();
    }

    private void CreatePipeline(Uri source)
    {
        _pipeline = Gst.Make("playbin");
        if (_pipeline == 0) throw new InvalidOperationException("GStreamer can't play anything here: its playbin (gst-plugins-base) isn't installed.");
        var videoSink = Gst.ParseBin(VideoSinkDescription);
        try
        {
            _sink = Gst.ByName(videoSink, "video"u8);
            GLib.SetObject(_pipeline, "video-sink"u8, videoSink);
        }
        finally
        {
            GStreamer.gst_object_unref(videoSink);
        }
        var tempo = Gst.Make("scaletempo");
        if (tempo != 0)
        {
            GLib.SetObject(_pipeline, "audio-filter"u8, tempo);
            GStreamer.gst_object_unref(tempo);
        }
        if (_output is { } output && LinuxAudioDevices.CreateSink(output) is var audioSink and not 0)
        {
            GLib.SetObject(_pipeline, "audio-sink"u8, audioSink);
            GStreamer.gst_object_unref(audioSink);
        }
        fixed (byte* flags = "flags"u8)
        fixed (byte* value = GLib.Utf8Z(PlaybinFlags))
        {
            GStreamer.gst_util_set_object_arg(_pipeline, flags, value);
        }
        // A file by its file: URI, which GStreamer's file source reads; an HTTPS source by its URL.
        GLib.SetString(_pipeline, "uri"u8, source.AbsoluteUri);
        GLib.SetDouble(_pipeline, "volume"u8, _volume);
        GLib.SetBoolean(_pipeline, "mute"u8, _muted);
        _appliedRate = 1;
        var generation = _generation;
        var missing = new List<string>();
        _watch = GstBusWatch.Start(_pipeline, FollowedMessages, message => Told(generation, missing, message), "Cis media player");
        _pipelineState = GStreamer.StatePaused;
        // Prerolls: an error (no such file, not media) comes on the bus, as everything else it tells.
        _ = GStreamer.gst_element_set_state(_pipeline, GStreamer.StatePaused);
    }

    /// <inheritdoc/>
    public void Close()
    {
        CheckUsable();
        Release();
        Raise();
    }

    /// <inheritdoc/>
    public void Play()
    {
        CheckUsable();
        var restart = false;
        switch (_state)
        {
            case MediaState.Loading:
                _playWhenReady = true;
                return;
            case MediaState.Ready or MediaState.Paused:
                break;
            case MediaState.Ended:
                restart = true;
                break;
            default:
                return;
        }
        _pausedAt = null;
        _state = MediaState.Playing;
        if (restart && _resumingAt is not null) _resumingAt = TimeSpan.Zero;
        else if (restart) SendSeek(TimeSpan.Zero);
        else ApplyRate();
        ApplyPipelineState();
        Raise();
    }

    /// <inheritdoc/>
    public void Pause()
    {
        CheckUsable();
        if (_state == MediaState.Loading) _playWhenReady = false;
        if (_state != MediaState.Playing) return;
        _pausedAt = Position;
        _state = MediaState.Paused;
        ApplyPipelineState();
        // The picture where it stopped may be one the view hadn't taken yet.
        UpdateVideo();
        Raise();
    }

    /// <inheritdoc/>
    public void Seek(TimeSpan position)
    {
        CheckUsable();
        if (_state is MediaState.Idle or MediaState.Loading or MediaState.Failed) return;
        if (position < TimeSpan.Zero) position = TimeSpan.Zero;
        if (Duration is { } duration && position > duration) position = duration;
        if (_state == MediaState.Ended)
        {
            _state = MediaState.Paused;
            ApplyPipelineState();
        }
        _pausedAt = null;
        if (_resumingAt is not null)
        {
            // The pipeline goes there once it has prerolled.
            _resumingAt = position;
            return;
        }
        SendSeek(position);
        _seeking = true;
    }

    /// <inheritdoc/>
    public bool UpdateVideo()
    {
        if (_disposed || _sink == 0 || !_hasVideo) return false;
        // Asking for a sample drops the picture prerolled on, which is all that a seek brings while paused: it may be
        // there before its async-done is heard. The seek's flush took the one before it away.
        if (_seeking && _state != MediaState.Playing) return ShowPreroll();
        var sample = GStreamerApp.gst_app_sink_try_pull_sample(_sink, 0);
        return sample != 0 && Show(sample);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _dispatcher.VerifyAccess();
        Release();
        _disposed = true;
    }

    // Writes a sample's picture (and lets the sample go): whether it had one. A new size is told.
    private bool Show(nint sample)
    {
        (int Width, int Height)? size;
        try
        {
            size = LinuxVideo.Write(Video, sample);
        }
        finally
        {
            GStreamer.gst_mini_object_unref(sample);
        }
        if (size is null) return false;
        if (size != VideoSize)
        {
            VideoSize = size;
            Raise();
        }
        return true;
    }

    // The picture the sink prerolled on (where a paused pipeline stands), if it has one not shown yet.
    private bool ShowPreroll()
    {
        if (_sink == 0 || !_hasVideo) return false;
        var sample = GStreamerApp.gst_app_sink_try_pull_preroll(_sink, 0);
        return sample != 0 && Show(sample);
    }

    // A flushing, accurate seek at the rate set. The flush is done when it returns (the demuxer or source handles the
    // seek on the calling thread), so the pipeline is prerolling again from then on.
    private void SendSeek(TimeSpan position)
    {
        var seek = GStreamer.gst_event_new_seek(_rate, GStreamer.FormatTime, GStreamer.SeekFlagFlush | GStreamer.SeekFlagAccurate,
            GStreamer.SeekTypeSet, Gst.ToNanoseconds(position), GStreamer.SeekTypeNone, -1);
        _appliedRate = _rate;
        _ = GStreamer.gst_element_send_event(_pipeline, seek);
    }

    // GStreamer changes the rate only by seeking: where it is, at the rate set.
    private void ApplyRate()
    {
        if (_appliedRate != _rate && _resumingAt is null) SendSeek(Position);
    }

    // The pipeline plays while the player does and the source isn't buffering; else it is paused.
    private void ApplyPipelineState()
    {
        var target = _state == MediaState.Playing && !_buffering && _resumingAt is null ? GStreamer.StatePlaying : GStreamer.StatePaused;
        if (_pipeline == 0 || target == _pipelineState) return;
        _pipelineState = target;
        _ = GStreamer.gst_element_set_state(_pipeline, target);
    }

    // Lets the pipeline go: its bus watch first (before the bus flushes as the pipeline stops), so nothing more of it is followed.
    private void Release()
    {
        _generation++;
        LetPipelineGo();
        _resumingAt = null;
        Source = null;
        Error = null;
        Duration = null;
        VideoSize = null;
        _hasVideo = false;
        _state = MediaState.Idle;
        _playWhenReady = false;
        _buffering = false;
        _seeking = false;
        _pausedAt = null;
        Video.Clear();
    }

    private void LetPipelineGo()
    {
        var watch = _watch;
        _watch = null;
        watch?.Stop();
        if (_pipeline != 0) _ = GStreamer.gst_element_set_state(_pipeline, GStreamer.StateNull);
        if (_sink != 0) GStreamer.gst_object_unref(_sink);
        if (_pipeline != 0) GStreamer.gst_object_unref(_pipeline);
        _sink = _pipeline = 0;
        _pipelineState = GStreamer.StateNull;
    }

    private void Fail(string reason)
    {
        // Stopped where it failed: its bus watch, then its threads.
        var watch = _watch;
        _watch = null;
        watch?.Stop();
        if (_pipeline != 0) _ = GStreamer.gst_element_set_state(_pipeline, GStreamer.StateNull);
        _pipelineState = GStreamer.StateNull;
        _state = MediaState.Failed;
        _playWhenReady = false;
        _seeking = false;
        _resumingAt = null;
        _pausedAt = null;
        // GStreamer's file source tells a file that isn't there only as a resource it couldn't open; looked at as it
        // fails, the missing file is the reason.
        Error = Source is { IsFile: true } source && !File.Exists(source.LocalPath) ? $"There's no file at {source.LocalPath}." : reason;
        Raise();
    }

    // A message of the pipeline's bus, on the watch's thread: what is needed of it read now, the rest done on the UI thread.
    // What the pipeline said is missing is kept, on that thread, for the error that comes of it, which doesn't name it.
    private void Told(int generation, List<string> missing, nint message)
    {
        var type = GStreamer.MessageType(message);
        switch (type)
        {
            case GStreamer.MessageError:
                var reason = missing.Count > 0 && Gst.IsMissingPlugin(message)
                    ? $"GStreamer has nothing installed here to play it with. Missing: {string.Join(", ", missing)}."
                    : Gst.ErrorText(message);
                _dispatcher.Post(() =>
                {
                    if (IsCurrent(generation)) Fail(reason);
                });
                break;
            case GStreamer.MessageElement:
                if (Gst.MissingPlugin(message) is { Length: > 0 } name && !missing.Contains(name)) missing.Add(name);
                break;
            case GStreamer.MessageBuffering:
                int parsed;
                GStreamer.gst_message_parse_buffering(message, &parsed);
                var percent = parsed;
                _dispatcher.Post(() =>
                {
                    if (IsCurrent(generation)) Buffered(percent);
                });
                break;
            default:
                _dispatcher.Post(() =>
                {
                    if (IsCurrent(generation)) PipelineEvent(type);
                });
                break;
        }
    }

    private bool IsCurrent(int generation) => !_disposed && generation == _generation && _pipeline != 0 && _state != MediaState.Failed;

    private void PipelineEvent(uint type)
    {
        switch (type)
        {
            case GStreamer.MessageAsyncDone:
                Prerolled();
                break;
            case GStreamer.MessageEos:
                Ended();
                break;
            case GStreamer.MessageDurationChanged:
                var duration = Gst.Duration(_pipeline);
                if (duration == Duration) return;
                Duration = duration;
                Raise();
                break;
        }
    }

    // Every sink has its first buffer: after opening, the player is ready; after its seek, the seek is done.
    private void Prerolled()
    {
        if (_state == MediaState.Loading)
        {
            Duration = Gst.Duration(_pipeline);
            _hasVideo = GLib.GetInt(_pipeline, "n-video"u8) > 0;
            // The first picture shows before anything plays, its size the video's.
            if (!ShowPreroll()) VideoSize = null;
            if (_playWhenReady)
            {
                _state = MediaState.Playing;
                ApplyRate();
                ApplyPipelineState();
            }
            else
            {
                _state = MediaState.Ready;
            }
            Raise();
            return;
        }
        if (_resumingAt is { } resumingAt)
        {
            _resumingAt = null;
            if (_state is not MediaState.Playing and not MediaState.Ended) _pausedAt = resumingAt;
            // Paused, its picture is brought in too: the app may have gone elsewhere since.
            SendSeek(resumingAt);
            _seeking = true;
            ApplyPipelineState();
            return;
        }
        // A seek is done once the pipeline prerolled after its flush: a preroll told from before it (the pipeline
        // pausing) finds the pipeline changing state still, and the one after it comes later. (The pipeline's
        // async-done doesn't carry the seek's sequence number: playbin's bins post their own.)
        if (!_seeking || GStreamer.gst_element_get_state(_pipeline, null, null, 0) == GStreamer.StateChangeAsync) return;
        _seeking = false;
        // Paused, the picture where it landed is brought in.
        if (_state != MediaState.Playing) ShowPreroll();
        RaiseNow();
    }

    private void Ended()
    {
        if (_state != MediaState.Playing) return;
        if (_looping)
        {
            SendSeek(TimeSpan.Zero);
            return;
        }
        _state = MediaState.Ended;
        Raise();
    }

    private void Buffered(int percent)
    {
        var buffering = percent < 100;
        if (buffering == _buffering) return;
        _buffering = buffering;
        ApplyPipelineState();
    }

    // Told in posted work, as what the system tells comes.
    private void Raise()
    {
        var generation = _generation;
        _dispatcher.Post(() =>
        {
            if (!_disposed && generation == _generation) RaiseNow();
        });
    }

    private void RaiseNow() => Changed?.Invoke();

    private void CheckUsable()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _dispatcher.VerifyAccess();
    }
}
