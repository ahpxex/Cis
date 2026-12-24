using System.Diagnostics.CodeAnalysis;
using System.Numerics;

namespace Cis.Graphics.Svg;

/// <summary>Makes the picture of an SVG's elements: looks up what they refer to, works out their styles, lengths and boxes.</summary>
internal sealed partial class SvgBuilder
{
    /// <summary>How many elements may be drawn, those drawn again by <c>use</c> counted again.</summary>
    public const int MaxDrawn = 200_000;

    /// <summary>How many points the paths of what is drawn may have, dashes counted, and those drawn again counted again.</summary>
    private const int MaxPoints = 4_000_000;

    /// <summary>How deep drawing may nest, through <c>use</c> as well.</summary>
    private const int MaxDepth = 200;

    /// <summary>How long a chain of gradients that take from one another may be.</summary>
    private const int MaxGradients = 16;

    private readonly SvgStyleSheet _sheet = new();
    private readonly Dictionary<string, SvgElement> _ids = [];
    private readonly Dictionary<SvgElement, GradientSource?> _gradients = [];
    private readonly Dictionary<SvgElement, List<SvgNode>?> _patterns = [];
    private readonly Dictionary<SvgElement, Bitmap?> _pictures = [];

    /// <summary>What is being drawn by reference: one that comes to itself again draws nothing there.</summary>
    private readonly HashSet<SvgElement> _open = [];
    private int _drawn;
    private int _points;
    private int _depth;
    private int _pixelsLeft = ImageDecoder.DefaultMaxPixels;

    private readonly Color _current;

    private SvgBuilder(SvgElement root, Color current)
    {
        _current = current;
        Collect(root);

        void Collect(SvgElement element)
        {
            if (element["id"] is { } id) _ids.TryAdd(id, element);
            if (element.Name == "style" && element["type"] is null or "" or "text/css") _sheet.Add(element.Text);
            foreach (var child in element.Children) Collect(child);
        }
    }

    /// <summary>The picture, in a space of its natural size.</summary>
    public static (SvgNode Node, Size Size) Build(SvgElement root, Color current)
    {
        var size = NaturalSize(root);
        var builder = new SvgBuilder(root, current);
        var node = builder.BuildElement(root, SvgStyle.Initial(current), size, new Rect(0, 0, size.Width, size.Height));
        return (node ?? new SvgGroup([], Matrix3x2.Identity), size);
    }

    /// <summary>The size a root says it has: its width and height, what the box it shows makes of one of them or none, and 300 by 150 if nothing says.</summary>
    public static Size NaturalSize(SvgElement root)
    {
        var width = Side(root["width"]);
        var height = Side(root["height"]);
        if (TryReadViewBox(root, out var box) && !box.IsEmpty)
        {
            (width, height) = (width, height) switch
            {
                ({ } w, null) => (w, w * box.Height / box.Width),
                (null, { } h) => (h * box.Width / box.Height, h),
                (null, null) => (box.Width, box.Height),
                _ => (width, height),
            };
        }
        var size = new Size(width ?? 300, height ?? 150);
        // Past a million a side nothing is a picture any more, and nothing drawn in it would stay finite.
        if (!(size.Width is > 0 and <= 1e6f) || !(size.Height is > 0 and <= 1e6f)) Fail($"The SVG is {size.Width} x {size.Height}.");
        return size;

        // A percentage is of a page's size, which there is none of here.
        static float? Side(string? text) => SvgScanner.TryParseLength(text, out var length) && length.Unit != SvgUnit.Percent ? length.In(0, 16) : null;
    }

    private void Count()
    {
        if (++_drawn > MaxDrawn) Fail($"The SVG draws more than {MaxDrawn} elements.");
    }

    private Path Counted(Path path)
    {
        _points += path.Points.Length;
        if (_points > MaxPoints) Fail($"The SVG's paths have more than {MaxPoints} points.");
        return path;
    }

    private SvgElement? Find(string? id, string name = "") =>
        id is not null && _ids.TryGetValue(id, out var element) && (name.Length == 0 || element.Name == name) ? element : null;

    // ---- elements ------------------------------------------------------------------------------------------

    /// <param name="viewport">What percentages are of.</param>
    /// <param name="place">Where a nested <c>svg</c> or a <c>symbol</c> goes, if what draws it says; else its own attributes do.</param>
    private SvgNode? BuildElement(SvgElement element, in SvgStyle around, Size viewport, Rect? place = null)
    {
        Count();
        if (_depth >= MaxDepth) Fail($"The SVG's elements nest more than {MaxDepth} deep.");
        var isShown = element.Name is "g" or "a" or "svg" or "symbol" or "switch" or "use" or "path" or "rect" or "circle" or "ellipse" or "line" or "polyline" or "polygon" or "image";
        if (!isShown) return null;
        var properties = SvgProperties.Of(element, around, _sheet);
        if (!properties.IsDisplayed || properties.Opacity <= 0 || !SvgGeometry.IsFinite(properties.Transform) || properties.Transform.GetDeterminant() == 0) return null;
        _depth++;
        try
        {
            SvgNode? content;
            switch (element.Name)
            {
                case "svg":
                case "symbol":
                    content = BuildViewport(element, properties, viewport, place);
                    break;
                case "use":
                    content = BuildUse(element, properties, viewport);
                    break;
                case "image":
                    content = properties.Style.IsVisible ? BuildPicture(element, properties, viewport) : null;
                    break;
                case "switch":
                    content = null;
                    foreach (var child in element.Children)
                    {
                        if (child["systemLanguage"] is not null || child["requiredExtensions"] is not null) continue;
                        content = BuildElement(child, properties.Style, viewport);
                        if (content is not null) break;
                    }
                    break;
                case "g":
                case "a":
                    content = Group(BuildChildren(element, properties.Style, viewport));
                    break;
                default:
                    content = BuildShape(element, properties, viewport);
                    break;
            }
            return content is null ? null : Wrap(content, properties, viewport);
        }
        finally
        {
            _depth--;
        }
    }

    private List<SvgNode> BuildChildren(SvgElement element, in SvgStyle style, Size viewport)
    {
        var children = new List<SvgNode>();
        foreach (var child in element.Children)
        {
            // A symbol draws only where it is used.
            if (child.Name != "symbol" && BuildElement(child, style, viewport) is { } node) children.Add(node);
        }
        return children;
    }

    private static SvgNode? Group(List<SvgNode> children) => children.Count switch
    {
        0 => null,
        1 => children[0],
        _ => new SvgGroup(children, Matrix3x2.Identity),
    };

    /// <summary>Moves, filters, clips, masks and fades an element's content as its properties say.</summary>
    private SvgNode? Wrap(SvgNode content, in SvgProperties properties, Size viewport)
    {
        SvgClip? clip = null;
        SvgMask? mask = null;
        SvgFilter? filter = null;
        if (Find(properties.Filter, "filter") is { } filterElement)
        {
            filter = BuildFilter(filterElement, content.Box, viewport);
            if (filter is null) return null;
        }
        if (Find(properties.ClipPath, "clipPath") is { } clipPath)
        {
            clip = BuildClip(clipPath, content.Box, viewport);
            // What clips by itself, or clips everything away.
            if (clip is null || clip.Bounds.IsEmpty) return null;
        }
        if (Find(properties.Mask, "mask") is { } maskElement)
        {
            mask = BuildMask(maskElement, content.Box, viewport);
            if (mask is null) return null;
        }
        // Being on its own only matters to what would mix with something else.
        var isIsolated = properties.IsIsolated && content.Blends;
        if (filter is null && clip is null && mask is null && properties.BlendMode is null && !isIsolated && properties.Opacity >= 1 && properties.Transform.IsIdentity) return content;
        return new SvgGroup([content], properties.Transform, properties.Opacity, clip, mask, filter, properties.BlendMode, isIsolated);
    }

    private SvgGroup? BuildViewport(SvgElement element, in SvgProperties properties, Size viewport, Rect? place)
    {
        var fontSize = properties.Style.FontSize;
        var rect = place ?? new Rect(
            Length(element["x"], viewport.Width, fontSize, 0), Length(element["y"], viewport.Height, fontSize, 0),
            Length(element["width"], viewport.Width, fontSize, viewport.Width), Length(element["height"], viewport.Height, fontSize, viewport.Height));
        if (rect.IsEmpty) return null;
        var inside = rect.Size;
        var transform = Matrix3x2.CreateTranslation(rect.X, rect.Y);
        if (TryReadViewBox(element, out var box))
        {
            if (box.IsEmpty) return null;
            transform = Fit(element["preserveAspectRatio"], box, rect.Size) * transform;
            inside = box.Size;
        }
        var children = BuildChildren(element, properties.Style, inside);
        if (children.Count == 0 || !SvgGeometry.IsFinite(transform)) return null;
        // The root is cut to its size where it is drawn.
        SvgClip? clip = null;
        if (element.Parent is not null && !properties.ShowsOverflow && Matrix3x2.Invert(transform, out var inverse))
        {
            var shown = rect.TransformBounds(inverse);
            clip = new SvgClip([new SvgClip.Part(new SvgOutline(Path.Rectangle(shown), shown), FillRule.NonZero, Matrix3x2.Identity, null)]);
            if (new SvgGroup(children, Matrix3x2.Identity).Bounds is var bounds && shown.Contains(bounds)) clip = null;
        }
        return new SvgGroup(children, transform, 1, clip);
    }

    private SvgNode? BuildUse(SvgElement element, in SvgProperties properties, Size viewport)
    {
        if (Reference(element) is not { } target || !_open.Add(element)) return null;
        try
        {
            var fontSize = properties.Style.FontSize;
            float x = Length(element["x"], viewport.Width, fontSize, 0), y = Length(element["y"], viewport.Height, fontSize, 0);
            Rect? place = null;
            if (target.Name is "svg" or "symbol")
            {
                // The use's size comes before the element's own.
                place = new Rect(
                    0, 0,
                    Length(element["width"] ?? target["width"], viewport.Width, fontSize, viewport.Width),
                    Length(element["height"] ?? target["height"], viewport.Height, fontSize, viewport.Height));
            }
            if (BuildElement(target, properties.Style, viewport, place) is not { } content) return null;
            return x == 0 && y == 0 ? content : new SvgGroup([content], Matrix3x2.CreateTranslation(x, y));
        }
        finally
        {
            _open.Remove(element);
        }
    }

    private SvgElement? Reference(SvgElement element) => element["href"]?.Trim() is ['#', .. var id] ? Find(id) : null;

    // ---- shapes --------------------------------------------------------------------------------------------

    private SvgNode? BuildShape(SvgElement element, in SvgProperties properties, Size viewport)
    {
        ref readonly var style = ref properties.Style;
        if (!style.IsVisible || Outline(element, style, viewport, style.FillRule) is not { } outline) return null;
        var width = style.StrokeWidth.In(Diagonal(viewport), style.FontSize);
        var box = SvgGeometry.TightBounds(outline.Path) ?? Rect.Empty;
        // A line has no inside.
        var fill = element.Name == "line" ? null : Paint(style.Fill, style.FillOpacity, style, box, viewport);
        var stroke = width > 0 ? Paint(style.Stroke, style.StrokeOpacity, style, box, viewport) : null;
        if (fill is null && stroke is null)
        {
            // It draws nothing, and still counts in the box of what it is in.
            return new SvgShape(outline, null, null, default, null);
        }
        Path? dashed = null;
        if (stroke is not null && style.Dashes is { } dashes)
        {
            var whole = Diagonal(viewport);
            var scale = 1f;
            if (SvgScanner.TryParseNumber(element["pathLength"], out var said) && said > 0) scale = Dasher.Length(outline.Path) / said;
            var pattern = new float[dashes.Length];
            for (var i = 0; i < pattern.Length; i++) pattern[i] = MathF.Max(0, dashes[i].In(whole, style.FontSize) * scale);
            dashed = Counted(outline.Path.Dash(pattern, style.DashOffset.In(whole, style.FontSize) * scale));
        }
        var strokeStyle = new StrokeStyle(width, style.Cap, style.Join, style.MiterLimit);
        if (!style.StrokesFirst || fill is null || stroke is null) return new SvgShape(outline, fill, stroke, strokeStyle, dashed);
        return new SvgGroup([new SvgShape(outline, null, stroke, strokeStyle, dashed), new SvgShape(outline, fill, null, default, null)], Matrix3x2.Identity, 1, null, null);
    }

    /// <summary>The path of a shape's element; null if it has none, or its lengths make none.</summary>
    private SvgOutline? Outline(SvgElement element, SvgStyle style, Size viewport, FillRule rule)
    {
        var fontSize = style.FontSize;
        float X(string name, float other = 0) => Length(element[name], viewport.Width, fontSize, other);
        float Y(string name, float other = 0) => Length(element[name], viewport.Height, fontSize, other);

        switch (element.Name)
        {
            case "path":
                {
                    if (element["d"] is not { } data) return null;
                    var builder = new PathBuilder().SetFillRule(rule);
                    try
                    {
                        builder.AddPathData(data);
                    }
                    catch (FormatException)
                    {
                        // Drawn up to where it stops making sense, as SVG has it.
                    }
                    var path = Counted(builder.Build());
                    return path.IsEmpty || !IsFinite(path) ? null : new SvgOutline(path);
                }
            case "rect":
                {
                    var rect = new Rect(X("x"), Y("y"), X("width"), Y("height"));
                    if (rect.IsEmpty) return null;
                    float rx = X("rx", -1), ry = Y("ry", -1);
                    if (rx < 0) rx = ry;
                    if (ry < 0) ry = rx;
                    (rx, ry) = (Math.Clamp(rx, 0, rect.Width / 2), Math.Clamp(ry, 0, rect.Height / 2));
                    if (rx == 0 || ry == 0) return new SvgOutline(Path.Rectangle(rect), rect);
                    if (rx == ry) return new SvgOutline(Path.RoundedRectangle(rect, rx), rect, rx);
                    var builder = new PathBuilder().MoveTo(rect.Left + rx, rect.Top).LineTo(rect.Right - rx, rect.Top)
                        .ArcTo(rx, ry, 0, false, true, new Point(rect.Right, rect.Top + ry)).LineTo(rect.Right, rect.Bottom - ry)
                        .ArcTo(rx, ry, 0, false, true, new Point(rect.Right - rx, rect.Bottom)).LineTo(rect.Left + rx, rect.Bottom)
                        .ArcTo(rx, ry, 0, false, true, new Point(rect.Left, rect.Bottom - ry)).LineTo(rect.Left, rect.Top + ry)
                        .ArcTo(rx, ry, 0, false, true, new Point(rect.Left + rx, rect.Top)).Close();
                    return new SvgOutline(builder.Build());
                }
            case "circle":
                {
                    var radius = Length(element["r"], Diagonal(viewport), fontSize, 0);
                    if (radius <= 0) return null;
                    var rect = new Rect(X("cx") - radius, Y("cy") - radius, radius * 2, radius * 2);
                    return new SvgOutline(Path.Ellipse(rect), rect, radius);
                }
            case "ellipse":
                {
                    float rx = X("rx", -1), ry = Y("ry", -1);
                    if (rx < 0) rx = ry;
                    if (ry < 0) ry = rx;
                    if (rx <= 0 || ry <= 0) return null;
                    return new SvgOutline(Path.Ellipse(new Rect(X("cx") - rx, Y("cy") - ry, rx * 2, ry * 2)));
                }
            case "line":
                return new SvgOutline(new PathBuilder().MoveTo(X("x1"), Y("y1")).LineTo(X("x2"), Y("y2")).Build());
            case "polyline":
            case "polygon":
                {
                    var numbers = SvgScanner.ParseNumbers(element["points"]);
                    if (numbers.Count < 4) return null;
                    var builder = new PathBuilder().SetFillRule(rule).MoveTo(numbers[0], numbers[1]);
                    for (var i = 2; i + 1 < numbers.Count; i += 2) builder.LineTo(numbers[i], numbers[i + 1]);
                    if (element.Name == "polygon") builder.Close();
                    return new SvgOutline(Counted(builder.Build()));
                }
            default:
                return null;
        }

        static bool IsFinite(Path path)
        {
            foreach (var point in path.Points)
            {
                if (!(MathF.Abs(point.X) <= SvgLength.Most) || !(MathF.Abs(point.Y) <= SvgLength.Most)) return false;
            }
            return true;
        }
    }

    // ---- paint ---------------------------------------------------------------------------------------------

    private SvgPaint? Paint(SvgPaintValue value, float opacity, in SvgStyle style, Rect box, Size viewport)
    {
        if (opacity <= 0) return null;
        if (value.Reference is not null && Find(value.Reference) is { Name: "linearGradient" or "radialGradient" } element && Gradient(element, style.FontSize) is { } source)
        {
            var paint = source.For(box, viewport, style.FontSize);
            if (paint is not null) return paint with { Opacity = opacity };
        }
        if (value.Reference is not null && Find(value.Reference, "pattern") is { } patternElement && Pattern(patternElement, box, viewport, style.FontSize) is { } pattern)
        {
            return new SvgPaint(Colors.Transparent, null, opacity, pattern);
        }
        if (!value.IsSet) return null;
        var color = value.Color ?? style.Current;
        return color.IsTransparent ? null : new SvgPaint(color, null, opacity);
    }

    /// <summary>A gradient as it is before it paints a certain shape: its attributes, taken from the gradients it refers to where it has none, and its stops.</summary>
    private sealed class GradientSource(List<SvgElement> chain, bool isRadial, SvgStop[] stops)
    {
        public SvgPaint? For(Rect box, Size viewport, float fontSize)
        {
            if (stops.Length == 1) return new SvgPaint(stops[0].Color, null, 1);
            var inBox = Attribute("gradientUnits") != "userSpaceOnUse";
            // A box with no width or no height has no units.
            if (inBox && box.IsEmpty) return null;
            var transform = Matrix3x2.Identity;
            if (Attribute("gradientTransform") is { } text && !SvgScanner.TryParseTransform(text, out transform)) transform = Matrix3x2.Identity;
            if (inBox) transform *= new Matrix3x2(box.Width, 0, 0, box.Height, box.X, box.Y);
            if (!SvgGeometry.IsFinite(transform) || transform.GetDeterminant() == 0) return null;
            var last = stops[^1].Color;
            var spread = Attribute("spreadMethod") switch { "reflect" => SvgSpread.Reflect, "repeat" => SvgSpread.Repeat, _ => SvgSpread.Pad };
            var whole = inBox ? new Size(1, 1) : viewport;
            SvgGradient gradient;
            if (isRadial)
            {
                var diagonal = Diagonal(whole);
                var center = new Point(X("cx", 0.5f), Y("cy", 0.5f));
                var radius = Value("r", diagonal, 0.5f);
                if (radius <= 0) return new SvgPaint(last, null, 1);
                var focus = new Point(Attribute("fx") is null ? center.X : X("fx", 0), Attribute("fy") is null ? center.Y : Y("fy", 0));
                var focusRadius = MathF.Max(0, Value("fr", diagonal, 0));
                gradient = new SvgGradient(true, focus, focusRadius, center, radius, stops, spread, transform);
            }
            else
            {
                Point start = new(X("x1", 0), Y("y1", 0)), end = new(X("x2", 1), Y("y2", 0));
                if (start == end) return new SvgPaint(last, null, 1);
                gradient = new SvgGradient(false, start, 0, end, 0, stops, spread, transform);
            }
            return new SvgPaint(last, gradient, 1);

            float X(string name, float fraction) => Value(name, whole.Width, fraction);

            float Y(string name, float fraction) => Value(name, whole.Height, fraction);

            float Value(string name, float all, float fraction) =>
                SvgScanner.TryParseLength(Attribute(name), out var length) ? length.In(all, fontSize) : fraction * all;
        }

        private string? Attribute(string name)
        {
            foreach (var element in chain)
            {
                // Of a gradient of the other kind only what both have counts.
                if ((element.Name == "radialGradient") != isRadial && name is not ("gradientUnits" or "gradientTransform" or "spreadMethod")) continue;
                if (element[name] is { } value) return value;
            }
            return null;
        }
    }

    private GradientSource? Gradient(SvgElement element, float fontSize)
    {
        if (_gradients.TryGetValue(element, out var known)) return known;
        var chain = new List<SvgElement>();
        for (var next = element; next is { Name: "linearGradient" or "radialGradient" } && chain.Count < MaxGradients && !chain.Contains(next); next = Reference(next)) chain.Add(next);
        var stops = new List<SvgStop>();
        foreach (var link in chain)
        {
            foreach (var child in link.Children)
            {
                if (child.Name != "stop") continue;
                // The current color of a stop is the one its gradient is in, which only a style of its own says.
                var properties = SvgProperties.Of(child, SvgProperties.Of(link, SvgStyle.Initial(Colors.Black) with { FontSize = fontSize }, _sheet).Style, _sheet);
                if (!SvgScanner.TryParseFraction(child["offset"], out var offset)) offset = 0;
                if (stops.Count > 0) offset = MathF.Max(offset, stops[^1].Offset);
                stops.Add(new SvgStop(offset, properties.StopColor.MultiplyAlpha(properties.StopOpacity)));
            }
            if (stops.Count > 0) break;
        }
        var source = stops.Count == 0 ? null : new GradientSource(chain, element.Name == "radialGradient", [.. stops]);
        _gradients.Add(element, source);
        return source;
    }

    // ---- patterns ------------------------------------------------------------------------------------------

    /// <summary>A pattern as it paints a shape with <paramref name="box"/>; null if it paints nothing.</summary>
    private SvgPattern? Pattern(SvgElement element, Rect box, Size viewport, float fontSize)
    {
        var chain = new List<SvgElement>();
        for (var next = element; next is { Name: "pattern" } && chain.Count < MaxGradients && !chain.Contains(next); next = Reference(next)) chain.Add(next);
        // What is in it is the same for all shapes; where it goes may depend on their boxes.
        var source = chain.Find(e => e.Children.Count > 0);
        if (source is null) return null;
        if (!_patterns.TryGetValue(source, out var children))
        {
            // Of itself it has nothing in it.
            _patterns.Add(source, null);
            children = BuildChildren(source, SvgProperties.Of(source, SvgStyle.Initial(Colors.Black), _sheet).Style, viewport);
            _patterns[source] = children;
        }
        if (children is null || children.Count == 0) return null;
        var inBox = Attribute("patternUnits") != "userSpaceOnUse";
        var contentInBox = Attribute("patternContentUnits") == "objectBoundingBox";
        if ((inBox || contentInBox) && box.IsEmpty) return null;
        var whole = inBox ? new Size(1, 1) : viewport;
        var tile = new Rect(
            Length(Attribute("x"), whole.Width, fontSize, 0), Length(Attribute("y"), whole.Height, fontSize, 0),
            Length(Attribute("width"), whole.Width, fontSize, 0), Length(Attribute("height"), whole.Height, fontSize, 0));
        if (inBox) tile = new Rect(box.X + (tile.X * box.Width), box.Y + (tile.Y * box.Height), tile.Width * box.Width, tile.Height * box.Height);
        if (tile.IsEmpty) return null;
        // What is in it starts from its tile's corner.
        var place = contentInBox ? Matrix3x2.CreateScale(box.Width, box.Height) : Matrix3x2.Identity;
        if (chain.Find(e => e["viewBox"] is not null) is { } boxed && TryReadViewBox(boxed, out var view))
        {
            if (view.IsEmpty) return null;
            place = Fit(Attribute("preserveAspectRatio"), view, tile.Size);
        }
        place *= Matrix3x2.CreateTranslation(tile.X, tile.Y);
        if (Attribute("patternTransform") is not { } text || !SvgScanner.TryParseTransform(text, out var transform)) transform = Matrix3x2.Identity;
        if (!SvgGeometry.IsFinite(place) || !SvgGeometry.IsFinite(transform) || transform.GetDeterminant() == 0) return null;
        return new SvgPattern(new SvgGroup(children, place), tile, transform);

        string? Attribute(string name) => chain.Find(e => e[name] is not null)?[name];
    }

    // ---- clips and masks -----------------------------------------------------------------------------------

    /// <summary>Starts a clip or a mask, unless it is in itself.</summary>
    private bool Open(SvgElement element)
    {
        Count();
        if (_depth >= MaxDepth) Fail($"The SVG's elements nest more than {MaxDepth} deep.");
        if (!_open.Add(element)) return false;
        _depth++;
        return true;
    }

    private void Close(SvgElement element)
    {
        _depth--;
        _open.Remove(element);
    }

    private SvgClip? BuildClip(SvgElement element, Rect? box, Size viewport)
    {
        if (!Open(element)) return null;
        try
        {
            var properties = SvgProperties.Of(element, SvgStyle.Initial(Colors.Black), _sheet);
            var transform = properties.Transform;
            var inBox = element["clipPathUnits"] == "objectBoundingBox";
            if (inBox)
            {
                if (box is not { IsEmpty: false } b) return null;
                transform *= new Matrix3x2(b.Width, 0, 0, b.Height, b.X, b.Y);
            }
            var parts = new List<SvgClip.Part>();
            foreach (var child in element.Children)
            {
                Count();
                var own = SvgProperties.Of(child, properties.Style, _sheet);
                if (!own.IsDisplayed) continue;
                var place = own.Transform * transform;
                var shape = child;
                if (child.Name == "use")
                {
                    if (Reference(child) is not { } target) continue;
                    place = Matrix3x2.CreateTranslation(Length(child["x"], viewport.Width, own.Style.FontSize, 0), Length(child["y"], viewport.Height, own.Style.FontSize, 0)) * place;
                    shape = target;
                    own = SvgProperties.Of(target, own.Style, _sheet);
                    if (!own.IsDisplayed) continue;
                    place = own.Transform * place;
                }
                if (!own.Style.IsVisible || !SvgGeometry.IsFinite(place) || Outline(shape, own.Style, viewport, own.Style.ClipRule) is not { } outline) continue;
                SvgClip? clip = null;
                if (Find(own.ClipPath, "clipPath") is { } inner)
                {
                    clip = BuildClip(inner, SvgGeometry.TightBounds(outline.Path), viewport);
                    if (clip is null) continue;
                }
                parts.Add(new SvgClip.Part(outline, own.Style.ClipRule, place, clip));
            }
            SvgClip? outer = null;
            if (Find(properties.ClipPath, "clipPath") is { } around)
            {
                outer = BuildClip(around, box, viewport);
                if (outer is null) return null;
            }
            return new SvgClip(parts, outer);
        }
        finally
        {
            Close(element);
        }
    }

    private SvgMask? BuildMask(SvgElement element, Rect? box, Size viewport)
    {
        if (!Open(element)) return null;
        try
        {
            var properties = SvgProperties.Of(element, SvgStyle.Initial(Colors.Black), _sheet);
            var fontSize = properties.Style.FontSize;
            var b = box is { IsEmpty: false } own ? own : (Rect?)null;
            Rect region;
            if (element["maskUnits"] == "userSpaceOnUse")
            {
                region = new Rect(
                    Length(element["x"], viewport.Width, fontSize, viewport.Width * -0.1f), Length(element["y"], viewport.Height, fontSize, viewport.Height * -0.1f),
                    Length(element["width"], viewport.Width, fontSize, viewport.Width * 1.2f), Length(element["height"], viewport.Height, fontSize, viewport.Height * 1.2f));
            }
            else
            {
                if (b is not { } r) return null;
                region = new Rect(
                    r.X + (r.Width * Length(element["x"], 1, fontSize, -0.1f)), r.Y + (r.Height * Length(element["y"], 1, fontSize, -0.1f)),
                    r.Width * Length(element["width"], 1, fontSize, 1.2f), r.Height * Length(element["height"], 1, fontSize, 1.2f));
            }
            var transform = Matrix3x2.Identity;
            if (element["maskContentUnits"] == "objectBoundingBox")
            {
                if (b is not { } r) return null;
                transform = new Matrix3x2(r.Width, 0, 0, r.Height, r.X, r.Y);
            }
            if (region.IsEmpty) return null;
            var children = BuildChildren(element, properties.Style, viewport);
            if (Find(properties.Mask, "mask") is { } around && BuildMask(around, box, viewport) is { } outer) return new SvgMask(new SvgGroup([new SvgGroup(children, transform)], Matrix3x2.Identity, 1, null, outer), region, properties.IsMaskAlpha);
            return children.Count == 0 ? null : new SvgMask(new SvgGroup(children, transform), region, properties.IsMaskAlpha);
        }
        finally
        {
            Close(element);
        }
    }

    // ---- pictures ------------------------------------------------------------------------------------------

    /// <summary>A picture in the file itself, as base64; one of another file isn't read.</summary>
    private SvgPicture? BuildPicture(SvgElement element, in SvgProperties properties, Size viewport)
    {
        if (!_pictures.TryGetValue(element, out var bitmap))
        {
            _pictures.Add(element, bitmap = DecodePicture(element["href"]));
        }
        if (bitmap is null) return null;
        var fontSize = properties.Style.FontSize;
        var width = Length(element["width"], viewport.Width, fontSize, -1);
        var height = Length(element["height"], viewport.Height, fontSize, -1);
        if (width < 0) width = height < 0 ? bitmap.Width : height * bitmap.Width / bitmap.Height;
        if (height < 0) height = width * bitmap.Height / bitmap.Width;
        var place = new Rect(Length(element["x"], viewport.Width, fontSize, 0), Length(element["y"], viewport.Height, fontSize, 0), width, height);
        if (place.IsEmpty) return null;
        var whole = new Rect(0, 0, bitmap.Width, bitmap.Height);
        var fit = Fit(element["preserveAspectRatio"], whole, place.Size) * Matrix3x2.CreateTranslation(place.X, place.Y);
        var destination = whole.TransformBounds(fit).Intersect(place);
        if (destination.IsEmpty || !Matrix3x2.Invert(fit, out var inverse)) return null;
        return new SvgPicture(bitmap, destination, destination.TransformBounds(inverse).Intersect(whole));
    }

    private Bitmap? DecodePicture(string? href)
    {
        var text = href.AsSpan().Trim();
        if (!text.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) return null;
        var comma = text.IndexOf(',');
        if (comma < 0 || !text[..comma].TrimEnd().EndsWith(";base64", StringComparison.OrdinalIgnoreCase)) return null;
        byte[] data;
        try
        {
            data = Convert.FromBase64String(text[(comma + 1)..].ToString());
        }
        catch (FormatException)
        {
            return null;
        }
        // An SVG in an SVG could go on for ever.
        if (_pixelsLeft <= 0 || ImageDecoder.Detect(data) is ImageFormat.Unknown or ImageFormat.Svg || !ImageDecoder.TryDecode(data, out var bitmap, _pixelsLeft)) return null;
        _pixelsLeft -= bitmap.Width * bitmap.Height;
        return bitmap;
    }

    // ---- lengths -------------------------------------------------------------------------------------------

    private static float Length(string? text, float whole, float fontSize, float other) => SvgScanner.TryParseLength(text, out var length) ? length.In(whole, fontSize) : other;

    /// <summary>What a percentage that is neither of the width nor of the height is of.</summary>
    private static float Diagonal(Size size) => MathF.Sqrt(((size.Width * size.Width) + (size.Height * size.Height)) / 2);

    private static bool TryReadViewBox(SvgElement element, out Rect box)
    {
        box = default;
        var numbers = SvgScanner.ParseNumbers(element["viewBox"]);
        if (numbers.Count != 4) return false;
        box = new Rect(numbers[0], numbers[1], numbers[2], numbers[3]);
        return true;
    }

    /// <summary>What puts <paramref name="box"/> into a space of <paramref name="size"/> as <c>preserveAspectRatio</c> says: in the middle, all of it in, if nothing does.</summary>
    private static Matrix3x2 Fit(string? text, Rect box, Size size)
    {
        float sx = size.Width / box.Width, sy = size.Height / box.Height;
        var value = text?.Trim() ?? "";
        if (value.StartsWith("none", StringComparison.Ordinal)) return Matrix3x2.CreateTranslation(-box.X, -box.Y) * Matrix3x2.CreateScale(sx, sy);
        var scale = value.EndsWith("slice", StringComparison.Ordinal) ? MathF.Max(sx, sy) : MathF.Min(sx, sy);
        var x = value.StartsWith("xMin", StringComparison.Ordinal) ? 0 : value.StartsWith("xMax", StringComparison.Ordinal) ? 1f : 0.5f;
        var y = value.Contains("YMin", StringComparison.Ordinal) ? 0 : value.Contains("YMax", StringComparison.Ordinal) ? 1f : 0.5f;
        return Matrix3x2.CreateTranslation(-box.X, -box.Y) * Matrix3x2.CreateScale(scale)
            * Matrix3x2.CreateTranslation((size.Width - (box.Width * scale)) * x, (size.Height - (box.Height * scale)) * y);
    }

    [DoesNotReturn]
    private static void Fail(string message) => throw new InvalidDataException(message);
}
