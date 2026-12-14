using System.Numerics;

namespace Cis.UI;

/// <summary>
/// How a spring carries a value to its target: by about how long it takes and how much it bounces, as SwiftUI gives
/// springs. Unlike a timed transition, a spring keeps its speed when the target changes on the way, so a value sent
/// somewhere else turns toward it rather than starting again from still.
/// </summary>
/// <remarks>
/// It is a mass of one on a spring with damping: <see cref="Duration"/> is the spring's period undamped (a spring with
/// no bounce is close to its target by then), <see cref="Bounce"/> how little it is damped. With no bounce it is
/// critically damped, arriving as fast as it can without going past; with some it goes past and comes back, a little
/// less each time; below zero it is overdamped, creeping in at the end. Where it is at a moment is worked out exactly
/// from where it started and how fast, not stepped frame by frame, so it moves the same at any frame rate.
/// </remarks>
public sealed class Spring
{
    // Close enough to its target, and slow enough, to come to rest: a ten-thousandth of how far it had to go.
    private const double RestFraction = 1e-4;

    // However much it bounces, it comes to rest after this many periods.
    private const double LongestPeriods = 20;

    private readonly double _frequency;
    private readonly double _damping;

    /// <param name="duration">About how long it takes: the spring's period undamped. More than zero.</param>
    /// <param name="bounce">How much it bounces, from more than -1 (overdamped: slow to finish) through 0 (no bounce) to less than 1 (bouncing for long).</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="duration"/> isn't more than zero, or <paramref name="bounce"/> isn't between -1 and 1.</exception>
    public Spring(TimeSpan duration, float bounce = 0)
    {
        if (duration <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(duration), duration, "A spring takes some time.");
        if (!(bounce > -1 && bounce < 1)) throw new ArgumentOutOfRangeException(nameof(bounce), bounce, "A spring's bounce is more than -1 and less than 1.");
        Duration = duration;
        Bounce = bounce;
        _frequency = 2 * Math.PI / duration.TotalSeconds;
        // As SwiftUI turns a bounce into damping: 1 - bounce of critical when it bounces, 1 / (1 + bounce) when it doesn't.
        _damping = bounce >= 0 ? 1 - bounce : 1 / (1 + (double)bounce);
    }

    /// <summary>Arrives smoothly without going past the target, in about half a second.</summary>
    public static Spring Smooth { get; } = new(TimeSpan.FromSeconds(0.5));

    /// <summary>Goes a little past the target and settles, in about half a second: quick, for what the user moves.</summary>
    public static Spring Snappy { get; } = new(TimeSpan.FromSeconds(0.5), 0.15f);

    /// <summary>Goes past the target and comes back, visibly, in about half a second.</summary>
    public static Spring Bouncy { get; } = new(TimeSpan.FromSeconds(0.5), 0.3f);

    /// <summary>About how long it takes: the spring's period undamped.</summary>
    public TimeSpan Duration { get; }

    /// <summary>How much it bounces: 0 for none, more for more, less than 0 to be slow to finish.</summary>
    public float Bounce { get; }

    /// <summary>
    /// How a spring released <paramref name="seconds"/> ago stands now, by what it started from: its offset from the
    /// target is <see cref="SpringMotion.Displaced"/> times the offset it started at plus <see cref="SpringMotion.Pushed"/>
    /// times the speed it started with, and its speed likewise.
    /// </summary>
    internal SpringMotion At(float seconds)
    {
        var t = (double)seconds;
        var w = _frequency;
        var zeta = _damping;
        if (Math.Abs(zeta - 1) < 1e-6)
        {
            var e = Math.Exp(-w * t);
            return new SpringMotion((float)(e * (1 + (w * t))), (float)(e * t), (float)(-w * w * t * e), (float)(e * (1 - (w * t))));
        }
        if (zeta < 1)
        {
            var decay = zeta * w;
            var wd = w * Math.Sqrt(1 - (zeta * zeta));
            var e = Math.Exp(-decay * t);
            var (sin, cos) = Math.SinCos(wd * t);
            return new SpringMotion(
                (float)(e * (cos + (decay / wd * sin))),
                (float)(e * sin / wd),
                (float)(-e * sin * w * w / wd),
                (float)(e * (cos - (decay / wd * sin))));
        }
        var root = Math.Sqrt((zeta * zeta) - 1);
        var r1 = -w * (zeta - root);
        var r2 = -w * (zeta + root);
        var e1 = Math.Exp(r1 * t);
        var e2 = Math.Exp(r2 * t);
        var span = r1 - r2;
        return new SpringMotion(
            (float)(((r1 * e2) - (r2 * e1)) / span),
            (float)((e1 - e2) / span),
            (float)(r1 * r2 * (e2 - e1) / span),
            (float)(((r1 * e1) - (r2 * e2)) / span));
    }

    /// <summary>
    /// Whether a spring that started <paramref name="startOffset"/> from its target at <paramref name="startVelocity"/>
    /// has come to rest, at <paramref name="offset"/> going <paramref name="velocity"/>: close and slow by a small part of
    /// how far it had to go (or how fast it went), or long after it started.
    /// </summary>
    internal bool IsAtRest(Vector4 offset, Vector4 velocity, Vector4 startOffset, Vector4 startVelocity, float seconds)
    {
        if (seconds >= LongestPeriods * Duration.TotalSeconds) return true;
        var scale = Math.Max(Largest(startOffset), Largest(startVelocity) / _frequency);
        if (scale <= 0) return true;
        var near = scale * RestFraction;
        return Largest(offset) <= near && Largest(velocity) <= near * _frequency;
    }

    private static double Largest(Vector4 vector) =>
        Math.Max(Math.Max(Math.Abs(vector.X), Math.Abs(vector.Y)), Math.Max(Math.Abs(vector.Z), Math.Abs(vector.W)));

    public override string ToString() => $"Spring of {Duration.TotalSeconds:0.###} s, bounce {Bounce:0.###}";
}

/// <summary>
/// Where a spring stands and how fast it goes, a while after it started, as parts of where it started: its offset from
/// the target is <c>Displaced × start offset + Pushed × start speed</c>, its speed <c>DisplacedSpeed × start offset +
/// PushedSpeed × start speed</c>.
/// </summary>
internal readonly record struct SpringMotion(float Displaced, float Pushed, float DisplacedSpeed, float PushedSpeed);
