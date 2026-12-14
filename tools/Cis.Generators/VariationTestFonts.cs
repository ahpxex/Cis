using System.Buffers.Binary;
using Cis.Generators.OpenType.Layout;

namespace Cis.Generators;

/// <summary>
/// The test font for feature variations that fontTools can't write: VariationTest-Lookups.ttf has the lookup variations
/// of feature variations version 1.1, in GSUB and GPOS.
/// </summary>
/// <remarks>
/// The font has the AatTest fonts' glyphs and GDEF, two axes (TEST and DUMY, -1 to 1 with default 0, so that a
/// location's user values are its normalized coordinates), and these layout tables, compiled from a feature file and
/// then given feature variations assembled byte by byte:
/// <list type="bullet">
/// <item>GSUB's lookups 0 to 6 substitute a to A, b to B and so on to g; liga applies 0, rlig 3 and zzzz (off unless
/// asked for) 1. A feature variation for TEST from 0.75 to 1 gives liga lookups 0 and 4. Lookup variations: rlig
/// applies, instead of its own, 5 and 2 from TEST 0.25 on, and 6 always (a null condition); liga adds to its own (those
/// of the feature variation in effect) 1 and a lookup that doesn't exist from DUMY 0.5 on; a second record for liga,
/// which always adds 3, doesn't count, nor does one for a feature that doesn't exist; zzzz has a record with no table,
/// so it applies nothing.</item>
/// <item>GPOS's lookups 0 to 2 widen h by 50, i by 70 and j by 90; kern applies 0. Its lookup variations, with no
/// feature variations, add 1 to kern's own up to TEST -0.5, and 2 always (a condition of the reserved format 0, which
/// holds).</item>
/// </list>
/// </remarks>
internal static class VariationTestFonts
{
    public const string Lookups = "VariationTest-Lookups.ttf";

    private const string Features = """

        languagesystem DFLT dflt;
        languagesystem latn dflt;

        lookup L0 { sub a by A; } L0;
        lookup L1 { sub b by B; } L1;
        lookup L2 { sub c by C; } L2;
        lookup L3 { sub d by D; } L3;
        lookup L4 { sub e by E; } L4;
        lookup L5 { sub f by F; } L5;
        lookup L6 { sub g by G; } L6;
        feature liga { lookup L0; } liga;
        feature rlig { lookup L3; } rlig;
        feature zzzz { lookup L1; } zzzz;

        lookup P0 { pos h 50; } P0;
        lookup P1 { pos i 70; } P1;
        lookup P2 { pos j 90; } P2;
        feature kern { lookup P0; } kern;

        """;

    private static readonly string[] s_axes = ["TEST", "DUMY"];

    public static byte[] Build()
    {
        var builder = AatTestFonts.BaseFont(gpos: false);
        builder.SetTable("fvar", Fvar(s_axes.Select(tag => (tag, builder.AddName(tag, mac: false)))));
        var compiled = builder.AddFeatures(Features, ["GSUB", "GPOS"]);
        var glyphs = new GlyphMap(builder.GlyphOrder);
        foreach (var tag in new[] { "GSUB", "GPOS" })
        {
            var table = (LayoutHeader)compiled[tag]!;
            if (table.Lookups.Any(l => l.LookupType != 1) || table.Lookups.Count != (tag == "GSUB" ? 7 : 3))
                throw new GeneratorException($"{tag}'s lookups aren't the single ones the variations name");
            var features = new Dictionary<string, int>();
            for (var i = 0; i < table.Features.Count; i++) features[table.Features[i].Tag] = i;
            var data = new LayoutHeader(table.Scripts, table.Features, table.Lookups) { HasFeatureVariations = true }.Compile(glyphs);
            BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(10), (uint)data.Length);
            builder.SetTable(tag, [.. data, .. tag == "GSUB" ? GsubVariations(features) : GposVariations(features)]);
        }
        return builder.Build();
    }

    /// <summary>fvar with the axes, each from -1 to 1 with default 0 and the name given, and no instances.</summary>
    private static byte[] Fvar(IEnumerable<(string Tag, int NameId)> axes)
    {
        var list = axes.ToList();
        var bytes = new List<byte>();
        void U16(int value) => bytes.AddRange([(byte)(value >> 8), (byte)value]);
        void U32(long value) => bytes.AddRange([(byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value]);
        U32(0x00010000);
        U16(16);
        U16(2);
        U16(list.Count);
        U16(20);
        U16(0);
        U16(4 + (4 * list.Count));
        foreach (var (tag, nameId) in list)
        {
            bytes.AddRange(tag.Select(c => (byte)c));
            U32(-1 * 65536);
            U32(0);
            U32(1 * 65536);
            U16(0);
            U16(nameId);
        }
        return [.. bytes];
    }

    private static byte[] GsubVariations(Dictionary<string, int> features)
    {
        int liga = features["liga"], rlig = features["rlig"], zzzz = features["zzzz"];
        return FeatureVariations(
            [([AxisRange("TEST", 0.75, 1)], [(liga, [0, 4])])],
            [
                (rlig, FeatureLookups(0, [(AxisRange("TEST", 0.25, 1), [5, 2]), (null, [6])])),
                (liga, FeatureLookups(1, [(AxisRange("DUMY", 0.5, 1), [1, 300])])),
                (liga, FeatureLookups(0, [(null, [3])])),
                (features.Count + 90, FeatureLookups(1, [(null, [1])])),
                (zzzz, null),
            ]);
    }

    private static byte[] GposVariations(Dictionary<string, int> features) =>
        FeatureVariations([], [(features["kern"], FeatureLookups(1, [(AxisRange("TEST", -1, -0.5), [1]), (Bytes(0), [2])]))]);

    /// <summary>Condition format 1: an axis's normalized coordinate from <paramref name="low"/> to <paramref name="high"/>.</summary>
    private static byte[] AxisRange(string axis, double low, double high) =>
        Bytes(1, Array.IndexOf(s_axes, axis), (short)Math.Round(low * 16384, MidpointRounding.ToEven), (short)Math.Round(high * 16384, MidpointRounding.ToEven));

    /// <summary>Big-endian 16-bit values.</summary>
    private static byte[] Bytes(params int[] values)
    {
        var bytes = new byte[2 * values.Length];
        for (var i = 0; i < values.Length; i++) BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(2 * i), (ushort)values[i]);
        return bytes;
    }

    private static Block ConditionSet(byte[][] conditions)
    {
        var block = new Block([.. Bytes(conditions.Length), .. new byte[4 * conditions.Length]]);
        for (var i = 0; i < conditions.Length; i++) block.Link(2 + (4 * i), conditions[i]);
        return block;
    }

    /// <summary>A feature table substitution: (feature index, lookups) pairs.</summary>
    private static Block FeatureSubstitutions((int Feature, int[] Lookups)[] substitutions)
    {
        var block = new Block([.. Bytes(1, 0, substitutions.Length), .. new byte[6 * substitutions.Length]]);
        for (var i = 0; i < substitutions.Length; i++)
        {
            var (feature, lookups) = substitutions[i];
            BinaryPrimitives.WriteUInt16BigEndian(block.Head.AsSpan(6 + (6 * i)), (ushort)feature);
            block.Link(6 + (6 * i) + 2, [.. Bytes(0, lookups.Length), .. Bytes(lookups)]);
        }
        return block;
    }

    /// <summary>A feature lookups table: (condition or none, lookups) records.</summary>
    private static Block FeatureLookups(int flags, IReadOnlyList<(byte[]? Condition, int[] Lookups)> records)
    {
        var block = new Block([.. Bytes(1, 0, flags), .. U32(records.Count), .. new byte[8 * records.Count]]);
        for (var i = 0; i < records.Count; i++)
        {
            var (condition, lookups) = records[i];
            if (condition is not null) block.Link(10 + (8 * i), condition);
            block.Link(10 + (8 * i) + 4, [.. Bytes(lookups.Length), .. Bytes(lookups)]);
        }
        return block;
    }

    /// <summary>
    /// Feature variations version 1.1: <paramref name="records"/> are (conditions, substitutions),
    /// <paramref name="lookupRecords"/> (feature index, feature lookups table or none).
    /// </summary>
    private static byte[] FeatureVariations(
        IReadOnlyList<(byte[][] Conditions, (int, int[])[] Substitutions)> records, IReadOnlyList<(int Feature, Block? Table)> lookupRecords)
    {
        List<byte> head = [.. Bytes(1, 1), .. U32(records.Count), .. new byte[8 * records.Count]];
        var lookupsAt = head.Count;
        head.AddRange([.. U32(lookupRecords.Count), .. new byte[6 * lookupRecords.Count]]);
        var block = new Block([.. head]);
        for (var i = 0; i < records.Count; i++)
        {
            block.Link(8 + (8 * i), ConditionSet(records[i].Conditions));
            block.Link(8 + (8 * i) + 4, FeatureSubstitutions(records[i].Substitutions));
        }
        for (var i = 0; i < lookupRecords.Count; i++)
        {
            var (feature, table) = lookupRecords[i];
            BinaryPrimitives.WriteUInt16BigEndian(block.Head.AsSpan(lookupsAt + 4 + (6 * i)), (ushort)feature);
            if (table is not null) block.Link(lookupsAt + 4 + (6 * i) + 2, table);
        }
        return block.ToBytes();
    }

    private static byte[] U32(int value)
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, (uint)value);
        return bytes;
    }

    /// <summary>Bytes with 32-bit offsets to later parts, filled in as the parts are placed after them in order.</summary>
    private sealed class Block(byte[] head)
    {
        private readonly List<(int At, object Part)> _parts = [];

        public byte[] Head { get; } = head;

        public void Link(int at, byte[] part) => _parts.Add((at, part));

        public void Link(int at, Block part) => _parts.Add((at, part));

        public byte[] ToBytes()
        {
            var bytes = new List<byte>(Head);
            foreach (var (at, part) in _parts)
            {
                var offset = bytes.Count;
                for (var i = 0; i < 4; i++) bytes[at + i] = (byte)(offset >> (24 - (8 * i)));
                bytes.AddRange(part is Block block ? block.ToBytes() : (byte[])part);
            }
            return [.. bytes];
        }
    }
}
