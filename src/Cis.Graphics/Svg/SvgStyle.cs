using System.Numerics;

namespace Cis.Graphics.Svg;

/// <summary>What <c>fill</c> or <c>stroke</c> says: nothing, a color, the current color, or an element's paint with one of those behind it.</summary>
internal readonly record struct SvgPaintValue(bool IsSet, Color? Color, string? Reference)
{
    public static SvgPaintValue None => new(false, null, null);

    public static bool TryParse(string text, out SvgPaintValue value)
    {
        value = None;
        var rest = text.AsSpan().Trim();
        if (TryParseReference(rest, out var reference, out var after))
        {
            rest = after.Trim();
            // An element's paint that isn't there, and nothing behind it, paints nothing.
            value = new SvgPaintValue(false, null, reference);
            if (rest.IsEmpty) return true;
        }
        if (rest.SequenceEqual("none")) return true;
        if (rest.Equals("currentColor", StringComparison.OrdinalIgnoreCase))
        {
            value = new SvgPaintValue(true, null, reference);
            return true;
        }
        if (!SvgScanner.TryParseColor(rest, out var color)) return reference is not null;
        value = new SvgPaintValue(true, color, reference);
        return true;
    }

    /// <summary>Reads <c>url(#id)</c>, in quotes or not.</summary>
    public static bool TryParseReference(ReadOnlySpan<char> text, out string? id, out ReadOnlySpan<char> rest)
    {
        id = null;
        rest = text;
        if (!text.StartsWith("url(", StringComparison.OrdinalIgnoreCase)) return false;
        var end = text.IndexOf(')');
        if (end < 0) return false;
        var inside = text[4..end].Trim().Trim("\"'").Trim();
        // One of another file is as one that isn't there.
        id = inside.StartsWith("#") ? inside[1..].ToString() : "";
        rest = text[(end + 1)..];
        return true;
    }
}

/// <summary>The properties that elements take from the one around them unless they say otherwise.</summary>
internal struct SvgStyle
{
    public static SvgStyle Initial(Color current) => new()
    {
        Current = current,
        Fill = new SvgPaintValue(true, Colors.Black, null),
        Stroke = SvgPaintValue.None,
        FillOpacity = 1,
        StrokeOpacity = 1,
        StrokeWidth = new SvgLength(1, SvgUnit.Number),
        MiterLimit = 4,
        IsVisible = true,
        FontSize = 16,
        FiltersLight = true,
    };

    public Color Current;
    public SvgPaintValue Fill;
    public SvgPaintValue Stroke;
    public float FillOpacity;
    public float StrokeOpacity;
    public FillRule FillRule;
    public FillRule ClipRule;
    public SvgLength StrokeWidth;
    public LineCap Cap;
    public LineJoin Join;
    public float MiterLimit;
    public SvgLength[]? Dashes;
    public SvgLength DashOffset;
    public bool StrokesFirst;
    public bool IsVisible;
    public float FontSize;

    /// <summary>Whether filters work on light as it adds up (<c>linearRGB</c>), and not as it is encoded.</summary>
    public bool FiltersLight;

    /// <summary>CSS's own properties, <c>--name</c>; never changed, but replaced.</summary>
    public Dictionary<string, string>? Variables;
}

/// <summary>An element's properties: those passed on, and those that are its alone.</summary>
internal struct SvgProperties
{
    public SvgStyle Style;
    public Matrix3x2 Transform;
    public float Opacity;
    public bool IsDisplayed;
    public string? ClipPath;
    public string? Mask;
    public string? Filter;
    public string? BlendMode;
    public bool IsIsolated;
    public bool IsMaskAlpha;
    public bool ShowsOverflow;
    public Color StopColor;
    public float StopOpacity;
    public Color FloodColor;
    public float FloodOpacity;

    /// <summary>The properties of an element inside <paramref name="around"/>: its attributes, then what style sheets say, then its <c>style</c>, the important last.</summary>
    public static SvgProperties Of(SvgElement element, in SvgStyle around, SvgStyleSheet sheet)
    {
        var properties = new SvgProperties
        {
            Style = around,
            Transform = Matrix3x2.Identity,
            Opacity = 1,
            IsDisplayed = true,
            StopColor = Colors.Black,
            StopOpacity = 1,
            FloodColor = Colors.Black,
            FloodOpacity = 1,
        };
        string? inline = null;
        foreach (var (name, value) in element.Attributes)
        {
            if (name == "style") inline = value;
            else properties.Set(name, value, around);
        }
        if (sheet.IsEmpty && inline is null) return properties;
        var declarations = sheet.Declarations(element).ToList();
        if (inline is not null) declarations.AddRange(SvgStyleSheet.ParseDeclarations(inline));
        SvgVariables.Declare(ref properties.Style.Variables, declarations);
        foreach (var (name, value, important) in declarations)
        {
            if (!important) properties.Set(name, value, around);
        }
        foreach (var (name, value, important) in declarations)
        {
            if (important) properties.Set(name, value, around);
        }
        return properties;
    }

    private void Set(string name, string value, in SvgStyle around)
    {
        if (SvgVariables.Substitute(value, Style.Variables) is not { } known) return;
        value = known.Trim();
        var inherits = value == "inherit";
        switch (name)
        {
            case "color":
                if (inherits) Style.Current = around.Current;
                else if (SvgScanner.TryParseColor(value, out var color)) Style.Current = color;
                break;
            case "fill":
                if (inherits) Style.Fill = around.Fill;
                else if (SvgPaintValue.TryParse(value, out var fill)) Style.Fill = fill;
                break;
            case "stroke":
                if (inherits) Style.Stroke = around.Stroke;
                else if (SvgPaintValue.TryParse(value, out var stroke)) Style.Stroke = stroke;
                break;
            case "fill-opacity":
                if (inherits) Style.FillOpacity = around.FillOpacity;
                else if (SvgScanner.TryParseFraction(value, out var fillOpacity)) Style.FillOpacity = fillOpacity;
                break;
            case "stroke-opacity":
                if (inherits) Style.StrokeOpacity = around.StrokeOpacity;
                else if (SvgScanner.TryParseFraction(value, out var strokeOpacity)) Style.StrokeOpacity = strokeOpacity;
                break;
            case "fill-rule":
                Style.FillRule = value switch { "evenodd" => FillRule.EvenOdd, "nonzero" => FillRule.NonZero, _ => inherits ? around.FillRule : Style.FillRule };
                break;
            case "clip-rule":
                Style.ClipRule = value switch { "evenodd" => FillRule.EvenOdd, "nonzero" => FillRule.NonZero, _ => inherits ? around.ClipRule : Style.ClipRule };
                break;
            case "stroke-width":
                if (inherits) Style.StrokeWidth = around.StrokeWidth;
                else if (SvgScanner.TryParseLength(value, out var width) && width.Value >= 0) Style.StrokeWidth = width;
                break;
            case "stroke-linecap":
                Style.Cap = value switch { "butt" => LineCap.Butt, "round" => LineCap.Round, "square" => LineCap.Square, _ => inherits ? around.Cap : Style.Cap };
                break;
            case "stroke-linejoin":
                Style.Join = value switch { "miter" or "miter-clip" or "arcs" => LineJoin.Miter, "round" => LineJoin.Round, "bevel" => LineJoin.Bevel, _ => inherits ? around.Join : Style.Join };
                break;
            case "stroke-miterlimit":
                if (inherits) Style.MiterLimit = around.MiterLimit;
                else if (SvgScanner.TryParseNumber(value, out var limit) && limit >= 1) Style.MiterLimit = limit;
                break;
            case "paint-order":
                // Of the markers it may name too there are none.
                if (inherits) Style.StrokesFirst = around.StrokesFirst;
                else Style.StrokesFirst = value.IndexOf("stroke", StringComparison.Ordinal) is >= 0 and var strokeAt && (value.IndexOf("fill", StringComparison.Ordinal) is var fillAt && (fillAt < 0 || strokeAt < fillAt));
                break;
            case "stroke-dasharray":
                Style.Dashes = inherits ? around.Dashes : ParseDashes(value);
                break;
            case "stroke-dashoffset":
                if (inherits) Style.DashOffset = around.DashOffset;
                else if (SvgScanner.TryParseLength(value, out var offset)) Style.DashOffset = offset;
                break;
            case "visibility":
                Style.IsVisible = inherits ? around.IsVisible : value == "visible" || (value is not ("hidden" or "collapse") && Style.IsVisible);
                break;
            case "font-size":
                if (!inherits && SvgScanner.TryParseLength(value, out var size)) Style.FontSize = Math.Clamp(size.In(around.FontSize, around.FontSize), 0, 10_000);
                break;
            case "opacity":
                if (SvgScanner.TryParseFraction(value, out var opacity)) Opacity = opacity;
                break;
            case "display":
                IsDisplayed = value != "none";
                break;
            case "transform":
                // One that can't be read is as none; browsers say so in their console.
                Transform = SvgScanner.TryParseTransform(value, out var transform) ? transform : Matrix3x2.Identity;
                break;
            case "clip-path":
                ClipPath = SvgPaintValue.TryParseReference(value, out var clip, out _) ? clip : null;
                break;
            case "mask":
                Mask = SvgPaintValue.TryParseReference(value, out var mask, out _) ? mask : null;
                break;
            case "filter":
                Filter = SvgPaintValue.TryParseReference(value, out var filter, out _) ? filter : null;
                break;
            case "mix-blend-mode":
                BlendMode = SvgBlend.IsMode(value) ? value : null;
                break;
            case "isolation":
                IsIsolated = value == "isolate";
                break;
            case "color-interpolation-filters":
                Style.FiltersLight = value switch { "sRGB" => false, "linearRGB" or "auto" => true, _ => inherits ? around.FiltersLight : Style.FiltersLight };
                break;
            case "mask-type":
                IsMaskAlpha = value == "alpha";
                break;
            case "overflow":
                ShowsOverflow = value is "visible" or "auto";
                break;
            case "stop-color":
                if (value.Equals("currentColor", StringComparison.OrdinalIgnoreCase)) StopColor = Style.Current;
                else if (SvgScanner.TryParseColor(value, out var stop)) StopColor = stop;
                break;
            case "stop-opacity":
                if (SvgScanner.TryParseFraction(value, out var stopOpacity)) StopOpacity = stopOpacity;
                break;
            case "flood-color":
                if (value.Equals("currentColor", StringComparison.OrdinalIgnoreCase)) FloodColor = Style.Current;
                else if (SvgScanner.TryParseColor(value, out var flood)) FloodColor = flood;
                break;
            case "flood-opacity":
                if (SvgScanner.TryParseFraction(value, out var floodOpacity)) FloodOpacity = floodOpacity;
                break;
            default:
                break;
        }
    }

    /// <summary>A dash pattern; null for none, or one that isn't valid or has no length.</summary>
    private static SvgLength[]? ParseDashes(string value)
    {
        var dashes = new List<SvgLength>();
        var scanner = new SvgScanner(value);
        scanner.SkipSpace();
        var any = false;
        while (!scanner.AtEnd)
        {
            if (dashes.Count == 1000 || !scanner.TryLength(out var length) || length.Value < 0) return null;
            any |= length.Value > 0;
            dashes.Add(length);
            scanner.SkipSeparator();
        }
        return any ? [.. dashes] : null;
    }
}
