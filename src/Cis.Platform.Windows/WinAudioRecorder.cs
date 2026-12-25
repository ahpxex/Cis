using System.Runtime.InteropServices.Marshalling;
using Cis.Interop.Windows;

namespace Cis.Platform.Windows;

/// <summary>
/// Records the default microphone into an MPEG-4 audio file (<see cref="IAudioRecorder"/>): Media Foundation's source of
/// the console role's default capture device, read by a source reader that converts it to 16-bit PCM at 44.1 kHz in
/// mono, into a sink writer that encodes AAC (<see cref="M4aWriter"/>); one source, reader and writer per recording.
/// </summary>
/// <remarks>
/// <para>
/// The microphone's permission is checked before its source is made (<see cref="WinMedia.Authorize"/>). Each read is
/// answered on a thread of Media Foundation's, where the samples go to the writer (unless paused, when they are let
/// go of), their level is measured (<see cref="LevelMeter"/>), and the next read asked for. The writer's samples are
/// timed by what was written, so a pause leaves no gap and <see cref="Duration"/> is the samples written.
/// </para>
/// <para>
/// A read that fails, or the stream's end (the microphone went away), stops the recording on the system's side: in
/// posted work, if that recording is still the one made, its file is removed and the app told. A recording the app
/// stops is stopped under the lock reads write under, so no sample is written after, then finished: the file is
/// complete once <see cref="Stop"/> returns.
/// </para>
/// </remarks>
internal sealed unsafe partial class WinAudioRecorder : IAudioRecorder
{
    private readonly WinPlatform _platform;
    private readonly Func<PermissionKind, PermissionStatus> _readPermission;
    private readonly Func<nint, nint> _openReader;
    private readonly Lock _gate = new();
    private Recording? _recording;
    private TimeSpan _recorded;
    private bool _disposed;

    /// <param name="openReader">Makes the reader with the attributes given, or gives 0 for the default microphone's.</param>
    public WinAudioRecorder(WinPlatform platform, Func<PermissionKind, PermissionStatus> readPermission, Func<nint, nint> openReader)
    {
        _platform = platform;
        _readPermission = readPermission;
        _openReader = openReader;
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
            lock (_gate) return _recording is { } recording ? recording.Writer.Duration : _recorded;
        }
    }

    /// <inheritdoc/>
    public AudioLevel Level
    {
        get
        {
            lock (_gate) return State == RecorderState.Recording && _recording is { } recording ? recording.Meter.Level : AudioLevel.Silence;
        }
    }

    /// <inheritdoc/>
    public event Action? Changed;

    /// <inheritdoc/>
    public void Start(string path)
    {
        CheckUsable();
        ArgumentException.ThrowIfNullOrEmpty(path);
        if (!System.IO.Path.IsPathFullyQualified(path)) throw new ArgumentException("A recording goes to a full path.", nameof(path));
        if (State != RecorderState.Stopped) throw new InvalidOperationException("The recorder is recording already.");
        // Before the microphone is touched: a device source made while the switch is off fails without saying why.
        WinMedia.Authorize(_readPermission(PermissionKind.Microphone), PermissionKind.Microphone);

        var recording = new Recording(this);
        try
        {
            recording.Open(path, _openReader);
        }
        catch
        {
            // A file is removed only once the writer made it: one there before stays where nothing was recorded.
            var made = recording.HasWriter;
            recording.Close(finish: false);
            if (made) DeleteFile(path);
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
        recording.ReadNext();
    }

    // Asks the recording's reader for more, while the recording is still the recorder's: under the lock its closing
    // takes, so the reader isn't let go of meanwhile.
    private void ReadMore(Recording recording)
    {
        lock (_gate)
        {
            if (_recording == recording) recording.ReadNext();
        }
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
            if (recording is not null) _recorded = recording.Writer.Duration;
        }
        if (recording is null) return;
        try
        {
            recording.Close(finish: true);
        }
        catch (WindowsException e)
        {
            // The file couldn't be finished (the disk is full): it goes, as a recording that failed midway does.
            DeleteFile(recording.Path);
            Error = $"The recording couldn't be finished: {e.Message}";
            Raise();
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _platform.Dispatcher.VerifyAccess();
        if (State != RecorderState.Stopped) Stop();
        _disposed = true;
    }

    // A read was answered on Media Foundation's thread: the samples written (unless paused) and measured.
    private bool Write(Recording recording, ReadOnlySpan<short> samples)
    {
        lock (_gate)
        {
            if (_recording != recording) return false;
            if (State != RecorderState.Recording) return true;
            recording.Writer.Write(samples);
            recording.Meter.Add(samples);
            return true;
        }
    }

    // The recording failed on the system's side (on Media Foundation's thread): handled in posted work, for the
    // recording still made then.
    private void Told(Recording recording, string reason) => _platform.Dispatcher.Post(() =>
    {
        if (_disposed) return;
        lock (_gate)
        {
            if (_recording != recording) return;
            _recording = null;
            _recorded = recording.Writer.Duration;
            State = RecorderState.Stopped;
        }
        recording.Close(finish: false);
        DeleteFile(recording.Path);
        Error = reason;
        Changed?.Invoke();
    });

    private void Raise() => _platform.Dispatcher.Post(() =>
    {
        if (!_disposed) Changed?.Invoke();
    });

    private static void DeleteFile(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
            // Held by something else for a moment (an indexer, an antivirus scan): left, as nothing more can be done.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private void CheckUsable()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _platform.Dispatcher.VerifyAccess();
    }

    /// <summary>A reader with the attributes given of the console role's default microphone, which the caller owns and which lets go of it.</summary>
    /// <exception cref="InvalidOperationException">There is no microphone, or it can't be opened.</exception>
    internal static IMFSourceReader* OpenMicrophone(IMFAttributes* readerAttributes)
    {
        IMFAttributes* attributes = null;
        IMFMediaSource* source = null;
        try
        {
            Com.ThrowIfFailed(MediaFoundation.MFCreateAttributes(&attributes, 2), "MFCreateAttributes");
            attributes->Set(MediaFoundation.DevSourceType, MediaFoundation.DevSourceAudioCapture);
            attributes->Set(MediaFoundation.DevSourceAudioRole, MediaFoundation.RoleConsole);
            var hr = MediaFoundation.MFCreateDeviceSource(attributes, &source);
            if (hr < 0) throw new InvalidOperationException($"There is no microphone, or it is in use (0x{hr:X8}).");
            IMFSourceReader* reader = null;
            // The reader shuts the source down as it is let go of.
            hr = MediaFoundation.MFCreateSourceReaderFromMediaSource(source, readerAttributes, &reader);
            if (hr < 0)
            {
                _ = source->Shutdown();
                throw new InvalidOperationException($"The microphone can't be read (0x{hr:X8}).");
            }
            return reader;
        }
        finally
        {
            Com.Release(ref source);
            Com.Release(ref attributes);
        }
    }

    /// <summary>One recording: its reader, its writer and the meter of what it read.</summary>
    private sealed class Recording(WinAudioRecorder recorder) : IDisposable
    {
        private readonly MediaFoundationUse _foundation = new();
        private IMFSourceReader* _reader;
        private bool _closed;

        public M4aWriter Writer { get; private set; } = null!;

        public bool HasWriter => Writer is not null;

        public LevelMeter Meter { get; } = new(M4aWriter.SampleRate);

        public string Path { get; private set; } = "";

        public void Open(string path, Func<nint, nint> openReader)
        {
            Path = path;
            IMFAttributes* attributes = null;
            void* callback = null;
            IMFMediaType* type = null;
            try
            {
                Com.ThrowIfFailed(MediaFoundation.MFCreateAttributes(&attributes, 1), "MFCreateAttributes");
                callback = ComObjects.InterfaceOf<ISourceReaderCallback>(new ReaderCallback(this));
                attributes->SetObject(MediaFoundation.SourceReaderAsyncCallback, callback);
                var reader = (IMFSourceReader*)openReader((nint)attributes);
                _reader = reader is not null ? reader : OpenMicrophone(attributes);

                _ = _reader->SetStreamSelection(MediaFoundation.AllStreams, 0);
                Com.ThrowIfFailed(_reader->SetStreamSelection(MediaFoundation.FirstAudioStream, 1), "IMFSourceReader::SetStreamSelection");
                type = M4aWriter.CreatePcmType();
                var hr = _reader->SetCurrentMediaType(MediaFoundation.FirstAudioStream, null, type);
                if (hr < 0) throw new InvalidOperationException($"The microphone's sound can't be converted for recording (0x{hr:X8}).");
                Writer = M4aWriter.Create(path);
            }
            finally
            {
                Com.Release(ref type);
                if (callback is not null) _ = ((IUnknown*)callback)->Release();
                Com.Release(ref attributes);
            }
        }

        /// <summary>Asks for the next samples; a failure stops the recording. While the reader is held (<see cref="ReadMore"/>).</summary>
        public void ReadNext()
        {
            var hr = _reader->ReadSample(MediaFoundation.FirstAudioStream, 0, null, null, null, null);
            if (hr < 0) recorder.Told(this, $"The recording stopped: the microphone couldn't be read (0x{hr:X8}).");
        }

        public void Dispose() => Close(finish: false);

        /// <summary>On the UI thread, once nothing more is written: the writer finished (or let go of) and the reader let go of.</summary>
        public void Close(bool finish)
        {
            if (_closed) return;
            _closed = true;
            try
            {
                if (finish) Writer?.Finish();
            }
            finally
            {
                Writer?.Dispose();
                Com.Release(ref _reader);
                _foundation.Dispose();
            }
        }

        // A read was answered (on Media Foundation's thread).
        public void ReadDone(int hr, uint flags, IMFSample* sample)
        {
            string? failure = null;
            try
            {
                if (hr < 0 || (flags & MediaFoundation.ReaderFlagError) != 0) failure = $"The recording stopped: the microphone couldn't be read (0x{hr:X8}).";
                else if ((flags & MediaFoundation.ReaderFlagEndOfStream) != 0) failure = "The recording stopped: the microphone went away.";
                else if (sample is not null && !WriteSample(sample)) return;
            }
            catch (WindowsException e)
            {
                failure = $"The recording couldn't be written: {e.Message}";
            }
            if (failure is not null)
            {
                recorder.Told(this, failure);
                return;
            }
            recorder.ReadMore(this);
        }

        // The sample's PCM to the writer; false once the recording isn't the recorder's anymore.
        private bool WriteSample(IMFSample* sample)
        {
            IMFMediaBuffer* buffer = null;
            Com.ThrowIfFailed(sample->ConvertToContiguousBuffer(&buffer), "IMFSample::ConvertToContiguousBuffer");
            try
            {
                byte* data;
                uint length;
                Com.ThrowIfFailed(buffer->Lock(&data, null, &length), "IMFMediaBuffer::Lock");
                try
                {
                    return recorder.Write(this, new ReadOnlySpan<short>(data, (int)(length / 2)));
                }
                finally
                {
                    _ = buffer->Unlock();
                }
            }
            finally
            {
                Com.Release(ref buffer);
            }
        }
    }

    /// <summary>The reader's callback: each read's answer, on a thread of Media Foundation's.</summary>
    [GeneratedComClass]
    private sealed partial class ReaderCallback(Recording recording) : ISourceReaderCallback, IAgileObject
    {
        public int OnReadSample(int status, uint streamIndex, uint flags, long timestamp, void* sample)
        {
            recording.ReadDone(status, flags, (IMFSample*)sample);
            return Ole32.NOERROR;
        }

        public int OnFlush(uint streamIndex) => Ole32.NOERROR;

        public int OnEvent(uint streamIndex, void* mediaEvent) => Ole32.NOERROR;
    }
}

/// <summary>
/// Writes 16-bit PCM at 44.1 kHz in mono into an MPEG-4 audio file as AAC at 128 kbit/s (Media Foundation's sink writer,
/// with the system's AAC encoder), each sample timed by what was written before it.
/// </summary>
internal sealed unsafe class M4aWriter : IDisposable
{
    public const int SampleRate = 44_100;

    // 128 kbit/s: one of the four rates the system's AAC encoder takes (12000, 16000, 20000, 24000 bytes a second).
    private const uint AacBytesPerSecond = 16_000;

    private IMFSinkWriter* _writer;
    private long _framesWritten;

    private M4aWriter(IMFSinkWriter* writer) => _writer = writer;

    /// <summary>How much was written.</summary>
    public TimeSpan Duration => TimeSpan.FromTicks(Ticks(Volatile.Read(ref _framesWritten)));

    /// <summary>The type it takes samples in: 16-bit PCM, 44.1 kHz, mono, which the caller owns.</summary>
    public static IMFMediaType* CreatePcmType()
    {
        IMFMediaType* type = null;
        Com.ThrowIfFailed(MediaFoundation.MFCreateMediaType(&type), "MFCreateMediaType");
        var attributes = type->Attributes;
        attributes->Set(MediaFoundation.MajorType, MediaFoundation.MediaTypeAudio);
        attributes->Set(MediaFoundation.Subtype, MediaFoundation.AudioFormatPcm);
        attributes->Set(MediaFoundation.AudioSamplesPerSecond, (uint)SampleRate);
        attributes->Set(MediaFoundation.AudioChannels, 1u);
        attributes->Set(MediaFoundation.AudioBitsPerSample, 16u);
        attributes->Set(MediaFoundation.AudioBlockAlignment, 2u);
        attributes->Set(MediaFoundation.AudioAverageBytesPerSecond, (uint)SampleRate * 2);
        attributes->Set(MediaFoundation.AllSamplesIndependent, 1u);
        return type;
    }

    /// <summary>A writer of a new file at <paramref name="path"/> (replacing one there), ready for samples. Media Foundation must be started.</summary>
    /// <exception cref="InvalidOperationException">The file can't be written there, or the system has no AAC encoder.</exception>
    public static M4aWriter Create(string path)
    {
        IMFAttributes* attributes = null;
        IMFSinkWriter* writer = null;
        IMFMediaType* output = null;
        IMFMediaType* input = null;
        try
        {
            Com.ThrowIfFailed(MediaFoundation.MFCreateAttributes(&attributes, 1), "MFCreateAttributes");
            // The container by what it is, not by the file's extension.
            attributes->Set(MediaFoundation.TranscodeContainerType, MediaFoundation.ContainerMpeg4);
            var hr = MediaFoundation.MFCreateSinkWriterFromURL(path, null, attributes, &writer);
            if (hr < 0) throw new InvalidOperationException($"The system can't record into {path} (0x{hr:X8}).");

            Com.ThrowIfFailed(MediaFoundation.MFCreateMediaType(&output), "MFCreateMediaType");
            var encoded = output->Attributes;
            encoded->Set(MediaFoundation.MajorType, MediaFoundation.MediaTypeAudio);
            encoded->Set(MediaFoundation.Subtype, MediaFoundation.AudioFormatAac);
            encoded->Set(MediaFoundation.AudioSamplesPerSecond, (uint)SampleRate);
            encoded->Set(MediaFoundation.AudioChannels, 1u);
            encoded->Set(MediaFoundation.AudioBitsPerSample, 16u);
            encoded->Set(MediaFoundation.AudioAverageBytesPerSecond, AacBytesPerSecond);
            uint stream;
            hr = writer->AddStream(output, &stream);
            if (hr < 0) throw new InvalidOperationException($"The system can't encode AAC (0x{hr:X8}).");
            input = CreatePcmType();
            hr = writer->SetInputMediaType(stream, input, null);
            if (hr < 0) throw new InvalidOperationException($"The system's AAC encoder doesn't take 16-bit PCM at 44.1 kHz in mono (0x{hr:X8}).");
            Com.ThrowIfFailed(writer->BeginWriting(), "IMFSinkWriter::BeginWriting");
            var made = new M4aWriter(writer);
            writer = null;
            return made;
        }
        finally
        {
            Com.Release(ref input);
            Com.Release(ref output);
            Com.Release(ref writer);
            Com.Release(ref attributes);
        }
    }

    /// <summary>Writes <paramref name="samples"/>, timed after those written before. One caller at a time.</summary>
    public void Write(ReadOnlySpan<short> samples)
    {
        if (samples.IsEmpty) return;
        ObjectDisposedException.ThrowIf(_writer is null, this);
        IMFMediaBuffer* buffer = null;
        IMFSample* sample = null;
        try
        {
            var bytes = (uint)(samples.Length * 2);
            Com.ThrowIfFailed(MediaFoundation.MFCreateMemoryBuffer(bytes, &buffer), "MFCreateMemoryBuffer");
            byte* data;
            Com.ThrowIfFailed(buffer->Lock(&data, null, null), "IMFMediaBuffer::Lock");
            samples.CopyTo(new Span<short>(data, samples.Length));
            _ = buffer->Unlock();
            Com.ThrowIfFailed(buffer->SetCurrentLength(bytes), "IMFMediaBuffer::SetCurrentLength");
            Com.ThrowIfFailed(MediaFoundation.MFCreateSample(&sample), "MFCreateSample");
            Com.ThrowIfFailed(sample->AddBuffer(buffer), "IMFSample::AddBuffer");
            var start = _framesWritten;
            var end = start + samples.Length;
            Com.ThrowIfFailed(sample->SetSampleTime(Ticks(start)), "IMFSample::SetSampleTime");
            Com.ThrowIfFailed(sample->SetSampleDuration(Ticks(end) - Ticks(start)), "IMFSample::SetSampleDuration");
            Com.ThrowIfFailed(_writer->WriteSample(0, sample), "IMFSinkWriter::WriteSample");
            Volatile.Write(ref _framesWritten, end);
        }
        finally
        {
            Com.Release(ref sample);
            Com.Release(ref buffer);
        }
    }

    /// <summary>Encodes what is left and finishes the file: complete once this returns.</summary>
    public void Finish()
    {
        ObjectDisposedException.ThrowIf(_writer is null, this);
        Com.ThrowIfFailed(_writer->FinalizeWriting(), "IMFSinkWriter::Finalize");
    }

    public void Dispose() => Com.Release(ref _writer);

    // Frames at 44.1 kHz in 100-nanosecond units, rounded down: consecutive samples' times add up exactly.
    private static long Ticks(long frames) => frames * TimeSpan.TicksPerSecond / SampleRate;
}

/// <summary>
/// Measures a recording's level over windows of a tenth of a second: the average power (root mean square) and the peak
/// of 16-bit samples, in decibels relative to full scale. The last whole window's is <see cref="Level"/>.
/// </summary>
internal sealed class LevelMeter(int sampleRate)
{
    private readonly int _window = Math.Max(1, sampleRate / 10);
    private double _sumOfSquares;
    private int _peak;
    private int _count;

    /// <summary>The level of the last whole window; <see cref="AudioLevel.Silence"/> before one.</summary>
    public AudioLevel Level { get; private set; } = AudioLevel.Silence;

    /// <summary>Adds samples, finishing a window each time one is full.</summary>
    public void Add(ReadOnlySpan<short> samples)
    {
        foreach (var sample in samples)
        {
            int value = sample;
            _sumOfSquares += (double)value * value;
            var magnitude = Math.Abs(value);
            if (magnitude > _peak) _peak = magnitude;
            if (++_count < _window) continue;
            Level = new AudioLevel(Decibels(Math.Sqrt(_sumOfSquares / _count)), Decibels(_peak));
            _sumOfSquares = 0;
            _peak = 0;
            _count = 0;
        }
    }

    /// <summary>A magnitude of 16-bit samples in decibels relative to full scale (32768), from silence (-160) to 0.</summary>
    internal static float Decibels(double magnitude)
    {
        if (magnitude <= 0) return AudioLevel.Silence.Average;
        var decibels = 20 * Math.Log10(magnitude / 32768);
        return (float)Math.Clamp(decibels, AudioLevel.Silence.Average, 0);
    }
}
