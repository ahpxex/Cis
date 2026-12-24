using System.Globalization;
using Cis.Graphics;
using Cis.Reactive;
using Cis.UI;
using static Cis.Gallery.Components;
using static Cis.UI.Markup;

namespace Cis.Gallery;

/// <summary>
/// Images: a bitmap placed in the room it is given by each way of stretching it, and at its own size; an SVG at several
/// sizes, and an animated picture the user can stop.
/// </summary>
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

    /// <summary>A lighthouse at dusk, as a drawing program would write it: gradients, a clip, a curve, strokes.</summary>
    private static readonly Lazy<SvgImage> s_drawing = new(() => SvgImage.Parse("""
        <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 48 48">
          <title>A lighthouse at dusk</title>
          <defs>
            <linearGradient id="sky" x2="0" y2="1"><stop stop-color="#2b3a67"/><stop offset="1" stop-color="#f2a65a"/></linearGradient>
            <linearGradient id="beam" x1="1" x2="0"><stop stop-color="#fff3c4" stop-opacity=".9"/><stop offset="1" stop-color="#fff3c4" stop-opacity="0"/></linearGradient>
            <clipPath id="frame"><rect width="48" height="48" rx="9"/></clipPath>
          </defs>
          <g clip-path="url(#frame)">
            <rect width="48" height="48" fill="url(#sky)"/>
            <path d="M30 14 0 6v16z" fill="url(#beam)"/>
            <path d="M0 37c6-3 10 2 16 0s10-3 16 0 10 2 16-1v12H0z" fill="#1d5c7a"/>
            <path d="M0 42c7-2 11 2 17 0s12-2 17 0 9 1 14-1v7H0z" fill="#16465f"/>
            <path d="M22 40 28 18h6l6 22z" fill="#fbfaf7"/>
            <path d="M26.4 24h9.2l1.4 5H25zM23.6 34h14.8l1.4 5H22.2z" fill="#d8443c"/>
            <rect x="28" y="11.5" width="6" height="6" fill="#ffe08a"/>
            <path d="M26.5 18h9M31 11.5v6M27 11.5h8L31 7z" fill="#33384d" stroke="#33384d" stroke-linejoin="round"/>
          </g>
        </svg>
        """));

    /// <summary>A planet going round a star, 30 frames of 50 ms, for ever (<c>Cis.Generators sample-animation</c>).</summary>
    private static readonly Lazy<AnimatedBitmap> s_orbit = new(() =>
    {
        using var stream = typeof(ImagePage).Assembly.GetManifestResourceStream("orbit.png")
            ?? throw new InvalidOperationException("The animated picture isn't built into the app (Assets/orbit.png).");
        var png = new byte[stream.Length];
        stream.ReadExactly(png);
        return AnimatedBitmap.Decode(png);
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
            Example("Drawings", () =>
            {
                Note("One SVG, drawn from its shapes at each size, so its edges are as sharp at the largest as at the smallest:");
                Variants(() =>
                {
                    foreach (var size in new[] { 24f, 48, 96, 160 })
                    {
                        Variant($"{size:0} points", () =>
                            Image(s_drawing.Value, width: size, accessibilityLabel: string.Create(CultureInfo.InvariantCulture, $"A lighthouse at {size:0} points")));
                    }
                });
            });
            Example("Animation", () =>
            {
                // Until the user says, it plays unless they asked the system for less motion.
                var playback = new Signal<ImagePlayback>(ImagePlayback.Automatic);
                var window = UseWindow();
                var plays = new Computed<bool>(() => playback.Value == ImagePlayback.Playing || (playback.Value == ImagePlayback.Automatic && !window.ReducesMotion));
                StackPanel(orientation: Orientation.Horizontal, spacing: 24, content: () =>
                {
                    Image(s_orbit.Value, density: Density, playback: playback, accessibilityLabel: "A planet going round a star");
                    Button(Bind(() => plays.Value ? "Pause" : "Play"), verticalAlignment: Alignment.Center, onClick: () => playback.Value = plays.Peek() ? ImagePlayback.Paused : ImagePlayback.Playing);
                });
                Note("GIF, animated PNG and WebP play while they are in view, each frame for its own time.");
            });
            Keyboard(("Tab", "Passes images by: they can't take the keyboard."));
            ScreenReader("An image given a name reads as an image of that name, and an SVG without one as its own title; any other without is decoration and isn't read.");
        });
}
