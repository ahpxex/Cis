using System.Runtime.ExceptionServices;
using Cis.Graphics;

namespace Cis.UI;

/// <summary>
/// Plays an <see cref="AnimatedBitmap"/> for the <see cref="Image"/> showing it: decodes each frame on the thread pool
/// while the one before it shows, and brings it up when that one's time is over.
/// </summary>
/// <remarks>
/// Used on the image's UI thread. The decoding belongs to one side at a time: the thread pool while
/// <see cref="Decoding"/>, else the UI thread. The queued work is the player itself, and the frames are the few buffers
/// of a <see cref="VideoSurface"/>, so playing allocates nothing once those exist.
/// </remarks>
internal sealed class ImagePlayer : IThreadPoolWorkItem
{
    private const int Idle = 0;
    private const int Decoding = 1;
    private const int Decoded = 2;
    private const int Failed = 3;

    private readonly Image _image;
    private readonly AnimatedBitmap _animation;
    private readonly VideoSurface _surface = new();
    private readonly Action _wake;
    // Made by the first decoding, on its thread: it allocates the canvas.
    private AnimatedBitmapReader? _reader;
    private int _state;
    // Set while the UI thread waits for a frame that is late: it is told when the frame is there.
    private int _awaited;
    // A failure of the decoder's own, thrown on the UI thread as an app's failure is.
    private ExceptionDispatchInfo? _error;
    private Cis.Threading.Dispatcher? _dispatcher;
    // When the frame shown has shown long enough, on the clock frames are timed with; null before it is drawn, and
    // while paused.
    private TimeSpan? _due;
    private int _timesPlayed;

    public ImagePlayer(Image image, AnimatedBitmap animation)
    {
        _image = image;
        _animation = animation;
        _wake = Wake;
    }

    /// <summary>The frame to show, held by the player's image; null for the animation's first, which is a bitmap.</summary>
    public VideoFrame? Frame { get; private set; }

    /// <summary>The index of the frame shown.</summary>
    public int Index { get; private set; }

    /// <summary>Whether it played as many times as the file says, or came to a frame that is damaged: it stays where it is.</summary>
    public bool HasEnded { get; private set; }

    /// <summary>Stops the clock: when the image plays on, the frame shown has its whole time again.</summary>
    public void Pause() => _due = null;

    /// <summary>
    /// The frame shown is drawn in the frame of the window that reaches the display at <paramref name="frameTime"/>: has
    /// the next one decoded, and says when it is due, or null while it is late.
    /// </summary>
    public TimeSpan? NextMoveAt(TimeSpan frameTime)
    {
        if (HasEnded) return null;
        _due ??= frameTime + _animation.GetFrameDuration(Index);
        if (Volatile.Read(ref _state) == Idle)
        {
            _dispatcher = _image.Window!.Dispatcher;
            Volatile.Write(ref _state, Decoding);
            ThreadPool.UnsafeQueueUserWorkItem(this, preferLocal: false);
        }
        return Volatile.Read(ref _awaited) == 0 ? _due : null;
    }

    /// <summary>Brings up the next frame if it is due at <paramref name="now"/>; whether there is one to draw.</summary>
    public bool MoveOn(TimeSpan now)
    {
        if (HasEnded || _due is not { } due || now < due) return false;
        if (Volatile.Read(ref _state) == Decoding)
        {
            // Late: told when it is done, unless it finished before it could know.
            Interlocked.Exchange(ref _awaited, 1);
            if (Volatile.Read(ref _state) == Decoding) return false;
        }
        Interlocked.Exchange(ref _awaited, 0);
        _error?.Throw();
        switch (Volatile.Read(ref _state))
        {
            case Failed:
                HasEnded = true;
                // Drawn again, it stops asking to move.
                return true;
            case Decoded:
                break;
            default:
                return false;
        }
        Frame = _surface.Acquire();
        Index = Index + 1 == _animation.FrameCount ? 0 : Index + 1;
        Volatile.Write(ref _state, Idle);
        var duration = _animation.GetFrameDuration(Index);
        // From when it was due, so that late frames don't slow the whole; unless so late (the image was out of view)
        // that it would hurry to catch up.
        _due = due + duration > now ? due + duration : now + duration;
        if (Index == _animation.FrameCount - 1 && ++_timesPlayed == _animation.PlayCount) HasEnded = true;
        return true;
    }

    /// <summary>On the thread pool: decodes the next frame and writes it into the surface.</summary>
    void IThreadPoolWorkItem.Execute()
    {
        var state = Failed;
        try
        {
            if (_reader is null)
            {
                _reader = _animation.CreateReader();
                // The first is shown already, as the animation's bitmap; the second is drawn over it.
                _reader.MoveNext();
            }
            _reader.MoveNext();
            _reader.WriteTo(_surface);
            state = Decoded;
        }
        catch (InvalidDataException)
        {
            // The frame is damaged: the image stays at the one before.
        }
        catch (Exception exception)
        {
            _error = ExceptionDispatchInfo.Capture(exception);
        }
        Interlocked.Exchange(ref _state, state);
        if (Interlocked.Exchange(ref _awaited, 0) == 1) _dispatcher!.Post(_wake);
    }

    // The late frame is there: a frame of the window brings it up, if the image is still drawn.
    private void Wake() => _image.Window?.RequestFrameAt(TimeSpan.Zero);
}
