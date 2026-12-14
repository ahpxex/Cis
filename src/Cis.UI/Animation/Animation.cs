using System.Numerics;
using Cis.Platform;
using Cis.Reactive;

namespace Cis.UI;

/// <summary>
/// A value that moves to each target it is given, frame by frame with its window's display: set <see cref="Target"/>
/// and <see cref="Value"/> goes there, over a <see cref="Duration"/> along the <see cref="Easing"/> curve, or as a
/// <see cref="UI.Spring"/> would carry it. What binds the value (an opacity, a color, a width) moves with it. The
/// <c>Animate</c> control function makes one that follows a target worked out from signals, which is how an app
/// animates; this class is what it is made of, for code that holds an animation itself (a control sliding its parts).
/// </summary>
/// <remarks>
/// <para>
/// A new target starts a transition from the value shown, part way through an earlier one or not. A timed one takes
/// the whole <see cref="Duration"/> again (CSS transitions do the same); a spring keeps the speed it had, so a value
/// sent elsewhere mid-flight turns rather than stops. Time is the frames' target time: a transition starts on the
/// first frame after the target changes, as if the change had been one refresh interval before it, so that frame
/// already shows it moving; a window that shows no frames (hidden, minimized) holds it where it is, and the next frame
/// catches up. A timed transition shows the target exactly on the frame nearest its end (within half a refresh
/// interval); a spring, on the frame it has come to rest.
/// </para>
/// <para>
/// It runs at the start of its window's frames (with <see cref="Window.Rendering"/>) and asks for them only while it
/// moves: at rest it costs nothing. Unlike what animates for as long as it runs (a <see cref="Clock"/>), it ends by
/// itself, so waiting for the window to settle (automation's <c>settle</c>) waits for it to arrive; while it moves,
/// <see cref="Window.DescribeFrameRequests"/> names it. Moving, it allocates nothing per frame. Dispose
/// it when what it animates goes, or it moves on until it arrives (<c>Animate</c> disposes its animation with the block
/// it was built in).
/// </para>
/// <para>
/// One that moves something across the window (<see cref="IsMotion"/>) goes straight to each target while the user
/// asks for less motion (<see cref="Window.ReducesMotion"/>), and one under way when they start to asks it arrives on
/// the next frame.
/// </para>
/// <para>Its members are for the UI thread, as the window's are.</para>
/// </remarks>
public sealed class Animation<T> : IAnimation, IDisposable
{
    private readonly Window _window;
    // A timed animation's; null for a spring.
    private readonly Func<T, T, float, T>? _interpolate;
    // A spring's; null for a timed animation.
    private readonly Func<T, Vector4>? _toVector;
    private readonly Func<Vector4, T>? _fromVector;
    private readonly Signal<T> _value;
    private readonly Action<FrameTiming> _onRendering;
    private TimeSpan _duration;
    private Easing _easing;
    // A spring's; null for a timed animation.
    private Spring? _spring;
    private T _from;
    private T _target;
    // When the transition under way started (on the frames' clock), or null until its first frame.
    private TimeSpan? _start;
    private bool _isMoving;
    private bool _isDisposed;
    // A spring's target, and where it stood from it and how fast it went (per second) as the transition started; then,
    // after each frame, where it stands and how fast it goes, which a new target starts from.
    private Vector4 _targetVector;
    private Vector4 _startOffset;
    private Vector4 _startVelocity;
    private Vector4 _offset;
    private Vector4 _velocity;

    /// <summary>A timed animation: each transition takes <paramref name="duration"/> along <paramref name="easing"/>.</summary>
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
        : this(window, initial, description)
    {
        ArgumentNullException.ThrowIfNull(interpolate);
        CheckDuration(duration);
        _interpolate = interpolate;
        _duration = duration;
        _easing = easing;
    }

    /// <summary>A spring: each transition moves as <paramref name="spring"/> carries it, keeping its speed when the target changes.</summary>
    /// <param name="window">The window whose frames move it.</param>
    /// <param name="initial">The value it starts at, and its first target.</param>
    /// <param name="spring">How it moves.</param>
    /// <param name="toVector">
    /// The value as up to four numbers that move apart from each other (<see cref="AnimationVector"/> has them for numbers
    /// and colors). Pass a static lambda, so a frame allocates nothing.
    /// </param>
    /// <param name="fromVector">The value those numbers stand for; it may be given numbers past the targets', as a spring that bounces overshoots.</param>
    /// <param name="description">What it animates, in words, for <see cref="Window.DescribeFrameRequests"/> while it moves.</param>
    public Animation(Window window, T initial, Spring spring, Func<T, Vector4> toVector, Func<Vector4, T> fromVector, string? description = null)
        : this(window, initial, description)
    {
        ArgumentNullException.ThrowIfNull(toVector);
        ArgumentNullException.ThrowIfNull(fromVector);
        _spring = spring;
        _toVector = toVector;
        _fromVector = fromVector;
        _targetVector = toVector(initial);
    }

    private Animation(Window window, T initial, string? description)
    {
        ArgumentNullException.ThrowIfNull(window);
        _window = window;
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
    /// already has changes nothing. The value is the target at once with a zero <see cref="Duration"/>, and for motion
    /// while the user asks for less (<see cref="IsMotion"/>).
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
            if (GoesStraight || EqualityComparer<T>.Default.Equals(value, shown))
            {
                Stop();
                Show(value);
                return;
            }
            _from = shown;
            _start = null;
            if (_toVector is { } toVector)
            {
                // From where it stands, at the speed it goes: still, unless a transition is under way.
                var target = toVector(value);
                _startOffset = _isMoving ? _offset + _targetVector - target : toVector(shown) - target;
                _startVelocity = _isMoving ? _velocity : Vector4.Zero;
                _targetVector = target;
                _offset = _startOffset;
                _velocity = _startVelocity;
            }
            if (!_isMoving)
            {
                _isMoving = true;
                _window.AddTransition(_onRendering);
            }
            _window.RequestFrame();
        }
    }

    /// <summary>How long a timed transition takes; a change applies from the next target set.</summary>
    /// <exception cref="ArgumentOutOfRangeException">It is negative.</exception>
    /// <exception cref="InvalidOperationException">Set on a spring, whose <see cref="Spring"/> says how long it takes.</exception>
    public TimeSpan Duration
    {
        get => _spring?.Duration ?? _duration;
        set
        {
            CheckTimed();
            CheckDuration(value);
            _duration = value;
        }
    }

    /// <summary>How a timed transition moves over its duration; a change applies from the next frame.</summary>
    /// <exception cref="InvalidOperationException">Set on a spring.</exception>
    public Easing Easing
    {
        get => _easing;
        set
        {
            CheckTimed();
            _easing = value;
        }
    }

    /// <summary>How a spring moves, null for a timed animation; a change applies from the next frame.</summary>
    /// <exception cref="InvalidOperationException">Set on a timed animation, which has no numbers for a spring to move.</exception>
    public Spring? Spring
    {
        get => _spring;
        set
        {
            if (_spring is null) throw new InvalidOperationException("Only an animation made as a spring moves as one.");
            _spring = value ?? throw new ArgumentNullException(nameof(value), "A spring moves as some spring.");
        }
    }

    /// <summary>
    /// Whether it moves something across the window (a position, an offset, a length that pushes what is around it),
    /// as opposed to fading or changing a color: motion goes straight to each target while the user asks for less
    /// (<see cref="Window.ReducesMotion"/>). False unless set.
    /// </summary>
    public bool IsMotion { get; set; }

    /// <summary>Whether a transition is under way: the value isn't at the target yet.</summary>
    public bool IsMoving => _isMoving;

    /// <summary>What it animates, in words.</summary>
    public string Description { get; }

    /// <summary>
    /// Raised each time the value changes (each frame of a transition, and a jump), with the new value: for code that
    /// lays out or draws by it where reading <see cref="Value"/> isn't tracked (an arrangement).
    /// </summary>
    public event Action<T>? ValueChanged;

    /// <summary>
    /// Raised on the frame a transition reaches its target, after the value is there; not when the value is put there
    /// at once (<see cref="Finish"/>, <see cref="JumpTo"/>, a target taken straight away).
    /// </summary>
    public event Action? Arrived;

    /// <summary>Puts the value at the target at once, ending the transition under way.</summary>
    public void Finish() => JumpTo(_target);

    /// <summary>
    /// Puts the value at <paramref name="value"/> at once and makes it the target, ending the transition under way: for
    /// a value the user moves directly (a finger dragging what an animation slides), from where a later target goes on.
    /// </summary>
    /// <exception cref="ObjectDisposedException">It has been disposed.</exception>
    public void JumpTo(T value)
    {
        ObjectDisposedException.ThrowIf(_isDisposed, this);
        Stop();
        _target = value;
        if (_toVector is { } toVector) _targetVector = toVector(value);
        Show(value);
    }

    /// <summary>Stops it where it is, for good: it asks for no more frames and takes no more targets.</summary>
    public void Dispose()
    {
        if (_isDisposed) return;
        _isDisposed = true;
        Stop();
    }

    private bool GoesStraight => (_toVector is null && _duration <= TimeSpan.Zero) || (IsMotion && _window.ReducesMotionNow);

    private void OnRendering(FrameTiming timing)
    {
        if (!_isMoving) return;
        if (IsMotion && _window.ReducesMotionNow)
        {
            Arrive();
            return;
        }
        if (_start is not { } start)
        {
            // As if the target had changed a refresh interval ago: this frame already shows the move.
            start = timing.TargetTime - timing.RefreshInterval;
            _start = start;
        }
        var elapsed = timing.TargetTime - start;
        if (_toVector is null)
        {
            // The frame nearest the end shows the end: one less than half a refresh interval short of it would only lead
            // to another frame for the rest (six frames of a 60 Hz display are a few ticks short of a tenth of a second).
            if (elapsed >= _duration - (timing.RefreshInterval / 2))
            {
                Arrive();
                return;
            }
            Show(_interpolate!(_from, _target, _easing.Apply((float)(elapsed.TotalSeconds / _duration.TotalSeconds))));
        }
        else
        {
            var seconds = (float)elapsed.TotalSeconds;
            var motion = _spring!.At(seconds);
            _offset = (motion.Displaced * _startOffset) + (motion.Pushed * _startVelocity);
            _velocity = (motion.DisplacedSpeed * _startOffset) + (motion.PushedSpeed * _startVelocity);
            if (_spring.IsAtRest(_offset, _velocity, _startOffset, _startVelocity, seconds))
            {
                Arrive();
                return;
            }
            Show(_fromVector!(_targetVector + _offset));
        }
        _window.RequestFrame();
    }

    private void Arrive()
    {
        Stop();
        Show(_target);
        Arrived?.Invoke();
    }

    private void Show(T value)
    {
        if (EqualityComparer<T>.Default.Equals(value, _value.Peek())) return;
        _value.Value = value;
        ValueChanged?.Invoke(value);
    }

    private void Stop()
    {
        _offset = Vector4.Zero;
        _velocity = Vector4.Zero;
        if (!_isMoving) return;
        _isMoving = false;
        _start = null;
        _window.RemoveTransition(_onRendering);
    }

    private void CheckTimed()
    {
        if (_toVector is not null) throw new InvalidOperationException("A spring's Spring says how it moves.");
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

/// <summary>
/// Values as the numbers a spring moves (<see cref="Animation{T}(Window, T, Spring, Func{T, Vector4}, Func{Vector4, T}, string?)"/>):
/// each number moves on its own, so the value goes where a straight line between the numbers goes.
/// </summary>
public static class AnimationVector
{
    /// <summary>A number, as the first of the four.</summary>
    public static Vector4 FromNumber(float value) => new(value, 0, 0, 0);

    /// <summary>The number <see cref="FromNumber"/> made.</summary>
    public static float ToNumber(Vector4 vector) => vector.X;

    /// <summary>
    /// A color with its channels premultiplied by alpha, as <see cref="Interpolate.Color"/> mixes colors: one coming from
    /// transparent keeps its own hue.
    /// </summary>
    public static Vector4 FromColor(Color color) => new(color.R * color.A, color.G * color.A, color.B * color.A, color.A);

    /// <summary>The color <see cref="FromColor"/> made, within range: a spring that bounces takes the numbers past it.</summary>
    public static Color ToColor(Vector4 vector)
    {
        var alpha = Math.Clamp(vector.W, 0, 1);
        if (alpha <= 0) return new Color(0, 0, 0, 0);
        return new Color(Math.Clamp(vector.X / alpha, 0, 1), Math.Clamp(vector.Y / alpha, 0, 1), Math.Clamp(vector.Z / alpha, 0, 1), alpha);
    }
}
