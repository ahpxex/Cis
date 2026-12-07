using Cis.Graphics;

namespace Cis.Text;

/// <summary>Which face of a family a description chose, and the values of width, weight and slant it chose there.</summary>
/// <param name="Index">The face's position in the family.</param>
/// <param name="Italic">The italic value chosen (CSS's: 1 for italic), when the style was matched on italics.</param>
/// <param name="Oblique">The oblique angle chosen, in degrees, clockwise when positive, when matched on obliques.</param>
/// <param name="ByOblique">Whether the style was matched on oblique angles rather than italic values.</param>
internal readonly record struct FontMatch(int Index, float Width, float Weight, float Italic, float Oblique, bool ByOblique);

/// <summary>
/// CSS's font matching (CSS Fonts 4, §5.2 "Matching font styles"): the faces of a family are narrowed by width, then
/// style, then weight, each to the faces that hold the value closest to the one asked for, by the search order CSS
/// gives each property. A variable face counts as a face at every value its axes reach (<c>wdth</c>, <c>wght</c>,
/// <c>ital</c>, <c>slnt</c>); the values chosen then set those axes, and <c>opsz</c> follows the text's size.
/// </summary>
/// <remarks>
/// A face's style, without axes for it: an upright face is oblique 0 and italic 0, an italic face italic 1, and an
/// oblique face oblique at its <see cref="FontFace.ItalicAngle"/> (or 14 degrees where it gives none). Faces are not
/// synthesized: a family with no bold face gives its heaviest for bold, drawn as it is.
/// </remarks>
internal static class FontMatcher
{
    /// <summary>CSS's threshold between a slight slant, for which slighter ones are preferred, and a strong one.</summary>
    private const float ObliqueThreshold = 11f;

    /// <summary>Chooses a face from <paramref name="faces"/> (not empty); of faces that match equally, the first.</summary>
    public static FontMatch Match(IReadOnlyList<FontFace> faces, FontDescription description)
    {
        ArgumentOutOfRangeException.ThrowIfZero(faces.Count);
        var candidates = new List<int>(faces.Count);
        for (var i = 0; i < faces.Count; i++) candidates.Add(i);

        var width = description.Width;
        var chosenWidth = Search(faces, candidates, WidthOf, width <= 100
            ? [new(width, float.NegativeInfinity), new(width, float.PositiveInfinity)]
            : [new(width, float.PositiveInfinity), new(width, float.NegativeInfinity)]);
        candidates.RemoveAll(i => !WidthOf(faces[i]).Contains(chosenWidth));

        var (italic, oblique, byOblique) = MatchStyle(faces, candidates, description);

        var weight = description.Weight;
        Step[] weightSteps = weight switch
        {
            >= 400 and <= 500 => [new(weight, 500), new(weight, float.NegativeInfinity), new(500, float.PositiveInfinity)],
            < 400 => [new(weight, float.NegativeInfinity), new(weight, float.PositiveInfinity)],
            _ => [new(weight, float.PositiveInfinity), new(weight, float.NegativeInfinity)],
        };
        var chosenWeight = Search(faces, candidates, WeightOf, weightSteps);
        candidates.RemoveAll(i => !WeightOf(faces[i]).Contains(chosenWeight));

        return new FontMatch(candidates[0], chosenWidth, chosenWeight, italic, oblique, byOblique);
    }

    /// <summary>
    /// The style step: the search orders CSS gives italic, oblique (by angle: from 11 degrees, steeper angles first;
    /// below it, slighter ones; below 0, the same mirrored) and normal requests, each going on to the other scale and
    /// then to the opposite slant where the first finds nothing. Leaves the faces holding the value found.
    /// </summary>
    private static (float Italic, float Oblique, bool ByOblique) MatchStyle(IReadOnlyList<FontFace> faces, List<int> candidates, FontDescription description)
    {
        Phase[] phases;
        var sign = 1f;
        switch (description.Style)
        {
            case FontStyle.Italic:
                phases =
                [
                    new(false, [new(1, float.PositiveInfinity), new(1, 0, Exclusive: true)]),
                    new(true, [new(ObliqueThreshold, float.PositiveInfinity), new(ObliqueThreshold, 0, Exclusive: true)]),
                    new(false, [new(0, float.NegativeInfinity)]),
                    new(true, [new(0, float.NegativeInfinity)]),
                ];
                break;
            case FontStyle.Oblique:
                // A negative angle follows the steps for a positive one, with every value negated.
                sign = description.ObliqueAngle < 0 ? -1 : 1;
                var angle = Math.Abs(description.ObliqueAngle);
                phases = angle >= ObliqueThreshold
                    ?
                    [
                        new(true, [new(angle, float.PositiveInfinity), new(angle, 0, Exclusive: true)]),
                        new(false, [new(1, float.PositiveInfinity), new(1, 0, Exclusive: true)]),
                        new(true, [new(0, float.NegativeInfinity)]),
                        new(false, [new(0, float.NegativeInfinity)]),
                    ]
                    :
                    [
                        new(true, [new(angle, angle), new(angle, 0, Exclusive: true), new(angle, float.PositiveInfinity)]),
                        new(false, [new(1, 0, Exclusive: true), new(1, float.PositiveInfinity)]),
                        new(true, [new(0, float.NegativeInfinity)]),
                        new(false, [new(0, float.NegativeInfinity)]),
                    ];
                break;
            default:
                phases =
                [
                    new(true, [new(0, float.PositiveInfinity)]),
                    new(false, [new(0, float.PositiveInfinity)]),
                    new(true, [new(0, float.NegativeInfinity)]),
                    new(false, [new(0, float.NegativeInfinity)]),
                ];
                break;
        }

        foreach (var phase in phases)
        {
            Func<FontFace, Range> scale = phase.Oblique
                ? face => ObliqueOf(face).Scaled(sign)
                : face => ItalicOf(face).Scaled(sign);
            var value = Search(faces, candidates, scale, phase.Steps);
            if (float.IsNaN(value)) continue;
            candidates.RemoveAll(i => !scale(faces[i]).Contains(value));
            return phase.Oblique ? (0, sign * value, true) : (sign * value, 0, false);
        }
        // Every face has a value on one scale or the other, and the last two phases reach all of them.
        throw new InvalidOperationException("No face has a style.");
    }

    /// <summary>
    /// Axis values for the matched face, one per axis in the face's order: <c>wdth</c>, <c>wght</c>, <c>ital</c> and
    /// <c>slnt</c> as matched, <c>opsz</c> at <paramref name="size"/> if the description asks for optical sizing (and
    /// the size is positive), each clamped to its axis; then the description's own values; the rest at their defaults.
    /// </summary>
    public static FontVariation[] Variations(FontFace face, in FontMatch match, FontDescription description, float size)
    {
        var axes = face.Axes;
        var variations = new FontVariation[axes.Count];
        for (var i = 0; i < axes.Count; i++)
        {
            var axis = axes[i];
            var value = axis.Tag switch
            {
                "wdth" => match.Width,
                "wght" => match.Weight,
                "ital" => match.ByOblique ? 0 : match.Italic,
                // slnt is counter-clockwise, CSS's angles clockwise.
                "slnt" => match.ByOblique ? -match.Oblique : 0,
                "opsz" when description.OpticalSizing && size > 0 && float.IsFinite(size) => size,
                _ => axis.Default,
            };
            foreach (var setting in description.Variations)
            {
                if (setting.Tag == axis.Tag) value = setting.Value;
            }
            variations[i] = new FontVariation(axis.Tag, Math.Clamp(value, axis.Minimum, axis.Maximum));
        }
        return variations;
    }

    private static Range WidthOf(FontFace face) => AxisRange(face, "wdth") ?? Range.At(WidthPercent(face.Width));

    private static Range WeightOf(FontFace face) => AxisRange(face, "wght") ?? Range.At(face.Weight);

    private static Range ItalicOf(FontFace face) =>
        AxisRange(face, "ital") ?? face.Style switch
        {
            FontStyle.Italic => Range.At(1),
            FontStyle.Normal => Range.At(0),
            _ => Range.None,
        };

    private static Range ObliqueOf(FontFace face)
    {
        if (AxisRange(face, "slnt") is { } slant) return new Range(-slant.Max, -slant.Min);
        return face.Style switch
        {
            FontStyle.Oblique => Range.At(face.ItalicAngle != 0 ? -face.ItalicAngle : FontDescription.DefaultObliqueAngle),
            FontStyle.Normal => Range.At(0),
            _ => Range.None,
        };
    }

    private static Range? AxisRange(FontFace face, string tag)
    {
        foreach (var axis in face.Axes)
        {
            if (axis.Tag == tag) return new Range(axis.Minimum, axis.Maximum);
        }
        return null;
    }

    /// <summary>The percentage of normal width CSS maps each OS/2 width class to.</summary>
    private static float WidthPercent(int widthClass) => widthClass switch
    {
        1 => 50,
        2 => 62.5f,
        3 => 75,
        4 => 87.5f,
        6 => 112.5f,
        7 => 125,
        8 => 150,
        9 => 200,
        _ => 100,
    };

    /// <summary>
    /// Runs the steps in order, and in the first that finds any, returns the value the candidates' ranges reach first
    /// going from the step's start toward its end; NaN when none does.
    /// </summary>
    private static float Search(IReadOnlyList<FontFace> faces, List<int> candidates, Func<FontFace, Range> rangeOf, ReadOnlySpan<Step> steps)
    {
        foreach (var step in steps)
        {
            var best = float.NaN;
            foreach (var index in candidates)
            {
                var value = step.First(rangeOf(faces[index]));
                if (float.IsNaN(value)) continue;
                if (float.IsNaN(best) || Math.Abs(value - step.From) < Math.Abs(best - step.From)) best = value;
            }
            if (!float.IsNaN(best)) return best;
        }
        return float.NaN;
    }

    /// <summary>A closed range of values a face holds on one scale; empty (NaN) where it holds none.</summary>
    private readonly record struct Range(float Min, float Max)
    {
        public static Range None => new(float.NaN, float.NaN);

        public static Range At(float value) => new(value, value);

        public bool Contains(float value) => value >= Min && value <= Max;

        public Range Scaled(float sign) => sign > 0 ? this : new Range(-Max, -Min);
    }

    /// <summary>
    /// Values from <see cref="From"/> toward <see cref="To"/>, both included, except that a step going down with
    /// <see cref="Exclusive"/> leaves out <see cref="To"/> (CSS's "until 0 is hit", for positive values only; no
    /// step going up stops short of its end).
    /// </summary>
    private readonly record struct Step(float From, float To, bool Exclusive = false)
    {
        /// <summary>The first value of the step that <paramref name="range"/> holds, or NaN.</summary>
        public float First(Range range)
        {
            if (float.IsNaN(range.Min)) return float.NaN;
            if (From <= To)
            {
                var value = Math.Max(range.Min, From);
                return value <= Math.Min(range.Max, To) ? value : float.NaN;
            }
            var down = Math.Min(range.Max, From);
            return down >= Math.Max(range.Min, To) && !(Exclusive && down <= To) ? down : float.NaN;
        }
    }

    private readonly record struct Phase(bool Oblique, Step[] Steps);
}
