using Cis.Graphics;

namespace Cis.UI;

/// <summary>
/// A ring showing how far along a piece of work is, its edge drawn round from the top by
/// <see cref="ProgressBase.Value"/>; or, while <see cref="ProgressBase.IsIndeterminate"/>, a stretch of the edge going
/// round, growing and shrinking as it goes (see <see cref="ProgressBase"/>). For where a bar has no room: beside a
/// button's text, in a list row, in the middle of something loading.
/// </summary>
/// <remarks>
/// It is <see cref="Diameter"/> across whatever room it is given, its edge an eighth of that thick (at least 2). The
/// arcs are drawn from their angles each frame (<see cref="DrawingContext.DrawArc"/>), so the motion allocates nothing.
/// </remarks>
public class ProgressRing : ProgressBase
{
    /// <summary>How long the stretch takes to go round once.</summary>
    public static readonly TimeSpan TurnPeriod = TimeSpan.FromSeconds(1);

    /// <summary>How long the stretch takes to grow and shrink back.</summary>
    public static readonly TimeSpan BreathPeriod = TimeSpan.FromSeconds(1.6);

    private float _diameter = 20;

    /// <summary>How far across the ring is, in logical units; 20 by default.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The diameter is not a positive number.</exception>
    public float Diameter
    {
        get => _diameter;
        set
        {
            if (!(value > 0) || !float.IsFinite(value)) throw new ArgumentOutOfRangeException(nameof(value), value, "A progress ring's diameter is a positive number.");
            if (_diameter == value) return;
            _diameter = value;
            InvalidateMeasure();
            InvalidateVisual();
        }
    }

    /// <summary>How thick the edge is: an eighth of the diameter, at least 2.</summary>
    public float Thickness => MathF.Max(2, _diameter / 8);

    protected override Size MeasureOverride(Size available) => new(_diameter, _diameter);

    protected override void OnRender(DrawingContext context)
    {
        var theme = Theme;
        var content = ContentBounds;
        var thickness = Thickness;
        // The middle of the edge, inside the ring's square, which sits in the middle of the room it is given.
        var radius = (_diameter - thickness) / 2;
        var center = new Point(content.X + (content.Width / 2), content.Y + (content.Height / 2));
        context.DrawArc(center, radius, 0, MathF.Tau, thickness, theme.Border);
        Brush fill = IsEffectivelyEnabled ? theme.Accent : theme.DisabledForeground;
        const float Top = -MathF.PI / 2;
        if (IsIndeterminate)
        {
            // Between a tenth and seven tenths of a turn, easing in and out, its middle going round steadily.
            var breath = 0.5f - (0.5f * MathF.Cos(Phase(BreathPeriod) * MathF.Tau));
            var sweep = MathF.Tau * (0.1f + (0.6f * breath));
            var middle = Top + (Phase(TurnPeriod) * MathF.Tau);
            context.DrawArc(center, radius, middle - (sweep / 2), sweep, thickness, fill, LineCap.Round);
            return;
        }
        if (Value <= 0) return;
        context.DrawArc(center, radius, Top, MathF.Tau * (float)Value, thickness, fill, Value >= 1 ? LineCap.Butt : LineCap.Round);
    }
}
