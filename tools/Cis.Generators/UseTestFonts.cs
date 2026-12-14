namespace Cis.Generators;

/// <summary>
/// UseTest.ttf and UseTest-Dev3.ttf: fonts whose lookups reach the steps of the Universal Shaping Engine that real fonts
/// leave alone, under the third version of the Indic tags, which sends Devanagari and Malayalam to it; and the texts the
/// shaping reference takes them through.
/// </summary>
internal static class UseTestFonts
{
    public const string Full = "UseTest.ttf";
    public const string Dev3 = "UseTest-Dev3.ttf";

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
