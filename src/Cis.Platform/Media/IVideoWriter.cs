namespace Cis.Platform;

/// <summary>What a video file is written with (<see cref="IMedia.CreateVideoWriter"/>).</summary>
public sealed record VideoWriterOptions
{
    /// <summary>
    /// The pictures' size in pixels. H.264 takes even sizes: an odd one is written a pixel smaller that way, the last column
    /// or row left out (<see cref="IVideoWriter.Width"/>).
    /// </summary>
    public required int Width { get; init; }

    /// <inheritdoc cref="Width"/>
    public required int Height { get; init; }

    /// <summary>About how many pictures a second come, for the encoder to plan with; each is written at its own time.</summary>
    public double FramesPerSecond { get; init; } = 30;

    /// <summary>The bits a second to aim for; null for a rate that suits the size (0.1 bits for each pixel shown).</summary>
    public int? BitRate { get; init; }

    /// <summary>The format of the sound written with the pictures (as AAC); null for a file without sound.</summary>
    public AudioFormat? Audio { get; init; }

    /// <summary>The bits a second aimed for: <see cref="BitRate"/>, or what suits the size.</summary>
    public int EffectiveBitRate => BitRate ?? (int)Math.Clamp(Width * (double)Height * FramesPerSecond * 0.1, 200_000, 60_000_000);

    /// <summary>Checks the values.</summary>
    /// <exception cref="ArgumentException">A size is outside 16 to 8192, or a rate isn't positive (or above 240 pictures a second).</exception>
    public void Validate()
    {
        if (Width is < 16 or > 8192 || Height is < 16 or > 8192) throw new ArgumentException($"A video's pictures are 16 to 8192 pixels each way, not {Width} × {Height}.");
        if (!(FramesPerSecond is > 0 and <= 240)) throw new ArgumentException("A video has more than 0 and at most 240 pictures a second.");
        if (BitRate is <= 0) throw new ArgumentException("A bit rate is positive.");
        if (Audio is { SampleRate: not (44100 or 48000) }) throw new ArgumentException("A video's sound is at 44100 or 48000 Hz, which every AAC encoder takes.");
    }
}

/// <summary>
/// Writes pictures, and sound with them, into an MPEG-4 file as they come, H.264 and AAC
/// (<see cref="IMedia.CreateVideoWriter"/>): on macOS an <c>AVAssetWriter</c>, on Windows Media Foundation's
/// <c>IMFSinkWriter</c>, on Linux a GStreamer pipeline into <c>mp4mux</c>, each with the system's encoders.
/// </summary>
/// <remarks>
/// <para>
/// Pictures and sound are written from any thread, each kind from one at a time and with times that go up; both count from
/// the same start, zero. The encoder works on its own; one that can't keep up has pictures left out
/// (<see cref="FramesDropped"/>) rather than the writer wait.
/// </para>
/// <para>
/// The file is complete once <see cref="FinishAsync"/> completed. Disposed before that, or failed, it is removed.
/// </para>
/// </remarks>
public interface IVideoWriter : IDisposable
{
    /// <summary>The file.</summary>
    string Path { get; }

    /// <summary>The video's size, even each way.</summary>
    int Width { get; }

    /// <inheritdoc cref="Width"/>
    int Height { get; }

    /// <summary>
    /// Writes a picture shown from <paramref name="time"/> until the next: opaque BGRA rows, <paramref name="stride"/> bytes
    /// apart, of the size the options gave. The pixels are copied. Does nothing once it failed or finishes.
    /// </summary>
    /// <returns>Whether it was taken: false when left out, as the encoder is behind, or its time isn't after the last one's.</returns>
    bool WritePicture(ReadOnlySpan<byte> bgra, int stride, TimeSpan time);

    /// <summary>
    /// Writes the sound that follows the sound written before, whole frames of the options' format; the first starts at zero.
    /// Does nothing once it failed or finishes.
    /// </summary>
    /// <exception cref="InvalidOperationException">The file has no sound (<see cref="VideoWriterOptions.Audio"/>).</exception>
    void WriteSound(ReadOnlySpan<float> samples);

    /// <summary>The pictures written.</summary>
    long FramesWritten { get; }

    /// <summary>The pictures left out, as the encoder was behind.</summary>
    long FramesDropped { get; }

    /// <summary>
    /// Ends the file, the last picture shown until <paramref name="end"/>, and completes once it is whole, on any thread.
    /// </summary>
    /// <returns>Fails with an <see cref="IOException"/> saying why when it couldn't be written; the file is removed then.</returns>
    Task FinishAsync(TimeSpan end);
}
