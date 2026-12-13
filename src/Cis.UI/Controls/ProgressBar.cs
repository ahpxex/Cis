using Cis.Graphics;

namespace Cis.UI;

/// <summary>
/// A bar showing how far along a piece of work is, filled from the start by <see cref="ProgressBase.Value"/>; or, while
/// <see cref="ProgressBase.IsIndeterminate"/>, a stretch of the accent sweeping along it again and again (see
/// <see cref="ProgressBase"/>).
/// </summary>
/// <remarks>
/// The bar lays out across the width it is given (a default width where it is given no limit), the track centered
/// across its height.
/// </remarks>
public class ProgressBar : ProgressBase
{
    /// <summary>The thickness of the track.</summary>
    public const float TrackThickness = 6;

    /// <summary>The width the bar asks for where its parent sets no limit.</summary>
    public const float DefaultWidth = 160;

    /// <summary>How long the sweep takes to cross the bar.</summary>
    public static readonly TimeSpan SweepPeriod = TimeSpan.FromSeconds(1.5);

    /// <summary>How much of the bar the sweeping stretch covers.</summary>
    public const float SweepFraction = 0.3f;

    protected override Size MeasureOverride(Size available) =>
        new(float.IsFinite(available.Width) ? available.Width : DefaultWidth, TrackThickness);

    protected override void OnRender(DrawingContext context)
    {
        var theme = Theme;
        var content = ContentBounds;
        var track = new Rect(content.X, MathF.Round(content.Y + ((content.Height - TrackThickness) / 2)), content.Width, TrackThickness);
        if (track.Width <= 0) return;
        var radius = new CornerRadius(TrackThickness / 2);
        context.FillRectangle(track, theme.Border, radius);
        Brush fill = IsEffectivelyEnabled ? theme.Accent : theme.DisabledForeground;
        if (IsIndeterminate)
        {
            // The stretch enters at the start and leaves at the end, cut by the track's rounded ends.
            var length = track.Width * SweepFraction;
            var x = track.X - length + (Phase(SweepPeriod) * (track.Width + length));
            using (context.PushClip(track, radius))
            {
                context.FillRectangle(new Rect(x, track.Y, length, TrackThickness), fill, radius);
            }
            return;
        }
        var filled = track.Width * (float)Value;
        if (filled <= 0) return;
        // A sliver less wide than the track is thick is cut by the rounded start, not drawn as a wider pill.
        using (context.PushClip(track, radius))
        {
            context.FillRectangle(new Rect(track.X, track.Y, filled, TrackThickness), fill, radius);
        }
    }
}
