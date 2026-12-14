namespace Cis.Generators;

internal static partial class ShapingCases
{
    private const string Sans = "SourceSans3-Subset.otf";
    private const string Noto = "NotoSans-VF-Subset.ttf";
    private const string Cjk = "NotoSansCJKsc-Subset.otf";
    private const string CjkVariable = "NotoSansCJKsc-VF-Subset.otf";
    private const string Emoji = "NotoColorEmoji-Subset.ttf";
    private const string Marks = "NotoSans-Subset.ttf";
    private const string Hebrew = "NotoSansHebrew-Subset.ttf";
    private const string Korean = "NotoSansKR-Subset.ttf";
    private const string Arabic = "NotoSansArabic-Subset.ttf";
    private const string Syriac = "NotoSansSyriac-Subset.ttf";
    private const string Thai = "NotoSansThai-Subset.ttf";
    private const string Lao = "NotoSansLao-Subset.ttf";
    public const string Synthetic = "NotoSans-Synthetic.ttf";
    public const string SyntheticArabic = "NotoSansArabic-Synthetic.ttf";
    public const string ThaiPua = "NotoSansThai-Pua.ttf";
    public const string Khmer = "NotoSansKhmer-Subset.ttf";
    public const string Myanmar = "NotoSansMyanmar-Subset.ttf";
    public const string SyntheticMyanmar = "NotoSansMyanmar-Synthetic.ttf";
    public const string Devanagari = "NotoSansDevanagari-Subset.ttf";
    public const string Bengali = "NotoSansBengali-Subset.ttf";
    public const string Malayalam = "NotoSansMalayalam-Subset.ttf";
    public const string Kannada = "NotoSansKannada-Subset.ttf";
    public const string DevanagariOld = "NotoSansDevanagari-Old.ttf";
    public const string MalayalamOld = "NotoSansMalayalam-Old.ttf";
    public const string KannadaOld = "NotoSansKannada-Old.ttf";
    private const string Newa = "NotoSansNewa-Subset.ttf";
    private const string Sinhala = "NotoSansSinhala-Subset.ttf";
    private const string Mongolian = "NotoSansMongolian-Subset.ttf";

    /// <summary>The fonts of the Indic shaper: the font, its script, its texts.</summary>
    /// <remarks>Properties, not fields: the texts are fields of another file of the class, initialized in no set order with these.</remarks>
    private static (string Font, string Script, string[] Texts)[] IndicFonts =>
    [
        (Devanagari, "Deva", s_devanagariText), (Bengali, "Beng", s_bengaliText),
        ("NotoSansGurmukhi-Subset.ttf", "Guru", s_gurmukhiText), ("NotoSansOriya-Subset.ttf", "Orya", s_oriyaText),
        ("NotoSansTamil-Subset.ttf", "Taml", s_tamilText), ("NotoSansTelugu-Subset.ttf", "Telu", s_teluguText),
        (Kannada, "Knda", s_kannadaText), (Malayalam, "Mlym", s_malayalamText),
    ];

    /// <summary>The Universal Shaping Engine's fonts.</summary>
    private static (string Font, string Script, string[] Texts)[] UseFonts =>
    [
        (Newa, "Newa", s_newaText), (Sinhala, "Sinh", s_sinhalaText), (Mongolian, "Mong", s_mongolianText),
    ];

    /// <summary>
    /// The characters mixed into each Indic and Universal Shaping Engine font's random texts. Indic: its virama
    /// (twice), Ra, nukta, left and split matras, the joiners, a dotted circle; Malayalam's DOT REPH. Newa's virama
    /// (twice), Ra, pre-base vowel, nukta and signs; Sinhala's al-lakuna (twice) and the consonants it joins with a
    /// ZWJ, the kombuva and the vowel signs that make split vowels with it; Mongolian's free variation selectors, vowel
    /// separator and NNBSP.
    /// </summary>
    private static readonly Dictionary<string, int[]> s_extras = new()
    {
        [Devanagari] = [0x094D, 0x094D, 0x0930, 0x093C, 0x093F, 0x0947, 0x0902, 0x0951, 0x200C, 0x200D, 0x25CC],
        [Bengali] = [0x09CD, 0x09CD, 0x09B0, 0x09AF, 0x09BC, 0x09BF, 0x09C7, 0x09BE, 0x09D7, 0x200C, 0x200D, 0x25CC],
        ["NotoSansGurmukhi-Subset.ttf"] = [0x0A4D, 0x0A4D, 0x0A30, 0x0A3C, 0x0A3F, 0x0A71, 0x0A70, 0x200C, 0x200D, 0x25CC],
        ["NotoSansOriya-Subset.ttf"] = [0x0B4D, 0x0B4D, 0x0B30, 0x0B3C, 0x0B47, 0x0B3E, 0x0B56, 0x0B57, 0x200C, 0x200D, 0x25CC],
        ["NotoSansTamil-Subset.ttf"] = [0x0BCD, 0x0BCD, 0x0BB0, 0x0BC6, 0x0BC7, 0x0BBE, 0x0BD7, 0x200C, 0x200D, 0x25CC],
        ["NotoSansTelugu-Subset.ttf"] = [0x0C4D, 0x0C4D, 0x0C30, 0x0C46, 0x0C56, 0x0C55, 0x200C, 0x200D, 0x200D, 0x25CC],
        [Kannada] = [0x0CCD, 0x0CCD, 0x0CB0, 0x0CBC, 0x0CBF, 0x0CC6, 0x0CC2, 0x0CD5, 0x200C, 0x200D, 0x200D, 0x25CC],
        [Malayalam] = [0x0D4D, 0x0D4D, 0x0D30, 0x0D4E, 0x0D46, 0x0D47, 0x0D3E, 0x0D57, 0x200C, 0x200D, 0x25CC],
        [Newa] = [0x11442, 0x11442, 0x1142C, 0x11436, 0x11446, 0x11443, 0x11444, 0x200C, 0x200D, 0x25CC],
        [Sinhala] = [0x0DCA, 0x0DCA, 0x200D, 0x200D, 0x0DBB, 0x0DBA, 0x0DD9, 0x0DCF, 0x0DDF, 0x0D82, 0x25CC],
        [Mongolian] = [0x180B, 0x180C, 0x180D, 0x180F, 0x180E, 0x202F, 0x200D, 0x200C],
    };

    private static readonly string[] s_latinFeatures =
    [
        "smcp", "c2sc,smcp", "-liga", "-kern", "onum,pnum", "frac", "aalt=2", "salt", "ss01", "ss04", "case", "sups", "subs",
        "ordn", "zero", "liga=0,kern=0", "smcp[1:3]", "liga[0:2]=0", "aalt[2:4]=3", "dlig", "rand",
    ];

    private static readonly string?[] s_syntheticFeatures =
    [
        null, "ss01", "ss02", "ss03", "ss03=2", "ss03=3", "ss03=4", "ss04", "ss05", "ss06", "ss07", "ss08", "ss09", "ss10",
        "ss11", "ss12", "ss13", "ss14", "ss15", "ss16", "ss17", "ss18", "ss19", "ss20", "ss21", "ss22", "ss23", "ss04,ss14,ss15",
        "ss01,ss05,ss09", "ss12[2:8]", "-rand,-kern,-mark", "ss04[0:3],ss14", "ss24", "ss24,ss14", "ss24,ss14,-mark",
    ];

    /// <summary>The tables dropped in turn from a font, first none.</summary>
    private static string[]?[] Drops(params string[][] drops) => [null, .. drops];

    /// <summary>Every case group of the reference data, in order.</summary>
    public static List<ShapingCase> All(Func<string, IReadOnlyList<int>> cmapOf)
    {
        var cases = new List<ShapingCase>();
        foreach (var font in new[] { Sans, Noto })
        {
            cases.Add(new() { Font = font, Texts = s_latinWords });
            cases.Add(new() { Font = font, Texts = s_latinWords, Direction = "rtl" });
            cases.Add(new() { Font = font, Texts = s_latinWords, Bot = true, Eot = true });
            cases.Add(new() { Font = font, Texts = ["fi", "ff", "1/2"], Before = "o", After = "i" });
            foreach (var features in s_latinFeatures) cases.Add(new() { Font = font, Features = features, Texts = s_latinWords[..12] });
            cases.Add(new() { Font = font, Script = "Cyrl", Texts = ["abc", "Hello"] });
            cases.Add(new() { Font = font, Script = "Zyyy", Texts = ["1/2 (x)", "...", "a b c"] });
            cases.Add(new() { Font = font, Language = "TRK", Texts = ["fi fl ijk İi", "office"] });
            cases.Add(new() { Font = font, Language = "NLD", Texts = ["IJ ij fijn"] });
            cases.Add(new() { Font = font, Script = "Grek", Texts = ["abc"] });
        }
        foreach (var location in new[] { Location(("wght", 900)), Location(("wght", 100), ("wdth", 62.5)), Location(("wght", 550), ("wdth", 80)), Location(("wght", 367)) })
        {
            cases.Add(new() { Font = Noto, Variations = location, Texts = s_latinWords });
            cases.Add(new() { Font = Noto, Variations = location, Features = "smcp,onum", Texts = s_latinWords[..10] });
        }
        foreach (var font in new[] { Cjk, CjkVariable })
        {
            foreach (var language in new[] { null, "JAN", "KOR", "ZHT", "ZHH", "ZHS" })
            {
                foreach (var script in new[] { "Hani", "Kana", "Hang", "Latn" })
                    cases.Add(new() { Font = font, Script = script, Language = language, Texts = s_cjkText });
            }
            foreach (var features in new[] { "palt", "halt", "fwid", "hwid", "pwid", "dlig", "aalt=2", "-kern", "kern,palt[0:3]" })
                cases.Add(new() { Font = font, Script = "Hani", Features = features, Texts = [.. s_cjkText, .. s_latinWords[..6]] });
            cases.Add(new() { Font = font, Script = "Hani", Direction = "rtl", Texts = s_cjkText });
        }
        // BCP 47 tags, given to HarfBuzz as they are and mapped to language systems as it maps them (LanguageTags): for
        // Macao, ZHTM before ZHH, of which the font has only ZHH; an extended language subtag; a private-use system; and
        // languages the font has no system for.
        foreach (var bcp47 in new[] { "ja", "ko", "zh", "zh-Hant", "zh-TW", "zh-HK", "zh-Hant-HK", "zh-MO", "zh-Hans-TW", "yue", "zh-yue", "ja-JP-x-hbotKOR", "x-hbot-5a484820", "en", "und", "JA_jp" })
            cases.Add(new() { Font = Cjk, Script = "Hani", Bcp47 = bcp47, Texts = s_cjkText });
        foreach (var bcp47 in new[] { "ro", "mo", "ro-MD", "ca", "mh", "nv", "en-fonipa", "und-fonnapa", "x-hbotROM", "tr" })
            cases.Add(new() { Font = Marks, Bcp47 = bcp47, Texts = s_languageText });
        foreach (var bcp47 in new[] { "sr", "mk", "sr-Cyrl-RS", "ru" })
            cases.Add(new() { Font = Marks, Script = "Cyrl", Bcp47 = bcp47, Texts = ["бгдпт", "БГДПТ ѓќ"] });
        foreach (var location in new[] { Location(("wght", 400)), Location(("wght", 900)), Location(("wght", 550)) })
        {
            cases.Add(new() { Font = CjkVariable, Script = "Hani", Variations = location, Texts = [.. s_cjkText, .. s_latinWords[..6]] });
            cases.Add(new() { Font = CjkVariable, Script = "Hani", Variations = location, Features = "palt", Texts = s_cjkText });
        }
        cases.Add(new() { Font = Emoji, Script = "Zyyy", Texts = s_emojiText });
        cases.Add(new() { Font = Emoji, Script = "Zyyy", Direction = "rtl", Texts = s_emojiText });
        foreach (var drop in Drops(["GPOS"], ["GPOS", "GDEF"], ["GSUB", "GPOS", "GDEF"]))
        {
            foreach (var direction in new[] { "ltr", "rtl" })
                cases.Add(new() { Font = Marks, Direction = direction, Texts = [.. s_markText, .. s_latinWords], Drop = drop });
        }
        foreach (var drop in new[] { new[] { "GPOS" }, ["GPOS", "GDEF"] })
        {
            cases.Add(new() { Font = Sans, Drop = drop, Texts = s_latinWords });
            cases.Add(new() { Font = Noto, Drop = drop, Variations = Location(("wght", 700)), Texts = s_latinWords });
        }
        cases.Add(new() { Font = Marks, Script = "Grek", Texts = [s_markText[5], "ᾴ ῷ"] });
        cases.Add(new() { Font = Marks, Script = "Cyrl", Texts = [s_markText[6], "а҃ ж҈"] });
        foreach (var features in s_syntheticFeatures) cases.Add(new() { Font = Synthetic, Features = features ?? "", Texts = s_syntheticText });
        cases.Add(new() { Font = Synthetic, Features = "ss25", Texts = [.. s_syntheticText, "ms mms sms mmmms"] });
        foreach (var features in new[] { "ss04,ss12,ss14", "ss09,ss16" })
        {
            cases.Add(new() { Font = Synthetic, Direction = "rtl", Features = features, Texts = s_syntheticText });
            cases.Add(new() { Font = Synthetic, Drop = ["GDEF"], Features = features, Texts = s_syntheticText });
        }
        foreach (var drop in Drops(["GPOS"], ["GPOS", "GDEF"]))
            cases.Add(new() { Font = Hebrew, Script = "Hebr", Direction = "rtl", Texts = s_hebrewText, Drop = drop });
        cases.Add(new() { Font = Hebrew, Script = "Hebr", Direction = "ltr", Texts = s_hebrewText });
        cases.Add(new() { Font = Hebrew, Script = "Hebr", Direction = "rtl", Features = "-mark,dlig", Texts = s_hebrewText });
        cases.Add(new() { Font = Marks, Script = "Hebr", Direction = "rtl", Texts = s_hebrewText[..3] });
        foreach (var font in new[] { Korean, Cjk }) cases.Add(new() { Font = font, Script = "Hang", Texts = s_hangulText });
        cases.Add(new() { Font = Korean, Script = "Hang", Direction = "rtl", Texts = s_hangulText });
        cases.Add(new() { Font = Korean, Script = "Hang", Features = "-ljmo,calt", Texts = s_hangulText });
        cases.Add(new() { Font = Korean, Script = "Hang", Drop = ["GSUB"], Texts = s_hangulText });
        cases.Add(new() { Font = Korean, Script = "Hang", Language = "KOR", Texts = s_hangulText });
        foreach (var drop in Drops(["GSUB"], ["GSUB", "GDEF"], ["GSUB", "GPOS", "GDEF"], ["GPOS"]))
            cases.Add(new() { Font = Arabic, Script = "Arab", Direction = "rtl", Texts = s_arabicText, Drop = drop });
        cases.Add(new() { Font = Arabic, Script = "Arab", Direction = "ltr", Texts = s_arabicText });
        cases.Add(new() { Font = Arabic, Script = "Arab", Direction = "rtl", Bot = true, Eot = true, Texts = s_arabicText });
        foreach (var (before, after) in new[] { ("ب", "ب"), ("بَ", "َا"), ("ا", " "), ("‍", "‍") })
        {
            foreach (var drop in Drops(["GSUB"]))
            {
                cases.Add(new()
                {
                    Font = Arabic,
                    Script = "Arab",
                    Direction = "rtl",
                    Before = before,
                    After = after,
                    Drop = drop,
                    Texts = ["ب", "ل", "ا", "بب", "َ", "ـ"],
                });
            }
        }
        foreach (var features in new[] { "-rlig", "-liga", "-init,-medi", "-fina", "dlig", "-ccmp", "rlig[0:3]=0", "-isol,-fina,-medi,-init" })
        {
            cases.Add(new() { Font = Arabic, Script = "Arab", Direction = "rtl", Features = features, Texts = s_arabicText });
            cases.Add(new() { Font = Arabic, Script = "Arab", Direction = "rtl", Features = features, Drop = ["GSUB"], Texts = s_arabicText });
        }
        foreach (var language in new[] { "URD", "FAR", "SND" })
            cases.Add(new() { Font = Arabic, Script = "Arab", Direction = "rtl", Language = language, Texts = s_arabicText });
        foreach (var font in new[] { SyntheticArabic, Marks })
        {
            foreach (var language in new[] { null, "URD" })
                cases.Add(new() { Font = font, Script = "Arab", Direction = "rtl", Language = language, Texts = s_arabicText });
        }
        cases.Add(new() { Font = SyntheticArabic, Script = "Arab", Direction = "ltr", Texts = [s_arabicText[6]] });
        cases.Add(new() { Font = SyntheticArabic, Script = "Arab", Direction = "rtl", Drop = ["GPOS"], Texts = s_arabicText });
        foreach (var drop in Drops(["GSUB"], ["GPOS", "GDEF"]))
            cases.Add(new() { Font = Syriac, Script = "Syrc", Direction = "rtl", Texts = s_syriacText, Drop = drop });
        cases.Add(new() { Font = Syriac, Script = "Syrc", Direction = "rtl", Features = "-stch", Texts = s_syriacText });
        cases.Add(new() { Font = Syriac, Script = "Syrc", Direction = "ltr", Texts = s_syriacText });
        cases.Add(new() { Font = Syriac, Script = "Arab", Direction = "rtl", Texts = s_syriacText });
        cases.Add(new() { Font = Marks, Script = "Syrc", Direction = "rtl", Texts = s_syriacText });
        // Syriac takes the Arabic shaper only when GSUB has a script for it other than DFLT, or has none at all.
        cases.Add(new() { Font = SyntheticArabic, Script = "Syrc", Direction = "rtl", Texts = s_arabicText });
        foreach (var drop in Drops(["GPOS"], ["GSUB"], ["GSUB", "GPOS", "GDEF"]))
        {
            cases.Add(new() { Font = Thai, Script = "Thai", Texts = s_thaiText, Drop = drop });
            cases.Add(new() { Font = Lao, Script = "Laoo", Texts = s_laoText, Drop = drop });
        }
        cases.Add(new() { Font = Thai, Script = "Thai", Direction = "rtl", Texts = s_thaiText });
        cases.Add(new() { Font = Thai, Script = "Thai", Features = "-ccmp,-mark", Texts = s_thaiText });
        // Without a Thai script in GSUB, marks take the private-use glyphs the font has, Windows' before the Mac's; Lao never.
        foreach (var drop in Drops(["GPOS"])) cases.Add(new() { Font = ThaiPua, Script = "Thai", Texts = s_thaiText, Drop = drop });
        cases.Add(new() { Font = ThaiPua, Script = "Laoo", Texts = s_thaiText });
        cases.Add(new() { Font = Marks, Script = "Thai", Texts = s_thaiText[..6] });
        foreach (var drop in Drops(["GPOS"], ["GSUB"], ["GSUB", "GPOS", "GDEF"]))
            cases.Add(new() { Font = Khmer, Script = "Khmr", Texts = s_khmerText, Drop = drop });
        cases.Add(new() { Font = Khmer, Script = "Khmr", Direction = "rtl", Texts = s_khmerText });
        cases.Add(new() { Font = Khmer, Script = "Khmr", Features = "-pref,-blwf,liga,clig=0", Texts = s_khmerText });
        // The shaper inserts the dotted circles of a font without Khmer, and a script that isn't Khmer gets none.
        cases.Add(new() { Font = Marks, Script = "Khmr", Texts = s_khmerText });
        cases.Add(new() { Font = Khmer, Script = "Latn", Texts = s_khmerText });
        // Without GSUB, the Myanmar shaper still runs (and inserts dotted circles); with a GSUB for no Myanmar script, the
        // default shaper does.
        foreach (var drop in Drops(["GPOS"], ["GSUB"], ["GSUB", "GPOS", "GDEF"]))
            cases.Add(new() { Font = Myanmar, Script = "Mymr", Texts = s_myanmarText, Drop = drop });
        cases.Add(new() { Font = Myanmar, Script = "Mymr", Direction = "rtl", Texts = s_myanmarText });
        cases.Add(new() { Font = Myanmar, Script = "Mymr", Features = "-blwf,-ccmp,-mark", Texts = s_myanmarText });
        cases.Add(new() { Font = Marks, Script = "Mymr", Texts = s_myanmarText });
        // The order of the shaper's stages (synthetic-myanmar.fea).
        cases.Add(new()
        {
            Font = SyntheticMyanmar,
            Script = "Mymr",
            Texts = [.. s_myanmarText, "ခ ကေ က္ခြ က္ခြေ ခ္ကေ"],
        });
        // The Indic shaper, with and without each layout table, and with a GSUB for none of the font's scripts (the
        // default shaper); Gujarati has Devanagari's configuration, and is left to HarfBuzz's own tests (see
        // ShapingReferenceTests).
        foreach (var (font, script, texts) in IndicFonts)
        {
            foreach (var drop in Drops(["GPOS"], ["GSUB"], ["GSUB", "GPOS", "GDEF"]))
                cases.Add(new() { Font = font, Script = script, Texts = texts, Drop = drop });
        }
        cases.Add(new() { Font = Devanagari, Script = "Deva", Direction = "rtl", Texts = s_devanagariText });
        cases.Add(new() { Font = Devanagari, Script = "Deva", Features = "-rphf,-half,-blwf,-cjct", Texts = s_devanagariText });
        cases.Add(new() { Font = Bengali, Script = "Beng", Features = "-init,liga,-pstf", Texts = s_bengaliText });
        cases.Add(new() { Font = Malayalam, Script = "Mlym", Features = "-pref", Texts = s_malayalamText });
        cases.Add(new() { Font = Marks, Script = "Deva", Texts = s_devanagariText });
        cases.Add(new() { Font = Devanagari, Script = "Latn", Texts = s_devanagariText });
        // The old tags (deva, mlym, knda): halants moved after the last consonant, below-base forms after the base only,
        // Devanagari's eyelash Ra, lookups asked with their context.
        cases.Add(new() { Font = DevanagariOld, Script = "Deva", Texts = s_devanagariText });
        cases.Add(new() { Font = MalayalamOld, Script = "Mlym", Texts = s_malayalamText });
        cases.Add(new() { Font = KannadaOld, Script = "Knda", Texts = s_kannadaText });
        // The steps of the Indic shaper that real fonts leave alone (IndicTestFonts), in each script with each set of tags.
        foreach (var font in new[] { IndicTestFonts.New, IndicTestFonts.Old })
        {
            foreach (var script in IndicTestFonts.Scripts)
                cases.Add(new() { Font = font, Script = script, Texts = IndicTestFonts.Texts(script) });
        }
        // The Universal Shaping Engine, with and without each layout table, and with a GSUB for none of the font's scripts
        // (the default shaper).
        foreach (var (font, script, texts) in UseFonts)
        {
            foreach (var drop in Drops(["GPOS"], ["GSUB"], ["GSUB", "GPOS", "GDEF"]))
                cases.Add(new() { Font = font, Script = script, Texts = texts, Drop = drop });
            cases.Add(new() { Font = font, Script = script, Direction = "rtl", Texts = texts });
            cases.Add(new() { Font = font, Script = "Latn", Texts = texts });
        }
        cases.Add(new() { Font = Newa, Script = "Newa", Features = "-rphf,-pref,-half", Texts = s_newaText });
        cases.Add(new() { Font = Sinhala, Script = "Sinh", Features = "-rphf,-vatu,-pstf,-akhn", Texts = s_sinhalaText });
        // Mongolian's forms come from the Arabic shaper's joining, not from the syllables.
        cases.Add(new() { Font = Mongolian, Script = "Mong", Features = "-init,-medi", Texts = s_mongolianText });
        cases.Add(new() { Font = Mongolian, Script = "Mong", Features = "fina[1:2]=0", Texts = s_mongolianText });
        // The marks font has no script of these, so the default shaper takes them, and gives no dotted circles.
        cases.Add(new() { Font = Marks, Script = "Newa", Texts = s_newaText });
        // The steps of the Universal Shaping Engine that real fonts leave alone (UseTestFonts), and the topographical
        // forms with the features turned on and off by the text, everywhere and over a range.
        var devanagari = UseTestFonts.Texts(UseTestFonts.Letters, UseTestFonts.Devanagari);
        var malayalam = UseTestFonts.Texts(UseTestFonts.MalayalamLetters, UseTestFonts.Malayalam);
        foreach (var font in new[] { UseTestFonts.Full, UseTestFonts.Dev3 })
        {
            cases.Add(new() { Font = font, Script = "Deva", Texts = devanagari });
            cases.Add(new() { Font = font, Script = "Mlym", Texts = malayalam });
        }
        var runs = UseTestFonts.Texts(UseTestFonts.Letters, ["P", "PP", "PPP", "PPPP", "P PP", "PPDP", "KPP"]);
        foreach (var features in new[] { "isol", "init", "medi", "fina", "isol,init,medi,fina", "-isol", "-init,-fina", "init[1:2]", "isol[0:2]", "medi[2:3]=0", "fina=2" })
            cases.Add(new() { Font = UseTestFonts.Full, Script = "Deva", Features = features, Texts = runs });
        foreach (var features in new[] { "-rphf", "-pref", "-akhn", "-ccmp", "-rkrf,-half" })
            cases.Add(new() { Font = UseTestFonts.Full, Script = "Deva", Features = features, Texts = devanagari });
        cases.Add(new() { Font = UseTestFonts.Full, Script = "Deva", Direction = "rtl", Texts = devanagari });
        // The Khmer shaper's normalization doesn't compose marks: Bengali's split matra stays split.
        cases.Add(new() { Font = Bengali, Script = "Khmr", Texts = ["কো কো ো"] });
        cases.AddRange(KernCases());
        cases.AddRange(KerxCases());
        cases.AddRange(MorxCases());
        cases.AddRange(TrakCases());
        cases.AddRange(GdefCases());
        cases.AddRange(LookupVariationCases());
        cases.AddRange(RandomCases(cmapOf, [Sans, Noto, Cjk, Emoji, Marks]));
        cases.AddRange(RandomCases(cmapOf, [Marks], seed: 20261209).Select(c => c with { Drop = ["GPOS", "GDEF"] }));
        cases.AddRange(RandomCases(cmapOf, [Hebrew, Korean], seed: 20261210));
        cases.AddRange(RandomCases(cmapOf, [Arabic, Syriac, SyntheticArabic], seed: 20261211));
        cases.AddRange(RandomCases(cmapOf, [Arabic], seed: 20261212).Select(c => c with { Drop = ["GSUB"] }));
        cases.AddRange(RandomCases(cmapOf, [Thai, Lao, ThaiPua], seed: 20261213));
        cases.AddRange(RandomCases(cmapOf, [Khmer], seed: 20261214));
        cases.AddRange(RandomCases(cmapOf, [Myanmar], seed: 20261215));
        for (var i = 0; i < IndicFonts.Length; i++) cases.AddRange(RandomCases(cmapOf, [IndicFonts[i].Font], seed: 20261216 + i));
        for (var i = 0; i < UseFonts.Length; i++) cases.AddRange(RandomCases(cmapOf, [UseFonts[i].Font], seed: 20261224 + i));
        cases.AddRange(RandomCases(cmapOf, [UseTestFonts.Full], seed: 20261227));
        return cases;
    }

    /// <summary>
    /// The legacy kern table in its forms (aat_fonts.py). <see cref="ShapingCase.Changes"/> says whether the table
    /// changes what HarfBuzz makes of the group: the reference checks it, so a table HarfBuzz rejects can't pass for
    /// one it applies.
    /// </summary>
    private static List<ShapingCase> KernCases()
    {
        const string Kern = "AatTest-Kern.ttf", Cross = "AatTest-KernCross.ttf", Apple = "AatTest-KernApple.ttf", Machine = "AatTest-KernMachine.ttf";
        var cases = new List<ShapingCase>();
        void Add(ShapingCase c, bool kerns) => cases.Add(c with { Texts = s_kernText, Changes = [("kern", kerns)] });

        // GPOS without a kern feature: the kern table kerns. With one (the Turkish language system), it doesn't.
        Add(new() { Font = Kern }, true);
        Add(new() { Font = Kern, Language = "TRK" }, false);
        Add(new() { Font = Kern, Direction = "rtl" }, true);
        Add(new() { Font = Kern, Drop = ["GPOS"] }, true);
        Add(new() { Font = Kern, Drop = ["GPOS", "GDEF"] }, true);
        Add(new() { Font = Kern, Drop = ["GPOS"], Direction = "rtl" }, true);
        Add(new() { Font = Kern, Features = "-kern" }, false);
        Add(new() { Font = Kern, Features = "kern[1:4]=0" }, true);
        Add(new() { Font = Kern, Script = "Hebr" }, true);
        Add(new() { Font = Kern, Script = "Hang" }, true);
        // Kerning across the line chains every glyph to the one before it, over GPOS's mark attachments; with kern off
        // the chain is still made, though nothing kerns.
        Add(new() { Font = Cross }, true);
        Add(new() { Font = Cross, Drop = ["GPOS"] }, true);
        Add(new() { Font = Cross, Drop = ["GPOS"], Direction = "rtl" }, true);
        Add(new() { Font = Cross, Features = "-kern" }, true);
        // Apple's form, with state machines: one kerns, one moves glyphs across the line even with kern off.
        Add(new() { Font = Apple }, true);
        Add(new() { Font = Apple, Direction = "rtl" }, true);
        Add(new() { Font = Apple, Features = "-kern" }, true);
        Add(new() { Font = Apple, Features = "kern[0:3]=0" }, true);
        Add(new() { Font = Apple, Drop = ["GDEF"] }, true);
        Add(new() { Font = Machine }, true);
        Add(new() { Font = Machine, Direction = "rtl" }, true);
        Add(new() { Font = Machine, Script = "Hang" }, true);
        // Malformed tables are rejected whole.
        Add(new() { Font = "AatTest-KernBad.ttf" }, false);
        Add(new() { Font = "AatTest-KernBadState.ttf" }, false);
        return cases;
    }

    /// <summary>
    /// Apple's kerx table (with ankr) in its forms (aat_fonts.py), and when it takes GPOS's place. The changes say which
    /// tables change what HarfBuzz makes of the group, as for the kern table.
    /// </summary>
    private static List<ShapingCase> KerxCases()
    {
        const string Kerx = "AatTest-Kerx.ttf", Gsub = "AatTest-KerxGsub.ttf";
        var cases = new List<ShapingCase>();
        void Add(ShapingCase c, params (string, bool)[] changes) => cases.Add(c with { Texts = s_kerxText, Changes = changes });

        // Without GSUB, kerx positions instead of GPOS, whose marks it attaches itself, and the kern table is ignored.
        (string, bool)[] applies = [("kerx", true), ("ankr", true), ("kern", false)];
        Add(new() { Font = Kerx }, applies);
        Add(new() { Font = Kerx, Direction = "rtl" }, applies);
        Add(new() { Font = Kerx, Language = "TRK" }, applies);
        Add(new() { Font = Kerx, Features = "-kern" }, applies);
        Add(new() { Font = Kerx, Features = "kern[3:9]=0" }, applies);
        Add(new() { Font = Kerx, Drop = ["GDEF"] }, applies);
        Add(new() { Font = Kerx, Drop = ["GPOS"] }, applies);
        Add(new() { Font = Kerx, Script = "Hang" }, applies);
        Add(new() { Font = Kerx, Script = "Hebr", Direction = "rtl" }, applies);
        Add(new() { Font = Kerx, Script = "Hebr", Direction = "rtl", Features = "-kern" }, applies);
        // With GSUB and GPOS, GPOS positions; where it doesn't kern, kerx still keeps marks from being zeroed. Without
        // GPOS, kerx positions.
        Add(new() { Font = Gsub }, ("kerx", true));
        Add(new() { Font = Gsub, Language = "TRK" }, ("kerx", false));
        Add(new() { Font = Gsub, Drop = ["GPOS"] }, ("kerx", true));
        // A kerx table of no subtables still takes GPOS's place, and keeps the kern table from applying.
        Add(new() { Font = "AatTest-KerxEmpty.ttf" }, ("kerx", true), ("kern", false));
        // Malformed: kerx with a coverage offset past the table, with a tuple vector past its subtable, or before version
        // 2, is rejected whole; a bad ankr leaves every anchor at the origin.
        Add(new() { Font = "AatTest-KerxBad.ttf" }, ("kerx", false), ("ankr", false));
        Add(new() { Font = "AatTest-KerxOld.ttf" }, ("kerx", false));
        Add(new() { Font = "AatTest-KerxBadAnchors.ttf" }, ("kerx", true), ("ankr", false));
        Add(new() { Font = "AatTest-KerxBadVector.ttf" }, ("kerx", false));
        return cases;
    }

    /// <summary>
    /// The lookup variations of feature variations version 1.1 (variation_fonts.py), at locations where each condition
    /// holds and doesn't, with the features they vary turned on and off.
    /// </summary>
    private static List<ShapingCase> LookupVariationCases()
    {
        var cases = new List<ShapingCase>();
        foreach (var variations in new[] { Location(), Location(("TEST", 0.3)), Location(("TEST", 0.8)), Location(("TEST", -0.7)), Location(("DUMY", 1)), Location(("DUMY", 1), ("TEST", 0.8)) })
        {
            foreach (var features in new[] { "", "zzzz,-liga", "-rlig,-kern" })
                cases.Add(new() { Font = "VariationTest-Lookups.ttf", Texts = ["abcdefghij", "gabj"], Variations = variations, Features = features });
        }
        return cases;
    }

    /// <summary>
    /// Apple's morx and mort tables in their forms (aat_fonts.py), with features through the feat table, and when they
    /// take GSUB's place. The changes say which tables change what HarfBuzz makes of the group, as for the kern table.
    /// </summary>
    private static List<ShapingCase> MorxCases()
    {
        const string Morx = "AatTest-Morx.ttf", Mort = "AatTest-Mort.ttf";
        var cases = new List<ShapingCase>();
        void Add(ShapingCase c, params (string, bool)[] changes) => cases.Add(c with { Texts = s_morxText, Changes = changes });

        // Glyphs a ligature deletes are removed before GPOS positions, or after positioning without it.
        foreach (var (font, table) in new[] { (Morx, "morx"), (Mort, "mort") })
        {
            Add(new() { Font = font }, (table, true));
            Add(new() { Font = font, Direction = "rtl" }, (table, true));
            Add(new() { Font = font, Drop = ["GPOS"] }, (table, true));
            Add(new() { Font = font, Drop = ["GDEF"] }, (table, true));
            Add(new() { Font = font, Features = "-liga" }, (table, true));
            Add(new() { Font = font, Features = "liga[2:20]=0" }, (table, true));
            // A stretch without ligatures in the middle of x y z sends the state machine back to its start.
            Add(new() { Font = font, Features = "liga[1:2]=0" }, (table, true));
            Add(new() { Font = font, Features = "smcp" }, (table, true));
            Add(new() { Font = font, Features = "smcp[1:3],aalt[5:30]=2" }, (table, true));
            Add(new() { Font = font, Features = "dlig,-liga" }, (table, true));
            // The first asked for of a setting and its opposite counts, and of an exclusive type's settings.
            Add(new() { Font = font, Features = "-liga,liga" }, (table, true));
            Add(new() { Font = font, Features = "aalt=2,aalt=1" }, (table, true));
            Add(new() { Font = font, Features = "aalt=1,aalt=2" }, (table, true));
            Add(new() { Font = font, Features = "aalt=1,aalt[0:4]=2" }, (table, true));
            // The feat table doesn't offer onum's type, so its chain flags are never set.
            Add(new() { Font = font, Features = "onum" }, (table, true));
            // A script shaper gives way to the plain one, apart from how it treats marks.
            Add(new() { Font = font, Script = "Arab", Direction = "rtl" }, (table, true));
            Add(new() { Font = font, Script = "Deva" }, (table, true));
            Add(new() { Font = font, Script = "Hang" }, (table, true));
            // Without GPOS, a script that zeroes marks early and doesn't place them by fallback leaves their offsets.
            Add(new() { Font = font, Script = "Bali", Drop = ["GPOS"] }, (table, true));
        }
        // Without feat, features don't change morx.
        Add(new() { Font = "AatTest-MorxNoFeat.ttf", Features = "smcp,-liga,aalt=1" }, ("morx", true));
        // A malformed morx table is ignored, and mort used instead.
        Add(new() { Font = "AatTest-MorxBad.ttf" }, ("morx", false), ("mort", true));
        // morx takes GSUB's place, unless it is AALMAGHRIBI.ttf's.
        Add(new() { Font = "AatTest-MorxGsub.ttf" }, ("morx", true), ("GSUB", false), ("kerx", true));
        Add(new() { Font = "AatTest-MorxBlocked.ttf" }, ("morx", false), ("GSUB", true));
        // Records of the language tag type turn on for a run in the language ltag names for them, or a more specific one.
        // hb-shape gives no language as x-hbotdflt and an OpenType tag as x-hbot and the tag, which the tag x is a prefix of.
        foreach (var font in new[] { "AatTest-MorxLtag.ttf", "AatTest-MortLtag.ttf" })
        {
            foreach (var (language, matches) in new[] { ("pl", true), ("pl-PL", true), ("PL_pl", true), ("plx", false), ("sr-Latn-RS", true), ("sr", false), ("de-DE", true), ("de", true), ("en", false), ("x-foo", true) })
                cases.Add(new() { Font = font, Bcp47 = language, Texts = ["abcdefg ga"], Changes = [("ltag", matches)] });
            cases.Add(new() { Font = font, Texts = ["abcdefg ga"], Changes = [("ltag", true)] });
            cases.Add(new() { Font = font, Language = "PLK", Texts = ["abcdefg ga"], Changes = [("ltag", true)] });
            cases.Add(new() { Font = font, Bcp47 = "pl", Features = "-liga,smcp", Texts = ["abcdefg ga"], Changes = [("ltag", true)] });
        }
        return cases;
    }

    /// <summary>
    /// Apple's trak table (aat_fonts.py) at sizes on, between and beyond those it lists. It applies only with a STAT
    /// table, so the changes name both, as for the kern table; at 12 points, the size when none is given, the main
    /// font's tracking is 0.
    /// </summary>
    private static List<ShapingCase> TrakCases()
    {
        const string Trak = "AatTest-Trak.ttf";
        var cases = new List<ShapingCase>();
        void Add(ShapingCase c, bool changes) => cases.Add(c with { Texts = s_trakText, Changes = [("trak", changes), ("STAT", changes)] });

        foreach (var ptem in new double?[] { null, -3, 0.5, 1, 5, 9, 10.5, 12, 13, 18, 24, 50, 72, 100, 144, 200 })
            Add(new() { Font = Trak, Ptem = ptem }, ptem is not (null or -3.0 or 12.0));
        Add(new() { Font = Trak, Ptem = 5, Direction = "rtl" }, true);
        Add(new() { Font = Trak, Ptem = 18, Drop = ["GPOS"] }, true);
        Add(new() { Font = Trak, Ptem = 18, Drop = ["GPOS"], Direction = "rtl" }, true);
        Add(new() { Font = Trak, Ptem = 18, Drop = ["GPOS", "GDEF"] }, true);
        foreach (var ptem in new double?[] { null, 4, 8.25, 10, 16.5, 20, 33.75, 40 }) Add(new() { Font = "AatTest-TrakBetween.ttf", Ptem = ptem }, true);
        foreach (var ptem in new double?[] { null, 50, 100, 300 }) Add(new() { Font = "AatTest-TrakOne.ttf", Ptem = ptem }, true);
        // Malformed or too new: not applied.
        foreach (var font in new[] { "AatTest-TrakBadVertical.ttf", "AatTest-TrakVersion2.ttf", "AatTest-TrakStat10.ttf", "AatTest-TrakBadStat.ttf" })
            Add(new() { Font = font, Ptem = 5 }, false);
        return cases;
    }

    /// <summary>
    /// A GDEF HarfBuzz ignores by the lengths of the face's tables (aat_fonts.py): the letter x it classes a mark keeps
    /// its advance and takes no mark position, as the twin font's doesn't, and a real mark is still placed by GPOS.
    /// Without GPOS the lengths no longer match, and the GDEF counts. The changes are checked as for the kern table.
    /// </summary>
    private static List<ShapingCase> GdefCases()
    {
        string[] texts = ["xax", "Wx́ạ", "x̀"];
        var cases = new List<ShapingCase>();
        foreach (var (font, blocked) in new[] { ("AatTest-Gdef.ttf", false), ("AatTest-GdefBlocked.ttf", true) })
        {
            cases.Add(new() { Font = font, Texts = texts, Changes = [("GDEF", !blocked)] });
            cases.Add(new() { Font = font, Texts = texts, Changes = [("GDEF", !blocked)], Direction = "rtl" });
            cases.Add(new() { Font = font, Texts = texts, Changes = [("GDEF", true)], Drop = ["GPOS"] });
        }
        return cases;
    }

    /// <summary>
    /// Random strings over each font's characters, with marks, joiners and spaces mixed in, for broad coverage: drawn
    /// as Python's <c>random</c> first drew them, so the seeds give the same texts.
    /// </summary>
    private static List<ShapingCase> RandomCases(Func<string, IReadOnlyList<int>> cmapOf, string[] fonts, long seed = 20261208)
    {
        var random = new PythonRandom(seed);
        var extras = new List<int>
        {
            0x0300, 0x0301, 0x0302, 0x0303, 0x0308, 0x030A, 0x0327, 0x0328, 0x0331, 0x200C, 0x200D, 0x200B, 0x00AD, 0x2003,
            0x2009, 0x2044, 0xFE0F, 0x034F, 0x2060, 0x0020,
        };
        if (fonts.Contains(Arabic) || fonts.Contains(Syriac))
        {
            // Arabic marks, among them the modifier marks UAX #53 reorders, and tatweel.
            extras.AddRange([0x064B, 0x064E, 0x0650, 0x0651, 0x0652, 0x0654, 0x0655, 0x0670, 0x06DC, 0x06E3, 0x0640, 0x0640]);
        }
        if (fonts.Contains(Thai) || fonts.Contains(Lao))
        {
            // SARA AM and the marks around it, Thai and Lao.
            extras.AddRange([0x0E33, 0x0E33, 0x0E48, 0x0E49, 0x0E4B, 0x0E31, 0x0E34, 0x0E38, 0x0E3A, 0x0E4D,
                             0x0EB3, 0x0EB3, 0x0EC8, 0x0EC9, 0x0EB1, 0x0EB4, 0x0EBB, 0x0ECD]);
        }
        if (fonts.Contains(Khmer))
        {
            // COENG, RO, pre-base and split vowels, ROBAT, Xgroup and Ygroup marks.
            extras.AddRange([0x17D2, 0x17D2, 0x17D2, 0x179A, 0x179A, 0x17C1, 0x17BE, 0x17C4, 0x17CC, 0x17C6, 0x17C7, 0x17C9]);
        }
        if (fonts.Contains(Myanmar))
        {
            // Kinzi's ASAT and VIRAMA, the medial RA, pre-base and below vowels, marks after them, a variation selector.
            extras.AddRange([0x1039, 0x1039, 0x103A, 0x1004, 0x103C, 0x1031, 0x1031, 0x102F, 0x1036, 0x1037, 0xFE00]);
        }
        foreach (var (font, _, _) in IndicFonts.Concat(UseFonts))
        {
            if (fonts.Contains(font)) extras.AddRange(s_extras[font]);
        }
        var scripts = new Dictionary<string, string>
        {
            [Hebrew] = "Hebr",
            [Korean] = "Hang",
            [Arabic] = "Arab",
            [Syriac] = "Syrc",
            [SyntheticArabic] = "Arab",
            [Thai] = "Thai",
            [Lao] = "Laoo",
            [ThaiPua] = "Thai",
            [Khmer] = "Khmr",
            [Myanmar] = "Mymr",
            ["UseTest.ttf"] = "Deva",
        };
        foreach (var (font, script, _) in IndicFonts.Concat(UseFonts)) scripts[font] = script;

        var cases = new List<ShapingCase>();
        foreach (var font in fonts)
        {
            var pool = cmapOf(font).Where(c => c is >= 0x20 and < 0x7F or >= 0xA0).ToArray();
            foreach (var direction in new[] { "ltr", "rtl" })
            {
                var texts = new string[120];
                for (var i = 0; i < texts.Length; i++)
                {
                    var length = random.NextInt(1, 12);
                    var text = new System.Text.StringBuilder();
                    for (var j = 0; j < length; j++)
                        text.Append(char.ConvertFromUtf32(random.NextDouble() < 0.8 ? random.Choice(pool) : random.Choice(extras)));
                    texts[i] = text.ToString();
                }
                var script = scripts.GetValueOrDefault(font, font.Contains("CJK", StringComparison.Ordinal) ? "Hani" : font.Contains("Emoji", StringComparison.Ordinal) ? "Zyyy" : "Latn");
                cases.Add(new() { Font = font, Script = script, Direction = direction, Texts = texts });
                cases.Add(new() { Font = font, Script = script, Direction = direction, Features = "smcp,-liga,onum", Texts = texts[..40] });
            }
        }
        return cases;
    }

    /// <summary>A location in a variable font's design space, its axes in order of their tags.</summary>
    private static (string Axis, double Value)[] Location(params (string Axis, double Value)[] axes) =>
        [.. axes.OrderBy(a => a.Axis, StringComparer.Ordinal)];
}
