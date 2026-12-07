namespace Cis.Text;

/// <summary>Arithmetic on positions that saturates rather than overflows, as HarfBuzz's does.</summary>
internal static class Saturating
{
    public static int Add(int a, int b) => (int)Math.Clamp((long)a + b, int.MinValue, int.MaxValue);

    public static int Subtract(int a, int b) => (int)Math.Clamp((long)a - b, int.MinValue, int.MaxValue);

    public static int Negate(int a) => a == int.MinValue ? int.MaxValue : -a;

    public static int Clamp(long value) => (int)Math.Clamp(value, int.MinValue, int.MaxValue);

    /// <summary>
    /// Rounds half up (toward positive infinity), as HarfBuzz's <c>roundf</c> does (<c>floor(x + 0.5)</c>, not C's
    /// half away from zero), and saturates to the range of an int; NaN gives 0.
    /// </summary>
    public static int Round(float value)
    {
        var rounded = MathF.Floor(value + 0.5f);
        return float.IsNaN(rounded) ? 0 : rounded >= int.MaxValue ? int.MaxValue : rounded <= int.MinValue ? int.MinValue : (int)rounded;
    }
}
