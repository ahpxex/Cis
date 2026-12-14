using System.Numerics;

namespace Cis.Graphics;

/// <summary>
/// Records drawing operations into a retained <see cref="DisplayList"/> or into a frame's <see cref="Scene"/>.
/// Coordinates are logical units; state changes (transform, clip, opacity) are pushed and popped and must balance
/// before the recording is finished.
/// </summary>
/// <remarks>
/// A context is meant to be kept and reused: its buffers survive <see cref="FinishDisplayList"/> and
/// <see cref="FinishScene"/>, so recording a frame of the same size again allocates nothing. While recording it
/// tracks conservative bounds of everything drawn, in the coordinates of the recording's root.
/// </remarks>
public sealed class DrawingContext
{
    private SceneOp[] _ops = new SceneOp[64];
    private int _count;
    private readonly Stack<Matrix3x2> _transforms = new();
    private readonly Stack<Rect> _clips = new();
    private GroupState[] _groups = new GroupState[8];
    private int _groupDepth;
    private SceneOpKind[] _nesting = new SceneOpKind[16];
    private int _nestingDepth;
    private Rect _bounds;
    private int _primitiveCount;
    private bool _selfOverlapping;
    // Frames of a BitmapPool drawn in the recording, held until what it is finished into lets go of them.
    private readonly List<Bitmap> _holds = new();

    /// <param name="recycler">
    /// Where display lists and glyph runs the producer no longer draws go to be reused (see <see cref="Recycler"/>);
    /// null to make new ones every time.
    /// </param>
    public DrawingContext(Recycler? recycler = null)
    {
        Recycler = recycler;
        ResetState();
    }

    /// <summary>Where released display lists and glyph runs go to be reused; null when the context makes new ones.</summary>
    public Recycler? Recycler { get; }

    /// <summary>The accumulated transform from the current local space to the recording's root space.</summary>
    public Matrix3x2 CurrentTransform => _transforms.Peek();

    /// <summary>Number of operations recorded so far.</summary>
    public int Count => _count;

    // ---- state -------------------------------------------------------------------------------------------

    public StateScope PushTransform(Matrix3x2 transform)
    {
        Append(new SceneOp { Kind = SceneOpKind.PushTransform, Transform = transform });
        Nest(SceneOpKind.PushTransform);
        _transforms.Push(transform * _transforms.Peek());
        return new StateScope(this, SceneOpKind.PopTransform);
    }

    public StateScope PushTranslate(float dx, float dy) => PushTransform(Matrix3x2.CreateTranslation(dx, dy));

    public void PopTransform()
    {
        Unnest(SceneOpKind.PushTransform);
        _transforms.Pop();
        Append(new SceneOp { Kind = SceneOpKind.PopTransform });
    }

    public StateScope PushClip(Rect rect, CornerRadius radius = default)
    {
        Append(new SceneOp { Kind = SceneOpKind.PushClip, Rect = rect, Radius = radius.ClampTo(rect.Size) });
        Nest(SceneOpKind.PushClip);
        _clips.Push(rect.TransformBounds(CurrentTransform).Intersect(_clips.Peek()));
        return new StateScope(this, SceneOpKind.PopClip);
    }

    public void PopClip()
    {
        Unnest(SceneOpKind.PushClip);
        _clips.Pop();
        Append(new SceneOp { Kind = SceneOpKind.PopClip });
    }

    /// <summary>
    /// Fades everything drawn until the matching pop as one group: overlapping content inside the group does not
    /// show through itself. A group holding a single primitive whose parts do not overlap costs no more than
    /// drawing that primitive with reduced alpha; anything else is composited through an offscreen layer.
    /// </summary>
    public StateScope PushOpacity(float opacity)
    {
        if (_groupDepth == _groups.Length) Array.Resize(ref _groups, _groups.Length * 2);
        _groups[_groupDepth++] = new GroupState(_count, Rect.Empty, 0);
        Append(new SceneOp { Kind = SceneOpKind.PushOpacity, Value = Math.Clamp(opacity, 0, 1) });
        Nest(SceneOpKind.PushOpacity);
        return new StateScope(this, SceneOpKind.PopOpacity);
    }

    /// <summary>Ends the group started by the matching <see cref="PushOpacity"/>.</summary>
    /// <returns>
    /// Whether the group is composited through an offscreen layer (<see cref="SceneOp.RequiresLayer"/>). The two ways
    /// of drawing a group agree only to within rounding, so a compositor that redraws just what changed must redraw
    /// the whole group when this changes, even if nothing in it moved.
    /// </returns>
    public bool PopOpacity()
    {
        Unnest(SceneOpKind.PushOpacity);
        var group = _groups[--_groupDepth];
        // The push was recorded before its content was known: fill in the group's bounds and whether overlapping
        // content inside it actually needs an offscreen layer.
        ref var push = ref _ops[group.PushIndex];
        var overlaps = group.Primitives > 1 || group.SelfOverlapping;
        var layer = overlaps && push.Value < 1;
        push = push with { Rect = group.Bounds, RequiresLayer = layer };
        if (_groupDepth > 0)
        {
            ref var parent = ref _groups[_groupDepth - 1];
            parent.Bounds = parent.Bounds.Union(group.Bounds);
            parent.Primitives += group.Primitives;
            parent.SelfOverlapping |= group.SelfOverlapping;
        }
        Append(new SceneOp { Kind = SceneOpKind.PopOpacity });
        return layer;
    }

    // ---- primitives --------------------------------------------------------------------------------------

    public void FillRectangle(Rect rect, Brush brush, CornerRadius radius = default)
    {
        if (rect.IsEmpty || brush.IsTransparent) return;
        AddPrimitive(new SceneOp { Kind = SceneOpKind.FillRect, Rect = rect, Brush = brush, Radius = radius.ClampTo(rect.Size) }, rect);
    }

    /// <summary>Fills a circle (exactly, via the rounded-rectangle primitive).</summary>
    public void FillCircle(Point center, float radius, Brush brush) =>
        FillRectangle(new Rect(center.X - radius, center.Y - radius, radius * 2, radius * 2), brush, radius);

    /// <summary>Draws a border of <paramref name="width"/> along the inside edge of <paramref name="rect"/>.</summary>
    public void DrawBorder(Rect rect, float width, Brush brush, CornerRadius radius = default)
    {
        if (rect.IsEmpty || width <= 0 || brush.IsTransparent) return;
        AddPrimitive(new SceneOp { Kind = SceneOpKind.StrokeRect, Rect = rect, Brush = brush, Value = width, Radius = radius.ClampTo(rect.Size) }, rect);
    }

    public void DrawCircleOutline(Point center, float radius, float width, Brush brush) =>
        DrawBorder(new Rect(center.X - radius, center.Y - radius, radius * 2, radius * 2), width, brush, radius);

    /// <summary>
    /// Draws the shadow cast by a (rounded) rectangle. Draw it before the shape itself. The blur is a Gaussian with
    /// a standard deviation of half the blur radius (as in CSS); renderers draw it within three standard deviations.
    /// </summary>
    /// <param name="outsideOnly">
    /// Whether to leave out the part of the shadow inside <paramref name="rect"/> (rounded by <paramref name="radius"/>),
    /// as CSS does with an outer shadow: a translucent shape drawn over it, or none, then shows what is behind rather
    /// than the shadow. The shadow is cut by the shape's own antialiased coverage, the same a fill of it has.
    /// </param>
    public void DrawBoxShadow(Rect rect, CornerRadius radius, BoxShadow shadow, bool outsideOnly = false)
    {
        if (!shadow.IsVisible || rect.IsEmpty) return;
        AddPrimitive(
            new SceneOp
            {
                Kind = SceneOpKind.BoxShadow,
                Rect = rect,
                Radius = radius.ClampTo(rect.Size),
                Brush = shadow.Color,
                Value = MathF.Max(0, shadow.Blur),
                Spread = shadow.Spread,
                Offset = new Point(shadow.OffsetX, shadow.OffsetY),
                OutsideOnly = outsideOnly,
            },
            shadow.Extent(rect));
    }

    /// <summary>Draws a straight line segment. A zero-length line draws a dot with round and square caps.</summary>
    public void DrawLine(Point from, Point to, float width, Brush brush, LineCap cap = LineCap.Butt)
    {
        if (width <= 0 || brush.IsTransparent) return;
        AddPrimitive(
            new SceneOp
            {
                Kind = SceneOpKind.Line,
                Rect = new Rect(from.X, from.Y, 0, 0),
                Offset = to,
                Value = width,
                Brush = brush,
                Stroke = new StrokeStyle(width, cap),
            },
            // A square cap's corners lie sqrt(2) half-widths from the endpoint.
            Rect.FromPoints(from, to).Inflate(width * 0.5f * (cap == LineCap.Square ? 1.41421356f : 1f)));
    }

    /// <summary>
    /// Draws a stretch of the edge of the circle around <paramref name="center"/>: <paramref name="width"/> wide,
    /// centered on the circle of <paramref name="radius"/>, from angle <paramref name="startAngle"/> through
    /// <paramref name="sweepAngle"/>. Angles are in radians clockwise from the positive x axis (y points down); a
    /// negative sweep turns the other way, and a whole turn or more draws a ring. The ends are capped as a line's are: a
    /// butt cap ends at the angles, a square one goes on half the width along the circle's tangent, a round one adds a
    /// half disc; a zero sweep draws a dot with those two and nothing with a butt cap. The width is at most the circle's
    /// diameter (a wider one is narrowed to it), so the stroke never reaches past the center. Unlike a path, an arc is drawn
    /// from its numbers each frame, so one whose angles change every frame (a spinner) costs nothing to cache.
    /// </summary>
    public void DrawArc(Point center, float radius, float startAngle, float sweepAngle, float width, Brush brush, LineCap cap = LineCap.Butt)
    {
        if (!(width > 0) || !(radius >= 0) || brush.IsTransparent || !float.IsFinite(startAngle) || !float.IsFinite(sweepAngle)) return;
        if (sweepAngle == 0 && cap == LineCap.Butt) return;
        width = MathF.Min(width, radius * 2);
        if (!(width > 0)) return;
        var circle = new Rect(center.X - radius, center.Y - radius, radius * 2, radius * 2);
        AddPrimitive(
            new SceneOp
            {
                Kind = SceneOpKind.Arc,
                Rect = circle,
                Offset = new Point(startAngle, sweepAngle),
                Value = width,
                Brush = brush,
                Stroke = new StrokeStyle(width, cap),
            },
            // A square cap's far corners lie at most sqrt(2) half-widths outside the circle's bounds.
            circle.Inflate(width * 0.5f * 1.41421356f));
    }

    /// <summary>Fills an arbitrary path. Reuse <see cref="Path"/> instances across frames so their masks stay cached.</summary>
    public void FillPath(Path path, Brush brush)
    {
        if (path.IsEmpty || brush.IsTransparent) return;
        AddPrimitive(new SceneOp { Kind = SceneOpKind.FillPath, Payload = path, Brush = brush, Rect = path.Bounds }, path.Bounds);
    }

    public void StrokePath(Path path, StrokeStyle stroke, Brush brush)
    {
        if (path.IsEmpty || brush.IsTransparent || stroke.Width <= 0) return;
        var bounds = path.Bounds.Inflate(stroke.OutlineReach);
        AddPrimitive(new SceneOp { Kind = SceneOpKind.StrokePath, Payload = path, Brush = brush, Stroke = stroke, Rect = bounds }, bounds);
    }

    /// <summary>Draws glyphs with their baseline origin at <paramref name="origin"/>.</summary>
    /// <remarks>
    /// Under a transform that only scales uniformly and translates, renderers snap each glyph's device position to a
    /// quarter pixel horizontally and a whole pixel vertically, so rasterized glyph masks can be reused (see
    /// <see cref="Rasterization.MaskCache"/>). Other transforms rasterize the outlines exactly where they fall.
    /// <para>
    /// A run whose glyphs draw nothing (a space set in a run of its own, between words in different fonts or scripts)
    /// stays in the scene when it says which text it shows, for what reads the scene's text (a PDF's text layer gets
    /// the space between the words); it covers nothing, so it adds no bounds and counts as no primitive.
    /// </para>
    /// </remarks>
    public void DrawGlyphRun(GlyphRun run, Point origin, Brush brush)
    {
        if (brush.IsTransparent) return;
        var inkless = run.Bounds.IsEmpty;
        if (inkless && run.Text.IsEmpty) return;
        AddPrimitiveInRoot(
            new SceneOp { Kind = SceneOpKind.GlyphRun, Payload = run, Offset = origin, Brush = brush },
            inkless ? Rect.Empty : run.Bounds.Offset(origin).TransformBounds(CurrentTransform),
            inkless ? 0 : 1,
            !inkless && run.HasOverlappingGlyphs);
    }

    /// <summary>Draws (part of) a bitmap scaled into <paramref name="destination"/>.</summary>
    /// <remarks>
    /// Renderers sample the bitmap bilinearly, which suits drawing it at any size down to about half its pixels; drawn
    /// smaller than that it skips pixels and aliases. Shrink such a bitmap to the device size it is drawn at first,
    /// with <see cref="BitmapScaler"/> (which also keeps a smaller bitmap alive).
    /// </remarks>
    /// <exception cref="InvalidOperationException">
    /// <paramref name="bitmap"/> is a frame of a <see cref="BitmapPool"/> that was let go (see there).
    /// </exception>
    public void DrawBitmap(Bitmap bitmap, Rect destination, Rect? source = null, float opacity = 1f)
    {
        ArgumentNullException.ThrowIfNull(bitmap);
        if (destination.IsEmpty || opacity <= 0) return;
        if (bitmap.IsPooled)
        {
            // Held by the list or scene the recording is finished into, until it lets go of it.
            bitmap.Hold();
            _holds.Add(bitmap);
        }
        AddPrimitive(
            new SceneOp
            {
                Kind = SceneOpKind.Bitmap,
                Payload = bitmap,
                Rect = destination,
                SourceRect = source ?? new Rect(0, 0, bitmap.Width, bitmap.Height),
                Value = Math.Clamp(opacity, 0, 1),
            },
            destination);
    }

    /// <summary>
    /// Draws (part of) a picture of a <see cref="VideoSurface"/>, as <see cref="DrawBitmap"/> draws a bitmap. The frame
    /// is one <see cref="VideoSurface.Acquire"/> gave and the producer still holds: let it go with
    /// <see cref="Release(VideoFrame)"/> once it draws a newer one, or nothing, in its place.
    /// </summary>
    public void DrawVideoFrame(VideoFrame frame, Rect destination, Rect? source = null, float opacity = 1f)
    {
        ArgumentNullException.ThrowIfNull(frame);
        if (destination.IsEmpty || opacity <= 0) return;
        AddPrimitive(
            new SceneOp
            {
                Kind = SceneOpKind.VideoFrame,
                Payload = frame,
                Rect = destination,
                SourceRect = source ?? new Rect(0, 0, frame.Width, frame.Height),
                Value = Math.Clamp(opacity, 0, 1),
            },
            destination);
    }

    /// <summary>Draws a retained list with <paramref name="transform"/> applied to it.</summary>
    public void DrawDisplayList(DisplayList list, Matrix3x2 transform)
    {
        if (list.PrimitiveCount == 0) return;
        AddPrimitiveInRoot(
            new SceneOp { Kind = SceneOpKind.DrawDisplayList, Payload = list, Transform = transform },
            list.Bounds.TransformBounds(transform * CurrentTransform),
            list.PrimitiveCount,
            list.SelfOverlapping);
    }

    public void DrawDisplayList(DisplayList list) => DrawDisplayList(list, Matrix3x2.Identity);

    // ---- lifecycle ---------------------------------------------------------------------------------------

    /// <summary>
    /// Returns what was recorded as an immutable list (a recycled one when the <see cref="Recycler"/> has one free)
    /// and resets the context.
    /// </summary>
    public DisplayList FinishDisplayList()
    {
        VerifyBalanced();
        DisplayList list;
        if (_primitiveCount == 0)
        {
            list = DisplayList.Empty;
        }
        else if (Recycler?.TakeDisplayList(_count) is { } reused)
        {
            reused.Refill(_ops.AsSpan(0, _count), _bounds, _primitiveCount, _selfOverlapping);
            list = reused;
        }
        else
        {
            list = new DisplayList(_ops.AsSpan(0, _count).ToArray(), _bounds, _primitiveCount, _selfOverlapping);
        }
        if (_holds.Count > 0)
        {
            list.TakeHolds(_holds);
            _holds.Clear();
        }
        ResetState();
        return list;
    }

    /// <summary>
    /// Hands a list this context recorded, which the producer no longer draws, to the <see cref="Recycler"/> (see
    /// there for when it may). Does nothing without one, or for <see cref="DisplayList.Empty"/>.
    /// </summary>
    public void Release(DisplayList list)
    {
        ArgumentNullException.ThrowIfNull(list);
        Recycler?.Release(list);
    }

    /// <summary>
    /// Makes a glyph run: a recycled one when the <see cref="Recycler"/> has one free.
    /// </summary>
    /// <param name="glyphs">The glyphs; copied, so the caller may reuse its buffer.</param>
    public GlyphRun CreateGlyphRun(IGlyphTypeface typeface, float fontSize, ReadOnlySpan<GlyphPlacement> glyphs) =>
        CreateGlyphRun(typeface, fontSize, glyphs, default, default);

    /// <summary>
    /// Makes a glyph run that also says which text it shows (see <see cref="GlyphRun.Text"/>): a recycled one when the
    /// <see cref="Recycler"/> has one free.
    /// </summary>
    /// <param name="glyphs">The glyphs; copied, so the caller may reuse its buffer.</param>
    /// <param name="text">The text the glyphs show; copied.</param>
    /// <param name="clusters">For each glyph, where in <paramref name="text"/> its cluster starts; copied.</param>
    public GlyphRun CreateGlyphRun(IGlyphTypeface typeface, float fontSize, ReadOnlySpan<GlyphPlacement> glyphs, ReadOnlySpan<char> text, ReadOnlySpan<int> clusters)
    {
        ArgumentNullException.ThrowIfNull(typeface);
        if (Recycler?.TakeGlyphRun(glyphs.Length) is not { } run) return new GlyphRun(typeface, fontSize, glyphs, text, clusters);
        run.Fill(typeface, fontSize, glyphs, text, clusters);
        return run;
    }

    /// <summary>
    /// Hands a glyph run drawn with this context, which the producer no longer draws, to the <see cref="Recycler"/>
    /// (see there for when it may). Does nothing without one.
    /// </summary>
    public void Release(GlyphRun run)
    {
        ArgumentNullException.ThrowIfNull(run);
        Recycler?.Release(run);
    }

    /// <summary>
    /// Lets go of a video frame this context drew (and its producer acquired), which the producer no longer draws: its
    /// surface writes it again once the scenes that may hold it are rendered (see <see cref="Recycler"/>). Without a
    /// recycler the frame is left to the garbage collector and the surface makes another buffer in its place.
    /// </summary>
    public void Release(VideoFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        Recycler?.Release(frame);
    }

    /// <summary>Copies what was recorded into <paramref name="scene"/> (reusing its buffer) and resets the context.</summary>
    public void FinishScene(Scene scene, Color background)
    {
        ArgumentNullException.ThrowIfNull(scene);
        VerifyBalanced();
        scene.Fill(_ops.AsSpan(0, _count), background, _holds);
        _holds.Clear();
        ResetState();
    }

    /// <summary>Discards the current recording, including unbalanced state, e.g. after an exception while drawing.</summary>
    public void Reset() => ResetState();

    private void VerifyBalanced()
    {
        if (_nestingDepth != 0) throw new InvalidOperationException("Unbalanced Push/Pop operations in the drawing context.");
    }

    private void Nest(SceneOpKind push)
    {
        if (_nestingDepth == _nesting.Length) Array.Resize(ref _nesting, _nesting.Length * 2);
        _nesting[_nestingDepth++] = push;
    }

    /// <summary>
    /// Pops must match the innermost push, so state forms a proper tree: renderers can then give an opacity layer
    /// its own clip and transform state and restore the parent's when the layer ends.
    /// </summary>
    private void Unnest(SceneOpKind push)
    {
        if (_nestingDepth == 0 || _nesting[_nestingDepth - 1] != push)
        {
            var innermost = _nestingDepth == 0 ? "nothing" : _nesting[_nestingDepth - 1].ToString();
            throw new InvalidOperationException($"Pop for {push} does not match the innermost push ({innermost}).");
        }
        _nestingDepth--;
    }

    private void ResetState()
    {
        // A recording discarded: the frames it drew are drawn by nothing.
        foreach (var bitmap in _holds) bitmap.ReleaseHold();
        _holds.Clear();
        // Clear references so recorded paths, runs, bitmaps and lists can be collected.
        Array.Clear(_ops, 0, _count);
        _count = 0;
        _transforms.Clear();
        _transforms.Push(Matrix3x2.Identity);
        _clips.Clear();
        _clips.Push(Rect.Infinite);
        _groupDepth = 0;
        _nestingDepth = 0;
        _bounds = Rect.Empty;
        _primitiveCount = 0;
        _selfOverlapping = false;
    }

    private void AddPrimitive(in SceneOp op, Rect localBounds) =>
        AddPrimitiveInRoot(op, localBounds.TransformBounds(CurrentTransform), 1, selfOverlapping: false);

    /// <param name="selfOverlapping">Whether the primitive's own parts overlap (see <see cref="GlyphRun.HasOverlappingGlyphs"/>).</param>
    private void AddPrimitiveInRoot(in SceneOp op, Rect rootBounds, int primitives, bool selfOverlapping)
    {
        var bounds = rootBounds.Intersect(_clips.Peek());
        Append(op);
        _primitiveCount += primitives;
        _selfOverlapping |= selfOverlapping;
        _bounds = _bounds.Union(bounds);
        if (_groupDepth > 0)
        {
            ref var group = ref _groups[_groupDepth - 1];
            group.Bounds = group.Bounds.Union(bounds);
            group.Primitives += primitives;
            group.SelfOverlapping |= selfOverlapping;
        }
    }

    private void Append(in SceneOp op)
    {
        if (_count == _ops.Length) Array.Resize(ref _ops, _ops.Length * 2);
        _ops[_count++] = op;
    }

    private struct GroupState(int pushIndex, Rect bounds, int primitives)
    {
        public readonly int PushIndex = pushIndex;
        public Rect Bounds = bounds;
        public int Primitives = primitives;
        public bool SelfOverlapping;
    }

    /// <summary>Pops the state pushed by the call that returned it.</summary>
    public readonly struct StateScope : IDisposable
    {
        private readonly DrawingContext _context;
        private readonly SceneOpKind _pop;

        internal StateScope(DrawingContext context, SceneOpKind pop)
        {
            _context = context;
            _pop = pop;
        }

        public void Dispose()
        {
            switch (_pop)
            {
                case SceneOpKind.PopTransform: _context.PopTransform(); break;
                case SceneOpKind.PopClip: _context.PopClip(); break;
                case SceneOpKind.PopOpacity: _ = _context.PopOpacity(); break;
            }
        }
    }
}
