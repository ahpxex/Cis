using System.Runtime.InteropServices;
using Cis.Interop.ObjC;

namespace Cis.Platform.MacOS;

/// <summary>
/// CoreAudio's devices sound can be played on (<see cref="IMedia.AudioOutputs"/>), and word of their changes: its
/// listeners run on a thread of CoreAudio's, and what they tell is posted, once however many properties changed.
/// </summary>
internal sealed unsafe class MacAudioDevices(MacPlatform platform)
{
    private static readonly uint[] s_watched = [CoreAudio.Devices, CoreAudio.DefaultOutputDevice, CoreAudio.DefaultInputDevice];

    private GCHandle _self;
    private int _posted;

    /// <summary>The devices or the defaults changed. Raised on the UI thread, while <see cref="Watch"/> is on.</summary>
    public event Action? Changed;

    /// <summary>What sound can be played on: every device with an output stream the system shows, the default first.</summary>
    public static IReadOnlyList<AudioOutputDevice> Outputs
    {
        get
        {
            var byDefault = CoreAudio.GetUInt32(CoreAudio.SystemObject, CoreAudio.DefaultOutputDevice);
            var outputs = new List<AudioOutputDevice>();
            foreach (var device in CoreAudio.GetUInt32Array(CoreAudio.SystemObject, CoreAudio.Devices))
            {
                if (CoreAudio.GetUInt32Array(device, CoreAudio.DeviceStreams, CoreAudio.ScopeOutput).Length == 0) continue;
                if (CoreAudio.GetUInt32(device, CoreAudio.DeviceIsHidden) != 0) continue;
                if (CoreAudio.GetString(device, CoreAudio.DeviceUid) is not { Length: > 0 } id) continue;
                var output = new AudioOutputDevice(id, CoreAudio.GetString(device, CoreAudio.ObjectName) ?? id, device == byDefault);
                if (output.IsDefault) outputs.Insert(0, output);
                else outputs.Add(output);
            }
            return outputs;
        }
    }

    /// <summary>Whether the system has a microphone. Reading it asks nothing.</summary>
    public static bool HasMicrophone => CoreAudio.GetUInt32(CoreAudio.SystemObject, CoreAudio.DefaultInputDevice) != 0;

    /// <summary>Has the system tell of changes, until <see cref="Stop"/>.</summary>
    public void Watch()
    {
        if (_self.IsAllocated) return;
        _self = GCHandle.Alloc(this);
        foreach (var selector in s_watched)
        {
            var address = new CoreAudio.PropertyAddress(selector);
            _ = CoreAudio.AudioObjectAddPropertyListener(CoreAudio.SystemObject, &address, &PropertyChanged, GCHandle.ToIntPtr(_self));
        }
    }

    /// <summary>Hears no more of them: the run ends.</summary>
    public void Stop()
    {
        if (!_self.IsAllocated) return;
        foreach (var selector in s_watched)
        {
            var address = new CoreAudio.PropertyAddress(selector);
            _ = CoreAudio.AudioObjectRemovePropertyListener(CoreAudio.SystemObject, &address, &PropertyChanged, GCHandle.ToIntPtr(_self));
        }
        // The handle stays: a listener just called may still be on its way to it (removing one doesn't wait), and it is
        // one small object for the process' life.
        _self = default;
    }

    [UnmanagedCallersOnly]
    private static int PropertyChanged(uint obj, uint count, CoreAudio.PropertyAddress* addresses, nint data)
    {
        try
        {
            var devices = (MacAudioDevices)GCHandle.FromIntPtr(data).Target!;
            devices.Post();
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
        return 0;
    }

    private void Post()
    {
        if (platform.Failed || Interlocked.Exchange(ref _posted, 1) != 0) return;
        platform.Dispatcher.Post(() =>
        {
            Volatile.Write(ref _posted, 0);
            Changed?.Invoke();
        });
    }
}

/// <summary>
/// A stream of the app's samples (<see cref="IAudioOutput"/>) on an audio queue: a few buffers of ten milliseconds, filled
/// again on the queue's thread as each is played. The queue converts them to the device's format, and one without a device
/// chosen follows the user's default.
/// </summary>
internal sealed unsafe class MacAudioOutput : IAudioOutput
{
    private const int BufferCount = 3;
    private static readonly TimeSpan s_bufferTime = TimeSpan.FromMilliseconds(10);

    private readonly MacPlatform _platform;
    private readonly MacAudioDevices _devices;
    private readonly AudioOutputDevice? _device;
    private readonly AudioFill _fill;
    private readonly Lock _lock = new();
    private readonly AudioQueue.Buffer*[] _buffers = new AudioQueue.Buffer*[BufferCount];
    private GCHandle _self;
    private nint _queue;
    private bool _playing;
    private long _frames;

    public MacAudioOutput(MacPlatform platform, MacAudioDevices devices, AudioFormat format, AudioFill fill, AudioOutputDevice? device)
    {
        _platform = platform;
        _devices = devices;
        _device = device;
        _fill = fill;
        Format = format;
        _self = GCHandle.Alloc(this);
        try
        {
            Open();
        }
        catch
        {
            Close();
            throw;
        }
        _devices.Watch();
        _devices.Changed += DevicesChanged;
    }

    /// <inheritdoc/>
    public AudioFormat Format { get; }

    /// <inheritdoc/>
    public bool IsPlaying => Volatile.Read(ref _playing);

    /// <inheritdoc/>
    public TimeSpan Filled => Format.TimeOf(Interlocked.Read(ref _frames));

    /// <inheritdoc/>
    public string? Error { get; private set; }

    /// <inheritdoc/>
    public event Action? Stopped;

    /// <inheritdoc/>
    public void Start()
    {
        CheckUsable();
        if (_playing || Error is not null) return;
        _playing = true;
        foreach (var buffer in _buffers) Fill(_queue, buffer);
        var status = AudioQueue.AudioQueueStart(_queue, 0);
        if (status != 0) Fail($"The system couldn't start playing (error {status}).");
    }

    /// <inheritdoc/>
    public void Stop()
    {
        CheckUsable();
        Silence();
    }

    public void Dispose()
    {
        if (_queue == 0) return;
        _platform.Dispatcher.VerifyAccess();
        _devices.Changed -= DevicesChanged;
        Silence();
        Close();
    }

    private void Open()
    {
        var format = AudioStreamBasicDescription.Float(Format.SampleRate, Format.Channels);
        nint queue = 0;
        Check(AudioQueue.AudioQueueNewOutput(&format, &BufferPlayed, GCHandle.ToIntPtr(_self), 0, 0, 0, &queue), "open a stream of sound");
        _queue = queue;
        if (_device is { } device)
        {
            var id = CoreFoundation.CreateString(device.Id);
            try
            {
                Check(AudioQueue.AudioQueueSetProperty(queue, AudioQueue.CurrentDevice, &id, (uint)sizeof(nint)), $"play on “{device.Name}”");
            }
            finally
            {
                CoreFoundation.CFRelease(id);
            }
        }
        var bytes = (uint)(Format.FramesIn(s_bufferTime) * Format.Channels * sizeof(float));
        for (var i = 0; i < BufferCount; i++)
        {
            AudioQueue.Buffer* buffer;
            Check(AudioQueue.AudioQueueAllocateBuffer(queue, bytes, &buffer), "open a stream of sound");
            buffer->ByteSize = bytes;
            _buffers[i] = buffer;
        }
    }

    // No fill runs once it returns: one going on is waited for, and none starts.
    private void Silence()
    {
        lock (_lock)
        {
            if (!_playing) return;
            _playing = false;
        }
        _ = AudioQueue.AudioQueueStop(_queue, 1);
    }

    private void Close()
    {
        // Immediately: it returns once the queue's thread is done with the callback.
        if (_queue != 0) _ = AudioQueue.AudioQueueDispose(_queue, 1);
        _queue = 0;
        if (_self.IsAllocated) _self.Free();
    }

    private void Fill(nint queue, AudioQueue.Buffer* buffer)
    {
        lock (_lock)
        {
            if (!_playing) return;
            var samples = new Span<float>((void*)buffer->Data, (int)(buffer->ByteSize / sizeof(float)));
            _fill(samples);
            Interlocked.Add(ref _frames, samples.Length / Format.Channels);
        }
        _ = AudioQueue.AudioQueueEnqueueBuffer(queue, buffer, 0, 0);
    }

    // The queue on a device that went away plays no more, and says nothing.
    private void DevicesChanged()
    {
        if (_queue == 0 || _device is not { } device || Error is not null) return;
        if (MacAudioDevices.Outputs.Any(output => output.Id == device.Id)) return;
        Fail($"“{device.Name}” was disconnected.");
    }

    private void Fail(string error)
    {
        var played = _playing;
        Silence();
        Error = error;
        if (played) _platform.Dispatcher.Post(TellStopped);
    }

    private void TellStopped()
    {
        if (_queue != 0) Stopped?.Invoke();
    }

    private void CheckUsable()
    {
        ObjectDisposedException.ThrowIf(_queue == 0, this);
        _platform.Dispatcher.VerifyAccess();
    }

    internal static void Check(int status, string what)
    {
        if (status != 0) throw new InvalidOperationException($"The system couldn't {what} (error {status}).");
    }

    [UnmanagedCallersOnly]
    private static void BufferPlayed(nint data, nint queue, AudioQueue.Buffer* buffer)
    {
        try
        {
            var output = (MacAudioOutput)GCHandle.FromIntPtr(data).Target!;
            if (!output._platform.Failed) output.Fill(queue, buffer);
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
    }
}

/// <summary>
/// The default microphone's samples (<see cref="IAudioInput"/>) from an audio queue, on its thread. The permission is
/// checked before it is made (<see cref="MacMedia.OpenMicrophone"/>): making one is what makes the system ask.
/// </summary>
internal sealed unsafe class MacAudioInput : IAudioInput
{
    private const int BufferCount = 4;
    private static readonly TimeSpan s_bufferTime = TimeSpan.FromMilliseconds(20);

    private readonly MacPlatform _platform;
    private readonly MacAudioDevices _devices;
    private readonly AudioHeard _heard;
    private readonly Lock _lock = new();
    private GCHandle _self;
    private nint _queue;
    private bool _listening;
    private long _frames;

    public MacAudioInput(MacPlatform platform, MacAudioDevices devices, AudioFormat format, AudioHeard heard)
    {
        _platform = platform;
        _devices = devices;
        _heard = heard;
        Format = format;
        _self = GCHandle.Alloc(this);
        try
        {
            Open();
        }
        catch
        {
            Close();
            throw;
        }
        _devices.Watch();
        _devices.Changed += DevicesChanged;
    }

    /// <inheritdoc/>
    public AudioFormat Format { get; }

    /// <inheritdoc/>
    public bool IsListening => Volatile.Read(ref _listening);

    /// <inheritdoc/>
    public string? Error { get; private set; }

    /// <inheritdoc/>
    public event Action? Stopped;

    public void Dispose()
    {
        if (!_self.IsAllocated) return;
        _platform.Dispatcher.VerifyAccess();
        Close();
    }

    private void Open()
    {
        var format = AudioStreamBasicDescription.Float(Format.SampleRate, Format.Channels);
        nint queue = 0;
        MacAudioOutput.Check(AudioQueue.AudioQueueNewInput(&format, &BufferHeard, GCHandle.ToIntPtr(_self), 0, 0, 0, &queue), "open the microphone");
        _queue = queue;
        var bytes = (uint)(Format.FramesIn(s_bufferTime) * Format.Channels * sizeof(float));
        for (var i = 0; i < BufferCount; i++)
        {
            AudioQueue.Buffer* buffer;
            MacAudioOutput.Check(AudioQueue.AudioQueueAllocateBuffer(queue, bytes, &buffer), "open the microphone");
            MacAudioOutput.Check(AudioQueue.AudioQueueEnqueueBuffer(queue, buffer, 0, 0), "open the microphone");
        }
        _listening = true;
        MacAudioOutput.Check(AudioQueue.AudioQueueStart(queue, 0), "open the microphone");
    }

    // No callback of the app's runs once it returns.
    private void Close()
    {
        lock (_lock) _listening = false;
        _devices.Changed -= DevicesChanged;
        if (_queue != 0)
        {
            _ = AudioQueue.AudioQueueStop(_queue, 1);
            _ = AudioQueue.AudioQueueDispose(_queue, 1);
        }
        _queue = 0;
        if (_self.IsAllocated) _self.Free();
    }

    private void Hear(nint queue, AudioQueue.Buffer* buffer)
    {
        lock (_lock)
        {
            if (!_listening) return;
            var samples = new ReadOnlySpan<float>((void*)buffer->Data, (int)(buffer->ByteSize / sizeof(float)));
            if (samples.Length > 0)
            {
                _heard(samples, Format.TimeOf(_frames));
                _frames += samples.Length / Format.Channels;
            }
        }
        _ = AudioQueue.AudioQueueEnqueueBuffer(queue, buffer, 0, 0);
    }

    // The queue moves to another default microphone; without any it hears nothing more, and says nothing.
    private void DevicesChanged()
    {
        if (!IsListening || MacAudioDevices.HasMicrophone) return;
        Error = "The microphone was disconnected.";
        Close();
        _platform.Dispatcher.Post(() => Stopped?.Invoke());
    }

    [UnmanagedCallersOnly]
    private static void BufferHeard(nint data, nint queue, AudioQueue.Buffer* buffer, nint startTime, uint packets, nint descriptions)
    {
        try
        {
            var input = (MacAudioInput)GCHandle.FromIntPtr(data).Target!;
            if (!input._platform.Failed) input.Hear(queue, buffer);
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
    }
}
