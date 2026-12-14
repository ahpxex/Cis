using Cis.Generators.OpenType;

namespace Cis.Generators;

/// <summary>
/// IndicTest-New.ttf and IndicTest-Old.ttf: fonts for the nine scripts of the Indic shaper whose lookups reach the steps
/// of the shaper that real fonts leave alone, and the texts the shaping reference takes them through.
/// </summary>
/// <remarks>
/// Each script has the same letters, its roles: some consonants, a virama, matras (the left one where the script has
/// one, an above one in Oriya), an anusvara, and Malayalam's dot reph.
/// </remarks>
internal static class IndicTestFonts
{
    public const string New = "IndicTest-New.ttf";
    public const string Old = "IndicTest-Old.ttf";

    /// <summary>
    /// The scripts: the new tag, the old one, the start of the block, and the script's overrides of
    /// <see cref="s_blockRoles"/>' offsets (-1 leaves a role out).
    /// </summary>
    private static readonly (string Script, string NewTag, string OldTag, int Block, (string Role, int Offset)[] Overrides)[] s_scripts =
    [
        ("Deva", "dev2", "deva", 0x0900, [("e", -1), ("nukta", 0x3C)]),
        ("Beng", "bng2", "beng", 0x0980, [("e", -1), ("va", 0x2C)]),
        ("Guru", "gur2", "guru", 0x0A00, [("e", -1)]),
        ("Gujr", "gjr2", "gujr", 0x0A80, [("e", -1)]),
        ("Orya", "ory2", "orya", 0x0B00, [("i", 0x47), ("e", 0x3F)]),
        // Tamil has no Kha or Ga: Nga and Ja stand in.
        ("Taml", "tml2", "taml", 0x0B80, [("kha", 0x19), ("ga", 0x1C), ("i", 0x46), ("e", -1)]),
        ("Telu", "tel2", "telu", 0x0C00, [("i", -1), ("e", -1)]),
        ("Knda", "knd2", "knda", 0x0C80, [("i", -1), ("e", -1)]),
        ("Mlym", "mlm2", "mlym", 0x0D00, [("i", 0x46), ("e", -1), ("dotreph", 0x4E)]),
    ];

    /// <summary>Each role's offset in its block, the same in most of the blocks (-1: none).</summary>
    private static readonly (string Role, int Offset)[] s_blockRoles =
    [
        ("ka", 0x15), ("kha", 0x16), ("ga", 0x17), ("ca", 0x1A), ("ta", 0x24), ("ya", 0x2F), ("ra", 0x30), ("la", 0x32),
        ("va", 0x35), ("virama", 0x4D), ("i", 0x3F), ("e", -1), ("aa", 0x3E), ("anusvara", 0x02),
    ];

    /// <summary>The script codes, in order.</summary>
    public static IEnumerable<string> Scripts => s_scripts.Select(s => s.Script);

    /// <summary>
    /// The roles the script has and their characters, in the order of <see cref="s_blockRoles"/>, then the roles only
    /// the script's overrides name.
    /// </summary>
    public static List<(string Role, int Character)> Roles(string script)
    {
        var (_, _, _, block, overrides) = Array.Find(s_scripts, s => s.Script == script);
        var offsets = s_blockRoles.ToList();
        foreach (var (role, offset) in overrides)
        {
            var index = offsets.FindIndex(r => r.Role == role);
            if (index < 0) offsets.Add((role, offset));
            else offsets[index] = (role, offset);
        }
        return [.. offsets.Where(r => r.Offset >= 0).Select(r => (r.Role, block + r.Offset))];
    }

    /// <summary>The glyphs the lookups make, beyond the characters' own.</summary>
    private static readonly string[] s_forms =
        ["reph", "ga_virama", "ya.blwf", "ca.blwf", "la.pref", "ka.half", "kha.half", "va.pstf", "ra.vatu", "ta_virama_kha", "i.init", "ka_ka"];

    /// <summary>
    /// The glyph order: .notdef and space, then each script's letters and forms, named with the script as prefix
    /// (deva.ka); the initial form of the left matra only where the script has one.
    /// </summary>
    public static List<string> GlyphNames()
    {
        List<string> names = [".notdef", "space"];
        foreach (var script in Scripts)
        {
            var prefix = script.ToLowerInvariant();
            var roles = Roles(script);
            names.AddRange(roles.Select(r => $"{prefix}.{r.Role}"));
            names.AddRange(s_forms.Where(f => f != "i.init" || roles.Any(r => r.Role == "i")).Select(f => $"{prefix}.{f}"));
        }
        return names;
    }

    /// <summary>The characters the fonts map: space and every script's letters.</summary>
    public static Dictionary<int, string> CharacterMap()
    {
        var map = new Dictionary<int, string> { [0x20] = "space" };
        foreach (var script in Scripts)
        {
            foreach (var (role, character) in Roles(script)) map[character] = $"{script.ToLowerInvariant()}.{role}";
        }
        return map;
    }

    /// <summary>
    /// A font without its layout: rectangles 40 units in from each side of advances that step through the glyph order
    /// (space empty), the names and vertical metrics both fonts share.
    /// </summary>
    public static FontBuilder Builder(bool old)
    {
        var names = GlyphNames();
        var advances = new Dictionary<string, int>();
        for (var i = 0; i < names.Count; i++) advances[names[i]] = names[i] == "space" ? 260 : 300 + 7 * (i % 61);
        var builder = new FontBuilder(names)
        {
            Timestamp = 3880000000,
            CharacterMap = CharacterMap(),
            Glyphs = names.ToDictionary(n => n, n => n == "space" ? TrueTypeGlyph.Empty : TrueTypeGlyph.Rectangle(40, 0, advances[n] - 40, 600)),
            Metrics = names.ToDictionary(n => n, n => (advances[n], n == "space" ? 0 : 40)),
            Ascender = 900,
            Descender = -200,
            TypoAscender = 900,
            TypoDescender = -200,
            WinAscent = 900,
            WinDescent = 200,
        };
        builder.AddName("Cis Indic Test", 1);
        builder.AddName(old ? "Old" : "New", 2);
        return builder;
    }

    /// <summary>
    /// The texts for a script, written in roles (K Ka, X Kha, G Ga, C Ca, T Ta, Y Ya, R Ra, L La, V Va, H virama, I the
    /// left matra, E the above one, A Aa, M the anusvara, F the dot reph, Z ZWJ, W ZWNJ); those with a role the script
    /// lacks are left out.
    /// </summary>
    public static string[] Texts(string script)
    {
        var letters = new Dictionary<char, string>
        {
            ['K'] = "ka",
            ['X'] = "kha",
            ['G'] = "ga",
            ['C'] = "ca",
            ['T'] = "ta",
            ['Y'] = "ya",
            ['R'] = "ra",
            ['L'] = "la",
            ['V'] = "va",
            ['H'] = "virama",
            ['I'] = "i",
            ['E'] = "e",
            ['A'] = "aa",
            ['M'] = "anusvara",
            ['F'] = "dotreph",
        };
        var joiners = new Dictionary<char, char> { ['Z'] = '‍', ['W'] = '‌' };
        string[] templates =
        [
            // Ya below the base only where its lookup is asked with its context; and when it doesn't form.
            "KHYM", "KHY", "KHYI", "KHYMA",
            // A reph, written with a ZWJ (which Telugu asks for) and without; Ra alone.
            "RHK", "RHZK", "RHKA", "RHKE", "RHKHLA", "RHKHZK", "RH", "RHKM",
            // Ca's below-base form before the base (with the new tags, in scripts where below-base forms apply there).
            "CHK", "CHKI",
            // A ZWNJ stops Kha's half form.
            "XWHK", "XHK", "XHZK",
            // A left matra alone, and with a vowel sign after it: no base.
            "I", "IA",
            // The virama multiplied out of a ligature is a halant again, and the left matra moves after it.
            "GHKI", "GHK",
            // La's pre-base-reordering form, formed and not (before the anusvara); moved after a halant and a joiner.
            "KHLA", "KHLIA", "KHLIM", "KHLM", "XHZKHLA", "XHKHLA", "KHXHLA", "KHXHLIA",
            // A half form the left matra moves after (or doesn't, in Malayalam and Tamil).
            "KHXI", "KHXIA",
            // A conjunct eating the base.
            "THXIA", "THXA", "THX",
            // Below-base Ra (vatu), post-base Va.
            "KHR", "KHRI", "KHV", "KHVHR", "KHVA",
            // Liga, which the shaper turns off.
            "KK",
            // Malayalam's dot reph.
            "FKHLA", "FKA", "FKHYA", "FK",
        ];
        var have = Roles(script).ToDictionary(r => r.Role, r => r.Character);
        var texts = new List<string>();
        foreach (var template in templates)
        {
            if (template.Any(c => letters.TryGetValue(c, out var role) && !have.ContainsKey(role))) continue;
            texts.Add(string.Concat(template.Select(c => joiners.TryGetValue(c, out var joiner) ? joiner.ToString() : char.ConvertFromUtf32(have[letters[c]]))));
        }
        // RRA, which the font lacks and the shaper doesn't decompose.
        if (script == "Deva") texts.AddRange(["ऱ", "ऱ्क"]);
        return [.. texts];
    }
}
