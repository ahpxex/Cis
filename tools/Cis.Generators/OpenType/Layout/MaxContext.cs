using System.Buffers.Binary;

namespace Cis.Generators.OpenType.Layout;

/// <summary>
/// OS/2's usMaxContext of a font's GSUB and GPOS as compiled, as fontTools 4.63's <c>maxCtxFont</c> counts it: one for
/// single and alternate substitution and single positioning, two for pairs, a ligature's components, the input and
/// look ahead of a contextual rule (one and the look ahead of a reverse one); extension subtables count as what they
/// hold, and cursive and mark attachment don't count.
/// </summary>
internal static class MaxContext
{
    public static int Of(byte[]? gsub, byte[]? gpos)
    {
        var result = 0;
        foreach (var (table, isGpos) in new[] { (gsub, false), (gpos, true) })
        {
            if (table is null) continue;
            var lookupList = U16(table, 8);
            if (lookupList == 0) continue;
            for (var i = 0; i < U16(table, lookupList); i++)
            {
                var lookup = lookupList + U16(table, lookupList + 2 + (2 * i));
                var type = U16(table, lookup);
                for (var j = 0; j < U16(table, lookup + 4); j++)
                    result = Math.Max(result, Subtable(table, isGpos, type, lookup + U16(table, lookup + 6 + (2 * j))));
            }
        }
        return result;
    }

    private static int Subtable(byte[] table, bool gpos, int type, int at)
    {
        switch (gpos, type)
        {
            case (true, 1) or (false, 1 or 2 or 3):
                return 1;
            case (true, 2):
                return 2;
            case (false, 4):
                return EachRule(table, at, at + 4, rule => U16(table, rule + 2));
            case (true, 7) or (false, 5):
                return Contextual(table, at, chained: false);
            case (true, 8) or (false, 6):
                return Contextual(table, at, chained: true);
            case (true, 9) or (false, 7):
                return Subtable(table, gpos, U16(table, at + 2), at + (int)BinaryPrimitives.ReadUInt32BigEndian(table.AsSpan(at + 4)));
            case (false, 8):
                {
                    var backtrack = U16(table, at + 4);
                    return 1 + U16(table, at + 6 + (2 * backtrack));
                }
            default:
                return 0;
        }
    }

    /// <summary>The most a rule of a contextual subtable counts, in any of its three formats.</summary>
    private static int Contextual(byte[] table, int at, bool chained)
    {
        int Rule(int rule) => chained ? ChainRule(table, rule) : U16(table, rule);
        return U16(table, at) switch
        {
            1 => EachRule(table, at, at + 4, Rule),
            2 => EachRule(table, at, at + (chained ? 10 : 6), Rule),
            3 => chained ? ChainFormat3(table, at + 2) : U16(table, at + 2),
            _ => throw new GeneratorException($"a contextual subtable of format {U16(table, at)}"),
        };
    }

    /// <summary>A chained rule's input and look ahead (formats 1 and 2).</summary>
    private static int ChainRule(byte[] table, int rule)
    {
        var input = rule + 2 + (2 * U16(table, rule));
        var inputCount = U16(table, input);
        var lookAhead = input + 2 + (2 * (inputCount - 1));
        return inputCount + U16(table, lookAhead);
    }

    private static int ChainFormat3(byte[] table, int at)
    {
        var input = at + 2 + (2 * U16(table, at));
        var inputCount = U16(table, input);
        return inputCount + U16(table, input + 2 + (2 * inputCount));
    }

    /// <summary>
    /// The most <paramref name="measure"/> gives a rule of the sets (by count and offsets from <paramref name="sets"/>,
    /// relative to the subtable), each set a count and offsets of rules; null offsets are skipped.
    /// </summary>
    private static int EachRule(byte[] table, int subtable, int sets, Func<int, int> measure)
    {
        var result = 0;
        for (var i = 0; i < U16(table, sets); i++)
        {
            var set = U16(table, sets + 2 + (2 * i));
            if (set == 0) continue;
            set += subtable;
            for (var j = 0; j < U16(table, set); j++)
            {
                var rule = U16(table, set + 2 + (2 * j));
                if (rule != 0) result = Math.Max(result, measure(set + rule));
            }
        }
        return result;
    }

    private static int U16(byte[] table, int at) => BinaryPrimitives.ReadUInt16BigEndian(table.AsSpan(at));
}
