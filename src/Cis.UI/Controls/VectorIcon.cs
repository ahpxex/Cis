using System.Numerics;
using Cis.Graphics;
using Path = Cis.Graphics.Path;

namespace Cis.UI;

/// <summary>
/// An icon drawn from paths on a square grid (16 units across unless given), scaled to the size it is shown at and drawn
/// in one brush: the text color around it, as <see cref="Icon"/> draws it. Lines are stroked with round ends and joins.
/// Immutable, so one icon is shared by every element showing it, on any thread.
/// </summary>
/// <remarks>
/// A stroke keeps to about a point and a half at the sizes icons sit beside text (16 points and below), and grows with
/// the icon past that, so a large icon isn't drawn in hairlines. The built-in icons are in <see cref="Icons"/>; an app
/// makes its own from SVG path data, drawn on the same grid: <c>new VectorIcon(IconPart.Stroke("M3 8h10"))</c>.
/// </remarks>
public sealed class VectorIcon
{
    private readonly IconPart[] _parts;

    /// <summary>An icon on a 16 by 16 grid.</summary>
    public VectorIcon(params IconPart[] parts)
        : this(16, parts)
    {
    }

    /// <param name="gridSize">How many units the grid the parts are drawn on is across.</param>
    /// <param name="parts">The parts, drawn in order.</param>
    public VectorIcon(float gridSize, params IconPart[] parts)
    {
        if (!(gridSize > 0 && float.IsFinite(gridSize))) throw new ArgumentOutOfRangeException(nameof(gridSize), gridSize, "A grid size is positive and finite.");
        ArgumentNullException.ThrowIfNull(parts);
        foreach (var part in parts)
        {
            if (part.Path is null) throw new ArgumentException("A part has no path; make parts with IconPart.Stroke or IconPart.Fill.", nameof(parts));
        }
        GridSize = gridSize;
        _parts = [.. parts];
    }

    /// <summary>An icon on a 16 by 16 grid, stroked along <paramref name="pathData"/> (SVG path data).</summary>
    public static VectorIcon Stroked(string pathData) => new(IconPart.Stroke(pathData));

    /// <summary>How many units the grid is across.</summary>
    public float GridSize { get; }

    /// <summary>The parts, drawn in order.</summary>
    public ReadOnlySpan<IconPart> Parts => _parts;

    /// <summary>Draws the icon as large as fits <paramref name="area"/>, centered in it, in <paramref name="brush"/>.</summary>
    public void Draw(DrawingContext context, Rect area, Brush brush)
    {
        ArgumentNullException.ThrowIfNull(context);
        var size = MathF.Min(area.Width, area.Height);
        if (!(size > 0)) return;
        var scale = size / GridSize;
        var origin = new Point(area.X + ((area.Width - size) / 2), area.Y + ((area.Height - size) / 2));
        using var _ = context.PushTransform(Matrix3x2.CreateScale(scale) * Matrix3x2.CreateTranslation(origin.X, origin.Y));
        // In grid units: a point and a half while the grid is drawn at a point a unit or less, then growing with it.
        var width = MathF.Max(1.25f * GridSize / 16, 1.5f / scale);
        foreach (var part in _parts)
        {
            if (part.IsFilled) context.FillPath(part.Path, brush);
            else context.StrokePath(part.Path, new StrokeStyle(width * part.Weight, LineCap.Round, LineJoin.Round), brush);
        }
    }
}

/// <summary>A part of a <see cref="VectorIcon"/>: a path stroked or filled.</summary>
public readonly record struct IconPart
{
    private IconPart(Path path, bool filled, float weight)
    {
        Path = path;
        IsFilled = filled;
        Weight = weight;
    }

    /// <summary>The path, in the icon's grid units.</summary>
    public Path Path { get; }

    /// <summary>Whether the path is filled rather than stroked.</summary>
    public bool IsFilled { get; }

    /// <summary>A stroke's width relative to the icon's line width (1 for all its lines alike).</summary>
    public float Weight { get; }

    /// <summary>A path stroked along <paramref name="pathData"/> (SVG path data), <paramref name="weight"/> times the icon's line width.</summary>
    public static IconPart Stroke(string pathData, float weight = 1) => Stroke(Path.Parse(pathData), weight);

    /// <summary>A path stroked along <paramref name="path"/>, <paramref name="weight"/> times the icon's line width.</summary>
    public static IconPart Stroke(Path path, float weight = 1)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (!(weight > 0 && float.IsFinite(weight))) throw new ArgumentOutOfRangeException(nameof(weight), weight, "A weight is positive and finite.");
        return new(path, false, weight);
    }

    /// <summary>A path filled inside <paramref name="pathData"/> (SVG path data).</summary>
    public static IconPart Fill(string pathData) => Fill(Path.Parse(pathData));

    /// <summary>A path filled inside <paramref name="path"/>.</summary>
    public static IconPart Fill(Path path)
    {
        ArgumentNullException.ThrowIfNull(path);
        return new(path, true, 1);
    }
}
