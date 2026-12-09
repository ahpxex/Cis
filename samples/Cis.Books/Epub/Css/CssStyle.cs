namespace Cis.Books.Epub;

/// <summary>
/// An element's computed style, of the properties read here (<see cref="CssProperty"/>): lengths in CSS pixels, as
/// CSS computes them; the converter turns them into ems of the body text.
/// </summary>
internal sealed class CssStyle
{
    /// <summary>The width percentages are taken of, in pixels: a page of a book is about thirty ems of 16-pixel text wide, whatever the screen.</summary>
    public const float NominalWidth = 480;

    /// <summary>The style an element without a parent inherits from: every property's initial value.</summary>
    public static CssStyle Initial { get; } = new();

    // Inherited.
    public float FontSize { get; private set; } = 16;

    public float FontWeight { get; private set; } = 400;

    public bool Italic { get; private set; }

    public bool SmallCaps { get; private set; }

    public bool Monospace { get; private set; }

    public CssWhiteSpace WhiteSpace { get; private set; }

    public CssTextAlign TextAlign { get; private set; }

    public float TextIndent { get; private set; }

    public CssListStyle ListStyle { get; private set; } = CssListStyle.Disc;

    // Not inherited.
    public CssDisplay Display { get; private set; }

    public float MarginTop { get; private set; }

    public float MarginRight { get; private set; }

    public float MarginBottom { get; private set; }

    public float MarginLeft { get; private set; }

    public float PaddingTop { get; private set; }

    public float PaddingRight { get; private set; }

    public float PaddingBottom { get; private set; }

    public float PaddingLeft { get; private set; }

    public CssVerticalAlign VerticalAlign { get; private set; }

    /// <summary>How far the element's baseline is raised above its parent's, in pixels (lowered, if negative).</summary>
    public float BaselineShift { get; private set; }

    /// <summary>The decoration lines drawn through its text: its own and its ancestors', which CSS carries down (1 underline, 2 line-through).</summary>
    public int Decorations { get; private set; }

    public bool BreakBefore { get; private set; }

    public bool BreakAfter { get; private set; }

    /// <summary>Its width as a fraction of the page's; null for <c>auto</c>.</summary>
    public float? Width { get; private set; }

    /// <summary>
    /// The style of an element whose parent's is <paramref name="parent"/>, from the values declared for it
    /// (<paramref name="declared"/>, by <see cref="CssProperty"/>, null where nothing is). <paramref name="rootFontSize"/>
    /// is what <c>rem</c> is of.
    /// </summary>
    public static CssStyle Compute(CssStyle parent, ReadOnlySpan<CssValue?> declared, float rootFontSize)
    {
        var style = new CssStyle
        {
            FontSize = parent.FontSize,
            FontWeight = parent.FontWeight,
            Italic = parent.Italic,
            SmallCaps = parent.SmallCaps,
            Monospace = parent.Monospace,
            WhiteSpace = parent.WhiteSpace,
            TextAlign = parent.TextAlign,
            TextIndent = parent.TextIndent,
            ListStyle = parent.ListStyle,
            Decorations = parent.Decorations,
        };
        // The font's size first: ems of the other properties are of it.
        if (declared[(int)CssProperty.FontSize] is { } fontSize) style.FontSize = Math.Clamp(FontSizeOf(fontSize, parent, rootFontSize), 1, 1000);
        for (var p = 0; p < declared.Length; p++)
        {
            if (declared[p] is not { } value || p == (int)CssProperty.FontSize) continue;
            style.Apply((CssProperty)p, value, parent, rootFontSize);
        }
        return style;
    }

    private static float FontSizeOf(CssValue value, CssStyle parent, float root) => value switch
    {
        { Kind: CssValueKind.Inherit or CssValueKind.Unset } => parent.FontSize,
        { Kind: CssValueKind.Initial } => 16,
        { Unit: CssUnit.Em } => value.Number * parent.FontSize,
        { Unit: CssUnit.Percent } => value.Number / 100 * parent.FontSize,
        { Unit: CssUnit.Rem } => value.Number * root,
        _ => value.Number,
    };

    /// <summary>A length in pixels: ems of this style's font, percentages of the nominal page width.</summary>
    private float Pixels(CssValue value, float root) => value.Unit switch
    {
        CssUnit.Em => value.Number * FontSize,
        CssUnit.Rem => value.Number * root,
        CssUnit.Percent => value.Number / 100 * NominalWidth,
        CssUnit.Auto => 0,
        _ => value.Number,
    };

    private void Apply(CssProperty property, CssValue value, CssStyle parent, float root)
    {
        // inherit takes the parent's value; initial and (for properties not inherited) unset, the initial one.
        var source = value.Kind switch
        {
            CssValueKind.Inherit => parent,
            CssValueKind.Initial => Initial,
            CssValueKind.Unset => IsInherited(property) ? parent : Initial,
            _ => null,
        };
        if (source is not null)
        {
            CopyFrom(property, source);
            return;
        }
        switch (property)
        {
            case CssProperty.Display:
                Display = (CssDisplay)value.Keyword;
                break;
            case CssProperty.WhiteSpace:
                WhiteSpace = (CssWhiteSpace)value.Keyword;
                break;
            case CssProperty.FontWeight:
                FontWeight = value.Kind == CssValueKind.Number ? value.Number : value.Keyword > 0 ? Bolder(parent.FontWeight) : Lighter(parent.FontWeight);
                break;
            case CssProperty.FontStyle:
                Italic = value.Keyword != 0;
                break;
            case CssProperty.FontVariant:
                SmallCaps = value.Keyword != 0;
                break;
            case CssProperty.FontFamily:
                Monospace = value.Keyword != 0;
                break;
            case CssProperty.TextAlign:
                TextAlign = (CssTextAlign)value.Keyword;
                break;
            case CssProperty.TextIndent:
                TextIndent = Pixels(value, root);
                break;
            case CssProperty.TextDecoration:
                Decorations = parent.Decorations | value.Keyword;
                break;
            case CssProperty.VerticalAlign:
                VerticalAlign = (CssVerticalAlign)value.Keyword;
                // Raised or lowered by a share of the parent's size, as browsers do, or by the length given.
                BaselineShift = VerticalAlign switch
                {
                    CssVerticalAlign.Super => parent.FontSize / 3,
                    CssVerticalAlign.Sub => -parent.FontSize / 5,
                    CssVerticalAlign.Length => Pixels(value, root),
                    _ => 0,
                };
                break;
            case CssProperty.ListStyleType:
                ListStyle = (CssListStyle)value.Keyword;
                break;
            case CssProperty.MarginTop:
                MarginTop = Pixels(value, root);
                break;
            case CssProperty.MarginRight:
                MarginRight = Pixels(value, root);
                break;
            case CssProperty.MarginBottom:
                MarginBottom = Pixels(value, root);
                break;
            case CssProperty.MarginLeft:
                MarginLeft = Pixels(value, root);
                break;
            case CssProperty.PaddingTop:
                PaddingTop = Pixels(value, root);
                break;
            case CssProperty.PaddingRight:
                PaddingRight = Pixels(value, root);
                break;
            case CssProperty.PaddingBottom:
                PaddingBottom = Pixels(value, root);
                break;
            case CssProperty.PaddingLeft:
                PaddingLeft = Pixels(value, root);
                break;
            case CssProperty.BreakBefore:
                BreakBefore = value.Keyword != 0;
                break;
            case CssProperty.BreakAfter:
                BreakAfter = value.Keyword != 0;
                break;
            case CssProperty.Width:
                Width = value.Unit == CssUnit.Auto ? null : value.Unit == CssUnit.Percent ? value.Number / 100 : Pixels(value, root) / NominalWidth;
                break;
        }
    }

    private static bool IsInherited(CssProperty property) => property is CssProperty.WhiteSpace or CssProperty.FontWeight or CssProperty.FontStyle
        or CssProperty.FontVariant or CssProperty.FontFamily or CssProperty.TextAlign or CssProperty.TextIndent or CssProperty.ListStyleType;

    private void CopyFrom(CssProperty property, CssStyle source)
    {
        switch (property)
        {
            case CssProperty.Display: Display = source.Display; break;
            case CssProperty.WhiteSpace: WhiteSpace = source.WhiteSpace; break;
            case CssProperty.FontWeight: FontWeight = source.FontWeight; break;
            case CssProperty.FontStyle: Italic = source.Italic; break;
            case CssProperty.FontVariant: SmallCaps = source.SmallCaps; break;
            case CssProperty.FontFamily: Monospace = source.Monospace; break;
            case CssProperty.TextAlign: TextAlign = source.TextAlign; break;
            case CssProperty.TextIndent: TextIndent = source.TextIndent; break;
            // Lines carried down from ancestors are drawn whatever the element says; only its own are reset.
            case CssProperty.TextDecoration: Decorations |= source.Decorations; break;
            case CssProperty.VerticalAlign:
                VerticalAlign = source.VerticalAlign;
                BaselineShift = source.BaselineShift;
                break;
            case CssProperty.ListStyleType: ListStyle = source.ListStyle; break;
            case CssProperty.MarginTop: MarginTop = source.MarginTop; break;
            case CssProperty.MarginRight: MarginRight = source.MarginRight; break;
            case CssProperty.MarginBottom: MarginBottom = source.MarginBottom; break;
            case CssProperty.MarginLeft: MarginLeft = source.MarginLeft; break;
            case CssProperty.PaddingTop: PaddingTop = source.PaddingTop; break;
            case CssProperty.PaddingRight: PaddingRight = source.PaddingRight; break;
            case CssProperty.PaddingBottom: PaddingBottom = source.PaddingBottom; break;
            case CssProperty.PaddingLeft: PaddingLeft = source.PaddingLeft; break;
            case CssProperty.BreakBefore: BreakBefore = source.BreakBefore; break;
            case CssProperty.BreakAfter: BreakAfter = source.BreakAfter; break;
            case CssProperty.Width: Width = source.Width; break;
        }
    }

    // CSS's table for relative weights.
    private static float Bolder(float weight) => weight < 350 ? 400 : weight < 550 ? 700 : weight < 900 ? 900 : weight;

    private static float Lighter(float weight) => weight < 100 ? weight : weight < 550 ? 100 : weight < 750 ? 400 : 700;
}
