using Cis.Graphics;
using Cis.UI;
using static Cis.Gallery.Components;
using static Cis.UI.Markup;

namespace Cis.Gallery;

/// <summary>Images: a bitmap placed in the room it is given by each way of stretching it, and at its own size.</summary>
public static class ImagePage
{
    /// <summary>
    /// The pixels per point the page's bitmaps are made for: a Retina display's, which a display of scale 1 shows at
    /// half their pixels, the least an image draws at without aliasing.
    /// </summary>
    private const float Density = 2;

    private static readonly float[] s_sizes = [16, 32, 64, 128];

    /// <summary>
    /// The app's icon (1024 pixels square) shrunk to each size the page shows it at, by averaging the exact area each
    /// pixel covers: drawn at its own size, a large bitmap aliases, and takes longer to draw. Made once, the first time
    /// the page shows; an app with images of its own makes them off the UI thread, as the Books sample does.
    /// </summary>
    private static readonly Lazy<Dictionary<float, Bitmap>> s_icons = new(() =>
    {
        var icon = AppIcon.Load();
        return s_sizes.ToDictionary(size => size, size => BitmapScaler.Downscale(icon, (int)(size * Density), (int)(size * Density)));
    });

    public static void Build() =>
        Page(GalleryPage.Image, () =>
        {
            var icons = s_icons.Value;
            Example("Stretching", () =>
            {
                Note("The app's icon, 128 points square, in a box twice as wide as it is tall, placed each way:");
                Variants(() =>
                {
                    foreach (var (stretch, caption) in new[]
                    {
                        (Stretch.Uniform, "Uniform: all of it, as large as fits"),
                        (Stretch.UniformToFill, "Uniform to fill: the box covered, cut"),
                        (Stretch.Fill, "Fill: the box's shape, distorted"),
                        (Stretch.None, "None: its own size, cut"),
                    })
                    {
                        Variant(caption, () =>
                            Box(width: 160, height: 80, cornerRadius: 6, clipToBounds: true, background: Themed(t => t.ControlFill), content: () =>
                                Image(icons[128], stretch: stretch, density: Density, accessibilityLabel: "The app's icon")));
                    }
                });
            });
            Example("Sizes", () =>
                Variants(() =>
                {
                    foreach (var size in s_sizes)
                    {
                        // Its own size: the bitmap's pixels over its density.
                        Variant($"{size:0} points", () => Image(icons[size], density: Density, accessibilityLabel: $"The app's icon at {size:0} points"));
                    }
                }));
            Keyboard(("Tab", "Passes images by: they can't take the keyboard."));
            ScreenReader("An image given a name reads as an image of that name; one without is decoration and isn't read.");
        });
}
