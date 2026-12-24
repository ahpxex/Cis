using System.Runtime.InteropServices;
using Cis.Interop.ObjC;

namespace Cis.Platform.MacOS;

/// <summary>Text read aloud (<see cref="ISpeech"/>) by <c>AVSpeechSynthesizer</c>, one synthesizer to a speaker.</summary>
/// <remarks>
/// The synthesizer calls its delegate, and gives the sound it was asked to write, on the main thread's run loop, which the
/// app's run is. Personal voices, which need a permission, aren't among the voices and nothing asks for them.
/// </remarks>
internal sealed unsafe class MacSpeech(MacPlatform platform) : ISpeech
{
    // AVSpeechSynthesis.h: a rate from 0 to 1, 0.5 a voice's normal speed.
    private const float NormalRate = 0.5f;

    // AVSpeechSynthesis.h: AVSpeechBoundaryImmediate.
    internal const nint BoundaryImmediate = 0;

    /// <inheritdoc/>
    public IReadOnlyList<SpeechVoice> Voices
    {
        get
        {
            using var pool = AutoreleasePool.Push();
            _ = Frameworks.AVFAudioHandle;
            var voices = Msg.Send(ObjCRuntime.GetClass("AVSpeechSynthesisVoice"), Sel.Get("speechVoices"));
            var count = Msg.Send(voices, Sel.Get("count"));
            var found = new List<SpeechVoice>((int)count);
            for (nint i = 0; i < count; i++)
            {
                var voice = Msg.Send(voices, Sel.Get("objectAtIndex:"), i);
                found.Add(new SpeechVoice(
                    NSString.ToManaged(Msg.Send(voice, Sel.Get("identifier"))),
                    NSString.ToManaged(Msg.Send(voice, Sel.Get("name"))),
                    NSString.ToManaged(Msg.Send(voice, Sel.Get("language")))));
            }
            return found;
        }
    }

    /// <inheritdoc/>
    public bool CanSynthesize => true;

    /// <inheritdoc/>
    public ISpeaker CreateSpeaker()
    {
        platform.Dispatcher.VerifyAccess();
        return new MacSpeaker(platform);
    }

    /// <inheritdoc/>
    public Task<SpokenAudio> SynthesizeAsync(string text, SpeechOptions? options = null, CancellationToken cancellation = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        platform.Dispatcher.VerifyAccess();
        if (cancellation.IsCancellationRequested) return Task.FromCanceled<SpokenAudio>(cancellation);
        using var pool = AutoreleasePool.Push();
        var utterance = CreateUtterance(text, options ?? new SpeechOptions());
        var writing = new Writing(platform, Msg.Send(ObjCRuntime.GetClass("AVSpeechSynthesizer"), Sel.Get("new")));
        var block = EscapingBlock.Create((nint)(delegate* unmanaged<nint, nint, void>)&BufferWritten, writing);
        try
        {
            Msg.SendVoid(writing.Synthesizer, Sel.Get("writeUtterance:toBufferCallback:"), utterance, block);
        }
        finally
        {
            EscapingBlock.Release(block);
        }
        writing.CancelWith(cancellation);
        return writing.Task;
    }

    /// <summary>
    /// The synthesizer's rate that reads <paramref name="rate"/> times as fast. Its scale isn't even: measured on the system's
    /// voices (macOS 26), 0.55 reads 1.29 times as fast as the normal 0.5, 0.6 1.59 times, 0.7 2.1 times, and below 0.5 a
    /// voice slows down much less than half (0.25 reads at 0.77).
    /// </summary>
    internal static float SynthesizerRate(float rate) => rate >= 1 ? NormalRate + ((rate - 1) * 0.18f) : NormalRate - (1 - rate);

    /// <summary>An autoreleased <c>AVSpeechUtterance</c> of <paramref name="text"/>.</summary>
    /// <exception cref="InvalidOperationException">The voice isn't installed, or none speaks the language.</exception>
    internal static nint CreateUtterance(string text, SpeechOptions options)
    {
        _ = Frameworks.AVFAudioHandle;
        var utterance = Msg.Send(ObjCRuntime.GetClass("AVSpeechUtterance"), Sel.Get("speechUtteranceWithString:"), NSString.Create(text));
        var voiceClass = ObjCRuntime.GetClass("AVSpeechSynthesisVoice");
        if (options.Voice is { } chosen)
        {
            var voice = Msg.Send(voiceClass, Sel.Get("voiceWithIdentifier:"), NSString.Create(chosen.Id));
            if (voice == 0) throw new InvalidOperationException($"The voice '{chosen.Name}' isn't installed.");
            Msg.SendVoid(utterance, Sel.Get("setVoice:"), voice);
        }
        else if (options.Language is { } language)
        {
            var voice = Msg.Send(voiceClass, Sel.Get("voiceWithLanguage:"), NSString.Create(language));
            if (voice == 0) throw new InvalidOperationException($"No voice installed speaks '{language}'.");
            Msg.SendVoid(utterance, Sel.Get("setVoice:"), voice);
        }
        Msg.SendVoid(utterance, Sel.Get("setRate:"), SynthesizerRate(options.Rate));
        Msg.SendVoid(utterance, Sel.Get("setPitchMultiplier:"), options.Pitch);
        Msg.SendVoid(utterance, Sel.Get("setVolume:"), options.Volume);
        return utterance;
    }

    [UnmanagedCallersOnly]
    private static void BufferWritten(nint block, nint buffer)
    {
        try
        {
            ((Writing)EscapingBlock.GetTarget(block)).Take(buffer);
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
    }

    /// <summary>One text written into samples: the buffers gathered until the empty one that ends it.</summary>
    private sealed class Writing(MacPlatform platform, nint synthesizer)
    {
        // AVAudioFormat.h: AVAudioCommonFormat.
        private const nint CommonFloat32 = 1;
        private const nint CommonInt16 = 3;
        private const nint CommonInt32 = 4;

        private readonly TaskCompletionSource<SpokenAudio> _done = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly List<float> _samples = [];
        private AudioFormat _format;
        private CancellationTokenRegistration _cancellation;

        public nint Synthesizer { get; private set; } = synthesizer;

        public Task<SpokenAudio> Task => _done.Task;

        public void CancelWith(CancellationToken cancellation) => _cancellation = cancellation.Register(() =>
        {
            if (!_done.TrySetCanceled(cancellation)) return;
            platform.Dispatcher.Post(End);
        });

        // On the main thread.
        public void Take(nint buffer)
        {
            if (Synthesizer == 0 || _done.Task.IsCompleted) return;
            var frames = Msg.SendBool(buffer, Sel.Get("isKindOfClass:"), ObjCRuntime.GetClass("AVAudioPCMBuffer"))
                ? (int)(uint)Msg.Send(buffer, Sel.Get("frameLength")) : 0;
            if (frames > 0)
            {
                Add(buffer, frames);
                return;
            }
            _ = _samples.Count > 0
                ? _done.TrySetResult(new SpokenAudio(_format, [.. _samples]))
                : _done.TrySetException(new InvalidOperationException("The voice read nothing."));
            _cancellation.Dispose();
            // Not while the synthesizer calls: it is let go once it returned.
            platform.Dispatcher.Post(End);
        }

        private void Add(nint buffer, int frames)
        {
            var format = Msg.Send(buffer, Sel.Get("format"));
            var inBuffer = (int)(uint)Msg.Send(format, Sel.Get("channelCount"));
            var channels = Math.Min(2, inBuffer);
            _format = new AudioFormat((int)Msg.SendDouble(format, Sel.Get("sampleRate")), channels);
            var stride = (int)Msg.Send(buffer, Sel.Get("stride"));
            var common = Msg.Send(format, Sel.Get("commonFormat"));
            var data = (nint*)Msg.Send(buffer, Sel.Get(common switch
            {
                CommonFloat32 => "floatChannelData",
                CommonInt16 => "int16ChannelData",
                CommonInt32 => "int32ChannelData",
                _ => throw new InvalidOperationException($"A voice gave sound in a format of its own ({common})."),
            }));
            for (var frame = 0; frame < frames; frame++)
            {
                for (var channel = 0; channel < channels; channel++)
                {
                    _samples.Add(common switch
                    {
                        CommonFloat32 => ((float*)data[channel])[frame * stride],
                        CommonInt16 => ((short*)data[channel])[frame * stride] / 32768f,
                        _ => ((int*)data[channel])[frame * stride] / 2147483648f,
                    });
                }
            }
        }

        private void End()
        {
            if (Synthesizer == 0) return;
            _ = Msg.SendBool(Synthesizer, Sel.Get("stopSpeakingAtBoundary:"), BoundaryImmediate);
            ObjCRuntime.objc_release(Synthesizer);
            Synthesizer = 0;
        }
    }
}

/// <summary>Reads a text at a time (<see cref="ISpeaker"/>) with an <c>AVSpeechSynthesizer</c> of its own, whose delegate it is.</summary>
internal sealed unsafe class MacSpeaker : ISpeaker
{
    private static readonly Lazy<ObjCClass> s_delegateClass = new(RegisterDelegate);

    private readonly MacPlatform _platform;
    private readonly nint _synthesizer;
    private readonly nint _delegate;
    // The utterance read now (+1): what the delegate tells of an earlier one is old news.
    private nint _utterance;
    private bool _disposed;

    public MacSpeaker(MacPlatform platform)
    {
        _platform = platform;
        using var pool = AutoreleasePool.Push();
        _ = Frameworks.AVFAudioHandle;
        _synthesizer = Msg.Send(ObjCRuntime.GetClass("AVSpeechSynthesizer"), Sel.Get("new"));
        _delegate = s_delegateClass.Value.CreateInstance(this);
        Msg.SendVoid(_synthesizer, Sel.Get("setDelegate:"), _delegate);
    }

    /// <inheritdoc/>
    public SpeechState State { get; private set; }

    /// <inheritdoc/>
    public SpokenWord? Word { get; private set; }

    /// <inheritdoc/>
    /// <remarks>The synthesizer reports no failures: a text it can't read just ends.</remarks>
    public string? Error => null;

    /// <inheritdoc/>
    public event Action? Changed;

    /// <inheritdoc/>
    public void Speak(string text, SpeechOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        CheckUsable();
        using var pool = AutoreleasePool.Push();
        var utterance = MacSpeech.CreateUtterance(text, options ?? new SpeechOptions());
        End();
        _utterance = ObjCRuntime.objc_retain(utterance);
        State = SpeechState.Speaking;
        Msg.SendVoid(_synthesizer, Sel.Get("speakUtterance:"), utterance);
    }

    /// <inheritdoc/>
    public void Pause()
    {
        CheckUsable();
        if (State != SpeechState.Speaking) return;
        _ = Msg.SendBool(_synthesizer, Sel.Get("pauseSpeakingAtBoundary:"), MacSpeech.BoundaryImmediate);
        State = SpeechState.Paused;
    }

    /// <inheritdoc/>
    public void Resume()
    {
        CheckUsable();
        if (State != SpeechState.Paused) return;
        _ = Msg.SendBool(_synthesizer, Sel.Get("continueSpeaking"));
        State = SpeechState.Speaking;
    }

    /// <inheritdoc/>
    public void Stop()
    {
        CheckUsable();
        End();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _platform.Dispatcher.VerifyAccess();
        End();
        _disposed = true;
        Msg.SendVoid(_synthesizer, Sel.Get("setDelegate:"), 0);
        s_delegateClass.Value.ClearPeer(_delegate);
        ObjCRuntime.objc_release(_delegate);
        ObjCRuntime.objc_release(_synthesizer);
    }

    private void End()
    {
        if (_utterance == 0) return;
        ObjCRuntime.objc_release(_utterance);
        _utterance = 0;
        State = SpeechState.Idle;
        Word = null;
        _ = Msg.SendBool(_synthesizer, Sel.Get("stopSpeakingAtBoundary:"), MacSpeech.BoundaryImmediate);
    }

    private void Reads(nint utterance, SpokenWord word)
    {
        if (utterance != _utterance || _utterance == 0) return;
        Word = word;
        Changed?.Invoke();
    }

    // Read to its end, or given up by the system.
    private void Finished(nint utterance)
    {
        if (utterance != _utterance || _utterance == 0) return;
        ObjCRuntime.objc_release(_utterance);
        _utterance = 0;
        State = SpeechState.Idle;
        Word = null;
        Changed?.Invoke();
    }

    private void CheckUsable()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _platform.Dispatcher.VerifyAccess();
    }

    private static ObjCClass RegisterDelegate()
    {
        _ = Frameworks.AVFAudioHandle;
        var finished = (nint)(delegate* unmanaged<nint, nint, nint, nint, void>)&FinishedUtterance;
        return new ObjCClassBuilder("CisSpeakerDelegate", "NSObject")
            .AddProtocolIfPresent("AVSpeechSynthesizerDelegate")
            .AddMethod("speechSynthesizer:didFinishSpeechUtterance:", finished, "v@:@@")
            .AddMethod("speechSynthesizer:didCancelSpeechUtterance:", finished, "v@:@@")
            .AddMethod("speechSynthesizer:willSpeakRangeOfSpeechString:utterance:",
                (nint)(delegate* unmanaged<nint, nint, nint, NSRange, nint, void>)&SpeaksRange, $"v@:@{TypeEncodings.NSRange}@")
            .Register();
    }

    // Told on the main thread, by the run loop: raised as they come.
    [UnmanagedCallersOnly]
    private static void FinishedUtterance(nint self, nint cmd, nint synthesizer, nint utterance)
    {
        try
        {
            if (s_delegateClass.Value.GetPeer<MacSpeaker>(self) is { _platform.Failed: false } speaker) speaker.Finished(utterance);
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
    }

    [UnmanagedCallersOnly]
    private static void SpeaksRange(nint self, nint cmd, nint synthesizer, NSRange range, nint utterance)
    {
        try
        {
            if (s_delegateClass.Value.GetPeer<MacSpeaker>(self) is { _platform.Failed: false } speaker && !range.IsNotFound)
                speaker.Reads(utterance, new SpokenWord((int)range.Location, (int)range.Length));
        }
        catch (Exception ex)
        {
            MacPlatform.ReportFailure(ex);
        }
    }
}
