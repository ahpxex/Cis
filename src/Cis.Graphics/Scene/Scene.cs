namespace Cis.Graphics;

/// <summary>
/// An immutable display list for one frame, in logical coordinates. Produced by <see cref="DrawingContext"/>
/// and consumed by a renderer.
/// </summary>
public sealed class Scene
{
    private readonly SceneOp[] _ops;
    private readonly int _count;

    internal Scene(SceneOp[] ops, int count, Color background)
    {
        _ops = ops;
        _count = count;
        Background = background;
    }

    public static Scene Empty(Color background) => new([], 0, background);

    /// <summary>The color the target is cleared to before drawing.</summary>
    public Color Background { get; }

    public ReadOnlySpan<SceneOp> Ops => _ops.AsSpan(0, _count);

    public int Count => _count;
}
