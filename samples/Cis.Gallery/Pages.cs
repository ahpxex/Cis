using System.Numerics;
using Cis.Graphics;
using Cis.Platform;
using Cis.Reactive;
using Cis.UI;
using static Cis.UI.Markup;
using Path = Cis.Graphics.Path;

namespace Cis.Gallery;

/// <summary>
/// The gallery, built with the control functions: a header, a section for each control (text, buttons, text boxes,
/// panels and grids, custom drawing), and beside them a list of ten thousand items that makes only the rows in view.
/// Every part reads to assistive technology: the custom drawing is labeled as a picture.
/// </summary>
/// <remarks>
/// The state the page's host may also drive (the theme, the name typed, whether the drawing animates) comes in as
/// signals; a host that doesn't pass one leaves it to the page. The rest is the page's own.
/// </remarks>
public static class Pages
{
    public const int ItemCount = 10_000;

    private const string Sample =
        "Cis lays out paragraphs itself: bidirectional text such as עברית and " +
        "العربية (١٢٣), 中文排版、" +
        "日本語の文章、한국어, emoji 😀👍🏽 " +
        "👩‍💻, and fallback from the system's cascade. Resize the window to see it break " +
        "into other lines.";

    // Made once: scrolling hands rows other items, and their labels take these without allocating.
    private static readonly string[] s_titles = MakeItems(i => $"Item {i + 1:N0}");
    private static readonly string[] s_details = MakeItems(i => $"{(i * 7919) % 1000} units · row {i % 36 + 1} of a page");

    private static readonly Path s_star = StarPath(46, 20, 5);

    /// <summary>The gallery's window, in the dark theme while <paramref name="dark"/> holds.</summary>
    /// <param name="dark">Whether the theme is dark; the header's button switches it.</param>
    /// <param name="name">The name typed in the text input section.</param>
    /// <param name="animating">Whether the drawing animates; a button pauses and resumes it.</param>
    /// <param name="topmost">Whether the window stays above other apps' windows.</param>
    public static Window GalleryWindow(
        Signal<bool>? dark = null,
        Signal<string>? name = null,
        Signal<bool>? animating = null,
        string title = "Cis Gallery",
        Size? size = null,
        bool topmost = false)
    {
        var isDark = dark ?? new(false);
        return Window(title, size: size ?? new Size(1000, 680), topmost: topmost,
            theme: Bind(() => isDark.Value ? Theme.Dark : Theme.Light),
            content: () => GalleryPage(isDark, name ?? new(""), animating ?? new(true)));
    }

    /// <summary>The gallery's content: the header over the sections and, beside them, the list.</summary>
    public static void GalleryPage(Signal<bool> dark, Signal<string> name, Signal<bool> animating) =>
        Grid(rows: [Auto, Fill()], content: () =>
        {
            Header(dark);
            Grid(row: 1, columns: [Fill(3), Fill(2)], content: () =>
            {
                ScrollView(content: () =>
                {
                    StackPanel(spacing: 16, padding: 16, content: () =>
                    {
                        Section("Text", TextSection);
                        Section("Buttons", () => ButtonSection(animating));
                        Section("Text input", () => TextInputSection(name));
                        Section("Panels and grids", LayoutSection);
                        Section("Custom drawing", () => DrawingSection(animating));
                    });
                });
                // The list gets the height left under its title: in unlimited height it would make every row.
                Card(column: 1, padding: new Thickness(16, 16, 16, 8), margin: new Thickness(0, 16, 16, 16), content: () =>
                {
                    Grid(rows: [Auto, Fill()], rowSpacing: 12, content: () =>
                    {
                        Title($"{ItemCount:N0} items");
                        VirtualList(ItemCount, rowHeight: 40, template: Row, accessibilityLabel: $"{ItemCount:N0} items", row: 1);
                    });
                });
            });
        });

    private static void Header(Signal<bool> dark) =>
        Card(cornerRadius: 0, padding: new Thickness(20, 12), content: () =>
        {
            Label("Cis Gallery", fontSize: 22, fontWeight: 700,
                horizontalAlignment: Alignment.Start, verticalAlignment: Alignment.Center);
            Button(() => dark.Value ? "Light theme" : "Dark theme", onClick: () => dark.Value = !dark.Value,
                horizontalAlignment: Alignment.End, verticalAlignment: Alignment.Center);
        });

    private static void Section(string title, Content content) =>
        Card(padding: 16, content: () =>
        {
            StackPanel(spacing: 12, content: () =>
            {
                Title(title);
                content();
            });
        });

    private static void Title(string text) => Label(text, fontSize: 17, fontWeight: 650);

    /// <summary>A raised surface in the theme's colors, holding what <paramref name="content"/> builds as a box does.</summary>
    private static void Card(
        Content content,
        Thickness? padding = null,
        Thickness? margin = null,
        float cornerRadius = 10,
        int? row = null,
        int? column = null)
    {
        var theme = UseTheme();
        // What runs past the edge (text that doesn't wrap, a row of buttons in a narrow window) is cut there.
        Box(background: Bind(() => theme.Value.Surface), borderBrush: Bind(() => theme.Value.Border), borderWidth: 1,
            cornerRadius: cornerRadius, clipToBounds: true, padding: padding, margin: margin, row: row, column: column,
            content: content);
    }

    /// <summary>Holds text of less importance: text inside it draws in the theme's secondary color.</summary>
    private static void Caption(Content content)
    {
        var theme = UseTheme();
        Box(foreground: Bind(() => theme.Value.SecondaryForeground), content: content);
    }

    private static void TextSection() =>
        StackPanel(spacing: 8, content: () =>
        {
            Label("Display text", fontSize: 28, fontWeight: 700);
            Label(Sample);
            Caption(() => Label("Secondary text, in the theme's secondary color, for captions and hints.", fontSize: 12));
            Label("A label that doesn't wrap stays on one line, and the card cuts it off at its edge rather than breaking it.",
                wrapping: TextWrapping.NoWrap);
        });

    private static void ButtonSection(Signal<bool> animating)
    {
        var clicks = new Signal<int>(0);
        StackPanel(spacing: 10, content: () =>
        {
            StackPanel(Orientation.Horizontal, spacing: 8, content: () =>
            {
                Button("Click me", onClick: () => clicks.Value++);
                Button("Accent", accent: true, onClick: () => clicks.Value += 10);
                Button("Disabled", enabled: false);
                Button(() => animating.Value ? "Pause animation" : "Resume animation", onClick: () => animating.Value = !animating.Value);
            });
            Label(() => clicks.Value == 0 ? "Click a button, or Tab to one and press Space." : $"{clicks.Value} clicks");
        });
    }

    private static void TextInputSection(Signal<string> name) =>
        StackPanel(spacing: 10, content: () =>
        {
            TextBox(name, placeholder: "Your name");
            Label(() => name.Value.Length == 0 ? "Type a name; input methods (pinyin, kana) compose in place." : $"Hello, {name.Value}!");
            TextBox("", password: true, placeholder: "Password");
            TextBox("Several lines of text wrap at the box's width, and Enter starts a new line.", multiline: true, placeholder: "Notes");
            TextBox("Read-only text can be selected and copied, but not changed.", readOnly: true, accessibilityLabel: "Read-only example");
        });

    private static void LayoutSection() =>
        StackPanel(spacing: 10, content: () =>
        {
            Label("Columns that are sized to their content, or share what is left by weight:");
            Grid(columns: [Auto, Fill(), Fill(2)], rows: [Auto, Auto], columnSpacing: 8, rowSpacing: 8, content: () =>
            {
                Swatch("Auto", Color.FromRgb(88, 101, 242));
                Swatch("1 share", Color.FromRgb(46, 160, 67), column: 1);
                Swatch("2 shares", Color.FromRgb(235, 69, 158), column: 2);
                Swatch("Spanning all three columns", Color.FromRgb(255, 140, 0), row: 1, columnSpan: 3);
            });
            Label("Stacked one after another, and drawn over one another:");
            StackPanel(Orientation.Horizontal, spacing: 8, content: () =>
            {
                Swatch("One", Color.FromRgb(88, 101, 242));
                Swatch("Two", Color.FromRgb(46, 160, 67));
                Swatch("Three", Color.FromRgb(235, 69, 158));
                // A box draws its children over one another, each placed by its own alignment.
                Box(width: 150, height: 64, content: () =>
                {
                    Swatch("Under", Color.FromRgb(120, 130, 150), horizontalAlignment: Alignment.Start, verticalAlignment: Alignment.Start);
                    Swatch("Over", Color.FromRgba(46, 104, 224, 220), horizontalAlignment: Alignment.End, verticalAlignment: Alignment.End);
                });
            });
        });

    private static void Swatch(
        string text,
        Color color,
        int? row = null,
        int? column = null,
        int? columnSpan = null,
        Alignment? horizontalAlignment = null,
        Alignment? verticalAlignment = null) =>
        Box(background: color, cornerRadius: 6, padding: new Thickness(12, 8), row: row, column: column, columnSpan: columnSpan,
            horizontalAlignment: horizontalAlignment, verticalAlignment: verticalAlignment, content: () =>
            {
                Label(text, foreground: Colors.White, horizontalAlignment: Alignment.Center, verticalAlignment: Alignment.Center);
            });

    private static void DrawingSection(Signal<bool> animating) =>
        StackPanel(spacing: 10, content: () =>
        {
            Label("An element that draws itself: gradients, shadows, paths, clipping, animated.");
            // Drawn by the app, it reads as a picture of what it shows.
            Clock(running: animating, content: time =>
                Paint(height: 150, accessibilityRole: AccessibilityRole.Image,
                    accessibilityLabel: "Animated shapes: a gradient, a glowing circle and a turning star",
                    draw: (context, size) => DrawShapes(context, size, time.Value)));
        });

    /// <summary>A row of the list; rows are reused as it scrolls, so the item it shows is a signal.</summary>
    private static void Row(IReadOnlySignal<int> index) =>
        StackPanel(Orientation.Horizontal, spacing: 10, padding: new Thickness(12, 0),
            background: Bind(() => index.Value % 2 == 0 ? Colors.Transparent : Color.FromRgba(128, 128, 128, 26)),
            content: () =>
            {
                Box(width: 10, height: 10, cornerRadius: 5, verticalAlignment: Alignment.Center,
                    background: Bind(() => (index.Value % 3) switch
                    {
                        0 => Color.FromRgb(88, 101, 242),
                        1 => Color.FromRgb(46, 160, 67),
                        _ => Color.FromRgb(235, 69, 158),
                    }));
                Label(() => s_titles[index.Value], width: 96, verticalAlignment: Alignment.Center);
                Label(() => s_details[index.Value], fontSize: 12, wrapping: TextWrapping.NoWrap, verticalAlignment: Alignment.Center);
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

    private static string[] MakeItems(Func<int, string> make)
    {
        var items = new string[ItemCount];
        for (var i = 0; i < items.Length; i++) items[i] = make(i);
        return items;
    }
}
