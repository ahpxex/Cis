using Cis.Platform;
using Cis.Reactive;

namespace Cis.UI;

/// <summary>
/// A value that moves to each target it is given over a duration, frame by frame with its window's display: set
/// <see cref="Target"/> and <see cref="Value"/> goes there along the <see cref="Easing"/> curve. What binds the value
/// (an opacity, a color, a width) moves with it. The <c>Animate</c> control function makes one that follows a target
/// worked out from signals, which is how an app animates; this class is what it is made of, for code that holds an
/// animation itself.
/// </summary>
/// <remarks>
/// <para>
/// A new target starts a transition from the value shown, part way through an earlier one or not, taking the whole
/// <see cref="Duration"/> (CSS transitions do the same). Time is the frames' target time: a transition starts on the
/// first frame after the target changes, as if the change had been one refresh interval before it, so that frame
/// already shows it moving; a window that shows no frames (hidden, minimized) holds it where it is, and the next frame
/// catches up. The frame nearest the end of a transition (within half a refresh interval) shows the target exactly.
/// </para>
/// <para>
/// It runs at the start of its window's frames (with <see cref="Window.Rendering"/>) and asks for them only while it
/// moves: at rest it costs nothing. Unlike what animates for as long as it runs (a <see cref="Clock"/>), it ends by
/// itself, so waiting for the window to settle (automation's <c>settle</c>) waits for it to arrive; while it moves,
/// <see cref="Window.DescribeFrameRequests"/> names it. Moving, it allocates nothing per frame. Dispose
/// it when what it animates goes, or it moves on until it arrives (<c>Animate</c> disposes its animation with the block
/// it was built in).
/// </para>
/// <para>Its members are for the UI thread, as the window's are.</para>
/// </remarks>
public sealed class Animation<T> : IAnimation, IDisposable
{
    private readonly Window _window;
    private readonly Func<T, T, float, T> _interpolate;
    private readonly Signal<T> _value;
    private readonly Action<FrameTiming> _onRendering;
    private TimeSpan _duration;
    private T _from;
    private T _target;
    // When the transition under way started (on the frames' clock), or null until its first frame.
    private TimeSpan? _start;
    private bool _isMoving;
    private bool _isDisposed;

    /// <param name="window">The window whose frames move it.</param>
    /// <param name="initial">The value it starts at, and its first target.</param>
    /// <param name="duration">How long a transition takes; zero to jump to each target.</param>
    /// <param name="easing">How a transition moves over its duration.</param>
    /// <param name="interpolate">
    /// The value a fraction of the way from one value to another (the fraction may go past 0 or 1 with an easing that
    /// overshoots). Pass a static lambda, so a frame allocates nothing.
    /// </param>
    /// <param name="description">What it animates, in words, for <see cref="Window.DescribeFrameRequests"/> while it moves.</param>
    public Animation(Window window, T initial, TimeSpan duration, Easing easing, Func<T, T, float, T> interpolate, string? description = null)
    {
        ArgumentNullException.ThrowIfNull(window);
        ArgumentNullException.ThrowIfNull(interpolate);
        CheckDuration(duration);
        _window = window;
        _interpolate = interpolate;
        _duration = duration;
        Easing = easing;
        _value = new Signal<T>(initial);
        _from = initial;
        _target = initial;
        Description = description ?? typeof(T).Name;
        _onRendering = OnRendering;
    }

    /// <summary>The value now, which moves toward <see cref="Target"/>.</summary>
    public IReadOnlySignal<T> Value => _value;

    /// <summary>
    /// Where the value goes. Setting another starts a transition there from the value shown; setting the target it
    /// already has changes nothing, and with a zero <see cref="Duration"/> the value is the target at once.
    /// </summary>
    /// <exception cref="ObjectDisposedException">It has been disposed.</exception>
    public T Target
    {
        get => _target;
        set
        {
            ObjectDisposedException.ThrowIf(_isDisposed, this);
            if (EqualityComparer<T>.Default.Equals(value, _target)) return;
            _target = value;
            var shown = _value.Peek();
            if (_duration <= TimeSpan.Zero || EqualityComparer<T>.Default.Equals(value, shown))
            {
                Stop();
                _value.Value = value;
                return;
            }
            _from = shown;
            _start = null;
            if (!_isMoving)
            {
                _isMoving = true;
                _window.AddTransition(_onRendering);
            }
            _window.RequestFrame();
        }
    }

    /// <summary>How long a transition takes; a change applies from the next target set.</summary>
    /// <exception cref="ArgumentOutOfRangeException">It is negative.</exception>
    public TimeSpan Duration
    {
        get => _duration;
        set
        {
            CheckDuration(value);
            _duration = value;
        }
    }

    /// <summary>How a transition moves over its duration; a change applies from the next frame.</summary>
    public Easing Easing { get; set; }

    /// <summary>Whether a transition is under way: the value isn't at the target yet.</summary>
    public bool IsMoving => _isMoving;

    /// <summary>What it animates, in words.</summary>
    public string Description { get; }

    /// <summary>Puts the value at the target at once, ending the transition under way.</summary>
    public void Finish()
    {
        Stop();
        _value.Value = _target;
    }

    /// <summary>Stops it where it is, for good: it asks for no more frames and takes no more targets.</summary>
    public void Dispose()
    {
        if (_isDisposed) return;
        _isDisposed = true;
        Stop();
    }

    private void OnRendering(FrameTiming timing)
    {
        if (!_isMoving) return;
        if (_start is not { } start)
        {
            // As if the target had changed a refresh interval ago: this frame already shows the move.
            start = timing.TargetTime - timing.RefreshInterval;
            _start = start;
        }
        var elapsed = timing.TargetTime - start;
        // The frame nearest the end shows the end: one less than half a refresh interval short of it would only lead to
        // another frame for the rest (six frames of a 60 Hz display are a few ticks short of a tenth of a second).
        if (elapsed >= _duration - (timing.RefreshInterval / 2))
        {
            Stop();
            _value.Value = _target;
            return;
        }
        _value.Value = _interpolate(_from, _target, Easing.Apply((float)(elapsed.TotalSeconds / _duration.TotalSeconds)));
        _window.RequestFrame();
    }

    private void Stop()
    {
        if (!_isMoving) return;
        _isMoving = false;
        _start = null;
        _window.RemoveTransition(_onRendering);
    }

    private static void CheckDuration(TimeSpan duration)
    {
        if (duration < TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(duration), duration, "A duration is zero or more.");
    }

    public override string ToString() => $"Animation of {Description}";
}

/// <summary>An animation of any type, as a window's diagnostics name the frame handlers it has.</summary>
internal interface IAnimation
{
    string Description { get; }
}

/// <summary>How the animations the control functions make interpolate their values.</summary>
public static class Interpolate
{
    /// <summary>The number <paramref name="fraction"/> of the way from <paramref name="from"/> to <paramref name="to"/>.</summary>
    public static float Number(float from, float to, float fraction) => from + ((to - from) * fraction);

    /// <summary>
    /// The color <paramref name="fraction"/> of the way from <paramref name="from"/> to <paramref name="to"/>, mixed in
    /// sRGB with premultiplied alpha, as CSS transitions mix colors: a color fading from transparent keeps its own hue
    /// rather than passing through the transparent color's (transparent black would darken it on the way).
    /// </summary>
    public static Color Color(Color from, Color to, float fraction)
    {
        var alpha = Number(from.A, to.A, fraction);
        if (alpha <= 0) return new Color(0, 0, 0, 0);
        var r = Number(from.R * from.A, to.R * to.A, fraction) / alpha;
        var g = Number(from.G * from.A, to.G * to.A, fraction) / alpha;
        var b = Number(from.B * from.A, to.B * to.A, fraction) / alpha;
        // An easing that overshoots can take a channel out of range.
        return new Color(Math.Clamp(r, 0, 1), Math.Clamp(g, 0, 1), Math.Clamp(b, 0, 1), Math.Clamp(alpha, 0, 1));
    }
}
