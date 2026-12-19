using System.Runtime.CompilerServices;
using Cis.Platform;
using Cis.Platform.Headless;
using Cis.Testing;
using Cis.UI;
using Cis.UI.Testing;

namespace Cis.DevTools.Tests;

/// <summary>
/// DevTools in the contrast the user asks the system for: its dense theme with more contrast, or in the colors of a
/// high contrast theme of the system's, following the setting as it changes; and its own colors (the tree's syntax, the
/// box model's layers, the marks of the timeline and the charts) keeping the theme's ratios, or giving way to the
/// system's colors.
/// </summary>
[Collection(ProcessConsole.Name)]
public sealed class ContrastTests : IDisposable
{
    private static readonly Size s_size = new(900, 640);

    private readonly TargetApp _target = new();
    private DevToolsHarness? _devTools;

    public void Dispose()
    {
        _devTools?.Dispose();
        _target.Dispose();
    }

    private DevToolsHarness Launch(HeadlessOptions options) => _devTools = new DevToolsHarness(_target.SocketPath, s_size, options: options);

    private ElementNode? Find(string type, string? name = null) =>
        _devTools!.Inspector.Tree.Peek() is { Root: { } root } ? Walk(root).FirstOrDefault(n => n.Type == type && (name is null || n.Name == name)) : null;

    private static IEnumerable<ElementNode> Walk(ElementNode node) => node.Children.SelectMany(Walk).Prepend(node);

    private IEnumerable<Element> Elements() => Descendants(_devTools!.App.MainWindow!.Content!);

    private static IEnumerable<Element> Descendants(Element element)
    {
        yield return element;
        for (var i = 0; i < element.ChildCount; i++)
        {
            foreach (var descendant in Descendants(element.GetChild(i))) yield return descendant;
        }
    }

    /// <summary>Selects the element tree's row of the target's button, and waits for its details.</summary>
    private void SelectAdd()
    {
        var devTools = _devTools!;
        devTools.Await(() => Find("Button", "Add") is not null);
        var add = Find("Button", "Add")!;
        devTools.OnUi(() => devTools.Inspector.Select(add.Id));
        devTools.Await(() => devTools.Inspector.Details.Peek()?.Id == add.Id);
    }

    [Fact]
    public void Its_theme_follows_the_contrast_the_user_asks_for_as_it_changes()
    {
        var devTools = Launch(new HeadlessOptions());
        SelectAdd();
        var window = devTools.App.MainWindow!;
        var tree = Elements().OfType<TreeView>().First();
        Assert.Same(Palette.ThemeFor(ColorScheme.Light), window.Theme);
        Assert.Same(Palette.ThemeFor(ColorScheme.Light, ContrastPreference.Standard), window.Theme);

        devTools.View.SetContrast(ContrastPreference.Increased);
        devTools.Ui.Frames();
        Assert.Same(Palette.ThemeFor(ColorScheme.Light, ContrastPreference.Increased), tree.Theme);
        Assert.Equal(Palette.ThemeFor(ColorScheme.Light).WithIncreasedContrast(), tree.Theme);
        devTools.View.SetColorScheme(ColorScheme.Dark);
        devTools.Ui.Frames();
        Assert.Same(Palette.ThemeFor(ColorScheme.Dark, ContrastPreference.Increased), tree.Theme);

        var black = ContrastPreference.HighContrast(ContrastThemes.Black);
        devTools.View.SetContrast(black);
        devTools.Ui.Frames();
        var theme = tree.Theme;
        Assert.Same(Palette.ThemeFor(ColorScheme.Dark, black), theme);
        Assert.Same(theme, Palette.ThemeFor(ColorScheme.Light, black));
        Assert.Equal(ContrastThemes.Black, theme.HighContrastColors);
        Assert.Equal(ContrastThemes.Black.Window, theme.Background);
        // Dense still: its type and metrics are DevTools'.
        Assert.Equal(Palette.ThemeFor(ColorScheme.Light).FontSize, theme.FontSize);
        Assert.Equal(Palette.ThemeFor(ColorScheme.Light).ControlPadding, theme.ControlPadding);
        // The selected row's words are in the highlight's text color, the others' in the window's.
        var names = Elements().OfType<Label>().Where(l => l.Text == "\"Add\"").ToList();
        Assert.Contains(names, l => l.Foreground == ContrastThemes.Black.HighlightText);
        var label = Elements().OfType<Label>().First(l => l.Text == "\"0 added\"");
        Assert.Equal(ContrastThemes.Black.WindowText, label.Foreground);

        devTools.View.SetContrast(ContrastPreference.Standard);
        devTools.Ui.Frames();
        Assert.Same(Palette.ThemeFor(ColorScheme.Dark), tree.Theme);
        Assert.Equal(Palette.TypeName(Palette.ThemeFor(ColorScheme.Dark)), Elements().OfType<Label>().First(l => l.Text == "Label").Foreground);
    }

    /// <summary>
    /// With more contrast, DevTools' own text colors read at 4.5:1 and its marks and lines show at 3:1 on its surfaces,
    /// as the theme's own do; in a high contrast theme of the system's, its text is the theme's text, its grounds the
    /// window, and its marks the system's colors that read on it.
    /// </summary>
    [Theory]
    [InlineData(ColorScheme.Light)]
    [InlineData(ColorScheme.Dark)]
    public void Its_own_colors_keep_the_themes_contrast(ColorScheme scheme)
    {
        var theme = Palette.ThemeFor(scheme, ContrastPreference.Increased);
        foreach (var (name, color, least) in new (string, Color, float)[]
        {
            ("TypeName", Palette.TypeName(theme), 4.5f), ("NameText", Palette.NameText(theme), 4.5f), ("ErrorText", Palette.ErrorText(theme), 4.5f),
            ("Budget", Palette.Budget(theme), 4.5f), ("Connected", Palette.Connected(theme), 3), ("Waiting", Palette.Waiting(theme), 3),
            ("Before", Palette.Before(theme), 3), ("Layout", Palette.Layout(theme), 3), ("Compose", Palette.Compose(theme), 3), ("Rest", Palette.Rest(theme), 3),
            ("CpuSeries", Palette.CpuSeries(theme), 3), ("MemorySeries", Palette.MemorySeries(theme), 3), ("HeapSeries", Palette.HeapSeries(theme), 3),
            ("AllocationSeries", Palette.AllocationSeries(theme), 3), ("WaitSeries", Palette.WaitSeries(theme), 3), ("FpsSeries", Palette.FpsSeries(theme), 3),
            ("ThreadSeries", Palette.ThreadSeries(theme), 3), ("Grid", Palette.Grid(theme), 3),
        })
        {
            foreach (var surface in new[] { theme.Background, theme.Surface, theme.Muted })
            {
                var ratio = Color.ContrastRatio(surface.Over(color), surface);
                Assert.True(ratio >= least, $"{name} {color} on {surface}: {ratio:0.00}");
            }
        }
        // The box model's edges and words read on each of its layers.
        foreach (var layer in new[] { Palette.MarginBox(theme), Palette.BorderBox(theme), Palette.PaddingBox(theme), Palette.ContentBox(theme) })
        {
            Assert.True(Color.ContrastRatio(Palette.OnBox(theme), layer) >= 4.5f, $"text on {layer}");
            Assert.True(Color.ContrastRatio(Palette.BoxEdge(theme), layer) >= 3, $"edge on {layer}");
        }
        var standard = Palette.ThemeFor(scheme);
        Assert.Equal(MathF.Min(1, Palette.ErrorRow(standard).A * 2), Palette.ErrorRow(theme).A);

        foreach (var colors in ContrastThemes.ByName.Values)
        {
            var high = Palette.ThemeFor(scheme, ContrastPreference.HighContrast(colors));
            Assert.All([Palette.TypeName(high), Palette.NameText(high), Palette.OnBox(high), Palette.Compose(high), Palette.CpuSeries(high)],
                c => Assert.Equal(colors.WindowText, c));
            Assert.All([Palette.Bar(high), Palette.Card(high), Palette.MarginBox(high), Palette.ContentBox(high)], c => Assert.Equal(colors.Window, c));
            Assert.Equal(colors.WindowText, Palette.BoxEdge(high));
            Assert.Equal(colors.HotLight, Palette.Before(high));
            Assert.Equal(colors.HotLight, Palette.HeapSeries(high));
            Assert.Equal(colors.Highlight, Palette.Layout(high));
            Assert.Equal(colors.GrayText, Palette.Rest(high));
            Assert.Equal(Colors.Transparent, Palette.ErrorRow(high));
            Assert.Equal(colors.HighlightText, Palette.OnRow(high, Palette.TypeName(high), selected: true));
        }
        // In the standard look, a selected row keeps its words' colors.
        Assert.Equal(Palette.TypeName(standard), Palette.OnRow(standard, Palette.TypeName(standard), selected: true));
    }

    /// <summary>
    /// The element tree with a row selected and the details of its element, the box model among them, in High Contrast
    /// Black: everything in the system's colors, the selected row in its highlight, the box's layers edged on the window.
    /// </summary>
    [Fact]
    public void The_tree_and_the_details_in_a_high_contrast_theme() =>
        Snapshot(new HeadlessOptions { Contrast = ContrastPreference.HighContrast(ContrastThemes.Black) }, "devtools-high-contrast-black");

    /// <summary>The same in the light theme with more contrast (macOS's Increase contrast).</summary>
    [Fact]
    public void The_tree_and_the_details_with_increased_contrast() =>
        Snapshot(new HeadlessOptions { Contrast = ContrastPreference.Increased }, "devtools-increased-contrast-light");

    private void Snapshot(HeadlessOptions options, string name)
    {
        var devTools = Launch(options);
        SelectAdd();
        // The panes only: the toolbar and the drawer show the app's live figures and times.
        var panes = Elements().OfType<SplitView>().Single(split => split.AccessibilityLabel == "Elements and details");
        devTools.Ui.Frames();
        var view = devTools.View;
        var bounds = panes.BoundsInWindow;
        var scale = devTools.Session.Window.Scale;
        var (x, y) = ((int)MathF.Floor(bounds.X * scale), (int)MathF.Floor(bounds.Y * scale));
        var (width, height) = ((int)MathF.Ceiling(bounds.Right * scale) - x, (int)MathF.Ceiling(bounds.Bottom * scale) - y);
        var pixels = new byte[width * height * 4];
        for (var row = 0; row < height; row++)
        {
            view.Pixels.Slice((((y + row) * view.PixelWidth) + x) * 4, width * 4).CopyTo(pixels.AsSpan(row * width * 4));
        }
        Screenshots.Match(SnapshotFolder(), name, pixels, width, height);
    }

    /// <summary>The Snapshots folder beside this file.</summary>
    private static string SnapshotFolder([CallerFilePath] string file = "") => Path.Combine(Path.GetDirectoryName(file)!, "Snapshots");
}
