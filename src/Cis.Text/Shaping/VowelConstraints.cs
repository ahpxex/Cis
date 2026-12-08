namespace Cis.Text;

/// <summary>
/// Breaks up vowel sequences that would look like another vowel with a dotted circle (HarfBuzz's
/// <c>_hb_preprocess_text_vowel_constraints</c>, https://github.com/harfbuzz/harfbuzz/issues/1019): an independent vowel
/// followed by a vowel sign that together draw as a different independent vowel, which the text should have used. The
/// sequences, from Microsoft's Universal Shaping Engine specification, are in <see cref="Sequences"/>.
/// </summary>
internal static partial class VowelConstraints
{
    /// <summary>
    /// Puts a dotted circle (U+25CC, whether or not the font has it) before the last character of each sequence of the
    /// buffer's script, taking that character's properties but not continuing the grapheme before it. Runs on
    /// characters, before normalization.
    /// </summary>
    public static void Apply(GlyphBuffer buffer)
    {
        var (first, last) = SequencesOf(buffer.Script);
        if (first == last) return;
        var sequences = Sequences[(first * 3)..(last * 3)];

        buffer.ClearOutput();
        var count = buffer.Length;
        while (buffer.Index + 1 < count && buffer.Successful)
        {
            var length = Match(sequences, buffer.Info, buffer.Index, count);
            if (length == 0)
            {
                _ = buffer.NextGlyph();
                continue;
            }

            _ = buffer.NextGlyphs(length - 1);
            _ = buffer.OutputGlyph(ShapingCharacters.DottedCircle);
            buffer.OutInfo[buffer.OutLength - 1].ResetContinuation();
            _ = buffer.NextGlyph();
        }
        _ = buffer.Sync();
    }

    /// <summary>The length of the sequence starting at <paramref name="i"/> (no two of a script start alike), or 0.</summary>
    private static int Match(ReadOnlySpan<int> sequences, GlyphInfo[] info, int i, int count)
    {
        var c = info[i].Codepoint;
        for (var k = 0; k < sequences.Length; k += 3)
        {
            if (sequences[k] < c) continue;
            if (sequences[k] > c) break;
            if (sequences[k + 1] != info[i + 1].Codepoint) continue;
            if (sequences[k + 2] == 0) return 2;
            if (i + 2 < count && sequences[k + 2] == info[i + 2].Codepoint) return 3;
        }
        return 0;
    }
}
