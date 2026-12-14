namespace Cis.Graphics;

/// <summary>
/// The root display list of one frame, in logical coordinates, filled by <see cref="DrawingContext.FinishScene"/>
/// and consumed by an <see cref="IRenderer"/>.
/// </summary>
/// <remarks>
/// <para>
/// A scene is reused from frame to frame so steady-state frames do not allocate: its buffer only grows. The root
/// usually holds one <see cref="SceneOpKind.DrawDisplayList"/> per visible element, referencing retained lists.
/// </para>
/// <para>
/// Ownership: the producer must not refill a scene while a renderer is rendering it. A renderer never keeps a scene
/// after <see cref="IRenderer.Render"/> returns, so a producer handing frames to a render thread needs two scenes:
/// one being rendered and one being filled.
/// </para>
/// <para>
/// A scene holds the frames of a <see cref="BitmapPool"/> drawn at its root until it is filled again, which happens
/// only once no renderer reads it.
/// </para>
/// </remarks>
public sealed class Scene
{
    private SceneOp[] _ops = [];
    private int _count;
    private readonly List<Bitmap> _holds = new();

    public ReadOnlySpan<SceneOp> Ops => _ops.AsSpan(0, _count);

    public int Count => _count;

    /// <summary>The color the target is cleared to before drawing.</summary>
    public Color Background { get; private set; }

    internal void Fill(ReadOnlySpan<SceneOp> ops, Color background, List<Bitmap> holds)
    {
        // No renderer reads the scene now: the frames it drew are free of it.
        foreach (var bitmap in _holds) bitmap.ReleaseHold();
        _holds.Clear();
        _holds.AddRange(holds);
        if (_ops.Length < ops.Length) _ops = new SceneOp[Math.Max(ops.Length, _ops.Length * 2)];
        ops.CopyTo(_ops);
        // Drop references left over from a longer previous frame so their payloads can be collected.
        if (_count > ops.Length) Array.Clear(_ops, ops.Length, _count - ops.Length);
        _count = ops.Length;
        Background = background;
    }
}
