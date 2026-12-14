using Cis.Graphics;

namespace Cis.Testing;

/// <summary>
/// A stream of pictures drawn as a window draws a video: each frame a new opaque gray picture is written into a
/// <see cref="VideoSurface"/>, the newest taken and drawn into <see cref="Damage"/>, and the one drawn before let go to
/// the recycler; the frames alternate between two scenes, as a window's do.
/// </summary>
public sealed class VideoPlayback
{
    /// <summary>The window's size.</summary>
    public static readonly Size Size = new(60, 40);

    /// <summary>Where the picture is drawn: the only part of the window that changes.</summary>
    public static readonly Rect Damage = new(10, 5, 40, 30);

    private readonly VideoSurface _surface = new();
    private readonly Recycler _recycler = new();
    private readonly DrawingContext _context;
    private readonly Scene[] _scenes = [new(), new()];
    private readonly int _width;
    private readonly int _height;
    private VideoFrame? _drawn;
    private int _frames;
    private byte _value = 40;

    /// <param name="width">The pictures' width in pixels.</param>
    /// <param name="height">The pictures' height in pixels.</param>
    public VideoPlayback(int width = 80, int height = 60)
    {
        _width = width;
        _height = height;
        _context = new DrawingContext(_recycler);
    }

    /// <summary>The surface the pictures are written into.</summary>
    public VideoSurface Surface => _surface;

    /// <summary>Writes the next picture and records the frame that draws it; returns the scene and the picture's gray level.</summary>
    public (Scene Scene, byte Value) Next()
    {
        _value = (byte)(_value + 17);
        _surface.Write(_width, _height, _value, static (pixels, v) =>
        {
            pixels.Fill(v);
            for (var i = 3; i < pixels.Length; i += 4) pixels[i] = 255;
        });
        _recycler.NextFrame();
        var next = _surface.Acquire()!;
        if (_drawn is not null) _context.Release(_drawn);
        _drawn = next;
        _context.FillRectangle(new Rect(Point.Zero, Size), Colors.White);
        _context.DrawVideoFrame(next, Damage);
        var scene = _scenes[_frames++ & 1];
        _context.FinishScene(scene, Colors.White);
        return (scene, _value);
    }
}
