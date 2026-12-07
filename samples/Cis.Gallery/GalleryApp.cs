using System.Numerics;
using Cis.Graphics;
using Cis.Platform;
using Cis.Text;
using Cis.UI;
using Path = Cis.Graphics.Path;

namespace Cis.Gallery;

/// <summary>
/// The gallery. Until the UI layer exists it draws directly with a <see cref="DrawingContext"/>: shapes, gradients,
/// shadows, paths, clipping and group opacity, animated, with the pointer, wheel and keyboard driving parts of it; and
/// text laid out with the system's fonts, in several scripts and both directions, broken again as the window resizes.
/// </summary>
public sealed class GalleryApp(SmokeTest? smoke) : IApplication
{
    public SmokeTest? Smoke => smoke;

    public void OnLaunched(IPlatform platform)
    {
        var window = new GalleryWindow(smoke, new FontLibrary(new SystemFontSource(platform.Fonts)));
        window.View = platform.CreateView(new ViewOptions { Title = "Cis Gallery", Size = new Size(820, 560) }, window);
    }

    public void OnSuspended()
    {
    }

    public void OnResumed()
    {
    }

    public void OnLowMemory()
    {
    }
}

internal sealed class GalleryWindow : IViewHandler
{
    private const string Sample =
        "Text\n" +
        "Cis lays out paragraphs itself: bidirectional text such as \u05E2\u05D1\u05E8\u05D9\u05EA and " +
        "\u0627\u0644\u0639\u0631\u0628\u064A\u0629 (\u0661\u0662\u0663), \u4E2D\u6587\u6392\u7248\u3001" +
        "\u65E5\u672C\u8A9E\u306E\u6587\u7AE0\u3001\uD55C\uAD6D\uC5B4, emoji \uD83D\uDE00\uD83D\uDC4D\uD83C\uDFFD " +
        "\uD83D\uDC69\u200D\uD83D\uDCBB, and fallback from the system's cascade.";

    private readonly SmokeTest? _smoke;
    private readonly DrawingContext _context = new();
    private readonly TextLayout _title;
    private readonly TextLayout _text;
    private readonly Path _star = Star(new Point(0, 0), 46, 20, 5);
    private ViewMetrics _metrics;
    private Point? _pointer;
    private bool _pressed;
    private float _scroll;
    private float _zoom = 1;
    private bool _paused;
    private TimeSpan _start = TimeSpan.MinValue;

    public GalleryWindow(SmokeTest? smoke, FontLibrary fonts)
    {
        _smoke = smoke;
        _title = new TextLayout(fonts);
        _title.SetText("Cis Gallery", new TextStyle(new FontDescription(weight: 700), 20));
        _text = new TextLayout(fonts);
        var body = new TextStyle(FontDescription.Default, 14);
        // The heading is bold and larger; the Japanese, in Japanese, takes Japanese forms and fallback fonts.
        var japanese = Sample.IndexOf('\u65E5', StringComparison.Ordinal);
        _text.SetText(Sample,
        [
            new TextStyleRun(0, new TextStyle(new FontDescription(weight: 700), 18)),
            new TextStyleRun(5, body),
            new TextStyleRun(japanese, new TextStyle(FontDescription.Default, 14, "ja")),
            new TextStyleRun(japanese + 6, body),
        ]);
    }

    public IPlatformView? View { get; set; }

    public void OnMetricsChanged(in ViewMetrics metrics) => _metrics = metrics;

    public void OnPointer(in PointerEvent e)
    {
        _pointer = e.Kind is PointerEventKind.Leave or PointerEventKind.Cancel ? null : e.Position;
        _pressed = e.Buttons.HasFlag(PointerButtons.Primary);
        View?.RequestFrame();
    }

    public void OnScroll(in ScrollEvent e)
    {
        _scroll = Math.Clamp(_scroll + (e.Unit == ScrollUnit.Line ? e.Delta.Y * 16 : e.Delta.Y), 0, 400);
        View?.RequestFrame();
    }

    public void OnGesture(in GestureEvent e)
    {
        if (e.Kind == GestureKind.Magnify) _zoom = Math.Clamp(_zoom * (1 + e.Delta), 0.5f, 3);
        View?.RequestFrame();
    }

    public bool OnKey(in KeyEvent e)
    {
        if (e.Kind != KeyEventKind.Down) return false;
        switch (e.Key)
        {
            case Key.Space:
                _paused = !_paused;
                View?.RequestFrame();
                return true;
            case Key.W when e.Modifiers == KeyModifiers.Meta:
                View?.Dispose();
                return true;
            default:
                return false;
        }
    }

    public void OnFocusChanged(bool focused)
    {
    }

    public void OnVisibilityChanged(bool visible) => _smoke?.OnVisibilityChanged(visible);

    public Rect? OnFrame(Scene target, in FrameTiming timing)
    {
        if (_start == TimeSpan.MinValue) _start = timing.TargetTime;
        var time = (float)(timing.TargetTime - _start).TotalSeconds;
        var metrics = View?.Metrics ?? _metrics;
        Draw(metrics.Size, time);
        _context.FinishScene(target, Color.FromRgba(244, 245, 248, 255));
        if (!_paused || _smoke is not null) View?.RequestFrame();
        if (_smoke is not null && View is { } view) _smoke.OnFrame(view);
        // The whole window animates.
        return null;
    }

    public bool OnCloseRequested() => true;

    public void OnClosed() => View = null;

    private void Draw(Size size, float time)
    {
        var ctx = _context;
        ctx.FillRectangle(new Rect(0, 0, size.Width, 56), Color.FromRgba(32, 36, 48, 255));
        ctx.FillRectangle(new Rect(0, 56, size.Width, 1), Color.FromRgba(0, 0, 0, 40));
        _title.Draw(ctx, new Point(24, (56 - _title.Height) / 2), Colors.White);

        // Cards: rounded corners, shadows, borders and gradients.
        var card = new Rect(24, 80, 220, 140);
        var radius = new CornerRadius(14, 14, 14, 14);
        ctx.DrawBoxShadow(card, radius, new BoxShadow(Color.FromRgba(0, 0, 0, 60), 0, 6, 18));
        ctx.FillRectangle(card, Brush.LinearGradient(new Point(card.X, card.Y), new Point(card.Right, card.Bottom),
            Color.FromRgba(88, 101, 242, 255), Color.FromRgba(235, 69, 158, 255)), radius);

        var card2 = card with { X = card.Right + 24 };
        ctx.DrawBoxShadow(card2, radius, new BoxShadow(Color.FromRgba(0, 0, 0, 40), 0, 4, 12));
        ctx.FillRectangle(card2, Colors.White, radius);
        ctx.DrawBorder(card2, 1.5f, Color.FromRgba(210, 214, 222, 255), radius);
        ctx.FillCircle(new Point(card2.X + 110, card2.Y + 70), 50,
            Brush.RadialGradient(new Point(card2.X + 95, card2.Y + 55), 60, Color.FromRgba(255, 214, 102, 255), Color.FromRgba(255, 140, 0, 255)));

        // A spinning star, scaled by pinching.
        var card3 = card2 with { X = card2.Right + 24 };
        ctx.DrawBoxShadow(card3, radius, new BoxShadow(Color.FromRgba(0, 0, 0, 40), 0, 4, 12));
        ctx.FillRectangle(card3, Colors.White, radius);
        using (ctx.PushClip(card3, radius))
        using (ctx.PushTransform(Matrix3x2.CreateScale(_zoom) * Matrix3x2.CreateRotation(_paused ? 0 : time) *
            Matrix3x2.CreateTranslation(card3.X + 110, card3.Y + 70)))
        {
            ctx.FillPath(_star, Color.FromRgba(46, 160, 67, 255));
            ctx.StrokePath(_star, new StrokeStyle(3, LineCap.Round, LineJoin.Round), Color.FromRgba(20, 90, 40, 255));
        }

        // A list of bars scrolled by the wheel or trackpad, clipped to its panel, fading in a group.
        var halfWidth = Math.Max(100, (size.Width - 72) / 2);
        var panel = new Rect(24, 244, halfWidth, Math.Max(40, size.Height - 268));
        ctx.FillRectangle(panel, Colors.White, new CornerRadius(10, 10, 10, 10));
        using (ctx.PushClip(panel, new CornerRadius(10, 10, 10, 10)))
        using (ctx.PushOpacity(0.92f))
        {
            for (var i = 0; i < 30; i++)
            {
                var y = panel.Y + 12 + (i * 30) - _scroll;
                if (y > panel.Bottom || y + 22 < panel.Y) continue;
                var width = (panel.Width - 24) * (0.35f + (0.3f * (1 + MathF.Sin((time * 1.5f) + (i * 0.4f)))));
                ctx.FillRectangle(new Rect(panel.X + 12, y, width, 22),
                    Color.FromRgba((byte)(60 + (i * 6)), 120, (byte)(220 - (i * 5)), 255), new CornerRadius(6, 6, 6, 6));
            }
        }

        // A paragraph broken to its panel's width, again whenever the window's size changes it.
        var textPanel = panel with { X = panel.Right + 24 };
        ctx.FillRectangle(textPanel, Colors.White, new CornerRadius(10, 10, 10, 10));
        _text.MaxWidth = textPanel.Width - 32;
        using (ctx.PushClip(textPanel, new CornerRadius(10, 10, 10, 10)))
        {
            _text.Draw(ctx, new Point(textPanel.X + 16, textPanel.Y + 12), Color.FromRgba(32, 36, 48, 255));
        }

        if (_pointer is { } p)
        {
            ctx.DrawCircleOutline(p, 14, 2, Color.FromRgba(32, 36, 48, 200));
            if (_pressed) ctx.FillCircle(p, 8, Color.FromRgba(235, 69, 158, 220));
        }
    }

    private static Path Star(Point center, float outer, float inner, int points)
    {
        var builder = new PathBuilder();
        for (var i = 0; i < points * 2; i++)
        {
            var angle = (i * MathF.PI / points) - (MathF.PI / 2);
            var r = i % 2 == 0 ? outer : inner;
            var point = new Point(center.X + (r * MathF.Cos(angle)), center.Y + (r * MathF.Sin(angle)));
            if (i == 0) builder.MoveTo(point);
            else builder.LineTo(point);
        }
        return builder.Close().Build();
    }
}
