using System.Diagnostics;
using Cis.Graphics;
using Cis.Interop.Windows;
using Cis.Platform.WindowTests;

namespace Cis.Platform.Windows.WindowTests;

/// <summary>
/// Videos written, streams of sound, speech, gamepads and what the system shows as playing, for real but never heard:
/// silence, volume zero, and something shown as paused. An app without a window (<see cref="WindowlessRun"/>); a machine
/// without anything to play on (a server, a virtual one) checks speech against an output that plays nowhere.
/// </summary>
internal static class Sound
{
    /// <summary>The argument this is run with, in a process of its own.</summary>
    public const string Argument = "--sound";

    public static async Task Script(WindowlessRun run)
    {
        var plays = false;
        if (run.Platform.Media is WinMedia media)
        {
            plays = media.AudioOutputs.Count > 0;
            await VideosAndStreams(run, media, plays);
        }
        else
        {
            run.NotChecked("videos and streams of sound: this Windows has no Media Foundation");
        }
        await Speech(run, plays);
        await NowPlaying(run);

        run.Step("gamepads");
        var gamepads = run.Platform.Gamepads;
        run.Check(gamepads is not null, "the platform reads gamepads");
        foreach (var gamepad in gamepads?.Connected ?? []) run.Check(gamepad.IsConnected && gamepad.Name != "", $"a gamepad is named: {gamepad.Name}");
    }

    private static async Task VideosAndStreams(WindowlessRun run, WinMedia media, bool plays)
    {
        var checks = new SoundAndVideoChecks(run.Check, WindowlessRun.Within);

        run.Step("writing a video");
        await checks.WriteAndPlay(media, System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"cis-window-tests-written-{Environment.ProcessId}.mp4"));

        run.Step("a stream of sound");
        if (plays)
        {
            await checks.PlaySilence(media);
        }
        else
        {
            Refuses(run, () => media.OpenAudioOutput(AudioFormat.Default, static _ => { }).Dispose(), "a stream with nothing to play on");
            Refuses(run, () => media.OpenAudioOutput(AudioFormat.Default, static _ => { }, new AudioOutputDevice("no such device", "Gone", false)).Dispose(), "a stream on a device that isn't there");
            run.NotChecked("a stream of sound: this machine has nothing to play on");
        }
        static void Changed()
        {
        }
        media.AudioOutputsChanged += Changed;
        media.AudioOutputsChanged -= Changed;

        await Microphone(run, media);
    }

    private static void Refuses(WindowlessRun run, Action open, string what)
    {
        try
        {
            open();
            run.Check(false, $"{what} can't be opened");
        }
        catch (InvalidOperationException)
        {
        }
    }

    /// <summary>
    /// A microphone the user hasn't allowed isn't listened to; allowed, its samples come in the format asked, here those of
    /// a system sound read in its place, whose end stops it as a microphone that went away would.
    /// </summary>
    private static async Task Microphone(WindowlessRun run, WinMedia media)
    {
        run.Step("a microphone (a file)");
        var sound = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Media", "Windows Ding.wav");
        var format = new AudioFormat(16000, 1);
        var gate = new Lock();
        var frames = 0L;
        var gaps = 0;
        var loudest = 0f;
        void Hear(ReadOnlySpan<float> samples, TimeSpan time)
        {
            lock (gate)
            {
                if (time != format.TimeOf(frames)) gaps++;
                frames += samples.Length;
                foreach (var sample in samples) loudest = Math.Max(loudest, Math.Abs(sample));
            }
        }
        try
        {
            foreach (var status in new[] { PermissionStatus.NotDetermined, PermissionStatus.Denied, PermissionStatus.Restricted })
            {
                media.ReadPermission = _ => status;
                try
                {
                    using var refused = media.OpenMicrophone(format, Hear);
                    run.Check(false, $"a microphone {status} isn't listened to");
                }
                catch (UnauthorizedAccessException)
                {
                }
            }
            if (!File.Exists(sound))
            {
                run.NotChecked($"a microphone's samples: {sound} isn't on this system");
                return;
            }
            media.ReadPermission = static _ => PermissionStatus.Granted;
            media.OpenMicrophoneReader = attributes => OpenFile(sound, attributes);
            using var input = media.OpenMicrophone(format, Hear);
            var stopped = 0;
            input.Stopped += () => stopped++;
            run.Check(input.Format == format, "in the format asked");
            run.Check(await WindowlessRun.Within(() => stopped > 0), "its end stops it");
            run.Check(stopped == 1 && !input.IsListening && !string.IsNullOrEmpty(input.Error), $"once, saying why: {input.Error}");
            lock (gate) run.Check(gaps == 0 && frames > format.SampleRate / 4 && loudest is > 0.02f and <= 1, $"all of it was heard, in time: {frames} frames, {gaps} gaps, up to {loudest}");
        }
        finally
        {
            media.OpenMicrophoneReader = null;
            media.ReadPermission = WinPermissions.Read;
        }
    }

    private static unsafe nint OpenFile(string path, nint attributes)
    {
        IMFSourceReader* reader = null;
        Com.ThrowIfFailed(MediaFoundation.MFCreateSourceReaderFromURL(path, (IMFAttributes*)attributes, &reader), "MFCreateSourceReaderFromURL");
        return (nint)reader;
    }

    private static async Task Speech(WindowlessRun run, bool plays)
    {
        run.Step("speech");
        var speech = (WinSpeech?)run.Platform.Speech;
        run.Check(speech is { CanSynthesize: true }, "the platform speaks, and into samples");
        if (speech is null) return;
        if (!speech.Voices.Any(voice => voice.Language == "en-US"))
        {
            run.NotChecked("speech: this machine has no English voice");
            return;
        }
        if (!plays)
        {
            using (var speaker = speech.CreateSpeaker())
            {
                speaker.Speak("Nothing plays this.", new SpeechOptions { Volume = 0, Language = "en-US" });
                run.Check(await WindowlessRun.Within(() => speaker.State == SpeechState.Idle) && !string.IsNullOrEmpty(speaker.Error), $"with nothing to play on it says so: {speaker.Error}");
            }
            speech.OpenOutput = static (format, fill) => new Nowhere(format, fill);
        }
        await new SoundAndVideoChecks(run.Check, WindowlessRun.Within).Read(speech, tellsWords: true);
    }

    private static async Task NowPlaying(WindowlessRun run)
    {
        run.Step("now playing");
        if (run.Platform.NowPlaying is not WinNowPlaying playing)
        {
            run.NotChecked("now playing: this system has no media controls");
            return;
        }
        var asked = new List<MediaCommandRequest>();
        playing.CommandReceived += asked.Add;
        playing.Commands = MediaCommands.Play | MediaCommands.Next | MediaCommands.Seek;
        playing.Show(new NowPlayingInfo
        {
            Title = "Cis window tests",
            Artist = "Nobody",
            Album = "Nothing",
            Artwork = Bitmap.FromStraightRgba(1, 1, [200, 40, 40, 255]),
            Duration = TimeSpan.FromSeconds(100),
            Position = TimeSpan.FromSeconds(10),
            State = NowPlayingState.Paused,
        });
        run.Check(Read(playing) == (4, 1, 0, 0, 1, 1), $"the system is told it is paused, and what is offered: {Read(playing)}");
        run.Check(Texts(playing) == ("Cis window tests", "Nobody", "Nothing"), $"and what it is: {Texts(playing)}");
        run.Check(await WindowlessRun.Within(() => HasCover(playing)), "the cover comes once it is encoded");
        playing.Pressed(MediaControls.ButtonPlay);
        playing.Pressed(MediaControls.ButtonPrevious);
        playing.Pressed(MediaControls.ButtonNext);
        playing.Moved(TimeSpan.FromSeconds(42).Ticks);
        await WindowlessRun.Within(() => asked.Count >= 3);
        MediaCommandRequest[] expected = [new(MediaCommands.Play), new(MediaCommands.Next), new(MediaCommands.Seek, TimeSpan.FromSeconds(42))];
        run.Check(asked.SequenceEqual(expected), $"the app is asked what it offers, in order: {string.Join(", ", asked)}");
        playing.Show(null);
        run.Check(Read(playing) is (0, _, _, _, _, 0), $"taken away, nothing is shown: {Read(playing)}");
    }

    // ISystemMediaTransportControls' getters: the status, whether play, stop, pause and next are offered, and whether it is on.
    private static unsafe (int Status, byte Play, byte Stop, byte Pause, byte Next, byte Enabled) Read(WinNowPlaying playing)
    {
        var controls = playing.Controls;
        int status;
        _ = ((delegate* unmanaged[Stdcall, MemberFunction]<void*, int*, int>)Com.Slot(ref *controls, 6))(controls, &status);
        return (status, Flag(12), Flag(14), Flag(16), Flag(26), Flag(10));

        byte Flag(int slot)
        {
            byte value;
            _ = ((delegate* unmanaged[Stdcall, MemberFunction]<void*, byte*, int>)Com.Slot(ref *controls, slot))(controls, &value);
            return value;
        }
    }

    private static unsafe (string Title, string Artist, string Album) Texts(WinNowPlaying playing)
    {
        ISystemMediaTransportControlsDisplayUpdater* updater = null;
        IMusicDisplayProperties* music = null;
        Com.ThrowIfFailed(playing.Controls->GetDisplayUpdater(&updater), "DisplayUpdater");
        Com.ThrowIfFailed(updater->GetMusicProperties(&music), "MusicProperties");
        var music2 = Com.Query<IMusicDisplayProperties, IMusicDisplayProperties2>(music, IMusicDisplayProperties2.IID);
        try
        {
            return (Text(music, 6), Text(music, 10), Text(music2, 6));
        }
        finally
        {
            Com.Release(ref music2);
            Com.Release(ref music);
            Com.Release(ref updater);
        }

        static string Text<T>(T* from, int slot)
            where T : unmanaged
        {
            nint text = 0;
            _ = ((delegate* unmanaged[Stdcall, MemberFunction]<void*, nint*, int>)Com.Slot(ref *from, slot))(from, &text);
            return Toasts.TakeString(text);
        }
    }

    private static unsafe bool HasCover(WinNowPlaying playing)
    {
        ISystemMediaTransportControlsDisplayUpdater* updater = null;
        Com.ThrowIfFailed(playing.Controls->GetDisplayUpdater(&updater), "DisplayUpdater");
        IUnknown* thumbnail = null;
        _ = ((delegate* unmanaged[Stdcall, MemberFunction]<void*, void**, int>)Com.Slot(ref *updater, 10))(updater, (void**)&thumbnail);
        var has = thumbnail is not null;
        Com.Release(ref thumbnail);
        Com.Release(ref updater);
        return has;
    }

    /// <summary>A stream that plays nowhere, taking its samples in the time they would play.</summary>
    private sealed class Nowhere(AudioFormat format, AudioFill fill) : IAudioOutput
    {
        private readonly float[] _block = new float[format.SampleRate / 100 * format.Channels];
        private readonly Lock _gate = new();
        private Timer? _timer;
        private long _startedAt;
        private long _frames;
        private long _due;

        public AudioFormat Format => format;

        public bool IsPlaying { get; private set; }

        public TimeSpan Filled => format.TimeOf(_frames);

        public string? Error => null;

        public event Action? Stopped
        {
            add { }
            remove { }
        }

        public void Start()
        {
            lock (_gate)
            {
                IsPlaying = true;
                _startedAt = Stopwatch.GetTimestamp();
                _due = _frames;
            }
            _timer ??= new Timer(_ => Fill(), null, 0, 10);
        }

        public void Stop()
        {
            lock (_gate) IsPlaying = false;
        }

        public void Dispose()
        {
            Stop();
            _timer?.Dispose();
        }

        private void Fill()
        {
            lock (_gate)
            {
                while (IsPlaying && _frames - _due <= format.FramesIn(Stopwatch.GetElapsedTime(_startedAt)))
                {
                    _block.AsSpan().Clear();
                    fill(_block);
                    _frames += _block.Length / format.Channels;
                }
            }
        }
    }
}
