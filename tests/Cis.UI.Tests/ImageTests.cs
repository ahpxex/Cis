using Cis.Graphics;
using Cis.Platform;
using Cis.Platform.Headless;
using Cis.Reactive;
using Cis.Testing;
using static Cis.UI.Markup;

namespace Cis.UI.Tests;

/// <summary>How an image sizes itself and its bitmap, what it redraws when the bitmap changes, and how it reads.</summary>
public class ImageTests
{
    /// <summary>
    /// A bitmap whose quarters are red, green, blue and white, with a black pixel at each corner, so a picture shows
    /// which part of it was drawn where.
    /// </summary>
    private static Bitmap Quarters(int width, int height)
    {
        var pixels = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var (r, g, b) = (x < width / 2, y < height / 2) switch
                {
                    (true, true) => (255, 0, 0),
                    (false, true) => (0, 160, 0),
                    (true, false) => (0, 0, 255),
                    _ => (255, 255, 255),
                };
                if ((x == 0 || x == width - 1) && (y == 0 || y == height - 1)) (r, g, b) = (0, 0, 0);
                var i = ((y * width) + x) * 4;
                (pixels[i], pixels[i + 1], pixels[i + 2], pixels[i + 3]) = ((byte)r, (byte)g, (byte)b, 255);
            }
        }
        return new Bitmap(width, height, pixels);
    }

    private static Image Placed(Bitmap? source, Stretch stretch = Stretch.Uniform, float? width = null, float? height = null) => new()
    {
        Source = source,
        Stretch = stretch,
        Width = width ?? float.NaN,
        Height = height ?? float.NaN,
        HorizontalAlignment = Alignment.Start,
        VerticalAlignment = Alignment.Start,
    };

    [Fact]
    public void An_image_asks_for_its_pixels_over_its_density_and_fits_them_to_a_size_it_is_given()
    {
        var bitmap = Quarters(80, 40);
        var plain = Placed(bitmap);
        var dense = Placed(bitmap);
        dense.Density = 2;
        var empty = Placed(null);
        var wide = Placed(bitmap, width: 200);
        var fixedBox = Placed(bitmap, width: 50, height: 50);
        var filled = Placed(bitmap, Stretch.UniformToFill, width: 60);
        var root = new StackPanel { plain, dense, empty, wide, fixedBox, filled };
        using var ui = new UIHarness(root, new Size(400, 600));
        ui.Frames();

        Assert.Equal(new Size(80, 40), plain.Bounds.Size);
        Assert.Equal(new Size(40, 20), dense.Bounds.Size);
        Assert.Equal(Size.Zero, empty.Bounds.Size);
        Assert.Equal(new Size(200, 100), wide.Bounds.Size);
        Assert.Equal(new Size(50, 50), fixedBox.Bounds.Size);
        Assert.Equal(new Size(60, 30), filled.Bounds.Size);

        // In a column narrower than the bitmap, a uniform image keeps its proportions; at its own size it is cut.
        var narrow = Placed(bitmap);
        var uncut = Placed(bitmap, Stretch.None);
        var column = new StackPanel { narrow, uncut };
        column.Width = 40;
        column.HorizontalAlignment = Alignment.Start;
        ui.Window.Content = column;
        ui.Frames();
        Assert.Equal(new Size(40, 20), narrow.Bounds.Size);
        Assert.Equal(new Size(40, 40), uncut.Bounds.Size);
    }

    [Fact]
    public void Each_stretch_draws_the_part_of_the_bitmap_it_shows_and_nothing_past_the_image()
    {
        var bitmap = Quarters(80, 40);
        var content = new Rect(10, 10, 40, 40);
        var whole = new Rect(0, 0, 80, 40);

        // Whole, letterboxed and centered.
        Assert.Equal((new Rect(10, 20, 40, 20), whole), Placed(bitmap).Placement(bitmap, content));
        // Stretched over the whole space.
        Assert.Equal((content, whole), Placed(bitmap, Stretch.Fill).Placement(bitmap, content));
        // Covering it: scaled to 80 × 40 → its middle 40 × 40 pixels fill the space.
        Assert.Equal((content, new Rect(20, 0, 40, 40)), Placed(bitmap, Stretch.UniformToFill).Placement(bitmap, content));
        // At its own size, centered: the middle 40 pixels across, all 40 down.
        Assert.Equal((new Rect(10, 10, 40, 40), new Rect(20, 0, 40, 40)), Placed(bitmap, Stretch.None).Placement(bitmap, content));
        // At its own size in a larger space: whole, centered, not stretched.
        Assert.Equal((new Rect(10, 30, 80, 40), whole), Placed(bitmap, Stretch.None).Placement(bitmap, new Rect(0, 0, 100, 100)));
        // A denser bitmap is half the size at its own size.
        var dense = Placed(bitmap, Stretch.None);
        dense.Density = 2;
        Assert.Equal((new Rect(30, 40, 40, 20), whole), dense.Placement(bitmap, new Rect(0, 0, 100, 100)));
    }

    [Fact]
    public void A_new_bitmap_of_the_same_size_redraws_the_image_alone_and_one_of_another_size_lays_it_out_again()
    {
        var source = new Signal<Bitmap?>(Quarters(20, 10));
        Image? image = null;
        Label? after = null;
        using var ui = new UIHarness(Window("Test", size: new Size(200, 100), content: () =>
            StackPanel(content: () =>
            {
                image = Image(source, stretch: Stretch.None, horizontalAlignment: Alignment.Start);
                after = Label("after", horizontalAlignment: Alignment.Start);
            })));
        ui.Frames();
        Assert.Equal(new Rect(0, 0, 20, 10), image!.BoundsInWindow);
        var labelAt = after!.BoundsInWindow;

        source.Value = Quarters(20, 10);
        Assert.Equal(1, ui.Frames());
        Assert.Equal(new Rect(0, 0, 20, 10), ui.View.LastDamage);

        source.Value = Quarters(30, 30);
        ui.Frames();
        Assert.Equal(new Rect(0, 0, 30, 30), image.BoundsInWindow);
        Assert.Equal(labelAt.Y + 20, after.BoundsInWindow.Y);

        source.Value = null;
        ui.Frames();
        Assert.Equal(0, image.BoundsInWindow.Height);
    }

    [Fact]
    public void An_image_reads_as_an_image_named_by_its_label()
    {
        using var ui = new UIHarness(Window("Test", size: new Size(200, 100), content: () =>
            StackPanel(content: () =>
            {
                Image(Quarters(20, 10), accessibilityLabel: "Cover of Moby-Dick");
                Image(Quarters(20, 10), accessibilityHidden: true);
            })));
        ui.Frames();
        var nodes = new List<IAccessibilityNode>();
        ui.View.Accessibility!.GetChildren(nodes);
        var node = Assert.Single(nodes);
        Assert.Equal(AccessibilityRole.Image, node.Role);
        Assert.Equal("Cover of Moby-Dick", node.Label);
    }

    [Fact]
    public void The_four_stretches_draw_the_bitmap_as_they_say()
    {
        var bitmap = Quarters(48, 24);
        using var ui = new UIHarness(Window("Test", size: new Size(260, 80), content: () =>
            StackPanel(orientation: Orientation.Horizontal, spacing: 10, padding: 10, content: () =>
            {
                foreach (var stretch in new[] { Stretch.None, Stretch.Fill, Stretch.Uniform, Stretch.UniformToFill })
                {
                    Image(bitmap, stretch: stretch, width: 50, height: 50, background: Colors.Gray,
                        horizontalAlignment: Alignment.Start, verticalAlignment: Alignment.Start);
                }
            })));
        ui.Frames();
        Snapshot.Match(ui.View.Pixels, ui.View.PixelWidth, ui.View.PixelHeight, "image-stretches");
    }

    /// <summary>A disc on a square whose halves differ, with a title: which part shows where, and sharp edges, are seen.</summary>
    private static SvgImage Badge() => SvgImage.Parse("""
        <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 24 12" width="24" height="12">
          <title>A badge</title>
          <rect width="12" height="12" fill="#c33"/><rect x="12" width="12" height="12" fill="#36c"/>
          <circle cx="12" cy="6" r="5" fill="none" stroke="white" stroke-width="1"/>
          <path d="M1 1 L23 11" stroke="black" stroke-width=".5"/>
        </svg>
        """);

    [Fact]
    public void An_svg_is_drawn_sharp_at_the_size_and_by_the_stretch_it_is_shown_at()
    {
        var badge = Badge();
        using var ui = new UIHarness(Window("Test", size: new Size(460, 120), content: () =>
            StackPanel(orientation: Orientation.Horizontal, spacing: 10, padding: 10, content: () =>
            {
                Image(badge, horizontalAlignment: Alignment.Start, verticalAlignment: Alignment.Start);
                foreach (var stretch in new[] { Stretch.None, Stretch.Fill, Stretch.Uniform, Stretch.UniformToFill })
                {
                    Image(badge, stretch: stretch, width: 90, height: 90, background: Colors.Gray,
                        horizontalAlignment: Alignment.Start, verticalAlignment: Alignment.Start);
                }
            })), new HeadlessOptions { Scale = 2 });
        ui.Frames();
        Snapshot.Match(ui.View.Pixels, ui.View.PixelWidth, ui.View.PixelHeight, "image-svg");
    }

    [Fact]
    public void An_svg_has_the_size_it_says_whatever_the_density_and_reads_as_its_title_without_a_label()
    {
        var source = new Signal<SvgImage?>(Badge());
        Image? image = null;
        using var ui = new UIHarness(Window("Test", size: new Size(200, 100), content: () =>
            image = Image(source, density: 2, horizontalAlignment: Alignment.Start, verticalAlignment: Alignment.Start)));
        ui.Frames();
        Assert.Equal(new Size(24, 12), image!.Bounds.Size);
        var nodes = new List<IAccessibilityNode>();
        ui.View.Accessibility!.GetChildren(nodes);
        var node = Assert.Single(nodes);
        Assert.Equal("A badge", node.Label);
        image.AccessibilityLabel = "New";
        ui.Frames();
        Assert.Equal("New", node.Label);
        image.AccessibilityLabel = null;
        source.Value = null;
        ui.Frames();
        Assert.NotEqual("A badge", node.Label);
    }
}
