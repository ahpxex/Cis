using System.Numerics;

namespace Cis.Platform;

/// <summary>
/// How fast fingers were scrolling as they lifted, from the motion of the gesture's last moments: the speed its
/// momentum (<see cref="KineticScroll"/>) starts at. For scrolling whose inertia is made here rather than by the system:
/// a touchpad's on Wayland, whose compositors pass the scroll on as the fingers move and say when they lift
/// (<c>axis_stop</c>), leaving the inertia to the client as GTK and Qt make it; and a finger dragged on a touch screen,
/// which the UI turns into scrolling itself.
/// </summary>
/// <remarks>
/// The speed is the motion of the last <see cref="Window"/> over the time it took (the first sample's motion is before that time, so it isn't counted);
/// fingers that rested longer than <see cref="RestTime"/> before lifting, or that moved slower than
/// <see cref="MinimumSpeed"/>, start none, and a flick faster than <see cref="MaximumSpeed"/> starts at that. The
/// samples are kept in a ring of fixed size, so tracking allocates nothing.
/// </remarks>
public sealed class ScrollVelocity
{
    /// <summary>How far back from the last motion the speed is measured.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromMilliseconds(100);

    /// <summary>Fingers still for longer than this before lifting stopped the scroll: no momentum follows.</summary>
    public static readonly TimeSpan RestTime = TimeSpan.FromMilliseconds(50);

    /// <summary>Slower than this (logical units a second), the scroll was placed rather than thrown: no momentum follows.</summary>
    public const float MinimumSpeed = 150;

    /// <summary>The fastest momentum starts (logical units a second).</summary>
    public const float MaximumSpeed = 8000;

    private const int Capacity = 32;

    private readonly TimeSpan[] _times = new TimeSpan[Capacity];
    private readonly Vector2[] _deltas = new Vector2[Capacity];
    private int _count;
    private int _next;

    /// <summary>Forgets the motion: a new gesture begins.</summary>
    public void Reset() => _count = _next = 0;

    /// <summary>The fingers moved by <paramref name="delta"/> at <paramref name="time"/>.</summary>
    public void Add(TimeSpan time, Vector2 delta)
    {
        _times[_next] = time;
        _deltas[_next] = delta;
        _next = (_next + 1) % Capacity;
        _count = Math.Min(_count + 1, Capacity);
    }

    /// <summary>
    /// The fingers lifted at <paramref name="time"/>: the speed the momentum starts at (logical units a second), or
    /// zero for none (see the remarks). The motion is forgotten.
    /// </summary>
    public Vector2 Release(TimeSpan time)
    {
        var count = _count;
        var last = (_next - 1 + Capacity) % Capacity;
        Reset();
        return count < 2 ? Vector2.Zero : Speed(last, count, time);
    }

    private Vector2 Speed(int last, int count, TimeSpan release)
    {
        var lastTime = _times[last];
        if (release - lastTime > RestTime) return Vector2.Zero;
        var moved = Vector2.Zero;
        var oldest = last;
        for (var i = 0; i < count; i++)
        {
            var index = (last - i + Capacity) % Capacity;
            if (lastTime - _times[index] > Window) break;
            moved += _deltas[index];
            oldest = index;
        }
        // The oldest sample in the window marks where the time starts; its own motion came before it.
        moved -= _deltas[oldest];
        var span = (float)(lastTime - _times[oldest]).TotalSeconds;
        if (span <= 0) return Vector2.Zero;
        var velocity = moved / span;
        var speed = velocity.Length();
        if (!float.IsFinite(speed) || speed < MinimumSpeed) return Vector2.Zero;
        return speed > MaximumSpeed ? velocity * (MaximumSpeed / speed) : velocity;
    }
}

/// <summary>
/// The momentum of a scroll after the fingers lift (a touchpad's on Wayland, a touch screen's): from the speed they
/// lifted at (<see cref="ScrollVelocity"/>), slowing exponentially with GTK's friction, which GTK gives touchpads and
/// touch screens alike, so a list thrown in a Cis app coasts as far as one thrown in a GTK app.
/// </summary>
/// <remarks>
/// The speed at time <c>t</c> after the start is <c>v₀·e^(−t/τ)</c> and the distance covered
/// <c>v₀·τ·(1 − e^(−t/τ))</c>, with <c>τ</c> = <see cref="TimeConstant"/>; a step gives the distance covered since the
/// last, so the motion depends only on time, not on how often it is stepped. It ends once the speed falls below
/// <see cref="StopSpeed"/>.
/// </remarks>
public sealed class KineticScroll
{
    /// <summary>The time the speed takes to fall to 1/e of what it was: GTK's kinetic scrolling's friction of 4 a second.</summary>
    public const double TimeConstant = 0.25;

    /// <summary>Slower than this (logical units a second) the momentum ends.</summary>
    public const float StopSpeed = 20;

    private Vector2 _velocity;
    private TimeSpan _start;
    private Vector2 _covered;

    /// <summary>Whether it is moving.</summary>
    public bool IsActive { get; private set; }

    /// <summary>Starts moving at <paramref name="velocity"/> (logical units a second) from <paramref name="now"/>.</summary>
    public void Start(Vector2 velocity, TimeSpan now)
    {
        _velocity = velocity;
        _start = now;
        _covered = Vector2.Zero;
        IsActive = velocity.Length() >= StopSpeed;
    }

    /// <summary>
    /// How far it moved from the last step to <paramref name="now"/>; <paramref name="ended"/> once it has slowed
    /// enough to stop, after which it is no longer active.
    /// </summary>
    public Vector2 Step(TimeSpan now, out bool ended)
    {
        if (!IsActive)
        {
            ended = true;
            return Vector2.Zero;
        }
        var elapsed = Math.Max(0, (now - _start).TotalSeconds);
        var remaining = Math.Exp(-elapsed / TimeConstant);
        var covered = _velocity * (float)(TimeConstant * (1 - remaining));
        var delta = covered - _covered;
        _covered = covered;
        ended = _velocity.Length() * remaining < StopSpeed;
        if (ended) IsActive = false;
        return delta;
    }

    /// <summary>Stops it where it is (a new scroll, a press).</summary>
    public void Stop() => IsActive = false;
}
