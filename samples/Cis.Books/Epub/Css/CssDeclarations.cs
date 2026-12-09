namespace Cis.Books.Epub;

/// <summary>The properties a book's styles are read for: the ones that place and set its text. Others are left out.</summary>
internal enum CssProperty : byte
{
    Display,
    WhiteSpace,
    FontSize,
    FontWeight,
    FontStyle,
    FontVariant,
    FontFamily,
    TextAlign,
    TextIndent,
    TextDecoration,
    VerticalAlign,
    ListStyleType,
    MarginTop,
    MarginRight,
    MarginBottom,
    MarginLeft,
    PaddingTop,
    PaddingRight,
    PaddingBottom,
    PaddingLeft,
    BreakBefore,
    BreakAfter,
    Width,
}

internal enum CssDisplay : byte
{
    Inline,
    Block,
    ListItem,
    None,
}

internal enum CssWhiteSpace : byte
{
    /// <summary>Runs of white space are one space, and lines wrap.</summary>
    Normal,

    /// <summary>White space is kept, and line breaks.</summary>
    Pre,

    /// <summary>Runs of spaces are one, but line breaks are kept.</summary>
    PreLine,
}

internal enum CssTextAlign : byte
{
    Start,
    End,
    Left,
    Right,
    Center,
    Justify,
}

internal enum CssVerticalAlign : byte
{
    Baseline,
    Super,
    Sub,

    /// <summary>Raised by a length (<see cref="CssValue.Number"/>, <see cref="CssValue.Unit"/>).</summary>
    Length,
}

internal enum CssListStyle : byte
{
    None,
    Disc,
    Circle,
    Square,
    Decimal,
    DecimalLeadingZero,
    LowerRoman,
    UpperRoman,
    LowerAlpha,
    UpperAlpha,
    LowerGreek,
}

/// <summary>A length's unit, as read: lengths in absolute units are read into pixels (CSS's, 1/96 inch).</summary>
internal enum CssUnit : byte
{
    None,
    Px,
    Em,
    Rem,
    Percent,
    Auto,
}

internal enum CssValueKind : byte
{
    /// <summary>One of the property's keywords: <see cref="CssValue.Keyword"/>, the value of its enum.</summary>
    Keyword,

    /// <summary>A length or percentage: <see cref="CssValue.Number"/> in <see cref="CssValue.Unit"/>.</summary>
    Length,

    /// <summary>A number with no unit (a font's weight).</summary>
    Number,
    Inherit,
    Initial,
    Unset,
}

/// <summary>A property's value as declared, read: a keyword, a length or a number, or one of the keywords every property takes.</summary>
internal readonly record struct CssValue(CssValueKind Kind, int Keyword = 0, float Number = 0, CssUnit Unit = CssUnit.None)
{
    public static CssValue Of(int keyword) => new(CssValueKind.Keyword, keyword);

    public static CssValue Length(float number, CssUnit unit) => new(CssValueKind.Length, Number: number, Unit: unit);
}

/// <summary>A declaration of a property's value, and whether it is <c>!important</c>.</summary>
internal readonly record struct CssDeclaration(CssProperty Property, CssValue Value, bool Important);

/// <summary>
/// Reads declarations (<c>margin: 1em auto; font-weight: bold</c>) into the values of the properties in
/// <see cref="CssProperty"/>, shorthands into their parts. A declaration of another property, or a value this doesn't
/// read, is left out whole: never read as something near it.
/// </summary>
internal static class CssDeclarations
{
    // Font sizes the keywords stand for, in pixels, as browsers have them (medium is 16).
    private static readonly Dictionary<string, float> s_absoluteSizes = new(StringComparer.Ordinal)
    {
        ["xx-small"] = 9,
        ["x-small"] = 10,
        ["small"] = 13,
        ["medium"] = 16,
        ["large"] = 18,
        ["x-large"] = 24,
        ["xx-large"] = 32,
        ["xxx-large"] = 48,
    };

    // Families set in a monospaced face (generic, or a monospaced font books name).
    private static readonly HashSet<string> s_monospaceFamilies = new(StringComparer.OrdinalIgnoreCase)
    {
        "monospace", "courier", "courier new", "consolas", "menlo", "monaco", "lucida console", "lucida sans typewriter", "andale mono",
        "dejavu sans mono", "liberation mono", "source code pro", "sf mono", "ui-monospace",
    };

    /// <summary>Adds the declarations in <paramref name="block"/> (the inside of a rule's braces, or a style attribute) to <paramref name="declarations"/>.</summary>
    public static void Parse(string block, List<CssDeclaration> declarations)
    {
        var tokens = new List<CssToken>();
        foreach (var part in CssSyntax.SplitTopLevel(block, ';'))
        {
            var colon = part.IndexOf(':', StringComparison.Ordinal);
            if (colon <= 0) continue;
            var name = part[..colon].Trim().ToLowerInvariant();
            var value = part[(colon + 1)..].Trim();
            var important = false;
            var bang = CssSyntax.FindTopLevel(value, 0, ['!']);
            if (bang < value.Length)
            {
                if (!value[(bang + 1)..].Trim().Equals("important", StringComparison.OrdinalIgnoreCase)) continue;
                important = true;
                value = value[..bang].Trim();
            }
            if (value.Length == 0 || !CssSyntax.TryTokenize(value, tokens)) continue;
            Read(name, tokens, important, declarations);
        }
    }

    private static void Read(string name, List<CssToken> tokens, bool important, List<CssDeclaration> declarations)
    {
        void Add(CssProperty property, CssValue value) => declarations.Add(new CssDeclaration(property, value, important));

        // Keywords every property takes, for longhands and shorthands alike.
        if (tokens is [{ Kind: CssTokenKind.Ident, Text: "inherit" or "initial" or "unset" or "revert" } global])
        {
            var kind = global.Text switch { "inherit" => CssValueKind.Inherit, "initial" => CssValueKind.Initial, _ => CssValueKind.Unset };
            foreach (var property in Longhands(name)) Add(property, new CssValue(kind));
            return;
        }

        switch (name)
        {
            case "display":
                if (Display(tokens) is { } display) Add(CssProperty.Display, CssValue.Of((int)display));
                break;
            case "white-space":
                if (Single(tokens) is { } space && WhiteSpace(space) is { } whiteSpace) Add(CssProperty.WhiteSpace, CssValue.Of((int)whiteSpace));
                break;
            case "font-size":
                if (tokens.Count == 1 && FontSize(tokens[0]) is { } size) Add(CssProperty.FontSize, size);
                break;
            case "font-weight":
                if (tokens.Count == 1 && FontWeight(tokens[0]) is { } weight) Add(CssProperty.FontWeight, weight);
                break;
            case "font-style":
                if (Single(tokens) is "normal" or "italic" or "oblique") Add(CssProperty.FontStyle, CssValue.Of(tokens[0].Text == "normal" ? 0 : 1));
                break;
            case "font-variant" or "font-variant-caps":
                if (Single(tokens) is "normal" or "small-caps" or "all-small-caps") Add(CssProperty.FontVariant, CssValue.Of(tokens[0].Text == "normal" ? 0 : 1));
                break;
            case "font-family":
                if (FontFamily(tokens, 0) is { } family) Add(CssProperty.FontFamily, family);
                break;
            case "font":
                Font(tokens, Add);
                break;
            case "text-align":
                if (Single(tokens) is { } align && TextAlign(align) is { } textAlign) Add(CssProperty.TextAlign, CssValue.Of((int)textAlign));
                break;
            case "text-indent":
                if (tokens.Count == 1 && Length(tokens[0], allowAuto: false, allowNegative: true) is { } indent) Add(CssProperty.TextIndent, indent);
                break;
            case "text-decoration" or "text-decoration-line":
                if (Decoration(tokens) is { } decoration) Add(CssProperty.TextDecoration, decoration);
                break;
            case "vertical-align":
                if (tokens.Count == 1 && VerticalAlign(tokens[0]) is { } vertical) Add(CssProperty.VerticalAlign, vertical);
                break;
            case "list-style-type":
                if (Single(tokens) is { } type && ListStyle(type) is { } listStyle) Add(CssProperty.ListStyleType, CssValue.Of((int)listStyle));
                break;
            case "list-style":
                ListStyleShorthand(tokens, Add);
                break;
            case "margin" or "padding":
                Box(tokens, name == "margin", Add);
                break;
            case "margin-top" or "margin-right" or "margin-bottom" or "margin-left" or "padding-top" or "padding-right" or "padding-bottom" or "padding-left":
                {
                    var margin = name.StartsWith("margin", StringComparison.Ordinal);
                    if (tokens.Count == 1 && Length(tokens[0], allowAuto: margin, allowNegative: margin) is { } side) Add(Longhands(name)[0], side);
                    break;
                }
            case "page-break-before" or "break-before" or "page-break-after" or "break-after":
                if (Single(tokens) is { } breaking && Break(breaking) is { } isBreak)
                {
                    Add(name.EndsWith("before", StringComparison.Ordinal) ? CssProperty.BreakBefore : CssProperty.BreakAfter, CssValue.Of(isBreak ? 1 : 0));
                }
                break;
            case "width":
                if (tokens.Count == 1 && Length(tokens[0], allowAuto: true, allowNegative: false) is { } width) Add(CssProperty.Width, width);
                break;
        }
    }

    /// <summary>The longhands a property name sets (itself, if it is one); none for a property not read here.</summary>
    private static CssProperty[] Longhands(string name) => name switch
    {
        "display" => [CssProperty.Display],
        "white-space" => [CssProperty.WhiteSpace],
        "font-size" => [CssProperty.FontSize],
        "font-weight" => [CssProperty.FontWeight],
        "font-style" => [CssProperty.FontStyle],
        "font-variant" or "font-variant-caps" => [CssProperty.FontVariant],
        "font-family" => [CssProperty.FontFamily],
        "font" => [CssProperty.FontStyle, CssProperty.FontVariant, CssProperty.FontWeight, CssProperty.FontSize, CssProperty.FontFamily],
        "text-align" => [CssProperty.TextAlign],
        "text-indent" => [CssProperty.TextIndent],
        "text-decoration" or "text-decoration-line" => [CssProperty.TextDecoration],
        "vertical-align" => [CssProperty.VerticalAlign],
        "list-style-type" or "list-style" => [CssProperty.ListStyleType],
        "margin" => [CssProperty.MarginTop, CssProperty.MarginRight, CssProperty.MarginBottom, CssProperty.MarginLeft],
        "padding" => [CssProperty.PaddingTop, CssProperty.PaddingRight, CssProperty.PaddingBottom, CssProperty.PaddingLeft],
        "margin-top" => [CssProperty.MarginTop],
        "margin-right" => [CssProperty.MarginRight],
        "margin-bottom" => [CssProperty.MarginBottom],
        "margin-left" => [CssProperty.MarginLeft],
        "padding-top" => [CssProperty.PaddingTop],
        "padding-right" => [CssProperty.PaddingRight],
        "padding-bottom" => [CssProperty.PaddingBottom],
        "padding-left" => [CssProperty.PaddingLeft],
        "page-break-before" or "break-before" => [CssProperty.BreakBefore],
        "page-break-after" or "break-after" => [CssProperty.BreakAfter],
        "width" => [CssProperty.Width],
        _ => [],
    };

    private static string? Single(List<CssToken> tokens) => tokens is [{ Kind: CssTokenKind.Ident } token] ? token.Text : null;

    private static CssDisplay? Display(List<CssToken> tokens)
    {
        // The two-keyword forms ("block flow", "inline flow-root") are read by their outer keyword.
        if (tokens.Count is 0 or > 2 || tokens.Any(token => token.Kind != CssTokenKind.Ident)) return null;
        return tokens[0].Text switch
        {
            "none" => CssDisplay.None,
            "inline" or "inline-block" or "inline-flex" or "inline-grid" or "inline-table" or "contents" or "ruby" => CssDisplay.Inline,
            "list-item" => CssDisplay.ListItem,
            "block" or "flex" or "grid" or "flow-root" or "table" or "table-row" or "table-cell" or "table-caption" or "table-row-group"
                or "table-header-group" or "table-footer-group" or "table-column" or "table-column-group" => CssDisplay.Block,
            _ => null,
        };
    }

    private static CssWhiteSpace? WhiteSpace(string keyword) => keyword switch
    {
        "normal" or "nowrap" => CssWhiteSpace.Normal,
        "pre" or "pre-wrap" or "break-spaces" => CssWhiteSpace.Pre,
        "pre-line" => CssWhiteSpace.PreLine,
        _ => null,
    };

    private static CssTextAlign? TextAlign(string keyword) => keyword switch
    {
        "start" => CssTextAlign.Start,
        "end" => CssTextAlign.End,
        "left" => CssTextAlign.Left,
        "right" => CssTextAlign.Right,
        "center" or "-webkit-center" or "-moz-center" => CssTextAlign.Center,
        "justify" => CssTextAlign.Justify,
        _ => null,
    };

    private static CssListStyle? ListStyle(string keyword) => keyword switch
    {
        "none" => CssListStyle.None,
        "disc" => CssListStyle.Disc,
        "circle" => CssListStyle.Circle,
        "square" => CssListStyle.Square,
        "decimal" => CssListStyle.Decimal,
        "decimal-leading-zero" => CssListStyle.DecimalLeadingZero,
        "lower-roman" => CssListStyle.LowerRoman,
        "upper-roman" => CssListStyle.UpperRoman,
        "lower-alpha" or "lower-latin" => CssListStyle.LowerAlpha,
        "upper-alpha" or "upper-latin" => CssListStyle.UpperAlpha,
        "lower-greek" => CssListStyle.LowerGreek,
        _ => null,
    };

    private static bool? Break(string keyword) => keyword switch
    {
        "always" or "page" or "left" or "right" or "recto" or "verso" => true,
        "auto" or "avoid" or "avoid-page" or "avoid-column" or "column" => false,
        _ => null,
    };

    /// <summary>A length: a dimension in a unit read here, a percentage, a 0 without one, or <c>auto</c> where it is allowed.</summary>
    public static CssValue? Length(CssToken token, bool allowAuto, bool allowNegative)
    {
        CssValue? value = token.Kind switch
        {
            CssTokenKind.Number when token.Number == 0 => CssValue.Length(0, CssUnit.Px),
            CssTokenKind.Percentage => CssValue.Length(token.Number, CssUnit.Percent),
            CssTokenKind.Ident when allowAuto && token.Text == "auto" => CssValue.Length(0, CssUnit.Auto),
            CssTokenKind.Dimension => token.Text switch
            {
                "px" => CssValue.Length(token.Number, CssUnit.Px),
                "em" => CssValue.Length(token.Number, CssUnit.Em),
                "rem" => CssValue.Length(token.Number, CssUnit.Rem),
                // An x-height and a "0"'s advance, as browsers take them when a font doesn't say: half an em.
                "ex" or "ch" => CssValue.Length(token.Number / 2, CssUnit.Em),
                "pt" => CssValue.Length(token.Number * 96 / 72, CssUnit.Px),
                "pc" => CssValue.Length(token.Number * 16, CssUnit.Px),
                "in" => CssValue.Length(token.Number * 96, CssUnit.Px),
                "cm" => CssValue.Length(token.Number * 96 / 2.54f, CssUnit.Px),
                "mm" => CssValue.Length(token.Number * 96 / 25.4f, CssUnit.Px),
                "q" => CssValue.Length(token.Number * 96 / 101.6f, CssUnit.Px),
                _ => null,
            },
            _ => null,
        };
        if (value is { } length && (!float.IsFinite(length.Number) || (!allowNegative && length.Number < 0))) return null;
        return value;
    }

    private static CssValue? FontSize(CssToken token)
    {
        if (token.Kind == CssTokenKind.Ident)
        {
            if (s_absoluteSizes.TryGetValue(token.Text, out var pixels)) return CssValue.Length(pixels, CssUnit.Px);
            // Relative to the parent's size, by the ratio between neighbouring keywords.
            return token.Text switch
            {
                "smaller" => CssValue.Length(100 / 1.2f, CssUnit.Percent),
                "larger" => CssValue.Length(120, CssUnit.Percent),
                _ => null,
            };
        }
        return Length(token, allowAuto: false, allowNegative: false);
    }

    private static CssValue? FontWeight(CssToken token) => token switch
    {
        { Kind: CssTokenKind.Number, Number: >= 1 and <= 1000 } => new CssValue(CssValueKind.Number, Number: token.Number),
        { Kind: CssTokenKind.Ident, Text: "normal" } => new CssValue(CssValueKind.Number, Number: 400),
        { Kind: CssTokenKind.Ident, Text: "bold" } => new CssValue(CssValueKind.Number, Number: 700),
        // Relative to the parent's weight: 1 bolder, -1 lighter.
        { Kind: CssTokenKind.Ident, Text: "bolder" } => CssValue.Of(1),
        { Kind: CssTokenKind.Ident, Text: "lighter" } => CssValue.Of(-1),
        _ => null,
    };

    /// <summary>A family list from <paramref name="start"/>: 1 if it is set in a monospaced face (one of its families is), 0 if not.</summary>
    private static CssValue? FontFamily(List<CssToken> tokens, int start)
    {
        if (start >= tokens.Count) return null;
        var monospace = false;
        var name = new List<string>();
        for (var i = start; i <= tokens.Count; i++)
        {
            if (i == tokens.Count || tokens[i].Kind == CssTokenKind.Comma)
            {
                if (name.Count == 0) return null;
                monospace |= s_monospaceFamilies.Contains(string.Join(' ', name));
                name.Clear();
                continue;
            }
            if (tokens[i].Kind is not (CssTokenKind.Ident or CssTokenKind.String)) return null;
            name.Add(tokens[i].Text);
        }
        return CssValue.Of(monospace ? 1 : 0);
    }

    /// <summary>The font shorthand: <c>[style || variant || weight] size[/line-height] family</c>; parts left out are set to their initial values.</summary>
    private static void Font(List<CssToken> tokens, Action<CssProperty, CssValue> add)
    {
        CssValue? style = null, variant = null, weight = null;
        var i = 0;
        for (; i < tokens.Count; i++)
        {
            var token = tokens[i];
            if (token is { Kind: CssTokenKind.Ident, Text: "normal" }) continue;
            if (token is { Kind: CssTokenKind.Ident, Text: "italic" or "oblique" } && style is null) style = CssValue.Of(1);
            else if (token is { Kind: CssTokenKind.Ident, Text: "small-caps" } && variant is null) variant = CssValue.Of(1);
            else if (weight is null && FontWeight(token) is { } w) weight = w;
            else break;
        }
        if (i >= tokens.Count || FontSize(tokens[i]) is not { } size) return;
        i++;
        // The line height after a slash is the reader's to set (see the converter), so it is read past and not kept.
        if (i < tokens.Count && tokens[i].Kind == CssTokenKind.Slash) i += 2;
        if (FontFamily(tokens, i) is not { } family) return;
        add(CssProperty.FontStyle, style ?? CssValue.Of(0));
        add(CssProperty.FontVariant, variant ?? CssValue.Of(0));
        add(CssProperty.FontWeight, weight ?? new CssValue(CssValueKind.Number, Number: 400));
        add(CssProperty.FontSize, size);
        add(CssProperty.FontFamily, family);
    }

    /// <summary>Text decoration lines: 1 underline, 2 line-through (flags), 0 none; an overline is read and not drawn.</summary>
    private static CssValue? Decoration(List<CssToken> tokens)
    {
        var lines = 0;
        foreach (var token in tokens)
        {
            switch (token)
            {
                case { Kind: CssTokenKind.Ident, Text: "underline" }:
                    lines |= 1;
                    break;
                case { Kind: CssTokenKind.Ident, Text: "line-through" }:
                    lines |= 2;
                    break;
                case { Kind: CssTokenKind.Ident, Text: "none" or "overline" or "solid" or "double" or "dotted" or "dashed" or "wavy" or "currentcolor" or "blink" }:
                case { Kind: CssTokenKind.Hash or CssTokenKind.Function or CssTokenKind.Dimension }:
                    // The style, color and thickness of the line are read past: the text's palette and the font set them.
                    break;
                case { Kind: CssTokenKind.Ident }:
                    // A named color.
                    break;
                default:
                    return null;
            }
        }
        return CssValue.Of(lines);
    }

    private static CssValue? VerticalAlign(CssToken token)
    {
        if (token.Kind == CssTokenKind.Ident)
        {
            return token.Text switch
            {
                "baseline" or "middle" => CssValue.Of((int)CssVerticalAlign.Baseline),
                "super" or "top" or "text-top" => CssValue.Of((int)CssVerticalAlign.Super),
                "sub" or "bottom" or "text-bottom" => CssValue.Of((int)CssVerticalAlign.Sub),
                _ => null,
            };
        }
        // A length raises the text by it; a percentage is of the line's height, which is the reader's, so it isn't read.
        return token.Kind == CssTokenKind.Dimension && Length(token, allowAuto: false, allowNegative: true) is { } length
            ? new CssValue(CssValueKind.Length, (int)CssVerticalAlign.Length, length.Number, length.Unit)
            : null;
    }

    private static void ListStyleShorthand(List<CssToken> tokens, Action<CssProperty, CssValue> add)
    {
        CssListStyle? type = null;
        var none = false;
        foreach (var token in tokens)
        {
            if (token.Kind == CssTokenKind.Function) continue;
            if (token.Kind != CssTokenKind.Ident) return;
            if (token.Text is "inside" or "outside") continue;
            if (token.Text == "none")
            {
                none = true;
                continue;
            }
            if (ListStyle(token.Text) is not { } style || type is not null) return;
            type = style;
        }
        add(CssProperty.ListStyleType, CssValue.Of((int)(type ?? (none ? CssListStyle.None : CssListStyle.Disc))));
    }

    /// <summary>The margin or padding shorthand: one to four lengths, top, right, bottom, left as CSS repeats them.</summary>
    private static void Box(List<CssToken> tokens, bool margin, Action<CssProperty, CssValue> add)
    {
        if (tokens.Count is 0 or > 4) return;
        var values = new CssValue[tokens.Count];
        for (var i = 0; i < values.Length; i++)
        {
            if (Length(tokens[i], allowAuto: margin, allowNegative: margin) is not { } value) return;
            values[i] = value;
        }
        var top = values[0];
        var right = values.Length > 1 ? values[1] : top;
        var bottom = values.Length > 2 ? values[2] : top;
        var left = values.Length > 3 ? values[3] : right;
        add(margin ? CssProperty.MarginTop : CssProperty.PaddingTop, top);
        add(margin ? CssProperty.MarginRight : CssProperty.PaddingRight, right);
        add(margin ? CssProperty.MarginBottom : CssProperty.PaddingBottom, bottom);
        add(margin ? CssProperty.MarginLeft : CssProperty.PaddingLeft, left);
    }
}
