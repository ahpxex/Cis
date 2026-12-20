using System.Runtime.InteropServices;
using Cis.Interop.Linux;
using Cis.Threading;

namespace Cis.Platform.Linux;

/// <summary>
/// Records the default microphone into an MPEG-4 audio file (<see cref="IAudioRecorder"/>) with a GStreamer pipeline
/// (<see cref="Describe"/>): the system's audio source (<c>autoaudiosrc</c>: PulseAudio's, which PipeWire serves too, or
/// PipeWire's own), converted to 16-bit PCM at 44.1 kHz in mono, measured by <c>level</c>, encoded as AAC by the best
/// encoder installed (<see cref="Encoders"/>) and written by <c>mp4mux</c>; one pipeline per recording.
/// </summary>
/// <remarks>
/// <para>
/// The microphone's permission is checked before the pipeline is made (<see cref="LinuxMedia.Authorize"/>), and the
/// source is opened on its own before the rest, so a microphone that can't be opened fails before the file is touched.
/// A probe on the level's output (16-bit mono PCM) passes each buffer while recording, timed by the samples written before it, so a
/// pause (when buffers are let go of) leaves no gap and <see cref="Duration"/> is the samples written; the probe runs
/// on the pipeline's streaming thread under the lock the recorder's state changes under. The level of the last tenth
/// of a second comes on the pipeline's bus.
/// </para>
/// <para>
/// An error, or the stream's end without the app stopping it (the microphone went away), stops the recording on the
/// system's side: in posted work, if that recording is still the one made, its file is removed and the app told. A
/// recording the app stops lets no more samples through, then the stream's end is sent through the encoder and the
/// muxer, which writes the file's index, and the pipeline is stopped once its end reached the file: the file is
/// complete once <see cref="Stop"/> returns.
/// </para>
/// </remarks>
internal sealed unsafe class LinuxAudioRecorder : IAudioRecorder
{
    internal const int SampleRate = 44_100;

    /// <summary>GStreamer's AAC encoders, best first: Fraunhofer's, FFmpeg's (gst-libav), VisualOn's, then FAAC.</summary>
    internal static readonly string[] Encoders = ["fdkaacenc", "avenc_aac", "voaacenc", "faac"];

    /// <summary>How long a recording the app stops may take to finish its file.</summary>
    private static readonly TimeSpan s_finishing = TimeSpan.FromSeconds(10);

    private readonly Dispatcher _dispatcher;
    private readonly Func<PermissionKind, PermissionStatus> _readPermission;
    private readonly Func<string?> _microphone;
    private readonly Lock _gate = new();
    private Recording? _recording;
    private TimeSpan _recorded;
    private bool _disposed;

    /// <param name="microphone">The source to record, as a single <c>gst-launch</c> element; null for the default microphone.</param>
    public LinuxAudioRecorder(Dispatcher dispatcher, Func<PermissionKind, PermissionStatus> readPermission, Func<string?> microphone)
    {
        _dispatcher = dispatcher;
        _readPermission = readPermission;
        _microphone = microphone;
    }

    /// <inheritdoc/>
    public RecorderState State { get; private set; }

    /// <inheritdoc/>
    public string? Path { get; private set; }

    /// <inheritdoc/>
    public string? Error { get; private set; }

    /// <inheritdoc/>
    public TimeSpan Duration
    {
        get
        {
            lock (_gate) return _recording is { } recording ? recording.Duration : _recorded;
        }
    }

    /// <inheritdoc/>
    public AudioLevel Level
    {
        get
        {
            lock (_gate) return State == RecorderState.Recording && _recording is { } recording ? recording.Level : AudioLevel.Silence;
        }
    }

    /// <inheritdoc/>
    public event Action? Changed;

    /// <summary>
    /// The pipeline of a recording from <paramref name="source"/> (one element) encoded by <paramref name="encoder"/>:
    /// the elements named <c>microphone</c>, <c>level</c> (whose output is the 16-bit PCM recorded, converted after it
    /// to what the encoder takes) and <c>file</c>.
    /// </summary>
    internal static string Describe(string source, string encoder) =>
        $"{source} name=microphone ! audioconvert ! audioresample ! audio/x-raw,format=S16LE,rate={SampleRate},channels=1 ! " +
        $"level name=level interval=100000000 post-messages=true ! audioconvert ! {encoder} ! mp4mux ! filesink name=file";

    /// <inheritdoc/>
    public void Start(string path)
    {
        CheckUsable();
        ArgumentException.ThrowIfNullOrEmpty(path);
        if (!System.IO.Path.IsPathFullyQualified(path)) throw new ArgumentException("A recording goes to a full path.", nameof(path));
        if (State != RecorderState.Stopped) throw new InvalidOperationException("The recorder is recording already.");
        // Before the microphone is touched.
        LinuxMedia.Authorize(_readPermission(PermissionKind.Microphone), PermissionKind.Microphone);
        var source = _microphone();
        if (source is null && !LinuxMicrophones.Any()) throw new InvalidOperationException("The system can't record: there is no microphone.");
        var encoder = Gst.FirstInstalled(Encoders)
            ?? throw new InvalidOperationException("The system can't record: GStreamer has no AAC encoder (gst-libav's avenc_aac, or fdkaacenc, voaacenc or faac) installed.");
        if (!Gst.HasElement("mp4mux")) throw new InvalidOperationException("The system can't record: GStreamer's mp4mux (gst-plugins-good) isn't installed.");

        var existed = File.Exists(path);
        var recording = new Recording(this, path);
        try
        {
            recording.Open(Describe(source ?? "autoaudiosrc", encoder));
        }
        catch
        {
            recording.Dispose();
            // A file is removed only if the recording made it: one there before stays.
            if (!existed) DeleteFile(path);
            throw;
        }
        lock (_gate)
        {
            _recording = recording;
            Path = path;
            Error = null;
            _recorded = TimeSpan.Zero;
            State = RecorderState.Recording;
        }
        recording.Watch();
    }

    /// <inheritdoc/>
    public void Pause()
    {
        CheckUsable();
        lock (_gate)
        {
            if (State == RecorderState.Recording) State = RecorderState.Paused;
        }
    }

    /// <inheritdoc/>
    public void Resume()
    {
        CheckUsable();
        lock (_gate)
        {
            if (State == RecorderState.Paused) State = RecorderState.Recording;
        }
    }

    /// <inheritdoc/>
    public void Stop()
    {
        CheckUsable();
        Recording? recording;
        lock (_gate)
        {
            if (State == RecorderState.Stopped) return;
            recording = _recording;
            _recording = null;
            State = RecorderState.Stopped;
            if (recording is not null) _recorded = recording.Duration;
        }
        if (recording is null || recording.Finish() is not { } failure) return;
        // The file couldn't be finished (the disk is full): it goes, as a recording that failed midway does.
        DeleteFile(recording.Path);
        Error = $"The recording couldn't be finished: {failure}";
        _dispatcher.Post(() =>
        {
            if (!_disposed) Changed?.Invoke();
        });
    }

    public void Dispose()
    {
        if (_disposed) return;
        _dispatcher.VerifyAccess();
        if (State != RecorderState.Stopped) Stop();
        _disposed = true;
    }

    // The recording failed on the system's side (told on its bus's thread): handled in posted work, for the recording
    // still made then.
    private void Told(Recording recording, string reason) => _dispatcher.Post(() =>
    {
        if (_disposed) return;
        lock (_gate)
        {
            if (_recording != recording) return;
            _recording = null;
            _recorded = recording.Duration;
            State = RecorderState.Stopped;
        }
        recording.Dispose();
        DeleteFile(recording.Path);
        Error = reason;
        Changed?.Invoke();
    });

    private static void DeleteFile(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
            // Nothing more can be done.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private void CheckUsable()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _dispatcher.VerifyAccess();
    }

    /// <summary>One recording: its pipeline, the samples it wrote and their level.</summary>
    private sealed class Recording(LinuxAudioRecorder recorder, string path) : IDisposable
    {
        private readonly ManualResetEventSlim _finished = new();
        private nint _pipeline;
        private nint _pad;
        private nuint _probe;
        private GstBusWatch? _watch;
        private volatile bool _stopping;
        // Why the pipeline ended, once _finished is set: GStreamer's error, or null for the stream's end.
        private string? _failure;
        // Under the recorder's gate.
        private long _written;

        public string Path { get; } = path;

        /// <summary>The level of the last tenth of a second; under the recorder's gate.</summary>
        public AudioLevel Level { get; private set; } = AudioLevel.Silence;

        /// <summary>How much was written; under the recorder's gate.</summary>
        public TimeSpan Duration => TimeSpan.FromTicks(_written * TimeSpan.TicksPerSecond / SampleRate);

        /// <summary>Makes the pipeline and starts it, its source first.</summary>
        /// <exception cref="InvalidOperationException">The microphone, or the file, can't be opened, saying why.</exception>
        public void Open(string description)
        {
            _pipeline = Gst.ParsePipeline(description);
            var file = Gst.ByName(_pipeline, "file"u8);
            try
            {
                GLib.SetString(file, "location"u8, Path);
            }
            finally
            {
                GStreamer.gst_object_unref(file);
            }
            var level = Gst.ByName(_pipeline, "level"u8);
            try
            {
                fixed (byte* src = "src"u8)
                {
                    _pad = GStreamer.gst_element_get_static_pad(level, src);
                }
            }
            finally
            {
                GStreamer.gst_object_unref(level);
            }
            if (_pad == 0) throw new InvalidOperationException("GStreamer's level element has no output.");
            _probe = GStreamer.gst_pad_add_probe(_pad, GStreamer.PadProbeTypeBuffer, &Pass, GCHandle.ToIntPtr(GCHandle.Alloc(this)), &FreeHandle);

            // The source alone first, as far as paused, where a source has opened its device: a microphone that can't
            // be reached fails before the file is opened (as the pipeline starts, its sinks change state before its
            // sources). A live source (a microphone) gives nothing until the pipeline plays.
            var microphone = Gst.ByName(_pipeline, "microphone"u8);
            try
            {
                if (GStreamer.gst_element_set_state(microphone, GStreamer.StatePaused) == GStreamer.StateChangeFailure)
                    throw new InvalidOperationException($"The system can't record: the microphone can't be opened ({Gst.TakeError(_pipeline) ?? "GStreamer said nothing more"}).");
            }
            finally
            {
                GStreamer.gst_object_unref(microphone);
            }
            if (GStreamer.gst_element_set_state(_pipeline, GStreamer.StatePlaying) == GStreamer.StateChangeFailure)
                throw new InvalidOperationException($"The system can't record: {Gst.TakeError(_pipeline) ?? "GStreamer said nothing more"}");
        }

        /// <summary>Starts following the pipeline's bus, once the recorder made it its recording.</summary>
        public void Watch() =>
            _watch = GstBusWatch.Start(_pipeline, GStreamer.MessageError | GStreamer.MessageEos | GStreamer.MessageElement, Told, "Cis recording");

        /// <summary>
        /// Sends the stream's end through the encoder and muxer and waits for it to reach the file, then stops; the
        /// reason it couldn't be finished, or null. A pipeline that ended on its own before (its failure not yet handled
        /// on the UI thread) isn't sent it: the file is complete if the stream's end reached it, and broken on an error.
        /// </summary>
        public string? Finish()
        {
            _stopping = true;
            if (!_finished.IsSet) _ = GStreamer.gst_element_send_event(_pipeline, GStreamer.gst_event_new_eos());
            var finished = _finished.Wait(s_finishing);
            Dispose();
            return finished ? _failure : $"its end didn't reach the file within {s_finishing.TotalSeconds:0} seconds.";
        }

        /// <summary>Stops the pipeline and lets it go.</summary>
        public void Dispose()
        {
            var watch = _watch;
            _watch = null;
            watch?.Stop();
            if (_pipeline != 0) _ = GStreamer.gst_element_set_state(_pipeline, GStreamer.StateNull);
            if (_pad != 0)
            {
                // Lets go of the probe's handle.
                if (_probe != 0) GStreamer.gst_pad_remove_probe(_pad, _probe);
                GStreamer.gst_object_unref(_pad);
            }
            if (_pipeline != 0) GStreamer.gst_object_unref(_pipeline);
            _pad = _pipeline = 0;
            _probe = 0;
            _finished.Dispose();
        }

        // A message of the pipeline's bus, on the watch's thread.
        private void Told(nint message)
        {
            var type = GStreamer.MessageType(message);
            if (type == GStreamer.MessageElement)
            {
                var structure = GStreamer.gst_message_get_structure(message);
                if (!Gst.HasName(structure, "level"u8)) return;
                var level = new AudioLevel(Decibels(Gst.FirstDouble(structure, "rms"u8)), Decibels(Gst.FirstDouble(structure, "peak"u8)));
                lock (recorder._gate) Level = level;
                return;
            }
            // The first end counts (an error may follow the stream's end, or come again).
            if (_finished.IsSet) return;
            var failure = type == GStreamer.MessageError ? Gst.ErrorText(message) : null;
            _failure = failure;
            _finished.Set();
            if (!_stopping) recorder.Told(this, failure is null ? "The recording stopped: the microphone went away." : $"The recording stopped: {failure}");
        }

        // A level element's decibels, kept within silence and full scale.
        private static float Decibels(double? value) =>
            value is { } decibels && !double.IsNaN(decibels) ? (float)Math.Clamp(decibels, AudioLevel.Silence.Average, 0) : AudioLevel.Silence.Average;

        // A buffer of 16-bit mono PCM on its way to the encoder (on the streaming thread): let through, timed by what was written before
        // it, while recording; let go of otherwise.
        private int Pass(GStreamer.PadProbeInfo* info)
        {
            lock (recorder._gate)
            {
                if (recorder._recording != this || recorder.State != RecorderState.Recording) return GStreamer.PadProbeDrop;
                var buffer = GStreamer.gst_mini_object_make_writable(info->Data);
                info->Data = buffer;
                var samples = (long)GStreamer.gst_buffer_get_size(buffer) / sizeof(short);
                var header = GStreamer.BufferHeader(buffer);
                var start = Nanoseconds(_written);
                _written += samples;
                header->Pts = (ulong)start;
                header->Dts = GStreamer.ClockTimeNone;
                header->Duration = (ulong)(Nanoseconds(_written) - start);
                return GStreamer.PadProbeOk;
            }
        }

        private static long Nanoseconds(long samples) => samples * GStreamer.Second / SampleRate;

        [UnmanagedCallersOnly]
        private static int Pass(nint pad, GStreamer.PadProbeInfo* info, nint self)
        {
            try
            {
                return ((Recording)GCHandle.FromIntPtr(self).Target!).Pass(info);
            }
            catch (Exception e)
            {
                LinuxPlatform.ReportFailure(e);
                return GStreamer.PadProbeDrop;
            }
        }

        [UnmanagedCallersOnly]
        private static void FreeHandle(nint self)
        {
            try
            {
                GCHandle.FromIntPtr(self).Free();
            }
            catch (Exception e)
            {
                LinuxPlatform.ReportFailure(e);
            }
        }
    }
}

/// <summary>The microphones GStreamer's device providers list: their audio sources that aren't another device's monitor.</summary>
internal static unsafe class LinuxMicrophones
{
    /// <summary>Whether the system has a microphone. Asks nothing; any thread.</summary>
    public static bool Any()
    {
        var monitor = GStreamer.gst_device_monitor_new();
        GLib.List* devices = null;
        try
        {
            fixed (byte* classes = "Audio/Source"u8)
            {
                _ = GStreamer.gst_device_monitor_add_filter(monitor, classes, 0);
            }
            devices = GStreamer.gst_device_monitor_get_devices(monitor);
            for (var node = devices; node is not null; node = node->Next)
            {
                var properties = GStreamer.gst_device_get_properties(node->Data);
                if (properties == 0) return true;
                try
                {
                    // PulseAudio's provider lists each output's monitor as a source too.
                    if (Gst.String(properties, "device.class"u8) != "monitor") return true;
                }
                finally
                {
                    GStreamer.gst_structure_free(properties);
                }
            }
            return false;
        }
        finally
        {
            for (var node = devices; node is not null; node = node->Next) GStreamer.gst_object_unref(node->Data);
            if (devices is not null) GLib.g_list_free(devices);
            GStreamer.gst_object_unref(monitor);
        }
    }
}
