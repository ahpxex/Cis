using Cis.Graphics;

namespace Cis.Platform.WindowTests;

/// <summary>
/// What each platform's window tests check of the media that isn't a clip played: a video written and played back, a
/// stream of sound, the system reading aloud. Compiled into each of them, which give how they report a check and how they
/// wait. Nothing is heard: the sound written is silence, the player is muted and the voice reads at volume zero.
/// </summary>
/// <param name="check">Reports what was checked and whether it held.</param>
/// <param name="within">Waits, the platform's events running, until something holds; whether it did in time.</param>
internal sealed class SoundAndVideoChecks(Action<bool, string> check, Func<Func<bool>, Task<bool>> within)
{
    /// <summary>
    /// Writes three seconds of pictures, red then blue, with silence, into <paramref name="path"/>, and plays them back:
    /// the file has the size, the length and the pictures given, at their times.
    /// </summary>
    public async Task WriteAndPlay(IMedia media, string path)
    {
        var format = AudioFormat.Default;
        // Odd each way: a pixel is left out, the last column and row, which are white.
        const int Width = 321;
        const int Height = 181;
        var red = Picture(Width, Height, 40, 40, 220);
        var blue = Picture(Width, Height, 220, 80, 40);
        using (var writer = media.CreateVideoWriter(path, new VideoWriterOptions { Width = Width, Height = Height, FramesPerSecond = 10, Audio = format }))
        {
            check(writer.Width == 320 && writer.Height == 180, $"an odd size is written a pixel smaller: {writer.Width}×{writer.Height}");
            var silence = new float[(int)format.FramesIn(TimeSpan.FromMilliseconds(100)) * format.Channels];
            for (var i = 0; i < 30; i++)
            {
                var time = TimeSpan.FromMilliseconds(100 * i);
                writer.WriteSound(silence);
                // Faster than it happens: the encoder may be behind, and takes it later.
                if (!await within(() => writer.WritePicture(i < 15 ? red : blue, Width * 4, time)))
                {
                    check(false, $"picture {i} was never taken");
                    return;
                }
            }
            check(!writer.WritePicture(red, Width * 4, TimeSpan.FromSeconds(1)), "a picture before the last one is left out");
            check(writer.FramesWritten == 30, $"thirty pictures were written: {writer.FramesWritten}");
            var finished = writer.FinishAsync(TimeSpan.FromSeconds(3));
            check(await within(() => finished.IsCompleted), "the video is finished");
            await finished;
        }
        check(File.Exists(path) && new FileInfo(path).Length > 1000, $"the file stays once finished: {(File.Exists(path) ? new FileInfo(path).Length : 0)} bytes");

        using var player = media.CreatePlayer();
        player.IsMuted = true;
        player.Volume = 0;
        player.Open(new Uri(path));
        await within(() => player.State is not MediaState.Loading);
        check(player.State == MediaState.Ready, $"what was written opens: {player.State} {player.Error}");
        check(player.VideoSize == (320, 180), $"at its size: {player.VideoSize}");
        check(player.Duration is { } duration && Math.Abs(duration.TotalSeconds - 3) < 0.15, $"three seconds long: {player.Duration}");
        check(await within(() => player.Video.HasFrame), "its first picture comes");
        CheckPicture(player, "the first picture is red", static color => color.R > 0.6f && color.B < 0.4f);
        // Its sound, muted, on a device chosen, then on the default again while it plays.
        if (media.AudioOutputs is [var output, ..])
        {
            player.AudioOutput = output;
            check(player.AudioOutput == output, "it plays on the device chosen");
            player.Play();
            check(await within(() => player.Position > TimeSpan.FromMilliseconds(200)), $"and moves on: {player.State} at {player.Position} {player.Error}");
            player.AudioOutput = null;
            var before = player.Position;
            check(await within(() => player.Position > before), $"and on the default again: {player.State} at {player.Position} {player.Error}");
            player.Pause();
        }
        player.Seek(TimeSpan.FromSeconds(2.5));
        check(await within(() =>
        {
            player.UpdateVideo();
            return Look(player) is { } seen && seen.Time > TimeSpan.FromSeconds(2.3);
        }), $"it goes to where the second color shows: {player.State} at {player.Position}, showing {Look(player)}");
        CheckPicture(player, "there it is blue", static color => color.B > 0.6f && color.R < 0.4f);
        player.Close();

        // Given up: nothing stays.
        using (var writer = media.CreateVideoWriter(path, new VideoWriterOptions { Width = 320, Height = 180 }))
            _ = writer.WritePicture(red, Width * 4, TimeSpan.Zero);
        check(!File.Exists(path), "a video given up leaves no file");
    }

    /// <summary>Plays a stream that leaves its samples silent on the default device: it asks for them until stopped, and never after.</summary>
    /// <param name="media">The platform's media.</param>
    /// <param name="mayLackOutputs">Whether a machine without a device to play on is well too: what is played there goes nowhere, in its time.</param>
    public async Task PlaySilence(IMedia media, bool mayLackOutputs = false)
    {
        var outputs = media.AudioOutputs;
        check((mayLackOutputs && outputs.Count == 0) || (outputs.Count > 0 && outputs[0].IsDefault && outputs.Skip(1).All(output => !output.IsDefault)), $"the outputs, the default first: {string.Join(", ", outputs)}");
        check(outputs.Select(output => output.Id).Distinct().Count() == outputs.Count, "each listed once");
        var calls = 0;
        var wrong = 0;
        void Fill(Span<float> samples)
        {
            Interlocked.Increment(ref calls);
            if (samples.IsEmpty || samples.Length % 2 != 0 || samples.ContainsAnyExcept(0f)) Interlocked.Increment(ref wrong);
        }
        foreach (var device in (AudioOutputDevice?[])[null, outputs.Count > 0 ? outputs[0] : null])
        {
            using var stream = media.OpenAudioOutput(new AudioFormat(44100, 2), Fill, device);
            check(!stream.IsPlaying && stream.Filled == TimeSpan.Zero, "opened, it doesn't play yet");
            stream.Start();
            check(stream.IsPlaying, "started, it plays");
            check(await within(() => stream.Filled > TimeSpan.FromMilliseconds(300)), $"it asks for sound as it plays: {stream.Filled}");
            stream.Stop();
            var stopped = Volatile.Read(ref calls);
            var filled = stream.Filled;
            await Task.Delay(100);
            check(!stream.IsPlaying && Volatile.Read(ref calls) == stopped && stream.Filled == filled, "stopped, it asks for nothing");
            stream.Start();
            check(await within(() => stream.Filled > filled), "it goes on when started again");
            check(stream.Error is null, $"nothing failed: {stream.Error}");
        }
        check(wrong == 0, $"the samples come zeroed, whole frames: {wrong} of {calls} didn't");
        try
        {
            using var gone = media.OpenAudioOutput(AudioFormat.Default, Fill, new AudioOutputDevice("no such device", "Gone", false));
            check(false, "a device that isn't there can't be opened");
        }
        catch (InvalidOperationException)
        {
        }
    }

    /// <summary>
    /// Reads aloud at volume zero: to the end, word by word where <paramref name="tellsWords"/>; paused and going on;
    /// stopped; and into samples where the platform can.
    /// </summary>
    public async Task Read(ISpeech speech, bool tellsWords)
    {
        const string Text = "One two three.";
        var silent = new SpeechOptions { Volume = 0, Language = "en-US", Rate = 2 };
        var voices = speech.Voices;
        check(voices.Count > 0 && voices.All(voice => voice.Id != "" && voice.Name != ""), $"voices are listed, by name: {voices.Count}");
        check(voices.Select(voice => voice.Id).Distinct().Count() == voices.Count, "each voice once");

        using var speaker = speech.CreateSpeaker();
        var words = new List<SpokenWord>();
        speaker.Changed += () =>
        {
            if (speaker.Word is { } word) words.Add(word);
        };
        speaker.Speak(Text, silent);
        check(speaker.State == SpeechState.Speaking, $"it speaks at once: {speaker.State}");
        check(await within(() => speaker.State == SpeechState.Idle), $"it reads to the end: {speaker.State}");
        check(speaker.Error is null && speaker.Word is null, $"without failing: {speaker.Error}");
        if (tellsWords)
            check(words.Select(word => Text.Substring(word.Start, word.Length).TrimEnd('.')).SequenceEqual(["One", "two", "three"]), $"it tells each word as it comes: {string.Join(", ", words)}");

        speaker.Speak("This sentence is long enough to be paused in its middle, and to be stopped before it ends by itself, which it would only do much later.", silent with { Rate = 1 });
        speaker.Pause();
        check(speaker.State == SpeechState.Paused, $"it pauses: {speaker.State}");
        await Task.Delay(300);
        check(speaker.State == SpeechState.Paused, $"and stays paused: {speaker.State}");
        speaker.Resume();
        check(speaker.State == SpeechState.Speaking, $"it goes on: {speaker.State}");
        words.Clear();
        if (tellsWords) check(await within(() => words.Count > 0), "from where it was");
        speaker.Stop();
        check(speaker.State == SpeechState.Idle && speaker.Word is null, "it stops at once");

        if (!speech.CanSynthesize) return;
        var usual = await speech.SynthesizeAsync(Text, new SpeechOptions { Language = "en-US" });
        var loudest = Loudest(usual);
        check(usual.Duration > TimeSpan.FromSeconds(0.4) && usual.Duration < TimeSpan.FromSeconds(10) && loudest is > 0.02f and <= 1,
            $"the text as samples: {usual.Duration} at {usual.Format.SampleRate} Hz, up to {loudest}");
        var fast = await speech.SynthesizeAsync(Text, new SpeechOptions { Language = "en-US", Rate = 2, Volume = 0.25f });
        check(fast.Duration < usual.Duration * 0.8, $"read faster it is shorter: {fast.Duration} for {usual.Duration}");
        check(Loudest(fast) < loudest * 0.6f, $"and quieter, quieter: {Loudest(fast)} for {loudest}");
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        try
        {
            _ = await speech.SynthesizeAsync(Text, null, cancelled.Token);
            check(false, "a text given up isn't read");
        }
        catch (OperationCanceledException)
        {
        }
    }

    private static float Loudest(SpokenAudio audio) => audio.Samples.Max(MathF.Abs);

    private void CheckPicture(IMediaPlayer player, string what, Func<Color, bool> expected)
    {
        var seen = Look(player);
        check(seen is { } picture && expected(picture.Color), $"{what}: {seen?.Color}");
    }

    // The color in the middle of the picture shown, let go at once: no renderer holds it.
    private static (Color Color, TimeSpan Time)? Look(IMediaPlayer player)
    {
        if (player.Video.Acquire() is not { } frame) return null;
        var seen = (frame.GetPixel(frame.Width / 2, frame.Height / 2), frame.Timestamp);
        var recycler = new Recycler();
        new DrawingContext(recycler).Release(frame);
        recycler.NextFrame();
        return seen;
    }

    private static byte[] Picture(int width, int height, byte blue, byte green, byte red)
    {
        var pixels = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var pixel = pixels.AsSpan(((y * width) + x) * 4, 4);
                if (x == width - 1 || y == height - 1) pixel.Fill(255);
                else (pixel[0], pixel[1], pixel[2], pixel[3]) = (blue, green, red, 255);
            }
        }
        return pixels;
    }
}
