using Cis.Graphics;
using Cis.Interop.Linux;
using Cis.Rendering.Software;

namespace Cis.Platform.Linux;

/// <summary>
/// The shadow around a window that draws its own frame: eight surfaces of the shadow's under the window's
/// (<c>wl_subsurface</c>), the corners and the edges between them, all showing parts of one small picture of it, the
/// edges' stretched along the window (<c>wp_viewport</c>).
/// </summary>
/// <remarks>
/// <para>
/// The window's own surface stays the view alone, so its frames, the pointer's positions on it and what is captured of
/// it know nothing of the shadow, and a window resized moves the pieces without drawing any of it again. The pieces
/// take no input: a press on the shadow is one on what is behind it.
/// </para>
/// <para>
/// They are synchronized with the window's surface: what is set here shows with the window's next commit, the frame of
/// the size it was set for. Everything runs on the UI thread, while the render thread, which commits, is idle.
/// </para>
/// </remarks>
internal sealed unsafe class WindowShadow : IDisposable
{
    /// <summary>What the shadow looks like.</summary>
    [Flags]
    public enum Style
    {
        /// <summary>A window that isn't the active one: a lighter shadow.</summary>
        Inactive = 0,
        Active = 1,

        /// <summary>The user asks for more contrast: a dark line around the window.</summary>
        HighContrast = 2,
    }

    /// <summary>How far the shadow reaches out of the window, in logical units: three standard deviations of its widest blur, and its spread.</summary>
    internal const int Margin = 28;

    /// <summary>How far along an edge from a corner the shadow still changes, in logical units: the corner's radius and the blur's reach.</summary>
    internal const int Corner = 44;

    // How much of the edge between two corners the picture has.
    private const int Middle = 4;

    private readonly WaylandConnection _wayland;
    private readonly Piece[] _pieces = new Piece[8];
    private readonly Dictionary<Key, ShmBuffer> _pictures = [];
    // Pictures shown until the window's next commit, which the compositor may read until then.
    private readonly List<ShmBuffer> _retired = [];
    private Key? _shown;
    private (int Width, int Height) _around;
    // How opaque it is shown, and the objects that tell the compositor, one a piece, made when it first isn't opaque.
    private float _opacity = 1;
    private nint[]? _alphas;

    /// <summary>Makes the shadow of the window of <paramref name="surface"/>, not shown yet.</summary>
    public WindowShadow(WaylandConnection wayland, nint surface)
    {
        _wayland = wayland;
        var none = WlCompositor.CreateRegion(wayland.Compositor);
        for (var i = 0; i < _pieces.Length; i++)
        {
            var piece = WlCompositor.CreateSurface(wayland.Compositor);
            var sub = WlSubcompositor.GetSubsurface(wayland.Subcompositor, piece, surface);
            WlSubsurface.PlaceBelow(sub, surface);
            WlSurface.SetInputRegion(piece, none);
            _pieces[i] = new Piece(piece, sub, WpViewporter.GetViewport(wayland.Viewporter, piece));
        }
        WlRegion.Destroy(none);
    }

    /// <summary>Whether the compositor has what a shadow is made of.</summary>
    public static bool IsAvailable(WaylandConnection wayland) => wayland.Subcompositor != 0 && wayland.Viewporter != 0;

    /// <summary>Shows it around a window of <paramref name="width"/> by <paramref name="height"/> logical units, as opaque as the window, with the window's next commit.</summary>
    public void Show(int width, int height, float scale, Style style, float opacity)
    {
        SetOpacity(opacity);
        var key = new Key(PictureSide(width), PictureSide(height), scale, style);
        if (_shown == key && _around == (width, height)) return;
        var picture = PictureOf(key);
        for (var i = 0; i < _pieces.Length; i++)
        {
            var (at, source) = Slice(i, width, height, key);
            var piece = _pieces[i];
            if (at.IsEmpty)
            {
                // A window too small to have an edge between its corners.
                WlSurface.Attach(piece.Surface, 0, 0, 0);
                WlSurface.Commit(piece.Surface);
                continue;
            }
            WlSubsurface.SetPosition(piece.Subsurface, (int)at.X, (int)at.Y);
            WpViewport.SetDestination(piece.Viewport, (int)at.Width, (int)at.Height);
            // Within the picture whatever its size was rounded to: reaching out of it is a protocol error.
            var (left, top) = (Math.Min(source.X * scale, picture.Width - 1), Math.Min(source.Y * scale, picture.Height - 1));
            WpViewport.SetSource(piece.Viewport, left, top, Math.Min(source.Width * scale, picture.Width - left), Math.Min(source.Height * scale, picture.Height - top));
            WlSurface.Attach(piece.Surface, picture.Proxy, 0, 0);
            WlSurface.DamageBuffer(piece.Surface, 0, 0, picture.Width, picture.Height);
            WlSurface.Commit(piece.Surface);
        }
        _shown = key;
        _around = (width, height);
    }

    private void SetOpacity(float opacity)
    {
        if (opacity == _opacity) return;
        _opacity = opacity;
        _alphas ??= Array.ConvertAll(_pieces, piece => WpAlphaModifierV1.GetSurface(_wayland.AlphaModifier, piece.Surface));
        for (var i = 0; i < _pieces.Length; i++)
        {
            WpAlphaModifierSurfaceV1.SetMultiplier(_alphas[i], LinuxView.AlphaFactor(opacity));
            WlSurface.Commit(_pieces[i].Surface);
        }
    }

    /// <summary>Takes it away with the window's next commit.</summary>
    public void Hide()
    {
        if (_shown is null) return;
        foreach (var piece in _pieces)
        {
            WlSurface.Attach(piece.Surface, 0, 0, 0);
            WlSurface.Commit(piece.Surface);
        }
        _shown = null;
    }

    /// <summary>
    /// Where piece <paramref name="index"/> goes, from the window's corner, and the part of the picture it shows, both
    /// in logical units: row by row, without the middle one, which is the window. Empty for an edge the window has none of.
    /// </summary>
    internal static (Rect At, Rect Source) Slice(int index, int width, int height, in Key picture)
    {
        var cell = index < 4 ? index : index + 1;
        var (x, sourceX, wide, sourceWide) = Span(cell % 3, width, picture.Width);
        var (y, sourceY, high, sourceHigh) = Span(cell / 3, height, picture.Height);
        return wide <= 0 || high <= 0 ? default : (new Rect(x, y, wide, high), new Rect(sourceX, sourceY, sourceWide, sourceHigh));

        static (int At, int Source, int Length, int SourceLength) Span(int part, int side, int pictureSide)
        {
            // A side shorter than its two corners is the picture's own, cut in half.
            var first = Math.Min(Corner, side / 2);
            var last = Math.Min(Corner, side - first);
            return part switch
            {
                0 => (-Margin, 0, Margin + first, Margin + first),
                1 => (first, Margin + first, side - first - last, pictureSide - first - last),
                _ => (side - last, Margin + pictureSide - last, last + Margin, last + Margin),
            };
        }
    }

    /// <summary>The side of the window in the picture for one of <paramref name="side"/>: long enough for its corners, whatever is between them.</summary>
    internal static int PictureSide(int side) => Math.Min(side, (2 * Corner) + Middle);

    /// <summary>Draws the shadow of a window as <paramref name="context"/>'s, its corner <see cref="Margin"/> from the picture's: those of GNOME's own windows (libadwaita's).</summary>
    internal static void Draw(DrawingContext context, in Key key)
    {
        var window = new Rect(Margin, Margin, key.Width, key.Height);
        var active = (key.Style & Style.Active) != 0;
        if (active)
        {
            Shadow(blur: 14, spread: 5, opacity: 0.15f);
            Shadow(blur: 5, spread: 2, opacity: 0.10f);
        }
        else
        {
            Shadow(blur: 10, spread: 5, opacity: 0.08f);
        }
        Shadow(blur: 0, spread: 1, opacity: (key.Style & Style.HighContrast) != 0 ? 0.80f : 0.05f);

        void Shadow(float blur, float spread, float opacity) =>
            context.DrawBoxShadow(window, LinuxView.CornerRadius, new BoxShadow(Colors.Black.WithAlpha(opacity), 0, 0, blur, spread), outsideOnly: true);
    }

    private ShmBuffer PictureOf(in Key key)
    {
        foreach (var old in _retired) old.Dispose();
        _retired.Clear();
        if (_pictures.TryGetValue(key, out var known)) return known;
        // The picture of the other style of the same window stays, for when it is next (in)active; any other's goes.
        foreach (var other in _pictures.Keys.ToArray())
        {
            if ((other.Width, other.Height, other.Scale) == (key.Width, key.Height, key.Scale)) continue;
            _pictures.Remove(other, out var old);
            _retired.Add(old!);
        }
        var context = new DrawingContext();
        Draw(context, key);
        var scene = new Scene();
        context.FinishScene(scene, Colors.Transparent);
        using var renderer = new SoftwareRenderer();
        renderer.Render(scene, new Size(key.Width + (2 * Margin), key.Height + (2 * Margin)), key.Scale, null);
        var picture = ShmBuffer.Create(_wayland.Shm, renderer.PixelWidth, renderer.PixelHeight);
        renderer.Pixels.CopyTo(new Span<byte>((void*)picture.Memory, renderer.PixelWidth * renderer.PixelHeight * 4));
        return _pictures[key] = picture;
    }

    public void Dispose()
    {
        foreach (var alpha in _alphas ?? []) WpAlphaModifierSurfaceV1.Destroy(alpha);
        foreach (var piece in _pieces)
        {
            WpViewport.Destroy(piece.Viewport);
            WlSubsurface.Destroy(piece.Subsurface);
            WlSurface.Destroy(piece.Surface);
        }
        foreach (var picture in _pictures.Values) picture.Dispose();
        foreach (var picture in _retired) picture.Dispose();
        _pictures.Clear();
        _retired.Clear();
    }

    /// <summary>What a picture is of: the window's sides in it, the scale it is drawn at, and its look.</summary>
    internal readonly record struct Key(int Width, int Height, float Scale, Style Style);

    private readonly record struct Piece(nint Surface, nint Subsurface, nint Viewport);
}
