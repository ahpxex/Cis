using System.Globalization;
using System.Runtime.InteropServices;
using Cis.Interop.Linux;
using Cis.Threading;

namespace Cis.Platform.Linux;

/// <summary>
/// What sound can be played on (<see cref="IMedia.AudioOutputs"/>): the audio sinks GStreamer's device providers list
/// (PulseAudio's, which PipeWire serves too, or PipeWire's own), and the watching of them.
/// </summary>
internal sealed unsafe class LinuxAudioDevices(Func<Dispatcher> dispatcher) : IDisposable
{
    private IDisposable? _watch;
    private Action? _changed;
    private int _told;

    /// <summary>One came or went, or the default changed. Raised on the UI thread; watched for from the first handler on.</summary>
    public event Action? Changed
    {
        add
        {
            _changed += value;
            if (_changed is not null) Watch();
        }
        remove => _changed -= value;
    }

    /// <summary>
    /// The sinks connected, the default first. A provider that doesn't say which is the default leaves it to be the first
    /// it lists. Asks nothing; any thread.
    /// </summary>
    public static IReadOnlyList<AudioOutputDevice> Outputs
    {
        get
        {
            var outputs = new List<AudioOutputDevice>();
            Enumerate((_, output) =>
            {
                if (!outputs.Exists(known => known.Id == output.Id)) outputs.Add(output);
                return false;
            });
            var first = outputs.FindIndex(output => output.IsDefault);
            if (outputs.Count == 0) return [];
            var chosen = outputs[Math.Max(first, 0)] with { IsDefault = true };
            outputs.RemoveAt(Math.Max(first, 0));
            return [chosen, .. outputs.Select(output => output with { IsDefault = false })];
        }
    }

    /// <summary>
    /// A sink element (a reference of the caller's) playing on <paramref name="device"/>, or 0 where it isn't connected;
    /// null for the system's default, whichever that is.
    /// </summary>
    /// <remarks>
    /// PipeWire's own element never plays: its streaming thread and PipeWire's take two locks in opposite orders as the
    /// first sound comes (1.0), or PipeWire's waits for that sound holding the lock that stopping needs (1.2 on), and the
    /// app's UI thread waits with them for good. PipeWire's outputs are played on through PulseAudio's interface instead,
    /// by the same names, as every desktop's apps play.
    /// </remarks>
    /// <exception cref="InvalidOperationException">It can't be played on, saying why.</exception>
    public static nint CreateSink(AudioOutputDevice? device)
    {
        if (device is null)
        {
            var any = Gst.Make("autoaudiosink");
            return any != 0 ? any : throw new InvalidOperationException("GStreamer can't play sound: autoaudiosink (gst-plugins-good) isn't installed.");
        }
        nint sink = 0;
        Enumerate((found, output) =>
        {
            if (output.Id != device.Id) return false;
            sink = GstDevices.CreateElement(found);
            return true;
        });
        // PipeWire's plays on the node of a path.
        if (sink == 0 || !GLib.HasProperty(sink, "path"u8)) return sink;
        GStreamer.gst_object_unref(sink);
        return CreatePulseSink(device);
    }

    private static nint CreatePulseSink(AudioOutputDevice device)
    {
        var sink = Gst.Make("pulsesink");
        if (sink == 0) throw new InvalidOperationException($"{device.Name} can't be played on: GStreamer's pulsesink (gst-plugins-good) isn't installed.");
        GLib.SetString(sink, "device"u8, device.Id);
        // Ready, it is connected to the server, and knows the output it is to play on.
        var isServed = GStreamer.gst_element_set_state(sink, GStreamer.StateReady) != GStreamer.StateChangeFailure;
        var name = isServed ? GLib.GetString(sink, "device-name"u8) : null;
        _ = GStreamer.gst_element_set_state(sink, GStreamer.StateNull);
        if (name is not null) return sink;
        GStreamer.gst_object_unref(sink);
        throw new InvalidOperationException(isServed
            ? $"{device.Name} can't be played on: PulseAudio's server has no such output."
            : $"{device.Name} can't be played on: nothing answers as PulseAudio's server (for PipeWire that is pipewire-pulse).");
    }

    private void Watch()
    {
        _watch ??= GstDevices.Watch(() =>
        {
            // Those there already come one after another as it starts: told once for all that come together.
            if (Interlocked.Exchange(ref _told, 1) != 0) return;
            dispatcher().Post(() =>
            {
                Volatile.Write(ref _told, 0);
                if (_watch is not null) _changed?.Invoke();
            });
        });
    }

    public void Dispose()
    {
        _watch?.Dispose();
        _watch = null;
    }

    // Calls visit with each sink listed, and what it is, until visit says it is done.
    private static void Enumerate(Func<nint, AudioOutputDevice, bool> visit) =>
        GstDevices.Visit("Audio/Sink", device => Describe(device) is { } output && visit(device, output));

    private static AudioOutputDevice? Describe(nint device)
    {
        var name = GLib.TakeUtf8(GStreamer.gst_device_get_display_name(device));
        var properties = GStreamer.gst_device_get_properties(device);
        if (properties == 0) return name is { Length: > 0 } ? new AudioOutputDevice(name, name, false) : null;
        try
        {
            var id = Gst.String(properties, "node.name"u8) ?? Gst.String(properties, "device.string"u8) ?? Gst.String(properties, "device.name"u8) ?? name;
            if (string.IsNullOrEmpty(id)) return null;
            int isDefault;
            fixed (byte* field = "is-default"u8)
            {
                if (GStreamer.gst_structure_get_boolean(properties, field, &isDefault) == 0) isDefault = 0;
            }
            return new AudioOutputDevice(id, string.IsNullOrWhiteSpace(name) ? id : name, isDefault != 0);
        }
        finally
        {
            GStreamer.gst_structure_free(properties);
        }
    }
}

/// <summary>
/// Sound the app makes (<see cref="IAudioOutput"/>): a thread asks the app for ten milliseconds at a time and gives them
/// to a pipeline's <c>appsrc</c>, waiting while it holds two; the sink (<see cref="LinuxAudioDevices.CreateSink"/>)
/// plays them, with a buffer of forty milliseconds where it lets that be said.
/// </summary>
internal sealed unsafe class LinuxAudioOutput : IAudioOutput
{
    private const int BlockTime = 10;

    private readonly Dispatcher _dispatcher;
    private readonly AudioFill _fill;
    private readonly float[] _block;
    private readonly Lock _gate = new();
    private readonly ManualResetEventSlim _started = new();
    private readonly nint _pipeline;
    private readonly nint _source;
    private readonly GstBusWatch _watch;
    private readonly Thread _thread;
    private long _frames;
    private volatile bool _playing;
    private volatile bool _closing;

    public LinuxAudioOutput(Dispatcher dispatcher, AudioFormat format, AudioFill fill, AudioOutputDevice? device)
    {
        _dispatcher = dispatcher;
        _fill = fill;
        Format = format;
        var frames = format.SampleRate * BlockTime / 1000;
        _block = new float[frames * format.Channels];
        var sink = LinuxAudioDevices.CreateSink(device);
        if (sink == 0) throw new InvalidOperationException($"{device!.Name} isn't connected.");
        try
        {
            _pipeline = Gst.ParsePipeline(string.Create(CultureInfo.InvariantCulture,
                $"appsrc name=source format=time block=true max-bytes={_block.Length * sizeof(float) * 2} caps=\"{Caps(format)}\" ! audioconvert ! audioresample name=last"));
            var last = Gst.ByName(_pipeline, "last"u8);
            // The pipeline takes a reference of its own.
            var linked = GStreamer.gst_bin_add(_pipeline, sink) != 0 && GStreamer.gst_element_link(last, sink) != 0;
            GStreamer.gst_object_unref(last);
            if (!linked) throw new InvalidOperationException("GStreamer can't link its audio sink.");
            _source = Gst.ByName(_pipeline, "source"u8);
            // Its device, but not its sound, is opened now: what can't be opened says so here.
            if (GStreamer.gst_element_set_state(_pipeline, GStreamer.StateReady) == GStreamer.StateChangeFailure)
                throw new InvalidOperationException($"The sound can't be played: {Gst.TakeError(_pipeline) ?? "GStreamer said nothing more"}");
            Hurry(sink);
        }
        catch
        {
            Free();
            throw;
        }
        finally
        {
            GStreamer.gst_object_unref(sink);
        }
        _watch = GstBusWatch.Start(_pipeline, GStreamer.MessageError | GStreamer.MessageEos, Told, "Cis sound");
        _thread = new Thread(Run) { IsBackground = true, Name = "Cis sound source", Priority = ThreadPriority.Highest };
        _thread.Start();
    }

    /// <inheritdoc/>
    public AudioFormat Format { get; }

    /// <inheritdoc/>
    public bool IsPlaying => _playing;

    /// <inheritdoc/>
    public TimeSpan Filled => Format.TimeOf(Interlocked.Read(ref _frames));

    /// <inheritdoc/>
    public string? Error { get; private set; }

    /// <inheritdoc/>
    public event Action? Stopped;

    /// <summary>The caps of <paramref name="format"/>'s samples.</summary>
    internal static string Caps(AudioFormat format) =>
        string.Create(CultureInfo.InvariantCulture, $"audio/x-raw,format={(BitConverter.IsLittleEndian ? "F32LE" : "F32BE")},rate={format.SampleRate},channels={format.Channels},layout=interleaved");

    /// <inheritdoc/>
    public void Start()
    {
        CheckUsable();
        if (_playing || Error is not null) return;
        _ = GStreamer.gst_element_set_state(_pipeline, GStreamer.StatePlaying);
        _playing = true;
        _started.Set();
    }

    /// <inheritdoc/>
    public void Stop()
    {
        CheckUsable();
        Pause();
    }

    public void Dispose()
    {
        if (_closing) return;
        _dispatcher.VerifyAccess();
        Pause();
        _closing = true;
        _started.Set();
        _watch.Stop();
        // What waits to give the source more returns as it stops.
        _ = GStreamer.gst_element_set_state(_pipeline, GStreamer.StateNull);
        _thread.Join();
        _started.Dispose();
        Free();
    }

    private void Pause()
    {
        if (!_playing) return;
        _started.Reset();
        // The app isn't asked once this has the gate.
        lock (_gate) _playing = false;
        _ = GStreamer.gst_element_set_state(_pipeline, GStreamer.StatePaused);
    }

    // autoaudiosink's own is the one it chose, named after itself.
    private void Hurry(nint sink)
    {
        foreach (var name in (ReadOnlySpan<string>)["pulse", "alsa"])
        {
            fixed (byte* text = GLib.Utf8Z($"{Name(sink)}-actual-sink-{name}"))
            {
                var chosen = GStreamer.gst_bin_get_by_name(_pipeline, text);
                if (chosen == 0) continue;
                Buffers(chosen);
                GStreamer.gst_object_unref(chosen);
                return;
            }
        }
        Buffers(sink);

        static void Buffers(nint element)
        {
            Gst.Set(element, "buffer-time"u8, "40000");
            Gst.Set(element, "latency-time"u8, "10000");
        }
    }

    private static string Name(nint element) => GLib.TakeUtf8(GStreamer.gst_object_get_name(element)) ?? "";

    private void Run()
    {
        try
        {
            while (true)
            {
                if (!_playing)
                {
                    if (_closing) return;
                    // Dispose sets it a last time.
                    _started.Wait();
                    if (_closing) return;
                }
                nint buffer;
                lock (_gate)
                {
                    if (!_playing) continue;
                    var samples = _block.AsSpan();
                    samples.Clear();
                    _fill(samples);
                    var frames = samples.Length / Format.Channels;
                    var start = Interlocked.Read(ref _frames);
                    var time = Nanoseconds(start);
                    buffer = Gst.Buffer(MemoryMarshal.AsBytes(samples), time, Nanoseconds(start + frames) - time);
                    Interlocked.Exchange(ref _frames, start + frames);
                }
                if (GStreamerApp.gst_app_src_push_buffer(_source, buffer) != GStreamer.FlowOk) return;
            }
        }
        catch (Exception e)
        {
            LinuxPlatform.ReportFailure(e);
        }
    }

    private long Nanoseconds(long frames) => (long)((decimal)frames * GStreamer.Second / Format.SampleRate);

    private void Told(nint message)
    {
        var error = GStreamer.MessageType(message) == GStreamer.MessageError ? Gst.ErrorText(message) : "The sound ended.";
        _dispatcher.Post(() =>
        {
            if (_closing || Error is not null) return;
            var played = _playing;
            Pause();
            Error = error;
            if (played) Stopped?.Invoke();
        });
    }

    private void Free()
    {
        if (_pipeline != 0) _ = GStreamer.gst_element_set_state(_pipeline, GStreamer.StateNull);
        if (_source != 0) GStreamer.gst_object_unref(_source);
        if (_pipeline != 0) GStreamer.gst_object_unref(_pipeline);
    }

    private void CheckUsable()
    {
        ObjectDisposedException.ThrowIf(_closing, this);
        _dispatcher.VerifyAccess();
    }
}

/// <summary>
/// The microphone's samples (<see cref="IAudioInput"/>): the system's audio source (<c>autoaudiosrc</c>) into an
/// <c>appsink</c>, whose buffers a thread takes as they come and hands the app.
/// </summary>
internal sealed unsafe class LinuxAudioInput : IAudioInput
{
    private readonly Dispatcher _dispatcher;
    private readonly AudioHeard _heard;
    private readonly nint _pipeline;
    private readonly nint _sink;
    private readonly GstBusWatch _watch;
    private readonly Thread _thread;
    private volatile bool _listening = true;
    private bool _disposed;

    /// <param name="source">The source to listen to, as a single <c>gst-launch</c> element.</param>
    public LinuxAudioInput(Dispatcher dispatcher, AudioFormat format, AudioHeard heard, string source)
    {
        _dispatcher = dispatcher;
        _heard = heard;
        Format = format;
        try
        {
            _pipeline = Gst.ParsePipeline($"{source} name=microphone ! audioconvert ! audioresample ! {LinuxAudioOutput.Caps(format)} ! appsink name=sink sync=false");
            _sink = Gst.ByName(_pipeline, "sink"u8);
            if (GStreamer.gst_element_set_state(_pipeline, GStreamer.StatePlaying) == GStreamer.StateChangeFailure)
                throw new InvalidOperationException($"The microphone can't be opened: {Gst.TakeError(_pipeline) ?? "GStreamer said nothing more"}");
        }
        catch
        {
            Free();
            throw;
        }
        _watch = GstBusWatch.Start(_pipeline, GStreamer.MessageError | GStreamer.MessageEos, Told, "Cis microphone");
        _thread = new Thread(Run) { IsBackground = true, Name = "Cis microphone samples" };
        _thread.Start();
    }

    /// <inheritdoc/>
    public AudioFormat Format { get; }

    /// <inheritdoc/>
    public bool IsListening => _listening;

    /// <inheritdoc/>
    public string? Error { get; private set; }

    /// <inheritdoc/>
    public event Action? Stopped;

    public void Dispose()
    {
        if (_disposed) return;
        _dispatcher.VerifyAccess();
        _disposed = true;
        _listening = false;
        _watch.Stop();
        // What waits for the next samples returns as the sink stops.
        _ = GStreamer.gst_element_set_state(_pipeline, GStreamer.StateNull);
        _thread.Join();
        Free();
    }

    private void Run()
    {
        try
        {
            long frames = 0;
            while (_listening)
            {
                var sample = GStreamerApp.gst_app_sink_pull_sample(_sink);
                if (sample == 0) return;
                try
                {
                    var buffer = GStreamer.gst_sample_get_buffer(sample);
                    GStreamer.MapInfo map;
                    if (buffer == 0 || GStreamer.gst_buffer_map(buffer, &map, GStreamer.MapRead) == 0) continue;
                    try
                    {
                        var samples = new ReadOnlySpan<float>(map.Data, (int)map.Size / sizeof(float));
                        if (_listening && !samples.IsEmpty) _heard(samples, Format.TimeOf(frames));
                        frames += samples.Length / Format.Channels;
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
        }
        catch (Exception e)
        {
            LinuxPlatform.ReportFailure(e);
        }
    }

    private void Told(nint message)
    {
        var error = GStreamer.MessageType(message) == GStreamer.MessageError ? Gst.ErrorText(message) : "The microphone went away.";
        _dispatcher.Post(() =>
        {
            if (_disposed || Error is not null) return;
            _listening = false;
            Error = error;
            Stopped?.Invoke();
        });
    }

    private void Free()
    {
        if (_pipeline != 0) _ = GStreamer.gst_element_set_state(_pipeline, GStreamer.StateNull);
        if (_sink != 0) GStreamer.gst_object_unref(_sink);
        if (_pipeline != 0) GStreamer.gst_object_unref(_pipeline);
    }
}
