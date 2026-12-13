using System.Numerics;

namespace Cis.Graphics;

/// <summary>
/// Contours of points, open or closed, kept in buffers that are reused: flattening (<see cref="Flattener"/>) and
/// stroking (<see cref="Stroker"/>) write into one, and clearing it keeps the buffers, so building the same shape again
/// allocates nothing once they have grown to its size.
/// </summary>
public sealed class Contours
{
    private Point[] _points = new Point[64];
    private (int Start, int Count, bool Closed)[] _contours = new (int, int, bool)[8];
    private int _pointCount;
    private int _contourCount;
    // Where the contour being built starts, or -1 when none is.
    private int _open = -1;

    /// <summary>How many contours there are (not counting one being built).</summary>
    public int Count => _contourCount;

    /// <summary>The points of contour <paramref name="index"/>.</summary>
    public ReadOnlySpan<Point> this[int index]
    {
        get
        {
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)index, (uint)_contourCount, nameof(index));
            var (start, count, _) = _contours[index];
            return _points.AsSpan(start, count);
        }
    }

    /// <summary>Whether contour <paramref name="index"/> joins its last point to its first.</summary>
    public bool IsClosed(int index)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)index, (uint)_contourCount, nameof(index));
        return _contours[index].Closed;
    }

    /// <summary>Removes every contour, keeping the buffers.</summary>
    public void Clear()
    {
        _pointCount = 0;
        _contourCount = 0;
        _open = -1;
    }

    /// <summary>Starts a contour (ending one being built, open).</summary>
    public void Begin()
    {
        if (_open >= 0) End(false);
        _open = _pointCount;
    }

    /// <summary>Adds a point to the contour being built, starting one if none is.</summary>
    public void Add(Point point)
    {
        if (_open < 0) _open = _pointCount;
        if (_pointCount == _points.Length) Array.Resize(ref _points, _points.Length * 2);
        _points[_pointCount++] = point;
    }

    /// <summary>The last point added to the contour being built; only while it has one.</summary>
    public Point Last => _open >= 0 && _pointCount > _open ? _points[_pointCount - 1] : throw new InvalidOperationException("No contour is being built.");

    /// <summary>The points of the contour being built so far.</summary>
    public int OpenCount => _open < 0 ? 0 : _pointCount - _open;

    /// <summary>
    /// Ends the contour being built. One of fewer than <paramref name="least"/> points is dropped, and nothing is ended
    /// when none is being built.
    /// </summary>
    public void End(bool closed, int least = 1)
    {
        if (_open < 0) return;
        var count = _pointCount - _open;
        if (count < least)
        {
            _pointCount = _open;
        }
        else
        {
            if (_contourCount == _contours.Length) Array.Resize(ref _contours, _contours.Length * 2);
            _contours[_contourCount++] = (_open, count, closed);
        }
        _open = -1;
    }

    /// <summary>Removes the last point of the contour being built.</summary>
    public void RemoveLast()
    {
        if (OpenCount == 0) throw new InvalidOperationException("The contour being built has no point.");
        _pointCount--;
    }

    /// <summary>Reverses the points of the contour being built.</summary>
    internal void ReverseOpen()
    {
        if (_open >= 0) _points.AsSpan(_open, _pointCount - _open).Reverse();
    }

    /// <summary>The points of the contour being built.</summary>
    internal ReadOnlySpan<Point> Open => _open < 0 ? default : _points.AsSpan(_open, _pointCount - _open);

    /// <summary>Maps every point of the ended contours through <paramref name="transform"/>.</summary>
    public void Transform(Matrix3x2 transform)
    {
        var end = _contourCount == 0 ? 0 : _contours[_contourCount - 1].Start + _contours[_contourCount - 1].Count;
        for (var i = 0; i < end; i++) _points[i] = _points[i].Transform(transform);
    }

    /// <summary>The smallest rectangle holding every point of the ended contours, or null when there is none.</summary>
    public Rect? Bounds()
    {
        float l = float.MaxValue, t = float.MaxValue, r = float.MinValue, b = float.MinValue;
        for (var c = 0; c < _contourCount; c++)
        {
            foreach (var p in this[c])
            {
                l = MathF.Min(l, p.X);
                t = MathF.Min(t, p.Y);
                r = MathF.Max(r, p.X);
                b = MathF.Max(b, p.Y);
            }
        }
        return l > r || t > b ? null : Rect.FromLTRB(l, t, r, b);
    }
}
