using System.Runtime.InteropServices;
using Cis.Interop.ObjC;

namespace Cis.Platform.MacOS;

/// <summary>
/// Writes a video (<see cref="IVideoWriter"/>) with an <c>AVAssetWriter</c>: pictures copied into pixel buffers of its
/// adaptor's pool and encoded as H.264, sound as AAC. AVFoundation encodes on threads of its own.
/// </summary>
/// <remarks>
/// The inputs expect media in real time, so neither waits for the other. A picture that comes while the encoder is behind
/// is left out; sound never is: what the input has no room for waits, and goes in with the next, or as the video is
/// finished.
/// </remarks>
internal sealed class MacVideoWriter : IVideoWriter
{
    // AVAssetWriter.h: AVAssetWriterStatus.
    private const nint StatusWriting = 1;
    private const nint StatusCompleted = 2;

    // How long finishing waits for the encoder to take the last of the sound.
    private static readonly TimeSpan s_longestDrain = TimeSpan.FromSeconds(5);

    private readonly VideoWriterOptions _options;
    private readonly Lock _lock = new();
    private readonly Queue<nint> _waitingSound = new();
    private nint _writer;
    private nint _video;
    private nint _adaptor;
    private nint _audio;
    private nint _soundFormat;
    private TimeSpan _last = TimeSpan.MinValue;
    private long _soundFrames;
    private bool _finishing;
    private bool _finished;
    private string? _failure;

    /// <exception cref="InvalidOperationException">The system can't encode it, or the file can't be written.</exception>
    public MacVideoWriter(string path, VideoWriterOptions options)
    {
        Path = path;
        _options = options;
        Width = options.Width & ~1;
        Height = options.Height & ~1;
        try
        {
            File.Delete(path);
            Open();
        }
        catch (Exception e)
        {
            Release();
            File.Delete(path);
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

    /// <inheritdoc/>
    public unsafe bool WritePicture(ReadOnlySpan<byte> bgra, int stride, TimeSpan time)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(stride, _options.Width * 4);
        if (bgra.Length < ((long)stride * (_options.Height - 1)) + (_options.Width * 4)) throw new ArgumentException("The pixels are fewer than the size and stride say.", nameof(bgra));
        lock (_lock)
        {
            if (_finishing || !CheckWriting()) return false;
            if (time <= _last || !Msg.SendBool(_video, Sel.Get("isReadyForMoreMediaData")))
            {
                FramesDropped++;
                return false;
            }
            using var pool = AutoreleasePool.Push();
            nint buffer = 0;
            var buffers = Msg.Send(_adaptor, Sel.Get("pixelBufferPool"));
            if (buffers == 0 || CoreMedia.CVPixelBufferPoolCreatePixelBuffer(0, buffers, &buffer) != 0)
            {
                FramesDropped++;
                return false;
            }
            try
            {
                Copy(bgra, stride, buffer);
                if (!Msg.SendBool(_adaptor, Sel.Get("appendPixelBuffer:withPresentationTime:"), buffer, CMTime.From(time)))
                {
                    _ = CheckWriting();
                    return false;
                }
            }
            finally
            {
                CoreMedia.CVBufferRelease(buffer);
            }
            _last = time;
            FramesWritten++;
            DrainSound();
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
            if (_finishing || !CheckWriting()) return;
            _waitingSound.Enqueue(CreateSound(samples, format));
            _soundFrames += samples.Length / format.Channels;
            DrainSound();
        }
    }

    /// <inheritdoc/>
    public Task FinishAsync(TimeSpan end)
    {
        lock (_lock)
        {
            if (_finishing) throw new InvalidOperationException("The video is finished already.");
            _finishing = true;
            if (FramesWritten == 0) _failure ??= "No picture was written.";
            if (end <= _last) end = _last + TimeSpan.FromSeconds(1 / _options.FramesPerSecond);
        }
        return Task.Run(() => FinishOnPoolAsync(end));
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_writer == 0) return;
            _finishing = true;
            if (!_finished) Cancel();
            Release();
        }
    }

    private async Task FinishOnPoolAsync(TimeSpan end)
    {
        var started = TimeProvider.System.GetTimestamp();
        while (true)
        {
            lock (_lock)
            {
                if (_failure is not null || !CheckWriting()) break;
                DrainSound();
                if (_waitingSound.Count == 0) break;
                if (TimeProvider.System.GetElapsedTime(started) > s_longestDrain) _failure = "The encoder took no more sound.";
            }
            await Task.Delay(5).ConfigureAwait(false);
        }
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_lock)
        {
            if (_failure is null && _writer != 0)
            {
                FinishWriting(end, done);
            }
            else
            {
                done.SetResult();
            }
        }
        await done.Task.ConfigureAwait(false);
        lock (_lock)
        {
            if (_failure is null && (_writer == 0 || Msg.Send(_writer, Sel.Get("status")) != StatusCompleted))
                _failure = _writer == 0 ? "The recording was given up." : Describe();
            if (_failure is null)
            {
                _finished = true;
                return;
            }
            Cancel();
            throw new IOException(_failure);
        }
    }

    private unsafe void FinishWriting(TimeSpan end, TaskCompletionSource done)
    {
        Msg.SendVoid(_video, Sel.Get("markAsFinished"));
        if (_audio != 0) Msg.SendVoid(_audio, Sel.Get("markAsFinished"));
        // The last picture stays until here.
        Msg.SendVoid(_writer, Sel.Get("endSessionAtSourceTime:"), CMTime.From(end));
        var block = EscapingBlock.Create((nint)(delegate* unmanaged<nint, void>)&Finished, done);
        Msg.SendVoid(_writer, Sel.Get("finishWritingWithCompletionHandler:"), block);
        EscapingBlock.Release(block);
    }

    private unsafe void Open()
    {
        using var pool = AutoreleasePool.Push();
        var library = Frameworks.AVFoundationHandle;
        nint error = 0;
        _writer = Msg.Send(Msg.Send(ObjCRuntime.GetClass("AVAssetWriter"), Sel.Get("alloc")), Sel.Get("initWithURL:fileType:error:"),
            MacPlatform.FileUrl(Path), Frameworks.ReadPointerConstant(library, "AVFileTypeMPEG4"), &error);
        if (_writer == 0) throw new InvalidOperationException(MacMedia.Describe(error, "The video can't be written there."));

        _video = AddInput("AVMediaTypeVideo", Dictionary(
            (Constant("AVVideoCodecKey"), Constant("AVVideoCodecTypeH264")),
            (Constant("AVVideoWidthKey"), Number(Width)),
            (Constant("AVVideoHeightKey"), Number(Height)),
            (Constant("AVVideoCompressionPropertiesKey"), Dictionary(
                (Constant("AVVideoAverageBitRateKey"), Number(_options.EffectiveBitRate)),
                (Constant("AVVideoExpectedSourceFrameRateKey"), Number(Math.Round(_options.FramesPerSecond))),
                // A key frame every two seconds, for seeking.
                (Constant("AVVideoMaxKeyFrameIntervalDurationKey"), Number(2)))),
            // Tagged as the sRGB pixels they are, near enough: BT.709 is what players take untagged video for.
            (Constant("AVVideoColorPropertiesKey"), Dictionary(
                (Constant("AVVideoColorPrimariesKey"), Constant("AVVideoColorPrimaries_ITU_R_709_2")),
                (Constant("AVVideoTransferFunctionKey"), Constant("AVVideoTransferFunction_ITU_R_709_2")),
                (Constant("AVVideoYCbCrMatrixKey"), Constant("AVVideoYCbCrMatrix_ITU_R_709_2"))))));
        _adaptor = Msg.Send(Msg.Send(ObjCRuntime.GetClass("AVAssetWriterInputPixelBufferAdaptor"), Sel.Get("alloc")),
            Sel.Get("initWithAssetWriterInput:sourcePixelBufferAttributes:"), _video, Dictionary(
                (CoreMedia.CoreVideoConstant("kCVPixelBufferPixelFormatTypeKey"), Number(CoreMedia.PixelFormat32Bgra)),
                (CoreMedia.CoreVideoConstant("kCVPixelBufferWidthKey"), Number(Width)),
                (CoreMedia.CoreVideoConstant("kCVPixelBufferHeightKey"), Number(Height))));

        if (_options.Audio is { } sound)
        {
            var audio = Frameworks.AVFAudioHandle;
            _audio = AddInput("AVMediaTypeAudio", Dictionary(
                (Frameworks.ReadPointerConstant(audio, "AVFormatIDKey"), Number(MacAudioRecorder.FormatMpeg4Aac)),
                (Frameworks.ReadPointerConstant(audio, "AVSampleRateKey"), Number(sound.SampleRate)),
                (Frameworks.ReadPointerConstant(audio, "AVNumberOfChannelsKey"), Number(sound.Channels)),
                (Frameworks.ReadPointerConstant(audio, "AVEncoderBitRateKey"), Number(96_000 * sound.Channels))));
            var described = AudioStreamBasicDescription.Float(sound.SampleRate, sound.Channels);
            nint format = 0;
            var status = CoreMedia.CMAudioFormatDescriptionCreate(0, &described, 0, 0, 0, 0, 0, &format);
            if (status != 0) throw new InvalidOperationException($"The system can't write the sound's format (error {status}).");
            _soundFormat = format;
        }
        if (!Msg.SendBool(_writer, Sel.Get("startWriting"))) throw new InvalidOperationException(Describe());
        Msg.SendVoid(_writer, Sel.Get("startSessionAtSourceTime:"), CMTime.Zero);

        nint Constant(string name) => Frameworks.ReadPointerConstant(library, name);

        nint AddInput(string type, nint settings)
        {
            var media = Constant(type);
            if (!Msg.SendBool(_writer, Sel.Get("canApplyOutputSettings:forMediaType:"), settings, media))
                throw new InvalidOperationException("The system can't encode a video like that.");
            var input = Msg.Send(Msg.Send(ObjCRuntime.GetClass("AVAssetWriterInput"), Sel.Get("alloc")), Sel.Get("initWithMediaType:outputSettings:"), media, settings);
            Msg.SendVoid(input, Sel.Get("setExpectsMediaDataInRealTime:"), true);
            Msg.SendVoid(_writer, Sel.Get("addInput:"), input);
            return input;
        }
    }

    private static nint Number(double value) => Msg.Send(ObjCRuntime.GetClass("NSNumber"), Sel.Get("numberWithDouble:"), value);

    private static nint Dictionary(params ReadOnlySpan<(nint Key, nint Value)> pairs)
    {
        var dictionary = Msg.Send(ObjCRuntime.GetClass("NSMutableDictionary"), Sel.Get("dictionary"));
        foreach (var (key, value) in pairs) Msg.SendVoid(dictionary, Sel.Get("setObject:forKey:"), value, key);
        return dictionary;
    }

    private unsafe void Copy(ReadOnlySpan<byte> bgra, int stride, nint buffer)
    {
        _ = CoreMedia.CVPixelBufferLockBaseAddress(buffer, 0);
        try
        {
            var row = Width * 4;
            var to = (byte*)CoreMedia.CVPixelBufferGetBaseAddress(buffer);
            var toStride = (int)CoreMedia.CVPixelBufferGetBytesPerRow(buffer);
            for (var y = 0; y < Height; y++) bgra.Slice(y * stride, row).CopyTo(new Span<byte>(to + ((long)y * toStride), row));
        }
        finally
        {
            _ = CoreMedia.CVPixelBufferUnlockBaseAddress(buffer, 0);
        }
    }

    // A sample buffer (+1) of the sound, at its place after what was written before.
    private unsafe nint CreateSound(ReadOnlySpan<float> samples, AudioFormat format)
    {
        var bytes = (nuint)(samples.Length * sizeof(float));
        nint block = 0, buffer = 0;
        fixed (float* data = samples)
        {
            Check(CoreMedia.CMBlockBufferCreateWithMemoryBlock(0, 0, bytes, 0, 0, 0, bytes, CoreMedia.BlockBufferAssureMemoryNow, &block));
            try
            {
                Check(CoreMedia.CMBlockBufferReplaceDataBytes(data, block, 0, bytes));
                Check(CoreMedia.CMAudioSampleBufferCreateReadyWithPacketDescriptions(0, block, _soundFormat, samples.Length / format.Channels,
                    new CMTime(_soundFrames, format.SampleRate), 0, &buffer));
            }
            finally
            {
                CoreFoundation.CFRelease(block);
            }
        }
        return buffer;

        // They fail only for want of memory.
        static void Check(int status)
        {
            if (status != 0) throw new InvalidOperationException($"CoreMedia couldn't make a buffer of sound (error {status}).");
        }
    }

    private void DrainSound()
    {
        while (_waitingSound.Count > 0 && _audio != 0 && Msg.SendBool(_audio, Sel.Get("isReadyForMoreMediaData")))
        {
            var buffer = _waitingSound.Dequeue();
            var taken = Msg.SendBool(_audio, Sel.Get("appendSampleBuffer:"), buffer);
            CoreFoundation.CFRelease(buffer);
            if (!taken)
            {
                _ = CheckWriting();
                return;
            }
        }
    }

    // Whether it still writes: a full disk or a failed encoder ends it by itself.
    private bool CheckWriting()
    {
        if (_failure is not null || _writer == 0) return false;
        if (Msg.Send(_writer, Sel.Get("status")) == StatusWriting) return true;
        _failure = Describe();
        return false;
    }

    private string Describe()
    {
        using var pool = AutoreleasePool.Push();
        return MacMedia.Describe(Msg.Send(_writer, Sel.Get("error")), "The video couldn't be written.");
    }

    // Gives the file up: the writer removes what it wrote, unless it had failed by itself.
    private void Cancel()
    {
        if (_writer != 0 && Msg.Send(_writer, Sel.Get("status")) == StatusWriting) Msg.SendVoid(_writer, Sel.Get("cancelWriting"));
        File.Delete(Path);
    }

    private void Release()
    {
        while (_waitingSound.TryDequeue(out var buffer)) CoreFoundation.CFRelease(buffer);
        foreach (var handle in (ReadOnlySpan<nint>)[_adaptor, _video, _audio, _writer])
        {
            if (handle != 0) ObjCRuntime.objc_release(handle);
        }
        if (_soundFormat != 0) CoreFoundation.CFRelease(_soundFormat);
        _adaptor = _video = _audio = _writer = _soundFormat = 0;
    }

    [UnmanagedCallersOnly]
    private static void Finished(nint block)
    {
        try
        {
            ((TaskCompletionSource)EscapingBlock.GetTarget(block)).TrySetResult();
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
    }
}
