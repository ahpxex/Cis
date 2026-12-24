namespace Cis.UI;

// Media beyond the players and cameras of a window: what plays as the system shows it, speech, gamepads, sound streams.
public partial class Application
{
    /// <summary>How long the app's end waits for videos still being finished, whose files would be lost otherwise.</summary>
    private static readonly TimeSpan s_longestFinish = TimeSpan.FromSeconds(5);

    private readonly List<Task> _finishingVideos = [];
    private NowPlayingCenter? _nowPlaying;
    private SpeechCenter? _speech;
    private GamepadCenter? _gamepads;
    private AudioCenter? _audio;

    /// <summary>What the app plays as the system shows it outside the app's windows, and the keyboard's media keys.</summary>
    public NowPlayingCenter NowPlaying => _nowPlaying ??= new NowPlayingCenter(this);

    /// <summary>The voices the system reads text aloud with (a <see cref="Speaker"/> reads with them).</summary>
    public SpeechCenter Speech => _speech ??= new SpeechCenter(this);

    /// <summary>The gamepads connected.</summary>
    public GamepadCenter Gamepads => _gamepads ??= new GamepadCenter(this);

    /// <summary>What sound can play on, sound the app makes itself, and the microphone as samples.</summary>
    public AudioCenter Audio => _audio ??= new AudioCenter(this);

    /// <summary>A video is being finished: should the app end meanwhile, it waits for the file. Any that is done is forgotten.</summary>
    internal void FinishingVideo(Task finishing)
    {
        _ = _finishingVideos.RemoveAll(static task => task.IsCompleted);
        _finishingVideos.Add(finishing);
    }

    // The app exits: what it showed as playing goes, and videos are finished. Their tasks need no UI thread.
    private void EndMedia()
    {
        _nowPlaying?.End();
        try
        {
            _ = Task.WaitAll([.. _finishingVideos], s_longestFinish);
        }
        catch (AggregateException)
        {
            // A video that couldn't be finished: its recorder said why, or its window is gone.
        }
        _finishingVideos.Clear();
    }
}
