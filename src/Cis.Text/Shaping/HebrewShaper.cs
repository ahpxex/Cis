namespace Cis.Text;

/// <summary>
/// Hebrew (HarfBuzz's <c>hb-ot-shaper-hebrew</c>): composes letters and points into the presentation forms old fonts
/// draw them with when the font can't place the points itself, and puts meteg and below marks after the vowel they
/// follow visually. GPOS applies only when it has a Hebrew script.
/// </summary>
internal sealed class HebrewShaper : ScriptShaper
{
    public static readonly HebrewShaper Instance = new();

    // Hebrew presentation forms with dagesh, for U+05D0..05EA (0 where none is encoded).
    private static ReadOnlySpan<ushort> DageshForms =>
    [
        0xFB30, 0xFB31, 0xFB32, 0xFB33, 0xFB34, 0xFB35, 0xFB36, 0x0000, 0xFB38, 0xFB39, 0xFB3A, 0xFB3B, 0xFB3C, 0x0000,
        0xFB3E, 0x0000, 0xFB40, 0xFB41, 0x0000, 0xFB43, 0xFB44, 0x0000, 0xFB46, 0xFB47, 0xFB48, 0xFB49, 0xFB4A,
    ];

    private HebrewShaper()
    {
    }

    // https://github.com/harfbuzz/harfbuzz/issues/347: fonts with GPOS only for other scripts place Hebrew points badly.
    public override uint GposTag => Tags.Make("hebr");

    public override bool Compose(ShapePlan plan, int a, int b, out int ab)
    {
        if (CharacterData.TryCompose(a, b, out ab)) return true;
        // Presentation forms that standard normalization excludes, for old fonts that draw points only this way.
        ab = 0;
        if (plan.HasGposMark) return false;
        ab = b switch
        {
            0x05B4 when a == 0x05D9 => 0xFB1D, // hiriq: yod
            0x05B7 when a == 0x05F2 => 0xFB1F, // patah: yiddish yod yod
            0x05B7 when a == 0x05D0 => 0xFB2E, // patah: alef
            0x05B8 when a == 0x05D0 => 0xFB2F, // qamats: alef
            0x05B9 when a == 0x05D5 => 0xFB4B, // holam: vav
            0x05BC when a is >= 0x05D0 and <= 0x05EA => DageshForms[a - 0x05D0],
            0x05BC when a == 0xFB2A => 0xFB2C, // dagesh: shin with shin dot
            0x05BC when a == 0xFB2B => 0xFB2D, // dagesh: shin with sin dot
            0x05BF when a == 0x05D1 => 0xFB4C, // rafe: bet
            0x05BF when a == 0x05DB => 0xFB4D, // rafe: kaf
            0x05BF when a == 0x05E4 => 0xFB4E, // rafe: pe
            0x05C1 when a == 0x05E9 => 0xFB2A, // shin dot: shin
            0x05C1 when a == 0xFB49 => 0xFB2C, // shin dot: shin with dagesh
            0x05C2 when a == 0x05E9 => 0xFB2B, // sin dot: shin
            0x05C2 when a == 0xFB49 => 0xFB2D, // sin dot: shin with dagesh
            _ => 0,
        };
        return ab != 0;
    }

    /// <summary>
    /// Moves a meteg or below mark before the sheva or hiriq that follows patah or qamats, where it's drawn
    /// (https://github.com/harfbuzz/harfbuzz/issues/2408); only the first such sequence in the run.
    /// </summary>
    public override void ReorderMarks(ShapePlan plan, GlyphBuffer buffer, int start, int end)
    {
        const int Sheva = 22, Hiriq = 23, Patah = 20, Qamats = 21, Meteg = 25, Below = 220;
        var info = buffer.Info;
        for (var i = start + 2; i < end; i++)
        {
            var c0 = info[i - 2].ModifiedCombiningClass;
            var c1 = info[i - 1].ModifiedCombiningClass;
            var c2 = info[i].ModifiedCombiningClass;
            if (c0 is Patah or Qamats && c1 is Sheva or Hiriq && c2 is Meteg or Below)
            {
                buffer.MergeClusters(i - 1, i + 1);
                (info[i - 1], info[i]) = (info[i], info[i - 1]);
                break;
            }
        }
    }
}
