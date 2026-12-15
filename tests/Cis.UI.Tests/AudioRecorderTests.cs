using Cis.Platform;
using Cis.Platform.Headless;
using Cis.Reactive;
using Cis.Testing;
using static Cis.UI.Markup;

namespace Cis.UI.Tests;

/// <summary>
/// A recorder of the microphone with what it does as signals: it never asks for the microphone, its meter follows the
/// recording while it goes on (allocating nothing), a recording the system ends says why, and one going on is finished
/// as its block goes. The platform's is Headless's.
/// </summary>
public class AudioRecorderTests : IDisposable
{
    private readonly string _file = Path.Combine(Path.GetTempPath(), $"cis-recording-{Guid.NewGuid():N}.m4a");

    public void Dispose()
    {
        File.Delete(_file);
        GC.SuppressFinalize(this);
    }

    private static HeadlessOptions MicrophoneAllowed() => new()
    {
        PermissionStatuses = new Dictionary<PermissionKind, PermissionStatus> { [PermissionKind.Microphone] = PermissionStatus.Granted },
    };

    [Fact]
    public void A_microphone_the_user_hasnt_allowed_doesnt_record_and_says_why_without_asking()
    {
        AudioRecorder? recorder = null;
        using var ui = new UIHarness(Window("Recorder", size: new Size(200, 120), content: () => recorder = UseAudioRecorder()));
        ui.Frames();
        recorder!.Start(_file);
        Assert.Equal(RecorderState.Stopped, recorder.State.Peek());
        Assert.False(recorder.IsRecording);
        Assert.Contains("hasn't allowed the app the microphone", recorder.Error.Peek(), StringComparison.Ordinal);
        Assert.Equal(_file, recorder.Path.Peek());
        Assert.False(File.Exists(_file));
        Assert.Empty(ui.Platform.Permissions!.Asking);

        // Allowed later, the same recorder records, and the reason goes.
        ui.Platform.Permissions.SetStatus(PermissionKind.Microphone, PermissionStatus.Granted);
        recorder.Start(_file);
        Assert.True(recorder.IsRecording);
        Assert.Null(recorder.Error.Peek());
        recorder.Stop();
    }

    [Fact]
    public void Its_meter_and_length_follow_the_recording_while_it_goes_on_and_the_file_is_finished_as_it_stops()
    {
        AudioRecorder? recorder = null;
        using var ui = new UIHarness(Window("Recorder", size: new Size(200, 120), content: () => recorder = UseAudioRecorder()), MicrophoneAllowed());
        ui.Frames();
        var levels = new List<AudioLevel>();
        using var following = Cis.Reactive.Reactive.Follow(() => recorder!.Level.Value, levels.Add);

        recorder!.Start(_file);
        var headless = Assert.Single(ui.Platform.Media!.Recorders);
        Assert.Equal(RecorderState.Recording, recorder.State.Peek());
        headless.SetLevel(new AudioLevel(-12, -3));
        ui.Platform.AdvanceTime(AudioRecorder.MeterInterval);
        Assert.Equal(new AudioLevel(-12, -3), recorder.Level.Peek());
        ui.Platform.AdvanceTime(TimeSpan.FromSeconds(2) - AudioRecorder.MeterInterval);
        Assert.Equal(TimeSpan.FromSeconds(2), recorder.Duration.Peek());

        // Paused, the meter reads silence and the length stands still; resumed, both go on.
        recorder.Pause();
        Assert.Equal(RecorderState.Paused, recorder.State.Peek());
        Assert.Equal(AudioLevel.Silence, recorder.Level.Peek());
        ui.Platform.AdvanceTime(TimeSpan.FromSeconds(5));
        Assert.Equal(TimeSpan.FromSeconds(2), recorder.Duration.Peek());
        recorder.Resume();
        ui.Platform.AdvanceTime(TimeSpan.FromSeconds(1));
        Assert.Equal(TimeSpan.FromSeconds(3), recorder.Duration.Peek());
        Assert.Equal(new AudioLevel(-12, -3), recorder.Level.Peek());

        recorder.Stop();
        Assert.Equal(RecorderState.Stopped, recorder.State.Peek());
        Assert.Equal(AudioLevel.Silence, recorder.Level.Peek());
        Assert.Equal(TimeSpan.FromSeconds(3), recorder.Duration.Peek());
        Assert.True(File.Exists(_file));
        Assert.Contains(new AudioLevel(-12, -3), levels);
        Assert.Equal(AudioLevel.Silence, levels[^1]);

        // Stopped, the meter's timer doesn't run: nothing is due.
        Assert.Null(ui.Platform.NextTimerDue);
    }

    [Fact]
    public void A_recording_the_system_ends_says_why_and_its_file_is_gone()
    {
        AudioRecorder? recorder = null;
        using var ui = new UIHarness(Window("Recorder", size: new Size(200, 120), content: () => recorder = UseAudioRecorder()), MicrophoneAllowed());
        ui.Frames();
        recorder!.Start(_file);
        Assert.Single(ui.Platform.Media!.Recorders).Fail("The microphone went away.");
        ui.Frames();
        Assert.Equal(RecorderState.Stopped, recorder.State.Peek());
        Assert.Equal("The microphone went away.", recorder.Error.Peek());
        Assert.False(File.Exists(_file));

        // Started again: no error until something fails.
        recorder.Start(_file);
        Assert.Null(recorder.Error.Peek());
        recorder.Stop();
        Assert.Null(recorder.Error.Peek());
    }

    [Fact]
    public void Without_a_microphone_it_says_so()
    {
        AudioRecorder? recorder = null;
        var options = MicrophoneAllowed();
        using var ui = new UIHarness(Window("Recorder", size: new Size(200, 120), content: () => recorder = UseAudioRecorder()),
            new HeadlessOptions { PermissionStatuses = options.PermissionStatuses, HasMicrophone = false });
        ui.Frames();
        recorder!.Start(_file);
        Assert.Equal("The system has no microphone.", recorder.Error.Peek());
        Assert.False(recorder.IsRecording);
    }

    [Fact]
    public void One_started_before_the_window_opens_records_once_it_does_and_its_recording_is_finished_as_its_block_goes()
    {
        AudioRecorder? recorder = null;
        var shown = new Signal<bool>(true);
        using var ui = new UIHarness(Window("Recorder", size: new Size(200, 120), content: () =>
            Show(() => shown.Value, () =>
            {
                recorder = UseAudioRecorder();
                recorder.Start(_file);
                Label("Recording");
            })), MicrophoneAllowed());
        ui.Frames();
        Assert.True(recorder!.IsRecording);
        var media = ui.Platform.Media!;
        Assert.Equal(RecorderState.Recording, Assert.Single(media.Recorders).State);
        ui.Platform.AdvanceTime(TimeSpan.FromSeconds(1));

        shown.Value = false;
        ui.Frames();
        Assert.Empty(media.Recorders);
        Assert.True(File.Exists(_file));
        Assert.Null(ui.Platform.NextTimerDue);
        Assert.Throws<ObjectDisposedException>(() => recorder.Start(_file));
    }

    [Fact]
    public void Its_meter_allocates_nothing_while_it_records()
    {
        AudioRecorder? recorder = null;
        using var ui = new UIHarness(Window("Recorder", size: new Size(200, 120), content: () => StackPanel(content: () =>
        {
            recorder = UseAudioRecorder();
            ProgressBar(Bind(() => Math.Clamp((recorder.Level.Value.Average + 60) / 60.0, 0, 1)));
            // The length as a label shows it many times a second: written into its text, not a new string.
            Label((TextBuilder text) => text.Append($"{recorder.Duration.Value.TotalSeconds:0.0}"));
        })), MicrophoneAllowed(), checkFrames: false);
        ui.Frames();
        recorder!.Start(_file);
        var headless = Assert.Single(ui.Platform.Media!.Recorders);
        void Tick(int i)
        {
            headless.SetLevel(new AudioLevel(-30 + (i % 20), -10));
            ui.Platform.AdvanceTime(AudioRecorder.MeterInterval);
        }
        for (var i = 0; i < 200; i++) Tick(i);
        Allocations.SkipUnlessOptimized();
        Assert.Equal(0, Allocations.Measure(() =>
        {
            for (var i = 0; i < 10; i++) Tick(i);
        }));
        recorder.Stop();
    }
}
