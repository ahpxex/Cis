using System.Numerics;
using Cis.Graphics;
using Cis.Platform;
using Cis.Reactive;
using Cis.UI;
using static Cis.Gallery.Components;
using static Cis.UI.Markup;
using Path = Cis.Graphics.Path;

namespace Cis.Gallery;

/// <summary>An element that draws itself, animated by the frame clock: gradients, shadows, paths and clipping.</summary>
public static class DrawingPage
{
    private static readonly Path s_star = StarPath(46, 20, 5);

    /// <param name="animating">Whether the shapes move; the page's button pauses and resumes them.</param>
    public static void Build(Signal<bool> animating) =>
        Page(GalleryPage.Drawing, () =>
        {
            Example("Shapes", () =>
                StackPanel(spacing: 12, content: () =>
                {
                    // Drawn by the app, it reads as a picture of what it shows.
                    Clock(running: animating, content: time =>
                        Paint(height: 150, accessibilityRole: AccessibilityRole.Image,
                            accessibilityLabel: "Animated shapes: a gradient, a glowing circle and a turning star",
                            draw: (context, size) => DrawShapes(context, size, time.Value)));
                    Button(() => animating.Value ? "Pause animation" : "Resume animation", onClick: () => animating.Value = !animating.Value,
                        horizontalAlignment: Alignment.Start);
                }));
            Keyboard(("Tab", "Passes what the app draws by, unless the app makes it take the keyboard: here, it stops at the button."));
            ScreenReader("What the app draws reads as nothing unless the app says what it is: given a name and the image role, as " +
                "here, it reads as a picture of that name. Clock runs the drawing every frame only while it runs and shows.");
        });

    /// <summary>A gradient card with a shadow, a radial gradient, and a star spinning in a rounded clip, faded in a group.</summary>
    private static void DrawShapes(DrawingContext context, Size size, float time)
    {
        var gap = 16f;
        var width = MathF.Max(60, (size.Width - (2 * gap)) / 3);
        var height = size.Height - 12;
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

    private static Path StarPath(float outer, float inner, int points)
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
