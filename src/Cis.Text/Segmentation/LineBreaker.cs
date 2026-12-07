using static Cis.Text.LineBreakClass;
using static Cis.Text.LineBreakOpportunity;

namespace Cis.Text;

/// <summary>Whether a line may break before a position in the text.</summary>
internal enum LineBreakOpportunity : byte
{
    /// <summary>The line must not break here.</summary>
    None,

    /// <summary>The line may break here.</summary>
    Allowed,

    /// <summary>The line must break here: after a hard line break, and at the end of the text.</summary>
    Mandatory,
}

/// <summary>
/// The default line breaking algorithm of UAX #14 (revision 57, for Unicode 18), without tailoring: finds where
/// lines may and must break.
/// </summary>
/// <remarks>
/// Rules LB4 to LB8a look at adjacent characters. From LB9 on, a combining mark or ZWJ that follows a character
/// other than a break or space belongs to it, and the rules see the pair of <see cref="Item"/>s around each
/// position: the character a mark sequence starts with, and its properties. A few rules look further: back past a
/// run of spaces (LB14 to LB17), at the item before the previous one (LB15a, LB19a, LB20a, LB21a, LB28a), at the
/// item after the next one (LB15b, LB15c, LB19a, LB25, LB28a), or along a run (LB8's spaces after a zero width
/// space, LB25's number, LB30a's regional indicators). The text is read once, plus that lookahead, without
/// allocating.
/// </remarks>
internal static class LineBreaker
{
    private const int DottedCircle = 0x25CC;

    /// <summary>
    /// For each offset i from 0 to <c>text.Length</c>, whether a line may or must break before it. Offset 0 never
    /// breaks (so empty text has no breaks), the end of other text must, and offsets inside a surrogate pair or a
    /// combining sequence never break.
    /// </summary>
    public static void Find(ReadOnlySpan<char> text, Span<LineBreakOpportunity> breaks)
    {
        if (breaks.Length < text.Length + 1) throw new ArgumentException("There must be an entry for every offset, the end included.", nameof(breaks));
        breaks[..(text.Length + 1)].Clear();
        if (text.IsEmpty) return;
        breaks[text.Length] = Mandatory;

        var first = Item.Of(Utf16.CodePointAt(text, 0, out var length), length);
        var raw = first.Class; // the class of the previous character, before LB9 and LB10
        var a = Standalone(first); // LB10: a mark that starts the text is a letter
        var context = new Context();
        context.Advance(a);

        for (var i = length; i < text.Length; i += length)
        {
            var b = Item.Of(Utf16.CodePointAt(text, i, out length), i + length);
            var rawB = b.Class;
            var attaches = rawB is CM or ZWJ && HoldsMarks(a);
            if (!attaches) b = Standalone(b);

            breaks[i] = Decide(text, raw, rawB, a, b, attaches, in context);

            raw = rawB;
            if (attaches) continue;
            context.Advance(b);
            a = b;
        }
    }

    /// <summary>
    /// Applies the rules in order to the position between <paramref name="a"/> and <paramref name="b"/>.
    /// <paramref name="raw"/> and <paramref name="rawB"/> are the classes of the characters right before and at the
    /// position, which LB4 to LB8a test before marks join their bases; <paramref name="attaches"/> says whether
    /// <paramref name="b"/> is a mark that joins <paramref name="a"/>.
    /// </summary>
    private static LineBreakOpportunity Decide(ReadOnlySpan<char> text, LineBreakClass raw, LineBreakClass rawB, Item a, Item b, bool attaches,
        in Context context)
    {
        // LB4, LB5: after hard line breaks; CR LF stays together.
        if (raw == BK) return Mandatory;
        if (raw == CR && rawB == LF) return None;
        if (raw is CR or LF or NL) return Mandatory;
        // LB6, LB7: never before hard line breaks, spaces or zero width spaces.
        if (rawB is BK or CR or LF or NL or SP or ZW) return None;
        // LB8: ZW SP* ÷.
        if (context.AfterZeroWidthSpace) return Allowed;
        // LB8a: ZWJ ×.
        if (raw == ZWJ) return None;
        // LB9: a combining sequence stays together.
        if (attaches) return None;

        var ac = a.Class;
        var bc = b.Class;
        var before = context.Before;
        var lastNonSpace = context.LastNonSpace;
        // LB11, LB12, LB12a: word joiners and glue.
        if (ac == WJ || bc == WJ) return None;
        if (ac == GL) return None;
        if (bc == GL && ac is not (SP or HY or HH)) return None;
        // LB13: × CL, × CP, × EX, × SY.
        if (bc is CL or CP or EX or SY) return None;
        // LB14: OP SP* ×.
        if (lastNonSpace is { Class: OP }) return None;
        // LB15a: (sot | BK | CR | LF | NL | OP | QU | GL | SP | ZW) [Pi & QU] SP* ×.
        if (lastNonSpace is { Class: QU, IsInitialPunctuation: true }
            && context.BeforeLastNonSpace is null or { Class: BK or CR or LF or NL or OP or QU or GL or SP or ZW })
        {
            return None;
        }
        // LB15b: × [Pf & QU] (SP | GL | WJ | CL | QU | CP | EX | IS | SY | BK | CR | LF | NL | ZW | eot).
        if (bc == QU && b.IsFinalPunctuation
            && Next(text, b) is null or { Class: SP or GL or WJ or CL or QU or CP or EX or IS or SY or BK or CR or LF or NL or ZW })
        {
            return None;
        }
        // LB15c: SP ÷ IS NU.
        if (ac == SP && bc == IS && Next(text, b) is { Class: NU }) return Allowed;
        // LB15d: × IS.
        if (bc == IS) return None;
        // LB16: (CL | CP) SP* × NS.
        if (bc == NS && lastNonSpace is { Class: CL or CP }) return None;
        // LB17: B2 SP* × B2.
        if (bc == B2 && lastNonSpace is { Class: B2 }) return None;
        // LB18: SP ÷.
        if (ac == SP) return Allowed;
        // LB19: × [QU - Pi], [QU - Pf] ×.
        if (bc == QU && !b.IsInitialPunctuation) return None;
        if (ac == QU && !a.IsFinalPunctuation) return None;
        // LB19a: [^EastAsian] × QU, × QU ([^EastAsian] | eot), QU × [^EastAsian], (sot | [^EastAsian]) QU ×.
        if (bc == QU && (!a.IsEastAsian || Next(text, b) is null or { IsEastAsian: false })) return None;
        if (ac == QU && (!b.IsEastAsian || before is null or { IsEastAsian: false })) return None;
        // LB20: ÷ CB, CB ÷.
        if (ac == CB || bc == CB) return Allowed;
        // LB20a: (sot | BK | CR | LF | NL | SP | ZW | CB | GL) (HY | HH) × (AL | HL).
        if (ac is HY or HH && bc is AL or HL && before is null or { Class: BK or CR or LF or NL or SP or ZW or CB or GL }) return None;
        // LB21: × BA, × HH, × HY, × NS, BB ×.
        if (bc is BA or HH or HY or NS || ac == BB) return None;
        // LB21a: HL (HY | HH) × [^HL].
        if (ac is HY or HH && bc != HL && before is { Class: HL }) return None;
        // LB21b: SY × HL.
        if (ac == SY && bc == HL) return None;
        // LB22: × IN.
        if (bc == IN) return None;
        // LB23: (AL | HL) × NU, NU × (AL | HL).
        if (ac is AL or HL && bc == NU) return None;
        if (ac == NU && bc is AL or HL) return None;
        // LB23a: PR × (ID | EB | EM), (ID | EB | EM) × PO.
        if (ac == PR && bc is ID or EB or EM) return None;
        if (ac is ID or EB or EM && bc == PO) return None;
        // LB24: (PR | PO) × (AL | HL), (AL | HL) × (PR | PO).
        if (ac is PR or PO && bc is AL or HL) return None;
        if (ac is AL or HL && bc is PR or PO) return None;
        // LB25: NU (SY | IS)* (CL | CP)? × (PO | PR), (PO | PR) × OP IS? NU, (PO | PR | HY | IS) × NU,
        // NU (SY | IS)* × NU.
        if (bc is PO or PR && (context.Number || context.CloseAfterNumber)) return None;
        if (ac is PO or PR && bc == OP)
        {
            var next = Next(text, b);
            if (next is { Class: NU }) return None;
            if (next is { Class: IS } && Next(text, next.Value) is { Class: NU }) return None;
        }
        if (ac is PO or PR or HY or IS && bc == NU) return None;
        if (bc == NU && context.Number) return None;
        // LB26: Korean syllable blocks.
        if (ac == JL && bc is JL or JV or H2 or H3) return None;
        if (ac is JV or H2 && bc is JV or JT) return None;
        if (ac is JT or H3 && bc == JT) return None;
        // LB27: Korean syllable blocks are ideographs before PO and after PR.
        if (ac is JL or JV or JT or H2 or H3 && bc == PO) return None;
        if (ac == PR && bc is JL or JV or JT or H2 or H3) return None;
        // LB28: (AL | HL) × (AL | HL).
        if (ac is AL or HL && bc is AL or HL) return None;
        // LB28a: AP × (AK | ◌ | AS), (AK | ◌ | AS) × (VF | VI), (AK | ◌ | AS) VI × (AK | ◌),
        // (AK | ◌ | AS) × (AK | ◌ | AS) VF.
        if (ac == AP && IsAksara(b)) return None;
        if (IsAksara(a) && bc is VF or VI) return None;
        if (ac == VI && before is { } previous && IsAksara(previous) && (bc == AK || b.CodePoint == DottedCircle)) return None;
        if (IsAksara(a) && IsAksara(b) && Next(text, b) is { Class: VF }) return None;
        // LB29: IS × (AL | HL).
        if (ac == IS && bc is AL or HL) return None;
        // LB30: (AL | HL | NU) × [OP - EastAsian], [CP - EastAsian] × (AL | HL | NU).
        if (ac is AL or HL or NU && bc == OP && !b.IsEastAsian) return None;
        if (ac == CP && !a.IsEastAsian && bc is AL or HL or NU) return None;
        // LB30a: regional indicators pair up.
        if (ac == RI && bc == RI && context.RegionalIndicators % 2 == 1) return None;
        // LB30b: EB × EM, [ExtPict & Cn] × EM.
        if (bc == EM && (ac == EB || a.IsUnassignedPictograph)) return None;
        // LB31: break everywhere else.
        return Allowed;
    }

    /// <summary>AK, AS or U+25CC DOTTED CIRCLE, which LB28a groups together.</summary>
    private static bool IsAksara(Item item) => item.Class is AK or AS || item.CodePoint == DottedCircle;

    /// <summary>LB10: a combining mark or ZWJ that belongs to no base is a letter (with the properties of U+0041).</summary>
    private static Item Standalone(Item item) => item.Class is CM or ZWJ ? Item.Letter(item.End) : item;

    /// <summary>LB9: combining marks and ZWJ belong to the character before them, unless it is a break or a space.</summary>
    private static bool HoldsMarks(Item item) => item.Class is not (BK or CR or LF or NL or SP or ZW);

    /// <summary>The item after <paramref name="item"/>, past the marks that belong to it; null at the end of the text.</summary>
    private static Item? Next(ReadOnlySpan<char> text, Item item)
    {
        var holdsMarks = HoldsMarks(item);
        for (var end = item.End; end < text.Length;)
        {
            var next = Item.Of(Utf16.CodePointAt(text, end, out var length), end + length);
            if (!holdsMarks || next.Class is not (CM or ZWJ)) return Standalone(next);
            end = next.End;
        }
        return null;
    }

    /// <summary>
    /// What the rules from LB11 on see of a character and the marks that belong to it: its resolved class (LB1), the
    /// properties some rules test, and where its code point ends.
    /// </summary>
    private readonly record struct Item(LineBreakClass Class, int CodePoint, GeneralCategory Category, bool IsEastAsian, bool IsUnassignedPictograph, int End)
    {
        public bool IsInitialPunctuation => Category == GeneralCategory.InitialPunctuation;

        public bool IsFinalPunctuation => Category == GeneralCategory.FinalPunctuation;

        public static Item Of(int codePoint, int end)
        {
            var properties = CharacterData.Get(codePoint);
            var category = properties.GeneralCategory;
            // LB1: resolve the classes this algorithm leaves open.
            var resolved = properties.LineBreakClass switch
            {
                AI or SG or XX => AL,
                SA => category is GeneralCategory.NonspacingMark or GeneralCategory.SpacingMark ? CM : AL,
                CJ => NS,
                var c => c,
            };
            // $EastAsian of LB19a and LB30.
            var eastAsian = properties.EastAsianWidth is EastAsianWidth.Fullwidth or EastAsianWidth.Wide or EastAsianWidth.Halfwidth;
            return new Item(resolved, codePoint, category, eastAsian, properties.IsExtendedPictographic && category == GeneralCategory.Unassigned, end);
        }

        /// <summary>U+0041, which LB10 has marks stand in for.</summary>
        public static Item Letter(int end) => new(AL, 'A', GeneralCategory.UppercaseLetter, false, false, end);
    }

    /// <summary>What the rules remember of the items before the current one; null items are the start of the text.</summary>
    private struct Context
    {
        /// <summary>The item before the current one.</summary>
        public Item? Before;

        /// <summary>The last item that is not a space, the current one included.</summary>
        public Item? LastNonSpace;

        /// <summary>The item before <see cref="LastNonSpace"/>.</summary>
        public Item? BeforeLastNonSpace;

        /// <summary>The current item is a zero width space, or a space after one (LB8).</summary>
        public bool AfterZeroWidthSpace;

        /// <summary>The current item ends NU (SY | IS)* (LB25).</summary>
        public bool Number;

        /// <summary>The current item is the CL or CP of NU (SY | IS)* (CL | CP) (LB25).</summary>
        public bool CloseAfterNumber;

        /// <summary>How many regional indicators end at the current item (LB30a).</summary>
        public int RegionalIndicators;

        private Item? _current;

        /// <summary>Moves on to <paramref name="next"/>, the item after the current one.</summary>
        public void Advance(Item next)
        {
            CloseAfterNumber = next.Class is CL or CP && Number;
            Number = next.Class == NU || (Number && next.Class is SY or IS);
            RegionalIndicators = next.Class == RI ? RegionalIndicators + 1 : 0;
            AfterZeroWidthSpace = next.Class == ZW || (AfterZeroWidthSpace && next.Class == SP);
            if (next.Class != SP)
            {
                BeforeLastNonSpace = _current;
                LastNonSpace = next;
            }
            Before = _current;
            _current = next;
        }
    }
}
