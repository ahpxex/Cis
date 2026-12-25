using System.Diagnostics;
using System.Runtime.InteropServices;
using Cis.Graphics;
using Cis.Interop.Linux;
using Cis.Interop.Linux.Tests;
using Cis.Platform.WindowTests;
using Path = System.IO.Path;

namespace Cis.Platform.Linux.Tests;

/// <summary>
/// Sound the app makes and hears and videos it writes, through GStreamer (<see cref="LinuxAudioOutput"/>,
/// <see cref="LinuxAudioInput"/>, <see cref="LinuxVideoWriter"/>): all that is played is silence, and what is heard is a
/// test tone, never the microphone. Devices, the cameras GStreamer lists among them, are those of a PipeWire of the test's own.
/// </summary>
public sealed partial class SoundTests
{
    private static readonly string[] s_daemonVariables = ["PIPEWIRE_RUNTIME_DIR", "PIPEWIRE_REMOTE", "PULSE_SERVER"];

    [Fact]
    public Task A_video_is_written_and_plays_back_as_it_was() => WithSoundAsync(static async () =>
    {
        RequireGStreamer("mp4mux", "h264parse", "appsrc");
        if (!Array.Exists(LinuxVideoWriter.Encoders, encoder => Gst.HasElement(encoder.Element))) Missing("GStreamer has no H.264 encoder");
        using var ui = new UiThread();
        var media = CreateMedia(ui);
        var path = Path.Combine(Path.GetTempPath(), $"cis-video-{Environment.ProcessId}.mp4");
        try
        {
            await RunChecks(ui, checks => checks.WriteAndPlay(media, path));
            ui.ThrowIfFailed();
        }
        finally
        {
            File.Delete(path);
            await ui.Run(media.Dispose);
        }
    });

    [Fact]
    public Task A_stream_asks_for_its_sound_while_it_plays() => WithSoundAsync(static async () =>
    {
        RequireGStreamer("appsrc", "autoaudiosink");
        using var ui = new UiThread();
        var media = CreateMedia(ui);
        await RunChecks(ui, checks => checks.PlaySilence(media, mayLackOutputs: true));
        await ui.Run(media.Dispose);
        ui.ThrowIfFailed();
    });

    [Fact]
    public Task A_sound_plays_muted_to_its_end_without_a_picture() => WithSoundAsync(static async () =>
    {
        RequireGStreamer("playbin", "wavparse", "autoaudiosink");
        using var ui = new UiThread();
        var media = CreateMedia(ui);
        var player = await ui.Run(media.CreatePlayer);
        var sound = Path.Combine(Path.GetTempPath(), $"cis-media-tests-{Environment.ProcessId}-{Guid.NewGuid():N}.wav");
        try
        {
            await File.WriteAllBytesAsync(sound, MediaTests.Wave(TimeSpan.FromSeconds(0.5)), TestContext.Current.CancellationToken);
            await ui.Run(() =>
            {
                player.IsMuted = true;
                player.Open(new Uri(sound));
            });
            await MediaTests.Until(ui, () => player.State is not MediaState.Loading);
            await ui.Run(() =>
            {
                Assert.True(player.State == MediaState.Ready && player.VideoSize is null && player.Duration is { } duration && Math.Abs(duration.TotalSeconds - 0.5) < 0.05,
                    $"a sound opens ready, without pictures: {MediaTests.Describe(player)}, {player.VideoSize}");
                player.Play();
            });
            await MediaTests.Until(ui, () =>
            {
                player.UpdateVideo();
                return player.State != MediaState.Playing;
            });
            await ui.Run(() => Assert.True(player.State == MediaState.Ended && !player.Video.HasFrame, $"the sound plays to its end, with no picture: {MediaTests.Describe(player)}"));
        }
        finally
        {
            File.Delete(sound);
            await ui.Run(player.Dispose);
        }
        ui.ThrowIfFailed();
    });

    [Fact]
    public async Task A_microphones_samples_come_as_they_are_heard()
    {
        RequireGStreamer("audiotestsrc", "appsink");
        using var ui = new UiThread();
        var media = CreateMedia(ui);
        var format = new AudioFormat(16000, 1);
        var gate = new Lock();
        var loudest = 0f;
        var expected = 0L;
        var gaps = 0;
        await ui.Run(() =>
        {
            media.ReadPermission = static _ => PermissionStatus.Denied;
            Assert.Throws<UnauthorizedAccessException>(() => media.OpenMicrophone(format, static (_, _) => { }));
            media.ReadPermission = static _ => PermissionStatus.Granted;
            media.MicrophoneSource = "audiotestsrc is-live=true volume=0.5 freq=440";
        });
        var input = await ui.Run(() => media.OpenMicrophone(format, (samples, time) =>
        {
            lock (gate)
            {
                if (time != format.TimeOf(expected)) gaps++;
                expected += samples.Length;
                foreach (var sample in samples) loudest = Math.Max(loudest, Math.Abs(sample));
            }
        }));
        await BusChecks.Until(() =>
        {
            lock (gate) return expected > format.SampleRate / 4;
        }, "a quarter of a second");
        Assert.True(await ui.Run(() => input.IsListening));
        await ui.Run(input.Dispose);
        long heard;
        lock (gate) heard = expected;
        await Task.Delay(100, TestContext.Current.CancellationToken);
        lock (gate)
        {
            Assert.Equal(heard, expected);
            Assert.Equal(0, gaps);
            Assert.InRange(loudest, 0.45f, 0.55f);
        }
        await ui.Run(media.Dispose);
        ui.ThrowIfFailed();
    }

    [Fact]
    public Task Devices_are_listed_followed_and_played_on() => WithPipeWireAsync(async pipeWire =>
    {
        using var ui = new UiThread();
        var media = CreateMedia(ui);
        var changes = 0;
        await ui.Run(() => media.AudioOutputsChanged += () => changes++);
        pipeWire.StartSink("cis-null");
        await pipeWire.FindNodeAsync("cis-null");
        await BusChecks.Until(() => ui.Run(() => changes > 0 && media.AudioOutputs.Any(output => output.Id == "cis-null")), "the device");
        var device = (await ui.Run(() => media.AudioOutputs)).Single(output => output.Id == "cis-null");
        Assert.Equal("Cis Null", device.Name);
        var asked = 0;
        var output = await ui.Run(() => media.OpenAudioOutput(new AudioFormat(48000, 2), _ => Interlocked.Increment(ref asked), device));
        await ui.Run(output.Start);
        await BusChecks.Until(() => ui.Run(() => output.Filled > TimeSpan.FromMilliseconds(300)), "sound on it");
        Assert.Null(await ui.Run(() => output.Error));
        await ui.Run(output.Dispose);
        // Listing, of cameras and microphones too, leaves the watching as it is.
        _ = await ui.Run(() => media.Cameras);
        _ = LinuxMicrophones.Any();
        var before = await ui.Run(() => changes);
        pipeWire.StopSource("cis-null");
        await BusChecks.Until(() => ui.Run(() => changes > before && media.AudioOutputs.All(output => output.Id != "cis-null")), "it to be gone");
        await ui.Run(() => Assert.Throws<InvalidOperationException>(() => media.OpenAudioOutput(AudioFormat.Default, static _ => { }, device)));
        await ui.Run(media.Dispose);
        ui.ThrowIfFailed();
    });

    /// <summary>
    /// An app that plays a sound now and then opens, starts and stops an output each time: none waits for PipeWire's
    /// thread, nor does stopping before anything was heard.
    /// </summary>
    [Fact]
    public Task An_output_starts_and_stops_over_and_over() => WithPipeWireAsync(static async pipeWire =>
    {
        using var ui = new UiThread();
        var media = CreateMedia(ui);
        pipeWire.StartSink("cis-null");
        await pipeWire.FindNodeAsync("cis-null");
        var device = new AudioOutputDevice("cis-null", "Cis Null", false);
        for (var i = 0; i < 60; i++)
        {
            var waits = i % 3 != 0;
            var output = await ui.Run(() =>
            {
                var opened = media.OpenAudioOutput(new AudioFormat(48000, 2), static _ => { }, device);
                opened.Start();
                return opened;
            }).WaitAsync(Waits.Timeout, TestContext.Current.CancellationToken);
            if (waits) await Task.Delay(i, TestContext.Current.CancellationToken);
            await ui.Run(output.Dispose).WaitAsync(Waits.Timeout, TestContext.Current.CancellationToken);
            Assert.Null(output.Error);
        }
        // Only its PulseAudio server plays: without it, the output says so.
        pipeWire.StopPulse();
        var error = await ui.Run(() => Assert.Throws<InvalidOperationException>(() => media.OpenAudioOutput(AudioFormat.Default, static _ => { }, device)));
        Assert.Contains("pipewire-pulse", error.Message, StringComparison.Ordinal);
        await ui.Run(media.Dispose);
        ui.ThrowIfFailed();
    });

    /// <summary>
    /// What plays or shows a camera uses the connection GStreamer's plugin shares, which outlives the listing; the
    /// provider leaves what it had on a connection there, pointing at devices that are gone: a node that goes, or the
    /// connection's end, then ended the process.
    /// </summary>
    [Fact]
    public Task Listing_devices_while_the_plugins_connection_is_used_leaves_nothing_on_it() => WithPipeWireAsync(async pipeWire =>
    {
        // PulseAudio's provider would list each once more.
        pipeWire.StopPulse();
        pipeWire.StartSink("cis-null");
        pipeWire.StartSink("cis-other");
        await pipeWire.FindNodeAsync("cis-null");
        await pipeWire.FindNodeAsync("cis-other");
        // An element of the plugin's connects as it becomes ready.
        var player = Gst.Make("pipewiresink");
        Assert.NotEqual(GStreamer.StateChangeFailure, GStreamer.gst_element_set_state(player, GStreamer.StateReady));

        Assert.Equal(2, CountSinks());
        GstDevices.Watch(static () => { })!.Dispose();
        Assert.Equal(2, CountSinks());

        pipeWire.StopSource("cis-other");
        await BusChecks.Until(() => Task.FromResult(CountSinks() == 1), "the sink to go");
        _ = GStreamer.gst_element_set_state(player, GStreamer.StateNull);
        GStreamer.gst_object_unref(player);
        Assert.Equal(1, CountSinks());

        // PipeWire gone: nothing is listed, and nothing waits for it.
        pipeWire.Stop();
        Assert.Equal(0, CountSinks());

        static int CountSinks()
        {
            var count = 0;
            GstDevices.Visit("Audio/Sink", device =>
            {
                // WirePlumber has a sink of its own while there is no other.
                if (NameOf(device) == "Cis Null") count++;
                return false;
            });
            return count;
        }
    });

    /// <summary>A camera that GStreamer lists, as an app outside the sandbox has it: PipeWire's source may say nothing as its node goes, nor as PipeWire does.</summary>
    [Fact]
    public Task A_cameras_session_stops_as_the_camera_goes_and_as_pipewire_does() => WithPipeWireAsync(static async pipeWire =>
    {
        using var ui = new UiThread();
        var media = await ui.Run(() => CreateMedia(ui));
        foreach (var (name, goes) in ((string, Action)[])[("cis-camera-1", () => pipeWire.StopSource("cis-camera-1")), ("cis-camera-2", pipeWire.Stop)])
        {
            pipeWire.StartSource(name, 0xFF3366CC, isCamera: true);
            await pipeWire.FindNodeAsync(name);
            CameraDevice? camera = null;
            await BusChecks.Until(() => ui.Run(() => (camera = media.Cameras.FirstOrDefault(found => found.Id == name)) is not null), "the camera to be listed");
            var surface = new VideoSurface();
            var session = await ui.Run(() => media.StartCamera(surface, camera));
            await BusChecks.Until(() => surface.HasFrame, "the camera's pictures");
            Assert.True(session.IsRunning, session.Error);
            goes();
            await BusChecks.Until(() => ui.Run(() => !session.IsRunning), "the session to stop with its camera");
            Assert.False(string.IsNullOrEmpty(session.Error));
            await ui.Run(session.Dispose);
        }
        await ui.Run(media.Dispose);
        ui.ThrowIfFailed();
    });

    /// <summary>A connection is made to be handed over at once: PipeWire's own thread for it, just started, must end all the same.</summary>
    [Fact]
    public Task Connections_are_made_one_after_another_without_waiting_for_each_other() => WithPipeWireAsync(static pipeWire =>
    {
        var made = 0;
        var worker = new Thread(() =>
        {
            for (; made < 2000; made++)
            {
                using var connection = PipeWire.Connect();
                if (connection is null) return;
            }
        });
        worker.IsBackground = true;
        worker.Start();
        Assert.True(worker.Join(6 * Waits.Timeout), $"Connection {made} never came.");
        Assert.Equal(2000, made);
        return Task.CompletedTask;
    });

    private static unsafe string? NameOf(nint device) => GLib.TakeUtf8(GStreamer.gst_device_get_display_name(device));

    /// <summary>
    /// Runs <paramref name="test"/>, which plays on the default output, with a PipeWire of its own, whose is a sink that
    /// goes nowhere; where none is installed, with what the computer has.
    /// </summary>
    private static Task WithSoundAsync(Func<Task> test) => PrivatePipeWire.Missing() is not null ? test() : WithPipeWireAsync(async pipeWire =>
    {
        pipeWire.StartSink("cis-null");
        await pipeWire.FindNodeAsync("cis-null");
        await test();
    });

    /// <summary>Runs <paramref name="test"/> with a PipeWire of its own that the process's GStreamer finds; skipped where none is installed.</summary>
    private static async Task WithPipeWireAsync(Func<PrivatePipeWire, Task> test)
    {
        if (PrivatePipeWire.Missing() is { } missing)
        {
            if (Environment.GetEnvironmentVariable("CIS_REQUIRE_SCREENCAST") == "1") Assert.Fail($"{missing}, and CIS_REQUIRE_SCREENCAST is set.");
            Assert.Skip($"{missing}: there are no devices of the test's own.");
        }
        using var bus = new PrivateBus();
        bus.Require();
        var folder = Directory.CreateTempSubdirectory("cis-sound-").FullName;
        using var pipeWire = new PrivatePipeWire(folder, bus);
        await pipeWire.StartAsync();
        // GStreamer's provider looks for the daemon in the process's own variables, which .NET's don't reach.
        var kept = s_daemonVariables.Select(name => (Name: name, Value: Environment.GetEnvironmentVariable(name))).ToArray();
        foreach (var (name, _) in kept) _ = setenv(name, pipeWire.Variables()[name], 1);
        try
        {
            await test(pipeWire);
        }
        finally
        {
            foreach (var (name, value) in kept) _ = value is null ? unsetenv(name) : setenv(name, value, 1);
            pipeWire.Stop();
            Directory.Delete(folder, recursive: true);
        }
    }

    // Longer than each wait in them, which says what never came.
    private static Task RunChecks(UiThread ui, Func<SoundAndVideoChecks, Task> run) =>
        ui.Dispatcher.InvokeAsync(() => run(Checks())).Unwrap().WaitAsync(Waits.Timeout * 3, TestContext.Current.CancellationToken);

    private static SoundAndVideoChecks Checks() => new(static (held, what) => Assert.True(held, what), static async condition =>
    {
        var waited = Stopwatch.StartNew();
        while (!condition())
        {
            if (waited.Elapsed > Waits.Timeout) return false;
            await Task.Delay(5);
        }
        return true;
    });

    private static LinuxMedia CreateMedia(UiThread ui) =>
        LinuxMedia.TryCreate(() => ui.Dispatcher, static _ => PermissionStatus.Granted, static () => false,
            new PortalCameras(static () => throw new InvalidOperationException("Nothing here asks the portal.")), out var why) ?? throw new InvalidOperationException(why);

    private static void RequireGStreamer(params string[] elements)
    {
        if (!GStreamer.TryInitialize(out var why)) Missing(why!);
        foreach (var element in elements)
        {
            if (!Gst.HasElement(element)) Missing($"GStreamer's {element} isn't installed");
        }
    }

    private static void Missing(string what)
    {
        if (Environment.GetEnvironmentVariable("CIS_REQUIRE_GSTREAMER") == "1") Assert.Fail($"{what}, and CIS_REQUIRE_GSTREAMER is set.");
        Assert.Skip($"{what}.");
    }

    [LibraryImport("libc", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int setenv(string name, string value, int overwrite);

    [LibraryImport("libc", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int unsetenv(string name);
}
