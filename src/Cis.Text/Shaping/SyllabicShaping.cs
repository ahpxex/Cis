namespace Cis.Text;

/// <summary>What the syllabic shapers (Khmer, Myanmar, Indic, the Universal Shaping Engine) share (HarfBuzz's <c>hb-ot-shaper-syllabic.cc</c>).</summary>
internal static class SyllabicShaping
{
    /// <summary>
    /// Gives each broken syllable (one of <paramref name="brokenType"/>: marks without a base, say) a dotted circle to
    /// sit on, if the font has one, at its start or after the glyphs of <paramref name="rephaCategory"/> it starts
    /// with. The dotted circle takes <paramref name="category"/> (and <paramref name="position"/> in
    /// <see cref="GlyphInfo.ShaperData"/>, unless -1), and the cluster, mask and syllable of the glyph it goes before.
    /// True when the glyphs may have changed.
    /// </summary>
    public static bool InsertDottedCircles(GlyphBuffer buffer, FontFace face, int brokenType, byte category, int rephaCategory = -1, int position = -1)
    {
        if ((buffer.Scratch & ScratchFlags.HasBrokenSyllable) == 0) return false;
        if (!face.TryGetGlyph(ShapingCharacters.DottedCircle, out var glyph)) return false;

        var dottedCircle = new GlyphInfo { Codepoint = glyph, ShaperCategory = category };
        if (position != -1) dottedCircle.ShaperData = (byte)position;

        buffer.ClearOutput();
        var lastSyllable = 0;
        while (buffer.Index < buffer.Length && buffer.Successful)
        {
            var syllable = buffer.Current.Syllable;
            if (lastSyllable == syllable || (syllable & 0x0F) != brokenType)
            {
                _ = buffer.NextGlyph();
                continue;
            }

            lastSyllable = syllable;
            var info = dottedCircle;
            info.Cluster = buffer.Current.Cluster;
            info.Mask = buffer.Current.Mask;
            info.Syllable = syllable;
            if (rephaCategory != -1)
            {
                while (buffer.Index < buffer.Length && buffer.Successful && buffer.Current.Syllable == lastSyllable &&
                    buffer.Current.ShaperCategory == rephaCategory)
                {
                    _ = buffer.NextGlyph();
                }
            }
            _ = buffer.OutputInfo(info);
        }
        _ = buffer.Sync();
        return true;
    }
}
