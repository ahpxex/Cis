namespace Cis.Text;

/// <summary>
/// The OpenType script tags of Unicode scripts, as HarfBuzz derives them (<c>hb_ot_all_tags_from_script</c>): the
/// Indic scripts' newer tags first, then the tag made from the ISO 15924 code.
/// </summary>
internal static class ScriptTags
{
    public static readonly uint DefaultScript = Tags.Make("DFLT");
    public static readonly uint DefaultLanguage = Tags.Make("dflt");
    public static readonly uint Latin = Tags.Make("latn");

    /// <summary>Myanmar's tag from before it had a shaping specification (mym2).</summary>
    public static readonly uint MyanmarOld = Tags.Make("mymr");

    private static readonly uint[] s_old = BuildOld();

    /// <summary>Writes the script's tags, most preferred first, and returns how many (at most 3).</summary>
    public static int ForScript(Script script, Span<uint> tags)
    {
        var count = 0;
        var newTag = NewTag(script);
        if (newTag != 0)
        {
            // Myanmar has 'mym2' but no 'mym3'.
            if (newTag != Tags.Make("mym2")) tags[count++] = newTag | '3';
            tags[count++] = newTag;
        }
        tags[count++] = s_old[(int)script];
        return count;
    }

    private static uint NewTag(Script script) => script switch
    {
        Script.Bengali => Tags.Make("bng2"),
        Script.Devanagari => Tags.Make("dev2"),
        Script.Gujarati => Tags.Make("gjr2"),
        Script.Gurmukhi => Tags.Make("gur2"),
        Script.Kannada => Tags.Make("knd2"),
        Script.Malayalam => Tags.Make("mlm2"),
        Script.Oriya => Tags.Make("ory2"),
        Script.Tamil => Tags.Make("tml2"),
        Script.Telugu => Tags.Make("tel2"),
        Script.Myanmar => Tags.Make("mym2"),
        _ => 0,
    };

    private static uint[] BuildOld()
    {
        // Unknown (Zzzz) sorts last among the generated scripts.
        var count = (int)Script.Unknown + 1;
        var tags = new uint[count];
        for (var i = 0; i < count; i++)
        {
            var script = (Script)i;
            tags[i] = script switch
            {
                // Hiragana, Katakana and their collective code all map to 'kana'.
                Script.Hiragana or Script.Katakana or Script.KatakanaOrHiragana => Tags.Make("kana"),
                // Codes of fewer letters keep their trailing spaces.
                Script.Lao => Tags.Make("lao "),
                Script.Yi => Tags.Make("yi  "),
                Script.Nko => Tags.Make("nko "),
                Script.Vai => Tags.Make("vai "),
                // Otherwise the code with its first letter lowercased.
                _ => Tags.Make(CharacterData.ScriptCode(script)) | 0x20000000u,
            };
        }
        return tags;
    }
}
