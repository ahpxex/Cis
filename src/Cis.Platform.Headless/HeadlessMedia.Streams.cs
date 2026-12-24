namespace Cis.Platform.Headless;

// Streams of sound and videos written, in memory.
public sealed partial class HeadlessMedia
{
    private readonly List<HeadlessAudioOutput> _outputs = [];
    private readonly List<HeadlessAudioInput> _inputs = [];
    private readonly List<HeadlessVideoWriter> _writers = [];
    private IReadOnlyList<AudioOutputDevice>? _outputDevices;

    /// <summary>The streams of sound the app opened and hasn't disposed, in order.</summary>
    public IReadOnlyList<HeadlessAudioOutput> OpenAudioOutputs => _outputs;

    /// <summary>The microphone streams open now, in order.</summary>
    public IReadOnlyList<HeadlessAudioInput> Microphones => _inputs;

    /// <summary>Every video the app started writing, in order.</summary>
    public IReadOnlyList<HeadlessVideoWriter> VideoWriters => _writers;

    /// <inheritdoc/>
    public IReadOnlyList<AudioOutputDevice> AudioOutputs => _outputDevices ?? _platform.Options.AudioOutputs;

    /// <inheritdoc/>
    public event Action? AudioOutputsChanged;

    /// <summary>The user connects or unplugs speakers, or chooses another default: a stream on a device that is gone stops, as the system would stop it.</summary>
    public void SetAudioOutputs(params IReadOnlyList<AudioOutputDevice> devices)
    {
        _platform.Dispatcher.VerifyAccess();
        _outputDevices = devices;
        foreach (var output in _outputs.ToArray())
        {
            if (output.Device is { } device && devices.All(d => d.Id != device.Id)) output.Lose();
        }
        AudioOutputsChanged?.Invoke();
    }

    /// <inheritdoc/>
    public IAudioOutput OpenAudioOutput(AudioFormat format, AudioFill fill, AudioOutputDevice? device = null)
    {
        ArgumentNullException.ThrowIfNull(fill);
        _platform.Dispatcher.VerifyAccess();
        if (device is not null && AudioOutputs.All(d => d.Id != device.Id)) throw new InvalidOperationException($"“{device.Name}” isn't connected.");
        if (AudioOutputs.Count == 0) throw new InvalidOperationException("There is nothing to play sound on.");
        var output = new HeadlessAudioOutput(this, _platform, format, fill, device);
        _outputs.Add(output);
        return output;
    }

    /// <inheritdoc/>
    public IAudioInput OpenMicrophone(AudioFormat format, AudioHeard heard)
    {
        ArgumentNullException.ThrowIfNull(heard);
        _platform.Dispatcher.VerifyAccess();
        CheckAllowed(PermissionKind.Microphone);
        if (!_platform.Options.HasMicrophone) throw new InvalidOperationException("The system has no microphone.");
        var input = new HeadlessAudioInput(this, _platform, format, heard);
        _inputs.Add(input);
        return input;
    }

    /// <inheritdoc/>
    public IVideoWriter CreateVideoWriter(string path, VideoWriterOptions options)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentNullException.ThrowIfNull(options);
        if (!Path.IsPathFullyQualified(path)) throw new ArgumentException("A video goes to a full path.", nameof(path));
        options.Validate();
        if (!_platform.Options.HasVideoEncoder) throw new InvalidOperationException("The system has no H.264 encoder.");
        var writer = new HeadlessVideoWriter(path, options);
        _writers.Add(writer);
        return writer;
    }

    internal void Remove(HeadlessAudioOutput output) => _outputs.Remove(output);

    internal void Remove(HeadlessAudioInput input) => _inputs.Remove(input);
}

/// <summary>A stream of the app's sound (<see cref="IMedia.OpenAudioOutput"/>): nothing asks for samples but the test (<see cref="Pull"/>).</summary>
public sealed class HeadlessAudioOutput : IAudioOutput
{
    private readonly HeadlessMedia _media;
    private readonly HeadlessPlatform _platform;
    private readonly AudioFill _fill;
    private long _frames;
    private bool _disposed;

    internal HeadlessAudioOutput(HeadlessMedia media, HeadlessPlatform platform, AudioFormat format, AudioFill fill, AudioOutputDevice? device)
    {
        _media = media;
        _platform = platform;
        _fill = fill;
        Format = format;
        Device = device;
    }

    /// <summary>The device the app chose; null for the default.</summary>
    public AudioOutputDevice? Device { get; }

    /// <inheritdoc/>
    public AudioFormat Format { get; }

    /// <inheritdoc/>
    public bool IsPlaying { get; private set; }

    /// <inheritdoc/>
    public TimeSpan Filled => Format.TimeOf(_frames);

    /// <inheritdoc/>
    public string? Error { get; private set; }

    /// <inheritdoc/>
    public event Action? Stopped;

    /// <inheritdoc/>
    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _platform.Dispatcher.VerifyAccess();
        if (Error is null) IsPlaying = true;
    }

    /// <inheritdoc/>
    public void Stop()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _platform.Dispatcher.VerifyAccess();
        IsPlaying = false;
    }

    /// <summary>The device needs <paramref name="frames"/> frames: asks the app for them and gives what it made.</summary>
    /// <exception cref="InvalidOperationException">The stream isn't playing.</exception>
    public float[] Pull(int frames)
    {
        if (!IsPlaying) throw new InvalidOperationException("The stream isn't playing: no samples are asked for.");
        var samples = new float[frames * Format.Channels];
        _fill(samples);
        _frames += frames;
        return samples;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _platform.Dispatcher.VerifyAccess();
        IsPlaying = false;
        _disposed = true;
        _media.Remove(this);
    }

    internal void Lose()
    {
        IsPlaying = false;
        Error = $"“{Device?.Name}” was disconnected.";
        _platform.Dispatcher.Post(() =>
        {
            if (!_disposed) Stopped?.Invoke();
        });
    }
}

/// <summary>The microphone as a stream (<see cref="IMedia.OpenMicrophone"/>): it hears what the test says (<see cref="Hear"/>).</summary>
public sealed class HeadlessAudioInput : IAudioInput
{
    private readonly HeadlessMedia _media;
    private readonly HeadlessPlatform _platform;
    private readonly AudioHeard _heard;
    private long _frames;

    internal HeadlessAudioInput(HeadlessMedia media, HeadlessPlatform platform, AudioFormat format, AudioHeard heard)
    {
        _media = media;
        _platform = platform;
        _heard = heard;
        Format = format;
    }

    /// <inheritdoc/>
    public AudioFormat Format { get; }

    /// <inheritdoc/>
    public bool IsListening { get; private set; } = true;

    /// <inheritdoc/>
    public string? Error { get; private set; }

    /// <inheritdoc/>
    public event Action? Stopped;

    /// <summary>The microphone hears <paramref name="samples"/>, whole frames. Any thread. Returns whether it listens.</summary>
    public bool Hear(ReadOnlySpan<float> samples)
    {
        if (samples.Length % Format.Channels != 0) throw new ArgumentException("The samples aren't whole frames.", nameof(samples));
        if (!IsListening) return false;
        _heard(samples, Format.TimeOf(_frames));
        _frames += samples.Length / Format.Channels;
        return true;
    }

    /// <summary>The system stops the microphone (unplugged): <see cref="Stopped"/> is raised in posted work.</summary>
    public void Fail(string reason)
    {
        ArgumentException.ThrowIfNullOrEmpty(reason);
        if (!IsListening) throw new InvalidOperationException("The microphone isn't listening.");
        IsListening = false;
        Error = reason;
        _media.Remove(this);
        _platform.Dispatcher.Post(() => Stopped?.Invoke());
    }

    public void Dispose()
    {
        _platform.Dispatcher.VerifyAccess();
        IsListening = false;
        _media.Remove(this);
    }
}

/// <summary>
/// A video written in memory (<see cref="IMedia.CreateVideoWriter"/>): what was written is there to read, and finishing it
/// writes a small file (an MPEG-4 file type box, then the length in milliseconds). The test makes it fail with
/// <see cref="Fail"/>.
/// </summary>
public sealed class HeadlessVideoWriter : IVideoWriter
{
    private readonly Lock _lock = new();
    private readonly List<(TimeSpan Time, byte B, byte G, byte R)> _pictures = [];
    private string? _failure;
    private bool _ended;

    internal HeadlessVideoWriter(string path, VideoWriterOptions options)
    {
        Path = path;
        Options = options;
        Width = options.Width & ~1;
        Height = options.Height & ~1;
        File.WriteAllBytes(path, []);
    }

    /// <summary>What it was started with.</summary>
    public VideoWriterOptions Options { get; }

    /// <inheritdoc/>
    public string Path { get; }

    /// <inheritdoc/>
    public int Width { get; }

    /// <inheritdoc/>
    public int Height { get; }

    /// <summary>The pictures written: each one's time, and its top-left pixel.</summary>
    public IReadOnlyList<(TimeSpan Time, byte B, byte G, byte R)> Pictures
    {
        get
        {
            lock (_lock) return [.. _pictures];
        }
    }

    /// <summary>The sound frames written.</summary>
    public long SoundFrames { get; private set; }

    /// <summary>How long the video is, once finished; null before.</summary>
    public TimeSpan? Length { get; private set; }

    /// <summary>Whether the encoder is behind: pictures written meanwhile are left out.</summary>
    public bool IsBehind { get; set; }

    /// <inheritdoc/>
    public long FramesWritten
    {
        get
        {
            lock (_lock) return _pictures.Count;
        }
    }

    /// <inheritdoc/>
    public long FramesDropped { get; private set; }

    /// <inheritdoc/>
    public bool WritePicture(ReadOnlySpan<byte> bgra, int stride, TimeSpan time)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(stride, Options.Width * 4);
        if (bgra.Length < ((long)stride * (Options.Height - 1)) + (Options.Width * 4)) throw new ArgumentException("The pixels are fewer than the size and stride say.", nameof(bgra));
        lock (_lock)
        {
            if (_ended || _failure is not null) return false;
            if (IsBehind || (_pictures.Count > 0 && time <= _pictures[^1].Time))
            {
                FramesDropped++;
                return false;
            }
            _pictures.Add((time, bgra[0], bgra[1], bgra[2]));
            return true;
        }
    }

    /// <inheritdoc/>
    public void WriteSound(ReadOnlySpan<float> samples)
    {
        if (Options.Audio is not { } audio) throw new InvalidOperationException("The video has no sound.");
        if (samples.Length % audio.Channels != 0) throw new ArgumentException("The samples aren't whole frames.", nameof(samples));
        lock (_lock)
        {
            if (!_ended && _failure is null) SoundFrames += samples.Length / audio.Channels;
        }
    }

    /// <summary>The disk is full, or the encoder gave up: finishing fails with <paramref name="reason"/>.</summary>
    public void Fail(string reason)
    {
        ArgumentException.ThrowIfNullOrEmpty(reason);
        lock (_lock) _failure = reason;
    }

    /// <inheritdoc/>
    public Task FinishAsync(TimeSpan end)
    {
        lock (_lock)
        {
            if (_ended) throw new InvalidOperationException("The video is finished already.");
            _ended = true;
            if (_failure is null && _pictures.Count == 0) _failure = "No picture was written.";
            if (_failure is { } failure)
            {
                File.Delete(Path);
                return Task.FromException(new IOException(failure));
            }
            Length = end;
            byte[] header = [0, 0, 0, 20, (byte)'f', (byte)'t', (byte)'y', (byte)'p', (byte)'i', (byte)'s', (byte)'o', (byte)'m', 0, 0, 0, 0, (byte)'m', (byte)'p', (byte)'4', (byte)'2'];
            File.WriteAllBytes(Path, [.. header, .. BitConverter.GetBytes((long)end.TotalMilliseconds)]);
            return Task.CompletedTask;
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_ended) return;
            _ended = true;
        }
        File.Delete(Path);
    }
}
