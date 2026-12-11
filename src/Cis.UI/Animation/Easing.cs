namespace Cis.UI;

/// <summary>
/// How an animation moves over its duration: a curve from progress in time (0 to 1) to progress toward the target,
/// as CSS's <c>cubic-bezier()</c> timing functions are. <see cref="Linear"/> moves evenly; the others start or settle
/// gently.
/// </summary>
/// <remarks>
/// A curve runs from (0, 0) to (1, 1) through two control points whose x lies within 0 to 1, so it gives one value for
/// each moment; y may go past 0 or 1 (an overshoot), and the value then goes past the target and comes back. The
/// default value is <see cref="Linear"/>.
/// </remarks>
public readonly struct Easing : IEquatable<Easing>
{
    // The curve's polynomial coefficients, x(t) = ((ax t + bx) t + cx) t and likewise y; all zero for linear.
    private readonly double _ax, _bx, _cx, _ay, _by, _cy;
    private readonly bool _isCurve;

    private Easing(float x1, float y1, float x2, float y2)
    {
        X1 = x1;
        Y1 = y1;
        X2 = x2;
        Y2 = y2;
        _cx = 3.0 * x1;
        _bx = (3.0 * (x2 - x1)) - _cx;
        _ax = 1.0 - _cx - _bx;
        _cy = 3.0 * y1;
        _by = (3.0 * (y2 - y1)) - _cy;
        _ay = 1.0 - _cy - _by;
        _isCurve = true;
    }

    /// <summary>Evenly over the duration.</summary>
    public static Easing Linear => default;

    /// <summary>Quick to start, gentle to settle, with a softened start (CSS's <c>ease</c>, its default).</summary>
    public static Easing Ease { get; } = new(0.25f, 0.1f, 0.25f, 1);

    /// <summary>Gentle to start, then quick (CSS's <c>ease-in</c>): for what leaves.</summary>
    public static Easing EaseIn { get; } = new(0.42f, 0, 1, 1);

    /// <summary>Quick to start, gentle to settle (CSS's <c>ease-out</c>): for what arrives or answers the user.</summary>
    public static Easing EaseOut { get; } = new(0, 0, 0.58f, 1);

    /// <summary>Gentle at both ends (CSS's <c>ease-in-out</c>): for what moves from one place to another.</summary>
    public static Easing EaseInOut { get; } = new(0.42f, 0, 0.58f, 1);

    /// <summary>The first control point's x, or 0 for <see cref="Linear"/>.</summary>
    public float X1 { get; }

    /// <summary>The first control point's y, or 0 for <see cref="Linear"/>.</summary>
    public float Y1 { get; }

    /// <summary>The second control point's x, or 0 for <see cref="Linear"/>.</summary>
    public float X2 { get; }

    /// <summary>The second control point's y, or 0 for <see cref="Linear"/>.</summary>
    public float Y2 { get; }

    /// <summary>A curve through control points (<paramref name="x1"/>, <paramref name="y1"/>) and (<paramref name="x2"/>, <paramref name="y2"/>), as CSS's <c>cubic-bezier()</c>.</summary>
    /// <exception cref="ArgumentOutOfRangeException">An x is outside 0 to 1, or a value isn't finite.</exception>
    public static Easing CubicBezier(float x1, float y1, float x2, float y2)
    {
        if (!(x1 is >= 0 and <= 1)) throw new ArgumentOutOfRangeException(nameof(x1), x1, "A control point's x is within 0 to 1.");
        if (!(x2 is >= 0 and <= 1)) throw new ArgumentOutOfRangeException(nameof(x2), x2, "A control point's x is within 0 to 1.");
        if (!float.IsFinite(y1)) throw new ArgumentOutOfRangeException(nameof(y1), y1, "A control point's y is finite.");
        if (!float.IsFinite(y2)) throw new ArgumentOutOfRangeException(nameof(y2), y2, "A control point's y is finite.");
        return new Easing(x1, y1, x2, y2);
    }

    /// <summary>
    /// The progress toward the target at <paramref name="time"/> through the duration (clamped to 0 to 1): 0 at the
    /// start and exactly 1 at the end.
    /// </summary>
    public float Apply(float time)
    {
        if (!(time > 0)) return 0;
        if (time >= 1) return 1;
        if (!_isCurve) return time;
        var t = SolveCurveX(time);
        return (float)(((((_ay * t) + _by) * t) + _cy) * t);
    }

    /// <summary>The curve's parameter t at which x(t) is <paramref name="x"/>: Newton's method, falling back to bisection where it stalls (as browsers solve it).</summary>
    private double SolveCurveX(double x)
    {
        var t = x;
        for (var i = 0; i < 8; i++)
        {
            var error = SampleX(t) - x;
            if (Math.Abs(error) < Precision) return t;
            var slope = (((3.0 * _ax * t) + (2.0 * _bx)) * t) + _cx;
            if (Math.Abs(slope) < 1e-6) break;
            t -= error / slope;
        }
        var low = 0.0;
        var high = 1.0;
        t = x;
        while (low < high)
        {
            var sample = SampleX(t);
            if (Math.Abs(sample - x) < Precision) return t;
            if (x > sample) low = t;
            else high = t;
            var next = (low + high) / 2;
            if (next == t) break;
            t = next;
        }
        return t;
    }

    private double SampleX(double t) => ((((_ax * t) + _bx) * t) + _cx) * t;

    // Far below what a frame shows: a 4000-point move is off by less than a thousandth of a point.
    private const double Precision = 1e-7;

    public bool Equals(Easing other) => _isCurve == other._isCurve && X1 == other.X1 && Y1 == other.Y1 && X2 == other.X2 && Y2 == other.Y2;

    public override bool Equals(object? obj) => obj is Easing other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(_isCurve, X1, Y1, X2, Y2);

    public static bool operator ==(Easing left, Easing right) => left.Equals(right);

    public static bool operator !=(Easing left, Easing right) => !left.Equals(right);

    public override string ToString() => _isCurve ? $"cubic-bezier({X1}, {Y1}, {X2}, {Y2})" : "linear";
}
