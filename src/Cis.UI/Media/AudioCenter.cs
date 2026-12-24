using Cis.Platform;
using Cis.Reactive;

namespace Cis.UI;

/// <summary>
/// Sound beyond what a <see cref="MediaPlayer"/> plays (<see cref="Application.Audio"/>): the devices it can play on, sound the
/// app makes sample by sample, and the microphone as samples. Used on the UI thread.
/// </summary>
public sealed class AudioCenter
{
    private readonly Application _app;
    private readonly Signal<int> _reads = new(0);
    private bool _listening;

    internal AudioCenter(Application app) => _app = app;

    /// <summary>
    /// What sound can play on, the default first, for the user to choose from (<see cref="MediaPlayer.AudioOutput"/>); none
    /// before launch. Tracked: what reads it follows headphones plugged in.
    /// </summary>
    public IReadOnlyList<AudioOutputDevice> Outputs
    {
        get
        {
            _ = _reads.Value;
            if (_app.LaunchedPlatform?.Media is not { } media) return [];
            if (!_listening)
            {
                _listening = true;
                media.AudioOutputsChanged += () => _reads.Value++;
            }
            return media.AudioOutputs;
        }
    }

    /// <summary>Opens a stream of sound the app makes, stopped (<see cref="IAudioOutput.Start"/>). Dispose it when done.</summary>
    /// <inheritdoc cref="IMedia.OpenAudioOutput"/>
    public IAudioOutput Open(AudioFormat format, AudioFill fill, AudioOutputDevice? device = null) =>
        Media().OpenAudioOutput(format, fill, device);

    /// <summary>Listens to the microphone until disposed, giving <paramref name="heard"/> its samples as they come. Asks nothing: the app asks first (<see cref="PermissionCenter.RequestAsync"/>).</summary>
    /// <inheritdoc cref="IMedia.OpenMicrophone"/>
    public IAudioInput OpenMicrophone(AudioFormat format, AudioHeard heard) => Media().OpenMicrophone(format, heard);

    private IMedia Media() => _app.Platform.Media ?? throw new InvalidOperationException("This platform has no sound.");
}
