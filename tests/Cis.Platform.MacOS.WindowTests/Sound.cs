using Cis.Graphics;
using Cis.Interop.ObjC;
using Cis.Platform.WindowTests;

namespace Cis.Platform.MacOS.WindowTests;

/// <summary>
/// Videos written, streams of sound, speech, gamepads and what the system shows as playing, for real but never heard:
/// silence, volume zero, and something shown as paused, which takes the media keys from no app that plays. An app
/// without a window (<see cref="WindowlessRun"/>), as speech is told on the main thread's run loop.
/// </summary>
internal static class Sound
{
    /// <summary>The argument this is run with, in a process of its own.</summary>
    public const string Argument = "--sound";

    public static async Task Script(WindowlessRun run)
    {
        var media = (MacMedia)run.Platform.Media!;
        var checks = new SoundAndVideoChecks(run.Check, WindowlessRun.Within);

        run.Step("writing a video");
        await checks.WriteAndPlay(media, System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"cis-window-tests-written-{Environment.ProcessId}.mp4"));

        run.Step("a stream of sound");
        if (media.AudioOutputs.Count > 0) await checks.PlaySilence(media);
        else run.NotChecked("a stream of sound: this Mac has nothing to play on");
        Microphone(run, media);

        run.Step("speech");
        var speech = run.Platform.Speech;
        run.Check(speech is { CanSynthesize: true }, "the platform speaks, and into samples");
        if (speech is not null)
        {
            if (speech.Voices.Count > 0) await checks.Read(speech, tellsWords: true);
            else run.NotChecked("speech: this Mac has no voices");
        }

        await NowPlaying(run);

        run.Step("gamepads");
        var gamepads = run.Platform.Gamepads;
        run.Check(gamepads is not null, "the platform reads gamepads");
        foreach (var gamepad in gamepads?.Connected ?? []) run.Check(gamepad.IsConnected && gamepad.Name != "", $"a gamepad is named: {gamepad.Name}");
    }

    /// <summary>A microphone the user hasn't allowed isn't listened to; the status read is forced, so nothing asks.</summary>
    private static void Microphone(WindowlessRun run, MacMedia media)
    {
        var system = MacPermissions.Read(PermissionKind.Microphone);
        var heard = 0;
        try
        {
            foreach (var status in new[] { PermissionStatus.NotDetermined, PermissionStatus.Denied, PermissionStatus.Restricted })
            {
                media.ReadPermission = _ => status;
                try
                {
                    using var input = media.OpenMicrophone(AudioFormat.Default, (_, _) => heard++);
                    run.Check(false, $"a microphone {status} isn't listened to");
                }
                catch (UnauthorizedAccessException)
                {
                }
            }
        }
        finally
        {
            media.ReadPermission = MacPermissions.Read;
        }
        run.Check(heard == 0 && MacPermissions.Read(PermissionKind.Microphone) == system, "nothing was heard, and nothing was asked");
    }

    private static async Task NowPlaying(WindowlessRun run)
    {
        run.Step("now playing");
        var playing = (MacNowPlaying)run.Platform.NowPlaying!;
        var asked = new List<MediaCommandRequest>();
        playing.CommandReceived += asked.Add;
        playing.Commands = MediaCommands.Play | MediaCommands.Next | MediaCommands.Seek;
        playing.Show(new NowPlayingInfo
        {
            Title = "Cis window tests",
            Artist = "Nobody",
            Artwork = Bitmap.FromStraightRgba(1, 1, [200, 40, 40, 255]),
            Duration = TimeSpan.FromSeconds(100),
            Position = TimeSpan.FromSeconds(10),
            State = NowPlayingState.Paused,
        });
        using (AutoreleasePool.Push())
        {
            var center = Msg.Send(ObjCRuntime.GetClass("MPNowPlayingInfoCenter"), Sel.Get("defaultCenter"));
            var info = Msg.Send(center, Sel.Get("nowPlayingInfo"));
            run.Check(Text("MPMediaItemPropertyTitle") == "Cis window tests" && Text("MPMediaItemPropertyArtist") == "Nobody", "the system has the title and the artist");
            run.Check(Number("MPNowPlayingInfoPropertyElapsedPlaybackTime") == 10 && Number("MPMediaItemPropertyPlaybackDuration") == 100 && Number("MPNowPlayingInfoPropertyPlaybackRate") == 0,
                "and where it is, not moving");
            run.Check(Msg.Send(center, Sel.Get("playbackState")) == 2, "it is paused");
            var artwork = Value("MPMediaItemPropertyArtwork");
            run.Check(artwork != 0 && Msg.Send(artwork, Sel.Get("imageWithSize:"), new CGSize(1, 1), 0) != 0, "the cover is drawn when asked for");
            var remote = Msg.Send(ObjCRuntime.GetClass("MPRemoteCommandCenter"), Sel.Get("sharedCommandCenter"));
            foreach (var (name, expected) in new[] { ("playCommand", true), ("pauseCommand", false), ("togglePlayPauseCommand", true), ("nextTrackCommand", true), ("previousTrackCommand", false), ("changePlaybackPositionCommand", true) })
                run.Check(Msg.SendBool(Msg.Send(remote, Sel.Get(name)), Sel.Get("isEnabled")) == expected, $"{name} is {(expected ? "offered" : "not offered")}");

            nint Value(string key) => Msg.Send(info, Sel.Get("objectForKey:"), Frameworks.ReadPointerConstant(Frameworks.MediaPlayerHandle, key));
            string Text(string key) => NSString.ToManaged(Value(key));
            double Number(string key) => Msg.SendDouble(Value(key), Sel.Get("doubleValue"));
        }
        playing.Handle("togglePlayPauseCommand");
        playing.Handle("previousTrackCommand");
        playing.Handle("nextTrackCommand");
        playing.Handle("changePlaybackPositionCommand", 42);
        playing.Handle("skipForwardCommand", 5);
        await WindowlessRun.Within(() => asked.Count >= 4);
        MediaCommandRequest[] expectedAsked =
        [
            new(MediaCommands.Play),
            new(MediaCommands.Next),
            new(MediaCommands.Seek, TimeSpan.FromSeconds(42)),
            new(MediaCommands.Seek, TimeSpan.FromSeconds(15)),
        ];
        run.Check(asked.SequenceEqual(expectedAsked), $"the app is asked what it offers, in order: {string.Join(", ", asked)}");
        playing.Show(null);
        var after = Msg.Send(Msg.Send(ObjCRuntime.GetClass("MPNowPlayingInfoCenter"), Sel.Get("defaultCenter")), Sel.Get("nowPlayingInfo"));
        run.Check(after == 0 || Msg.Send(after, Sel.Get("count")) == 0, "taken away, nothing is shown");
    }
}
