using System.Globalization;
using System.Text;
using Cis.Threading;

namespace Cis.Platform.Linux;

/// <summary>
/// The system reading aloud (<see cref="ISpeech"/>) through Speech Dispatcher (<see cref="SpeechDispatcher"/>), with the
/// voices of the synthesizers it runs (eSpeak NG, RHVoice, Piper), at the rate and with the voice the user chose in its
/// configuration unless the app says otherwise. It plays the sound itself, so speech can't be had as samples.
/// </summary>
internal sealed class LinuxSpeech(Dispatcher dispatcher) : ISpeech
{
    private IReadOnlyList<SpeechVoice>? _voices;

    /// <summary>The speech, or null where Speech Dispatcher isn't installed.</summary>
    public static LinuxSpeech? TryCreate(Dispatcher dispatcher) => SpeechDispatcher.IsInstalled ? new LinuxSpeech(dispatcher) : null;

    /// <inheritdoc/>
    /// <remarks>Of every synthesizer it runs, read once (each lists its own only while chosen).</remarks>
    public IReadOnlyList<SpeechVoice> Voices
    {
        get
        {
            dispatcher.VerifyAccess();
            if (_voices is { Count: > 0 }) return _voices;
            try
            {
                return _voices = ReadVoices();
            }
            catch (IOException)
            {
                return [];
            }
        }
    }

    /// <inheritdoc/>
    public bool CanSynthesize => false;

    /// <inheritdoc/>
    public ISpeaker CreateSpeaker()
    {
        dispatcher.VerifyAccess();
        return new LinuxSpeaker(dispatcher);
    }

    /// <inheritdoc/>
    public Task<SpokenAudio> SynthesizeAsync(string text, SpeechOptions? options = null, CancellationToken cancellation = default) =>
        throw new NotSupportedException("Speech Dispatcher plays what it reads and doesn't give it as samples (ISpeech.CanSynthesize).");

    private static List<SpeechVoice> ReadVoices()
    {
        using var speech = SpeechDispatcher.Connect();
        var voices = new List<SpeechVoice>();
        var known = new HashSet<string>(StringComparer.Ordinal);
        foreach (var module in speech.Request("LIST OUTPUT_MODULES").Lines.SkipLast(1))
        {
            // The dummy says only that there is no synthesizer.
            if (module == "dummy" || !speech.TryRequest($"SET self OUTPUT_MODULE {module}")) continue;
            speech.Post("LIST SYNTHESIS_VOICES");
            if (speech.TryAnswer() is not { } list) continue;
            foreach (var line in list.Lines.SkipLast(1))
            {
                // Name, language and variant, a tab between.
                var fields = line.Split('\t');
                if (fields[0].Length == 0) continue;
                var id = IdOf(module, fields[0]);
                if (known.Add(id)) voices.Add(new SpeechVoice(id, fields[0], fields.Length > 1 && fields[1] is not ("none" or "NULL") ? fields[1] : ""));
            }
        }
        return voices;
    }

    /// <summary>A voice's id: the synthesizer's name and its own, as two synthesizers may name one alike.</summary>
    internal static string IdOf(string module, string name) => $"{module}/{name}";

    /// <summary>
    /// The settings a text is read with, as commands; those the service or synthesizer may lack are asked for all the
    /// same. Its scales go from -100 to 100 around the voice's own: the rate's upper end is about two and a half times as
    /// fast, its lower one half; the pitch's ends about an octave away; the volume's lower end silence, its upper the voice's own.
    /// </summary>
    internal static List<string> Settings(SpeechOptions options)
    {
        var settings = new List<string>();
        if (options.Voice is { } voice)
        {
            var slash = voice.Id.IndexOf('/', StringComparison.Ordinal);
            if (slash > 0) settings.Add($"SET self OUTPUT_MODULE {OneLine(voice.Id[..slash])}");
            if (voice.Language.Length > 0) settings.Add($"SET self LANGUAGE {OneLine(voice.Language)}");
            settings.Add($"SET self SYNTHESIS_VOICE {OneLine(voice.Id[(slash + 1)..])}");
        }
        else if (options.Language is { Length: > 0 } language)
        {
            settings.Add($"SET self LANGUAGE {OneLine(language)}");
        }
        // Left alone at 1: what the user set in the service's configuration stands.
        if (options.Rate != 1) settings.Add(Number("RATE", options.Rate > 1 ? (options.Rate - 1) * 65 : (options.Rate - 1) * 200));
        if (options.Pitch != 1) settings.Add(Number("PITCH", MathF.Log2(options.Pitch) * 100));
        if (options.Volume != 1) settings.Add(Number("VOLUME", (options.Volume * 200) - 100));
        return settings;

        static string Number(string what, float value) =>
            string.Create(CultureInfo.InvariantCulture, $"SET self {what} {(int)MathF.Round(Math.Clamp(value, -100, 100))}");

        // A line of its own ends a command.
        static string OneLine(string value) => value.ReplaceLineEndings(" ");
    }

    /// <summary>
    /// <paramref name="text"/> as SSML with a mark before each word, and the words the marks are numbered after: what
    /// stands between spaces, without the punctuation around it.
    /// </summary>
    internal static (string Markup, List<SpokenWord> Words) MarkWords(string text)
    {
        var markup = new StringBuilder("<speak>");
        var words = new List<SpokenWord>();
        var i = 0;
        while (i < text.Length)
        {
            var end = i;
            while (end < text.Length && !char.IsWhiteSpace(text[end])) end++;
            if (end == i)
            {
                markup.Append(char.IsControl(text[i]) ? ' ' : text[i]);
                i++;
                continue;
            }
            var (first, last) = (i, end);
            while (first < last && !char.IsLetterOrDigit(text, first)) first++;
            while (last > first && !char.IsLetterOrDigit(text[last - 1]) && !char.IsSurrogate(text[last - 1]) && char.GetUnicodeCategory(text[last - 1]) is not (UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark)) last--;
            if (first < last)
            {
                markup.Append(CultureInfo.InvariantCulture, $"<mark name=\"{words.Count}\"/>");
                words.Add(new SpokenWord(first, last - first));
            }
            foreach (var c in text.AsSpan(i, end - i))
            {
                _ = c switch
                {
                    '<' => markup.Append("&lt;"),
                    '>' => markup.Append("&gt;"),
                    '&' => markup.Append("&amp;"),
                    _ when char.IsControl(c) => markup.Append(' '),
                    _ => markup.Append(c),
                };
            }
            i = end;
        }
        return (markup.Append("</speak>").ToString(), words);
    }
}

/// <summary>
/// Reads a text at a time (<see cref="ISpeaker"/>), each on a connection to Speech Dispatcher of its own that a thread
/// follows until the text is read: what one text was set to is no other's, and stopping one is closing its own.
/// </summary>
internal sealed class LinuxSpeaker(Dispatcher dispatcher) : ISpeaker
{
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
        End();
        Error = null;
        State = SpeechState.Speaking;
        _reading = new Reading(this, text, options ?? new SpeechOptions());
    }

    /// <inheritdoc/>
    public void Pause()
    {
        CheckUsable();
        if (State != SpeechState.Speaking) return;
        State = SpeechState.Paused;
        _reading!.SetPaused(true);
    }

    /// <inheritdoc/>
    public void Resume()
    {
        CheckUsable();
        if (State != SpeechState.Paused) return;
        State = SpeechState.Speaking;
        _reading!.SetPaused(false);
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

    private void End()
    {
        _reading?.Stop();
        _reading = null;
        State = SpeechState.Idle;
        Word = null;
    }

    private void CheckUsable()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        dispatcher.VerifyAccess();
    }

    // A word began (null: the text ended, or failed with why), told by a reading's thread.
    private void Told(Reading reading, SpokenWord? word, string? error) => dispatcher.Post(() =>
    {
        if (_reading != reading) return;
        Word = word;
        if (word is null)
        {
            _reading = null;
            State = SpeechState.Idle;
            Error = error;
        }
        Changed?.Invoke();
    });

    /// <summary>One text being read, on a thread of its own.</summary>
    private sealed class Reading
    {
        private readonly LinuxSpeaker _speaker;
        private readonly string _text;
        private readonly SpeechOptions _options;
        private readonly Lock _gate = new();
        // The connection once the service has the text: before, a command would land in the middle of it.
        private SpeechDispatcher? _speech;
        private bool _paused;
        private bool _stopped;

        public Reading(LinuxSpeaker speaker, string text, SpeechOptions options)
        {
            _speaker = speaker;
            _text = text;
            _options = options;
            new Thread(Run) { IsBackground = true, Name = "Cis speech" }.Start();
        }

        public void SetPaused(bool paused)
        {
            lock (_gate)
            {
                _paused = paused;
                Send(paused ? "PAUSE self" : "RESUME self");
            }
        }

        public void Stop()
        {
            lock (_gate)
            {
                _stopped = true;
                Send("CANCEL self");
                // Its thread sees the end, and lets the connection go.
                _speech?.Dispose();
                _speech = null;
            }
        }

        private void Send(string command)
        {
            try
            {
                _speech?.Post(command);
            }
            catch (IOException)
            {
                // Gone: the thread that follows it tells.
            }
        }

        private void Run()
        {
            try
            {
                using var speech = SpeechDispatcher.Connect();
                var (markup, words) = LinuxSpeech.MarkWords(_text);
                foreach (var setting in LinuxSpeech.Settings(_options)) _ = speech.TryRequest(setting);
                speech.Request("SET self NOTIFICATION ALL ON");
                // Marks come only from markup; a service without it reads the text plain, telling no words.
                var marked = speech.TryRequest("SET self SSML_MODE on");
                lock (_gate)
                {
                    if (_stopped) return;
                }
                var message = speech.Speak(marked ? markup : _text);
                lock (_gate)
                {
                    if (_stopped)
                    {
                        speech.Post("CANCEL self");
                        return;
                    }
                    _speech = speech;
                    if (_paused) Send("PAUSE self");
                }
                Follow(speech, message, words);
            }
            catch (IOException e)
            {
                _speaker.Told(this, null, e.Message);
            }
            catch (Exception e)
            {
                LinuxPlatform.ReportFailure(e);
            }
            finally
            {
                lock (_gate) _speech = null;
            }
        }

        private void Follow(SpeechDispatcher speech, string message, List<SpokenWord> words)
        {
            while (speech.Next() is var next)
            {
                if (next is not { } told)
                {
                    // Closed by the app's own stop, which the speaker isn't told of, or by the service going away.
                    _speaker.Told(this, null, "Speech Dispatcher stopped.");
                    return;
                }
                if (told.Code < 700 || told.Lines[0] != message) continue;
                switch (told.Code)
                {
                    case 700 when told.Lines.Count > 3 && int.TryParse(told.Lines[2], NumberStyles.None, CultureInfo.InvariantCulture, out var mark) && mark < words.Count:
                        _speaker.Told(this, words[mark], null);
                        break;
                    // Read to its end, or cancelled: by the user, from the desktop.
                    case 702 or 703:
                        _speaker.Told(this, null, null);
                        return;
                }
            }
        }
    }
}
