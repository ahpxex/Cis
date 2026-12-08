using Cis.Platform;
using Cis.Reactive;
using Cis.UI;

namespace Cis.Gallery;

/// <summary>
/// The gallery's content, built with the declarative API: a section for each control (text, buttons, text boxes,
/// panels and grids, custom drawing, scrolling), and beside them a list of ten thousand items that makes only the rows
/// in view. Every part reads to assistive technology: the custom drawing is labeled as a picture.
/// </summary>
public sealed class GalleryPage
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

    private readonly Window _window;
    private readonly Signal<int> _clicks = new(0);
    private readonly Signal<bool> _animating = new(true);
    private readonly Signal<string> _name = new("");
    private TimeSpan _start = TimeSpan.MinValue;

    public GalleryPage(Window window)
    {
        _window = window;
        // Drawn by the app, it reads as a picture of what it shows.
        Canvas = new ShapesCanvas().Height(150).Accessible(AccessibilityRole.Image, "Animated shapes: a gradient, a glowing circle and a turning star");
        List = new VirtualList(Row) { Count = ItemCount, RowHeight = 40 }.Accessible($"{ItemCount:N0} items");
        Root = Build();
    }

    /// <summary>The window's content.</summary>
    public Element Root { get; }

    /// <summary>The list of <see cref="ItemCount"/> items.</summary>
    public VirtualList List { get; }

    /// <summary>The name typed in the text input section, bound both ways to its text box.</summary>
    public Signal<string> Name => _name;

    /// <summary>The animated drawing.</summary>
    public ShapesCanvas Canvas { get; }

    /// <summary>Advances the animation; call at the start of every frame. Returns whether it wants another frame.</summary>
    public bool Advance(TimeSpan time)
    {
        if (_start == TimeSpan.MinValue) _start = time;
        if (!_animating.Value) return false;
        Canvas.Time.Value = (float)(time - _start).TotalSeconds;
        return true;
    }

    private Grid Build()
    {
        var sections = new StackPanel
        {
            Section("Text", TextSection()),
            Section("Buttons", ButtonSection()),
            Section("Text input", TextInputSection()),
            Section("Panels and grids", LayoutSection()),
            Section("Custom drawing", DrawingSection()),
        }.Spacing(16).Padding(16);

        // The list gets the height left under its title: in unlimited height it would make every row.
        var listContent = new Grid { Rows = [GridLength.Auto, GridLength.Star()], RowSpacing = 12 };
        listContent.Add(Title($"{ItemCount:N0} items"), 0, 0);
        listContent.Add(List, 1, 0);
        var listSection = new Card { listContent }.Padding(new Thickness(16, 16, 16, 8));
        var body = new Grid { Columns = [GridLength.Star(3), GridLength.Star(2)], Rows = [GridLength.Star()] };
        body.Add(new ScrollView(sections), 0, 0);
        body.Add(listSection.Margin(new Thickness(0, 16, 16, 16)), 0, 1);

        var root = new Grid { Rows = [GridLength.Auto, GridLength.Star()] };
        root.Add(Header(), 0, 0);
        root.Add(body, 1, 0);
        return root;
    }

    private Card Header()
    {
        var theme = new Button().Align(Alignment.End, Alignment.Center);
        var themeLabel = new Label("Dark theme");
        theme.Content = themeLabel;
        theme.Click += () =>
        {
            var dark = _window.Theme != Theme.Dark;
            _window.Theme = dark ? Theme.Dark : Theme.Light;
            themeLabel.Text = dark ? "Light theme" : "Dark theme";
        };
        var title = new Label("Cis Gallery").FontSize(22).FontWeight(700).Align(Alignment.Start, Alignment.Center);
        return new Card(cornerRadius: 0) { title, theme }.Padding(20, 12);
    }

    private static StackPanel TextSection() => new StackPanel
    {
        new Label("Display text").FontSize(28).FontWeight(700),
        new Label(Sample),
        new Caption { new Label("Secondary text, in the theme's secondary color, for captions and hints.").FontSize(12) },
        new Label("A label that doesn't wrap stays on one line, and the card cuts it off at its edge rather than breaking it.").Wrapping(TextWrapping.NoWrap),
    }.Spacing(8);

    private StackPanel ButtonSection()
    {
        var click = new Button("Click me");
        click.Click += () => _clicks.Value++;
        var accent = new Button("Accent") { IsAccent = true };
        accent.Click += () => _clicks.Value += 10;
        var pause = new Button();
        pause.Content = new Label().Text(() => _animating.Value ? "Pause animation" : "Resume animation");
        pause.Click += () =>
        {
            _animating.Value = !_animating.Value;
            _window.RequestFrame();
        };
        return new StackPanel
        {
            new StackPanel { click, accent, new Button("Disabled").Enabled(false), pause }.Orientation(Orientation.Horizontal).Spacing(8),
            new Label().Text(() => _clicks.Value == 0 ? "Click a button, or Tab to one and press Space." : $"{_clicks.Value} clicks"),
        }.Spacing(10);
    }

    private StackPanel TextInputSection() => new StackPanel
    {
        new TextBox().Text(_name).Placeholder("Your name"),
        new Label().Text(() => _name.Value.Length == 0 ? "Type a name; input methods (pinyin, kana) compose in place." : $"Hello, {_name.Value}!"),
        new TextBox().Password().Placeholder("Password"),
        new TextBox("Several lines of text wrap at the box's width, and Enter starts a new line.").Multiline().Placeholder("Notes"),
        new TextBox("Read-only text can be selected and copied, but not changed.").ReadOnly().Accessible("Read-only example"),
    }.Spacing(10);

    private static StackPanel LayoutSection()
    {
        var grid = new Grid
        {
            Columns = [GridLength.Auto, GridLength.Star(), GridLength.Star(2)],
            Rows = [GridLength.Auto, GridLength.Auto],
            ColumnSpacing = 8,
            RowSpacing = 8,
        };
        grid.Add(Swatch("Auto", Color.FromRgb(88, 101, 242)), 0, 0);
        grid.Add(Swatch("1 share", Color.FromRgb(46, 160, 67)), 0, 1);
        grid.Add(Swatch("2 shares", Color.FromRgb(235, 69, 158)), 0, 2);
        grid.Add(Swatch("Spanning all three columns", Color.FromRgb(255, 140, 0)), 1, 0, columnSpan: 3);

        // A box draws its children over one another, each placed by its own alignment.
        var layered = new Box
        {
            Swatch("Under", Color.FromRgb(120, 130, 150)).Align(Alignment.Start, Alignment.Start),
            Swatch("Over", Color.FromRgba(46, 104, 224, 220)).Align(Alignment.End, Alignment.End),
        }.Size(150, 64);

        return new StackPanel
        {
            new Label("Columns that are sized to their content, or share what is left by weight:"),
            grid,
            new Label("Stacked one after another, and drawn over one another:"),
            new StackPanel
            {
                Swatch("One", Color.FromRgb(88, 101, 242)),
                Swatch("Two", Color.FromRgb(46, 160, 67)),
                Swatch("Three", Color.FromRgb(235, 69, 158)),
                layered,
            }.Orientation(Orientation.Horizontal).Spacing(8),
        }.Spacing(10);
    }

    private StackPanel DrawingSection() => new StackPanel
    {
        new Label("An element that draws itself: gradients, shadows, paths, clipping, animated."),
        Canvas,
    }.Spacing(10);

    private static Card Section(string title, Element content) =>
        new Card { new StackPanel { Title(title), content }.Spacing(12) }.Padding(16);

    private static Label Title(string text) => new Label(text).FontSize(17).FontWeight(650);

    private static Box Swatch(string text, Color color) =>
        new Box { new Label(text).Foreground(Colors.White).Align(Alignment.Center, Alignment.Center) }
            .Background(color).CornerRadius(6).Padding(12, 8);

    /// <summary>A row of the list, showing the item whose index <paramref name="index"/> holds.</summary>
    private static StackPanel Row(IReadOnlySignal<int> index)
    {
        var dot = new Box().Size(10, 10).CornerRadius(5).Background(() => (index.Value % 3) switch
        {
            0 => Color.FromRgb(88, 101, 242),
            1 => Color.FromRgb(46, 160, 67),
            _ => Color.FromRgb(235, 69, 158),
        }).VerticalAlignment(Alignment.Center);
        var title = new Label().Text(() => s_titles[index.Value]).Width(96).VerticalAlignment(Alignment.Center);
        var detail = new Label().Text(() => s_details[index.Value]).FontSize(12).Wrapping(TextWrapping.NoWrap).VerticalAlignment(Alignment.Center);
        return new StackPanel { dot, title, detail }.Orientation(Orientation.Horizontal).Spacing(10).Padding(12, 0)
            .Background(() => index.Value % 2 == 0 ? null : Color.FromRgba(128, 128, 128, 26));
    }

    private static string[] MakeItems(Func<int, string> make)
    {
        var items = new string[ItemCount];
        for (var i = 0; i < items.Length; i++) items[i] = make(i);
        return items;
    }
}
