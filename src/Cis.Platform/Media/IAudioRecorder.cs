namespace Cis.Platform;

/// <summary>Where an <see cref="IAudioRecorder"/> is with a recording.</summary>
public enum RecorderState
{
    /// <summary>Not recording: before the first, or after one stopped (or failed).</summary>
    Stopped,

    /// <summary>Recording the microphone into the file.</summary>
    Recording,

    /// <summary>Paused: the file is kept open, and resuming adds to it.</summary>
    Paused,
}

/// <summary>A sound level of the recording, in decibels relative to full scale: 0 is the loudest, -160 silence.</summary>
/// <param name="Average">The average power over the last moment (about a tenth of a second).</param>
/// <param name="Peak">The highest power over the same moment.</param>
public readonly record struct AudioLevel(float Average, float Peak)
{
    /// <summary>What a recorder reads when it doesn't record.</summary>
    public static AudioLevel Silence { get; } = new(-160, -160);
}

/// <summary>
/// Records the microphone into a file, as AAC in an MPEG-4 audio file (<c>.m4a</c>) (<see cref="IMedia.CreateAudioRecorder"/>):
/// on macOS an <c>AVAudioRecorder</c>, on Windows Media Foundation's <c>IMFSinkWriter</c> fed by the audio capture source,
/// on Linux GStreamer's <c>autoaudiosrc</c> through an AAC encoder into <c>mp4mux</c>. Called on the UI thread.
/// </summary>
/// <remarks>
/// Recording needs the user's permission for the microphone (<see cref="PermissionKind.Microphone"/>), which the recorder
/// never asks for. The file is complete once <see cref="Stop"/> returns; one that failed midway is removed.
/// </remarks>
public interface IAudioRecorder : IDisposable
{
    /// <summary>
    /// Starts recording into <paramref name="path"/> (an <c>.m4a</c> file, replaced if it exists) from the system's default
    /// microphone, at 44.1 kHz in mono.
    /// </summary>
    /// <exception cref="UnauthorizedAccessException">The user hasn't allowed the app the microphone.</exception>
    /// <exception cref="InvalidOperationException">It is recording already, or the system can't record (no microphone).</exception>
    void Start(string path);

    /// <summary>Pauses the recording; <see cref="Resume"/> goes on into the same file. Does nothing unless recording.</summary>
    void Pause();

    /// <summary>Goes on recording after <see cref="Pause"/>. Does nothing unless paused.</summary>
    void Resume();

    /// <summary>Ends the recording, finishing the file. Does nothing when stopped.</summary>
    void Stop();

    /// <summary>The state; <see cref="Changed"/> tells when it changes on its own.</summary>
    RecorderState State { get; }

    /// <summary>The file recorded into now, or last; null before the first recording.</summary>
    string? Path { get; }

    /// <summary>How much is recorded, pauses left out.</summary>
    TimeSpan Duration { get; }

    /// <summary>The sound level now, for a meter; <see cref="AudioLevel.Silence"/> unless recording.</summary>
    AudioLevel Level { get; }

    /// <summary>Why the last recording failed (the microphone went away, the disk is full), as the system says; else null.</summary>
    string? Error { get; }

    /// <summary>The recording stopped on its own, failing (see <see cref="Error"/>). Raised on the UI thread.</summary>
    event Action? Changed;
}
