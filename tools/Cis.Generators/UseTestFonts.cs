using Cis.Generators.OpenType;

namespace Cis.Generators;

/// <summary>
/// UseTest.ttf and UseTest-Dev3.ttf: fonts whose lookups reach the steps of the Universal Shaping Engine that real fonts
/// leave alone, under the third version of the Indic tags, which sends Devanagari and Malayalam to it; and the texts the
/// shaping reference takes them through.
/// </summary>
/// <remarks>
/// The fonts are made from nothing, so they carry no one else's license: a rectangle for each glyph, of a width of its
/// own. Both have the same glyphs and lookups; UseTest.ttf files them under dev3, dev2 and mlm3 (dev3 is chosen over
/// dev2), UseTest-Dev3.ttf under dev3 and mlm3 alone. Neither has GDEF. U+25CC is mapped, so broken syllables get
/// dotted circles; the joiners, CGJ and the variation selectors aren't, and shape as invisible spaces. Besides
/// Devanagari and Malayalam letters, the fonts map a character of each category of the shaper's that those scripts lack
/// (finals, medials, a pre-base vowel modifier, an invisible stacker, the sakot), which a Devanagari run takes all the
/// same: the categories are the characters', whatever the run's script.
/// </remarks>
internal static class UseTestFonts
{
    public const string Full = "UseTest.ttf";
    public const string Dev3 = "UseTest-Dev3.ttf";

    /// <summary>The characters, by glyph name, in the glyph order.</summary>
    private static readonly (string Glyph, int Character)[] s_characters =
    [
        ("deva.ka", 0x0915), ("deva.kha", 0x0916), ("deva.ga", 0x0917), ("deva.ca", 0x091A), ("deva.ta", 0x0924), ("deva.pa", 0x092A),
        ("deva.ya", 0x092F), ("deva.ra", 0x0930), ("deva.la", 0x0932), ("deva.nukta", 0x093C), ("deva.aa", 0x093E), ("deva.i", 0x093F),
        ("deva.u", 0x0941), ("deva.e", 0x0947), ("deva.virama", 0x094D), ("deva.pe", 0x094E), ("deva.anusvara", 0x0902),
        ("deva.danda", 0x0964), ("deva.ba", 0x092C), ("deva.ma", 0x092E), ("deva.visarga", 0x0903), ("deva.anudatta", 0x0952),
        ("mlym.ka", 0x0D15), ("mlym.na", 0x0D28), ("mlym.aa", 0x0D3E), ("mlym.e", 0x0D46), ("mlym.virama", 0x0D4D),
        ("mlym.dotreph", 0x0D4E),
        // A character of each category Devanagari lacks: final (above, below, post-base), final modifier (above,
        // below, post-base), medial (above, below, post-base, pre-base), pre-base vowel modifier, invisible stacker,
        // sakot.
        ("fabv", 0x1B03), ("fblw", 0x1939), ("fpst", 0x1930), ("fmabv", 0x17CB), ("fmblw", 0x0F35), ("fmpst", 0x00B2),
        ("mabv", 0xAA35), ("mblw", 0x0A75), ("mpst", 0xA9BE), ("mpre", 0xAA34), ("vmpre", 0x1C34), ("stacker", 0x1BAB), ("sakot", 0x1A60),
        ("dottedcircle", 0x25CC), ("space", 0x0020),
    ];

    /// <summary>The glyphs the lookups make.</summary>
    private static readonly string[] s_forms =
    [
        "deva.kha.ccmp", "deva.pe.tail", "deva.qa", "deva.ca_ka", "deva.ga_virama", "deva.virama_ta", "deva.reph",
        "deva.virama.rphf", "deva.nukta.rphf", "deva.danda.rphf", "mlym.na.rphf", "deva.la.pref", "deva.ma_virama_ba",
        "deva.ka.half", "deva.ma.half", "deva.pa_pa", "deva.pa.isol", "deva.pa.init", "deva.pa.medi", "deva.pa.fina", "vmpre.tail",
        "fmpst.rphf", "deva.ba_ba",
    ];

    /// <summary>
    /// The lookups, by feature (every lookup is filed under every script, but only the Devanagari and Malayalam glyphs
    /// have them).
    /// </summary>
    /// <remarks>
    /// <list type="bullet">
    /// <item>ccmp: a form of Kha (so that a glyph is substituted before the reph form is asked for, and the shaper must
    /// forget that), and two-glyph forms of the prishthamatra (U+094E, a pre-base vowel) and of the pre-base vowel
    /// modifier, of which only the first piece moves (the modifier's tail also shows that a reph stops before the
    /// modifier).</item>
    /// <item>nukt: Ka and nukta into Qa; and Ca and Ka into a ligature, which can't form, as they are of two
    /// syllables.</item>
    /// <item>akhn: Ga and virama into a ligature, which rkrf multiplies back into the two, and the virama and Ta into a
    /// ligature (each leaves a virama glyph that is ligated, which the shaper doesn't take for a halant).</item>
    /// <item>rphf: a reph of Ra and virama, which moves to before the first glyph after the base; a form of the virama
    /// after Ya, which the shaper then takes for a repha in the middle of the syllable, not a halant; forms of the nukta
    /// and of a virama after that form (only the first glyph of a syllable that takes the form is a repha, the virama
    /// stays a halant); of the danda and of the final modifier U+00B2 (rephas of a symbol cluster and of a syllable that
    /// is no cluster, which stay where they are); and of Malayalam Na (a repha where it starts a syllable, but not after
    /// the dot reph, which alone takes the form in its syllable).</item>
    /// <item>pref: a pre-base form of the virama and La, which the shaper moves back as it moves a pre-base vowel (only
    /// the first of a syllable).</item>
    /// <item>cjct, before half in the lookup list: Ma, virama and Ba into a ligature, which forms before Ma's half form
    /// because the basic features apply together, in lookup order; and Ba and Ba into one, which can't form, as they
    /// are of two syllables.</item>
    /// <item>half: half forms of Ka and of Ma with virama.</item>
    /// <item>pres, before the topographical features in the lookup list: a ligature of two Pa, which the forms of their
    /// places in the run come before, a stage earlier.</item>
    /// <item>isol, init, medi, fina: forms of Pa, for its place in a run of syllables.</item>
    /// <item>dist (GPOS): a wider U sign, which the shaper zeroed as a mark before positioning, so it keeps the width
    /// dist gives.</item>
    /// </list>
    /// </remarks>
    private const string Features = """

        feature ccmp {
            sub deva.kha by deva.kha.ccmp;
            sub deva.pe by deva.pe deva.pe.tail;
            sub vmpre by vmpre vmpre.tail;
        } ccmp;
        feature nukt {
            sub deva.ka deva.nukta by deva.qa;
            sub deva.ca deva.ka by deva.ca_ka;
        } nukt;
        feature akhn {
            sub deva.ga deva.virama by deva.ga_virama;
            sub deva.virama deva.ta by deva.virama_ta;
        } akhn;
        feature rphf {
            sub deva.ra deva.virama by deva.reph;
            sub deva.ya deva.virama' by deva.virama.rphf;
            sub deva.nukta by deva.nukta.rphf;
            sub deva.nukta.rphf deva.virama' by deva.virama.rphf;
            sub deva.danda by deva.danda.rphf;
            sub mlym.na by mlym.na.rphf;
            sub fmpst by fmpst.rphf;
        } rphf;
        feature pref { sub deva.virama deva.la by deva.la.pref; } pref;
        feature rkrf { sub deva.ga_virama by deva.ga deva.virama; } rkrf;
        feature cjct {
            sub deva.ma deva.virama deva.ba by deva.ma_virama_ba;
            sub deva.ba deva.ba by deva.ba_ba;
        } cjct;
        feature half {
            sub deva.ka deva.virama by deva.ka.half;
            sub deva.ma deva.virama by deva.ma.half;
        } half;
        feature pres { sub deva.pa deva.pa by deva.pa_pa; } pres;
        feature isol { sub deva.pa by deva.pa.isol; } isol;
        feature init { sub deva.pa by deva.pa.init; } init;
        feature medi { sub deva.pa by deva.pa.medi; } medi;
        feature fina { sub deva.pa by deva.pa.fina; } fina;
        feature dist { pos deva.u <0 0 100 0>; } dist;

        """;

    /// <summary>The feature file, its lookups filed under <paramref name="tags"/>.</summary>
    public static string FeatureFile(IEnumerable<string> tags) =>
        string.Join('\n', ["languagesystem DFLT dflt;", .. tags.Select(t => $"languagesystem {t} dflt;")]) + Features;

    /// <summary>UseTest.ttf, under dev3, dev2 and mlm3.</summary>
    public static byte[] BuildFull() => Build(["dev3", "dev2", "mlm3"], "Full");

    /// <summary>UseTest-Dev3.ttf, under dev3 and mlm3.</summary>
    public static byte[] BuildDev3() => Build(["dev3", "mlm3"], "Dev3");

    private static byte[] Build(string[] tags, string style)
    {
        List<string> names = [".notdef", .. s_characters.Select(c => c.Glyph), .. s_forms];
        var advances = new Dictionary<string, int>();
        for (var i = 0; i < names.Count; i++) advances[names[i]] = names[i] == "space" ? 260 : 300 + 7 * (i % 61);
        var builder = new FontBuilder(names)
        {
            Timestamp = 3880000000,
            CharacterMap = s_characters.ToDictionary(c => c.Character, c => c.Glyph),
            Glyphs = names.ToDictionary(n => n, n => n == "space" ? TrueTypeGlyph.Empty : TrueTypeGlyph.Rectangle(40, 0, advances[n] - 40, 600)),
            Metrics = names.ToDictionary(n => n, n => (advances[n], n == "space" ? 0 : 40)),
            Ascender = 900,
            Descender = -200,
            TypoAscender = 900,
            TypoDescender = -200,
            WinAscent = 900,
            WinDescent = 200,
        };
        builder.AddName("Cis USE Test", 1);
        builder.AddName(style, 2);
        builder.AddFeatures(FeatureFile(tags), ["GSUB", "GPOS"]);
        return builder.Build();
    }

    /// <summary>
    /// The letters the texts are written in: K Ka, X Kha, G Ga, C Ca, T Ta, P Pa, B Ba, Q Ma, Y Ya, R Ra, L La, N nukta,
    /// A Aa, I the pre-base vowel, U the below one, E the above one, H virama, S prishthamatra, M anusvara, x visarga,
    /// d anudatta, D danda, Z ZWJ, W ZWNJ, J CGJ, V a variation selector, O U+25CC, a space; and the categories
    /// Devanagari lacks: f b p final above, below, post-base, m n q final modifier above, below, post-base, a l s r
    /// medial above, below, post-base, pre-base, v pre-base vowel modifier, i invisible stacker, k sakot. Anything else
    /// stands for itself.
    /// </summary>
    public static readonly Dictionary<char, int> Letters = new()
    {
        ['K'] = 0x0915,
        ['X'] = 0x0916,
        ['G'] = 0x0917,
        ['C'] = 0x091A,
        ['T'] = 0x0924,
        ['P'] = 0x092A,
        ['B'] = 0x092C,
        ['Q'] = 0x092E,
        ['Y'] = 0x092F,
        ['R'] = 0x0930,
        ['L'] = 0x0932,
        ['N'] = 0x093C,
        ['A'] = 0x093E,
        ['I'] = 0x093F,
        ['U'] = 0x0941,
        ['E'] = 0x0947,
        ['H'] = 0x094D,
        ['S'] = 0x094E,
        ['M'] = 0x0902,
        ['x'] = 0x0903,
        ['d'] = 0x0952,
        ['D'] = 0x0964,
        ['Z'] = 0x200D,
        ['W'] = 0x200C,
        ['J'] = 0x034F,
        ['V'] = 0xFE00,
        ['O'] = 0x25CC,
        [' '] = 0x20,
        ['f'] = 0x1B03,
        ['b'] = 0x1939,
        ['p'] = 0x1930,
        ['m'] = 0x17CB,
        ['n'] = 0x0F35,
        ['q'] = 0x00B2,
        ['a'] = 0xAA35,
        ['l'] = 0x0A75,
        ['s'] = 0xA9BE,
        ['r'] = 0xAA34,
        ['v'] = 0x1C34,
        ['i'] = 0x1BAB,
        ['k'] = 0x1A60,
    };

    public static readonly string[] Devanagari =
    [
        // The reph: moved to the end, before the first glyph after the base (a vowel, a vowel modifier, a halant), or
        // nowhere when alone; and a conjunct after it.
        "RHK", "RHKI", "RHKA", "RHKM", "RHKH", "RHKU", "RHKE", "RHKHK", "RHCHKI", "RH", "RHM", "RHZK", "RHKx", "RHKd",
        "RHKf", "RHKb", "RHKp", "RHKm", "RHKn", "RHKq", "RHKa", "RHKl", "RHKs", "RHKr", "RHKv", "RHKiK", "RHKk", "RHKkK",
        "RHKIH", "RHCHK", "RHKfI",
        // A syllable ending in an invisible stacker is one too; the pre-base vowel modifier is post-base for the reph, which
        // stops before it rather than after the tail the modifier was multiplied into.
        "RHKi", "RHCHKi", "RHKvM",
        // A repha formed in the middle of a syllable isn't a halant: the pre-base vowel moves past it.
        "YHKI", "KHKI", "YHK",
        // Only the first glyph of a syllable that takes the reph form is a repha; the virama after it stays a halant. A
        // repha of a symbol cluster or of a syllable that is no cluster stays where it is.
        "CNHKI", "CNHK", "NHKI", "DJ", "DJJ", "DZ", "DV", "D D", "qJ", "qZ", "qJJ",
        // Pre-base vowels moved to the start, or to just after the last halant before them; a ligated virama isn't one,
        // whether multiplied back out of its ligature or not; of the prishthamatra's two glyphs, only the first moves.
        "KI", "KHCI", "CHKI", "CHCHKI", "GHKI", "KHTI", "TI", "KS", "KHCS", "KIM", "KNI", "KNHCI",
        // The pre-base vowel modifier and the medial move like the vowel; an invisible stacker is a halant, a sakot isn't.
        "Kv", "CHKv", "KIv", "Kr", "CHKr", "KiKI", "KiK", "KkKI", "Kk", "KkK", "KH", "KIH", "CHKH",
        // The pre-base form of La, moved like the vowel; after a reph, and a half form.
        "KHL", "CHKHL", "CHLI", "KHLA", "RHKHL", "KHKHL", "LHL", "KHLHL", "KHLHLA", "CHKHLHL",
        // Ma's half form and the conjunct that comes first; Ca and Ka of two syllables, which don't ligate.
        "QHB", "QHK", "QHBI", "KHQHB", "CK", "CKI", "CHK",
        // Ba and Ba of two syllables, which don't ligate either: the conjunct feature applies within a syllable.
        "BB", "BBI", "BHB",
        // Kha substituted before the reph form is asked for: it isn't a repha. A reph and a pre-base La in one syllable:
        // only the La is pre-base.
        "XHK", "XHKI", "RHKHLI",
        // Runs of syllables that join, broken by what doesn't, and syllables of other kinds.
        "P", "PP", "PPP", "PPPP", "P P", "PPDPP", "PHPP", "PIPAP", "PMP", "KPPK", "P1P", "PWP", "PZP",
        // Broken syllables get a dotted circle; and U+25CC itself.
        "I", "M", "H", "KMI", "IK", "OI", "O", "KHI",
        // Ignorables: before any base, alone, around a syllable; a ZWNJ before a mark (skipped) and before a base.
        "ZK", "JK", "VK", "Z", "ZJ", "KZ", "KJM", "KWM", "KWK", "KW", "KWJM", "KHZK", "KHWK", "KHJK", "WI", "RHJK",
        "JD", "DW", " W", "PW", "W", "WM", "KWJ", "KWZ",
        // The U sign, made wider by dist after it was zeroed as a mark.
        "KU", "KUM", "U",
    ];

    public static readonly Dictionary<char, int> MalayalamLetters = new()
    {
        ['K'] = 0x0D15,
        ['N'] = 0x0D28,
        ['A'] = 0x0D3E,
        ['E'] = 0x0D46,
        ['H'] = 0x0D4D,
        ['F'] = 0x0D4E,
        ['Z'] = 0x200D,
        [' '] = 0x20,
    };

    /// <summary>
    /// The dot reph (F) is a repha of its own: alone, before a base, and starting a broken syllable, which gets its
    /// dotted circle after it. Na takes the reph form where it starts a syllable, and not after the dot reph.
    /// </summary>
    public static readonly string[] Malayalam =
    [
        "FK", "F", "FE", "FA", "FKE", "FKHK", "FFK", "FZK", "EF", "KF", "F K", "FKH", "N", "NE", "NKE", "FN", "FNE", "KN",
        "KHN", "NHK",
    ];

    /// <summary>The texts of <paramref name="templates"/>, each letter of <paramref name="letters"/> its character.</summary>
    public static string[] Texts(Dictionary<char, int> letters, IEnumerable<string> templates) =>
        [.. templates.Select(t => string.Concat(t.Select(c => letters.TryGetValue(c, out var u) ? char.ConvertFromUtf32(u) : c.ToString())))];
}
