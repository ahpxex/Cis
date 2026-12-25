using Cis.Interop.Windows;

namespace Cis.Platform.Windows;

/// <summary>
/// Writes a video (<see cref="IVideoWriter"/>) with Media Foundation's sink writer: BGRA pictures and 16-bit sound in,
/// H.264 and AAC in an MPEG-4 file out, encoded by the GPU where its driver has an encoder and by the system's otherwise.
/// </summary>
/// <remarks>
/// A picture is given on as the next comes, which says how long it shows: the file keeps that, the last one's too. The
/// writer takes samples without waiting and encodes them on threads of its own; one that comes while
/// <see cref="MostWaiting"/> wait is left out.
/// </remarks>
internal sealed unsafe class WinVideoWriter : IVideoWriter
{
    private const int MostWaiting = 8;

    // 128 kbit/s: one of the four rates the system's AAC encoder takes (12000, 16000, 20000, 24000 bytes a second).
    private const uint AacBytesPerSecond = 16_000;

    private readonly VideoWriterOptions _options;
    private readonly Lock _lock = new();
    private readonly MediaFoundationUse _foundation = new();
    private readonly int _pictureBytes;
    private IMFSinkWriter* _writer;
    private uint _pictures;
    private uint _sound;
    // The picture taken last, not given on yet, and its time in 100-nanosecond units; -1 for none.
    private IMFSample* _held;
    private long _heldTime = -1;
    private long _soundFrames;
    private string? _failure;
    private bool _finishing;
    private bool _finished;

    /// <exception cref="InvalidOperationException">The system can't encode it, or the file can't be written.</exception>
    public WinVideoWriter(string path, VideoWriterOptions options)
    {
        Path = path;
        _options = options;
        Width = options.Width & ~1;
        Height = options.Height & ~1;
        _pictureBytes = Width * 4 * Height;
        IMFAttributes* attributes = null;
        IMFSinkWriter* writer = null;
        var made = false;
        try
        {
            Com.ThrowIfFailed(MediaFoundation.MFCreateAttributes(&attributes, 4), "MFCreateAttributes");
            // The container by what it is, not by the file's extension.
            attributes->Set(MediaFoundation.TranscodeContainerType, MediaFoundation.ContainerMpeg4);
            attributes->Set(MediaFoundation.SinkWriterDisableThrottling, 1u);
            attributes->Set(MediaFoundation.EnableHardwareTransforms, 1u);
            attributes->Set(MediaFoundation.LowLatency, 1u);
            var hr = MediaFoundation.MFCreateSinkWriterFromURL(path, null, attributes, &writer);
            if (hr < 0) throw new InvalidOperationException($"The video can't be written into {path} (0x{hr:X8}).");
            made = true;
            _writer = writer;
            AddPictures();
            if (options.Audio is { } audio) AddSound(audio);
            Com.ThrowIfFailed(writer->BeginWriting(), "IMFSinkWriter::BeginWriting");
        }
        catch (Exception e)
        {
            Release();
            // A file is removed only once the writer made it: one there before stays where nothing was written.
            if (made) TryDelete();
            if (e is WindowsException) throw new InvalidOperationException($"The video can't be written: {e.Message}", e);
            throw;
        }
        finally
        {
            Com.Release(ref attributes);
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

    /// <inheritdoc/>
    public bool WritePicture(ReadOnlySpan<byte> bgra, int stride, TimeSpan time)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(stride, _options.Width * 4);
        if (bgra.Length < ((long)stride * (_options.Height - 1)) + (_options.Width * 4)) throw new ArgumentException("The pixels are fewer than the size and stride say.", nameof(bgra));
        lock (_lock)
        {
            if (_finishing || _failure is not null) return false;
            var at = time.Ticks;
            if (at <= _heldTime || Waiting() >= MostWaiting)
            {
                FramesDropped++;
                return false;
            }
            IMFSample* sample = null;
            try
            {
                sample = CreateSample(_pictureBytes, out var buffer, out var data);
                for (var y = 0; y < Height; y++) bgra.Slice(y * stride, Width * 4).CopyTo(new Span<byte>(data + ((long)y * Width * 4), Width * 4));
                _ = buffer->Unlock();
                Com.Release(ref buffer);
                GiveHeld(at);
            }
            catch (WindowsException e)
            {
                Com.Release(ref sample);
                _failure = e.Message;
                return false;
            }
            _held = sample;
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
            if (_finishing || _failure is not null) return;
            IMFSample* sample = null;
            try
            {
                sample = CreateSample(samples.Length * sizeof(short), out var buffer, out var data);
                // The system's encoder takes 16-bit integers.
                var converted = new Span<short>(data, samples.Length);
                for (var i = 0; i < samples.Length; i++) converted[i] = (short)Math.Clamp(MathF.Round(samples[i] * 32767), short.MinValue, short.MaxValue);
                _ = buffer->Unlock();
                Com.Release(ref buffer);
                var start = format.TimeOf(_soundFrames).Ticks;
                _soundFrames += samples.Length / format.Channels;
                Write(_sound, sample, start, format.TimeOf(_soundFrames).Ticks - start);
            }
            catch (WindowsException e)
            {
                _failure = e.Message;
            }
            finally
            {
                Com.Release(ref sample);
            }
        }
    }

    /// <inheritdoc/>
    public Task FinishAsync(TimeSpan end)
    {
        lock (_lock)
        {
            if (_finishing) throw new InvalidOperationException("The video is finished already.");
            _finishing = true;
            if (_heldTime < 0) _failure ??= "No picture was written.";
        }
        // The encoder has what waits still to do.
        return Task.Run(() =>
        {
            lock (_lock)
            {
                if (_writer is null) _failure ??= "It was given up.";
                if (_failure is null)
                {
                    try
                    {
                        GiveHeld(end.Ticks > _heldTime ? end.Ticks : _heldTime + (long)(TimeSpan.TicksPerSecond / _options.FramesPerSecond));
                        Com.ThrowIfFailed(_writer->FinalizeWriting(), "IMFSinkWriter::Finalize");
                    }
                    catch (WindowsException e)
                    {
                        _failure = e.Message;
                    }
                }
                Release();
                _finished = _failure is null;
            }
            if (_finished) return;
            TryDelete();
            throw new IOException($"The video couldn't be written: {_failure}");
        });
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _finishing = true;
            if (_writer is null) return;
            Release();
        }
        if (!_finished) TryDelete();
    }

    private void AddPictures()
    {
        IMFMediaType* output = null;
        IMFMediaType* input = null;
        try
        {
            output = CreateVideoType(MediaFoundation.VideoFormatH264);
            output->Attributes->Set(MediaFoundation.AverageBitRate, (uint)_options.EffectiveBitRate);
            SetColors(output, limited: true);
            uint stream;
            var hr = _writer->AddStream(output, &stream);
            if (hr < 0) throw new InvalidOperationException($"The system can't encode H.264 (0x{hr:X8}).");
            _pictures = stream;
            input = CreateVideoType(MediaFoundation.VideoFormatRgb32);
            var attributes = input->Attributes;
            // Rows from the top down.
            attributes->Set(MediaFoundation.DefaultStride, (uint)(Width * 4));
            attributes->Set(MediaFoundation.AllSamplesIndependent, 1u);
            SetColors(input, limited: false);
            hr = _writer->SetInputMediaType(stream, input, null);
            if (hr < 0) throw new InvalidOperationException($"The system's H.264 encoder doesn't take pictures of {Width} × {Height} pixels (0x{hr:X8}).");
        }
        finally
        {
            Com.Release(ref input);
            Com.Release(ref output);
        }
    }

    private void AddSound(AudioFormat audio)
    {
        IMFMediaType* output = null;
        IMFMediaType* input = null;
        try
        {
            output = CreateSoundType(MediaFoundation.AudioFormatAac, audio, AacBytesPerSecond);
            uint stream;
            var hr = _writer->AddStream(output, &stream);
            if (hr < 0) throw new InvalidOperationException($"The system can't encode AAC (0x{hr:X8}).");
            _sound = stream;
            var frame = (uint)(audio.Channels * sizeof(short));
            input = CreateSoundType(MediaFoundation.AudioFormatPcm, audio, (uint)audio.SampleRate * frame);
            input->Attributes->Set(MediaFoundation.AudioBlockAlignment, frame);
            input->Attributes->Set(MediaFoundation.AllSamplesIndependent, 1u);
            hr = _writer->SetInputMediaType(stream, input, null);
            if (hr < 0) throw new InvalidOperationException($"The system's AAC encoder doesn't take sound at {audio.SampleRate} Hz (0x{hr:X8}).");
        }
        finally
        {
            Com.Release(ref input);
            Com.Release(ref output);
        }
    }

    private IMFMediaType* CreateVideoType(Guid format)
    {
        IMFMediaType* type = null;
        Com.ThrowIfFailed(MediaFoundation.MFCreateMediaType(&type), "MFCreateMediaType");
        var attributes = type->Attributes;
        attributes->Set(MediaFoundation.MajorType, MediaFoundation.MediaTypeVideo);
        attributes->Set(MediaFoundation.Subtype, format);
        attributes->SetPair(MediaFoundation.FrameSize, (uint)Width, (uint)Height);
        attributes->SetPair(MediaFoundation.FrameRate, (uint)Math.Round(_options.FramesPerSecond * 1000), 1000);
        attributes->SetPair(MediaFoundation.PixelAspectRatio, 1, 1);
        attributes->Set(MediaFoundation.InterlaceMode, 2u);
        return type;
    }

    // BT.709's, as the players take a video of a size this may be; written, from 16 to 235.
    private static void SetColors(IMFMediaType* type, bool limited)
    {
        var attributes = type->Attributes;
        attributes->Set(MediaFoundation.VideoPrimaries, 2u);
        attributes->Set(MediaFoundation.TransferFunction, 5u);
        attributes->Set(MediaFoundation.NominalRange, limited ? 2u : 1u);
        if (limited) attributes->Set(MediaFoundation.YuvMatrix, 1u);
    }

    private static IMFMediaType* CreateSoundType(Guid format, AudioFormat audio, uint bytesPerSecond)
    {
        IMFMediaType* type = null;
        Com.ThrowIfFailed(MediaFoundation.MFCreateMediaType(&type), "MFCreateMediaType");
        var attributes = type->Attributes;
        attributes->Set(MediaFoundation.MajorType, MediaFoundation.MediaTypeAudio);
        attributes->Set(MediaFoundation.Subtype, format);
        attributes->Set(MediaFoundation.AudioSamplesPerSecond, (uint)audio.SampleRate);
        attributes->Set(MediaFoundation.AudioChannels, (uint)audio.Channels);
        attributes->Set(MediaFoundation.AudioBitsPerSample, 16u);
        attributes->Set(MediaFoundation.AudioAverageBytesPerSecond, bytesPerSecond);
        return type;
    }

    // The pictures the encoder hasn't come to yet; under the lock.
    private int Waiting()
    {
        var statistics = new MF_SINK_WRITER_STATISTICS { cb = (uint)sizeof(MF_SINK_WRITER_STATISTICS) };
        return _writer->GetStatistics(_pictures, &statistics) < 0 ? 0 : (int)(statistics.dwByteCountQueued / (uint)_pictureBytes);
    }

    // A sample with one buffer of the size given, locked: the caller unlocks and releases it.
    private static IMFSample* CreateSample(int bytes, out IMFMediaBuffer* buffer, out byte* data)
    {
        IMFMediaBuffer* made = null;
        IMFSample* sample = null;
        byte* memory;
        try
        {
            Com.ThrowIfFailed(MediaFoundation.MFCreateMemoryBuffer((uint)bytes, &made), "MFCreateMemoryBuffer");
            Com.ThrowIfFailed(MediaFoundation.MFCreateSample(&sample), "MFCreateSample");
            Com.ThrowIfFailed(sample->AddBuffer(made), "IMFSample::AddBuffer");
            Com.ThrowIfFailed(made->SetCurrentLength((uint)bytes), "IMFMediaBuffer::SetCurrentLength");
            Com.ThrowIfFailed(made->Lock(&memory, null, null), "IMFMediaBuffer::Lock");
        }
        catch
        {
            Com.Release(ref sample);
            Com.Release(ref made);
            throw;
        }
        buffer = made;
        data = memory;
        return sample;
    }

    // The picture held, shown until the time given; under the lock.
    private void GiveHeld(long until)
    {
        if (_held is null) return;
        var held = _held;
        _held = null;
        try
        {
            Write(_pictures, held, _heldTime, until - _heldTime);
        }
        finally
        {
            Com.Release(ref held);
        }
    }

    private void Write(uint stream, IMFSample* sample, long time, long duration)
    {
        Com.ThrowIfFailed(sample->SetSampleTime(time), "IMFSample::SetSampleTime");
        Com.ThrowIfFailed(sample->SetSampleDuration(duration), "IMFSample::SetSampleDuration");
        Com.ThrowIfFailed(_writer->WriteSample(stream, sample), "IMFSinkWriter::WriteSample");
    }

    private void Release()
    {
        Com.Release(ref _held);
        Com.Release(ref _writer);
        _foundation.Dispose();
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
