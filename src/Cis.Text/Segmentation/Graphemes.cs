namespace Cis.Text;

/// <summary>
/// Extended grapheme cluster boundaries (UAX #29, revision 49 for Unicode 18): the user-perceived characters that
/// carets move over, selections snap to and font fallback keeps together.
/// </summary>
internal static class Graphemes
{
    /// <summary>
    /// The end of the grapheme cluster that starts at <paramref name="start"/> (in UTF-16 code units), which must be
    /// a cluster boundary such as 0 or an end this returned before: the rules carry state from the cluster's start.
    /// </summary>
    public static int NextBoundary(ReadOnlySpan<char> text, int start)
    {
        if ((uint)start >= (uint)text.Length) return text.Length;
        var cp = Utf16.CodePointAt(text, start, out var length);
        var previous = CharacterData.Get(cp);
        var i = start + length;
        // State for the rules that look further back than one character, as of the character before i.
        var regionalIndicators = previous.GraphemeClusterBreak == GraphemeClusterBreak.RegionalIndicator ? 1 : 0;
        var pictographExtended = previous.IsExtendedPictographic; // ExtPict Extend*
        var pictographJoiner = false; // ExtPict Extend* ZWJ
        var linker = previous.IndicConjunctBreak == IndicConjunctBreak.Linker; // InCB=Linker InCB=Extend*

        while (i < text.Length)
        {
            var next = CharacterData.Get(Utf16.CodePointAt(text, i, out length));
            if (IsBoundary(previous, next, regionalIndicators, pictographJoiner, linker)) return i;

            var kind = next.GraphemeClusterBreak;
            regionalIndicators = kind == GraphemeClusterBreak.RegionalIndicator ? regionalIndicators + 1 : 0;
            pictographJoiner = kind == GraphemeClusterBreak.ZWJ && pictographExtended;
            pictographExtended = next.IsExtendedPictographic || (kind == GraphemeClusterBreak.Extend && pictographExtended);
            linker = next.IndicConjunctBreak switch
            {
                IndicConjunctBreak.Linker => true,
                IndicConjunctBreak.Extend => linker,
                _ => false,
            };
            previous = next;
            i += length;
        }
        return text.Length;
    }

    private static bool IsBoundary(CharacterProperties previous, CharacterProperties next, int regionalIndicators, bool pictographJoiner, bool linker)
    {
        var p = previous.GraphemeClusterBreak;
        var n = next.GraphemeClusterBreak;
        // GB3, GB4, GB5: CR LF stays together; controls stand alone.
        if (p == GraphemeClusterBreak.CR && n == GraphemeClusterBreak.LF) return false;
        if (p is GraphemeClusterBreak.Control or GraphemeClusterBreak.CR or GraphemeClusterBreak.LF) return true;
        if (n is GraphemeClusterBreak.Control or GraphemeClusterBreak.CR or GraphemeClusterBreak.LF) return true;
        // GB6, GB7, GB8: Hangul syllables and other conjoining sequences.
        if (p == GraphemeClusterBreak.L && n is GraphemeClusterBreak.L or GraphemeClusterBreak.V or GraphemeClusterBreak.LV or GraphemeClusterBreak.LVT) return false;
        if (p is GraphemeClusterBreak.LV or GraphemeClusterBreak.V && n is GraphemeClusterBreak.V or GraphemeClusterBreak.T) return false;
        if (p is GraphemeClusterBreak.LVT or GraphemeClusterBreak.T && n == GraphemeClusterBreak.T) return false;
        // GB9, GB9a, GB9b: extenders, spacing marks and prepended characters.
        if (n is GraphemeClusterBreak.Extend or GraphemeClusterBreak.ZWJ or GraphemeClusterBreak.SpacingMark) return false;
        if (p == GraphemeClusterBreak.Prepend) return false;
        // GB9c: InCB=Linker InCB=Extend* × InCB=Consonant.
        if (linker && next.IndicConjunctBreak == IndicConjunctBreak.Consonant) return false;
        // GB11: ExtPict Extend* ZWJ × ExtPict.
        if (pictographJoiner && next.IsExtendedPictographic) return false;
        // GB12, GB13: regional indicators pair up.
        if (p == GraphemeClusterBreak.RegionalIndicator && n == GraphemeClusterBreak.RegionalIndicator) return regionalIndicators % 2 == 0;
        return true;
    }
}
