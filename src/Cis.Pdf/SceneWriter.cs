using System.Numerics;
using Cis.Graphics;
using Path = Cis.Graphics.Path;

namespace Cis.Pdf;

/// <summary>
/// Turns scenes into PDF content streams: each operation as the vectors, images and text the PDF draws it with, in
/// the space the page's content starts in (logical units, y down; see <see cref="PdfWriter"/>).
/// </summary>
/// <remarks>
/// <para>
/// Transforms are applied as the writer goes rather than nested in the content: each primitive is drawn inside its own
/// <c>q</c> … <c>Q</c> with its whole transform (<c>cm</c>), and a clip's outline is written already transformed, so
/// a stream nests graphics states only as deep as its clips do, whatever the depth of the element tree.
/// </para>
/// <para>
/// Alpha: PDF's constant alpha replaces rather than multiplies, so the writer keeps the product of the opacity groups
/// it is in that need no layer (as the CPU renderer does) and gives each primitive its color's alpha times that. A
/// group that needs a layer becomes a transparency group (an isolated form XObject) drawn with the group's opacity;
/// inside it alpha starts again from 1, as a group's graphics state does.
/// </para>
/// <para>
/// A display list wholly outside the clips it is drawn in (by its bounds, which hold its ink) is left out, as a
/// renderer draws nothing of it: so a page cut out of something taller (an element across several printed pages) holds
/// only what shows on it, and its text is only the text it shows, as a reader searches and copies it.
/// </para>
/// </remarks>
internal sealed partial class SceneWriter
{
    private readonly PdfResources _resources;
    private readonly PathEmitter _path = new();
    private readonly List<PdfBytes> _formStreams = [];
    private PdfBytes _content = new();
    // Maps the base space to the default space of the stream being written: a page's is flipped (PDF's y points up), a
    // form's is the base space it is drawn in. Patterns are placed in that default space.
    private Matrix3x2 _streamBase;
    private Matrix3x2[] _transforms = new Matrix3x2[16];
    private int _transformDepth;
    // Where the clips being drawn in let anything show, in the base space: the bounds of each clip's outline,
    // intersected with those outside it.
    private Rect[] _visible = new Rect[8];
    private int _visibleDepth;
    private GroupFrame[] _groups = new GroupFrame[8];
    private int _groupDepth;
    private float _alpha;

    public SceneWriter(PdfResources resources) => _resources = resources;

    private PdfFile File => _resources.File;

    private Matrix3x2 Transform => _transforms[_transformDepth - 1];

    /// <summary>The content stream of a page of <paramref name="size"/> showing <paramref name="scene"/>.</summary>
    public PdfBytes WritePage(Scene scene, Size size)
    {
        _content = new PdfBytes(4096);
        _streamBase = new Matrix3x2(1, 0, 0, -1, 0, size.Height);
        _transformDepth = 0;
        _groupDepth = 0;
        _alpha = 1;
        PushTransform(Matrix3x2.Identity);
        _visibleDepth = 0;
        PushVisible(new Rect(0, 0, size.Width, size.Height));

        // From here on the page's content is in logical units with y down, as scenes are drawn.
        _content.Matrix(_streamBase).Op("cm");
        if (!scene.Background.IsTransparent)
        {
            BeginSolid(scene.Background, stroke: false, 1);
            _content.Reals(0, 0, size.Width, size.Height).Op("re").Op("f").Op("Q");
        }
        Execute(scene.Ops, Matrix3x2.Identity);
        return _content;
    }

    /// <param name="listTransform">The transform of the display list being written: opacity-group bounds are in its coordinates.</param>
    private void Execute(ReadOnlySpan<SceneOp> ops, in Matrix3x2 listTransform)
    {
        foreach (ref readonly var op in ops)
        {
            switch (op.Kind)
            {
                case SceneOpKind.PushTransform: PushTransform(op.Transform * Transform); break;
                case SceneOpKind.PopTransform: _transformDepth--; break;
                case SceneOpKind.PushClip:
                    _content.Op("q");
                    _path.Begin(_content, Transform);
                    AddRoundedRect(op.Rect, op.Radius);
                    _content.Op("W").Op("n");
                    PushVisible(_visible[_visibleDepth - 1].Intersect(op.Rect.TransformBounds(Transform)));
                    break;
                case SceneOpKind.PopClip:
                    _content.Op("Q");
                    _visibleDepth--;
                    break;
                case SceneOpKind.PushOpacity: PushOpacity(op, listTransform); break;
                case SceneOpKind.PopOpacity: PopOpacity(); break;
                case SceneOpKind.FillRect:
                    if (BeginPaint(op.Brush, op.Rect, stroke: false))
                    {
                        AddRoundedRect(op.Rect, op.Radius);
                        _content.Op("f").Op("Q");
                    }
                    break;
                case SceneOpKind.StrokeRect:
                    if (BeginPaint(op.Brush, op.Rect, stroke: false))
                    {
                        Outlines.AddBorder(_path, op.Rect, op.Radius, op.Value);
                        _content.Op("f*").Op("Q");
                    }
                    break;
                case SceneOpKind.Line:
                    if (BeginPaint(op.Brush, Rect.FromPoints(op.Rect.TopLeft, op.LineEnd).Inflate(op.Value), stroke: false))
                    {
                        Outlines.AddLine(_path, op.Rect.TopLeft, op.LineEnd, op.Value, op.Stroke.Cap);
                        _content.Op(_path.Wrote ? "f" : "n").Op("Q");
                    }
                    break;
                case SceneOpKind.Arc:
                    if (BeginPaint(op.Brush, op.Rect.Inflate(op.Value), stroke: false))
                    {
                        Outlines.AddArc(_path, op.Rect.Center, op.Rect.Width / 2, op.Value, op.ArcStart, op.ArcSweep, op.Stroke.Cap);
                        _content.Op(_path.Wrote ? "f" : "n").Op("Q");
                    }
                    break;
                case SceneOpKind.FillPath:
                    {
                        var path = (Path)op.Payload!;
                        if (path.IsEmpty || !BeginPaint(op.Brush, op.Rect, stroke: false)) break;
                        path.Replay(_path);
                        _content.Op(path.FillRule == FillRule.EvenOdd ? "f*" : "f").Op("Q");
                        break;
                    }
                case SceneOpKind.StrokePath:
                    {
                        var path = (Path)op.Payload!;
                        if (path.IsEmpty || !BeginPaint(op.Brush, op.Rect, stroke: true)) break;
                        var style = op.Stroke;
                        _content.Real(style.Width).Op("w")
                            .Int(style.Cap switch { LineCap.Round => 1, LineCap.Square => 2, _ => 0 }).Op("J")
                            .Int(style.Join switch { LineJoin.Round => 1, LineJoin.Bevel => 2, _ => 0 }).Op("j")
                            .Real(Math.Max(1, style.MiterLimit)).Op("M");
                        path.Replay(_path);
                        _content.Op("S").Op("Q");
                        break;
                    }
                case SceneOpKind.BoxShadow: DrawBoxShadow(op); break;
                case SceneOpKind.GlyphRun: DrawGlyphRun(op); break;
                case SceneOpKind.Bitmap: DrawBitmap(op); break;
                case SceneOpKind.VideoFrame: DrawVideoFrame(op); break;
                case SceneOpKind.DrawDisplayList:
                    {
                        var list = (DisplayList)op.Payload!;
                        var transform = op.Transform * Transform;
                        if (!list.Bounds.TransformBounds(transform).Intersects(_visible[_visibleDepth - 1])) break;
                        PushTransform(transform);
                        Execute(list.Ops, transform);
                        _transformDepth--;
                        break;
                    }
            }
        }
    }

    private void PushVisible(Rect visible)
    {
        if (_visibleDepth == _visible.Length) Array.Resize(ref _visible, _visible.Length * 2);
        _visible[_visibleDepth++] = visible;
    }

    private void PushTransform(Matrix3x2 transform)
    {
        if (_transformDepth == _transforms.Length) Array.Resize(ref _transforms, _transforms.Length * 2);
        _transforms[_transformDepth++] = transform;
    }

    /// <summary>A (rounded) rectangle through the path emitter: <c>re</c>'s contour where its corners are square.</summary>
    private void AddRoundedRect(Rect rect, CornerRadius radius)
    {
        if (radius.IsZero) _path.Rectangle(rect);
        else Outlines.AddRoundedRect(_path, rect, radius);
    }

    // ---- paint -------------------------------------------------------------------------------------------

    /// <summary>
    /// Starts drawing a primitive in <paramref name="brush"/>: opens a graphics state, applies the transform, the alpha
    /// and the color or gradient pattern (for stroking when <paramref name="stroke"/>), and directs the path emitter
    /// to the stream, in the primitive's own coordinates. False, writing nothing, when nothing would show. The caller
    /// writes the shape and its painting operator, then <c>Q</c>.
    /// </summary>
    /// <param name="bounds">Where the primitive draws, in its own coordinates: the extent of a gradient's alpha mask.</param>
    /// <param name="opacity">An alpha to multiply in besides the brush's and the groups'.</param>
    private bool BeginPaint(in Brush brush, Rect bounds, bool stroke, float opacity = 1)
    {
        if (!Gradients.IsGradient(brush)) return BeginSolid(Gradients.SolidColor(brush), stroke, opacity);

        float a0 = Math.Clamp(brush.Color0.A, 0, 1), a1 = Math.Clamp(brush.Color1.A, 0, 1);
        var alpha = _alpha * opacity;
        if (alpha <= 0 || (a0 <= 0 && a1 <= 0)) return false;
        var transform = Transform;
        _content.Op("q");
        if (!transform.IsIdentity) _content.Matrix(transform).Op("cm");
        if (a0 == a1)
        {
            if (a0 * alpha < 1) _content.Name(_resources.State(a0 * alpha)).Op("gs");
        }
        else
        {
            // The alpha varies: a soft mask of its own shading, set while the primitive's space is current so the mask
            // lies where the gradient does.
            _content.Name(_resources.State(alpha, AlphaMask(brush, bounds))).Op("gs");
        }
        var pattern = _resources.Pattern(brush, transform * _streamBase);
        _content.Name("Pattern").Op(stroke ? "CS" : "cs").Name(pattern).Op(stroke ? "SCN" : "scn");
        _path.Begin(_content, Matrix3x2.Identity);
        return true;
    }

    /// <summary>As <see cref="BeginPaint"/>, for one color.</summary>
    private bool BeginSolid(Color color, bool stroke, float opacity)
    {
        var alpha = Math.Clamp(color.A, 0, 1) * _alpha * opacity;
        if (alpha <= 0) return false;
        var transform = Transform;
        _content.Op("q");
        if (!transform.IsIdentity) _content.Matrix(transform).Op("cm");
        if (alpha < 1) _content.Name(_resources.State(alpha)).Op("gs");
        _content.Reals(Math.Clamp(color.R, 0, 1), Math.Clamp(color.G, 0, 1), Math.Clamp(color.B, 0, 1)).Op(stroke ? "RG" : "rg");
        _path.Begin(_content, Matrix3x2.Identity);
        return true;
    }

    /// <summary>
    /// A luminosity soft mask whose gray is <paramref name="brush"/>'s alpha, over <paramref name="bounds"/> in the
    /// space current when it is set; returns the mask's group object.
    /// </summary>
    private int AlphaMask(in Brush brush, Rect bounds)
    {
        var shading = _resources.Shading(brush, alpha: true);
        var obj = File.Allocate();
        var box = bounds.Inflate(1);
        var d = new PdfBytes();
        d.Key("Type").Name("XObject").Key("Subtype").Name("Form")
            .Key("BBox").OpenArray().Reals(box.Left, box.Top, box.Right, box.Bottom).CloseArray()
            .Key("Group").Open().Key("Type").Name("Group").Key("S").Name("Transparency").Key("CS").Name("DeviceGray").Close()
            .Key("Resources").Ref(_resources.ObjectNumber);
        var content = new PdfBytes();
        content.Name(shading).Op("sh");
        File.WriteStream(obj, d, content.Span);
        return obj;
    }

    // ---- opacity groups ----------------------------------------------------------------------------------

    private void PushOpacity(in SceneOp op, in Matrix3x2 listTransform)
    {
        if (_groupDepth == _groups.Length) Array.Resize(ref _groups, _groups.Length * 2);
        if (!op.RequiresLayer)
        {
            // Opaque, or one primitive whose parts don't overlap: fading each of its colors is the same as a layer.
            _groups[_groupDepth++] = new GroupFrame(false, _alpha, op.Value, null, default, default);
            _alpha *= op.Value;
            return;
        }
        var layers = 0;
        for (var i = 0; i < _groupDepth; i++) layers += _groups[i].Layer ? 1 : 0;
        while (_formStreams.Count <= layers) _formStreams.Add(new PdfBytes(1024));
        var stream = _formStreams[layers];
        stream.Clear();
        _groups[_groupDepth++] = new GroupFrame(true, _alpha, op.Value, _content, _streamBase, op.Rect.TransformBounds(listTransform));
        _content = stream;
        _streamBase = Matrix3x2.Identity;
        _alpha = 1;
    }

    private void PopOpacity()
    {
        var group = _groups[--_groupDepth];
        _alpha = group.SavedAlpha;
        if (!group.Layer) return;

        var form = _content;
        _content = group.SavedContent!;
        _streamBase = group.SavedBase;
        var alpha = group.Opacity * _alpha;
        if (alpha <= 0 || group.Bounds.IsEmpty) return;

        // The layer's content is in the base space, which the form is drawn in: no matrix. The box is padded by a
        // point for the anti-aliasing past geometric bounds, as the renderers' layers are by a pixel.
        var box = group.Bounds.Inflate(1);
        var obj = File.Allocate();
        var d = new PdfBytes();
        d.Key("Type").Name("XObject").Key("Subtype").Name("Form")
            .Key("BBox").OpenArray().Reals(box.Left, box.Top, box.Right, box.Bottom).CloseArray()
            .Key("Group").Open().Key("Type").Name("Group").Key("S").Name("Transparency").Key("I").Raw(" true")
            .Key("CS").Name("DeviceRGB").Close()
            .Key("Resources").Ref(_resources.ObjectNumber);
        File.WriteStream(obj, d, form.Span);
        var name = _resources.AddXObject(obj);
        _content.Op("q");
        if (alpha < 1) _content.Name(_resources.State(alpha)).Op("gs");
        _content.Name(name).Op("Do").Op("Q");
    }

    /// <summary>An opacity group being written: faded by multiplying alpha, or a layer with its own content stream.</summary>
    private readonly record struct GroupFrame(bool Layer, float SavedAlpha, float Opacity, PdfBytes? SavedContent, Matrix3x2 SavedBase, Rect Bounds);
}
