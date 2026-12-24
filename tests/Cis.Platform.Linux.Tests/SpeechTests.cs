using System.Net;
using System.Net.Sockets;

namespace Cis.Platform.Linux.Tests;

/// <summary>
/// Reading aloud through Speech Dispatcher (<see cref="LinuxSpeech"/>), against a service of the tests' own
/// (<see cref="SpeechServer"/>): nothing is heard, and the machine's service is never started.
/// </summary>
public sealed class SpeechTests : IDisposable
{
    private const string AddressVariable = "SPEECHD_ADDRESS";

    private readonly string? _address = Environment.GetEnvironmentVariable(AddressVariable);

    public void Dispose() => Environment.SetEnvironmentVariable(AddressVariable, _address);

    [Fact]
    public void The_service_is_where_its_own_library_looks()
    {
        Assert.Equal("/run/speech.sock", SpeechDispatcher.EndPoint("unix_socket:/run/speech.sock", "/run/user/1")!.ToString());
        Assert.Equal(new DnsEndPoint("there", 7000), SpeechDispatcher.EndPoint("inet_socket:there:7000", null));
        Assert.Equal(new DnsEndPoint("127.0.0.1", 6560), SpeechDispatcher.EndPoint("inet_socket", null));
        Assert.Equal("/run/user/1/speech-dispatcher/speechd.sock", Assert.IsType<UnixDomainSocketEndPoint>(SpeechDispatcher.EndPoint(null, "/run/user/1")).ToString());
        Assert.Null(SpeechDispatcher.EndPoint("", null));
    }

    [Fact]
    public void A_mark_stands_before_each_word_and_the_text_is_escaped()
    {
        var (markup, words) = LinuxSpeech.MarkWords("“Ça va?” — a <b> & 你好\n1.5");
        Assert.Equal("<speak><mark name=\"0\"/>“Ça <mark name=\"1\"/>va?” — <mark name=\"2\"/>a <mark name=\"3\"/>&lt;b&gt; &amp; <mark name=\"4\"/>你好 <mark name=\"5\"/>1.5</speak>", markup);
        Assert.Equal([new(1, 2), new(4, 2), new(11, 1), new(14, 1), new(19, 2), new(22, 3)], words);
    }

    [Fact]
    public void Settings_are_the_services_scales_and_what_the_user_set_stands()
    {
        Assert.Empty(LinuxSpeech.Settings(new SpeechOptions()));
        Assert.Equal(["SET self LANGUAGE de", "SET self RATE 65", "SET self PITCH -100", "SET self VOLUME -100"],
            LinuxSpeech.Settings(new SpeechOptions { Language = "de", Rate = 2, Pitch = 0.5f, Volume = 0 }));
        // Its voice has a language; a name can't end the command.
        Assert.Equal(["SET self OUTPUT_MODULE two", "SET self LANGUAGE en-GB", "SET self SYNTHESIS_VOICE A/B C", "SET self RATE -100"],
            LinuxSpeech.Settings(new SpeechOptions { Voice = new SpeechVoice("two/A/B\nC", "A", "en-GB"), Language = "de", Rate = 0.5f }));
    }

    [Fact]
    public async Task Every_synthesizers_voices_are_listed()
    {
        using var server = Start();
        using var ui = new UiThread();
        var voices = await ui.Run(() => LinuxSpeech.TryCreate(ui.Dispatcher)!.Voices);
        Assert.Equal([new("one/Ann", "Ann", "en-GB"), new("one/Bo", "Bo", "zh"), new("two/Ann", "Ann", "")], voices);
        Assert.DoesNotContain("SET self OUTPUT_MODULE dummy", server.Commands);
        ui.ThrowIfFailed();
    }

    [Fact]
    public async Task A_text_is_read_word_by_word_to_its_end()
    {
        using var server = Start();
        using var ui = new UiThread();
        var told = new List<(SpeechState, SpokenWord?)>();
        var speaker = await ui.Run(() =>
        {
            var speaker = LinuxSpeech.TryCreate(ui.Dispatcher)!.CreateSpeaker();
            speaker.Changed += () => told.Add((speaker.State, speaker.Word));
            speaker.Speak("Two words.\n.dot", new SpeechOptions { Rate = 0.75f });
            Assert.Equal(SpeechState.Speaking, speaker.State);
            return speaker;
        });
        await BusChecks.Until(() => server.Text is not null, "the text");
        Assert.Equal("<speak><mark name=\"0\"/>Two <mark name=\"1\"/>words. <mark name=\"2\"/>.dot</speak>", server.Text);
        Assert.Contains("SET self RATE -50", server.Commands);
        server.ReadWord(0);
        server.ReadWord(1);
        server.Finish();
        await BusChecks.Until(() => ui.Run(() => speaker.State == SpeechState.Idle), "the end");
        Assert.Equal([(SpeechState.Speaking, new SpokenWord(0, 3)), (SpeechState.Speaking, new SpokenWord(4, 5)), (SpeechState.Idle, null)], told);
        await ui.Run(speaker.Dispose);
        ui.ThrowIfFailed();
    }

    [Fact]
    public async Task Pausing_going_on_and_stopping_reach_the_service_even_before_it_has_the_text()
    {
        using var server = Start();
        using var ui = new UiThread();
        var changes = 0;
        var speaker = await ui.Run(() =>
        {
            var speaker = LinuxSpeech.TryCreate(ui.Dispatcher)!.CreateSpeaker();
            speaker.Changed += () => changes++;
            speaker.Speak("Something long.");
            speaker.Pause();
            Assert.Equal(SpeechState.Paused, speaker.State);
            return speaker;
        });
        await BusChecks.Until(() => server.Commands.Contains("PAUSE self"), "the pause");
        await ui.Run(speaker.Resume);
        await BusChecks.Until(() => server.Commands.Contains("RESUME self"), "going on");
        await ui.Run(() =>
        {
            speaker.Stop();
            Assert.Equal(SpeechState.Idle, speaker.State);
        });
        await BusChecks.Until(() => server.Commands.Contains("CANCEL self"), "the stop");
        // What the app stopped itself it isn't told of.
        await ui.Run(() => Assert.Equal(0, changes));
        ui.ThrowIfFailed();
    }

    [Fact]
    public async Task A_service_without_markup_reads_the_text_plain()
    {
        using var server = Start(takesMarkup: false);
        using var ui = new UiThread();
        var speaker = await ui.Run(() =>
        {
            var speaker = LinuxSpeech.TryCreate(ui.Dispatcher)!.CreateSpeaker();
            speaker.Speak("a < b");
            return speaker;
        });
        await BusChecks.Until(() => server.Text is not null, "the text");
        Assert.Equal("a < b", server.Text);
        server.Finish();
        await BusChecks.Until(() => ui.Run(() => speaker.State == SpeechState.Idle), "the end");
        Assert.Null(await ui.Run(() => speaker.Error));
        ui.ThrowIfFailed();
    }

    [Fact]
    public void A_connection_closed_by_another_thread_just_ends_for_the_one_that_follows_it()
    {
        using var server = Start();
        using var speech = SpeechDispatcher.Connect();
        speech.Dispose();
        Assert.Null(speech.Next());
        Assert.Throws<IOException>(() => speech.Request("CANCEL self"));
    }

    [Fact]
    public async Task A_service_that_goes_away_fails_the_text()
    {
        using var server = Start();
        using var ui = new UiThread();
        var speaker = await ui.Run(() =>
        {
            var speaker = LinuxSpeech.TryCreate(ui.Dispatcher)!.CreateSpeaker();
            speaker.Speak("Something long.");
            return speaker;
        });
        await BusChecks.Until(() => server.Text is not null, "the text");
        server.Stop();
        await BusChecks.Until(() => ui.Run(() => speaker.State == SpeechState.Idle), "the failure");
        Assert.NotNull(await ui.Run(() => speaker.Error));
        ui.ThrowIfFailed();
    }

    private static SpeechServer Start(bool takesMarkup = true)
    {
        var server = new SpeechServer { TakesMarkup = takesMarkup };
        Environment.SetEnvironmentVariable(AddressVariable, server.Address);
        return server;
    }
}
