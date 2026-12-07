using System.Diagnostics;

namespace Cis.Text;

internal sealed partial class ArabicShaper
{
    /// <summary>
    /// GSUB lookups made from the Arabic presentation forms a font's cmap has, for fonts without the form features
    /// (HarfBuzz's <c>arabic_fallback_plan_t</c>): a single substitution for each of <c>init</c>, <c>medi</c>, <c>fina</c>
    /// and <c>isol</c>, then three <c>rlig</c> ligature lookups (three components, two components, two marks). The
    /// lookups are written as OpenType lookup tables and read like a font's, so they apply exactly as GSUB would.
    /// </summary>
    private sealed class FallbackPlan
    {
        private const int IgnoreMarks = 0x0008;

        private readonly Lookup[] _lookups;
        private readonly uint[] _masks;

        private FallbackPlan(Lookup[] lookups, uint[] masks)
        {
            _lookups = lookups;
            _masks = masks;
        }

        public static FallbackPlan Create(ShapePlan plan, Typeface typeface)
        {
            var face = typeface.Face;
            var lookups = new List<Lookup>();
            var masks = new List<uint>();
            // The order of the rows of PresentationForms, then the ligatures.
            ReadOnlySpan<string> features = ["init", "medi", "fina", "isol", "rlig", "rlig", "rlig"];
            for (var i = 0; i < features.Length; i++)
            {
                var mask = plan.GetOneMask(Tags.Make(features[i]));
                if (mask == 0) continue;
                var table = i switch
                {
                    < 4 => SingleSubstitution(face, i),
                    4 => LigatureSubstitution(face, ThreeComponentLigatures, 2, IgnoreMarks),
                    5 => LigatureSubstitution(face, TwoComponentLigatures, 1, IgnoreMarks),
                    _ => LigatureSubstitution(face, MarkLigatures, 1, 0),
                };
                if (table is null) continue;
                var data = new FontBytes(table);
                if (Lookup.Read(new LayoutReader(data), 0, isPositioning: false) is not { } lookup) continue;
                lookups.Add(lookup);
                masks.Add(mask);
            }
            return new FallbackPlan([.. lookups], [.. masks]);
        }

        public void Apply(ApplyContext context)
        {
            for (var i = 0; i < _lookups.Length; i++) context.ApplySynthesized(_lookups[i], _masks[i]);
        }

        private static bool TryGetGlyph(FontFace face, int u, out ushort glyph) => face.TryGetGlyph(u, out glyph);

        /// <summary>
        /// Substitutes each character's glyph with that of its presentation form in column <paramref name="form"/> of
        /// <see cref="PresentationForms"/>, where the font has both and they differ; null when there is none.
        /// </summary>
        private static byte[]? SingleSubstitution(FontFace face, int form)
        {
            var pairs = new List<(ushort Glyph, ushort Substitute)>();
            for (var u = FormsFirst; u <= FormsLast; u++)
            {
                var s = PresentationForms[((u - FormsFirst) * 4) + form];
                if (s == 0 || !TryGetGlyph(face, u, out var glyph) || !TryGetGlyph(face, s, out var substitute) || glyph == substitute) continue;
                pairs.Add((glyph, substitute));
            }
            // A coverage lists each glyph once; where characters share a glyph, the first character's form is kept.
            var sorted = pairs.OrderBy(p => p.Glyph).ToList();
            sorted = [.. sorted.Where((p, i) => i == 0 || sorted[i - 1].Glyph != p.Glyph)];
            if (sorted.Count == 0) return null;

            // Lookup (type 1) with one single substitution subtable of format 2, then its coverage (format 1).
            var writer = new TableWriter();
            WriteLookupHeader(writer, type: 1, IgnoreMarks);
            var subtable = writer.Length;
            writer.U16(2);
            var coverageAt = writer.Reserve();
            writer.U16(sorted.Count);
            foreach (var (_, substitute) in sorted) writer.U16(substitute);
            writer.Patch(coverageAt, writer.Length - subtable);
            WriteCoverage(writer, sorted.Select(p => p.Glyph));
            return writer.ToArray();
        }

        /// <summary>
        /// Ligatures from <paramref name="table"/> (rows of a first component, <paramref name="components"/> more and the
        /// ligature) whose glyphs the font all has, grouped by the first component's glyph in the table's order; null when
        /// there is none.
        /// </summary>
        /// <remarks>
        /// HarfBuzz adds a row's component glyphs before it knows that all of them exist and doesn't take them back, which
        /// shifts the components of later rows when only some exist; here a row is kept or dropped whole.
        /// </remarks>
        private static byte[]? LigatureSubstitution(FontFace face, ReadOnlySpan<ushort> table, int components, int flags)
        {
            var stride = components + 2;
            var sets = new SortedDictionary<ushort, List<ushort[]>>();
            var row = new ushort[stride];
            for (var at = 0; at < table.Length; at += stride)
            {
                if (!TryGetGlyph(face, table[at], out var first)) continue;
                if (!sets.TryGetValue(first, out var set)) sets[first] = set = [];
                if (!TryGetGlyph(face, table[at + stride - 1], out var ligature)) continue;
                var found = true;
                for (var c = 0; c < components && found; c++) found = TryGetGlyph(face, table[at + 1 + c], out row[c]);
                if (!found) continue;
                // The ligature glyph, then the components after the first.
                var entry = new ushort[components + 1];
                entry[0] = ligature;
                row.AsSpan(0, components).CopyTo(entry.AsSpan(1));
                set.Add(entry);
            }
            foreach (var key in sets.Where(s => s.Value.Count == 0).Select(s => s.Key).ToList()) sets.Remove(key);
            if (sets.Count == 0) return null;

            // Lookup (type 4) with one ligature substitution subtable, its ligature sets and ligatures, then its coverage.
            var writer = new TableWriter();
            WriteLookupHeader(writer, type: 4, flags);
            var subtable = writer.Length;
            writer.U16(1);
            var coverageAt = writer.Reserve();
            writer.U16(sets.Count);
            var setOffsets = new int[sets.Count];
            for (var i = 0; i < setOffsets.Length; i++) setOffsets[i] = writer.Reserve();
            var setIndex = 0;
            foreach (var set in sets.Values)
            {
                var setStart = writer.Length;
                writer.Patch(setOffsets[setIndex++], setStart - subtable);
                writer.U16(set.Count);
                var ligatureOffsets = new int[set.Count];
                for (var i = 0; i < set.Count; i++) ligatureOffsets[i] = writer.Reserve();
                for (var i = 0; i < set.Count; i++)
                {
                    writer.Patch(ligatureOffsets[i], writer.Length - setStart);
                    writer.U16(set[i][0]);
                    writer.U16(components + 1);
                    for (var c = 1; c <= components; c++) writer.U16(set[i][c]);
                }
            }
            writer.Patch(coverageAt, writer.Length - subtable);
            WriteCoverage(writer, sets.Keys);
            return writer.ToArray();
        }

        /// <summary>A lookup table with one subtable, which follows it directly.</summary>
        private static void WriteLookupHeader(TableWriter writer, int type, int flags)
        {
            writer.U16(type);
            writer.U16(flags);
            writer.U16(1);
            writer.U16(8);
        }

        private static void WriteCoverage(TableWriter writer, IEnumerable<ushort> sortedGlyphs)
        {
            var glyphs = sortedGlyphs.ToList();
            writer.U16(1);
            writer.U16(glyphs.Count);
            foreach (var glyph in glyphs) writer.U16(glyph);
        }
    }

    /// <summary>
    /// Writes big-endian 16-bit values; offsets are reserved, then patched once what they point to is written. The
    /// lookups written are bounded by the size of the tables they come from, a few kilobytes, so every value fits.
    /// </summary>
    private sealed class TableWriter
    {
        private readonly List<byte> _bytes = [];

        public int Length => _bytes.Count;

        public void U16(int value)
        {
            Debug.Assert((uint)value <= ushort.MaxValue);
            _bytes.Add((byte)(value >> 8));
            _bytes.Add((byte)value);
        }

        public int Reserve()
        {
            var at = _bytes.Count;
            U16(0);
            return at;
        }

        public void Patch(int at, int value)
        {
            Debug.Assert((uint)value <= ushort.MaxValue);
            _bytes[at] = (byte)(value >> 8);
            _bytes[at + 1] = (byte)value;
        }

        public byte[] ToArray() => [.. _bytes];
    }
}
