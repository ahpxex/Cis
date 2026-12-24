namespace Cis.Graphics.Svg;

/// <content>Filters: what their steps are made of and where they are, for an element with a certain box.</content>
internal sealed partial class SvgBuilder
{
    private readonly Dictionary<SvgElement, SvgStyle> _styles = [];

    /// <summary>A filter for an element with <paramref name="box"/>; null if it has no room, and the element isn't shown.</summary>
    private SvgFilter? BuildFilter(SvgElement element, Rect? box, Size viewport)
    {
        Count();
        var style = StyleOf(element);
        var fontSize = style.FontSize;
        if (Area(element, element["filterUnits"] != "userSpaceOnUse", -0.1f, 1.2f) is not { IsEmpty: false } region) return null;
        var inBox = element["primitiveUnits"] == "objectBoundingBox";
        // Lengths in units of a box that there is none of are nothing.
        var unit = inBox ? new Size(box?.Width ?? 0, box?.Height ?? 0) : new Size(1, 1);
        var steps = new List<SvgFilterStep>();
        var names = new Dictionary<string, int>();
        foreach (var child in element.Children)
        {
            if (!child.Name.StartsWith("fe", StringComparison.Ordinal)) continue;
            Count();
            var properties = SvgProperties.Of(child, style, _sheet);
            steps.Add(Step(child, properties));
            if (child["result"] is { } name) names[name] = steps.Count - 1;
        }
        return new SvgFilter(region, steps);

        Rect? Area(SvgElement of, bool isInBox, float start, float length)
        {
            var whole = isInBox ? new Size(1, 1) : viewport;
            var place = new Rect(
                Length(of["x"], whole.Width, fontSize, whole.Width * start), Length(of["y"], whole.Height, fontSize, whole.Height * start),
                Length(of["width"], whole.Width, fontSize, whole.Width * length), Length(of["height"], whole.Height, fontSize, whole.Height * length));
            if (!isInBox) return place;
            return box is { } b ? new Rect(b.X + (place.X * b.Width), b.Y + (place.Y * b.Height), place.Width * b.Width, place.Height * b.Height) : null;
        }

        // The step before is what one works on that doesn't say, or says what isn't there.
        int Input(string? name) => name?.Trim() switch
        {
            "SourceGraphic" => SvgFilterStep.Graphic,
            "SourceAlpha" => SvgFilterStep.Alpha,
            { } known when names.TryGetValue(known, out var step) => step,
            _ => steps.Count > 0 ? steps.Count - 1 : SvgFilterStep.Graphic,
        };

        SvgFilterStep Step(SvgElement step, in SvgProperties properties)
        {
            var isLinear = properties.Style.FiltersLight;
            int[] inputs = step.Name switch
            {
                "feFlood" or "feImage" or "feTurbulence" => [],
                "feMerge" => [.. step.Children.Where(c => c.Name == "feMergeNode").Select(c => Input(c["in"]))],
                "feBlend" or "feComposite" => [Input(step["in"]), Input(step["in2"])],
                _ => [Input(step["in"])],
            };
            for (var i = 0; i < inputs.Length && step.Name == "feMerge"; i++) Count();
            var place = Place(step, inputs);
            switch (step.Name)
            {
                case "feFlood":
                    return new SvgFilterStep.Flood(place, isLinear, properties.FloodColor.MultiplyAlpha(properties.FloodOpacity));
                case "feOffset":
                    return new SvgFilterStep.Offset(place, isLinear, inputs, Number(step["dx"], 0) * unit.Width, Number(step["dy"], 0) * unit.Height);
                case "feGaussianBlur":
                    {
                        var (x, y) = Pair(step["stdDeviation"], 0);
                        return new SvgFilterStep.Blur(place, isLinear, inputs, x * unit.Width, y * unit.Height);
                    }
                case "feDropShadow":
                    {
                        var (x, y) = Pair(step["stdDeviation"], 2);
                        return new SvgFilterStep.Shadow(
                            place, isLinear, inputs, Number(step["dx"], 2) * unit.Width, Number(step["dy"], 2) * unit.Height, x * unit.Width, y * unit.Height,
                            properties.FloodColor.MultiplyAlpha(properties.FloodOpacity));
                    }
                case "feMorphology":
                    {
                        var (x, y) = Pair(step["radius"], 0);
                        return new SvgFilterStep.Morphology(place, isLinear, inputs, step["operator"] == "dilate", x * unit.Width, y * unit.Height);
                    }
                case "feColorMatrix":
                    return ColorMatrix(step) is { } matrix ? new SvgFilterStep.ColorMatrix(place, isLinear, inputs, matrix) : new SvgFilterStep.Pass(place, isLinear, inputs);
                case "feComponentTransfer":
                    return new SvgFilterStep.Transfer(place, isLinear, inputs, [Function(step, "feFuncR"), Function(step, "feFuncG"), Function(step, "feFuncB"), Function(step, "feFuncA")]);
                case "feBlend":
                    return new SvgFilterStep.Blend(place, isLinear, inputs, step["mode"] ?? "normal");
                case "feComposite":
                    return new SvgFilterStep.Composite(
                        place, isLinear, inputs, step["operator"] ?? "over",
                        step["operator"] == "arithmetic" ? [Number(step["k1"], 0), Number(step["k2"], 0), Number(step["k3"], 0), Number(step["k4"], 0)] : null);
                case "feMerge":
                    return new SvgFilterStep.Merge(place, isLinear, inputs);
                case "feTile":
                    return new SvgFilterStep.Tiled(place, isLinear, inputs, inputs[0] < 0 ? region : steps[inputs[0]].Region);
                case "feImage" or "feTurbulence" or "feDiffuseLighting" or "feSpecularLighting":
                    // What these would add isn't there; what others make of an element goes on without them.
                    return new SvgFilterStep.Flood(place, isLinear, Colors.Transparent);
                default:
                    return new SvgFilterStep.Pass(place, isLinear, inputs);
            }
        }

        // As large as what it is made of; what is made of the element, or of nothing, is as large as the filter.
        Rect Place(SvgElement step, int[] inputs)
        {
            var place = region;
            if (inputs.Length > 0 && step.Name != "feTile" && Array.TrueForAll(inputs, i => i >= 0))
            {
                place = steps[inputs[0]].Region;
                foreach (var input in inputs) place = SvgGroup.Union(place, steps[input].Region);
            }
            if (Area(step, inBox, 0, 1) is { } own)
            {
                place = new Rect(
                    step["x"] is null ? place.X : own.X, step["y"] is null ? place.Y : own.Y,
                    step["width"] is null ? place.Width : own.Width, step["height"] is null ? place.Height : own.Height);
            }
            return place.IsEmpty ? Rect.Empty : place.Intersect(region);
        }
    }

    private static float Number(string? text, float other) => SvgScanner.TryParseNumber(text, out var number) ? number : other;

    /// <summary>One number for both ways, or one for each; what is negative does nothing.</summary>
    private static (float X, float Y) Pair(string? text, float other)
    {
        if (text is null) return (other, other);
        var numbers = SvgScanner.ParseNumbers(text);
        return numbers.Count switch
        {
            1 => (MathF.Max(0, numbers[0]), MathF.Max(0, numbers[0])),
            2 => (MathF.Max(0, numbers[0]), MathF.Max(0, numbers[1])),
            _ => (0, 0),
        };
    }

    /// <summary>The matrix of a <c>feColorMatrix</c>, five numbers a row; null if it changes nothing.</summary>
    private static float[]? ColorMatrix(SvgElement step)
    {
        var values = SvgScanner.ParseNumbers(step["values"]);
        switch (step["type"])
        {
            case "saturate":
                {
                    if (values.Count != 1) return null;
                    var s = values[0];
                    return
                    [
                        0.213f + (0.787f * s), 0.715f - (0.715f * s), 0.072f - (0.072f * s), 0, 0,
                        0.213f - (0.213f * s), 0.715f + (0.285f * s), 0.072f - (0.072f * s), 0, 0,
                        0.213f - (0.213f * s), 0.715f - (0.715f * s), 0.072f + (0.928f * s), 0, 0,
                        0, 0, 0, 1, 0,
                    ];
                }
            case "hueRotate":
                {
                    if (values.Count != 1) return null;
                    var (sin, cos) = MathF.SinCos(values[0] * (MathF.PI / 180));
                    return
                    [
                        0.213f + (cos * 0.787f) - (sin * 0.213f), 0.715f - (cos * 0.715f) - (sin * 0.715f), 0.072f - (cos * 0.072f) + (sin * 0.928f), 0, 0,
                        0.213f - (cos * 0.213f) + (sin * 0.143f), 0.715f + (cos * 0.285f) + (sin * 0.140f), 0.072f - (cos * 0.072f) - (sin * 0.283f), 0, 0,
                        0.213f - (cos * 0.213f) - (sin * 0.787f), 0.715f - (cos * 0.715f) + (sin * 0.715f), 0.072f + (cos * 0.928f) + (sin * 0.072f), 0, 0,
                        0, 0, 0, 1, 0,
                    ];
                }
            case "luminanceToAlpha":
                return [0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0.2125f, 0.7154f, 0.0721f, 0, 0];
            default:
                return values.Count == 20 ? [.. values] : null;
        }
    }

    /// <summary>What the last function of a name in a <c>feComponentTransfer</c> makes of a value from 0 to 1; null if itself.</summary>
    private static Func<float, float>? Function(SvgElement step, string name)
    {
        if (step.Children.FindLast(c => c.Name == name) is not { } function) return null;
        var values = SvgScanner.ParseNumbers(function["tableValues"]);
        var last = values.Count - 1;
        switch (function["type"])
        {
            case "table" when last >= 0:
                return value =>
                {
                    if (value >= 1 || last == 0) return values[last];
                    var at = value * last;
                    var index = (int)at;
                    return float.Lerp(values[index], values[index + 1], at - index);
                };
            case "discrete" when last >= 0:
                return value => values[Math.Min((int)(value * values.Count), last)];
            case "linear":
                {
                    float slope = Number(function["slope"], 1), intercept = Number(function["intercept"], 0);
                    return value => (value * slope) + intercept;
                }
            case "gamma":
                {
                    float amplitude = Number(function["amplitude"], 1), exponent = Number(function["exponent"], 1), offset = Number(function["offset"], 0);
                    return value => (amplitude * MathF.Pow(value, exponent)) + offset;
                }
            default:
                return null;
        }
    }

    /// <summary>The style of an element that isn't drawn where it is, from the ones it is in.</summary>
    private SvgStyle StyleOf(SvgElement element)
    {
        if (_styles.TryGetValue(element, out var style)) return style;
        style = SvgProperties.Of(element, element.Parent is { } parent ? StyleOf(parent) : SvgStyle.Initial(_current), _sheet).Style;
        _styles.Add(element, style);
        return style;
    }
}
