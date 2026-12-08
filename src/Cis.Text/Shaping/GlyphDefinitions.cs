namespace Cis.Text;

/// <summary>
/// The GDEF table: each glyph's class (base, ligature, mark, component), the mark attachment classes and mark glyph
/// sets that lookups filter marks by, and the variation store for GPOS values.
/// </summary>
/// <remarks>
/// Each part is read on its own; a malformed part reads as absent, as HarfBuzz drops what fails its checks.
/// </remarks>
internal sealed class GlyphDefinitions
{
    public static readonly GlyphDefinitions Empty = new();

    /// <summary>
    /// The lengths of GDEF, GSUB and GPOS of the fonts whose GDEF HarfBuzz ignores (<c>OT::GDEF::is_blocklisted</c>),
    /// with the files it names: their GDEF gives spacing characters the mark class, so marks' advances would be
    /// zeroed. Versions of Times New Roman Italic and Bold Italic class the quotation mark a mark; Tahoma, older
    /// Microsoft Himalaya, Cantarell 0.0.21, Padauk 2.5 to 3.0 and Courier New (macOS 15, Windows 8.1 and 10) class
    /// spacing letters and symbols marks.
    /// </summary>
    private static readonly (int Gdef, int Gsub, int Gpos)[] s_blocklist =
    [
        (442, 2874, 42038), // c5ee92f0bca4bfb7d06c4d03e8cf9f9cf75d2e8a Windows 7? timesi.ttf
        (430, 2874, 40662), // 37fc8c16a0894ab7b749e35579856c73c840867b Windows 7? timesbi.ttf
        (442, 2874, 39116), // 19fc45110ea6cd3cdd0a5faca256a3797a069a80 Windows 7 timesi.ttf
        (430, 2874, 39374), // 6d2d3c9ed5b7de87bc84eae0df95ee5232ecde26 Windows 7 timesbi.ttf
        (490, 3046, 41638), // 8583225a8b49667c077b3525333f84af08c6bcd8 OS X 10.11.3 Times New Roman Italic.ttf
        (478, 3046, 41902), // ec0f5a8751845355b7c3271d11f9918a966cb8c9 OS X 10.11.3 Times New Roman Bold Italic.ttf
        (898, 12554, 46470), // 96eda93f7d33e79962451c6c39a6b51ee893ce8c tahoma.ttf from Windows 8
        (910, 12566, 47732), // 20928dc06014e0cd120b6fc942d0c3b1a46ac2bc tahomabd.ttf from Windows 8
        (928, 23298, 59332), // 4f95b7e4878f60fa3a39ca269618dfde9721a79e tahoma.ttf from Windows 8.1
        (940, 23310, 60732), // 6d400781948517c3c0441ba42acb309584b73033 tahomabd.ttf from Windows 8.1
        (964, 23836, 60072), // tahoma.ttf v6.04 from Windows 8.1 x64
        (976, 23832, 61456), // tahomabd.ttf v6.04 from Windows 8.1 x64
        (994, 24474, 60336), // e55fa2dfe957a9f7ec26be516a0e30b0c925f846 tahoma.ttf from Windows 10
        (1006, 24470, 61740), // 7199385abb4c2cc81c83a151a7599b6368e92343 tahomabd.ttf from Windows 10
        (1006, 24576, 61346), // tahoma.ttf v6.91 from Windows 10 x64
        (1018, 24572, 62828), // tahomabd.ttf v6.91 from Windows 10 x64
        (1006, 24576, 61352), // b9c84d820c49850d3d27ec498be93955b82772b5 tahoma.ttf from Windows 10 AU
        (1018, 24572, 62834), // 2bdfaab28174bdadd2f3d4200a30a7ae31db79d2 tahomabd.ttf from Windows 10 AU
        (832, 7324, 47162), // b0d36cf5a2fbe746a3dd277bffc6756a820807a7 Tahoma.ttf from Mac OS X 10.9
        (844, 7302, 45474), // 12fc4538e84d461771b30c18b5eb6bd434e30fba Tahoma Bold.ttf from Mac OS X 10.9
        (180, 13054, 7254), // eb8afadd28e9cf963e886b23a30b44ab4fd83acc himalaya.ttf from Windows 7
        (192, 12638, 7254), // 73da7f025b238a3f737aa1fde22577a6370f77b0 himalaya.ttf from Windows 8
        (192, 12690, 7254), // 6e80fd1c0b059bbee49272401583160dc1e6a427 himalaya.ttf from Windows 8.1
        (188, 248, 3852), // cantarell-fonts-0.0.21/otf/Cantarell-Regular.otf and Cantarell-Oblique.otf
        (188, 264, 3426), // cantarell-fonts-0.0.21/otf/Cantarell-Bold.otf and Cantarell-Bold-Oblique.otf
        (1058, 47032, 11818), // d125afa82a77a6475ac0e74e7c207914af84b37a padauk-2.80/Padauk.ttf RHEL 7.2
        (1046, 47030, 12600), // 0f7b80437227b90a577cc078c0216160ae61b031 padauk-2.80/Padauk-Bold.ttf RHEL 7.2
        (1058, 71796, 16770), // d3dde9aa0a6b7f8f6a89ef1002e9aaa11b882290 padauk-2.80/Padauk.ttf Ubuntu 16.04
        (1046, 71790, 17862), // 5f3c98ccccae8a953be2d122c1b3a77fd805093f padauk-2.80/Padauk-Bold.ttf Ubuntu 16.04
        (1046, 71788, 17112), // 6c93b63b64e8b2c93f5e824e78caca555dc887c7 padauk-2.80/Padauk-book.ttf
        (1058, 71794, 17514), // d89b1664058359b8ec82e35d3531931125991fb9 padauk-2.80/Padauk-bookbold.ttf
        (1330, 109904, 57938), // 824cfd193aaf6234b2b4dc0cf3c6ef576c0d00ef padauk-3.0/Padauk-book.ttf
        (1330, 109904, 58972), // 91fcc10cf15e012d27571e075b3b4dfe31754a8a padauk-3.0/Padauk-bookbold.ttf
        (1004, 59092, 14836), // c26e41d567ed821bed997e937bc0c41435689e85 Padauk.ttf "Version 2.5"
        (588, 5078, 14418), // 88d2006ca084f04af2df1954ed714a8c71e8400f Courier New.ttf from macOS 15
        (588, 5078, 14238), // 608e3ebb6dd1aee521cff08eb07d500a2c59df68 Courier New Bold.ttf from macOS 15
        (894, 17162, 33960), // d13221044ff054efd78f1cd8631b853c3ce85676 cour.ttf from Windows 10
        (894, 17154, 34472), // 68ed4a22d8067fcf1622ac6f6e2f4d3a2e3ec394 courbd.ttf from Windows 10
        (816, 7868, 17052), // 4cdb0259c96b7fd7c103821bb8f08f7cc6b211d7 cour.ttf from Windows 8.1
        (816, 7868, 17138), // 920483d8a8ed37f7f0afdabbe7f679aece7c75d8 courbd.ttf from Windows 8.1
    ];

    private const int BaseGlyphClass = 1;
    private const int LigatureGlyphClass = 2;
    private const int MarkGlyphClass = 3;

    private readonly ClassDefinition _glyphClasses = ClassDefinition.Empty;
    private readonly ClassDefinition _markAttachClasses = ClassDefinition.Empty;
    private readonly Coverage[] _markSets = [];

    private GlyphDefinitions()
    {
    }

    public GlyphDefinitions(FontBytes data, int axisCount)
    {
        if (data.Length < 12 || data.U16(0) != 1) return;
        var minor = data.U16(2);
        var reader = new LayoutReader(data);
        // A class definition of an unknown format classifies nothing but still counts as present, as in HarfBuzz;
        // one that is malformed counts as absent.
        var classes = Try(() => reader.Classes(0, 4));
        _glyphClasses = classes ?? ClassDefinition.Empty;
        HasGlyphClasses = data.U16(4) != 0 && classes is not null;
        _markAttachClasses = Try(() => reader.Classes(0, 10)) ?? ClassDefinition.Empty;
        if (minor >= 2 && data.Length >= 14) _markSets = Try(() => ReadMarkSets(reader, data.U16(12))) ?? [];
        if (minor >= 3 && data.Length >= 18 && axisCount > 0)
        {
            var store = data.U32(14);
            if (store != 0 && store < (uint)data.Length) VariationStore = Try(() => new ItemVariationStore(data.Slice(store), axisCount));
        }
    }

    /// <summary>
    /// Whether a face's GDEF is one HarfBuzz ignores, known by the lengths of its GDEF, GSUB and GPOS tables
    /// (<see cref="s_blocklist"/>): shaping then goes without it, guessing glyph classes from the characters.
    /// </summary>
    public static bool IsBlocklisted(int gdefLength, int gsubLength, int gposLength) =>
        Array.IndexOf(s_blocklist, (gdefLength, gsubLength, gposLength)) >= 0;

    /// <summary>Whether the font classifies its glyphs; when not, shaping guesses classes from the characters.</summary>
    public bool HasGlyphClasses { get; }

    /// <summary>The store that VariationIndex device tables in GPOS refer to.</summary>
    public ItemVariationStore? VariationStore { get; }

    public int MarkSetCount => _markSets.Length;

    /// <summary>The glyph's <see cref="GlyphProps"/> class bits; a mark also carries its attachment class in the high byte.</summary>
    public ushort PropsOf(int glyph) => _glyphClasses.ClassOf(glyph) switch
    {
        BaseGlyphClass => GlyphProps.BaseGlyph,
        LigatureGlyphClass => GlyphProps.Ligature,
        MarkGlyphClass => (ushort)(GlyphProps.Mark | (_markAttachClasses.ClassOf(glyph) << 8)),
        _ => 0,
    };

    public bool MarkSetCovers(int set, int glyph) => _markSets[set].Covers(glyph);

    private static Coverage[] ReadMarkSets(LayoutReader reader, int offset)
    {
        var data = reader.Data;
        if (offset == 0 || data.U16(offset) != 1) return [];
        var count = data.U16(offset + 2);
        data.CheckArray(offset + 4, count, 4, "mark glyph set list");
        var sets = new Coverage[count];
        for (var i = 0; i < count; i++)
        {
            var relative = data.U32(offset + 4 + (4 * i));
            sets[i] = relative == 0 ? Coverage.Empty : Try(() => reader.CoverageAt(reader.Offset32(offset, offset + 4 + (4 * i)))) ?? Coverage.Empty;
        }
        return sets;
    }

    private static T? Try<T>(Func<T> read) where T : class
    {
        try
        {
            return read();
        }
        catch (InvalidFontException)
        {
            return null;
        }
    }
}
