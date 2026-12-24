using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using Cis.Interop.Windows;
using Cis.Threading;

namespace Cis.Platform.Windows;

/// <summary>
/// Text read aloud (<see cref="ISpeech"/>) by <c>Windows.Media.SpeechSynthesis</c>, which reads a whole text into sound at
/// once, off the UI thread and faster than it is spoken; a speaker then plays that itself (<see cref="WinSpeaker"/>).
/// </summary>
internal sealed unsafe partial class WinSpeech(Dispatcher dispatcher) : ISpeech
{
    /// <summary>
    /// Opens what a speaker plays on, the default device; a test sets another, as a machine without one can't check a
    /// speaker otherwise.
    /// </summary>
    internal Func<AudioFormat, AudioFill, IAudioOutput> OpenOutput { get; set; } = (format, fill) => new WinAudioOutput(dispatcher, format, fill, null);

    /// <inheritdoc/>
    public IReadOnlyList<SpeechVoice> Voices
    {
        get
        {
            var voices = new List<SpeechVoice>();
            _ = FindVoice(voice =>
            {
                voices.Add(voice);
                return false;
            });
            return voices;
        }
    }

    /// <inheritdoc/>
    public bool CanSynthesize => true;

    /// <inheritdoc/>
    public ISpeaker CreateSpeaker()
    {
        dispatcher.VerifyAccess();
        return new WinSpeaker(this, dispatcher);
    }

    /// <inheritdoc/>
    public Task<SpokenAudio> SynthesizeAsync(string text, SpeechOptions? options = null, CancellationToken cancellation = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        dispatcher.VerifyAccess();
        if (cancellation.IsCancellationRequested) return Task.FromCanceled<SpokenAudio>(cancellation);
        options ??= new SpeechOptions();
        CheckVoice(options);
        // What the system reads can't be stopped midway: one given up is read to its end, for no one.
        return Task.Run(() => Read(text, options).Audio, cancellation).WaitAsync(cancellation);
    }

    /// <summary>Checks there is a voice for <paramref name="options"/>.</summary>
    /// <exception cref="InvalidOperationException">The voice isn't installed, or none speaks the language.</exception>
    internal static void CheckVoice(SpeechOptions options)
    {
        var voice = VoiceFor(options);
        Com.Release(ref voice);
    }

    // The voice the options ask for, the caller's; null for the system's default, which a synthesizer starts with.
    private static IVoiceInformation* VoiceFor(SpeechOptions options)
    {
        if (options.Voice is { } chosen)
        {
            var voice = FindVoice(voice => voice.Id == chosen.Id);
            return voice is not null ? voice : throw new InvalidOperationException($"The voice '{chosen.Name}' isn't installed.");
        }
        if (options.Language is not { } language) return null;
        // The user's default where it speaks it, else the first that does: in the region asked, or in any.
        IVoiceInformation* found = null;
        if (DefaultVoice(out var usual) && Speaks(usual, language)) found = FindVoice(voice => voice.Id == usual.Id);
        if (found is null) found = FindVoice(voice => Speaks(voice, language));
        if (found is null) found = FindVoice(voice => Speaks(voice, Primary(language)) || Primary(voice.Language).Equals(Primary(language), StringComparison.OrdinalIgnoreCase));
        return found is not null ? found : throw new InvalidOperationException($"No voice installed speaks '{language}'.");

        static bool Speaks(SpeechVoice voice, string language) =>
            voice.Language.Equals(language, StringComparison.OrdinalIgnoreCase) || voice.Language.StartsWith(language + "-", StringComparison.OrdinalIgnoreCase);

        static string Primary(string language) => language.Split('-', 2)[0];
    }

    // The first voice the test takes, which the caller owns; null when it takes none.
    private static IVoiceInformation* FindVoice(Func<SpeechVoice, bool> takes)
    {
        IInstalledVoicesStatic* statics = null;
        IVectorView* voices = null;
        try
        {
            statics = Toasts.Factory<IInstalledVoicesStatic>(SpeechSynthesis.SynthesizerClass, IInstalledVoicesStatic.IID);
            Com.ThrowIfFailed(statics->GetAllVoices(&voices), "SpeechSynthesizer.AllVoices");
            uint count;
            Com.ThrowIfFailed(voices->GetSize(&count), "IVectorView<VoiceInformation>.Size");
            for (var i = 0u; i < count; i++)
            {
                IVoiceInformation* voice = null;
                if (voices->GetAt(i, (void**)&voice) < 0) continue;
                if (takes(Describe(voice))) return voice;
                Com.Release(ref voice);
            }
            return null;
        }
        finally
        {
            Com.Release(ref voices);
            Com.Release(ref statics);
        }
    }

    private static bool DefaultVoice(out SpeechVoice voice)
    {
        voice = new SpeechVoice("", "", "");
        var statics = Toasts.Factory<IInstalledVoicesStatic>(SpeechSynthesis.SynthesizerClass, IInstalledVoicesStatic.IID);
        IVoiceInformation* usual = null;
        var found = statics->GetDefaultVoice(&usual) >= 0 && usual is not null;
        if (found) voice = Describe(usual);
        Com.Release(ref usual);
        Com.Release(ref statics);
        return found;
    }

    private static SpeechVoice Describe(IVoiceInformation* voice)
    {
        nint id = 0, name = 0, language = 0;
        _ = voice->GetId(&id);
        _ = voice->GetDisplayName(&name);
        _ = voice->GetLanguage(&language);
        return new SpeechVoice(Toasts.TakeString(id), Toasts.TakeString(name), Toasts.TakeString(language));
    }

    /// <summary>The text as sound, and where in it each word starts. Not on the UI thread: it waits until all is read.</summary>
    /// <exception cref="InvalidOperationException">The system couldn't read it.</exception>
    internal static (SpokenAudio Audio, TimedWord[] Words) Read(string text, SpeechOptions options)
    {
        var com = SpellChecking.CoInitializeEx(null, SpellChecking.COINIT_MULTITHREADED) >= 0;
        IUnknown* stream = null;
        try
        {
            stream = Synthesize(text, options);
            var (format, samples) = ReadWave(ReadBytes(stream));
            var audio = new SpokenAudio(format, samples);
            return samples.Length > 0 ? (audio, WordsOf(stream, format, text.Length)) : throw new InvalidOperationException("The voice read nothing.");
        }
        catch (Exception e) when (e is WindowsException or InvalidDataException)
        {
            throw new InvalidOperationException($"The text couldn't be read: {e.Message}", e);
        }
        finally
        {
            Com.Release(ref stream);
            if (com) SpellChecking.CoUninitialize();
        }
    }

    private static IUnknown* Synthesize(string text, SpeechOptions options)
    {
        var synthesizer = (ISpeechSynthesizer*)Combase.Activate(SpeechSynthesis.SynthesizerClass, ISpeechSynthesizer.IID);
        if (synthesizer is null) throw new WindowsException("The system has no speech synthesizer.");
        IVoiceInformation* voice = null;
        IAsyncOperationOfObject* operation = null;
        try
        {
            voice = VoiceFor(options);
            if (voice is not null) Com.ThrowIfFailed(synthesizer->PutVoice(voice), "SpeechSynthesizer.Voice");
            Set(synthesizer, options);
            using (var given = new HString(text)) Com.ThrowIfFailed(synthesizer->SynthesizeTextToStreamAsync(given.Handle, &operation), "SpeechSynthesizer.SynthesizeTextToStreamAsync");
            using var ended = new ManualResetEventSlim();
            var handler = ComObjects.InterfaceOf<ISpeechSynthesizedHandler>(new Synthesized(ended));
            var hr = operation->PutCompleted(handler);
            _ = ((IUnknown*)handler)->Release();
            Com.ThrowIfFailed(hr, "IAsyncOperation<SpeechSynthesisStream>.Completed");
            ended.Wait();
            IUnknown* stream = null;
            Com.ThrowIfFailed(operation->GetResults((void**)&stream), "SpeechSynthesizer.SynthesizeTextToStreamAsync");
            return stream is not null ? stream : throw new WindowsException("The speech synthesizer gave no stream.");
        }
        finally
        {
            Com.Release(ref operation);
            Com.Release(ref voice);
            Com.Release(ref synthesizer);
        }
    }

    private static void Set(ISpeechSynthesizer* synthesizer, SpeechOptions options)
    {
        var synthesizer2 = Com.Query<ISpeechSynthesizer, ISpeechSynthesizer2>(synthesizer, ISpeechSynthesizer2.IID);
        if (synthesizer2 is null) return;
        ISpeechSynthesizerOptions* set = null;
        ISpeechSynthesizerOptions2* set2 = null;
        try
        {
            Com.ThrowIfFailed(synthesizer2->GetOptions(&set), "SpeechSynthesizer.Options");
            // A voice that can't tell its words doesn't.
            _ = set->PutIncludeWordBoundaryMetadata(1);
            set2 = Com.Query<ISpeechSynthesizerOptions, ISpeechSynthesizerOptions2>(set, ISpeechSynthesizerOptions2.IID);
            if (set2 is null) return;
            _ = set2->PutAudioVolume(options.Volume);
            _ = set2->PutSpeakingRate(options.Rate);
            _ = set2->PutAudioPitch(options.Pitch);
        }
        finally
        {
            Com.Release(ref set2);
            Com.Release(ref set);
            Com.Release(ref synthesizer2);
        }
    }

    private static byte[] ReadBytes(IUnknown* stream)
    {
        var random = Com.Query<IUnknown, IUnknown>(stream, Shcore.IRandomAccessStreamIID);
        if (random is null) throw new WindowsException("The speech synthesizer's stream can't be read.");
        IStream* bytes = null;
        try
        {
            var iid = IStream.IID;
            Com.ThrowIfFailed(Shcore.CreateStreamOverRandomAccessStream(random, &iid, (void**)&bytes), "CreateStreamOverRandomAccessStream");
            return bytes->ReadAll();
        }
        finally
        {
            Com.Release(ref bytes);
            Com.Release(ref random);
        }
    }

    // The cues of the stream's track of words, in order; none where the voice doesn't tell.
    private static TimedWord[] WordsOf(IUnknown* stream, AudioFormat format, int length)
    {
        var provider = Com.Query<IUnknown, ITimedMetadataTrackProvider>(stream, ITimedMetadataTrackProvider.IID);
        if (provider is null) return [];
        IVectorView* tracks = null;
        var words = new List<TimedWord>();
        try
        {
            uint count;
            if (provider->GetTimedMetadataTracks(&tracks) < 0 || tracks->GetSize(&count) < 0) return [];
            for (var i = 0u; i < count; i++)
            {
                ITimedMetadataTrack* track = null;
                if (tracks->GetAt(i, (void**)&track) < 0) continue;
                int kind;
                if (track->GetTimedMetadataKind(&kind) >= 0 && kind == SpeechSynthesis.KindSpeech) AddCues(track);
                Com.Release(ref track);
            }
        }
        finally
        {
            Com.Release(ref tracks);
            Com.Release(ref provider);
        }
        words.Sort(static (a, b) => a.Frame.CompareTo(b.Frame));
        return [.. words];

        void AddCues(ITimedMetadataTrack* track)
        {
            IVectorView* cues = null;
            uint count;
            if (track->GetCues(&cues) < 0) return;
            if (cues->GetSize(&count) < 0) count = 0;
            for (var i = 0u; i < count; i++)
            {
                IMediaCue* cue = null;
                if (cues->GetAt(i, (void**)&cue) < 0) continue;
                var spoken = Com.Query<IMediaCue, ISpeechCue>(cue, ISpeechCue.IID);
                long time;
                if (spoken is not null && cue->GetStartTime(&time) >= 0 && Position(spoken, end: false) is { } start && Position(spoken, end: true) is { } end
                    && start >= 0 && end >= start && start < length)
                {
                    // The end is the last character's place.
                    words.Add(new TimedWord(format.FramesIn(TimeSpan.FromTicks(time)), new SpokenWord(start, Math.Min(end + 1, length) - start)));
                }
                Com.Release(ref spoken);
                Com.Release(ref cue);
            }
            Com.Release(ref cues);
        }

        static int? Position(ISpeechCue* cue, bool end)
        {
            IReferenceOfInt* reference = null;
            var hr = end ? cue->GetEndPositionInInput(&reference) : cue->GetStartPositionInInput(&reference);
            if (hr < 0 || reference is null) return null;
            int value;
            hr = reference->GetValue(&value);
            Com.Release(ref reference);
            return hr >= 0 ? value : null;
        }
    }

    /// <summary>The samples of a WAV file: 16-bit integers or 32-bit floats, one channel or two.</summary>
    /// <exception cref="InvalidDataException">It isn't one.</exception>
    internal static (AudioFormat Format, float[] Samples) ReadWave(ReadOnlySpan<byte> file)
    {
        const ushort Pcm = 1;
        const ushort Float = 3;
        const ushort Extensible = 0xFFFE;
        if (file.Length < 12 || !file[..4].SequenceEqual("RIFF"u8) || !file[8..12].SequenceEqual("WAVE"u8)) throw new InvalidDataException("The sound isn't a WAV file.");
        ReadOnlySpan<byte> layout = default;
        for (var at = 12; at + 8 <= file.Length;)
        {
            var id = file.Slice(at, 4);
            // The data's length may be left unsaid by who wrote it as it came: it goes to the end then.
            var size = (int)Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(file[(at + 4)..]), (uint)(file.Length - at - 8));
            var chunk = file.Slice(at + 8, size);
            if (id.SequenceEqual("fmt "u8))
            {
                layout = chunk;
            }
            else if (id.SequenceEqual("data"u8))
            {
                if (layout.Length < 16) break;
                var tag = BinaryPrimitives.ReadUInt16LittleEndian(layout);
                // An extensible layout's own tag is the start of its subformat's GUID.
                if (tag == Extensible && layout.Length >= 26) tag = BinaryPrimitives.ReadUInt16LittleEndian(layout[24..]);
                var channels = BinaryPrimitives.ReadUInt16LittleEndian(layout[2..]);
                var rate = BinaryPrimitives.ReadUInt32LittleEndian(layout[4..]);
                var bits = BinaryPrimitives.ReadUInt16LittleEndian(layout[14..]);
                if (channels is not (1 or 2) || rate is < 8000 or > 192000 || (tag, bits) is not ((Pcm, 16) or (Float, 32)))
                    throw new InvalidDataException($"The sound's format isn't one this reads: {tag}, {channels} channels at {rate} Hz, {bits} bits.");
                var samples = new float[chunk.Length / (bits / 8) / channels * channels];
                for (var i = 0; i < samples.Length; i++)
                    samples[i] = tag == Pcm ? BinaryPrimitives.ReadInt16LittleEndian(chunk[(i * 2)..]) / 32768f : BinaryPrimitives.ReadSingleLittleEndian(chunk[(i * 4)..]);
                return (new AudioFormat((int)rate, channels), samples);
            }
            at += 8 + size + (size & 1);
        }
        throw new InvalidDataException("The WAV file has no sound.");
    }

    /// <summary>A word of the text, and the frame of the sound it starts at.</summary>
    internal readonly record struct TimedWord(long Frame, SpokenWord Word);

    [GeneratedComClass]
    private sealed partial class Synthesized(ManualResetEventSlim ended) : ISpeechSynthesizedHandler, IAgileObject
    {
        public int Invoke(IAsyncOperationOfObject* operation, int status)
        {
            ended.Set();
            return Ole32.NOERROR;
        }
    }
}

/// <summary>
/// Reads a text at a time (<see cref="ISpeaker"/>): once the system read it into sound, plays that, telling the words by
/// how far it played.
/// </summary>
internal sealed class WinSpeaker(WinSpeech speech, Dispatcher dispatcher) : ISpeaker
{
    // The text read now; what an earlier one does still is old news.
    private Reading? _reading;
    private bool _disposed;

    /// <inheritdoc/>
    public SpeechState State { get; private set; }

    /// <inheritdoc/>
    public SpokenWord? Word { get; private set; }

    /// <inheritdoc/>
    public string? Error { get; private set; }

    /// <inheritdoc/>
    public event Action? Changed;

    /// <inheritdoc/>
    public void Speak(string text, SpeechOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        CheckUsable();
        options ??= new SpeechOptions();
        WinSpeech.CheckVoice(options);
        End();
        Error = null;
        State = SpeechState.Speaking;
        _reading = new Reading(this);
        _ = dispatcher.Observe(ReadAsync(_reading, text, options));
    }

    /// <inheritdoc/>
    public void Pause()
    {
        CheckUsable();
        if (State != SpeechState.Speaking) return;
        State = SpeechState.Paused;
        _reading?.Output?.Stop();
    }

    /// <inheritdoc/>
    public void Resume()
    {
        CheckUsable();
        if (State != SpeechState.Paused) return;
        State = SpeechState.Speaking;
        _reading?.Output?.Start();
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
        dispatcher.VerifyAccess();
        End();
        _disposed = true;
    }

    private async Task ReadAsync(Reading reading, string text, SpeechOptions options)
    {
        try
        {
            var (audio, words) = await dispatcher.Complete(Task.Run(() => WinSpeech.Read(text, options)));
            if (_reading != reading) return;
            reading.Open(speech.OpenOutput, audio, words);
        }
        catch (InvalidOperationException e)
        {
            Finish(reading, e.Message);
            return;
        }
        // Paused meanwhile: it starts as it goes on.
        if (State == SpeechState.Speaking) reading.Output!.Start();
    }

    private void End()
    {
        if (_reading is not { } reading) return;
        _reading = null;
        State = SpeechState.Idle;
        Word = null;
        reading.Output?.Dispose();
    }

    private void Finish(Reading reading, string? error)
    {
        if (_reading != reading) return;
        End();
        Error = error;
        Changed?.Invoke();
    }

    private void CheckUsable()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        dispatcher.VerifyAccess();
    }

    /// <summary>A text's sound being played: filled on the audio thread, which posts as a word starts and as all was played.</summary>
    private sealed class Reading
    {
        // What the device still has to play once the last sample was given.
        private static readonly TimeSpan s_tail = TimeSpan.FromMilliseconds(60);

        private readonly WinSpeaker _speaker;
        private readonly Action _tell;
        private float[] _samples = [];
        private WinSpeech.TimedWord[] _words = [];
        private AudioFormat _format;
        private long _end;
        // The audio thread's: the frame it is at, and the words that started.
        private long _frame;
        private int _started;
        private volatile bool _played;
        // The UI thread's: the words told.
        private int _told;

        public Reading(WinSpeaker speaker)
        {
            _speaker = speaker;
            _tell = Tell;
        }

        public IAudioOutput? Output { get; private set; }

        public void Open(Func<AudioFormat, AudioFill, IAudioOutput> open, SpokenAudio audio, WinSpeech.TimedWord[] words)
        {
            _samples = audio.Samples;
            _words = words;
            _format = audio.Format;
            _end = (audio.Samples.Length / audio.Format.Channels) + audio.Format.FramesIn(s_tail);
            Output = open(audio.Format, Fill);
            Output.Stopped += () => _speaker.Finish(this, Output.Error);
        }

        // On the audio thread.
        private void Fill(Span<float> samples)
        {
            var at = (int)Math.Min(_frame * _format.Channels, _samples.Length);
            var count = Math.Min(samples.Length, _samples.Length - at);
            _samples.AsSpan(at, count).CopyTo(samples);
            _frame += samples.Length / _format.Channels;
            var started = _started;
            while (started < _words.Length && _words[started].Frame < _frame) started++;
            var played = _frame >= _end;
            if (started == _started && played == _played) return;
            Volatile.Write(ref _started, started);
            _played = played;
            _speaker.Post(_tell);
        }

        private void Tell()
        {
            // Each in turn, those a busy UI thread is behind with too.
            while (_speaker._reading == this && _told < Volatile.Read(ref _started))
            {
                _speaker.Word = _words[_told++].Word;
                _speaker.Changed?.Invoke();
            }
            if (_played) _speaker.Finish(this, null);
        }
    }

    private void Post(Action action) => dispatcher.Post(action);
}

/// <summary>The text was read (<c>AsyncOperationCompletedHandler&lt;SpeechSynthesisStream&gt;</c>).</summary>
[GeneratedComInterface(ExceptionToUnmanagedMarshaller = typeof(ComCallFailure))]
[Guid("c972b996-6165-50d4-af60-a8c3df51d092")]
internal unsafe partial interface ISpeechSynthesizedHandler
{
    [PreserveSig]
    int Invoke(IAsyncOperationOfObject* operation, int status);
}
