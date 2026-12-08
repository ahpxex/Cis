using System.Numerics;
using Cis.Graphics;
using Cis.Reactive;
using Cis.UI;
using Path = Cis.Graphics.Path;

namespace Cis.Gallery;

/// <summary>A raised surface in the theme's colors, holding its children as a box does.</summary>
public sealed class Card : Box
{
    private readonly float _radius;

    public Card(float cornerRadius = 10)
    {
        _radius = cornerRadius;
        CornerRadius = cornerRadius;
        // What runs past the edge (text that doesn't wrap, a row of buttons in a narrow window) is cut there.
        ClipToBounds = true;
    }

    protected override void OnRender(DrawingContext context)
    {
        // Drawn from the theme when drawing, so a new theme (which draws the element again) recolors it.
        var bounds = new Rect(0, 0, Bounds.Width, Bounds.Height);
        var theme = Theme;
        context.FillRectangle(bounds, theme.Surface, _radius);
        context.DrawBorder(bounds, 1, theme.Border, _radius);
    }
}

/// <summary>Holds text of less importance: labels inside it draw in the theme's secondary color.</summary>
public sealed class Caption : Box
{
    protected override Brush? ContentForeground => Theme.SecondaryForeground;
}

/// <summary>
/// Draws itself: a gradient card with a shadow, a radial gradient, and a star spinning in a rounded clip, faded in a
/// group. Reading <see cref="Time"/> while drawing has it drawn again whenever the time changes.
/// </summary>
public sealed class ShapesCanvas : Element
{
    private static readonly Path s_star = Star(46, 20, 5);

    /// <summary>The animation's time, in seconds.</summary>
    public Signal<float> Time { get; } = new(0);

    protected override void OnRender(DrawingContext context)
    {
        var time = Time.Value;
        var gap = 16f;
        var width = MathF.Max(60, (Bounds.Width - (2 * gap)) / 3);
        var height = Bounds.Height - 12;
        var radius = new CornerRadius(14);

        var first = new Rect(0, 0, width, height);
        context.DrawBoxShadow(first, radius, new BoxShadow(Color.FromRgba(0, 0, 0, 60), 0, 6, 14));
        var sweep = 0.5f + (0.5f * MathF.Sin(time));
        context.FillRectangle(first, Brush.LinearGradient(new Point(first.X, first.Y), new Point(first.Right, first.Bottom * (0.5f + sweep)),
            Color.FromRgb(88, 101, 242), Color.FromRgb(235, 69, 158)), radius);

        var second = first with { X = first.Right + gap };
        context.FillRectangle(second, Color.FromRgba(128, 128, 128, 30), radius);
        var center = new Point(second.X + (second.Width / 2), second.Y + (second.Height / 2));
        context.FillCircle(center, MathF.Min(second.Width, second.Height) * 0.36f,
            Brush.RadialGradient(new Point(center.X - 14, center.Y - 14), 60, Color.FromRgb(255, 214, 102), Color.FromRgb(255, 140, 0)));

        var third = second with { X = second.Right + gap };
        context.FillRectangle(third, Color.FromRgba(128, 128, 128, 30), radius);
        using (context.PushClip(third, radius))
        using (context.PushOpacity(0.9f))
        using (context.PushTransform(Matrix3x2.CreateRotation(time) * Matrix3x2.CreateTranslation(third.X + (third.Width / 2), third.Y + (third.Height / 2))))
        {
            context.FillPath(s_star, Color.FromRgb(46, 160, 67));
            context.StrokePath(s_star, new StrokeStyle(3, LineCap.Round, LineJoin.Round), Color.FromRgb(20, 90, 40));
        }
    }

    private static Path Star(float outer, float inner, int points)
    {
        var builder = new PathBuilder();
        for (var i = 0; i < points * 2; i++)
        {
            var angle = (i * MathF.PI / points) - (MathF.PI / 2);
            var r = i % 2 == 0 ? outer : inner;
            var point = new Point(r * MathF.Cos(angle), r * MathF.Sin(angle));
            if (i == 0) builder.MoveTo(point);
            else builder.LineTo(point);
        }
        return builder.Close().Build();
    }
}
